namespace V12.Skeletal;

/// <summary>
/// Tuning for <see cref="ProceduralGait"/>. Distances are fractions of the
/// rig's leg length unless the name says otherwise, so the same numbers work on
/// a 1 m and a 2 m character.
///
/// Walk and run are the two ends of one continuum: speed picks a point between
/// them for cadence, stance duty and lean. There is no clip, so these numbers
/// are the animation.
/// </summary>
public sealed class GaitSettings
{
    /// <summary>Speed that counts as a walk. Sets the stride and cadence scale.</summary>
    public float WalkSpeed { get; set; } = 1.4f;

    /// <summary>Speed that counts as a run; above this the run values hold.</summary>
    public float RunSpeed { get; set; } = 4.2f;

    /// <summary>Seconds for one full gait cycle at walk speed.</summary>
    public float WalkCycleTime { get; set; } = 1.0f;

    /// <summary>Seconds for one full gait cycle at run speed.</summary>
    public float RunCycleTime { get; set; } = 0.62f;

    /// <summary>
    /// Fraction of the cycle each foot spends planted. Above 0.5 is a walk with
    /// double support; below 0.5 is a run with a flight phase.
    /// </summary>
    public float WalkDuty { get; set; } = 0.62f;

    /// <inheritdoc cref="WalkDuty"/>
    public float RunDuty { get; set; } = 0.42f;

    /// <summary>Peak swing-foot lift, as a fraction of leg length.</summary>
    public float StepHeight { get; set; } = 0.14f;

    /// <summary>Pelvis rise and fall, as a fraction of leg length.</summary>
    public float HipBob { get; set; } = 0.035f;

    /// <summary>Sideways pelvis shift onto the stance leg, as a fraction of leg length.</summary>
    public float HipSway { get; set; } = 0.05f;

    /// <summary>
    /// How far the pelvis settles below its reference height while moving, as a
    /// fraction of leg length. This is what puts a bend in the knee, and it is
    /// also what buys forward room for the stride.
    /// </summary>
    public float HipDrop { get; set; } = 0.07f;

    /// <summary>Extra pelvis dip on landing from a jump, fraction of leg length.</summary>
    public float LandDip { get; set; } = 0.07f;

    /// <summary>Pelvis yaw with the stride, in degrees.</summary>
    public float HipYawDegrees { get; set; } = 5f;

    /// <summary>Arm swing amplitude, in degrees.</summary>
    public float ArmSwingDegrees { get; set; } = 30f;

    /// <summary>
    /// Degrees the arms are rotated down from the reference pose. A T-pose rig
    /// needs about 75; an A-pose rig needs less.
    /// </summary>
    public float ArmRestDownDegrees { get; set; } = 55f;

    /// <summary>Constant elbow bend, in degrees.</summary>
    public float ElbowBendDegrees { get; set; } = 14f;

    /// <summary>Wrist follow-through during the arm swing, in degrees.</summary>
    public float HandSwingDegrees { get; set; } = 10f;

    /// <summary>Relaxed wrist bend forward of the forearm, in degrees.</summary>
    public float HandRestBendDegrees { get; set; } = 10f;

    /// <summary>Side-to-side wrist sway with the stride, in degrees.</summary>
    public float HandSwayDegrees { get; set; } = 5f;

    /// <summary>Wrist twist with the stride, in degrees.</summary>
    public float HandTwistDegrees { get; set; } = 4f;

    /// <summary>Gentle idle wrist motion while standing still, in degrees.</summary>
    public float HandIdleDegrees { get; set; } = 2.5f;

    /// <summary>Forward torso lean at walk speed, in degrees.</summary>
    public float WalkLeanDegrees { get; set; } = 4f;

    /// <summary>Forward torso lean at run speed, in degrees.</summary>
    public float RunLeanDegrees { get; set; } = 12f;

    /// <summary>
    /// Longest leg extension allowed, as a fraction of the summed segment
    /// lengths. Keeps the knee from snapping straight at contact.
    /// </summary>
    public float MaxReachFraction { get; set; } = 0.98f;

    /// <summary>Exponential speed smoothing per second. Higher tracks input faster.</summary>
    public float SpeedSmoothing { get; set; } = 14f;

    /// <summary>Below this speed the feet are planted and the phase stops.</summary>
    public float IdleSpeed { get; set; } = 0.08f;

    /// <summary>
    /// Speed at which amplitude reaches full, as a fraction of
    /// <see cref="WalkSpeed"/>. Fades the step in from a standstill.
    /// </summary>
    public float AmplitudeSpeedFraction { get; set; } = 0.55f;
}
