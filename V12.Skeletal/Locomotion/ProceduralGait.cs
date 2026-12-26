using System.Numerics;

namespace V12.Skeletal;

/// <summary>
/// One frame of movement handed to <see cref="ProceduralGait"/>. Speeds are in
/// metres per second; ground heights are in <b>model</b> space (the caller
/// converts a world ray hit into the character's local frame).
/// </summary>
public struct GaitInput
{
    public float DeltaTime;
    public float PlanarSpeed;

    /// <summary>
    /// Signed speed along the rig's forward axis, in metres per second.
    /// Negative walks backward. Only read when <see cref="HasMoveDirection"/>
    /// is true; otherwise <see cref="PlanarSpeed"/> is taken as forward speed.
    /// </summary>
    public float ForwardSpeed;

    /// <summary>
    /// Signed speed along the rig's left axis. Positive sidesteps left.
    /// Only read when <see cref="HasMoveDirection"/> is true.
    /// </summary>
    public float LateralSpeed;

    /// <summary>
    /// True when <see cref="ForwardSpeed"/>/<see cref="LateralSpeed"/>
    /// describe movement relative to facing. The feet then step along the
    /// actual travel direction instead of always forward.
    /// </summary>
    public bool HasMoveDirection;

    /// <summary>Yaw rate in radians per second. Leads the pelvis into the turn.</summary>
    public float TurnRate;

    /// <summary>
    /// Vertical speed in model space (positive along the rig's up axis).
    /// Magnitude past about 1.2 m/s reads as airborne: legs tuck, arms
    /// lift, and touching back down dips the pelvis. Zero when grounded
    /// or unknown.
    /// </summary>
    public float VerticalSpeed;

    /// <summary>
    /// Seated blend in [0, 1]: hips flex and knees bend as if on a chair.
    /// For vehicle seats and chairs; the caller zeroes travel speeds.
    /// </summary>
    public float SeatedBlend;

    /// <summary>
    /// Head pitch in radians, positive looking up. Applied at the neck
    /// (or head) bone after the torso work.
    /// </summary>
    public float HeadPitchRad;

    /// <summary>Ground height under the left foot, as an up-coordinate in model space.</summary>
    public float LeftGroundHeight;

    /// <summary>Ground height under the right foot, as an up-coordinate in model space.</summary>
    public float RightGroundHeight;

    public bool HasLeftGround;
    public bool HasRightGround;

    public static GaitInput Stationary(float deltaTime) => new()
    {
        DeltaTime = deltaTime,
        PlanarSpeed = 0f,
    };
}

/// <summary>Diagnostics from one <see cref="ProceduralGait.Solve"/> call.</summary>
public readonly struct GaitResult
{
    public float Phase { get; init; }
    public float Speed { get; init; }
    public float Stride { get; init; }
    public float Duty { get; init; }
    public float MoveBlend { get; init; }

    /// <summary>Pelvis offset along the rig's up axis this frame.</summary>
    public float PelvisRise { get; init; }
    public float Sway { get; init; }
    public float HipYaw { get; init; }
    public bool LeftPlanted { get; init; }
    public bool RightPlanted { get; init; }

    /// <summary>Model-space ankle target the left leg was solved toward.</summary>
    public Vector3 LeftAnkleTarget { get; init; }

    /// <summary>Model-space ankle target the right leg was solved toward.</summary>
    public Vector3 RightAnkleTarget { get; init; }
}

