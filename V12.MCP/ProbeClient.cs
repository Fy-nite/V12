using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using ModelContextProtocol;

namespace V12.MCP;

/// <summary>
/// HTTP client for the in-game probe. Connection details come from the
/// environment so an MCP client config can be just a command plus, optionally,
/// two variables: <c>V12_MCP_URL</c> (default http://127.0.0.1:7420) and
/// <c>V12_MCP_TOKEN</c>. When no token is given, the client reads the probe's
/// per-process handshake file and pins its TLS certificate when the probe is on
/// the network.
/// </summary>
internal sealed class ProbeClient : IDisposable
{
    public static ProbeClient Current { get; private set; } = null!;

    public static void Configure(ProbeClient client) => Current = client;

    private HttpClient? _http;
    private HttpClientHandler? _handler;
    private string _baseUrl;
    private string _token;
    private string? _certificatePem;
    private string? _certificateSha256;
    private readonly bool _autoToken;
    private readonly string? _unavailableReason;
    private int? _pid;

    public string BaseUrl => _baseUrl;

    /// <summary>
    /// A client that starts successfully but reports a configuration or
    /// discovery failure on every call. Starting the MCP server anyway lets a
    /// client see the real reason (several probes, no handshake, bad cert) as a
    /// tool error instead of an opaque transport startup failure.
    /// </summary>
    public static ProbeClient Unavailable(string reason) => new(reason);

    private ProbeClient(string unavailableReason)
    {
        _unavailableReason = unavailableReason;
        _baseUrl = "(not configured)";
        _token = "";
        _autoToken = false;
    }

    private ProbeClient(
        string baseUrl,
        string token,
        string? certificatePem,
        string? certificateSha256,
        bool autoToken,
        int? pid)
    {
        _baseUrl = baseUrl.Trim().TrimEnd('/');
        _token = token.Trim();
        _certificatePem = certificatePem;
        _certificateSha256 = certificateSha256;
        _autoToken = autoToken;
        _pid = pid;
        BuildHttpClient();
    }

    public static ProbeClient FromEnvironment(string[] args)
    {
        string? url = Option(args, "--url") ?? Environment.GetEnvironmentVariable("V12_MCP_URL");
        string? token = Option(args, "--token") ?? Environment.GetEnvironmentVariable("V12_MCP_TOKEN");
        int? pid = TryInt(Option(args, "--pid") ?? Environment.GetEnvironmentVariable("V12_MCP_PID"));

        string? certificate = ReadCertificate(
            Option(args, "--cert") ?? Environment.GetEnvironmentVariable("V12_MCP_CERT"));
        string? certificateSha = NormalizeThumbprint(
            Environment.GetEnvironmentVariable("V12_MCP_CERT_SHA256"));

        if (certificate is not null && certificateSha is null)
            certificateSha = ComputeThumbprint(certificate);

        bool urlWasExplicit = !string.IsNullOrWhiteSpace(url);
        bool tokenWasExplicit = !string.IsNullOrWhiteSpace(token);

        if (!tokenWasExplicit)
        {
            // Automatic token discovery. An explicit URL or PID narrows the
            // candidates; with neither, exactly one live probe must exist.
            var handshake = ProbeDiscovery.Find(url, pid);

            if (!urlWasExplicit)
                url = handshake.LocalUrl ?? handshake.Url;

            token = handshake.Token;
            pid = handshake.Pid;
            certificate ??= handshake.Certificate;
            certificateSha ??= NormalizeThumbprint(handshake.CertificateSha256);

            return new ProbeClient(url!, token!.Trim(), certificate, certificateSha, autoToken: true, pid);
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            // An explicit token still lets the handshake select the port; the
            // token itself is never replaced.
            var handshake = ProbeDiscovery.TryRefresh(null, pid);
            if (handshake is not null)
            {
                url = handshake.LocalUrl ?? handshake.Url;
                certificate ??= handshake.Certificate;
                certificateSha ??= NormalizeThumbprint(handshake.CertificateSha256);
            }
        }

        url = string.IsNullOrWhiteSpace(url) ? "http://127.0.0.1:7420" : url;

        // An explicit token always wins. The handshake is still useful for the
        // pinning certificate of a TLS probe, but it never replaces the token.
        if (certificate is null
            && certificateSha is null
            && Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            && parsed.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            var handshake = ProbeDiscovery.TryRefresh(url, pid);
            if (handshake is not null)
            {
                certificate = handshake.Certificate;
                certificateSha = NormalizeThumbprint(handshake.CertificateSha256);
                pid ??= handshake.Pid;
            }
        }

        return new ProbeClient(url, token!.Trim(), certificate, certificateSha, autoToken: false, pid);
    }

