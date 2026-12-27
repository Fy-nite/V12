using System;
using System.Numerics;
using V12.Components;
using V12.Components.Renderables;
using V12.Core.Input;
using V12.Skeletal;

namespace V12.Avatar;

/// <summary>Fallback finger pose used when no driver hand skeleton is available.</summary>
public enum AvatarHandBasePose
{
    /// <summary>Natural rested hand: slight curl at every joint, thumb close to the palm.</summary>
    Relaxed = 0,
    /// <summary>Straight, spread fingers from the rig's rest pose.</summary>
    Open = 1,
    /// <summary>Clenched hand.</summary>
    Fist = 2,
    /// <summary>Index extended, the other fingers curled.</summary>
    Point = 3,
    /// <summary>Thumb and index brought together, the remaining fingers loosely curled.</summary>
    Pinch = 4,
    /// <summary>Closed grip around a handle or tool.</summary>
    Grip = 5,
}

/// <summary>
/// Canonical finger pose capture and packing for the rigged low-poly hands.
///
/// The pose is a list of 20 palm-local segment directions (5 fingers x 4
/// segments): canonical +X points toward the thumb/index side, +Y along the
/// fingers, +Z out of the palm. Directions are independent of hand size,
/// skeleton axes and world floating origin, and are encoded as 40 bytes
/// (yaw + pitch per segment) for replication.
/// </summary>
public static class AvatarHandPose
{
    public const int FingerCount = 5;
    public const int SegmentsPerFinger = 4;
    public const int DirectionCount = FingerCount * SegmentsPerFinger;
    public const int PackedLength = DirectionCount * 2;

    public const int Thumb = 0;
    public const int Index = 1;
    public const int Middle = 2;
    public const int Ring = 3;
    public const int Little = 4;

    /// <summary>Model bone chain per finger, root to tip.</summary>
    public static readonly string[][] FingerBones =
    {
        new[] { "ThumbMetacarpal", "ThumbProximal", "ThumbIntermediate", "ThumbDistal" },
        new[] { "IndexMetacarpal", "IndexProximal", "IndexIntermediate", "IndexDistal" },
        new[] { "MiddleMetacarpal", "MiddleProximal", "MiddleIntermediate", "MiddleDistal" },
        new[] { "RingMetacarpal", "RingProximal", "RingIntermediate", "RingDistal" },
        new[] { "LittleMetacarpal", "LittleProximal", "LittleIntermediate", "LittleDistal" },
    };

    /// <summary>
    /// Sign multiplying <c>cross(side, up)</c> to point out of the palm, where
    /// <c>side = index - little</c> and <c>up = middleProximal - wrist</c>. For a
    /// physical right hand that cross points out of the palm; for a left hand
    /// it points through the back of the hand.
    /// </summary>
    public static float PalmSign(HandSide side) => side == HandSide.Right ? 1f : -1f;

    public static bool IsValidPacked(ReadOnlySpan<byte> packed)
        => packed.Length == PackedLength;

    /// <summary>
    /// Canonical finger directions map straight into the right hand's model
    /// frame (+X thumb side, +Y fingers, +Z palm). The left hand model is
    /// mirrored across X, so its canonical X is negated.
    /// </summary>
    public static Vector3 ModelFromCanonical(Vector3 canonical, HandSide side)
        => side == HandSide.Left
            ? new Vector3(-canonical.X, canonical.Y, canonical.Z)
            : canonical;

    /// <summary>The inverse of <see cref="ModelFromCanonical"/> (mirroring X is its own inverse).</summary>
    public static Vector3 CanonicalFromModel(Vector3 model, HandSide side)
        => ModelFromCanonical(model, side);

