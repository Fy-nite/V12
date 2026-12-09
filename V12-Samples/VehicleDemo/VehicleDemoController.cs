using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Basic.Player;
using V12.Basic.Scene;
using V12.Components;
using V12.Components.UI;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using V12.Core.Interfaces.Renderer;
using V12.Core.UI.Paper;
using V12.Vehicle;
using V12.Vehicle.Building;

namespace VehicleDemo;

/// <summary>
/// Demo glue: chooses the nearest seat, enters and leaves it, resets the yard
/// and drives the HUD. Everything the cars do is the package: this component
/// never applies a force or moves a wheel.
/// </summary>
[ComponentEntry("GAMEPLAY", "Vehicle Demo Controller", SingleInstance = true)]
public sealed class VehicleDemoController : ComponentBase
{
    public override string Name => "Vehicle Demo Controller";
    public override string Description => "Seats, reset and HUD for the vehicle yard";

    public List<VehicleInstance> Cars { get; set; } = new();

    private InputActionMap? _actions;
    private InputService? _input;
    private GameRoot? _root;
    private IWorldElement? _owner;
    private PlayerRigComponent? _rig;
    private PlayerViewRigComponent? _view;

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

    private const float SeatReach = 4.6f;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _owner = worldElement;
        _root = GameRoot.Instance;
        _input = _root?.Registry.Get<InputService>();

        ApplyPalette();
        BindInput();
        ResolveRig();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_actions is not null && _input is not null)
            _actions.Detach(_input);

        _actions = null;
        _input = null;
        _root = null;
        _owner = null;
        _rig = null;
        _view = null;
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
        actions.BindButton("Seat", InputKey.F);
        actions.AddButton("Seat", GamepadButton.Y);
        actions.BindButton("ResetCars", InputKey.T);
        actions.AddButton("ResetCars", GamepadButton.DpadUp);
        actions.Attach(_input);
        _actions = actions;
    }

    private void ResolveRig()
    {
        if (_owner is null)
            return;

        _view ??= _owner.GetComponent<PlayerViewRigComponent>();
        _rig ??= _view?.Rig
                 ?? _owner.GetRoot().FindChildByNameRecursive("PlayerBody")
                     ?.GetComponent<PlayerRigComponent>()
                 ?? _root?.GetWorldForElement(_owner)?.Find("PlayerBody")
                     ?.GetComponent<PlayerRigComponent>();
    }

    public override void Update(float deltaTime)
    {
        ResolveRig();
        _actions?.Update(deltaTime);

        if (_actions?.GetButtonDown("Seat") == true)
            ToggleSeat();

        if (_actions?.GetButtonDown("ResetCars") == true)
            ResetCars();

        UpdateHud(deltaTime);
    }

    private void ToggleSeat()
    {
        if (_rig is null)
            return;

        if (FindSeatedSeat() is { } seated)
        {
            seated.Exit();
            SetEvent("Left the driver seat");
            Console.WriteLine("[VehicleDemo] left the driver seat");
            return;
        }

        if (FindNearestSeat(_rig.Body.Position) is not { } candidate)
            return;

        if (candidate.Seat.TryEnter(_rig))
        {
            SetEvent($"Seated in {candidate.Car.Name}");
            Console.WriteLine($"[VehicleDemo] seated in {candidate.Car.Name}");
        }
    }

    private void ResetCars()
    {
        foreach (var car in Cars)
            car.Vehicle.ResetVehicle();

        SetEvent("Cars returned to the line");
    }

    private (VehicleInstance Car, SeatComponent Seat)? FindNearestSeat(Vector3 position)
    {
        (VehicleInstance Car, SeatComponent Seat)? best = null;
        float bestDistance = SeatReach * SeatReach;

        foreach (var car in Cars)
        {
            float distance = Vector3.DistanceSquared(position, car.Seat.SeatPosition);
            if (distance > bestDistance)
                continue;

            bestDistance = distance;
            best = (car, car.Seat);
        }

        return best;
    }

    private SeatComponent? FindSeatedSeat()
    {
        if (_rig is null)
            return null;

        foreach (var car in Cars)
            if (car.Seat.Occupant == _rig)
                return car.Seat;

        return null;
    }

    private VehicleInstance? FindSeatedCar()
    {
        if (_rig is null)
            return null;

        foreach (var car in Cars)
            if (car.Seat.Occupant == _rig)
                return car;

        return null;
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

        var seated = FindSeatedCar();
        var vehicle = seated?.Vehicle;

        Set(_modeLabel, seated is null
            ? (_view?.IsXr == true ? "ON FOOT   XR" : "ON FOOT")
            : $"DRIVING   {seated.Name.ToUpperInvariant()}");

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
        if (seated is not null)
        {
            prompt = $"{seated.Name.ToUpperInvariant()}   F  LEAVE";
        }
        else if (_rig is not null && FindNearestSeat(_rig.Body.Position) is { } near)
        {
            prompt = $"{near.Car.Name.ToUpperInvariant()}   F  DRIVE";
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
           ?? _root?.GetWorldForElement(_owner)?.Find(name)?.GetComponent<LabelComponent>();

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
