using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Contract.Compiler.StandardLibrary;
using ObjektRT.Core.Attributes;

namespace V12.Bindings
{
    /// <summary>
    /// Small UDP socket surface for Contract scripts: open a listener on a port,
    /// poll datagrams, send to a host:port, close. Each received datagram is
    /// handed back as <c>"senderIp|text"</c> so a script can discover peers on
    /// the LAN without touching sockets or threads.
    /// </summary>
    [ClassBinding("V12.Udp")]
    public static class V12Udp
    {
        private static readonly ConcurrentQueue<string> Inbox = new();
        private static UdpClient? _listener;
        private static Thread? _thread;
        private static int _port;

        [MethodBinding]
        public static bool Open(int port)
        {
            Close();
            try
            {
                var client = new UdpClient();
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                client.Client.Bind(new IPEndPoint(IPAddress.Any, port));
                _listener = client;
                _port = port;

                _thread = new Thread(() =>
                {
                    while (true)
                    {
                        try
                        {
                            if (_listener == null) break;
                            var remote = new IPEndPoint(IPAddress.Any, 0);
                            byte[] data = _listener.Receive(ref remote);
                            string text = Encoding.UTF8.GetString(data);
                            if (Inbox.Count > 256) Inbox.TryDequeue(out _);
                            Inbox.Enqueue(remote.Address + "|" + text);
                        }
                        catch (SocketException)
                        {
                            if (_listener == null || _listener.Client == null) break;
                        }
                        catch (ObjectDisposedException) { break; }
                        catch { break; }
                    }
                })
                { IsBackground = true, Name = "V12.Udp.Listener" };
                _thread.Start();
                return true;
            }
            catch
            {
                Close();
                return false;
            }
        }

        [MethodBinding]
        public static string Poll()
        {
            while (Inbox.TryDequeue(out var message))
            {
                if (!string.IsNullOrEmpty(message)) return message;
            }
            return "";
        }

        [MethodBinding]
        public static bool Send(string host, int port, string text)
        {
            if (string.IsNullOrWhiteSpace(host) || string.IsNullOrEmpty(text)) return false;
            try
            {
                using var tx = new UdpClient();
                tx.EnableBroadcast = true;
                byte[] data = Encoding.UTF8.GetBytes(text);
                tx.Send(data, data.Length, host.Trim(), port);
                return true;
            }
            catch
            {
                return false;
            }
        }

        [MethodBinding]
        public static void Close()
        {
            var listener = _listener;
            _listener = null;
            _port = 0;
            try { listener?.Close(); } catch { }
            try { listener?.Dispose(); } catch { }
            _thread = null;
            while (Inbox.TryDequeue(out _)) { }
        }
    }
}
