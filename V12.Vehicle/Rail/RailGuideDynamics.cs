using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Core.Diagnostics;
using V12.Core.Interfaces.Physics;

namespace V12.Vehicle.Rail;

/// <summary>Why a rail carrier left the rails.</summary>
public enum RailDerailReason
{
    None = 0,

    /// <summary>The flange could not supply the lateral force the curve demanded.</summary>
    LateralForce = 1,

    /// <summary>The wheel would have had to pull down harder than the upstop/retaining wheel allows.</summary>
    LostContact = 2,

    /// <summary>Game code asked the carrier to derail (collision response, scripted event).</summary>
    Scripted = 3,
}

/// <summary>What the motor asks the carrier for this tick.</summary>
public struct RailDriveCommand
{
    /// <summary>Signed tractive force in newtons, positive along the path tangent (forward).</summary>
    public float DriveForce;

    /// <summary>Brake force magnitude in newtons. At a near stop it becomes a holding brake that cancels gravity along the track.</summary>
    public float BrakeForce;
}

/// <summary>
/// Tuning for <see cref="RailGuideDynamics"/>. The spring/damper values are
/// per guide point (normal values are per rail side); derive a mass-consistent
/// set with <see cref="ForMass"/> instead of hand-tuning from scratch.
/// </summary>
public struct RailGuideSettings
{
    /// <summary>Distance between the two rails a wheelset spans, or 0 for a single-beam guide.</summary>
    public float Gauge;

    /// <summary>Vertical spring per rail side contact, N/m.</summary>
    public float NormalSpring;

    /// <summary>Vertical damper per rail side contact, N per (m/s).</summary>
    public float NormalDamping;

    /// <summary>Lateral spring per guide point, N/m.</summary>
    public float LateralSpring;

    /// <summary>Lateral damper per guide point, N per (m/s).</summary>
    public float LateralDamping;

    /// <summary>
    /// Simplified Nadal criterion: the lateral guide force may reach this
    /// multiple of the guide point's normal load before the flange climbs and
    /// the carrier derails. 1.0 lets a curve pull one full g sideways.
    /// </summary>
    public float DerailRatio;

    /// <summary>How hard a retaining/upstop wheel may pull the carrier down before contact is lost, N per side.</summary>
    public float MaxDownForce;

    /// <summary>Roll-alignment stiffness for single-beam guides (gauge 0), N·m per radian.</summary>
    public float RollSpring;

    /// <summary>Roll-alignment damping for single-beam guides, N·m per (rad/s).</summary>
    public float RollDamping;

    /// <summary>Wheel/rail friction coefficient used to cap traction and braking.</summary>
    public float Adhesion;

    /// <summary>Rolling resistance coefficient, multiplied by the normal load.</summary>
    public float RollingResistance;

    /// <summary>Aerodynamic drag coefficient in N per (m/s)².</summary>
    public float DragCoefficient;

    /// <summary>
    /// A mass-consistent set: vertical mode around 14 rad/s per side contact
    /// (about 5 cm static sag), lateral mode around 8 rad/s, both well damped.
    /// Steel-on-steel adhesion (0.22) is the default so trains feel slippery
    /// unless a preset gives them rubber tyres.
    /// </summary>
    public static RailGuideSettings ForMass(float mass, int guidePointCount, float gauge = 1.435f)
    {
        mass = MathF.Max(1f, mass);
        int n = Math.Max(1, guidePointCount);

        return new RailGuideSettings
        {
            Gauge = gauge,
            // Two side contacts per guide point share the vertical load.
            NormalSpring = mass * 196f / (2f * n),
            NormalDamping = mass * 22.4f / (2f * n),
            // Whole-body lateral mode split across the guide points: about
            // 5 rad/s with damping ratio 0.7, so a curve sways the body a few
            // centimetres rather than snapping the flange cap on spawn.
            LateralSpring = mass * 25f / n,
            LateralDamping = mass * 7f / n,
            DerailRatio = 1.0f,
            MaxDownForce = mass * 20f,
            RollSpring = mass * 8f,
            RollDamping = mass * 2f,
            Adhesion = 0.22f,
            RollingResistance = 0.002f,
            DragCoefficient = mass * 0.0003f,
        };
    }
}

