using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Core.Diagnostics;
using V12.Core.Interfaces.Physics;
using V12.Vehicle.Drivetrains;
using V12.Vehicle.Presets;

namespace V12.Vehicle;

/// <summary>Authoring snapshot of one wheel.</summary>
public struct WheelSetup
{
    public Vector3 Mount;
    public float Radius;
    public float Width;
    public float SuspensionLength;
    public float SuspensionTravel;
    public float SpringRate;
    public float DamperRate;
    public bool Steerable;
    public int Axle;
    public float DriveShare;
    public float BrakeShare;
    public bool Handbrake;
    public float GripScale;
    public TireProfile Tire;
    public SurfaceProfile? Surface;
}

/// <summary>Per-tick result of one wheel, for visuals and telemetry.</summary>
public struct WheelState
{
    public bool Grounded;
    public float Compression;
    public float Load;
    public Vector3 ContactPoint;
    public Vector3 ContactNormal;
    public IPhysicsBody? ContactBody;

    public float SteerAngle;
    public float SpinAngle;
    public float SpinSpeed;

    public float LongitudinalSpeed;
    public float LateralSpeed;
    public float SlipRatio;
    public float SkidAmount;
    public bool Skidding;

    public float LongitudinalForce;
    public float LateralForce;
    public float DriveForce;

    public SurfaceProfile Surface;
}

/// <summary>Chassis-level handling knobs shared by every wheel.</summary>
public struct VehicleSettings
{
    /// <summary>Steering angle at a stop, radians.</summary>
    public float MaxSteerAngle;

    /// <summary>Steering angle at <see cref="SteerSpeedReference"/>, radians.</summary>
    public float HighSpeedSteerAngle;

    /// <summary>Speed at which the steering has fully reduced, m/s.</summary>
    public float SteerSpeedReference;

    /// <summary>Steering travel rate, radians per second.</summary>
    public float SteerRate;

    /// <summary>Aero downforce coefficient: force = k * speed^2, along the chassis down.</summary>
    public float Downforce;

    /// <summary>Drag coefficient: force = k * speed * velocity.</summary>
    public float Drag;

    /// <summary>Anti-roll stiffness, newtons per metre of compression difference.</summary>
    public float AntiRollStiffness;

    public static VehicleSettings Default => new()
    {
        MaxSteerAngle = 34f * MathF.PI / 180f,
        HighSpeedSteerAngle = 12f * MathF.PI / 180f,
        SteerSpeedReference = 30f,
        SteerRate = 240f * MathF.PI / 180f,
        Downforce = 0f,
        Drag = 0.30f,
        AntiRollStiffness = 0f,
    };
}

/// <summary>
/// The vehicle simulation. It owns no components and no GameRoot: hand it a
/// backend, a dynamic body, wheel setups and intent, and it applies suspension
/// and tire forces for one tick. <see cref="VehicleComponent"/> is the scene
/// adapter; tests and custom avatars can drive this directly.
///
/// The model is a raycast car: each wheel casts down from its mount, a
/// spring-damper holds the chassis up, and a friction-limited tire force acts at
/// the contact patch. It is stable at the fixed 60 Hz step and scales from a
/// kart to a heavy van by changing authored mass, spring and tire data.
/// </summary>
public sealed class VehicleDynamics
{
    private readonly List<WheelSetup> _setups = new();
    private readonly List<WheelState> _states = new();
    private readonly List<float> _spin = new();
    private float _steerAngle;

    public VehicleSettings Settings = VehicleSettings.Default;

    /// <summary>Default surface when the wheel and the hit body have no zone.</summary>
    public SurfaceProfile FallbackSurface = SurfaceProfile.Default;

    public IVehicleDrivetrain Drivetrain { get; set; } = new AutomaticDrivetrain("street5");

    public DrivetrainState DrivetrainState { get; private set; }

    public float ForwardSpeed { get; private set; }
    public float Speed { get; private set; }
    public bool AnyGrounded { get; private set; }
    public bool IsSkidding { get; private set; }

