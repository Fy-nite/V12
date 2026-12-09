using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;

namespace V12.MCP;

/// <summary>Shared JSON settings for requests to the probe and tool output.</summary>
internal static class Wire
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
    };

    public static string Pretty(JsonElement element)
        => element.ValueKind == JsonValueKind.Undefined ? "" : JsonSerializer.Serialize(element, Indented);

    public static string? String(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static long Long(JsonElement element, string property, long fallback = 0)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt64()
            : fallback;

    public static double Number(JsonElement element, string property, double fallback = 0)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : fallback;

    /// <summary>
    /// Format command receipts, turning <c>accepted: false</c> into a tool error
    /// that names the op, request id and reason instead of returning an
    /// innocuous-looking JSON array.
    /// </summary>
    public static string Receipts(JsonElement element)
    {
        string text = Pretty(element);
        var failures = new List<string>();

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var receipt in element.EnumerateArray())
                AddFailure(receipt, failures);
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            AddFailure(element, failures);
        }

        if (failures.Count == 0)
            return text;

        throw new McpException(
            "V12 probe rejected the command: " +
            string.Join("; ", failures) +
            Environment.NewLine + text);
    }

    private static void AddFailure(JsonElement receipt, List<string> failures)
    {
        if (!receipt.TryGetProperty("accepted", out var accepted) || accepted.ValueKind != JsonValueKind.False)
            return;

        string op = String(receipt, "op") ?? "command";
        string requestId = String(receipt, "requestId") ?? "(unknown request id)";
        string error = String(receipt, "error") ?? "no reason was reported";
        failures.Add($"{op} {requestId}: {error}");
    }
}