/// <summary>
/// Fully procedural biped locomotion: no clips, no blend tree. A distance-driven
/// phase places the feet, a pelvis solve keeps the legs inside reach, and two
/// two-bone solves turn that into bone rotations.
///
/// <para>
/// The key to a convincing walk is that the phase advances with <b>travelled
/// distance</b>, not time: during stance the foot moves backward in model space
/// at exactly body speed, so it appears pinned to the ground while the element
/// moves forward. Cadence follows from stride; when the stride is clamped by leg
/// reach, the cycle simply speeds up instead of the feet sliding.
/// </para>
///
/// <para>
/// The solver owns the whole pose for the frame: it resets every bone to the
/// reference local before writing, so a clip that happens to be playing cannot
/// leak into the result. Run it as a <c>Procedural</c> pose stage; IK and other
/// stages then layer on top.
/// </para>
/// </summary>
public sealed class ProceduralGait
{
    private float _phase;
    private float _speed;
    private Vector3 _smoothedVelocity;
    private Vector3 _stepDirection;
    private bool _hasStepDirection;
    private float _airBlend;
    private float _landBlend;
    private bool _wasAirborne;
    private bool _initialized;
    private float _time;

    private HumanoidRig? _rig;
    private int[]? _leftLeg;
    private int[]? _rightLeg;

    /// <summary>Current normalised gait phase in [0, 1).</summary>
    public float Phase => _phase;

    /// <summary>Smoothed planar speed in metres per second.</summary>
    public float Speed => _speed;

    /// <summary>Forgets phase and speed. Call when the rig changes.</summary>
    public void Reset()
    {
        _phase = 0f;
        _speed = 0f;
        _smoothedVelocity = default;
        _stepDirection = default;
        _hasStepDirection = false;
        _airBlend = 0f;
        _landBlend = 0f;
        _wasAirborne = false;
        _initialized = false;
        _time = 0f;
        _rig = null;
        _leftLeg = null;
        _rightLeg = null;
    }

