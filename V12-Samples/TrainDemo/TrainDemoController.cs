using System;
using MongoDB.Bson.Serialization.Attributes;
using V12.Basic.Player;
using V12.Basic.Scene;
using V12.Components;
using V12.Components.UI;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using V12.Core.UI.Paper;
using V12.Vehicle;
using V12.Vehicle.Rail;

namespace TrainDemo;

/// <summary>
/// Demo glue: returns the train to the station and drives the HUD. Seat entry
/// is <see cref="VehicleSeatController"/> on the same player element. Everything
/// the train does on the rails is the package: this component never applies a
/// force, moves a carriage or creates a joint - it reads telemetry and calls
/// the rail builders on reset.
/// </summary>
[ComponentEntry("GAMEPLAY", "Train Demo Controller", SingleInstance = true)]
public sealed class TrainDemoController : ComponentBase
{
    public override string Name => "Train Demo Controller";
    public override string Description => "Station reset and HUD for the wavy train loop";

    [BsonIgnore]
    public RailTrainInstance? Train { get; set; }

    [BsonIgnore]
    public RailTrackComponent? Track { get; set; }

    private InputActionMap? _actions;
    private InputService? _input;
    private GameRoot? _root;
    private IWorldElement? _owner;
    private PlayerViewRigComponent? _view;
    private VehicleSeatController? _seats;

    private LabelComponent? _modeLabel;
    private LabelComponent? _speedLabel;
    private LabelComponent? _driveLabel;
    private LabelComponent? _railLabel;
    private LabelComponent? _alertLabel;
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

        // Dusk at a hillside station: deep teal ink with warm amber accents.
        PaperPalette.Set(
            canvas: PaperPalette.FromHex("#0c1416"),
            panel: PaperPalette.FromHex("#142024"),
            raised: PaperPalette.FromHex("#1c2c30"),
            hover: PaperPalette.FromHex("#25383d"),
            selected: PaperPalette.FromHex("#2f474c"),
            border: PaperPalette.FromHex("#2d4146"),
            accent: PaperPalette.FromHex("#d9a55b"),
            text: PaperPalette.FromHex("#ece6d8"),
            muted: PaperPalette.FromHex("#93a3a4"),
            disabled: PaperPalette.FromHex("#5f7074"),
            isLight: false,
            danger: PaperPalette.FromHex("#c0654b"),
            success: PaperPalette.FromHex("#88a67a"));
    }

    private void BindInput()
    {
        if (_input is null)
            return;

        var actions = new InputActionMap { Name = "TrainDemo" };
        actions.BindButton("ResetTrain", InputKey.T);
        actions.AddButton("ResetTrain", GamepadButton.DpadUp);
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

        if (_actions?.GetButtonDown("ResetTrain") == true)
            ResetTrain();

        UpdateHud(deltaTime);
    }

    /// <summary>Puts every carriage back at its spawn distance, re-links the couplers and lets them settle.</summary>
    private void ResetTrain()
    {
        if (Train is null || Track is null)
            return;

        foreach (RailCarriageInstance carriage in Train.Carriages)
            carriage.Coupler?.ResetLink();

        foreach (RailCarriageInstance carriage in Train.Carriages)
            carriage.Carrier.PlaceOnTrack(carriage.HomeDistance);

        RailBuilder.RelaxCoupledPoses(Train.Carriages);
        SetEvent("Train returned to the station");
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
        _driveLabel ??= FindLabel("HudDrive");
        _railLabel ??= FindLabel("HudRail");
        _alertLabel ??= FindLabel("HudAlert");
        _promptLabel ??= FindLabel("HudPrompt");
        _eventLabel ??= FindLabel("HudEvent");

        bool seated = _seats?.IsSeated == true;
        RailCarrierComponent? lead = Train?.LeadCarrier;
        RailMotorComponent? motor = Train?.Motor;
        RailConsistComponent? consist = Train?.Consist;

        Set(_modeLabel, seated
            ? "DRIVING   LOCOMOTIVE"
            : (_view?.IsXr == true ? "ON FOOT   XR" : "ON FOOT"));

        float kph = MathF.Abs(lead?.SpeedKph ?? 0f);
        Set(_speedLabel, $"SPEED  {kph,3:0} KM/H");

        if (motor is not null)
        {
            string reversing = motor.IsReversing ? "   REVERSE" : string.Empty;
            Set(_driveLabel,
                $"THROTTLE {motor.Throttle * 100f,3:0}%   BRAKE {motor.Brake * 100f,3:0}%{reversing}");
        }
        else
        {
            Set(_driveLabel, string.Empty);
        }

        int total = consist?.CarCount ?? 0;
        int derailed = consist?.DerailCount ?? 0;
        int onRail = Math.Max(0, total - derailed);
        float adhesion = lead?.AdhesionUsage ?? 0f;
        if (derailed > 0) adhesion = 0f;
        float loadKn = (lead?.TotalLoad ?? 0f) / 1000f;
        Set(_railLabel,
            $"CARS {onRail}/{total} ON RAIL   ADHESION {adhesion * 100f,3:0}%   LOAD {loadKn,4:0} kN");

        Set(_alertLabel, derailed > 0
            ? $"DERAILED - {derailed} CAR{(derailed == 1 ? string.Empty : "S")} OFF THE RAIL   PRESS T TO RE-RAIL"
            : string.Empty);

        string prompt;
        if (seated)
        {
            prompt = "LOCOMOTIVE   F  LEAVE";
        }
        else if (_seats is not null && _seats.TryGetNearestSeat(out var near) && near is not null)
        {
            prompt = "LOCOMOTIVE   F  DRIVE";
        }
        else
        {
            prompt = "WALK TO THE LOCOMOTIVE";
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