    /// <summary>
    /// Converts OpenXR hand joints (tracking space) into packed canonical
    /// segment directions. Returns false when the frame is missing the wrist
    /// or knuckle anchors or any finger segment.
    /// </summary>
    public static bool TryCapture(ReadOnlySpan<XRHandJointSample> joints, HandSide side, Span<byte> destination)
    {
        if (joints.Length < XRHandTracking.JointCount || destination.Length < PackedLength)
            return false;

        if (!TryPosition(joints, XRHandJoint.Wrist, out Vector3 wrist)
            || !TryPosition(joints, XRHandJoint.MiddleProximal, out Vector3 middleProximal)
            || !TryPosition(joints, XRHandJoint.IndexProximal, out Vector3 indexProximal)
            || !TryPosition(joints, XRHandJoint.LittleProximal, out Vector3 littleProximal))
            return false;

        Vector3 upAxis = middleProximal - wrist;
        Vector3 sideRaw = indexProximal - littleProximal;
        float upLength = upAxis.Length();
        if (!float.IsFinite(upLength) || upLength < 1e-4f || sideRaw.LengthSquared() < 1e-8f)
            return false;
        upAxis /= upLength;

        Vector3 sideAxis = sideRaw - upAxis * Vector3.Dot(sideRaw, upAxis);
        float sideLength = sideAxis.Length();
        if (sideLength < 1e-4f)
            return false;
        sideAxis /= sideLength;

        Vector3 cross = Vector3.Cross(sideAxis, upAxis);
        float crossLength = cross.Length();
        if (crossLength < 1e-4f)
            return false;
        Vector3 palmAxis = cross / crossLength * PalmSign(side);

        // Thumb: the rig's four thumb bones run CMC -> MCP -> IP -> tip.
        // OpenXR supplies three segments (metacarpal, proximal, distal), so
        // the distal direction is shared by its last two bones.
        if (!TrySegment(joints, sideAxis, upAxis, palmAxis,
                XRHandJoint.ThumbMetacarpal, XRHandJoint.ThumbProximal, out Vector3 t0)
            || !TrySegment(joints, sideAxis, upAxis, palmAxis,
                XRHandJoint.ThumbProximal, XRHandJoint.ThumbDistal, out Vector3 t1)
            || !TrySegment(joints, sideAxis, upAxis, palmAxis,
                XRHandJoint.ThumbDistal, XRHandJoint.ThumbTip, out Vector3 t2))
            return false;

        Span<Vector3> directions = stackalloc Vector3[DirectionCount];
        directions[0] = t0;
        directions[1] = t1;
        directions[2] = t2;
        directions[3] = t2;

        for (int finger = Index; finger <= Little; finger++)
        {
            int baseJoint = 6 + (finger - Index) * 5;
            // The rig mirrors the OpenXR finger hierarchy bone for bone:
            // metacarpal (carpal base to knuckle), proximal (knuckle to PIP),
            // intermediate (PIP to DIP) and distal (DIP to tip). Every one of
            // the four OpenXR segments drives its own bone; dropping the
            // metacarpal segment would bend the finger from inside the palm.
            if (!TrySegment(joints, sideAxis, upAxis, palmAxis,
                    (XRHandJoint)(baseJoint + 0), (XRHandJoint)(baseJoint + 1), out Vector3 s0)
                || !TrySegment(joints, sideAxis, upAxis, palmAxis,
                    (XRHandJoint)(baseJoint + 1), (XRHandJoint)(baseJoint + 2), out Vector3 s1)
                || !TrySegment(joints, sideAxis, upAxis, palmAxis,
                    (XRHandJoint)(baseJoint + 2), (XRHandJoint)(baseJoint + 3), out Vector3 s2)
                || !TrySegment(joints, sideAxis, upAxis, palmAxis,
                    (XRHandJoint)(baseJoint + 3), (XRHandJoint)(baseJoint + 4), out Vector3 s3))
                return false;

            int offset = finger * SegmentsPerFinger;
            directions[offset + 0] = s0;
            directions[offset + 1] = s1;
            directions[offset + 2] = s2;
            directions[offset + 3] = s3;
        }

        Pack(directions, destination);
        return true;
    }

