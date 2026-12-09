using Godot;
using System.Text;
using NovaV2.Hosting;
using V12.Pak;

namespace NovaV2.Host;

/// <summary>
/// Shows pak load diagnostics on screen, not only in the log. Flat mode gets a
/// contained text panel; XR gets a world-space label parented to the headset
/// camera, because a CanvasLayer does not reach the HMD.
///
/// F8 hides or shows the panel again. It dismisses itself after
/// <c>seconds</c> so it is not permanent furniture; the log keeps everything.
/// </summary>
public sealed partial class DiagnosticOverlay : Node
{
    private static readonly Color TextColor = new(0.91f, 0.89f, 0.85f);
    private static readonly Color MutedColor = new(0.63f, 0.63f, 0.61f);
    private static readonly Color WarningColor = new(0.84f, 0.68f, 0.40f);
    private static readonly Color BackgroundColor = new(0.055f, 0.060f, 0.065f, 0.93f);
    private static readonly Color BorderColor = new(0.19f, 0.21f, 0.23f);

    private CanvasLayer? _layer;
    private Label3D? _world;
    private NovaV2XRService? _xr;

    private float _remaining;
    private float _lifetime = 30f;
    private bool _hidden;

    /// <summary>
    /// Replaces any existing overlay and shows these diagnostics. Does nothing
    /// when there is nothing to say.
    /// </summary>
    public static void Show(
        Node parent,
        IReadOnlyList<V12PakDiagnostic> diagnostics,
        NovaV2XRService? xr,
        float seconds = 30f)
    {
        if (diagnostics is null || diagnostics.Count == 0)
            return;

        parent.GetNodeOrNull<DiagnosticOverlay>("V12Diagnostics")?.QueueFree();

        var overlay = new DiagnosticOverlay { Name = "V12Diagnostics" };
        overlay.Build(diagnostics, xr, seconds);
        parent.AddChild(overlay);
    }

    private void Build(IReadOnlyList<V12PakDiagnostic> diagnostics, NovaV2XRService? xr, float seconds)
    {
        _xr = xr;
        _lifetime = Math.Max(4f, seconds);
        _remaining = _lifetime;

        string title = diagnostics.Any(d => d.Severity == V12DiagnosticSeverity.Error)
            ? "Pak failed to load"
            : "Pak loaded with warnings";

        string body = FormatBody(diagnostics);
        var mono = new SystemFont
        {
            FontNames = new[] { "Cascadia Mono", "Consolas", "DejaVu Sans Mono", "Menlo" },
        };

        BuildFlatPanel(title, body, mono);
        BuildWorldPanel(title, body, mono);
    }

    private void BuildFlatPanel(string title, string body, Font mono)
    {
        _layer = new CanvasLayer { Name = "V12DiagnosticsLayer", Layer = 100 };

        var panel = new PanelContainer
        {
            Position = new Vector2(32, 32),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = BackgroundColor,
            BorderColor = BorderColor,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 0,
            CornerRadiusTopRight = 0,
            CornerRadiusBottomLeft = 0,
            CornerRadiusBottomRight = 0,
        });

        var margin = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        margin.AddThemeConstantOverride("margin_left", 20);
        margin.AddThemeConstantOverride("margin_top", 16);
        margin.AddThemeConstantOverride("margin_right", 20);
        margin.AddThemeConstantOverride("margin_bottom", 14);

        var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", 8);
        margin.AddChild(column);

        var heading = new Label
        {
            Text = title,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        heading.AddThemeFontOverride("font", mono);
        heading.AddThemeFontSizeOverride("font_size", 18);
        heading.AddThemeColorOverride("font_color", WarningColor);
        column.AddChild(heading);

        var text = new Label
        {
            Text = body,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(720, 0),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        text.AddThemeFontOverride("font", mono);
        text.AddThemeFontSizeOverride("font_size", 14);
        text.AddThemeColorOverride("font_color", TextColor);
        column.AddChild(text);

        var hint = new Label
        {
            Text = "F8 hides this. Full detail is in the log.",
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        hint.AddThemeFontOverride("font", mono);
        hint.AddThemeFontSizeOverride("font_size", 11);
        hint.AddThemeColorOverride("font_color", MutedColor);
        column.AddChild(hint);

        panel.AddChild(margin);
        _layer.AddChild(panel);
        AddChild(_layer);
    }

    private void BuildWorldPanel(string title, string body, Font mono)
    {
        // A CanvasLayer does not reach the headset, so XR gets real geometry
        // parented to the tracked camera.
        if (_xr?.Camera is not { } camera)
            return;

        _world = new Label3D
        {
            Name = "V12DiagnosticsWorld",
            Text = $"{title}\n\n{body}",
            Font = mono,
            FontSize = 40,
            OutlineSize = 10,
            Modulate = TextColor,
            OutlineModulate = new Color(0.035f, 0.04f, 0.045f),
            NoDepthTest = true,
            DoubleSided = true,
            PixelSize = 0.0011f,
            Width = 900,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Center,
            Position = new Vector3(0f, 0.06f, -1.15f),
            Visible = false,
        };

        camera.AddChild(_world);
    }

    private static string FormatBody(IReadOnlyList<V12PakDiagnostic> diagnostics)
    {
        var builder = new StringBuilder();

        foreach (var diagnostic in diagnostics.Take(4))
        {
            builder.AppendLine($"{diagnostic.Code}  {diagnostic.Message}");

            if (!string.IsNullOrWhiteSpace(diagnostic.Suggestion))
                builder.AppendLine($"Fix: {diagnostic.Suggestion.Trim()}");

            if (!string.IsNullOrWhiteSpace(diagnostic.Detail) && diagnostic.Detail.Length <= 180)
                builder.AppendLine(diagnostic.Detail.Trim());

            builder.AppendLine();
        }

        if (diagnostics.Count > 4)
            builder.AppendLine($"and {diagnostics.Count - 4} more. See the log.");

        return builder.ToString().TrimEnd();
    }

    public override void _Process(double delta)
    {
        if (!_hidden && _remaining > 0f)
        {
            _remaining -= (float)delta;
            if (_remaining <= 0f)
                _hidden = true;
        }

        bool xr = _xr?.IsAvailable == true;

        if (_layer is not null)
            _layer.Visible = !_hidden && !xr;

        if (_world is not null)
            _world.Visible = !_hidden && xr;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.F8 })
            return;

        _hidden = !_hidden;
        if (!_hidden)
            _remaining = _lifetime;

        GetViewport().SetInputAsHandled();
    }
}