    /// <summary>
    /// Builds the procedural pose for this frame into <paramref name="boneLocals"/>.
    /// The array is reset to the rig's reference locals first.
    /// </summary>
    public GaitResult Solve(
        SkeletalPoseSolver pose,
        Matrix4x4[] boneLocals,
        HumanoidRig rig,
        GaitSettings settings,
        in GaitInput input)
    {
        ArgumentNullException.ThrowIfNull(pose);
        ArgumentNullException.ThrowIfNull(boneLocals);
        ArgumentNullException.ThrowIfNull(rig);
        ArgumentNullException.ThrowIfNull(settings);

        EnsureRig(rig);

        int count = Math.Min(boneLocals.Length, rig.ReferenceLocals.Length);
        Array.Copy(rig.ReferenceLocals, boneLocals, count);

        Vector3 up = rig.Up;
        Vector3 forward = rig.Forward;
        Vector3 left = rig.Left;

        float dt = Math.Clamp(input.DeltaTime, 0f, 0.1f);
        _time += dt;

        // Velocity in model space. Without a move direction the scalar
        // planar speed is taken as forward speed (the original contract);
        // with one, backward and sideways travel keep their signs.
        Vector3 velocity = input.HasMoveDirection
            ? forward * input.ForwardSpeed + left * input.LateralSpeed
            : forward * MathF.Max(0f, input.PlanarSpeed);

        if (!_initialized)
        {
            _smoothedVelocity = velocity;
            _initialized = true;
        }
        else
        {
            float blend = 1f - MathF.Exp(-MathF.Max(0f, settings.SpeedSmoothing) * dt);
            _smoothedVelocity += (velocity - _smoothedVelocity) * blend;
        }
        _speed = _smoothedVelocity.Length();

        // The direction the feet step along: the smoothed travel
        // direction, eased so a direction change turns the steps instead
        // of snapping them. Defaults to facing.
        Vector3 planarVelocity = _smoothedVelocity - up * Vector3.Dot(_smoothedVelocity, up);
        if (planarVelocity.LengthSquared() > 1e-6f)
        {
            Vector3 desired = Vector3.Normalize(planarVelocity);
            if (!_hasStepDirection)
            {
                _stepDirection = desired;
                _hasStepDirection = true;
            }
            else if (dt > 0f)
            {
                float turnBlend = 1f - MathF.Exp(-10f * dt);
                Vector3 blended = _stepDirection + (desired - _stepDirection) * turnBlend;
                if (blended.LengthSquared() > 1e-8f)
                    _stepDirection = Vector3.Normalize(blended);
            }
        }
        else if (!_hasStepDirection)
        {
            _stepDirection = forward;
            _hasStepDirection = true;
        }

        // Airborne blend from vertical speed: fast up fast, settle a
        // little slower. Touching back down fires one landing dip.
        if (dt > 0f)
        {
            bool airborneNow = MathF.Abs(input.VerticalSpeed) > 1.2f;
            if (_wasAirborne && !airborneNow)
                _landBlend = 1f;
            _wasAirborne = airborneNow;

            float airRate = airborneNow ? 10f : 7f;
            float airK = 1f - MathF.Exp(-airRate * dt);
            _airBlend += ((airborneNow ? 1f : 0f) - _airBlend) * airK;
            _landBlend *= MathF.Exp(-3.5f * dt);
        }

        float walkSpeed = MathF.Max(0.01f, settings.WalkSpeed);
        float runSpeed = MathF.Max(walkSpeed + 0.01f, settings.RunSpeed);
        float speedT = Math.Clamp((_speed - walkSpeed) / (runSpeed - walkSpeed), 0f, 1f);

        float cycle = Lerp(settings.WalkCycleTime, settings.RunCycleTime, speedT);
        float duty = Math.Clamp(Lerp(settings.WalkDuty, settings.RunDuty, speedT), 0.2f, 0.8f);

        float amplitudeSpeed = MathF.Max(0.05f, walkSpeed * settings.AmplitudeSpeedFraction);
        float moveBlend = Smooth01(_speed / amplitudeSpeed);

        float legLength = MathF.Max(
            0.01f,
            MathF.Min(rig.LeftThighLength + rig.LeftShinLength,
                      rig.RightThighLength + rig.RightShinLength));

        float lateral = LateralReach(rig, up);
        float reach = legLength * Math.Clamp(settings.MaxReachFraction, 0.5f, 1f);

        // A stride is only reachable if the pelvis is low enough: with the leg
        // nearly straight at rest there is almost no forward room. The hip drop
        // buys that room, so the clamp has to use the vertical leg distance, not
        // just the leg length.
        float hipDrop = settings.HipDrop * legLength * moveBlend;
        float restVertical = MathF.Max(
            0.01f,
            Vector3.Dot((rig.LeftThighRest + rig.RightThighRest) * 0.5f, up)
            - rig.GroundHeight
            - (rig.LeftAnkleLift + rig.RightAnkleLift) * 0.5f);
        float vertical = MathF.Max(0.01f, restVertical - hipDrop);
        float maxHorizontal = MathF.Sqrt(MathF.Max(0f, reach * reach - vertical * vertical));

        // The pelvis also sways sideways over the stance leg; reserving
        // room for that keeps every foot target inside leg reach, so
        // planted feet actually reach the ground instead of hovering
        // short of their targets at the sway extremes.
        float swayReserve = settings.HipSway * legLength * moveBlend;
        float lateralRoom = lateral + swayReserve;
        float maxHalfStride = MathF.Sqrt(MathF.Max(0f, maxHorizontal * maxHorizontal - lateralRoom * lateralRoom));

        float stride = _speed > settings.IdleSpeed
            ? MathF.Min(_speed * MathF.Max(0.05f, cycle), 2f * maxHalfStride / duty)
            : 0f;

        if (stride > 1e-4f && dt > 0f)
        {
            // Phase advances by distance travelled along the step
            // direction, so reversing direction reverses the cycle
            // instead of moonwalking forward.
            float along = Vector3.Dot(_smoothedVelocity, _stepDirection);
            _phase = Frac(_phase + along * dt / stride);
        }

        float halfStride = stride * duty * 0.5f;
        float stepHeight = settings.StepHeight * legLength * moveBlend;

        float leftGround = input.HasLeftGround ? input.LeftGroundHeight : rig.GroundHeight;
        float rightGround = input.HasRightGround ? input.RightGroundHeight : rig.GroundHeight;

        Foot leftFoot = EvaluateFoot(_phase, duty, halfStride, stepHeight,
            leftGround - rig.GroundHeight, rig.LeftAnkleLift, rig.LeftAnkleRest,
            up, _stepDirection);
        Foot rightFoot = EvaluateFoot(_phase + 0.5f, duty, halfStride, stepHeight,
            rightGround - rig.GroundHeight, rig.RightAnkleLift, rig.RightAnkleRest,
            up, _stepDirection);

        // Pelvis: bob twice per cycle, sway toward the stance foot, settle a
        // little so the knees bend, then follow the ground the planted feet are on.
        // Sway runs perpendicular to the step direction (the body's left when
        // walking forward), so sidesteps sway fore-aft instead.
        float tau = MathF.Tau;
        float bob = -settings.HipBob * legLength * MathF.Cos(2f * tau * _phase) * moveBlend;
        float sway = settings.HipSway * legLength * MathF.Sin(tau * _phase) * moveBlend;
        Vector3 swayDir = Vector3.Cross(up, _stepDirection);
        if (swayDir.LengthSquared() < 1e-8f)
            swayDir = left;
        else
            swayDir = Vector3.Normalize(swayDir);

        float pelvisGround = PelvisGround(leftGround, rightGround, leftFoot, rightFoot);
        float desiredRise = bob + (pelvisGround - rig.GroundHeight) - hipDrop
                            - settings.LandDip * legLength * _landBlend;

        // Do not let the pelvis rise above what the planted legs can reach.
        float thighRestHeight = Vector3.Dot(
            (rig.LeftThighRest + rig.RightThighRest) * 0.5f, up);
        float maxThighHeight = float.PositiveInfinity;
        if (leftFoot.Planted)
        {
            float room = ReachHeight(rig.LeftThighRest + swayDir * sway, leftFoot.Ankle, reach, up);
            if (float.IsFinite(room))
                maxThighHeight = MathF.Min(maxThighHeight, Vector3.Dot(leftFoot.Ankle, up) + room);
        }

        if (rightFoot.Planted)
        {
            float room = ReachHeight(rig.RightThighRest + swayDir * sway, rightFoot.Ankle, reach, up);
            if (float.IsFinite(room))
                maxThighHeight = MathF.Min(maxThighHeight, Vector3.Dot(rightFoot.Ankle, up) + room);
        }

        float rise = desiredRise;
        if (float.IsFinite(maxThighHeight))
            rise = MathF.Min(rise, maxThighHeight - thighRestHeight);

        float hipYaw = -DegToRad(settings.HipYawDegrees) * MathF.Cos(tau * _phase) * moveBlend;

        // Lead the turn with the pelvis. The feet are placed in body space, so a
        // little hip yaw into the rotation is what stops a turn looking rigid.
        hipYaw += Math.Clamp(input.TurnRate * 0.08f, -0.35f, 0.35f) * moveBlend;

        ApplyModelDelta(
            boneLocals, rig,
            rig.Bone(SkeletalBoneRole.Hips),
            Quaternion.CreateFromAxisAngle(up, hipYaw),
            up * rise + swayDir * sway);

        pose.Compose(boneLocals, rig.BoneParents);

        // Lean follows the travel direction relative to facing: forward
        // travel leans in, backward travel leans back, sidesteps upright.
        float leanFactor = Vector3.Dot(_stepDirection, forward);
        ApplyTorso(pose, rig, settings, speedT, moveBlend, hipYaw, tau, up, leanFactor, input.HeadPitchRad);
        ApplyArms(pose, rig, settings, moveBlend, _phase, tau, up, _airBlend, _time);

        pose.SolveTwoBone(_leftLeg!, leftFoot.Ankle, forward);
        pose.SolveTwoBone(_rightLeg!, rightFoot.Ankle, forward);

        // Seated / airborne / landing leg pose on top of the gait solve:
        // hips flex, knees bend. Zero when grounded and moving normally.
        ApplyLegPose(pose, rig, Math.Clamp(input.SeatedBlend, 0f, 1f), _airBlend, _landBlend);

        pose.WriteLocals();

        FlattenFoot(rig, boneLocals, SkeletalBoneRole.LeftFoot, rig.LeftFootBindRotation);
        FlattenFoot(rig, boneLocals, SkeletalBoneRole.RightFoot, rig.RightFootBindRotation);

        return new GaitResult
        {
            Phase = _phase,
            Speed = _speed,
            Stride = stride,
            Duty = duty,
            MoveBlend = moveBlend,
            PelvisRise = rise,
            Sway = sway,
            HipYaw = hipYaw,
            LeftPlanted = leftFoot.Planted,
            RightPlanted = rightFoot.Planted,
            LeftAnkleTarget = leftFoot.Ankle,
            RightAnkleTarget = rightFoot.Ankle,
        };
    }