    private static bool TrySegment(
        ReadOnlySpan<XRHandJointSample> joints,
        Vector3 sideAxis,
        Vector3 upAxis,
        Vector3 palmAxis,
        XRHandJoint from,
        XRHandJoint to,
        out Vector3 direction)
    {
        direction = default;
        if (!TryPosition(joints, from, out Vector3 a) || !TryPosition(joints, to, out Vector3 b))
            return false;
        Vector3 delta = b - a;
        float length = delta.Length();
        if (!float.IsFinite(length) || length < 1e-5f)
            return false;
        delta /= length;
        direction = new Vector3(
            Vector3.Dot(delta, sideAxis),
            Vector3.Dot(delta, upAxis),
            Vector3.Dot(delta, palmAxis));
        return true;
    }

    public static void Decode(ReadOnlySpan<byte> packed, Span<Vector3> directions)
    {
        if (directions.Length < DirectionCount)
            throw new ArgumentException($"Expected {DirectionCount} direction slots.", nameof(directions));
        if (packed.Length < PackedLength)
            throw new ArgumentException($"Expected {PackedLength} packed bytes.", nameof(packed));

        for (int i = 0; i < DirectionCount; i++)
            directions[i] = UnpackDirection(packed[i * 2], packed[i * 2 + 1]);
    }

