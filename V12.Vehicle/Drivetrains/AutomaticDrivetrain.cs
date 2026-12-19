using System;
using V12.Vehicle.Presets;

namespace V12.Vehicle.Drivetrains;

/// <summary>
/// A torque-curve engine with an automatic gearbox. It computes a force at the
/// contact patch from engine torque, gear ratio and wheel radius, then lets the
/// wheel model decide how much of that force the surface can actually take.
///
/// Reverse engages when brake is held near a stop, which is the usual arcade
/// mapping (S brakes, then backs up).
/// </summary>
public sealed class AutomaticDrivetrain : IVehicleDrivetrain
{
    private readonly TransmissionProfile _profile;
    private float _shiftTimer;
    private int _gear = 1;

    public AutomaticDrivetrain(TransmissionProfile profile)
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
    }

    public AutomaticDrivetrain(string presetName)
        : this(TransmissionPresets.Get(presetName))
    {
    }

    public string Name => _profile.Name;

    public TransmissionProfile Profile => _profile;

    public int Gear => _gear;

    /// <summary>Adds a little inertia between throttle and torque.</summary>
    public float ThrottleResponse { get; set; } = 10f;

    private float _throttle;

    public void Reset()
    {
        _gear = 1;
        _shiftTimer = 0f;
        _throttle = 0f;
    }

    public DrivetrainState Tick(
        in VehicleIntent intent,
        float forwardSpeed,
        float wheelRadius,
        float deltaTime)
    {
        var state = new DrivetrainState { Gear = _gear };
        float dt = MathF.Max(1e-5f, deltaTime);
        float radius = MathF.Max(0.05f, wheelRadius);

        // Hold near a stop and press brake to back up. A moving car still brakes.
        // A parked car with the handbrake on (the empty-vehicle gate) stays in
        // brake mode instead of being mapped into reverse.
        bool reverse = forwardSpeed < -0.2f ||
                       (intent.Brake > 0.05f && !intent.Handbrake && forwardSpeed < 0.6f && intent.Throttle < 0.1f);

        float targetThrottle = reverse ? intent.Brake : intent.Throttle;
        float targetBrake = reverse ? intent.Throttle : intent.Brake;

        _throttle = MoveTowards(_throttle, targetThrottle, ThrottleResponse * dt);

        float ratio;
        if (reverse)
        {
            ratio = _profile.ReverseRatio;
            _gear = -1;
        }
        else
        {
            if (_gear < 1)
                _gear = 1;

            ratio = _profile.GearRatios[Math.Clamp(_gear - 1, 0, _profile.ForwardGears - 1)];
        }

        // Wheel angular speed -> engine rpm through the selected gear.
        float wheelRpm = MathF.Abs(forwardSpeed) / (2f * MathF.PI * radius) * 60f;
        float rpm = wheelRpm * MathF.Abs(ratio) * _profile.FinalDrive;
        rpm = MathF.Max(_profile.IdleRpm, rpm);
        state.EngineRpm = MathF.Min(_profile.MaxRpm, rpm);

        // Automatic shift: one decision per tick, with a short torque cut.
        if (_shiftTimer > 0f)
        {
            _shiftTimer = MathF.Max(0f, _shiftTimer - dt);
            state.Shifting = _shiftTimer > 0f;
        }
        else if (!reverse && _profile.ForwardGears > 1)
        {
            if (state.EngineRpm > _profile.ShiftUpRpm && _gear < _profile.ForwardGears)
                BeginShift(_gear + 1);
            else if (state.EngineRpm < _profile.ShiftDownRpm && _gear > 1)
                BeginShift(_gear - 1);

            if (_shiftTimer > 0f)
                state.Shifting = true;
        }

        state.Gear = _gear;

        float torque = EngineTorqueAt(state.EngineRpm);
        state.EngineTorque = torque;

        // A shifting gearbox sends no torque for its shift window.
        float drive = state.Shifting ? 0f : _throttle;

        if (!reverse && forwardSpeed > _profile.MaxSpeed)
            drive = 0f;
        else if (reverse && forwardSpeed < -_profile.ReverseSpeed)
            drive = 0f;

        float driveForce = torque * ratio * _profile.FinalDrive * _profile.Efficiency / radius;
        state.DriveForce = driveForce * drive;

        // Brake force at the contact patch. Reverse-then-throttle still brakes.
        state.BrakeForce = targetBrake * _profile.BrakeTorque / radius;
        state.Handbrake = intent.Handbrake;
        state.HandbrakeForce = intent.Handbrake
            ? _profile.BrakeTorque * 0.85f / radius
            : 0f;

        // Engine braking only when rolling and off the throttle.
        if (drive < 0.02f && MathF.Abs(forwardSpeed) > 0.5f && !state.Shifting)
        {
            float engineBrake = _profile.EngineBrakeTorque * MathF.Abs(ratio)
                                * _profile.FinalDrive / radius;
            state.DriveForce -= MathF.Sign(forwardSpeed) * engineBrake * 0.5f;
        }

        state.DrivenWheelSpeed = forwardSpeed;
        return state;
    }

    private void BeginShift(int gear)
    {
        _gear = gear;
        _shiftTimer = MathF.Max(0.02f, _profile.ShiftTime);
    }

    private float EngineTorqueAt(float rpm)
    {
        if (_profile.MaxRpm <= _profile.IdleRpm)
            return _profile.MaxEngineTorque;

        float x = Math.Clamp((rpm - _profile.IdleRpm) / (_profile.MaxRpm - _profile.IdleRpm), 0f, 1f);
        float peak = Math.Clamp(
            (_profile.TorquePeakRpm - _profile.IdleRpm) / (_profile.MaxRpm - _profile.IdleRpm),
            0f, 1f);

        // A flat-ish curve that loses torque at both ends of the rev range.
        float curve = 1f - 0.55f * (x - peak) * (x - peak) / MathF.Max(0.08f, peak * peak);
        curve = Math.Clamp(curve, 0.28f, 1f);
        return _profile.MaxEngineTorque * curve;
    }

    private static float MoveTowards(float current, float target, float maxDelta)
    {
        float delta = target - current;
        if (MathF.Abs(delta) <= maxDelta)
            return target;
        return current + MathF.Sign(delta) * maxDelta;
    }
}