    // ── Pose pieces ─────────────────────────────────────────────────────

    private static void ApplyTorso(
        SkeletalPoseSolver pose,
        HumanoidRig rig,
        GaitSettings settings,
        float speedT,
        float moveBlend,
        float hipYaw,
        float tau,
        Vector3 up,
        float leanFactor,
        float headPitchRad)
    {
        if (rig.HasSpine)
        {
            float leanDegrees = Lerp(settings.WalkLeanDegrees, settings.RunLeanDegrees, speedT) * moveBlend * leanFactor;
            if (MathF.Abs(leanDegrees) > 1e-4f)
            {
                // Rotating about the body's left axis tips the chest forward.
                pose.RotateBone(rig.Bone(SkeletalBoneRole.Spine),
                    Quaternion.CreateFromAxisAngle(rig.Left, DegToRad(leanDegrees)));
            }
        }

        if (rig.HasChest && MathF.Abs(hipYaw) > 1e-5f)
        {
            // The shoulders counter-rotate against the pelvis so the torso stays
            // roughly facing forward while the hips swing with the stride.
            pose.RotateBone(rig.Bone(SkeletalBoneRole.Chest),
                Quaternion.CreateFromAxisAngle(up, -hipYaw * 0.7f));
        }

        // Head pitch (positive = looking up) at the neck, else the head.
        // Rotating the forward axis about the body's left axis by -pitch
        // tips it up by pitch, matching the camera convention.
        float pitch = Math.Clamp(headPitchRad, -1.2f, 1.2f);
        if (MathF.Abs(pitch) > 1e-5f)
        {
            int headBone = rig.Has(SkeletalBoneRole.Neck)
                ? rig.Bone(SkeletalBoneRole.Neck)
                : rig.Bone(SkeletalBoneRole.Head);
            if (headBone >= 0)
            {
                pose.RotateBone(headBone,
                    Quaternion.CreateFromAxisAngle(rig.Left, -pitch));
            }
        }
    }