    /// <summary>
    /// Builds a fallback pose in canonical coordinates from the model's own
    /// rest finger directions plus a table of curl/opposition angles. This
    /// keeps the hand's rest shape when no driver skeleton is present.
    /// </summary>
    public static void BuildBasePose(
        AvatarHandBasePose pose,
        ReadOnlySpan<Vector3> restCanonical,
        Span<Vector3> directions)
    {
        if (restCanonical.Length < DirectionCount || directions.Length < DirectionCount)
            throw new ArgumentException("Expected 20 finger segment directions.");

        // Thumb: opposition around canonical Z (swing toward the fingers) and
        // cumulative flexion around canonical X (toward the palm).
        GetThumbPose(pose, out float oppositionDeg, out float curl0, out float curl1, out float curl2);
        float opposition = DegToRad(oppositionDeg * 0.5f);
        Quaternion oppose = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, opposition);
        float c0 = DegToRad(curl0);
        float c1 = DegToRad(curl1);
        float c2 = DegToRad(curl2);
        directions[0] = Normalize(Vector3.Transform(restCanonical[0], oppose));
        directions[1] = Normalize(Vector3.Transform(
            Vector3.Transform(restCanonical[1], oppose),
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, c0)));
        directions[2] = Normalize(Vector3.Transform(
            Vector3.Transform(restCanonical[2], oppose),
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, c0 + c1)));
        directions[3] = Normalize(Vector3.Transform(
            Vector3.Transform(restCanonical[3], oppose),
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, c0 + c1 + c2)));

        for (int finger = Index; finger <= Little; finger++)
        {
            GetFingerPose(pose, finger, out float mcpDeg, out float pipDeg, out float dipDeg);
            float mcp = DegToRad(mcpDeg);
            float pip = DegToRad(pipDeg);
            float dip = DegToRad(dipDeg);
            int offset = finger * SegmentsPerFinger;
            // The metacarpal bone (slot 0) stays with the palm; the knuckle
            // bend (MCP) turns the proximal bone, PIP the intermediate bone
            // and DIP the distal bone.
            directions[offset + 0] = Normalize(restCanonical[offset + 0]);
            directions[offset + 1] = Normalize(Vector3.Transform(
                restCanonical[offset + 1], Quaternion.CreateFromAxisAngle(Vector3.UnitX, mcp)));
            directions[offset + 2] = Normalize(Vector3.Transform(
                restCanonical[offset + 2], Quaternion.CreateFromAxisAngle(Vector3.UnitX, mcp + pip)));
            directions[offset + 3] = Normalize(Vector3.Transform(
                restCanonical[offset + 3], Quaternion.CreateFromAxisAngle(Vector3.UnitX, mcp + pip + dip)));
        }
    }

    /// <summary>Shortest-arc rotation taking one unit vector to another.</summary>
    public static Quaternion ShortestArc(Vector3 from, Vector3 to)
    {
        float fromLength = from.Length();
        float toLength = to.Length();
        if (fromLength < 1e-7f || toLength < 1e-7f)
            return Quaternion.Identity;

        from /= fromLength;
        to /= toLength;
        float dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);

        if (dot > 0.999999f)
            return Quaternion.Identity;

        if (dot < -0.999999f)
        {
            // Opposite directions: pick any perpendicular axis to spin 180 degrees.
            Vector3 helper = MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
            Vector3 axis = Vector3.Normalize(Vector3.Cross(from, helper));
            return Quaternion.CreateFromAxisAngle(axis, MathF.PI);
        }

        Vector3 cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross, 1f + dot));
    }

    private static void GetThumbPose(AvatarHandBasePose pose, out float opposition, out float c0, out float c1, out float c2)
    {
        switch (pose)
        {
            case AvatarHandBasePose.Open:
                opposition = 0f; c0 = 0f; c1 = 0f; c2 = 0f; break;
            case AvatarHandBasePose.Fist:
                opposition = 38f; c0 = 24f; c1 = 32f; c2 = 20f; break;
            case AvatarHandBasePose.Grip:
                opposition = 42f; c0 = 22f; c1 = 30f; c2 = 18f; break;
            case AvatarHandBasePose.Point:
                opposition = 26f; c0 = 16f; c1 = 20f; c2 = 12f; break;
            case AvatarHandBasePose.Pinch:
                opposition = 30f; c0 = 16f; c1 = 22f; c2 = 14f; break;
            default: // Relaxed
                opposition = 14f; c0 = 7f; c1 = 11f; c2 = 7f; break;
        }
    }

    private static void GetFingerPose(AvatarHandBasePose pose, int finger, out float mcp, out float pip, out float dip)
    {
        const float curledMcp = 70f;
        const float curledPip = 90f;
        const float curledDip = 55f;
        float relaxedMcp = finger == Index ? 15f : 18f;
        float relaxedPip = finger == Index ? 25f : 29f;
        float relaxedDip = finger == Index ? 12f : 14f;

        switch (pose)
        {
            case AvatarHandBasePose.Open:
                mcp = pip = dip = 0f;
                break;
            case AvatarHandBasePose.Fist:
                mcp = curledMcp; pip = curledPip; dip = curledDip;
                break;
            case AvatarHandBasePose.Grip:
                mcp = 68f; pip = 88f; dip = 50f;
                break;
            case AvatarHandBasePose.Point:
                if (finger == Index) { mcp = pip = dip = 0f; break; }
                mcp = curledMcp; pip = curledPip; dip = curledDip;
                break;
            case AvatarHandBasePose.Pinch:
                if (finger == Index) { mcp = 32f; pip = 42f; dip = 22f; break; }
                mcp = 10f; pip = 16f; dip = 10f;
                break;
            default: // Relaxed
                mcp = relaxedMcp;
                pip = relaxedPip;
                dip = relaxedDip;
                break;
        }

        // Vary the relaxed curl slightly across the hand so it does not look
        // like a mannequin's flat open fingers.
        if (pose == AvatarHandBasePose.Relaxed)
        {
            mcp += finger * 1.0f;
            pip += finger * 1.5f;
            dip += finger * 0.8f;
        }
    }

    private static bool TryPosition(ReadOnlySpan<XRHandJointSample> joints, XRHandJoint joint, out Vector3 position)
    {
        int index = (int)joint;
        if (index < 0 || index >= joints.Length || !joints[index].PositionValid)
        {
            position = default;
            return false;
        }
        position = joints[index].Position;
        return float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z);
    }

    private static void Pack(ReadOnlySpan<Vector3> directions, Span<byte> destination)
    {
        for (int i = 0; i < DirectionCount; i++)
        {
            Vector3 d = Normalize(directions[i]);
            float yaw = MathF.Atan2(d.X, d.Y);
            float pitch = MathF.Asin(Math.Clamp(d.Z, -1f, 1f));
            destination[i * 2] = Quantize(yaw, MathF.PI);
            destination[i * 2 + 1] = Quantize(pitch, MathF.PI * 0.5f);
        }
    }

    private static byte Quantize(float value, float halfRange)
    {
        float normalized = Math.Clamp(value / halfRange, -1f, 1f);
        return (byte)Math.Clamp((int)MathF.Round((normalized * 0.5f + 0.5f) * 255f), 0, 255);
    }

    private static Vector3 UnpackDirection(byte yawByte, byte pitchByte)
    {
        float yaw = ((yawByte / 255f) * 2f - 1f) * MathF.PI;
        float pitch = ((pitchByte / 255f) * 2f - 1f) * (MathF.PI * 0.5f);
        float cosPitch = MathF.Cos(pitch);
        return new Vector3(cosPitch * MathF.Sin(yaw), cosPitch * MathF.Cos(yaw), MathF.Sin(pitch));
    }

    private static float DegToRad(float degrees) => degrees * (MathF.PI / 180f);

    private static Vector3 Normalize(Vector3 value)
    {
        float length = value.Length();
        return length > 1e-7f ? value / length : Vector3.UnitY;
    }
}

