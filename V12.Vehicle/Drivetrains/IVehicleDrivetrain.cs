namespace V12.Vehicle.Drivetrains;

/// <summary>
/// What the engine asks the wheels for this tick. Forces are newtons at the
/// contact patch; <see cref="DriveForce"/> is positive forward.
/// </summary>
public struct DrivetrainState
{
    public float DriveForce;
    public float BrakeForce;
    public float HandbrakeForce;
    public bool Handbrake;

    public float EngineRpm;
    public float EngineTorque;
    public int Gear;
    public bool Shifting;

    public float DrivenWheelSpeed;
}

/// <summary>
/// A swappable engine and gearbox. The vehicle adds wheels and a tire model; the
/// drivetrain only decides how much force they should make, so a combustion
/// gearbox, a single-speed electric motor or a scripted test rig can share the
/// same chassis.
/// </summary>
public interface IVehicleDrivetrain
{
    string Name { get; }

    /// <summary>Clears shift timers and gear state, usually on spawn or reset.</summary>
    void Reset();

    DrivetrainState Tick(
        in VehicleIntent intent,
        float forwardSpeed,
        float wheelRadius,
        float deltaTime);
}