    /// <summary>
    /// Seated / airborne / landing leg pose layered on the gait solve.
    /// Thighs flex forward about the body's right axis (-Left); knees
    /// bend the shins back. Seated reads as a chair pose, airborne as a
    /// jump tuck, landing adds a brief extra knee bend under the pelvis dip.
    /// </summary>
    private static void ApplyLegPose(
        SkeletalPoseSolver pose,
        HumanoidRig rig,
        float seated,
        float air,
        float land)
    {
        if (seated <= 1e-4f && air <= 1e-4f && land <= 1e-4f)
            return;

        float thighFlex = DegToRad(70f) * seated + DegToRad(28f) * air;
        float kneeBend = -(DegToRad(62f) * seated + DegToRad(48f) * air + DegToRad(22f) * land);
        Vector3 axis = -rig.Left;

        ApplyLegPose(pose, rig, SkeletalBoneRole.LeftUpperLeg, SkeletalBoneRole.LeftLowerLeg, axis, thighFlex, kneeBend);
        ApplyLegPose(pose, rig, SkeletalBoneRole.RightUpperLeg, SkeletalBoneRole.RightLowerLeg, axis, thighFlex, kneeBend);
    }

    private static void ApplyLegPose(
        SkeletalPoseSolver pose,
        HumanoidRig rig,
        SkeletalBoneRole thighRole,
        SkeletalBoneRole shinRole,
        Vector3 axis,
        float thighFlex,
        float kneeBend)
    {
        int thigh = rig.Bone(thighRole);
        if (thigh >= 0 && MathF.Abs(thighFlex) > 1e-5f)
            pose.RotateBone(thigh, Quaternion.CreateFromAxisAngle(axis, thighFlex));

        int shin = rig.Bone(shinRole);
        if (shin >= 0 && MathF.Abs(kneeBend) > 1e-5f)
            pose.RotateBone(shin, Quaternion.CreateFromAxisAngle(axis, kneeBend));
    }