/// <summary>
/// Poses the canonical finger chains of an imported hand skeleton in its own
/// model space. Each finger segment (bone +Y axis) is aimed at its canonical
/// target direction in root-to-tip order; the palm geometry is untouched.
/// </summary>
public static class AvatarHandRig
{
    /// <summary>Fills <paramref name="fingerBones"/> (20 slots, finger-major) with bone indices, or -1.</summary>
    public static bool TryResolveFingerBones(SkeletonAsset asset, Span<int> fingerBones)
    {
        if (asset is null || fingerBones.Length < AvatarHandPose.DirectionCount)
            return false;

        bool complete = true;
        for (int finger = 0; finger < AvatarHandPose.FingerCount; finger++)
        {
            string[] chain = AvatarHandPose.FingerBones[finger];
            for (int segment = 0; segment < AvatarHandPose.SegmentsPerFinger; segment++)
            {
                int bone = asset.IndexOfBone(chain[segment]);
                fingerBones[finger * AvatarHandPose.SegmentsPerFinger + segment] = bone;
                if (bone < 0)
                    complete = false;
            }
        }
        return complete;
    }

    /// <summary>
    /// Reads the skeleton's reference finger segment directions in canonical
    /// palm coordinates (for base-pose construction).
    /// </summary>
    public static bool ReadRestCanonical(
        SkeletonAsset asset,
        ReadOnlySpan<int> fingerBones,
        HandSide side,
        Span<Vector3> restCanonical)
    {
        if (asset is null
            || fingerBones.Length < AvatarHandPose.DirectionCount
            || restCanonical.Length < AvatarHandPose.DirectionCount
            || asset.BoneCount <= 0)
            return false;

        var locals = new Matrix4x4[asset.BoneCount];
        for (int i = 0; i < locals.Length; i++)
            locals[i] = asset.ReferenceLocals[i];
        var parents = new int[asset.BoneCount];
        for (int i = 0; i < parents.Length; i++)
            parents[i] = asset.BoneParents[i];

        Matrix4x4[] model = SkeletalIk.ComposeModel(locals, parents);
        for (int i = 0; i < AvatarHandPose.DirectionCount; i++)
        {
            int bone = fingerBones[i];
            if (bone < 0 || bone >= model.Length)
            {
                restCanonical[i] = Vector3.UnitY;
                continue;
            }

            Vector3 direction = Vector3.TransformNormal(Vector3.UnitY, model[bone]);
            float length = direction.Length();
            restCanonical[i] = length > 1e-6f
                ? AvatarHandPose.CanonicalFromModel(direction / length, side)
                : Vector3.UnitY;
        }
        return true;
    }