    public Task<JsonElement> GetAsync(string path, CancellationToken cancellationToken)
        => SendAsync(HttpMethod.Get, path, null, cancellationToken);

    public Task<JsonElement> PostAsync(string path, object body, CancellationToken cancellationToken)
        => SendAsync(HttpMethod.Post, path, body, cancellationToken);

    /// <summary>Queue one scene command and return its receipt array.</summary>
    public Task<JsonElement> SendCommandAsync(object command, CancellationToken cancellationToken)
        => PostAsync("v1/commands", new { commands = new[] { command } }, cancellationToken);

    /// <summary>Queue several scene commands in one round trip.</summary>
    public Task<JsonElement> SendCommandsAsync(IEnumerable<object> commands, CancellationToken cancellationToken)
        => PostAsync("v1/commands", new { commands }, cancellationToken);

    private void BuildHttpClient()
    {
        var handler = new HttpClientHandler();

        if (!Uri.TryCreate(_baseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            handler.Dispose();
            throw new McpException(
                $"V12_MCP_URL '{_baseUrl}' is not a valid http or https URL.");
        }

        if (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            string? thumbprint = _certificateSha256 ?? ComputeThumbprint(_certificatePem);
            if (thumbprint is null)
            {
                handler.Dispose();
                throw new McpException(
                    $"The V12 probe at {_baseUrl} uses TLS, but no certificate was supplied. " +
                    "Start the MCP server from the probe's handshake file, or pass --cert/V12_MCP_CERT.");
            }

            _certificateSha256 = thumbprint;
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    certificate.GetCertHashString(HashAlgorithmName.SHA256),
                    thumbprint,
                    StringComparison.OrdinalIgnoreCase);
        }

        var http = new HttpClient(handler)
        {
            BaseAddress = new Uri(_baseUrl + "/"),
            Timeout = TimeSpan.FromSeconds(60),
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _token);

        _http?.Dispose();
        _handler?.Dispose();
        _http = http;
        _handler = handler;
    }

    private async Task<JsonElement> SendAsync(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken cancellationToken)
    {
        if (_unavailableReason is { } unavailable)
            throw new McpException(unavailable);

        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, path);

            if (body is not null)
            {
                request.Content = new StringContent(
                    JsonSerializer.Serialize(body, Wire.Options),
                    Encoding.UTF8,
                    "application/json");
            }

            HttpResponseMessage response;
            try
            {
                response = await _http!.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new McpException(
                    $"The V12 probe at {_baseUrl} did not answer within 60 seconds. " +
                    "The game may be blocked or the address may be wrong.");
            }
            catch (HttpRequestException ex) when (ex.InnerException is AuthenticationException)
            {
                throw new McpException(
                    $"TLS certificate check failed for the V12 probe at {_baseUrl}. " +
                    "The probe probably restarted with a new certificate, or the pin is stale. " +
                    "Clear V12_MCP_CERT_SHA256/--cert and reread the handshake.",
                    ex);
            }
            catch (HttpRequestException ex)
            {
                throw new McpException(
                    $"Cannot reach the V12 probe at {_baseUrl}. " +
                    "Start the game with --mcp and check V12_MCP_URL. " + ex.Message,
                    ex);
            }

            using (response)
            {
                string text = await response.Content
                    .ReadAsStringAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0 && _autoToken && TryRefreshToken())
                    continue;

                if (!response.IsSuccessStatusCode)
                    throw new McpException(DescribeFailure(response, text));

                if (string.IsNullOrWhiteSpace(text))
                    return default;

