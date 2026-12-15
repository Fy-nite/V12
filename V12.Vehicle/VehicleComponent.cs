using System;
using System.Collections.Generic;
using System.Numerics;
using MongoDB.Bson.Serialization.Attributes;
using V12.Basic.Components;
using V12.Basic.Grabbing;
using V12.Basic.Player;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using V12.Core.Networking;
using V12.Vehicle.Drivetrains;
using V12.Vehicle.Presets;

namespace V12.Vehicle;

/// <summary>One wheel element and its authoring component.</summary>
public readonly record struct VehicleWheelRef(IWorldElement Element, WheelComponent Wheel);

/// <summary>
/// The vehicle composition root. Put it on a root dynamic body with a collider;
/// put <see cref="WheelComponent"/>s on child elements and optionally a
/// <see cref="SeatComponent"/> on a driver seat child.
///
/// Like the player rig, one component owns one intent pipeline:
///
/// <code>
/// IVehicleInputSource -> VehicleIntent -> IVehicleDrivetrain
///   -> VehicleDynamics (suspension + tire forces) -> chassis body
/// </code>
///
/// Wheels are modules: each one can steer, drive, brake or handbrake and carries
/// its own tire preset. Surfaces come from <see cref="SurfaceZoneComponent"/> on
/// the ground or from a wheel override.
/// </summary>
[ComponentEntry("PHYSICS", "Vehicle", SortOrder = 9, Icon = "car")]
public sealed class VehicleComponent : ComponentBase, ILodFocusAnchor
{
    public override string Name => "Vehicle";
    public override string Description => "Raycast wheels, suspension, drivetrain and driver seat";

    // ── Presets ─────────────────────────────────────────────────────────────

    /// <summary>Tire used by wheels that do not name their own preset.</summary>
    public string TirePreset { get; set; } = "street";

    /// <summary>Surface assumed when no surface zone is under a wheel.</summary>
    public string SurfacePreset { get; set; } = "asphalt";

    /// <summary>Engine and gearbox preset from <see cref="TransmissionPresets"/>.</summary>
    public string TransmissionPreset { get; set; } = "street5";

    // ── Steering ────────────────────────────────────────────────────────────

    /// <summary>Maximum steering angle at a stop, degrees.</summary>
    public float MaxSteerAngle { get; set; } = 34f;

    /// <summary>Maximum steering angle at speed, degrees.</summary>
    public float HighSpeedSteerAngle { get; set; } = 12f;

    /// <summary>Speed at which steering reaches its reduced angle, m/s.</summary>
    public float SteerSpeedReference { get; set; } = 30f;

    /// <summary>Steering travel rate, degrees per second.</summary>
    public float SteerRate { get; set; } = 240f;

    // ── Aero / stability ────────────────────────────────────────────────────

    /// <summary>Downforce coefficient (N at 1 m/s, scaling with speed squared).</summary>
    public float Downforce { get; set; }

    /// <summary>Drag coefficient.</summary>
    public float Drag { get; set; } = 0.30f;

    /// <summary>Anti-roll stiffness in N per metre of left/right compression difference.</summary>
    public float AntiRollStiffness { get; set; }

    // ── Driver and input ────────────────────────────────────────────────────

    /// <summary>An empty vehicle ignores throttle and only brakes.</summary>
    public bool RequiresDriver { get; set; } = true;

    public bool BrakeWhenEmpty { get; set; } = true;

    /// <summary>Child element that carries the driver <see cref="SeatComponent"/>.</summary>
    public string DriverSeatName { get; set; } = "DriverSeat";

    public bool DesktopInput { get; set; } = true;
    public bool NullInput { get; set; }

    /// <summary>
    /// Terrain radius the voxel planet keeps at full detail around this vehicle,
    /// in metres. Zero uses the planet's anchor default (two chunk sizes). Only
    /// a voxel planet reads it; other worlds ignore the anchor.
    /// </summary>
    public float LodFocusRadius { get; set; }

    // ── Runtime ─────────────────────────────────────────────────────────────

    [BsonIgnore]
    public IVehicleInputSource? InputSource { get; private set; }

    [BsonIgnore]
    public IVehicleDrivetrain Drivetrain { get; private set; } = new AutomaticDrivetrain("street5");

