using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using V12.Core;
using V12.Core.Interfaces.Renderer;
using V12.Core.Introspection;

namespace V12.MCP.Probe
{
    /// <summary>
    /// A deliberately small HTTP/1.1 listener over <see cref="TcpListener"/>.
    ///
    /// <para>
    /// Not <c>HttpListener</c> and not Kestrel: HttpListener needs a URL ACL on
    /// Windows for non-elevated processes, and Kestrel needs the ASP.NET shared
    /// framework which a Godot game does not ship. A game process only has to
    /// answer a handful of JSON routes, and every read/write goes straight
    /// through <see cref="SceneIntrospection"/>, which is the part that has to be
    /// correct.
    /// </para>
    ///
    /// <para>
    /// A network bind is wrapped in TLS with a per-process self-signed
    /// certificate. The certificate is public material: it is written to the
    /// handshake file so a client can pin it instead of trusting a CA it has
    /// never heard of. The token never crosses the LAN in clear text.
    /// </para>
    /// </summary>
    internal sealed class ProbeServer : IDisposable
    {
        private const string AuthScheme = "Bearer ";

        private readonly GameRoot _root;
        private readonly ProbeOptions _options;
        private readonly TcpListener _listener;
        private readonly InspectorService _inspector;
        private readonly CancellationTokenSource _cts = new();
        private X509Certificate2? _certificate;
        private int _port;

        public ProbeServer(GameRoot root, ProbeOptions options)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _listener = new TcpListener(ResolveBind(options.Bind), options.Port);
            _inspector = new InspectorService(root, options);
        }

        public bool Tls => _options.Tls;

        /// <summary>Advertised URL, using a reachable LAN address for a wildcard bind.</summary>
        public string Url => $"{Scheme}://{FormatHost(AdvertisedHost())}:{_port}/";

        /// <summary>Loopback URL, so a local client does not have to route through the LAN address.</summary>
        public string LocalUrl
        {
            get
            {
                string bind = (_options.Bind ?? "").Trim().ToLowerInvariant();

                // A specific interface is only reachable on that address; the
                // advertised URL is already the right one for a local client.
                if (bind is not ("any" or "*" or "0.0.0.0" or "::" or "localhost"))
                {
                    if (!IPAddress.TryParse(bind, out var bound) || !IPAddress.IsLoopback(bound))
                        return Url;
                }

                bool ipv6 = bind is "::" or "::1";
                return $"{Scheme}://{FormatHost(ipv6 ? "::1" : "127.0.0.1")}:{_port}/";
            }
        }

        /// <summary>Public half of the TLS certificate in PEM form, for client pinning.</summary>
        public string? CertificatePem => _certificate?.ExportCertificatePem();

        /// <summary>SHA-256 certificate hash, for client pinning.</summary>
        public string? CertificateSha256 => _certificate?.GetCertHashString(HashAlgorithmName.SHA256);

        private string Scheme => _options.Tls ? "https" : "http";