/// <summary>
/// The rail carrier simulation. Owns no components: hand it the physics backend,
/// a dynamic body, guide points in the body's local space and a compiled
/// <see cref="RailPath"/>, and it applies the forces that hold the body to the
/// rail for one tick. <see cref="RailCarrierComponent"/> is the scene adapter;
/// tests drive this class directly.
/// <para>
/// Each guide point is a virtual wheelset. Two rail-side contacts carry the
/// weight with a preloaded spring-damper (differential deflection gives roll and
/// pitch stability) and a lateral spring centres the wheelset between the
/// flanges. The lateral force is capped at <see cref="RailGuideSettings.DerailRatio"/>
/// times the wheelset load: when the rails would have to pull harder than that,
/// the flange climbs and the carrier derails, after which no further guidance is
/// applied and the body is a normal falling, tumbling rigid body.
/// </para>
/// </summary>
public sealed class RailGuideDynamics
{
    public RailGuideSettings Settings = RailGuideSettings.ForMass(1_000f, 2);

    public bool IsDerailed { get; private set; }
    public RailDerailReason DerailReason { get; private set; }

    /// <summary>Signed speed along the track at the reference guide point, m/s.</summary>
    public float ForwardSpeed { get; private set; }

    /// <summary>Distance along the track at the reference guide point.</summary>
    public float S { get; private set; }

    /// <summary>Total normal load carried by all wheelsets this tick, N.</summary>
    public float TotalLoad { get; private set; }

    /// <summary>Largest raw lateral force any wheelset asked for this tick, N.</summary>
    public float LateralDemand { get; private set; }

    /// <summary>Signed tractive force that actually reached the rails this tick, N.</summary>
    public float AppliedDriveForce { get; private set; }

    /// <summary>Highest fraction of available adhesion any wheelset used for drive or brake, 0..1.</summary>
    public float AdhesionUsage { get; private set; }

    public float SpeedKph => ForwardSpeed * 3.6f;

    public int GuidePointCount => _guideLocals.Count;

    public IReadOnlyList<Vector3> GuideLocals => _guideLocals;

    private readonly List<Vector3> _guideLocals = new();
    private readonly List<float> _hints = new();

    private RailFrame[] _frames = Array.Empty<RailFrame>();
    private float[] _sampleS = Array.Empty<float>();
    private Vector3[] _points = Array.Empty<Vector3>();
    private Vector3[] _normalPointA = Array.Empty<Vector3>();
    private Vector3[] _normalPointB = Array.Empty<Vector3>();
    private float[] _normalForceA = Array.Empty<float>();
    private float[] _normalForceB = Array.Empty<float>();
    private float[] _latForces = Array.Empty<float>();
    private float[] _supports = Array.Empty<float>();
    private Vector3[] _rollTorques = Array.Empty<Vector3>();
    private bool[] _hasSideB = Array.Empty<bool>();

    /// <summary>Stop tracking guide points (carrier reset or re-authoring).</summary>
    public void ClearGuidePoints()
    {
        _guideLocals.Clear();
        _hints.Clear();
    }

    /// <summary>Adds a guide point in body-local space (at rail contact height).</summary>
    public void AddGuidePoint(Vector3 localPoint)
    {
        _guideLocals.Add(localPoint);
        _hints.Add(float.NaN);
    }

    /// <summary>Clears derail state and projection hints without moving the body.</summary>
    public void Reset()
    {
        IsDerailed = false;
        DerailReason = RailDerailReason.None;
        ForwardSpeed = 0f;
        TotalLoad = 0f;
        LateralDemand = 0f;
        AppliedDriveForce = 0f;
        AdhesionUsage = 0f;
        for (int i = 0; i < _hints.Count; i++)
            _hints[i] = float.NaN;
    }

    /// <summary>Marks the carrier derailed. Guidance is skipped until <see cref="Place"/> or <see cref="Reset"/>.</summary>
    public void Derail(RailDerailReason reason)
    {
        if (IsDerailed)
            return;

        IsDerailed = true;
        DerailReason = reason == RailDerailReason.None ? RailDerailReason.Scripted : reason;
    }