    public IReadOnlyList<WheelSetup> Setups => _setups;
    public IReadOnlyList<WheelState> Wheels => _states;

    public int WheelCount => _setups.Count;

    public void Clear()
    {
        _setups.Clear();
        _states.Clear();
        _spin.Clear();
        _steerAngle = 0f;
        DrivetrainState = default;
    }

    public void AddWheel(in WheelSetup setup)
    {
        _setups.Add(setup);
        _states.Add(default);
        _spin.Add(0f);
    }

    public void Reset()
    {
        for (int i = 0; i < _states.Count; i++)
        {
            var state = _states[i];
            state.SpinAngle = 0f;
            state.SpinSpeed = 0f;
            _states[i] = state;
            _spin[i] = 0f;
        }

        _steerAngle = 0f;
        Drivetrain.Reset();
        DrivetrainState = default;
    }

    /// <summary>
    /// Advances the vehicle one fixed step. Called from a component tick, which
    /// runs before the physics step, so forces accumulate for this step.
    /// </summary>
    public void Step(
        IPhysicsBackend physics,
        IPhysicsBody body,
        VehicleSurfaceCatalog? surfaces,
        in VehicleIntent intent,
        float deltaTime)
    {
        if (_setups.Count == 0 || deltaTime <= 0f)
            return;

        using var _zone = V12Profiler.BeginZone("Vehicle.Step", V12Profiler.Colors.Physics);

        float dt = MathF.Min(deltaTime, 0.05f);
        Vector3 position = body.Position;
        Quaternion rotation = body.Rotation;
        Vector3 forward = Vector3.Transform(-Vector3.UnitZ, rotation);
        Vector3 up = Vector3.Transform(Vector3.UnitY, rotation);
        Vector3 velocity = body.LinearVelocity;
        Vector3 angular = body.AngularVelocity;

        Speed = velocity.Length();
        ForwardSpeed = Vector3.Dot(velocity, forward);

        UpdateSteering(intent.Steer, dt);

        float radius = AverageRadius();
        DrivetrainState = Drivetrain.Tick(intent, ForwardSpeed, radius, dt);

        float driveTotal = 0f;
        float brakeTotal = 0f;
        for (int i = 0; i < _setups.Count; i++)
        {
            driveTotal += MathF.Max(0f, _setups[i].DriveShare);
            brakeTotal += MathF.Max(0f, _setups[i].BrakeShare);
        }

        AnyGrounded = false;
        IsSkidding = false;

        for (int i = 0; i < _setups.Count; i++)
        {
            WheelSetup setup = _setups[i];
            var state = _states[i];
            var mount = position + Vector3.Transform(setup.Mount, rotation);
            float rayLength = setup.SuspensionLength + setup.Radius;

            state.SteerAngle = setup.Steerable ? _steerAngle : 0f;

            var ray = new Ray
            {
                Origin = mount,
                Direction = -up,
                MaxDistance = rayLength,
            };

            if (physics.Raycast(ray, body, out var hit))
            {
                state.Grounded = true;
                AnyGrounded = true;
                state.ContactPoint = hit.Point;
                state.ContactNormal = hit.Normal;
                state.ContactBody = hit.Body;

                float hubDistance = Math.Clamp(hit.Distance - setup.Radius, 0f, setup.SuspensionLength);
                float compression = Math.Clamp(setup.SuspensionLength - hubDistance, 0f, setup.SuspensionTravel);
                state.Compression = compression;

                // Spring plus damper along the chassis up axis. A body moving
                // down compresses the spring, so the damper term is -dot(v, up).
                Vector3 mountVelocity = velocity + Vector3.Cross(angular, mount - position);
                float damper = -Vector3.Dot(mountVelocity, up) * setup.DamperRate;
                float normalForce = MathF.Max(0f, setup.SpringRate * compression + damper);
                state.Load = normalForce;

                ApplyForceAt(body, up * normalForce, mount, position);

                var surface = ResolveSurface(setup, hit.Body, surfaces);
                state.Surface = surface;

                float driveShare = driveTotal > 1e-4f
                    ? MathF.Max(0f, setup.DriveShare) / driveTotal
                    : 0f;
                float brakeShare = brakeTotal > 1e-4f
                    ? MathF.Max(0f, setup.BrakeShare) / brakeTotal
                    : 0f;
                state.DriveForce = DrivetrainState.DriveForce * driveShare;

                ResolveTire(
                    body,
                    in setup,
                    ref state,
                    in surface,
                    forward,
                    up,
                    position,
                    brakeShare,
                    physics.Gravity,
                    dt);
            }
            else
            {
                state.Grounded = false;
                state.Load = 0f;
                state.Compression = 0f;
                state.ContactPoint = mount - up * rayLength;
                state.ContactNormal = up;
                state.ContactBody = null;
                state.LongitudinalForce = 0f;
                state.LateralForce = 0f;
                state.DriveForce = 0f;
                state.SlipRatio = 0f;
                state.SkidAmount = 0f;
                state.Skidding = false;

                // A free wheel keeps turning down slowly instead of snapping to
                // zero, which reads correctly in the air after a jump.
                float spin = _spin[i];
                spin = MoveTowards(spin, 0f, 1.5f * dt);
                _spin[i] = spin;
                state.SpinAngle += spin * dt;
            }

            _states[i] = state;
        }

        ApplyAntiRoll(body, rotation, up, position);
        ApplyAero(body, velocity, up);

        // Roll the tires after the forces so the visual matches the speed the
        // contact was actually sliding at.
        for (int i = 0; i < _setups.Count; i++)
        {
            var state = _states[i];
            if (state.Grounded)
            {
                float spin = -state.LongitudinalSpeed / MathF.Max(0.05f, _setups[i].Radius);
                _spin[i] = spin;
                state.SpinAngle += spin * dt;
                state.SpinSpeed = spin;
            }
            else
            {
                state.SpinSpeed = _spin[i];
            }

            if (state.Grounded && (state.SkidAmount > 0.55f || state.Skidding))
                IsSkidding = true;

            _states[i] = state;
        }

        if (V12Profiler.IsEnabled)
        {
            var grounded = 0;
            foreach (var wheel in _states)
            {
                if (wheel.Grounded) grounded++;
            }
            V12Profiler.Plot("Vehicle Grounded Wheels", grounded);
        }
    }

