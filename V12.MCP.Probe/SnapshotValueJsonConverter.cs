using System;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using V12.Core.Introspection;

namespace V12.MCP.Probe
{
    /// <summary>
    /// Writes snapshot values as plain JSON where the type is obvious:
    /// <c>"Shape": "Box"</c>, <c>"IsTrigger": false</c>, <c>"Width": 1</c>.
    /// Structured shapes stay explicit for values where a bare primitive would
    /// be ambiguous: vectors/quaternions, references and collection counts.
    ///
    /// <para>
    /// Reads both the compact form and the original <c>{kind, flag, number,
    /// text}</c> form, so existing command clients and journals keep working.
    /// </para>
    /// </summary>
    internal sealed class SnapshotValueJsonConverter : JsonConverter<SnapshotValue>
    {
        public override SnapshotValue Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            return ReadElement(document.RootElement);
        }

        public override void Write(
            Utf8JsonWriter writer,
            SnapshotValue value,
            JsonSerializerOptions options)
        {
            switch (value.Kind)
            {
                case SnapshotKind.Null:
                    writer.WriteNullValue();
                    break;

                case SnapshotKind.Bool:
                    writer.WriteBooleanValue(value.Flag);
                    break;

                case SnapshotKind.Integer:
                    writer.WriteNumberValue((long)value.Number);
                    break;

                case SnapshotKind.Float:
                    writer.WriteNumberValue(value.Number);
                    break;

                case SnapshotKind.Text:
                    writer.WriteStringValue(value.Text ?? "");
                    break;

                case SnapshotKind.Vector3:
                    writer.WriteStartObject();
                    writer.WriteNumber("x", value.Vector.X);
                    writer.WriteNumber("y", value.Vector.Y);
                    writer.WriteNumber("z", value.Vector.Z);
                    writer.WriteEndObject();
                    break;

                case SnapshotKind.Quaternion:
                    writer.WriteStartObject();
                    writer.WriteNumber("x", value.Rotation.X);
                    writer.WriteNumber("y", value.Rotation.Y);
                    writer.WriteNumber("z", value.Rotation.Z);
                    writer.WriteNumber("w", value.Rotation.W);
                    writer.WriteEndObject();
                    break;

                case SnapshotKind.Color:
                    writer.WriteStartObject();
                    writer.WriteString("color", $"#{unchecked((uint)(long)value.Number):X8}");
                    writer.WriteEndObject();
                    break;

                case SnapshotKind.Reference:
                    writer.WriteStartObject();
                    writer.WriteNumber(
                        string.IsNullOrWhiteSpace(value.Text) ? "reference" : value.Text!,
                        (long)value.Number);
                    writer.WriteEndObject();
                    break;

                case SnapshotKind.List:
                    writer.WriteStartObject();
                    writer.WriteNumber("list", (long)value.Number);
                    writer.WriteEndObject();
                    break;

                default:
                    writer.WriteNullValue();
                    break;
            }
        }