    /// <summary>
    /// Puts the body on the rail at distance <paramref name="s"/> and stops it.
    /// The body's origin is placed so the midpoint of its guide points sits on
    /// the rail frame, and each guide point seeds its projection hint from that
    /// frame so a carrier on a self-crossing track stays on its own branch.
    /// </summary>
    public void Place(IPhysicsBody body, RailPath path, float s)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(path);
        if (_guideLocals.Count == 0)
            return;

        GetPlacement(path, s, out Vector3 position, out Quaternion rotation, out RailFrame frame);

        body.Position = position;
        body.Rotation = rotation;
        body.LinearVelocity = Vector3.Zero;
        body.AngularVelocity = Vector3.Zero;

        PlacePose(position, rotation, path, s, frame);
    }

    /// <summary>
    /// Seeds the carrier state as if it had just been placed at
    /// <paramref name="position"/> / <paramref name="rotation"/> on the rail at
    /// <paramref name="s"/>. Used when the element pose is written before its
    /// physics body exists.
    /// </summary>
    public void PlacePose(Vector3 position, Quaternion rotation, RailPath path, float s, in RailFrame frame)
    {
        Reset();
        S = path.Closed ? WrapS(s, path.Length) : Math.Clamp(s, 0f, path.Length);

        while (_hints.Count < _guideLocals.Count)
            _hints.Add(float.NaN);

        for (int i = 0; i < _guideLocals.Count; i++)
        {
            Vector3 point = position + Vector3.Transform(_guideLocals[i], rotation);
            float offset = Vector3.Dot(point - frame.Position, frame.Tangent);
            _hints[i] = S + offset;
        }
    }

    /// <summary>
    /// Computes the body pose that puts the carrier on the rail at
    /// <paramref name="s"/>: each guide point sits on the frame at its own
    /// longitudinal offset, and the body is aligned with the chord between the
    /// front and rear wheelsets. Placing a long car that way instead of tangent
    /// at its midpoint keeps both bogies on the curve, so a curve does not
    /// start out looking like a huge flange load.
    /// </summary>
    public void GetPlacement(
        RailPath path,
        float s,
        out Vector3 position,
        out Quaternion rotation,
        out RailFrame frame)
    {
        frame = path.Sample(s);

        int count = _guideLocals.Count;
        if (count == 0)
        {
            rotation = FrameRotation(frame);
            position = frame.Position;
            return;
        }

        int frontIndex = 0;
        int rearIndex = 0;
        float frontOffset = float.NegativeInfinity;
        float rearOffset = float.PositiveInfinity;
        Vector3 localCentroid = Vector3.Zero;

        for (int i = 0; i < count; i++)
        {
            Vector3 local = _guideLocals[i];
            localCentroid += local;
            float forwardOffset = -local.Z; // local -Z is the body's forward
            if (forwardOffset > frontOffset)
            {
                frontOffset = forwardOffset;
                frontIndex = i;
            }

            if (forwardOffset < rearOffset)
            {
                rearOffset = forwardOffset;
                rearIndex = i;
            }
        }

        localCentroid /= count;

        if (frontIndex != rearIndex && frontOffset - rearOffset > 0.05f)
        {
            // Two-point placement: put each bogie on the rail at its own
            // distance and align the body with the chord between the targets.
            Vector3 targetCentroid = Vector3.Zero;
            Vector3 frontTarget = default;
            Vector3 rearTarget = default;

            for (int i = 0; i < count; i++)
            {
                float forwardOffset = -_guideLocals[i].Z;
                Vector3 target = path.Sample(s + forwardOffset).Position;
                targetCentroid += target;
                if (i == frontIndex)
                    frontTarget = target;
                if (i == rearIndex)
                    rearTarget = target;
            }

            targetCentroid /= count;

            Vector3 forward = frontTarget - rearTarget;
            forward = forward.LengthSquared() > 1e-8f
                ? Vector3.Normalize(forward)
                : frame.Tangent;

            Vector3 up = frame.Up - forward * Vector3.Dot(frame.Up, forward);
            up = up.LengthSquared() > 1e-8f ? Vector3.Normalize(up) : frame.Up;
            Vector3 right = Vector3.Normalize(Vector3.Cross(forward, up));

            rotation = BasisRotation(forward, up, right);
            position = targetCentroid - Vector3.Transform(localCentroid, rotation);
            return;
        }

        rotation = FrameRotation(frame);
        position = frame.Position - Vector3.Transform(localCentroid, rotation);
    }

    private static Quaternion BasisRotation(Vector3 forward, Vector3 up, Vector3 right)
    {
        Vector3 x = right;
        Vector3 y = up;
        Vector3 z = -forward;

        var matrix = new Matrix4x4(
            x.X, x.Y, x.Z, 0f,
            y.X, y.Y, y.Z, 0f,
            z.X, z.Y, z.Z, 0f,
            0f, 0f, 0f, 1f);

        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(matrix));
    }

    /// <summary>
    /// Advances the carrier one fixed step: reads the body's current pose,
    /// computes rail guidance and traction forces, and adds them to the body for
    /// the upcoming physics step. Does nothing once the carrier has derailed.
    /// </summary>
    public void Step(IPhysicsBackend physics, IPhysicsBody body, RailPath path, in RailDriveCommand command, float deltaTime)
    {
        ArgumentNullException.ThrowIfNull(physics);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(path);

        if (_guideLocals.Count == 0 || deltaTime <= 0f || IsDerailed)
            return;

        using var _zone = V12Profiler.BeginZone("Rail.GuideStep", V12Profiler.Colors.Physics);

        float dt = MathF.Min(deltaTime, 0.05f);
        int count = _guideLocals.Count;
        EnsureScratch(count);

        Vector3 position = body.Position;
        Quaternion rotation = body.Rotation;
        Vector3 velocity = body.LinearVelocity;
        Vector3 angular = body.AngularVelocity;

        float mass = MathF.Max(0.001f, body.Mass);
        Vector3 gravity = physics.Gravity;
        float weight = mass * gravity.Length();
        float invCount = 1f / count;

        bool twoSides = Settings.Gauge > 0.01f;
        float halfGauge = Settings.Gauge * 0.5f;
        float preloadPerContact = twoSides ? weight * invCount * 0.5f : weight * invCount;

        Vector3 bodyRight = Vector3.Transform(Vector3.UnitX, rotation);
        Vector3 bodyUp = Vector3.Transform(Vector3.UnitY, rotation);

        bool haveReference = false;
        RailSample referenceSample = default;
        Vector3 referencePoint = default;
        Vector3 referenceVelocity = default;
        float referenceS = S;

        float supportTotal = 0f;
        float lateralDemand = 0f;
        RailDerailReason failure = RailDerailReason.None;

        // Pass 1: compute every wheelset's contact forces. Nothing is applied to
        // the body until the whole pass succeeds, so a derail this tick leaves
        // the body with no guidance forces at all rather than half a set.
        for (int i = 0; i < count; i++)
        {
            Vector3 local = _guideLocals[i];
            Vector3 point = position + Vector3.Transform(local, rotation);
            Vector3 pointVelocity = velocity + Vector3.Cross(angular, point - position);

            RailSample sample = path.Project(point, _hints[i]);
            _hints[i] = sample.S;
            RailFrame frame = sample.Frame;

            _frames[i] = frame;
            _sampleS[i] = sample.S;
            _points[i] = point;

            float support = 0f;
            if (twoSides)
            {
                bool lost = false;
                for (int sideIndex = 0; sideIndex < 2; sideIndex++)
                {
                    float side = sideIndex == 0 ? -1f : 1f;
                    Vector3 contact = point + bodyRight * (side * halfGauge);
                    Vector3 target = frame.Position + frame.Right * (side * halfGauge);
                    Vector3 contactVelocity = velocity + Vector3.Cross(angular, contact - position);

                    float errorUp = Vector3.Dot(contact - target, frame.Up);
                    float velocityUp = Vector3.Dot(contactVelocity, frame.Up);
                    float raw = preloadPerContact
                                - (Settings.NormalSpring * errorUp + Settings.NormalDamping * velocityUp);

                    if (raw < -Settings.MaxDownForce - 1f)
                    {
                        lost = true;
                        failure = RailDerailReason.LostContact;
                        break;
                    }

                    float force = MathF.Max(raw, -Settings.MaxDownForce);
                    if (force > 0f)
                        support += force;

                    if (sideIndex == 0)
                    {
                        _normalPointA[i] = contact;
                        _normalForceA[i] = force;
                    }
                    else
                    {
                        _normalPointB[i] = contact;
                        _normalForceB[i] = force;
                    }
                }

                if (lost)
                    break;

                _hasSideB[i] = true;
                _rollTorques[i] = Vector3.Zero;
            }
            else
            {
                // Single-beam guide: one contact carries the whole wheelset and
                // an explicit roll servo keeps the carrier upright relative to
                // the beam's frame.
                float errorUp = Vector3.Dot(point - frame.Position, frame.Up);
                float velocityUp = Vector3.Dot(pointVelocity, frame.Up);
                float raw = preloadPerContact
                            - 2f * (Settings.NormalSpring * errorUp + Settings.NormalDamping * velocityUp);
                float limit = 2f * Settings.MaxDownForce;

                if (raw < -limit - 1f)
                {
                    failure = RailDerailReason.LostContact;
                    break;
                }

                float force = MathF.Max(raw, -limit);
                support = MathF.Max(0f, force);
                _normalPointA[i] = point;
                _normalForceA[i] = force;
                _normalForceB[i] = 0f;
                _hasSideB[i] = false;

                Vector3 alignmentError = Vector3.Cross(bodyUp, frame.Up);
                Vector3 rollTorque = alignmentError * Settings.RollSpring
                                     - frame.Tangent * (Vector3.Dot(angular, frame.Tangent) * Settings.RollDamping);
                _rollTorques[i] = rollTorque;
                _latForces[i] = 0f; // replaced below
            }

            _supports[i] = support;

            float errorLateral = Vector3.Dot(point - frame.Position, frame.Right);
            float velocityLateral = Vector3.Dot(pointVelocity, frame.Right);
            float rawLateral = -(Settings.LateralSpring * errorLateral + Settings.LateralDamping * velocityLateral);

            float cap = MathF.Max(0f, Settings.DerailRatio * support);
            if (MathF.Abs(rawLateral) > cap + 1f)
            {
                failure = RailDerailReason.LateralForce;
                break;
            }

            _latForces[i] = Math.Clamp(rawLateral, -cap, cap);
            lateralDemand = MathF.Max(lateralDemand, MathF.Abs(rawLateral));
            supportTotal += support;

            if (!haveReference)
            {
                haveReference = true;
                referenceSample = sample;
                referencePoint = point;
                referenceVelocity = pointVelocity;
                referenceS = sample.S;
            }
        }

        if (failure != RailDerailReason.None)
        {
            Derail(failure);
            return;
        }

        if (!haveReference)
            return;

        // Pass 2: apply the contact forces that passed the derail checks.
        for (int i = 0; i < count; i++)
        {
            RailFrame frame = _frames[i];
            ApplyForceAt(body, frame.Up * _normalForceA[i], _normalPointA[i], position);
            if (_hasSideB[i])
                ApplyForceAt(body, frame.Up * _normalForceB[i], _normalPointB[i], position);
            else
                body.AddTorque(_rollTorques[i]);

            ApplyForceAt(body, frame.Right * _latForces[i], _points[i], position);
        }

        Vector3 refTangent = referenceSample.Frame.Tangent;
        float refSpeed = Vector3.Dot(referenceVelocity, refTangent);

        // Traction: share the requested force across wheelsets, each limited by
        // its own adhesive capacity.
        float appliedDrive = 0f;
        float adhesionUsage = 0f;
        if (MathF.Abs(command.DriveForce) > 1e-3f)
        {
            float share = command.DriveForce * invCount;
            for (int i = 0; i < count; i++)
            {
                float cap = Settings.Adhesion * _supports[i];
                float force = Math.Clamp(share, -cap, cap);
                ApplyForceAt(body, _frames[i].Tangent * force, _points[i], position);
                appliedDrive += force;
                adhesionUsage = MathF.Max(adhesionUsage, Usage(force, cap));
            }
        }

        // Braking: oppose motion, or hold still against gravity at a near stop.
        float brake = MathF.Max(0f, command.BrakeForce);
        if (brake > 1e-3f)
        {
            if (MathF.Abs(refSpeed) > 0.15f)
            {
                float stopCap = mass * MathF.Abs(refSpeed) / dt;
                float total = MathF.Min(brake, stopCap);
                float share = -MathF.Sign(refSpeed) * total * invCount;
                for (int i = 0; i < count; i++)
                {
                    float cap = Settings.Adhesion * _supports[i];
                    float force = Math.Clamp(share, -cap, cap);
                    ApplyForceAt(body, _frames[i].Tangent * force, _points[i], position);
                    adhesionUsage = MathF.Max(adhesionUsage, Usage(force, cap));
                }
            }
            else
            {
                float gravityAlong = mass * Vector3.Dot(gravity, refTangent);
                float residual = mass * refSpeed / dt;
                float needed = Math.Clamp(-gravityAlong - residual, -brake, brake);
                float share = needed * invCount;
                for (int i = 0; i < count; i++)
                {
                    float cap = Settings.Adhesion * _supports[i];
                    float force = Math.Clamp(share, -cap, cap);
                    ApplyForceAt(body, _frames[i].Tangent * force, _points[i], position);
                    adhesionUsage = MathF.Max(adhesionUsage, Usage(force, cap));
                }
            }
        }

        // Rolling resistance and aerodynamic drag always oppose travel.
        if (MathF.Abs(refSpeed) > 0.05f)
        {
            float rolling = Settings.RollingResistance * supportTotal;
            float drag = Settings.DragCoefficient * refSpeed * refSpeed;
            float resist = MathF.Min(rolling + drag, mass * MathF.Abs(refSpeed) / dt);
            ApplyForceAt(body, refTangent * (-MathF.Sign(refSpeed) * resist), referencePoint, position);
        }

        ForwardSpeed = refSpeed;
        S = referenceS;
        TotalLoad = supportTotal;
        LateralDemand = lateralDemand;
        AppliedDriveForce = appliedDrive;
        AdhesionUsage = adhesionUsage;
    }

    /// <summary>Builds a body rotation whose local -Z is the frame tangent and local Y is the frame up.</summary>
    public static Quaternion FrameRotation(in RailFrame frame)
    {
        Vector3 x = frame.Right;
        Vector3 y = frame.Up;
        Vector3 z = -frame.Tangent;

        var matrix = new Matrix4x4(
            x.X, x.Y, x.Z, 0f,
            y.X, y.Y, y.Z, 0f,
            z.X, z.Y, z.Z, 0f,
            0f, 0f, 0f, 1f);

        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(matrix));
    }

    private static float Usage(float force, float cap)
    {
        if (cap <= 1e-3f)
            return MathF.Abs(force) > 1e-3f ? 1f : 0f;
        return MathF.Min(1f, MathF.Abs(force) / cap);
    }

    private static float WrapS(float s, float length)
    {
        s %= length;
        if (s < 0f)
            s += length;
        return s;
    }

    private void EnsureScratch(int count)
    {
        if (_frames.Length >= count)
            return;

        _frames = new RailFrame[count];
        _sampleS = new float[count];
        _points = new Vector3[count];
        _normalPointA = new Vector3[count];
        _normalPointB = new Vector3[count];
        _normalForceA = new float[count];
        _normalForceB = new float[count];
        _latForces = new float[count];
        _supports = new float[count];
        _rollTorques = new Vector3[count];
        _hasSideB = new bool[count];
    }

    private static void ApplyForceAt(IPhysicsBody body, Vector3 force, Vector3 point, Vector3 center)
    {
        if (force == Vector3.Zero)
            return;

        body.AddForce(force);
        body.AddTorque(Vector3.Cross(point - center, force));
    }
}