    [BsonIgnore]
    public VehicleDynamics Dynamics { get; } = new();

    [BsonIgnore]
    public SeatComponent? DriverSeat { get; private set; }

    [BsonIgnore]
    public bool HasDriver => DriverSeat?.IsOccupied == true;

    [BsonIgnore]
    public float SpeedKph => Dynamics.Speed * 3.6f;

    [BsonIgnore]
    public float ForwardSpeed => Dynamics.ForwardSpeed;

    [BsonIgnore]
    public float EngineRpm => Dynamics.DrivetrainState.EngineRpm;

    [BsonIgnore]
    public int Gear => Dynamics.DrivetrainState.Gear;

    [BsonIgnore]
    public bool AnyGrounded => Dynamics.AnyGrounded;

    [BsonIgnore]
    public bool IsSkidding => Dynamics.IsSkidding;

    [BsonIgnore]
    public int WheelCount => _wheels.Count;

    [BsonIgnore]
    public IReadOnlyList<VehicleWheelRef> Wheels => _wheels;

    [BsonIgnore]
    public int GroundedWheels
    {
        get
        {
            int count = 0;
            var wheels = Dynamics.Wheels;
            for (int i = 0; i < wheels.Count; i++)
                if (wheels[i].Grounded)
                    count++;
            return count;
        }
    }

    [BsonIgnore]
    public string SurfaceName
    {
        get
        {
            var wheels = Dynamics.Wheels;
            for (int i = 0; i < wheels.Count; i++)
                if (wheels[i].Grounded)
                    return wheels[i].Surface.Name;
            return SurfacePreset;
        }
    }

    [BsonIgnore]
    public string InputDebug => InputSource?.Name ?? "none";

    [BsonIgnore]
    public IPhysicsBackend? PhysicsBackend { get; private set; }

    [BsonIgnore]
    public IPhysicsBody? Body => Owner?.GetComponent<PhysicsBodyComponent>()?.Body;

    /// <summary>
    /// Voxel LOD anchor: a car keeps level-0 chunks and colliders under itself
    /// even when the camera is flying elsewhere. See <see cref="ILodFocusAnchor"/>.
    /// </summary>
    [BsonIgnore]
    public bool IsLodFocusActive => Owner is { Active: true };

    /// <summary>Chassis body position, or the element pose before the body spawns.</summary>
    [BsonIgnore]
    public Vector3 LodFocusPosition => Body?.Position
        ?? (Owner is { } owner ? owner.WorldTransform.Translation : Vector3.Zero);

    // Replica presentation values, published by the simulating peer and applied
    // by VehicleVisualComponent on every other peer. Absolute values, so a lost
    // packet cannot make a wheel drift or spin the wrong way.
    [BsonIgnore, Sync] public float VisualSteerAngle { get; set; }
    [BsonIgnore, Sync] public float VisualCompression0 { get; set; }
    [BsonIgnore, Sync] public float VisualCompression1 { get; set; }
    [BsonIgnore, Sync] public float VisualCompression2 { get; set; }
    [BsonIgnore, Sync] public float VisualCompression3 { get; set; }
    [BsonIgnore, Sync] public float VisualSpin { get; set; }

    private readonly List<VehicleWheelRef> _wheels = new();
    private int _wheelCount = -1;
    private bool _attached;
    private bool _seatsResolved;
    private bool _drivetrainFromPreset = true;
    private VehicleSurfaceCatalog? _surfaces;
    private V12.Core.Input.InputService? _inputService;
    private float _visualSyncTimer;

    private Vector3 _spawnPosition;
    private Quaternion _spawnRotation = Quaternion.Identity;
    private bool _spawnSeeded;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _attached = true;
        _spawnPosition = worldElement.LocalTransform.Position;
        _spawnRotation = worldElement.LocalTransform.Rotation;
        _spawnSeeded = true;

        var root = GameRoot.Instance;
        PhysicsBackend = root?.PhysicsBackend;
        _inputService = root?.Registry.Get<V12.Core.Input.InputService>();
        _surfaces = root is null ? null : VehicleSurfaceCatalog.For(root);

        ConfigureInput();
        EnsureDrivetrain();
        ResolveDriverSeat();

