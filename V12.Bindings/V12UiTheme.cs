using System.Drawing;
using Contract.Compiler.StandardLibrary;
using ObjektRT.Core.Attributes;

namespace V12.Bindings
{
    /// <summary>
    /// Small palette bridge for the global Origami theme used by engine widgets
    /// (the Origami file dialog, context menus, etc.). Contract shells cannot
    /// reference Origami directly because it is not loaded when a module's
    /// assembly references are resolved, so they recolour it through these
    /// methods instead. Colours are hex strings: "RRGGBB" or "AARRGGBB".
    /// Layout, metrics and fonts are untouched.
    /// </summary>
    [ClassBinding("V12.UiTheme")]
    public static class V12UiTheme
    {
        [MethodBinding]
        public static bool SetOrigamiRamp(string name, string c100, string c200, string c300,
            string c400, string c500, string c600, string c700)
        {
            var theme = global::Prowl.OrigamiUI.Origami.Root;
            if (theme == null) return false;

            global::Prowl.OrigamiUI.OrigamiRamp ramp;
            switch ((name ?? "").Trim().ToLowerInvariant())
            {
                case "neutral": ramp = theme.Neutral; break;
                case "primary": ramp = theme.Primary; break;
                case "blue": ramp = theme.Blue; break;
                case "red": ramp = theme.Red; break;
                case "green": ramp = theme.Green; break;
                case "amber": ramp = theme.Amber; break;
                case "ink": ramp = theme.Ink; break;
                default: return false;
            }
            if (ramp == null) return false;

            if (!TryColor(c100, out var a)) return false;
            if (!TryColor(c200, out var b)) return false;
            if (!TryColor(c300, out var c)) return false;
            if (!TryColor(c400, out var d)) return false;
            if (!TryColor(c500, out var e)) return false;
            if (!TryColor(c600, out var f)) return false;
            if (!TryColor(c700, out var g)) return false;

            ramp.C100 = a; ramp.C200 = b; ramp.C300 = c; ramp.C400 = d;
            ramp.C500 = e; ramp.C600 = f; ramp.C700 = g;
            return true;
        }

        [MethodBinding]
        public static bool SetOrigamiColor(string name, string hex)
        {
            var theme = global::Prowl.OrigamiUI.Origami.Root;
            if (theme == null) return false;
            if (!TryColor(hex, out var color)) return false;

            switch ((name ?? "").Trim().ToLowerInvariant())
            {
                case "glass": theme.Glass = color; return true;
                case "popover": theme.Popover = color; return true;
                case "bordersoft": theme.BorderSoft = color; return true;
                case "borderstrong": theme.BorderStrong = color; return true;
                case "shadow": theme.Shadow = color; return true;
                default: return false;
            }
        }

        /// <summary>Publish the mutated root theme (no transition animation).</summary>
        [MethodBinding]
        public static void CommitOrigamiTheme()
        {
            var theme = global::Prowl.OrigamiUI.Origami.Root;
            if (theme != null)
                global::Prowl.OrigamiUI.Origami.SetTheme(theme, 0f);
        }

        private static bool TryColor(string? text, out Color color)
        {
            color = default;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var s = text.Trim();
            if (s.StartsWith("#", StringComparison.Ordinal)) s = s[1..];
            if (s.Length != 6 && s.Length != 8) return false;
            if (!uint.TryParse(s, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out uint v))
                return false;
            if (s.Length == 6)
                color = Color.FromArgb(255, (int)((v >> 16) & 0xFF), (int)((v >> 8) & 0xFF), (int)(v & 0xFF));
            else
                color = Color.FromArgb((int)((v >> 24) & 0xFF), (int)((v >> 16) & 0xFF), (int)((v >> 8) & 0xFF), (int)(v & 0xFF));
            return true;
        }
    }
}