    private void UpdateSteering(float steerInput, float dt)
    {
        float speedFactor = Math.Clamp(MathF.Abs(ForwardSpeed) / MathF.Max(1f, Settings.SteerSpeedReference), 0f, 1f);
        float maxAngle = Lerp(Settings.MaxSteerAngle, Settings.HighSpeedSteerAngle, speedFactor);
        float target = Math.Clamp(steerInput, -1f, 1f) * maxAngle;
        _steerAngle = MoveTowards(_steerAngle, target, MathF.Max(0f, Settings.SteerRate) * dt);
    }

    private void ResolveTire(
        IPhysicsBody body,
        in WheelSetup setup,
        ref WheelState state,
        in SurfaceProfile surface,
        Vector3 forward,
        Vector3 up,
        Vector3 position,
        float brakeShare,
        Vector3 gravity,
        float dt)
    {
        Vector3 normal = state.ContactNormal;
        if (normal.LengthSquared() < 1e-5f)
            normal = up;
        else
            normal = Vector3.Normalize(normal);

        // Steering turns the wheel about the chassis up, not the contact normal.
        // Negative angle is right because a positive yaw turns -Z toward -X.
        var steerRotation = Quaternion.CreateFromAxisAngle(up, -state.SteerAngle);
        Vector3 wheelForward = Vector3.Transform(forward, steerRotation);
        wheelForward -= normal * Vector3.Dot(wheelForward, normal);
        if (wheelForward.LengthSquared() < 1e-5f)
            wheelForward = Vector3.Transform(forward, steerRotation);
        wheelForward = Vector3.Normalize(wheelForward);

        Vector3 wheelRight = Vector3.Cross(wheelForward, normal);
        if (wheelRight.LengthSquared() < 1e-5f)
            wheelRight = Vector3.Cross(forward, up);
        wheelRight = Vector3.Normalize(wheelRight);

        Vector3 contactVelocity = body.LinearVelocity
                                  + Vector3.Cross(body.AngularVelocity, state.ContactPoint - position);

        float longitudinal = Vector3.Dot(contactVelocity, wheelForward);
        float lateral = Vector3.Dot(contactVelocity, wheelRight);
        state.LongitudinalSpeed = longitudinal;
        state.LateralSpeed = lateral;

        float mu = setup.Tire.PeakFriction * surface.Friction * MathF.Max(0f, setup.GripScale);
        float maxGrip = MathF.Max(0f, state.Load * mu);
        float peakSlip = MathF.Max(0.1f, setup.Tire.PeakSlipSpeed);

        float lateralCap = maxGrip;
        if (DrivetrainState.Handbrake && setup.Handbrake)
            lateralCap *= Math.Clamp(setup.Tire.HandbrakeGripScale, 0f, 1f);

        float lateralForce = -Math.Clamp(lateral / peakSlip, -1f, 1f) * lateralCap;

        // Static hold: a wheel that is effectively at rest cancels its share of
        // the gravity component along the contact plane instead of letting the
        // car creep down a slope. The along-forward part needs brake (or
        // handbrake) capacity; the sideways part is ordinary static tyre grip.
        float longitudinalHold = 0f;
        float contactSpeed = MathF.Sqrt(longitudinal * longitudinal + lateral * lateral);
        if (contactSpeed < 0.35f && state.Load > 1f && gravity.LengthSquared() > 1e-6f)
        {
            float normalGravity = MathF.Abs(Vector3.Dot(gravity, normal));
            float supportedWeight = body.Mass * normalGravity;
            if (supportedWeight > 1f)
            {
                float share = Math.Clamp(state.Load / supportedWeight, 0f, 1f);
                Vector3 tangentialGravity = gravity - normal * Vector3.Dot(gravity, normal);
                Vector3 hold = -tangentialGravity * (body.Mass * share);

                float brakeAvail = DrivetrainState.BrakeForce * brakeShare;
                if (DrivetrainState.Handbrake && setup.Handbrake)
                    brakeAvail += DrivetrainState.HandbrakeForce * MathF.Max(0.5f, brakeShare);

                longitudinalHold = Math.Clamp(Vector3.Dot(hold, wheelForward), -brakeAvail, brakeAvail);
                lateralForce += Math.Clamp(Vector3.Dot(hold, wheelRight), -lateralCap, lateralCap);
            }
        }

        state.LateralForce = lateralForce;

        // Combined slip: lateral force does not leave the tire with full
        // longitudinal capacity, so a cornering car cannot also pull like a drag
        // car. The ellipse is clipped by the available friction circle.
        float availableLong = MathF.Sqrt(MathF.Max(0f, maxGrip * maxGrip - lateralForce * lateralForce));

        // Rolling resistance opposes travel and acts as static friction near
        // zero speed, so a parked car does not creep on the tiny tangential
        // gravity left by the planet's curvature. Above the roll-off it
        // becomes ordinary Coulomb-style rolling resistance.
        float rolling = (setup.Tire.RollingResistance + surface.RollingResistance) * state.Load;
        float rollForce = -Math.Clamp(longitudinal / 0.05f, -1f, 1f) * rolling;

        // Service brake and handbrake stop the wheel without overshooting zero:
        // ask for the impulse that cancels this wheel's longitudinal speed over
        // one step, then clamp it to the brake capacity. A raw sign/capacity
        // force at full strength over a 60 Hz step reverses the car's velocity
        // every tick and leaves it chattering/creeping instead of stopping.
        float brake = DrivetrainState.BrakeForce * brakeShare;
        if (DrivetrainState.Handbrake && setup.Handbrake)
            brake += DrivetrainState.HandbrakeForce * MathF.Max(0.5f, brakeShare);

        float brakeForce = 0f;
        if (brake > 0f && dt > 1e-5f && MathF.Abs(longitudinal) > 1e-4f)
        {
            float wheelMass = body.Mass / MathF.Max(1, _setups.Count);
            float stopForce = -longitudinal * wheelMass / dt;
            brakeForce = Math.Clamp(stopForce, -brake, brake);
        }

        float requested = state.DriveForce + rollForce + brakeForce + longitudinalHold;
        float longitudinalForce = Math.Clamp(requested, -availableLong, availableLong);
        state.LongitudinalForce = longitudinalForce;

        // Slip and skid are telemetry, but they are also what the wheel visual
        // and the demo HUD use to report "this tire is sliding".
        float requestedSlip = MathF.Abs(requested) - availableLong;
        state.SlipRatio = Math.Clamp(
            MathF.Abs(lateral) / MathF.Max(1f, MathF.Abs(longitudinal) + 1f),
            0f,
            1f);
        state.SkidAmount = Math.Clamp(
            MathF.Max(
                (MathF.Abs(lateral) - peakSlip * 0.8f) / peakSlip,
                requestedSlip / MathF.Max(1f, maxGrip)),
            0f,
            1f);
        state.Skidding = state.SkidAmount > 0.55f;

        Vector3 force = wheelForward * longitudinalForce + wheelRight * lateralForce;
        if (force != Vector3.Zero)
            ApplyForceAt(body, force, state.ContactPoint, position);
    }