        public bool Start()
        {
            if (_options.ValidationError is { } validationError)
            {
                GameRoot.Log.Error("MCP probe refused to start: {Error}", validationError);
                Console.Error.WriteLine($"[V12.MCP.Probe] {validationError}");
                return false;
            }

            if (_options.Tls)
            {
                _certificate = CreateCertificate();
                if (_certificate is null)
                    return false;
            }

            try
            {
                _listener.Start();
            }
            catch (Exception ex)
            {
                GameRoot.Log.Error(ex, "MCP probe could not bind {Bind}:{Port}", _options.Bind, _options.Port);
                Console.Error.WriteLine($"[V12.MCP.Probe] could not bind {_options.Bind}:{_options.Port}: {ex.Message}");
                _certificate?.Dispose();
                _certificate = null;
                return false;
            }

            _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoopAsync);
            return true;
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            _cts.Dispose();
            _inspector.Dispose();
            _certificate?.Dispose();
            _certificate = null;
        }

        private static IPAddress ResolveBind(string bind)
        {
            bind = (bind ?? "").Trim();
            string value = bind.ToLowerInvariant();
            switch (value)
            {
                case "localhost":
                    return IPAddress.Loopback;
                case "any":
                case "*":
                case "0.0.0.0":
                    return IPAddress.Any;
                case "::":
                    return IPAddress.IPv6Any;
                case "::1":
                    return IPAddress.IPv6Loopback;
            }

            if (IPAddress.TryParse(bind, out var address))
                return address;

            try
            {
                var addresses = Dns.GetHostAddresses(bind);
                if (addresses.Length > 0)
                    return addresses[0];
            }
            catch (SocketException) { }
            catch (ArgumentException) { }

            return IPAddress.Loopback;
        }

        private string AdvertisedHost()
        {
            string bind = (_options.Bind ?? "").Trim();
            if (string.IsNullOrEmpty(bind)) return "127.0.0.1";
            if (bind is "localhost" or "loopback") return "127.0.0.1";

            if (IPAddress.TryParse(bind, out var address))
            {
                if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
                    return LanAddress();
                return bind;
            }

            return bind is "any" or "*" or "0.0.0.0" or "::" ? LanAddress() : bind;
        }

        private static string LanAddress()
        {
            try
            {
                string? best = null;
                int bestScore = int.MaxValue;

                foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (adapter.OperationalStatus != OperationalStatus.Up) continue;
                    if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                    foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                    {
                        var candidate = unicast.Address;
                        if (candidate.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (IPAddress.IsLoopback(candidate)) continue;
                        if (IsLinkLocal(candidate)) continue;

                        int score = AddressScore(candidate);
                        if (score >= bestScore) continue;

                        best = candidate.ToString();
                        bestScore = score;
                    }
                }

                if (best is not null)
                    return best;
            }
            catch
            {
                // Fall through to loopback; the probe still works locally.
            }

            return "127.0.0.1";
        }

        /// <summary>Prefer a normal private LAN address over a VPN or CGNAT one
        /// when the probe advertises a wildcard bind.</summary>
        private static int AddressScore(IPAddress address)
        {
            byte[] bytes = address.GetAddressBytes();
            if (bytes[0] == 192 && bytes[1] == 168) return 0;
            if (bytes[0] == 10) return 1;
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return 2;
            if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) return 4;
            return 3;
        }

        private static bool IsLinkLocal(IPAddress address)
        {
            byte[] bytes = address.GetAddressBytes();
            return bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254;
        }

        private static string FormatHost(string host)
            => host.Contains(':') ? $"[{host}]" : host;

        private static X509Certificate2? CreateCertificate()
        {
            try
            {
                using var rsa = RSA.Create(2048);
                var request = new CertificateRequest(
                    "CN=V12 MCP Probe",
                    rsa,
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1);

                var names = new SubjectAlternativeNameBuilder();
                names.AddDnsName("localhost");
                if (!string.IsNullOrWhiteSpace(Environment.MachineName))
                {
                    try { names.AddDnsName(Environment.MachineName); }
                    catch (ArgumentException) { }
                }
                names.AddIpAddress(IPAddress.Loopback);
                names.AddIpAddress(IPAddress.IPv6Loopback);
                try
                {
                    foreach (var address in LocalAddresses())
                        names.AddIpAddress(address);
                }
                catch
                {
                    // The loopback SANs are enough for a local client; a
                    // network adapter query failing should not disable TLS.
                }

                request.CertificateExtensions.Add(names.Build());
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
                request.CertificateExtensions.Add(new X509KeyUsageExtension(
                    X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                    critical: false));
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                    new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") },
                    critical: false));

                using var created = request.CreateSelfSigned(
                    DateTimeOffset.UtcNow.AddDays(-1),
                    DateTimeOffset.UtcNow.AddYears(1));

                // SslStream on Windows wants a certificate with a usable private
                // key handle. Round-tripping the ephemeral key through PKCS#12 is
                // the portable way to get one.
                byte[] pfx = created.Export(X509ContentType.Pfx);
                var loaded = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable);
                if (loaded.HasPrivateKey)
                    return loaded;

                loaded.Dispose();
                throw new CryptographicException("the generated certificate has no private key");
            }
            catch (Exception ex)
            {
                GameRoot.Log.Error(ex, "MCP probe could not create its TLS certificate");
                Console.Error.WriteLine($"[V12.MCP.Probe] TLS certificate creation failed: {ex.Message}");
                return null;
            }
        }

        private static IEnumerable<IPAddress> LocalAddresses()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up) continue;
                if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                {
                    var address = unicast.Address;
                    if (address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(address) || IsLinkLocal(address)) continue;
                    if (seen.Add(address.ToString())) yield return address;
                }
            }
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) when (_cts.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    GameRoot.Log.Warning(ex, "MCP probe accept failed");
                    continue;
                }

                _ = Task.Run(() => HandleClientAsync(client));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                client.NoDelay = true;

                try
                {
                    using Stream stream = client.GetStream();

                    if (_certificate is null)
                    {
                        await HandleStreamAsync(stream).ConfigureAwait(false);
                        return;
                    }

                    using var tls = new SslStream(stream, leaveInnerStreamOpen: false);
                    var settings = new SslServerAuthenticationOptions
                    {
                        ServerCertificate = _certificate,
                        ClientCertificateRequired = false,
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    };

                    await tls.AuthenticateAsServerAsync(settings, _cts.Token).ConfigureAwait(false);
                    await HandleStreamAsync(tls).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (IOException) { }
                catch (AuthenticationException ex)
                {
                    GameRoot.Log.Warning(ex, "MCP probe TLS handshake failed");
                }
                catch (Exception ex)
                {
                    GameRoot.Log.Warning(ex, "MCP probe request failed");
                }
            }
        }

        private async Task HandleStreamAsync(Stream stream)
        {
            var request = await ReadRequestAsync(stream, _cts.Token).ConfigureAwait(false);
            if (request is null) return;

            var (status, body) = await RouteAsync(request).ConfigureAwait(false);
            string json = JsonSerializer.Serialize(body ?? new { }, body?.GetType() ?? typeof(object), ProbeJson.Options);
            await WriteAsync(stream, status, json, _cts.Token).ConfigureAwait(false);
        }

        // ── routing ─────────────────────────────────────────────────────

        private async Task<(int Status, object? Body)> RouteAsync(HttpRequest request)
        {
            if (request.Method == "GET" && request.Path == "/v1/health")
            {
                return (200, new
                {
                    ok = true,
                    pid = Environment.ProcessId,
                    port = _port,
                    readOnly = _options.ReadOnly,
                    tls = _options.Tls,
                    worlds = _root.WorldSessions.Count,
                    paused = _root.SimulationPaused,
                    tick = _root.SimulationTick,
                });
            }

            if (!Authorized(request))
                return (401, new { error = "missing or invalid bearer token" });

            try
            {
                if (request.Method == "GET" && request.Path == "/v1/worlds")
                {
                    var snapshot = await SnapshotAsync().ConfigureAwait(false);
                    return (200, snapshot.Worlds);
                }

                if (request.Method == "GET" && request.Path == "/v1/modules")
                    return (200, _root.Modules.Diagnostics);

                if (request.Method == "GET" && request.Path == "/v1/mods")
                {
                    var mods = _root.Registry.Get<V12.Core.Mods.IModHost>("Mods");
                    return (200, mods?.Mods ?? Array.Empty<V12.Core.Mods.ModInfo>());
                }

                if (request.Method == "GET" && request.Path == "/v1/snapshot")
                {
                    if (request.Query.TryGetValue("kind", out var filterKind)
                        && !string.IsNullOrWhiteSpace(filterKind)
                        && !IsKnownKind(filterKind))
                    {
                        return (400, new
                        {
                            error = $"unknown kind '{filterKind}'; supported: light, mesh, camera",
                        });
                    }

                    var snapshot = await SnapshotAsync().ConfigureAwait(false);
                    return (200, Shape(snapshot, request));
                }

                if (request.Method == "GET" && request.Path == "/v1/journal")
                {
                    int take = TryInt(request, "take") ?? 50;
                    return (200, _root.Introspection.RecentJournal(Math.Clamp(take, 0, 1024)));
                }

                if (request.Method == "GET" && request.Path.StartsWith("/v1/receipts/", StringComparison.Ordinal))
                {
                    string id = request.Path["/v1/receipts/".Length..];
                    return _root.Introspection.TryGetReceipt(id, out var receipt)
                        ? (200, receipt)
                        : (404, new
                        {
                            error = $"no receipt for request id '{id}'. " +
                                    $"The probe keeps the last {SceneIntrospection.ReceiptHistory} receipts.",
                        });
                }

                if (request.Method == "GET" && request.Path.StartsWith("/v1/element/", StringComparison.Ordinal))
                {
                    string idText = request.Path["/v1/element/".Length..];
                    if (!long.TryParse(idText, out long elementId))
                        return (400, new { error = "element id must be an integer" });

                    var snapshot = await SnapshotAsync().ConfigureAwait(false);
                    var element = snapshot.Elements.FirstOrDefault(e => e.Id == elementId);
                    if (element is null)
                        return (404, new { error = $"element {elementId} was not found" });

                    var (includeComponents, typesOnly) = ComponentShape(request);
                    return (200, ShapeElement(element, includeComponents, typesOnly, IncludeFull(request)));
                }

                if (request.Method == "POST" && request.Path == "/v1/commands")
                    return await ApplyCommandsAsync(request).ConfigureAwait(false);

                if (request.Path.StartsWith("/v1/inspector", StringComparison.OrdinalIgnoreCase)
                    && await _inspector.RouteAsync(
                        request.Method,
                        request.Path,
                        request.Query,
                        request.Body).ConfigureAwait(false) is { } inspectorResult)
                {
                    return inspectorResult;
                }

                return (404, new { error = $"unknown route {request.Method} {request.Path}" });
            }
            catch (TimeoutException ex)
            {
                return (504, new { error = ex.Message, pending = _root.Introspection.PendingCount });
            }
            catch (JsonException ex)
            {
                return (400, new { error = "invalid JSON: " + ex.Message });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                GameRoot.Log.Error(ex, "MCP probe route {Method} {Path} failed", request.Method, request.Path);
                return (500, new { error = ex.GetBaseException().Message });
            }
        }

        private async Task<(int Status, object? Body)> ApplyCommandsAsync(HttpRequest request)
        {
            if (_options.ReadOnly)
            {
                return (403, new
                {
                    error = "probe is running in read-only mode (--mcp-readonly); " +
                            "restart the game without that switch to write",
                });
            }

            var commands = ParseCommands(request.Body);
            if (commands.Count == 0)
                return (400, new { error = "no commands in the request body" });

            var tasks = new List<Task<CommandReceipt>>(commands.Count);
            foreach (var command in commands)
                tasks.Add(_root.Introspection.Enqueue(command));

            var all = Task.WhenAll(tasks);
            if (await Task.WhenAny(all, Task.Delay(_options.CommandTimeout)).ConfigureAwait(false) != all)
            {
                return (504, new
                {
                    error = $"commands were queued but did not drain within {_options.CommandTimeout.TotalMilliseconds:0}ms; " +
                            "the game is paused on a non-ticking thread or blocked",
                    pending = _root.Introspection.PendingCount,
                    requestIds = commands.Select(c => c.RequestId).ToArray(),
                });
            }

            return (200, await all.ConfigureAwait(false));
        }

        private static List<SceneCommand> ParseCommands(byte[] body)
        {
            var commands = new List<SceneCommand>();
            if (body.Length == 0) return commands;

            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                    if (item.Deserialize<SceneCommand>(ProbeJson.Options) is { } command) commands.Add(command);
            }
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("commands", out var list))
            {
                foreach (var item in list.EnumerateArray())
                    if (item.Deserialize<SceneCommand>(ProbeJson.Options) is { } command) commands.Add(command);
            }
            else if (root.Deserialize<SceneCommand>(ProbeJson.Options) is { } single)
            {
                commands.Add(single);
            }

            return commands;
        }

        private async Task<WorldSnapshot> SnapshotAsync()
            => await _root.Introspection
                .RequestSnapshotAsync(_options.SnapshotTimeout)
                .ConfigureAwait(false);

        private static object Shape(WorldSnapshot snapshot, HttpRequest request)
        {
            var (includeComponents, typesOnly) = ComponentShape(request);
            bool includeFull = IncludeFull(request);

            IEnumerable<ElementSnapshot> elements = snapshot.Elements;

            if (TryInt(request, "depth") is { } maxDepth)
                elements = elements.Where(e => e.Depth <= maxDepth);

            if (request.Query.TryGetValue("name", out var name) && !string.IsNullOrWhiteSpace(name))
                elements = elements.Where(e => e.Name?.Contains(name, StringComparison.OrdinalIgnoreCase) == true);

            if (request.Query.TryGetValue("component", out var component) && !string.IsNullOrWhiteSpace(component))
            {
                elements = elements.Where(e => e.Components.Any(c =>
                    string.Equals(c.Type, component, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c.FullType, component, StringComparison.OrdinalIgnoreCase)));
            }

            if (request.Query.TryGetValue("kind", out var kind) && !string.IsNullOrWhiteSpace(kind))
                elements = elements.Where(e => e.Components.Any(c => MatchesKind(c, kind)));

            if (request.Query.TryGetValue("active", out var activeText) && bool.TryParse(activeText, out bool active))
                elements = elements.Where(e => e.Active == active);

            if (TryInt(request, "limit") is { } limit)
                elements = elements.Take(limit);

            var shaped = elements
                .Select(e => ShapeElement(e, includeComponents, typesOnly, includeFull))
                .ToList();

            return new
            {
                sequence = snapshot.Sequence,
                tick = snapshot.Tick,
                simulationTime = snapshot.SimulationTime,
                paused = snapshot.Paused,
                worlds = snapshot.Worlds,
                elements = shaped,
            };
        }

        /// <summary>
        /// The compact shape omits the 4x4 world matrix, which is derivable from
        /// the local TRS and the parent chain and doubles the size of a snapshot.
        /// <c>full=true</c> includes it. An empty <c>uid</c> is omitted entirely:
        /// most elements are intentionally unpinned and are addressed by id.
        /// <c>components=types</c> keeps the component identity without the
        /// property bags, which is all a tree or a list needs.
        /// </summary>
        private static Dictionary<string, object?> ShapeElement(
            ElementSnapshot element,
            bool includeComponents,
            bool typesOnly,
            bool includeFull)
            => SceneShaper.Element(element, includeComponents, typesOnly, includeFull);

        private static bool MatchesKind(ComponentSnapshot component, string kind)
        {
            if (kind.Equals("light", StringComparison.OrdinalIgnoreCase))
                return component.Type.EndsWith("LightComponent", StringComparison.OrdinalIgnoreCase);

            if (kind.Equals("mesh", StringComparison.OrdinalIgnoreCase))
                return component.Type.Equals("MeshComponent", StringComparison.OrdinalIgnoreCase);

            if (kind.Equals("camera", StringComparison.OrdinalIgnoreCase))
                return component.Type.Contains("Camera", StringComparison.OrdinalIgnoreCase);

            return false;
        }

        private static bool IsKnownKind(string kind)
            => kind.Equals("light", StringComparison.OrdinalIgnoreCase)
               || kind.Equals("mesh", StringComparison.OrdinalIgnoreCase)
               || kind.Equals("camera", StringComparison.OrdinalIgnoreCase);

        private static int? TryInt(HttpRequest request, string key)
            => request.Query.TryGetValue(key, out var text) && int.TryParse(text, out int value) ? value : null;

        private static (bool Include, bool TypesOnly) ComponentShape(HttpRequest request)
        {
            if (!request.Query.TryGetValue("components", out var value))
                return (true, false);

            if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase))
                return (false, false);

            if (string.Equals(value, "types", StringComparison.OrdinalIgnoreCase))
                return (true, true);

            return (true, false);
        }

        private static bool IncludeFull(HttpRequest request)
            => request.Query.TryGetValue("full", out var value)
               && bool.TryParse(value, out bool full)
               && full;

        private bool Authorized(HttpRequest request)
        {
            if (!request.Headers.TryGetValue("Authorization", out var header)
                || !header.StartsWith(AuthScheme, StringComparison.OrdinalIgnoreCase))
                return false;

            string provided = header[AuthScheme.Length..].Trim();
            byte[] expected = Encoding.UTF8.GetBytes(_options.Token);
            byte[] actual = Encoding.UTF8.GetBytes(provided);

            // Fixed-time comparison: a local process should not be able to
            // discover the token one character at a time.
            return expected.Length == actual.Length
                   && CryptographicOperations.FixedTimeEquals(expected, actual);
        }

        // ── wire ────────────────────────────────────────────────────────

        private sealed class HttpRequest
        {
            public string Method = "";
            public string Path = "/";
            public Dictionary<string, string> Query = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
            public byte[] Body = Array.Empty<byte>();
        }

        private static async Task<HttpRequest?> ReadRequestAsync(Stream stream, CancellationToken ct)
        {
            var buffer = new byte[16 * 1024];
            using var accumulated = new MemoryStream();
            int headerEnd = -1;

            while (headerEnd < 0)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                if (read <= 0) return null;

                accumulated.Write(buffer, 0, read);
                if (accumulated.Length > 1024 * 1024) return null;

                headerEnd = FindHeaderEnd(accumulated.GetBuffer(), (int)accumulated.Length);
            }

            byte[] raw = accumulated.GetBuffer();
            string headerText = Encoding.ASCII.GetString(raw, 0, headerEnd);
            string[] lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return null;

            string[] parts = lines[0].Split(' ', 3);
            if (parts.Length < 2) return null;

            var request = new HttpRequest { Method = parts[0].ToUpperInvariant() };

            string target = parts[1];
            int queryStart = target.IndexOf('?');
            request.Path = (queryStart >= 0 ? target[..queryStart] : target).TrimEnd('/');
            if (string.IsNullOrEmpty(request.Path)) request.Path = "/";
            if (queryStart >= 0) ParseQuery(target[(queryStart + 1)..], request.Query);

            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                request.Headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
            }

            int contentLength = 0;
            if (request.Headers.TryGetValue("Content-Length", out var lengthText))
                int.TryParse(lengthText, out contentLength);

            if (contentLength <= 0)
                return request;

            if (contentLength > 16 * 1024 * 1024) return null;

            var body = new byte[contentLength];
            int bodyStart = headerEnd + 4;
            int already = Math.Min((int)accumulated.Length - bodyStart, contentLength);
            if (already > 0)
                Array.Copy(raw, bodyStart, body, 0, already);

            int received = already;
            while (received < contentLength)
            {
                int read = await stream.ReadAsync(body.AsMemory(received, contentLength - received), ct).ConfigureAwait(false);
                if (read <= 0) break;
                received += read;
            }

            request.Body = received == contentLength ? body : body[..received];
            return request;
        }

        private static int FindHeaderEnd(byte[] buffer, int length)
        {
            var terminator = "\r\n\r\n"u8;
            for (int i = 0; i + terminator.Length <= length; i++)
            {
                if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                    return i;
            }
            return -1;
        }

        private static void ParseQuery(string query, Dictionary<string, string> into)
        {
            foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = pair.IndexOf('=');
                string key = equals >= 0 ? pair[..equals] : pair;
                string value = equals >= 0 ? pair[(equals + 1)..] : "";
                if (key.Length == 0) continue;
                into[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value);
            }
        }

        private static async Task WriteAsync(Stream stream, int status, string json, CancellationToken ct)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            string head =
                $"HTTP/1.1 {status} {Reason(status)}\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                "Cache-Control: no-store\r\n" +
                "Server: V12.MCP.Probe/1\r\n" +
                "Connection: close\r\n\r\n";

            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct).ConfigureAwait(false);
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        private static string Reason(int status) => status switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            405 => "Method Not Allowed",
            500 => "Internal Server Error",
            504 => "Gateway Timeout",
            _ => "Error",
        };
    }

    /// <summary>One serializer configuration shared by every response.</summary>
    internal static class ProbeJson
    {
        public static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            IncludeFields = true,
            Converters =
            {
                new SnapshotValueJsonConverter(),
                new JsonStringEnumConverter(JsonNamingPolicy.CamelCase),
            },
        };
    }
}
