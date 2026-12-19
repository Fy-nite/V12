using System;
using System.Numerics;
using MongoDB.Bson.Serialization.Attributes;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace V12.Vehicle.Rail;

/// <summary>
/// Makes a <see cref="RailCarrierComponent"/> drivable. It reuses the standard
/// vehicle pipeline: <see cref="IVehicleInputSource"/> produces a
/// <see cref="VehicleIntent"/> (desktop keyboard/gamepad by default, or a
/// remote/scripted source), and <see cref="RailCarrierComponent"/> turns the
/// resulting force command into traction and braking capped by wheel/rail
/// adhesion. Hold brake near a stop to reverse, the same mapping as the car
/// drivetrain.
/// <para>
/// The component is read and stepped by its carrier, not by the world tick, so
/// there is no component-order dependency. A cab or dashboard reads the public
/// telemetry (<see cref="Throttle"/>, <see cref="Brake"/>, carrier speed,
/// <see cref="RailCarrierComponent.AdhesionUsage"/>, derail state) and a custom
/// lever or button drives the train by becoming an
/// <see cref="IVehicleInputSource"/>.
/// </para>
/// </summary>
[ComponentEntry("PHYSICS", "Rail Motor", SortOrder = 23, Icon = "zap")]
public sealed class RailMotorComponent : ComponentBase
{
    public override string Name => "Rail Motor";
    public override string Description => "Throttle, brake, reverse and seating for a rail carrier";

    // ── Drivetrain profile ───────────────────────────────────────────────────

    /// <summary>Peak tractive force at low speed, newtons.</summary>
    public float MaxTractiveForce { get; set; } = 60_000f;

    /// <summary>Peak mechanical power; above the base speed this caps force as power / speed, watts.</summary>
    public float MaxPower { get; set; } = 600_000f;

    /// <summary>Forward speed cap, m/s (33 m/s is about 119 km/h).</summary>
    public float MaxSpeed { get; set; } = 33f;

    /// <summary>Full-service brake force, newtons.</summary>
    public float MaxBrakeForce { get; set; } = 60_000f;

    /// <summary>Reverse speed cap, m/s.</summary>
    public float ReverseSpeed { get; set; } = 6f;

    // ── Driver and input ─────────────────────────────────────────────────────

    /// <summary>An empty motor ignores throttle and only brakes.</summary>
    public bool RequiresDriver { get; set; } = true;

    public bool BrakeWhenEmpty { get; set; } = true;

    /// <summary>Child element that carries the driver <see cref="SeatComponent"/>.</summary>
    public string DriverSeatName { get; set; } = "DriverSeat";

    public bool DesktopInput { get; set; } = true;
    public bool NullInput { get; set; }

    // ── Runtime ──────────────────────────────────────────────────────────────

    [BsonIgnore]
    public IVehicleInputSource? InputSource { get; private set; }

    [BsonIgnore]
    public SeatComponent? DriverSeat { get; private set; }

    [BsonIgnore]
    public bool HasDriver => DriverSeat?.IsOccupied == true;

    /// <summary>Smoothed throttle actually applied this tick, 0..1.</summary>
    [BsonIgnore]
    public float Throttle { get; private set; }

    /// <summary>Brake actually applied this tick, 0..1.</summary>
    [BsonIgnore]
    public float Brake { get; private set; }

    [BsonIgnore]
    public bool IsReversing { get; private set; }

    [BsonIgnore]
    public string InputDebug => InputSource?.Name ?? "none";

    private bool _seatsResolved;
    private V12.Core.Input.InputService? _inputService;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _seatsResolved = false;
        DriverSeat = null;
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (InputSource is DesktopVehicleInputSource desktop && _inputService is not null)
            desktop.Detach(_inputService);

        _inputService = null;
        InputSource = null;
        DriverSeat = null;
        _seatsResolved = false;
        base.OnDetach(worldElement);
    }

    /// <summary>Replace the intent source. One source drives one motor.</summary>
    public void SetInputSource(IVehicleInputSource? source) => InputSource = source;

    public void SetDriverSeat(SeatComponent? seat)
    {
        DriverSeat = seat;
        _seatsResolved = true;
    }

    /// <summary>Samples input and turns it into the drive/brake command for this tick.</summary>
    internal RailDriveCommand SampleDrive(RailCarrierComponent carrier, GameRoot root, float deltaTime)
    {
        ConfigureInput(root);
        ResolveSeat();

        var intent = default(VehicleIntent);
        if (InputSource is not null && Owner is not null)
            InputSource.Sample(new VehicleContext(root, Owner, deltaTime), ref intent);

        bool empty = RequiresDriver && !HasDriver;
        if (empty)
        {
            // An unmanned motor is a parking brake only: do not route the
            // empty-brake request through the brake-to-reverse mapping below,
            // or a parked train would start backing away on its own.
            intent.Throttle = 0f;
            intent.Steer = 0f;
            intent.Brake = BrakeWhenEmpty ? 1f : 0f;
            intent.Handbrake = BrakeWhenEmpty;

            Throttle = 0f;
            Brake = BrakeWhenEmpty ? 1f : 0f;
            IsReversing = false;

            return new RailDriveCommand
            {
                DriveForce = 0f,
                BrakeForce = BrakeWhenEmpty ? MaxBrakeForce : 0f,
            };
        }

        float forwardSpeed = carrier.ForwardSpeed;

        // Hold brake near a stop to reverse, matching AutomaticDrivetrain.
        bool reverse = forwardSpeed < -0.2f ||
                       (intent.Brake > 0.05f && forwardSpeed < 0.6f && intent.Throttle < 0.1f);
        float targetThrottle = Math.Clamp(reverse ? intent.Brake : intent.Throttle, 0f, 1f);
        float targetBrake = Math.Clamp(reverse ? intent.Throttle : intent.Brake, 0f, 1f);

        float tractive = MathF.Min(MaxTractiveForce, MaxPower / MathF.Max(MathF.Abs(forwardSpeed), 0.5f));
        float drive;
        if (!reverse && forwardSpeed > MaxSpeed)
            drive = 0f;
        else if (reverse && forwardSpeed < -ReverseSpeed)
            drive = 0f;
        else
            drive = (reverse ? -1f : 1f) * tractive * targetThrottle;

        float brake = targetBrake * MaxBrakeForce;
        if (intent.Handbrake)
            brake = MathF.Max(brake, MaxBrakeForce);

        Throttle = targetThrottle;
        Brake = targetBrake;
        IsReversing = reverse;

        return new RailDriveCommand
        {
            DriveForce = drive,
            BrakeForce = brake,
        };
    }

    private void ResolveSeat()
    {
        if (_seatsResolved && DriverSeat is not null)
            return;

        _seatsResolved = true;
        if (DriverSeat is not null || Owner is null)
            return;

        DriverSeat = Owner.FindChildByNameRecursive(DriverSeatName)?.GetComponent<SeatComponent>();
    }

    private void ConfigureInput(GameRoot root)
    {
        if (InputSource is not null)
            return;

        _inputService ??= root.Registry.Get<V12.Core.Input.InputService>();
        if (DesktopInput)
            InputSource = new DesktopVehicleInputSource();
        else if (NullInput)
            InputSource = NullVehicleInputSource.Instance;
    }

    public override IWorldElement BuildUI() => new Element();
}