    private static void ApplyArms(
        SkeletalPoseSolver pose,
        HumanoidRig rig,
        GaitSettings settings,
        float moveBlend,
        float phase,
        float tau,
        Vector3 up,
        float airBlend,
        float time)
    {
        if (!rig.HasArms)
            return;

        float swing = DegToRad(settings.ArmSwingDegrees) * moveBlend;
        float wave = MathF.Cos(tau * phase);
        float leftSwing = -wave * swing;
        float rightSwing = wave * swing;

        float down = DegToRad(settings.ArmRestDownDegrees);
        float elbow = DegToRad(settings.ElbowBendDegrees);

        ApplyArm(
            pose,
            rig.Bone(SkeletalBoneRole.LeftUpperArm),
            rig.Bone(SkeletalBoneRole.LeftLowerArm),
            rig.LeftArmOut, down, leftSwing, elbow, rig.Left, up);

        ApplyArm(
            pose,
            rig.Bone(SkeletalBoneRole.RightUpperArm),
            rig.Bone(SkeletalBoneRole.RightLowerArm),
            rig.RightArmOut, down, rightSwing, elbow, rig.Left, up);

        // Procedural hands: the wrist follows the arm swing with a little lag,
        // sways and twists with the stride, bends relaxed forward, and breathes
        // gently while standing still.
        ApplyHand(pose, rig, SkeletalBoneRole.LeftHand, -wave, -1f,
            settings, moveBlend, phase, tau, airBlend, time);
        ApplyHand(pose, rig, SkeletalBoneRole.RightHand, wave, 1f,
            settings, moveBlend, phase, tau, airBlend, time);

        // Airborne: lift both arms out to the sides. Rotating about the
        // forward axis raises a hanging arm outward (left +, right -).
        if (airBlend > 1e-4f)
        {
            float raise = DegToRad(42f) * airBlend;
            int leftArm = rig.Bone(SkeletalBoneRole.LeftUpperArm);
            if (leftArm >= 0)
                pose.RotateBone(leftArm, Quaternion.CreateFromAxisAngle(rig.Forward, raise));
            int rightArm = rig.Bone(SkeletalBoneRole.RightUpperArm);
            if (rightArm >= 0)
                pose.RotateBone(rightArm, Quaternion.CreateFromAxisAngle(rig.Forward, -raise));
        }
    }

