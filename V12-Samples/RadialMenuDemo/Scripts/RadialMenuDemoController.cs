using System;
using System.Numerics;
using V12.Basic.UI;
using V12.Components;
using V12.Components.UI;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Core.Networking;
using V12.Core.UI;
using V12.Core.UI.Paper;

namespace RadialMenuDemo;

/// <summary>
/// Demo behaviour for the input-free radial menu.
///
/// Two pie-shaped wheels sit in 3D space, one per side. Each wheel is a
/// <see cref="RadialMenuComponent"/> with a <see cref="RadialMenuControllerComponent"/>
/// bolted on: LB drives the colour wheel, RB drives the motion wheel. Remove
/// the controller component and the same wheel still works from code or mouse
/// clicks, which is what makes it reusable inside a game.
/// </summary>
public sealed class RadialMenuDemoController : ComponentBase
{
    private RadialMenuComponent? _colourWheel;
    private RadialMenuComponent? _motionWheel;
    private IWorldElement? _target;
    private MaterialComponent? _material;
    private ScaleComponent? _scale;
    private LabelComponent? _status;

    private bool _spin;
    private bool _pulse;
    private float _angle;
    private float _pulseTime;
    private float _autoOpen = 1.0f;

    private static readonly Vector3 Amber = new(0.92f, 0.62f, 0.24f);
    private static readonly Vector3 Mint = new(0.30f, 0.78f, 0.55f);
    private static readonly Vector3 Sky = new(0.30f, 0.60f, 0.92f);

    public override string Name => "Radial Menu Demo";
    public override string Description => "Two pie wheels, one per side, with separate actions";

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        ApplyPalette();

        var root = worldElement.GetRoot();
        _colourWheel = root.FindChildByNameRecursive("LeftWheel")?
            .GetComponent<RadialMenuComponent>();
        _motionWheel = root.FindChildByNameRecursive("RightWheel")?
            .GetComponent<RadialMenuComponent>();

        _target = root.FindChildByNameRecursive("Target");
        _material = _target?.GetComponent<MaterialComponent>();
        _scale = _target?.GetComponent<ScaleComponent>();
        _status = root.FindChildByNameRecursive("WheelStatus")?
            .GetComponent<LabelComponent>();

        if (_colourWheel != null)
        {
            StyleWheel(_colourWheel);
            _colourWheel.SetItems(
                Item("Amber", "warm amber", () => Paint(Amber, "amber")),
                Item("Mint", "cool green", () => Paint(Mint, "mint")),
                Item("Sky", "clear blue", () => Paint(Sky, "sky")));
        }

        if (_motionWheel != null)
        {
            StyleWheel(_motionWheel);
            _motionWheel.SetItems(
                Item("Spin", "toggle rotation", ToggleSpin),
                Item("Pulse", "toggle scale pulse", TogglePulse),
                Item("Reset", "restore defaults", Reset));
        }

        UiActions.Register("openColour", _ =>
        {
            _colourWheel?.Open();
            SetStatus("colour wheel");
        });
        UiActions.Register("openMotion", _ =>
        {
            _motionWheel?.Open();
            SetStatus("motion wheel");
        });
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        UiActions.Unregister("openColour");
        UiActions.Unregister("openMotion");
        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        if (_status == null && Owner != null)
        {
            _status = Owner.GetRoot()
                .FindChildByNameRecursive("WheelStatus")?
                .GetComponent<LabelComponent>();
        }

        if (_autoOpen > 0f)
        {
            _autoOpen -= deltaTime;
            if (_autoOpen <= 0f)
            {
                _colourWheel?.Open();
                _motionWheel?.Open();
                SetStatus("LB colour · RB motion");
            }
        }

        if (_target == null)
            return;

        bool changed = false;
        if (_spin)
        {
            _angle = (_angle + 42f * deltaTime) % 360f;
            var t = _target.LocalTransform;
            t.Rotation = Quaternion.CreateFromYawPitchRoll(
                _angle * (MathF.PI / 180f), 0f, 0f);
            _target.LocalTransform = t;
            changed = true;
        }

        if (_pulse && _scale != null)
        {
            _pulseTime += deltaTime;
            float s = 1f + 0.12f * MathF.Sin(_pulseTime * 4.2f);
            _scale.ScaleX = s;
            _scale.ScaleY = s;
            _scale.ScaleZ = s;
            changed = true;
        }

