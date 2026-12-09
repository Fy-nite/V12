using System.Diagnostics;
using System.Text.Json;

namespace V12.MCP;

/// <summary>
/// One <c>%TEMP%/v12-mcp/probe-&lt;pid&gt;.json</c> record. The probe writes
/// this at startup so a client can find a running game without parsing logs.
/// </summary>
internal sealed class ProbeHandshake
{
    public string FilePath { get; init; } = "";
    public string Url { get; init; } = "";
    public string? LocalUrl { get; init; }
    public string Token { get; init; } = "";
    public bool ReadOnly { get; init; }
    public bool Tls { get; init; }
    public string? Certificate { get; init; }
    public string? CertificateSha256 { get; init; }
    public int Pid { get; init; }
    public string? Process { get; init; }
    public DateTimeOffset LastWrite { get; init; }

    public string Display => $"pid {Pid} {Process ?? "(process)"}  {Url}";
}

internal sealed class ProbeDiscoveryException : Exception
{
    public ProbeDiscoveryException(string message) : base(message) { }
}

/// <summary>
/// Finds the probe's handshake file and applies the matching rules the MCP
/// server documents: an explicit token wins, an explicit URL or PID narrows the
/// candidates, dead processes are ignored, and an ambiguous match is reported
/// instead of guessing.
/// </summary>
internal static class ProbeDiscovery
{
    public const string DirectoryName = "v12-mcp";

    public static string DirectoryPath => Path.Combine(Path.GetTempPath(), DirectoryName);

    public static ProbeHandshake Find(string? url, int? pid)
    {
        var (matches, total, stale) = Select(url, pid);

        if (matches.Count == 0)
            throw new ProbeDiscoveryException(NotFound(url, pid, total, stale));

        if (matches.Count > 1)
            throw new ProbeDiscoveryException(Ambiguous(matches));

        return matches[0];
    }

    public static ProbeHandshake? TryRefresh(string? url, int? pid)
    {
        var (matches, _, _) = Select(url, pid);
        return matches.Count == 1 ? matches[0] : null;
    }

    public static bool MatchesUrl(ProbeHandshake handshake, string url)
    {
        string wanted = NormalizeUrl(url);
        if (string.Equals(NormalizeUrl(handshake.Url), wanted, StringComparison.OrdinalIgnoreCase))
            return true;

        return !string.IsNullOrWhiteSpace(handshake.LocalUrl)
               && string.Equals(NormalizeUrl(handshake.LocalUrl), wanted, StringComparison.OrdinalIgnoreCase);
    }

    private static (List<ProbeHandshake> Matches, int Total, int Stale) Select(string? url, int? pid)
    {
        var all = ReadAll();

        var live = all.Where(IsAlive).ToList();
        int stale = all.Count - live.Count;

        IEnumerable<ProbeHandshake> filtered = live;
        if (pid is { } wantedPid)
            filtered = filtered.Where(h => h.Pid == wantedPid);

        if (!string.IsNullOrWhiteSpace(url))
            filtered = filtered.Where(h => MatchesUrl(h, url));

        return (filtered
            .OrderByDescending(h => h.LastWrite)
            .ToList(), all.Count, stale);
    }

    private static List<ProbeHandshake> ReadAll()
    {
        var results = new List<ProbeHandshake>();
        if (!Directory.Exists(DirectoryPath)) return results;

        foreach (string file in Directory.GetFiles(DirectoryPath, "probe-*.json"))
        {
            try
            {
                string json = File.ReadAllText(file);
                var dto = JsonSerializer.Deserialize<HandshakeDto>(json, JsonOptions);
                if (dto is null) continue;
                if (string.IsNullOrWhiteSpace(dto.Url) || string.IsNullOrWhiteSpace(dto.Token)) continue;
                if (dto.Pid <= 0) continue;
                if (!Uri.TryCreate(dto.Url, UriKind.Absolute, out var uri)) continue;

                results.Add(new ProbeHandshake
                {
                    FilePath = file,
                    Url = dto.Url,
                    LocalUrl = dto.LocalUrl,
                    Token = dto.Token,
                    ReadOnly = dto.ReadOnly,
                    Tls = dto.Tls || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase),
                    Certificate = dto.Certificate,
                    CertificateSha256 = dto.CertificateSha256,
                    Pid = dto.Pid,
                    Process = dto.Process,
                    LastWrite = File.GetLastWriteTimeUtc(file),
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (JsonException) { }
        }

        return results;
    }

    private static bool IsAlive(ProbeHandshake handshake)
    {
        try
        {
            using var process = Process.GetProcessById(handshake.Pid);
            if (process.HasExited) return false;

            // A live PID is not enough on Windows: it can be reused. The probe
            // records its own process name, so a mismatch means this file is a
            // tomb from an earlier run.
            if (!string.IsNullOrWhiteSpace(handshake.Process)
                && !string.Equals(process.ProcessName, handshake.Process, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch
        {
            // Do not hide a possibly valid probe because the OS refused to let
            // this process inspect it.
            return true;
        }
    }

    private static string NormalizeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url.Trim().TrimEnd('/');

        // localhost and 127.0.0.1 are the same probe for matching purposes.
        if (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return $"{uri.Scheme}://127.0.0.1:{uri.Port}";

        return uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
    }

    private static string NotFound(string? url, int? pid, int total, int stale)
    {
        string criteria = pid is { } wantedPid
            ? $"pid {wantedPid}"
            : string.IsNullOrWhiteSpace(url) ? "any running probe" : NormalizeUrl(url);

        string staleNote = stale > 0
            ? $" {stale} handshake file(s) were ignored because their process is gone."
            : "";

        return $"No live V12 probe handshake matched {criteria}. Looked in {DirectoryPath}." +
               staleNote +
               " Start the game with --mcp, or pass --token/V12_MCP_TOKEN and V12_MCP_URL explicitly. " +
               "A probe on another machine also needs its certificate via --cert/V12_MCP_CERT " +
               "(and V12_MCP_CERT_SHA256 for the pin).";
    }

    private static string Ambiguous(List<ProbeHandshake> matches)
    {
        string list = string.Join(
            Environment.NewLine,
            matches.Select(h => $"  {h.Display}  ({h.FilePath})"));

        return "More than one live V12 probe matched. Set V12_MCP_PID (or pass --pid) " +
               "and restart the MCP server to choose one:" +
               Environment.NewLine + list;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private sealed class HandshakeDto
    {
        public string? Url { get; set; }
        public string? LocalUrl { get; set; }
        public string? Token { get; set; }
        public bool ReadOnly { get; set; }
        public bool Tls { get; set; }
        public string? Certificate { get; set; }
        public string? CertificateSha256 { get; set; }
        public int Pid { get; set; }
        public string? Process { get; set; }
    }
}