    private static void ApplyHand(
        SkeletalPoseSolver pose,
        HumanoidRig rig,
        SkeletalBoneRole role,
        float armForward,
        float sideSign,
        GaitSettings settings,
        float moveBlend,
        float phase,
        float tau,
        float airBlend,
        float time)
    {
        int hand = rig.Bone(role);
        if (hand < 0)
            return;

        float idle = MathF.Sin(time * 1.6f + (sideSign > 0f ? 0.7f : 0f));
        float idleDeg = DegToRad(settings.HandIdleDegrees);

        float bend = DegToRad(settings.HandRestBendDegrees)
                     - armForward * DegToRad(settings.HandSwingDegrees) * moveBlend
                     + idle * idleDeg * 0.6f
                     + airBlend * DegToRad(14f);
        float sway = MathF.Sin(tau * phase) * DegToRad(settings.HandSwayDegrees) * moveBlend * sideSign
                     + idle * idleDeg * 0.4f;
        float twist = MathF.Sin(tau * phase + 0.5f) * DegToRad(settings.HandTwistDegrees) * moveBlend * sideSign
                      + idle * idleDeg * 0.25f;

        if (MathF.Abs(bend) > 1e-4f)
            pose.RotateBone(hand, Quaternion.CreateFromAxisAngle(-rig.Left, bend));
        if (MathF.Abs(sway) > 1e-4f)
            pose.RotateBone(hand, Quaternion.CreateFromAxisAngle(rig.Forward, sway));
        if (MathF.Abs(twist) > 1e-4f)
            pose.RotateBone(hand, Quaternion.CreateFromAxisAngle(rig.Up, twist));
    }

    private static void ApplyArm(
        SkeletalPoseSolver pose,
        int upperArm,
        int lowerArm,
        Vector3 armOut,
        float down,
        float swing,
        float elbow,
        Vector3 left,
        Vector3 up)
    {
        if (upperArm < 0)
            return;

        // Down first (about up x armOut), then swing (about the body's right),
        // so the arm hangs and then travels fore and aft. Quaternion
        // composition applies the right operand first, and rotating a
        // sideways T-pose arm about the body's right axis before lowering
        // it would swing nothing at all - the arm lies along that axis.
        Quaternion downRotation = Quaternion.CreateFromAxisAngle(
            NormalizeOr(Vector3.Cross(up, armOut), Vector3.UnitZ), down);
        Quaternion swingRotation = Quaternion.CreateFromAxisAngle(-left, swing);
        Quaternion combined = Quaternion.Multiply(swingRotation, downRotation);

        pose.RotateBone(upperArm, combined);

        if (lowerArm >= 0)
        {
            float bend = elbow + MathF.Max(0f, swing) * 0.6f;
            pose.RotateBone(lowerArm, Quaternion.CreateFromAxisAngle(-left, bend));
        }
    }

    // ── Feet ────────────────────────────────────────────────────────────

    private readonly struct Foot
    {
        public readonly Vector3 Ankle;
        public readonly bool Planted;

        public Foot(Vector3 ankle, bool planted)
        {
            Ankle = ankle;
            Planted = planted;
        }
    }

    private static Foot EvaluateFoot(
        float phase,
        float duty,
        float halfStride,
        float liftHeight,
        float groundDelta,
        float ankleLift,
        Vector3 rest,
        Vector3 up,
        Vector3 stepDirection)
    {
        float p = Frac(phase);
        float z;
        float lift;
        bool planted;

        if (p < duty)
        {
            float t = p / duty;
            z = halfStride - 2f * halfStride * t;
            lift = 0f;
            planted = true;
        }
        else
        {
            float t = (p - duty) / MathF.Max(1e-5f, 1f - duty);
            float eased = t * t * (3f - 2f * t);
            z = -halfStride + 2f * halfStride * eased;
            lift = liftHeight * MathF.Sin(MathF.PI * t);
            planted = false;
        }

        Vector3 ankle = rest
                        + stepDirection * z
                        + up * (groundDelta + lift);

        return new Foot(ankle, planted);
    }

    private static float PelvisGround(
        float leftGround,
        float rightGround,
        Foot left,
        Foot right)
    {
        int count = 0;
        float sum = 0f;

        if (left.Planted)
        {
            sum += leftGround;
            count++;
        }

        if (right.Planted)
        {
            sum += rightGround;
            count++;
        }

        if (count > 0)
            return sum / count;

        return (leftGround + rightGround) * 0.5f;
    }

