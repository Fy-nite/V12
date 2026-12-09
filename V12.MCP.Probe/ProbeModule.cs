using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using V12.Core;
using V12.Core.Modules;

namespace V12.MCP.Probe
{
    /// <summary>
    /// Opt-in MCP probe. Loading this assembly is not enough to open a port: the
    /// game also has to be launched with <c>--mcp</c> (or another
    /// <c>--mcp-*</c> switch), so an accidental copy of the DLL in a shipping
    /// build stays inert.
    ///
    /// <para>
    /// Everything the probe exposes is answered through
    /// <see cref="SceneIntrospection"/>, so reads and writes hop onto the tick
    /// thread and the engine keeps owning the tree.
    /// </para>
    /// </summary>
    public sealed class ProbeModule : IV12Module
    {
        public string Name => "V12.MCP.Probe";

        private ProbeServer? _server;

        public bool Start(ModuleContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            var options = ProbeOptions.Parse(context.Args ?? Array.Empty<string>());
            if (!options.Enabled)
                return false;

            if (options.ValidationError is { } error)
            {
                GameRoot.Log.Error("MCP probe not started: {Error}", error);
                Console.Error.WriteLine($"[V12.MCP.Probe] {error}");
                return false;
            }

            ProbeServer server;
            try
            {
                server = new ProbeServer(context.Root, options);
            }
            catch (Exception ex)
            {
                GameRoot.Log.Error(ex, "MCP probe could not be created");
                Console.Error.WriteLine($"[V12.MCP.Probe] {ex.Message}");
                return false;
            }

            if (!server.Start())
            {
                server.Dispose();
                return false;
            }

            _server = server;
            WriteHandshakeFile(options, server);
            return true;
        }

        public void Dispose()
        {
            _server?.Dispose();
            _server = null;
        }

        /// <summary>
        /// Leaves the URL, token and pinning certificate next to the other
        /// per-process temp files so a client can pick them up without parsing a
        /// log line. The file is per-pid, so several games can run at once.
        /// </summary>
        private static void WriteHandshakeFile(ProbeOptions options, ProbeServer server)
        {
            try
            {
                string directory = Path.Combine(Path.GetTempPath(), "v12-mcp");
                Directory.CreateDirectory(directory);
                RestrictDirectory(directory);
                try { RemoveStaleHandshakes(directory); }
                catch (Exception ex) { GameRoot.Log.Warning(ex, "MCP probe could not clean stale handshakes"); }

                string path = Path.Combine(directory, $"probe-{Environment.ProcessId}.json");
                File.WriteAllText(path, JsonSerializer.Serialize(new
                {
                    url = server.Url,
                    localUrl = server.LocalUrl,
                    token = options.Token,
                    readOnly = options.ReadOnly,
                    tls = server.Tls,
                    certificate = server.CertificatePem,
                    certificateSha256 = server.CertificateSha256,
                    pid = Environment.ProcessId,
                    process = Process.GetCurrentProcess().ProcessName,
                }, new JsonSerializerOptions { WriteIndented = true }));

                RestrictFile(path);

                GameRoot.Log.Information("MCP probe listening at {Url} (token file: {Path})", server.Url, path);
                Console.Error.WriteLine($"[V12.MCP.Probe] listening at {server.Url}");
                Console.Error.WriteLine($"[V12.MCP.Probe] local URL: {server.LocalUrl}");
                Console.Error.WriteLine($"[V12.MCP.Probe] token file: {path}");
            }
            catch (Exception ex)
            {
                GameRoot.Log.Warning(ex, "MCP probe could not write its handshake file");
            }
        }

        /// <summary>Deletes handshakes whose PID no longer exists so discovery does not
        /// waste time reading tombs or mistake them for candidates.</summary>
        private static void RemoveStaleHandshakes(string directory)
        {
            foreach (string file in Directory.GetFiles(directory, "probe-*.json"))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (!name.StartsWith("probe-", StringComparison.Ordinal)) continue;
                if (!int.TryParse(name["probe-".Length..], out int pid)) continue;
                if (pid == Environment.ProcessId) continue;

                bool dead = false;
                try
                {
                    using var process = Process.GetProcessById(pid);
                    dead = process.HasExited;
                }
                catch (ArgumentException)
                {
                    dead = true;
                }
                catch
                {
                    // Permission or platform quirk; leave it for the client to judge.
                }

                if (dead)
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }

        private static void RestrictDirectory(string directory)
        {
            if (OperatingSystem.IsWindows()) return;
            try
            {
                File.SetUnixFileMode(
                    directory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch
            {
                // Best effort: the handshake is still usable on platforms that
                // do not expose Unix modes.
            }
        }

        private static void RestrictFile(string path)
        {
            if (OperatingSystem.IsWindows()) return;
            try
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch
            {
                // Best effort.
            }
        }
    }
}