    /// <summary>
    /// Aims every finger bone at the corresponding canonical target direction
    /// using the already-composed <paramref name="solver"/>. Call
    /// <see cref="SkeletalPoseSolver.WriteLocals"/> afterwards.
    /// </summary>
    public static void Apply(
        SkeletalPoseSolver solver,
        ReadOnlySpan<int> fingerBones,
        HandSide side,
        ReadOnlySpan<Vector3> canonicalDirections)
    {
        if (solver is null
            || fingerBones.Length < AvatarHandPose.DirectionCount
            || canonicalDirections.Length < AvatarHandPose.DirectionCount)
            return;

        for (int finger = 0; finger < AvatarHandPose.FingerCount; finger++)
        {
            int offset = finger * AvatarHandPose.SegmentsPerFinger;
            for (int segment = 0; segment < AvatarHandPose.SegmentsPerFinger; segment++)
            {
                int slot = offset + segment;
                int bone = fingerBones[slot];
                if (bone < 0)
                    continue;

                Vector3 target = AvatarHandPose.ModelFromCanonical(canonicalDirections[slot], side);
                float targetLength = target.Length();
                if (targetLength < 1e-6f)
                    continue;
                target /= targetLength;

                Vector3 current = Vector3.TransformNormal(Vector3.UnitY, solver.BoneModelMatrix(bone));
                float currentLength = current.Length();
                if (currentLength < 1e-6f)
                    continue;
                current /= currentLength;

                solver.RotateBone(bone, AvatarHandPose.ShortestArc(current, target));
            }
        }
    }

