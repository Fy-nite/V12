using System;
using System.Globalization;
using System.Net;

namespace V12.MCP.Probe
{
    /// <summary>
    /// Command-line switches for the probe. The module is only started when the
    /// user asked for it; an assembly that is merely present does nothing.
    /// </summary>
    internal sealed class ProbeOptions
    {
        public const int DefaultPort = 7420;

        public bool Enabled { get; private set; }
        public string Bind { get; private set; } = "127.0.0.1";
        public int Port { get; private set; } = DefaultPort;
        public bool ReadOnly { get; private set; }
        public string Token { get; private set; } = "";
        public TimeSpan SnapshotTimeout { get; private set; } = TimeSpan.FromSeconds(2);
        public TimeSpan CommandTimeout { get; private set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// TLS is automatic for a network bind and off for loopback. Trust is
        /// pinned to the certificate advertised in the handshake file, so a
        /// self-signed certificate is a usable identity here.
        /// </summary>
        public bool Tls { get; private set; }
        public bool TlsSpecified { get; private set; }
        public bool AllowInsecure { get; private set; }

        /// <summary>Set when the combination of switches would expose the bearer
        /// token in clear text. The module refuses to start rather than downgrade.</summary>
        public string? ValidationError { get; private set; }

        public static ProbeOptions Parse(string[] args)
        {
            var options = new ProbeOptions();

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                string? inline = null;

                int equals = arg.IndexOf('=');
                if (equals > 0 && arg.StartsWith("--", StringComparison.Ordinal))
                {
                    inline = arg[(equals + 1)..];
                    arg = arg[..equals];
                }

                switch (arg)
                {
                    case "--mcp":
                        options.Enabled = true;
                        break;

                    case "--mcp-port":
                        options.Enabled = true;
                        if (int.TryParse(inline ?? Next(args, ref i), NumberStyles.Integer, CultureInfo.InvariantCulture, out int port))
                            options.Port = port;
                        break;

                    case "--mcp-bind":
                        options.Enabled = true;
                        options.Bind = inline ?? Next(args, ref i) ?? options.Bind;
                        break;

                    case "--mcp-token":
                        options.Enabled = true;
                        options.Token = inline ?? Next(args, ref i) ?? options.Token;
                        break;

                    case "--mcp-readonly":
                        options.Enabled = true;
                        options.ReadOnly = true;
                        break;

                    case "--mcp-tls":
                        options.Enabled = true;
                        options.Tls = true;
                        options.TlsSpecified = true;
                        break;

                    case "--mcp-no-tls":
                        options.Enabled = true;
                        options.Tls = false;
                        options.TlsSpecified = true;
                        break;

                    case "--mcp-allow-insecure":
                        options.Enabled = true;
                        options.AllowInsecure = true;
                        break;

                    case "--mcp-snapshot-timeout-ms":
                        options.Enabled = true;
                        if (int.TryParse(inline ?? Next(args, ref i), out int snapshotMs) && snapshotMs > 0)
                            options.SnapshotTimeout = TimeSpan.FromMilliseconds(snapshotMs);
                        break;

                    case "--mcp-command-timeout-ms":
                        options.Enabled = true;
                        if (int.TryParse(inline ?? Next(args, ref i), out int commandMs) && commandMs > 0)
                            options.CommandTimeout = TimeSpan.FromMilliseconds(commandMs);
                        break;
                }
            }

            // A token is generated, never optional: a loopback port is still
            // reachable by every process on the machine.
            options.Token = (options.Token ?? "").Trim();
            if (string.IsNullOrWhiteSpace(options.Token) && options.Enabled)
                options.Token = Guid.NewGuid().ToString("N");

            // A LAN bind is never plaintext unless the user explicitly accepts
            // that. Loopback stays HTTP so existing local tooling keeps working.
            if (!options.TlsSpecified)
                options.Tls = !IsLoopback(options.Bind);

            if (options.Enabled && (options.Port < 0 || options.Port > 65535))
                options.ValidationError ??= $"--mcp-port {options.Port} is outside 0..65535.";

            if (options.Enabled && !options.Tls && !IsLoopback(options.Bind) && !options.AllowInsecure)
            {
                options.ValidationError ??=
                    $"--mcp-bind {options.Bind} would send the bearer token in clear text. " +
                    "Use --mcp-tls, or pass --mcp-no-tls --mcp-allow-insecure for a throwaway network test.";
            }

            return options;
        }

        private static bool IsLoopback(string bind)
        {
            string value = (bind ?? "").Trim().ToLowerInvariant();
            if (value.Length == 0) return true;
            if (value is "localhost" or "loopback") return true;
            return IPAddress.TryParse(value, out var address) && IPAddress.IsLoopback(address);
        }

        private static string? Next(string[] args, ref int index)
            => index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal)
                ? args[++index]
                : null;
    }
}