        private static SnapshotValue ReadElement(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Null:
                case JsonValueKind.Undefined:
                    return SnapshotValue.Null;

                case JsonValueKind.True:
                    return SnapshotValue.From(true);

                case JsonValueKind.False:
                    return SnapshotValue.From(false);

                case JsonValueKind.String:
                    return SnapshotValue.FromText(element.GetString());

                case JsonValueKind.Number:
                    return element.TryGetInt64(out long integer)
                        ? SnapshotValue.FromInteger(integer)
                        : SnapshotValue.FromFloat(element.GetDouble());

                case JsonValueKind.Array:
                    return SnapshotValue.FromList(element.GetArrayLength());

                case JsonValueKind.Object:
                    return ReadObject(element);

                default:
                    return SnapshotValue.Null;
            }
        }

        private static SnapshotValue ReadObject(JsonElement element)
        {
            if (element.TryGetProperty("kind", out var kindElement)
                && kindElement.ValueKind == JsonValueKind.String
                && Enum.TryParse<SnapshotKind>(kindElement.GetString(), ignoreCase: true, out var kind))
            {
                return ReadLegacy(element, kind);
            }

            // Compact vector/quaternion: x/y/z, with w adding the rotation.
            if (element.TryGetProperty("x", out _)
                && element.TryGetProperty("y", out _)
                && element.TryGetProperty("z", out _))
            {
                if (element.TryGetProperty("w", out var w) && w.ValueKind == JsonValueKind.Number)
                    return SnapshotValue.FromRotation(ReadQuaternion(element));

                return SnapshotValue.FromVector(ReadVector(element));
            }

            // Compact reference: {"element": 42} or {"component": 7}.
            foreach (string name in new[] { "element", "component", "reference" })
            {
                if (element.TryGetProperty(name, out var id) && id.ValueKind == JsonValueKind.Number)
                    return SnapshotValue.FromReference(name, id.GetInt64());
            }

            if (element.TryGetProperty("type", out var type)
                && type.ValueKind == JsonValueKind.String
                && element.TryGetProperty("id", out var typedId)
                && typedId.ValueKind == JsonValueKind.Number)
            {
                return SnapshotValue.FromReference(type.GetString() ?? "reference", typedId.GetInt64());
            }

            // Compact collection: {"list": 48}.
            if (element.TryGetProperty("list", out var list))
            {
                if (list.ValueKind == JsonValueKind.Array)
                    return SnapshotValue.FromList(list.GetArrayLength());

                if (list.ValueKind == JsonValueKind.Number)
                    return SnapshotValue.FromList((int)list.GetDouble());
            }

            // Compact color: {"color": "#AARRGGBB"}.
            if (element.TryGetProperty("color", out var color)
                && color.ValueKind == JsonValueKind.String
                && TryParseColor(color.GetString(), out uint argb))
            {
                // SnapshotValue stores the packed value as a double but its
                // formatter casts through int, so keep the signed ARGB value.
                return new SnapshotValue(SnapshotKind.Color, number: unchecked((int)argb));
            }

            throw new JsonException("Snapshot value object has no recognized shape.");
        }

        private static bool TryParseColor(string? text, out uint argb)
        {
            argb = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;

            string hex = text.Trim().TrimStart('#');
            if (hex.Length == 6) hex = "FF" + hex;
            if (hex.Length != 8) return false;

            return uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out argb);
        }

        private static SnapshotValue ReadLegacy(JsonElement element, SnapshotKind kind)
        {
            switch (kind)
            {
                case SnapshotKind.Null:
                    return SnapshotValue.Null;

                case SnapshotKind.Bool:
                    return SnapshotValue.From(Flag(element, "flag"));

                case SnapshotKind.Integer:
                    return SnapshotValue.FromInteger((long)Number(element, "number"));

                case SnapshotKind.Float:
                    return SnapshotValue.FromFloat(Number(element, "number"));

                case SnapshotKind.Text:
                    return SnapshotValue.FromText(Text(element, "text"));

                case SnapshotKind.Vector3:
                    return SnapshotValue.FromVector(
                        element.TryGetProperty("vector", out var vector) && vector.ValueKind == JsonValueKind.Object
                            ? ReadVector(vector)
                            : ReadVector(element));

                case SnapshotKind.Quaternion:
                    return SnapshotValue.FromRotation(
                        element.TryGetProperty("rotation", out var rotation) && rotation.ValueKind == JsonValueKind.Object
                            ? ReadQuaternion(rotation)
                            : ReadQuaternion(element));

                case SnapshotKind.Color:
                    if (element.TryGetProperty("number", out var color) && color.ValueKind == JsonValueKind.Number)
                        return new SnapshotValue(SnapshotKind.Color, number: color.GetDouble());

                    return SnapshotValue.FromText(Text(element, "text"));

                case SnapshotKind.Reference:
                    return SnapshotValue.FromReference(
                        Text(element, "text") ?? "reference",
                        (long)Number(element, "number"));

                case SnapshotKind.List:
                    return SnapshotValue.FromList((int)Number(element, "number"));

                default:
                    return SnapshotValue.Null;
            }
        }

        private static Vector3 ReadVector(JsonElement element)
            => new(
                (float)Number(element, "x"),
                (float)Number(element, "y"),
                (float)Number(element, "z"));

        private static Quaternion ReadQuaternion(JsonElement element)
            => new(
                (float)Number(element, "x"),
                (float)Number(element, "y"),
                (float)Number(element, "z"),
                (float)Number(element, "w", 1));

        private static double Number(JsonElement element, string name, double fallback = 0)
            => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
                ? value.GetDouble()
                : fallback;

        private static bool Flag(JsonElement element, string name, bool fallback = false)
            => element.TryGetProperty(name, out var value)
               && value.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? value.GetBoolean()
                : fallback;

        private static string? Text(JsonElement element, string name)
            => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }
}
