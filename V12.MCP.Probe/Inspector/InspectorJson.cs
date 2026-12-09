using System;
using System.Globalization;
using System.Text.Json;

namespace V12.MCP.Probe
{
    internal static class InspectorJson
    {
        public static string? String(JsonElement element, string name)
            => element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(name, out var value)
               && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        public static bool? Bool(JsonElement element, string name)
            => element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(name, out var value)
               && value.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? value.GetBoolean()
                : null;

        public static long? Long(JsonElement element, string name)
            => element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(name, out var value)
               && value.ValueKind == JsonValueKind.Number
               && value.TryGetInt64(out long number)
                ? number
                : null;

        public static int? Int(JsonElement element, string name)
            => Long(element, name) is { } value and <= int.MaxValue and >= int.MinValue
                ? (int)value
                : null;

        public static double? Double(JsonElement element, string name)
            => element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(name, out var value)
               && value.ValueKind == JsonValueKind.Number
                ? value.GetDouble()
                : null;

        public static JsonElement? Value(JsonElement element, string name)
            => element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(name, out var value)
                ? value
                : null;

        public static int Clamp(int value, int min, int max)
            => Math.Clamp(value, min, max);

        public static string Format(double value)
            => value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