        if (changed)
            GameRoot.Instance?.MarkRenderDirty();
    }

    /// <summary>Shared pie styling: both wheels read as one pair.</summary>
    private static void StyleWheel(RadialMenuComponent wheel)
    {
        wheel.CenterOnOwner = false;
        wheel.PieStyle = true;

        wheel.RingSize = 440f;
        wheel.ItemFontSize = 17.5f;
        wheel.CentreTitleFontSize = 19f;
        wheel.CentreHintFontSize = 12.5f;
        wheel.ItemWidth = 150f;
        wheel.ItemHeight = 38f;

        wheel.PieSliceGapDegrees = 4.5f;
        wheel.PieSliceCornerRadius = 34f;
        wheel.PieInnerRadius = 0.38f;
        wheel.PieOuterRadius = 0.95f;
        wheel.PieLabelRadius = 0.73f;

        wheel.BackgroundColor = "#191611FF";
        wheel.BorderColor = "#3A3327";
        wheel.PieSliceColor = "#2A251E";
        wheel.PieAlternateColor = "#322C23";
        wheel.PieSelectedColor = "#3B2F1C";
        wheel.PieBorderColor = "#14110D";
        wheel.PieBorderWidth = 1.5f;
        wheel.PieSelectedBorderColor = "#D8A24C";
        wheel.PieSelectedBorderWidth = 2.5f;

        wheel.ItemBackgroundColor = "#00000000";
        wheel.ItemBorderColor = "#00000000";
        wheel.SelectedBackgroundColor = "#00000000";
        wheel.SelectedBorderColor = "#00000000";
    }

    private static RadialMenuItem Item(string label, string hint, Action action)
        => new(label, action, hint: hint);

    private void Paint(Vector3 color, string name)
    {
        if (_material != null)
        {
            _material.R = color.X;
            _material.G = color.Y;
            _material.B = color.Z;
            GameRoot.Instance?.MarkRenderDirty();
        }

        SetStatus($"colour: {name}");
    }

    private void ToggleSpin()
    {
        _spin = !_spin;
        SetStatus(_spin ? "spin on" : "spin off");
    }

    private void TogglePulse()
    {
        _pulse = !_pulse;
        if (!_pulse && _scale != null)
        {
            _scale.ScaleX = 1f;
            _scale.ScaleY = 1f;
            _scale.ScaleZ = 1f;
        }

        SetStatus(_pulse ? "pulse on" : "pulse off");
        GameRoot.Instance?.MarkRenderDirty();
    }

    private void Reset()
    {
        Paint(Amber, "amber");
        _spin = false;
        _pulse = false;
        _pulseTime = 0f;
        _angle = 0f;

        if (_target != null)
        {
            var t = _target.LocalTransform;
            t.Rotation = Quaternion.Identity;
            _target.LocalTransform = t;
        }

        if (_scale != null)
        {
            _scale.ScaleX = 1f;
            _scale.ScaleY = 1f;
            _scale.ScaleZ = 1f;
        }

        SetStatus("reset");
        GameRoot.Instance?.MarkRenderDirty();
    }

    private static void ApplyPalette()
        => PaperPalette.Set(
            canvas: PaperPalette.FromHex("#151310"),
            panel: PaperPalette.FromHex("#1D1A15"),
            raised: PaperPalette.FromHex("#272319"),
            hover: PaperPalette.FromHex("#332D21"),
            selected: PaperPalette.FromHex("#3C3524"),
            border: PaperPalette.FromHex("#3A3327"),
            accent: PaperPalette.FromHex("#C9973F"),
            text: PaperPalette.FromHex("#F1E9D9"),
            muted: PaperPalette.FromHex("#A89D89"),
            disabled: PaperPalette.FromHex("#6F6656"),
            isLight: false,
            danger: PaperPalette.FromHex("#CF6650"),
            success: PaperPalette.FromHex("#8AA96F"));

    private void SetStatus(string text)
    {
        if (_status == null)
            return;

        _status.Text = text;
        _status.RaiseDirty();
        GameRoot.Instance?.MarkUiDirty();
        GameRoot.Instance?.MarkRenderDirty();
    }
}