        // Every vehicle needs the authority watcher (ticks everywhere) and the
        // replica wheel presenter (ticks where this element is a follower).
        // Adding them here keeps builder and WorldML authoring identical.
        if (worldElement.GetComponent<VehicleAuthorityComponent>() is null)
            worldElement.AddComponent(new VehicleAuthorityComponent());
        if (worldElement.GetComponent<VehicleVisualComponent>() is null)
            worldElement.AddComponent(new VehicleVisualComponent());

        // Wheels may not be attached yet (a builder or WorldML parse adds the
        // component before the child elements). The first Update scans them.
        _wheelCount = -1;
        _wheels.Clear();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (InputSource is DesktopVehicleInputSource desktop && _inputService is not null)
            desktop.Detach(_inputService);

        _inputService = null;
        _attached = false;
        InputSource = null;
        _wheels.Clear();
        _wheelCount = -1;
        _seatsResolved = false;
        DriverSeat = null;
        PhysicsBackend = null;
        _surfaces = null;
        base.OnDetach(worldElement);
    }

    /// <summary>Replace the intent source. One source drives one vehicle.</summary>
    public void SetInputSource(IVehicleInputSource? source) => InputSource = source;

    /// <summary>Replace the engine/gearbox while keeping the chassis and wheels.</summary>
    public void SetDrivetrain(IVehicleDrivetrain drivetrain)
    {
        Drivetrain = drivetrain ?? throw new ArgumentNullException(nameof(drivetrain));
        Dynamics.Drivetrain = Drivetrain;
        _drivetrainFromPreset = false;
    }

    public void SetDriverSeat(SeatComponent? seat)
    {
        DriverSeat = seat;
        _seatsResolved = true;
    }

    /// <summary>Re-scan child wheels after adding, removing or editing them.</summary>
    public void RebuildWheels()
    {
        if (Owner is not { } owner)
            return;

        _wheels.Clear();
        CollectWheels(owner, _wheels);
        _wheelCount = _wheels.Count;

        Dynamics.Clear();
        Dynamics.FallbackSurface = SurfacePresets.Get(SurfacePreset);
        Dynamics.Settings = BuildSettings();
        Dynamics.Drivetrain = Drivetrain;

        for (int i = 0; i < _wheels.Count; i++)
        {
            var setup = _wheels[i].Wheel.ToSetup();
            if (string.IsNullOrWhiteSpace(_wheels[i].Wheel.TirePreset))
                setup.Tire = TirePresets.Get(TirePreset);
            Dynamics.AddWheel(setup);
            UpdateWheelVisual(i);
        }
    }

    /// <summary>Returns the car to its spawn pose and clears drivetrain state.</summary>
    public void ResetVehicle()
    {
        if (Owner is not { } owner || !_spawnSeeded)
            return;

        // A client must not teleport a car another peer is simulating.
        if (GameRoot.Instance is { } root &&
            !SimulationAuthority.IsLocalSimulator(root, owner))
            return;

        if (Body is { } body)
        {
            body.Position = _spawnPosition;
            body.Rotation = _spawnRotation;
            body.LinearVelocity = Vector3.Zero;
            body.AngularVelocity = Vector3.Zero;
        }

        var local = owner.LocalTransform;
        owner.LocalTransform = new TRS(_spawnPosition, _spawnRotation, local.Scale);

        Dynamics.Reset();
    }

    public override void Update(float deltaTime)
    {
        if (!_attached || Owner is not { } owner || GameRoot.Instance is not { } root)
            return;

        PhysicsBackend ??= root.PhysicsBackend;
        _surfaces ??= VehicleSurfaceCatalog.For(root);

        if (InputSource is null && DesktopInput && !NullInput)
            ConfigureInput();

        ResolveDriverSeat();
        EnsureDrivetrain();

        if (_wheelCount < 0)
            RebuildWheels();

        if (PhysicsBackend is not { } backend || Body is not { IsDynamic: true } body)
            return;

        var context = new VehicleContext(root, owner, deltaTime);
        var intent = default(VehicleIntent);
        InputSource?.Sample(context, ref intent);

        bool empty = RequiresDriver && !HasDriver;
        if (empty)
        {
            intent.Throttle = 0f;
            intent.Steer = 0f;
            intent.Handbrake = BrakeWhenEmpty;
            intent.Brake = BrakeWhenEmpty ? 1f : 0f;
        }

        Dynamics.FallbackSurface = SurfacePresets.Get(SurfacePreset);
        Dynamics.Settings = BuildSettings();
        Dynamics.Step(backend, body, _surfaces, intent, deltaTime);

        PublishVisualState(deltaTime);
        UpdateWheelVisuals();
    }

    /// <summary>
    /// Publish the wheel pose at 20 Hz. Absolute values keep a replica stable
    /// across a lost packet, and the lower rate keeps suspension float changes
    /// from filling the sync channel at the 60 Hz simulation rate.
    /// </summary>
    private void PublishVisualState(float deltaTime)
    {
        _visualSyncTimer -= deltaTime;
        if (_visualSyncTimer > 0f)
            return;

        _visualSyncTimer = 1f / 20f;

        var wheels = Dynamics.Wheels;
        VisualSteerAngle = 0f;
        VisualCompression0 = 0f;
        VisualCompression1 = 0f;
        VisualCompression2 = 0f;
        VisualCompression3 = 0f;
        VisualSpin = 0f;

        for (int i = 0; i < wheels.Count; i++)
        {
            var state = wheels[i];
            switch (i)
            {
                case 0: VisualCompression0 = state.Compression; break;
                case 1: VisualCompression1 = state.Compression; break;
                case 2: VisualCompression2 = state.Compression; break;
                case 3: VisualCompression3 = state.Compression; break;
            }

            if (VisualSteerAngle == 0f && i < _wheels.Count && _wheels[i].Wheel.Steerable)
                VisualSteerAngle = state.SteerAngle;

            if (i == 0)
                VisualSpin = state.SpinAngle;
        }
    }

    private VehicleSettings BuildSettings()
        => new()
        {
            MaxSteerAngle = MaxSteerAngle * MathF.PI / 180f,
            HighSpeedSteerAngle = HighSpeedSteerAngle * MathF.PI / 180f,
            SteerSpeedReference = SteerSpeedReference,
            SteerRate = SteerRate * MathF.PI / 180f,
            Downforce = Downforce,
            Drag = Drag,
            AntiRollStiffness = AntiRollStiffness,
        };

    private void ConfigureInput()
    {
        if (InputSource is not null)
            return;

        if (DesktopInput)
            InputSource = new DesktopVehicleInputSource();
        else if (NullInput)
            InputSource = NullVehicleInputSource.Instance;
    }

    private void EnsureDrivetrain()
    {
        // A drivetrain supplied by code keeps its own profile; only the authored
        // preset one follows a changed TransmissionPreset.
        if (!_drivetrainFromPreset || Drivetrain.Name == TransmissionPreset)
            return;

        Drivetrain = new AutomaticDrivetrain(TransmissionPreset);
        Dynamics.Drivetrain = Drivetrain;
    }

    private void ResolveDriverSeat()
    {
        if (_seatsResolved && DriverSeat is not null)
            return;

        _seatsResolved = true;
        if (DriverSeat is not null || Owner is null)
            return;

        DriverSeat = Owner.FindChildByNameRecursive(DriverSeatName)?.GetComponent<SeatComponent>();
    }

    private void UpdateWheelVisuals()
    {
        for (int i = 0; i < _wheels.Count && i < Dynamics.Wheels.Count; i++)
            UpdateWheelVisual(i);
    }

    private void UpdateWheelVisual(int index)
    {
        if (index >= _wheels.Count)
            return;

        var reference = _wheels[index];
        var wheel = reference.Wheel;

        float compression = 0f;
        float steer = 0f;
        float spin = 0f;

        if (index < Dynamics.Wheels.Count)
        {
            var live = Dynamics.Wheels[index];
            compression = live.Compression;
            steer = wheel.SteerVisual ? live.SteerAngle : 0f;
            spin = wheel.SpinVisual ? live.SpinAngle : 0f;
        }

        VehicleWheelVisuals.Apply(reference.Element, wheel, compression, steer, spin);
    }

    private static void CollectWheels(IWorldElement parent, List<VehicleWheelRef> wheels)
    {
        foreach (var child in parent.Children)
        {
            if (child.GetComponent<WheelComponent>() is { } wheel)
                wheels.Add(new VehicleWheelRef(child, wheel));

            CollectWheels(child, wheels);
        }
    }

    public override IWorldElement BuildUI() => new Element();
}