    private void ApplyAntiRoll(IPhysicsBody body, Quaternion rotation, Vector3 up, Vector3 position)
    {
        if (Settings.AntiRollStiffness <= 0f)
            return;

        for (int i = 0; i < _setups.Count; i++)
        {
            for (int j = i + 1; j < _setups.Count; j++)
            {
                if (_setups[i].Axle != _setups[j].Axle)
                    continue;
                if (!_states[i].Grounded || !_states[j].Grounded)
                    continue;

                float delta = _states[i].Compression - _states[j].Compression;
                if (MathF.Abs(delta) < 1e-5f)
                    continue;

                float force = delta * Settings.AntiRollStiffness;
                var mountA = position + Vector3.Transform(_setups[i].Mount, rotation);
                var mountB = position + Vector3.Transform(_setups[j].Mount, rotation);
                ApplyForceAt(body, up * force, mountA, position);
                ApplyForceAt(body, -up * force, mountB, position);
            }
        }
    }

    private void ApplyAero(IPhysicsBody body, Vector3 velocity, Vector3 up)
    {
        float speed = velocity.Length();
        if (speed < 1e-4f)
            return;

        if (Settings.Downforce != 0f)
            body.AddForce(-up * (Settings.Downforce * speed * speed));

        if (Settings.Drag != 0f)
            body.AddForce(-velocity * (Settings.Drag * speed));
    }

    private SurfaceProfile ResolveSurface(in WheelSetup setup, IPhysicsBody? hitBody, VehicleSurfaceCatalog? surfaces)
    {
        if (setup.Surface is { } explicitSurface)
            return explicitSurface;

        if (surfaces is not null && surfaces.TryGet(hitBody, out var zone))
            return zone;

        return FallbackSurface;
    }

    private float AverageRadius()
    {
        float total = 0f;
        for (int i = 0; i < _setups.Count; i++)
            total += MathF.Max(0.05f, _setups[i].Radius);
        return total / MathF.Max(1, _setups.Count);
    }

    private static void ApplyForceAt(IPhysicsBody body, Vector3 force, Vector3 point, Vector3 center)
    {
        if (force == Vector3.Zero)
            return;

        body.AddForce(force);
        body.AddTorque(Vector3.Cross(point - center, force));
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static float MoveTowards(float current, float target, float maxDelta)
    {
        float delta = target - current;
        if (MathF.Abs(delta) <= maxDelta)
            return target;
        return current + MathF.Sign(delta) * maxDelta;
    }
}
