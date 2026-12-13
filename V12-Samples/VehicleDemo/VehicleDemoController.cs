using System.Collections.Generic;
using V12.Basic.Player;
using V12.Basic.Scene;
using V12.Components;
using V12.Components.UI;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using V12.Core.UI.Paper;
using V12.Vehicle;
using V12.Vehicle.Building;

namespace VehicleDemo;

/// <summary>
/// Demo glue: resets the yard and drives the HUD. Seat entry is
/// <see cref="VehicleSeatController"/> on the same player element. Everything the
/// cars do is the package: this component never applies a force or moves a wheel.
/// </summary>
[ComponentEntry("GAMEPLAY", "Vehicle Demo Controller", SingleInstance = true)]
public sealed class VehicleDemoController : ComponentBase
{
    public override string Name => "Vehicle Demo Controller";
    public override string Description => "Reset and HUD for the vehicle yard";

    public List<VehicleInstance> Cars { get; set; } = new();

    private InputActionMap? _actions;
    private InputService? _input;
    private GameRoot? _root;
    private IWorldElement? _owner;
    private PlayerViewRigComponent? _view;
    private VehicleSeatController? _seats;

    private LabelComponent? _modeLabel;
    private LabelComponent? _speedLabel;
    private LabelComponent? _gearLabel;
    private LabelComponent? _surfaceLabel;
    private LabelComponent? _skidLabel;
    private LabelComponent? _promptLabel;
    private LabelComponent? _eventLabel;

    private string _eventText = string.Empty;
    private float _eventTimer;
    private float _hudTimer;
    private bool _paletteApplied;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _owner = worldElement;
        _root = GameRoot.Instance;
        _input = _root?.Registry.Get<InputService>();

        ApplyPalette();
        BindInput();
        ResolveRefs();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_actions is not null && _input is not null)
            _actions.Detach(_input);

        _actions = null;
        _input = null;
        _root = null;
        _owner = null;
        _view = null;
        _seats = null;
        base.OnDetach(worldElement);
    }

    private void ApplyPalette()
    {
        if (_paletteApplied)
            return;
        _paletteApplied = true;

        // Dusk at a proving ground: ink and moss with brass. No UI-kit gray,
        // no blue-purple.
        PaperPalette.Set(
            canvas: PaperPalette.FromHex("#0a0f0d"),
            panel: PaperPalette.FromHex("#141a15"),
            raised: PaperPalette.FromHex("#1d251d"),
            hover: PaperPalette.FromHex("#273126"),
            selected: PaperPalette.FromHex("#33402f"),
            border: PaperPalette.FromHex("#313d31"),
            accent: PaperPalette.FromHex("#c39452"),
            text: PaperPalette.FromHex("#e8e3d5"),
            muted: PaperPalette.FromHex("#929c8f"),
            disabled: PaperPalette.FromHex("#5f6a5e"),
            isLight: false,
            danger: PaperPalette.FromHex("#b45b4a"),
            success: PaperPalette.FromHex("#7f9a6c"));
    }

    private void BindInput()
    {
        if (_input is null)
            return;

        var actions = new InputActionMap { Name = "VehicleDemo" };
        actions.BindButton("ResetCars", InputKey.T);
        actions.AddButton("ResetCars", GamepadButton.DpadUp);
        actions.Attach(_input);
        _actions = actions;
    }

    private void ResolveRefs()
    {
        if (_owner is null)
            return;

        _view ??= _owner.GetComponent<PlayerViewRigComponent>();
        _seats ??= _owner.GetComponent<VehicleSeatController>();
    }

    public override void Update(float deltaTime)
    {
        ResolveRefs();
        _actions?.Update(deltaTime);

        if (_actions?.GetButtonDown("ResetCars") == true)
            ResetCars();

        UpdateHud(deltaTime);
    }

    private void ResetCars()
    {
        foreach (var car in Cars)
            car.Vehicle.ResetVehicle();

        SetEvent("Cars returned to the line");
    }

    private void UpdateHud(float deltaTime)
    {
        _eventTimer -= deltaTime;
        if (_eventTimer <= 0f)
            _eventText = string.Empty;

        _hudTimer -= deltaTime;
        if (_hudTimer > 0f)
            return;
        _hudTimer = 0.08f;

        _modeLabel ??= FindLabel("HudMode");
        _speedLabel ??= FindLabel("HudSpeed");
        _gearLabel ??= FindLabel("HudGear");
        _surfaceLabel ??= FindLabel("HudSurface");
        _skidLabel ??= FindLabel("HudSkid");
        _promptLabel ??= FindLabel("HudPrompt");
        _eventLabel ??= FindLabel("HudEvent");

        bool seated = _seats?.IsSeated == true;
        var vehicle = _seats?.CurrentVehicle;

        Set(_modeLabel, seated
            ? $"DRIVING   {vehicle?.Owner?.Name?.ToUpperInvariant() ?? "CAR"}"
            : (_view?.IsXr == true ? "ON FOOT   XR" : "ON FOOT"));

        float kph = vehicle?.SpeedKph ?? 0f;
        Set(_speedLabel, $"SPEED  {kph,3:0} KM/H");

        int gear = vehicle?.Gear ?? 0;
        string gearText = gear == 0 ? "N" : gear < 0 ? "R" : gear.ToString();
        Set(_gearLabel, $"GEAR  {gearText}   {vehicle?.EngineRpm ?? 0f:0} RPM");

        string surface = vehicle?.SurfaceName.ToUpperInvariant() ?? "ASPHALT";
        int grounded = vehicle?.GroundedWheels ?? 0;
        int wheels = vehicle?.WheelCount ?? 4;
        Set(_surfaceLabel, $"SURFACE  {surface}    WHEELS  {grounded}/{wheels}");

        bool skidding = vehicle?.IsSkidding == true;
        Set(_skidLabel, skidding ? "TIRE SLIP" : string.Empty);

        string prompt;
        if (seated)
        {
            prompt = $"{vehicle?.Owner?.Name?.ToUpperInvariant() ?? "CAR"}   F  LEAVE";
        }
        else if (_seats is not null && _seats.TryGetNearestSeat(out var near) && near is not null)
        {
            prompt = $"{near.Owner?.Parent?.Name?.ToUpperInvariant() ?? "CAR"}   F  DRIVE";
        }
        else
        {
            prompt = "WALK TO A CAR";
        }

        Set(_promptLabel, prompt);
        Set(_eventLabel, _eventText);
    }

    private LabelComponent? FindLabel(string name)
        => _owner?.GetRoot().FindChildByNameRecursive(name)?.GetComponent<LabelComponent>()
           ?? _root?.GetWorldForElement(_owner!)?.Find(name)?.GetComponent<LabelComponent>();

    private static void Set(LabelComponent? label, string text)
    {
        if (label is null || label.Text == text)
            return;

        label.Text = text;
    }

    private void SetEvent(string text)
    {
        _eventText = text;
        _eventTimer = 2.4f;
    }
}