    /// <summary>
    /// Aims the finger bones at tracked canonical directions with a consistent
    /// finger-plane roll. Segment +Y follows the target direction and the
    /// lateral axis follows the finger's bend plane (estimated from the PIP and
    /// DIP bends, falling back to the transported rest hinge when straight), so
    /// shortest-arc twist cannot accumulate down a finger. The first bone of
    /// each finger (the metacarpal, which sits in the palm/thenar) only takes
    /// the shortest-arc aim so palm skin is not rolled by finger spread.
    /// </summary>
    public static void ApplyTracked(
        SkeletalPoseSolver solver,
        ReadOnlySpan<int> fingerBones,
        HandSide side,
        ReadOnlySpan<Vector3> canonicalDirections,
        ReadOnlySpan<Vector3> restCanonical)
    {
        if (solver is null
            || fingerBones.Length < AvatarHandPose.DirectionCount
            || canonicalDirections.Length < AvatarHandPose.DirectionCount
            || restCanonical.Length < AvatarHandPose.DirectionCount)
            return;

        Span<Vector3> target = stackalloc Vector3[AvatarHandPose.SegmentsPerFinger];
        Span<Vector3> rest = stackalloc Vector3[AvatarHandPose.SegmentsPerFinger];
        Span<Vector3> restLateral = stackalloc Vector3[AvatarHandPose.SegmentsPerFinger];
        Span<Matrix4x4> absolute = stackalloc Matrix4x4[AvatarHandPose.SegmentsPerFinger];

        for (int finger = 0; finger < AvatarHandPose.FingerCount; finger++)
        {
            int offset = finger * AvatarHandPose.SegmentsPerFinger;
            for (int s = 0; s < AvatarHandPose.SegmentsPerFinger; s++)
            {
                Vector3 t = canonicalDirections[offset + s];
                Vector3 d = restCanonical[offset + s];
                t = t.LengthSquared() > 1e-12f ? Vector3.Normalize(t) : Vector3.UnitY;
                d = d.LengthSquared() > 1e-12f ? Vector3.Normalize(d) : Vector3.UnitY;
                target[s] = t;
                rest[s] = d;

                Vector3 lateral = Vector3.Cross(d, Vector3.UnitZ);
                if (lateral.LengthSquared() < 1e-8f)
                    lateral = Vector3.Cross(d, Vector3.UnitX);
                restLateral[s] = lateral.LengthSquared() > 1e-12f
                    ? Vector3.Normalize(lateral)
                    : Vector3.UnitX;
            }

            // Finger-plane hinge in canonical space: the PIP and DIP bends
            // describe the plane the phalanges flex in. The rest hinge is the
            // proximal bone's lateral axis carried by its own swing, which is
            // also the fallback when the finger is straight.
            Vector3 fallbackHinge = Vector3.Normalize(Vector3.Transform(
                restLateral[1], AvatarHandPose.ShortestArc(rest[1], target[1])));
            Vector3 bend = Vector3.Cross(target[1], target[2])
                           + Vector3.Cross(target[2], target[3]);
            float bendLength = bend.Length();
            float bendWeight = Math.Clamp((bendLength - 0.03f) / 0.12f, 0f, 1f);
            Vector3 hinge = fallbackHinge;
            if (bendWeight > 0f)
            {
                Vector3 bendHinge = bend / bendLength;
                if (Vector3.Dot(bendHinge, fallbackHinge) < 0f)
                    bendHinge = -bendHinge;
                hinge = fallbackHinge * (1f - bendWeight) + bendHinge * bendWeight;
            }
            hinge = hinge.LengthSquared() > 1e-10f ? Vector3.Normalize(hinge) : Vector3.UnitX;

            for (int s = 0; s < AvatarHandPose.SegmentsPerFinger; s++)
            {
                Matrix4x4 canonicalRotation;
                if (s == 0)
                {
                    canonicalRotation = Matrix4x4.CreateFromQuaternion(AvatarHandPose.ShortestArc(rest[s], target[s]));
                }
                else
                {
                    Vector3 lateral = hinge - target[s] * Vector3.Dot(hinge, target[s]);
                    float lateralLength = lateral.Length();
                    if (lateralLength < 1e-5f)
                    {
                        lateral = Vector3.TransformNormal(
                            restLateral[s], Matrix4x4.CreateFromQuaternion(AvatarHandPose.ShortestArc(rest[s], target[s])));
                        lateral -= target[s] * Vector3.Dot(lateral, target[s]);
                        lateralLength = lateral.Length();
                    }

                    if (lateralLength < 1e-5f)
                    {
                        canonicalRotation = Matrix4x4.CreateFromQuaternion(AvatarHandPose.ShortestArc(rest[s], target[s]));
                    }
                    else
                    {
                        lateral /= lateralLength;
                        Matrix4x4 restFrame = FrameRows(restLateral[s], rest[s]);
                        Matrix4x4 targetFrame = FrameRows(lateral, target[s]);
                        canonicalRotation = Matrix4x4.Transpose(restFrame) * targetFrame;
                    }
                }

                Matrix4x4 modelRotation = CanonicalRotationToModel(canonicalRotation, side);
                Quaternion rotation = Quaternion.CreateFromRotationMatrix(modelRotation);
                rotation = rotation.LengthSquared() > 1e-12f
                    ? Quaternion.Normalize(rotation)
                    : Quaternion.Identity;
                absolute[s] = Matrix4x4.CreateFromQuaternion(rotation);
            }

            Matrix4x4 previous = Matrix4x4.Identity;
            bool hasPrevious = false;
            for (int s = 0; s < AvatarHandPose.SegmentsPerFinger; s++)
            {
                int bone = fingerBones[offset + s];
                if (bone < 0)
                {
                    hasPrevious = false;
                    continue;
                }

                Matrix4x4 delta = hasPrevious
                    ? Matrix4x4.Transpose(previous) * absolute[s]
                    : absolute[s];
                previous = absolute[s];
                hasPrevious = true;
                Quaternion rotation = Quaternion.CreateFromRotationMatrix(delta);
                if (rotation.LengthSquared() > 1e-12f)
                    solver.RotateBone(bone, Quaternion.Normalize(rotation));
            }
        }
    }

    private static Matrix4x4 FrameRows(Vector3 lateral, Vector3 axis)
    {
        Vector3 normal = Vector3.Cross(lateral, axis);
        var frame = new Matrix4x4
        {
            M11 = lateral.X, M12 = lateral.Y, M13 = lateral.Z,
            M21 = axis.X, M22 = axis.Y, M23 = axis.Z,
            M31 = normal.X, M32 = normal.Y, M33 = normal.Z,
            M44 = 1f,
        };
        return frame;
    }

    private static Matrix4x4 CanonicalRotationToModel(Matrix4x4 rotation, HandSide side)
    {
        if (side == HandSide.Right)
            return rotation;

        // Left model = canonical mirrored across X: M * R * M, M = diag(-1,1,1,1).
        Matrix4x4 m = rotation;
        m.M12 = -m.M12; m.M13 = -m.M13; m.M14 = -m.M14;
        m.M21 = -m.M21; m.M31 = -m.M31; m.M41 = -m.M41;
        return m;
    }
}