                try
                {
                    using var document = JsonDocument.Parse(text);
                    return document.RootElement.Clone();
                }
                catch (JsonException ex)
                {
                    throw new McpException(
                        $"The V12 probe returned invalid JSON from {path}: {ex.Message}",
                        ex);
                }
            }
        }
    }

    /// <summary>
    /// After a 401, reread the handshake once. A restarted game generates a new
    /// token, and the client should recover without the user digging through
    /// the temp folder. An explicit token is never replaced.
    /// </summary>
    private bool TryRefreshToken()
    {
        // Match the URL first: a restarted game usually keeps the port but gets
        // a new PID. If that fails, try the original PID in case the probe moved
        // to a different port.
        var handshake = ProbeDiscovery.TryRefresh(_baseUrl, null)
                        ?? (_pid is { } pid ? ProbeDiscovery.TryRefresh(null, pid) : null)
                        ?? ProbeDiscovery.TryRefresh(null, null);

        if (handshake is null)
            return false;

        string? refreshedCertificate = NormalizeThumbprint(handshake.CertificateSha256);
        if (refreshedCertificate is null && handshake.Certificate is not null)
            refreshedCertificate = ComputeThumbprint(handshake.Certificate);
        bool changed =
            !string.Equals(handshake.Token, _token, StringComparison.Ordinal)
            || !ProbeDiscovery.MatchesUrl(handshake, _baseUrl)
            || (refreshedCertificate is not null
                && !string.Equals(refreshedCertificate, _certificateSha256, StringComparison.OrdinalIgnoreCase));

        if (!changed)
            return false;

        if (!ProbeDiscovery.MatchesUrl(handshake, _baseUrl))
            _baseUrl = handshake.Url.TrimEnd('/');

        _token = handshake.Token;
        _pid = handshake.Pid;
        _certificatePem = handshake.Certificate ?? _certificatePem;
        _certificateSha256 = refreshedCertificate ?? _certificateSha256;
        BuildHttpClient();
        return true;
    }

    private static string DescribeFailure(HttpResponseMessage response, string text)
    {
        string? apiError = null;
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String)
            {
                apiError = error.GetString();
            }
        }
        catch (JsonException)
        {
            // Non-JSON error body; fall back to the text.
        }

        string reason = string.IsNullOrWhiteSpace(response.ReasonPhrase)
            ? ""
            : " " + response.ReasonPhrase.Trim();

        string detail = !string.IsNullOrWhiteSpace(apiError)
            ? apiError
            : string.IsNullOrWhiteSpace(text) ? "(empty response)" : text.Trim();

        string message = $"V12 probe returned {(int)response.StatusCode}{reason}: {detail}";

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            message += " If the game restarted, clear V12_MCP_TOKEN so the client reads the new " +
                       "handshake file, or restart the game with a fixed --mcp-token.";
        }

        return message;
    }

    private static string? ReadCertificate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        if (value.Contains("BEGIN CERTIFICATE", StringComparison.Ordinal)) return value;

        try
        {
            if (File.Exists(value)) return File.ReadAllText(value);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        throw new McpException($"The probe certificate file '{value}' does not exist.");
    }

    private static string? ComputeThumbprint(string? certificatePem)
    {
        if (string.IsNullOrWhiteSpace(certificatePem)) return null;

        try
        {
            using var certificate = X509Certificate2.CreateFromPem(certificatePem);
            return certificate.GetCertHashString(HashAlgorithmName.SHA256);
        }
        catch (CryptographicException ex)
        {
            throw new McpException("The supplied probe certificate is not a valid PEM certificate.", ex);
        }
        catch (ArgumentException ex)
        {
            throw new McpException("The supplied probe certificate is not a valid PEM certificate.", ex);
        }
    }

    private static string? NormalizeThumbprint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        char[] hex = value.Where(Uri.IsHexDigit).ToArray();
        if (hex.Length is 40 or 64)
            return new string(hex).ToUpperInvariant();

        return value.Trim().ToUpperInvariant();
    }

    private static int? TryInt(string? value)
        => int.TryParse(value, out int number) ? number : null;

    private static string? Option(string[] args, string name)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == name && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                return args[i + 1];

            if (args[i].StartsWith(name + "=", StringComparison.Ordinal))
                return args[i][(name.Length + 1)..];
        }
        return null;
    }

    public void Dispose()
    {
        _http?.Dispose();
        _handler?.Dispose();
        _http = null;
        _handler = null;
    }
}