    /// <summary>
    /// Vertical room left on the leg once the horizontal reach is taken out.
    /// NaN when the target is at or beyond the reach limit, because lowering the
    /// pelvis cannot help a leg that is already fully extended sideways.
    /// </summary>
    private static float ReachHeight(Vector3 thighRest, Vector3 ankle, float reach, Vector3 up)
    {
        Vector3 offset = ankle - thighRest;
        Vector3 horizontal = offset - up * Vector3.Dot(offset, up);
        float distance = horizontal.Length();
        if (distance >= reach)
            return float.NaN;

        return MathF.Sqrt(MathF.Max(0f, reach * reach - distance * distance));
    }

    private static float LateralReach(HumanoidRig rig, Vector3 up)
    {
        Vector3 left = rig.LeftAnkleRest - rig.LeftThighRest;
        Vector3 right = rig.RightAnkleRest - rig.RightThighRest;
        float l = (left - up * Vector3.Dot(left, up)).Length();
        float r = (right - up * Vector3.Dot(right, up)).Length();
        return MathF.Max(l, r);
    }

    private static void FlattenFoot(
        HumanoidRig rig,
        Matrix4x4[] boneLocals,
        SkeletalBoneRole role,
        Quaternion bindRotation)
    {
        int foot = rig.Bone(role);
        if (foot < 0)
            return;

        Matrix4x4 model = rig.ModelMatrix(boneLocals, foot);
        Matrix4x4 parent = rig.ModelMatrix(boneLocals, rig.BoneParents[foot]);

        Matrix4x4 desired = Matrix4x4.CreateFromQuaternion(bindRotation);
        desired.Translation = model.Translation;

        boneLocals[foot] = Matrix4x4.Invert(parent, out Matrix4x4 inverseParent)
            ? desired * inverseParent
            : desired;
    }

    // ── Hips ────────────────────────────────────────────────────────────

    private static void ApplyModelDelta(
        Matrix4x4[] boneLocals,
        HumanoidRig rig,
        int bone,
        Quaternion rotation,
        Vector3 translation)
    {
        if (bone < 0 || bone >= boneLocals.Length)
            return;

        Matrix4x4 bindModel = rig.ModelMatrix(rig.ReferenceLocals, bone);
        int parentBone = rig.BoneParents[bone];
        Matrix4x4 bindParent = parentBone >= 0
            ? rig.ModelMatrix(rig.ReferenceLocals, parentBone)
            : Matrix4x4.Identity;

        Vector3 pivot = bindModel.Translation;
        Vector3 rotatedPivot = Vector3.Transform(pivot, rotation);

        Matrix4x4 delta = Matrix4x4.CreateFromQuaternion(rotation);
        delta.Translation = pivot - rotatedPivot + translation;

        Matrix4x4 model = bindModel * delta;

        boneLocals[bone] = Matrix4x4.Invert(bindParent, out Matrix4x4 inverseParent)
            ? model * inverseParent
            : model;
    }

    // ── Helpers ─────────────────────────────────────────────────────────

    private void EnsureRig(HumanoidRig rig)
    {
        if (ReferenceEquals(_rig, rig) && _leftLeg is not null && _rightLeg is not null)
            return;

        _rig = rig;
        _leftLeg = new[]
        {
            rig.Bone(SkeletalBoneRole.LeftUpperLeg),
            rig.Bone(SkeletalBoneRole.LeftLowerLeg),
            rig.Bone(SkeletalBoneRole.LeftFoot),
        };
        _rightLeg = new[]
        {
            rig.Bone(SkeletalBoneRole.RightUpperLeg),
            rig.Bone(SkeletalBoneRole.RightLowerLeg),
            rig.Bone(SkeletalBoneRole.RightFoot),
        };
    }

    private static float Frac(float value)
    {
        value -= MathF.Floor(value);
        return value < 0f ? value + 1f : value;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);

    private static float Smooth01(float value)
    {
        float t = Math.Clamp(value, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float DegToRad(float degrees) => degrees * (MathF.PI / 180f);

    private static Vector3 NormalizeOr(Vector3 value, Vector3 fallback) =>
        value.LengthSquared() > 1e-8f ? Vector3.Normalize(value) : fallback;
}
