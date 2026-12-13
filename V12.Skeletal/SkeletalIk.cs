using System.Numerics;

namespace V12.Skeletal;

/// <summary>
/// Backend-neutral inverse kinematics on a skeleton pose.
///
/// The solver works in skeleton model space on the local bone transforms the
/// renderer will receive, so it is identical for every backend. Bone lengths
/// never change.
///
/// The single-shot solvers compose the skeleton, solve one chain and write the
/// locals back. When several chains need solving in one frame, use
/// <see cref="SkeletalPoseSolver"/>: it composes once, solves every chain against
/// the same model-space pose and writes the locals once.
///
/// This is the engine-side solve. A renderer only ever applies the resulting
/// <c>BoneTransforms</c>; it never sees a target.
/// </summary>
public static class SkeletalIk
{
    /// <summary>
    /// Solves <paramref name="chain"/> toward <paramref name="targetModelSpace"/>
    /// with CCD, writing the updated parent-space locals back into
    /// <paramref name="boneLocals"/>.
    /// </summary>
    /// <param name="boneLocals">Parent-space bone transforms, indexed by bone.</param>
    /// <param name="boneParents">Parent index per bone, or -1 for a root.</param>
    /// <param name="chain">Bone indices from root to end effector.</param>
    /// <param name="targetModelSpace">Target position in skeleton model space.</param>
    /// <param name="iterations">CCD passes. 8 to 16 is plenty for a 3-bone arm.</param>
    /// <param name="tolerance">Stop early once the end effector is this close.</param>
    public static void SolveCcd(
        Span<Matrix4x4> boneLocals,
        ReadOnlySpan<int> boneParents,
        ReadOnlySpan<int> chain,
        Vector3 targetModelSpace,
        int iterations = 12,
        float tolerance = 0.002f)
    {
        if (boneLocals.Length == 0 || boneParents.Length != boneLocals.Length)
            return;
        if (!TryValidateChain(boneParents, chain))
            return;

        var model = new Matrix4x4[boneLocals.Length];
        var composed = new bool[boneLocals.Length];
        ComposeInto(boneLocals, boneParents, model, composed);

        SolveCcdInModel(model, boneParents, chain, targetModelSpace, iterations, tolerance);

        // Model back to parent-space locals. Descendants of a rotated bone keep
        // their own local transform, which is what makes the chain rigid.
        WriteLocals(boneLocals, boneParents, model);
    }

    /// <summary>
    /// Analytic two-bone solve with a pole direction. Use this for arms and legs:
    /// CCD picks an arbitrary bend plane, which reads as chicken-wing elbows.
    /// The chain must have at least three bones (upper, lower, end).
    /// </summary>
    /// <param name="poleDirectionModelSpace">
    /// Direction the joint should bend toward, in skeleton model space. For an
    /// arm, roughly down and slightly back.
    /// </param>
    public static void SolveTwoBone(
        Span<Matrix4x4> boneLocals,
        ReadOnlySpan<int> boneParents,
        ReadOnlySpan<int> chain,
        Vector3 targetModelSpace,
        Vector3 poleDirectionModelSpace)
        => SolveTwoBoneLimited(
            boneLocals, boneParents, chain, targetModelSpace, poleDirectionModelSpace,
            maxReach: 0f, out _);

    /// <summary>
    /// Two-bone IK with a hard reach budget.
    ///
    /// VR avatars need this: a tracked hand can be further away than the
    /// avatar's arms can physically go. Rather than stretching the arm (or
    /// leaving the hand floating off the wrist), the target is clamped to a
    /// sphere of radius <paramref name="maxReach"/> around the chain root, the
    /// arm solves fully extended toward it, and the leftover distance comes
    /// back in <paramref name="overreach"/> so the caller can decide what to
    /// draw at the true position.
    /// </summary>
    /// <param name="maxReach">Maximum shoulder-to-wrist distance, in model
    /// space. Zero or negative uses the chain's own rest lengths (never longer
    /// than the bones actually are).</param>
    /// <param name="overreach">How far the requested target exceeded the
    /// reached position: zero when the hand got there.</param>
    public static void SolveTwoBoneLimited(
        Span<Matrix4x4> boneLocals,
        ReadOnlySpan<int> boneParents,
        ReadOnlySpan<int> chain,
        Vector3 targetModelSpace,
        Vector3 poleDirectionModelSpace,
        float maxReach,
        out float overreach)
    {
        overreach = 0f;

        if (boneLocals.Length == 0 || boneParents.Length != boneLocals.Length)
            return;
        if (!TryValidateChain(boneParents, chain))
            return;

        var model = new Matrix4x4[boneLocals.Length];
        var composed = new bool[boneLocals.Length];
        ComposeInto(boneLocals, boneParents, model, composed);

        // Clamp the target into the reachable sphere before solving. A small
        // margin keeps the elbow from locking perfectly straight (which reads as
        // a broken rig and produces an unbendable joint afterward).
        int root = chain[0];
        int end = chain[^1];
        Vector3 rootPos = model[root].Translation;
        Vector3 requestedTarget = targetModelSpace;

        float budget = maxReach > 0f ? maxReach : RestReach(model, chain);
        if (budget > 0f)
        {
            float margin = budget * 0.02f;
            float limit = MathF.Max(0.0001f, budget - margin);

            Vector3 toTarget = targetModelSpace - rootPos;
            float distance = toTarget.Length();
            if (distance > limit)
                targetModelSpace = rootPos + toTarget * (limit / distance);
        }

        SolveTwoBoneInModel(model, boneParents, chain, targetModelSpace, poleDirectionModelSpace);

        WriteLocals(boneLocals, boneParents, model);

        // The residual is measured against the ORIGINAL request, so callers get
        // "how far the hand fell short" rather than solver noise.
        overreach = MathF.Max(0f,
            Vector3.Distance(model[end].Translation, requestedTarget));
    }

    /// <summary>Sum of the solved chain's segment lengths: how far this arm can
    /// actually reach with its current proportions.</summary>
    public static float RestReach(ReadOnlySpan<Matrix4x4> model, ReadOnlySpan<int> chain)
    {
        float total = 0f;
        for (int i = 1; i < chain.Length; i++)
        {
            Vector3 a = model[chain[i - 1]].Translation;
            Vector3 b = model[chain[i]].Translation;
            total += Vector3.Distance(a, b);
        }
        return total;
    }

    /// <summary>
    /// Solves <paramref name="chain"/> with FABRIK (Forward And Backward
    /// Reaching Inverse Kinematics).
    ///
    /// CCD rotates one joint at a time, so it walks toward the target and
    /// converges slowly on long chains. FABRIK works on joint positions
    /// instead: a backward pass pins the end effector to the target and
    /// rebuilds the chain toward the root, then a forward pass pins the root
    /// and rebuilds it back out. Segment lengths are fixed by construction, so
    /// the chain cannot stretch, and a spine or neck of four or five bones
    /// settles in a handful of passes.
    ///
    /// FABRIK keeps the bend plane the chain already had, which is usually what
    /// an animated pose wants: an elbow that bends backward stays backward.
    /// It has no pole input, so use <see cref="SolveTwoBone"/> when the bend
    /// plane has to be forced regardless of the incoming pose.
    /// </summary>
    /// <param name="boneLocals">Parent-space bone transforms, indexed by bone.</param>
    /// <param name="boneParents">Parent index per bone, or -1 for a root.</param>
    /// <param name="chain">Bone indices from root to end effector.</param>
    /// <param name="targetModelSpace">Target position in skeleton model space.</param>
    /// <param name="iterations">Backward/forward passes. 8 to 16 is plenty.</param>
    /// <param name="tolerance">Stop early once the end effector is this close.</param>
    public static void SolveFabrik(
        Span<Matrix4x4> boneLocals,
        ReadOnlySpan<int> boneParents,
        ReadOnlySpan<int> chain,
        Vector3 targetModelSpace,
        int iterations = 10,
        float tolerance = 0.002f)
    {
        if (boneLocals.Length == 0 || boneParents.Length != boneLocals.Length)
            return;
        if (!TryValidateChain(boneParents, chain))
            return;

        var model = new Matrix4x4[boneLocals.Length];
        var composed = new bool[boneLocals.Length];
        ComposeInto(boneLocals, boneParents, model, composed);

        SolveFabrikInModel(model, boneParents, chain, targetModelSpace, iterations, tolerance);

        WriteLocals(boneLocals, boneParents, model);
    }

    /// <summary>
    /// CCD against an already-composed model-space pose. The chain must be
    /// validated with <see cref="TryValidateChain"/> first.
    /// </summary>
    internal static void SolveCcdInModel(
        Matrix4x4[] model,
        ReadOnlySpan<int> boneParents,
        ReadOnlySpan<int> chain,
        Vector3 targetModelSpace,
        int iterations,
        float tolerance)
    {
        int end = chain[^1];
        Vector3 endPosition = model[end].Translation;

        for (int iteration = 0; iteration < Math.Max(1, iterations); iteration++)
        {
            // From the bone before the effector back to the chain root.
            for (int c = chain.Length - 2; c >= 0; c--)
            {
                int bone = chain[c];

                Vector3 pivot = model[bone].Translation;
                Vector3 toEnd = endPosition - pivot;
                Vector3 toTarget = targetModelSpace - pivot;

                if (toEnd.LengthSquared() < 1e-8f || toTarget.LengthSquared() < 1e-8f)
                    continue;

                Quaternion rotation = RotationBetween(
                    Vector3.Normalize(toEnd),
                    Vector3.Normalize(toTarget));

                if (rotation == Quaternion.Identity)
                    continue;

                RotateSubtree(bone, pivot, rotation, boneParents, model);
                endPosition = model[end].Translation;
            }

            if (Vector3.Distance(endPosition, targetModelSpace) <= tolerance)
                break;
        }
    }

    /// <summary>
    /// Analytic two-bone solve against an already-composed model-space pose.
    /// </summary>
    internal static void SolveTwoBoneInModel(
        Matrix4x4[] model,
        ReadOnlySpan<int> boneParents,
        ReadOnlySpan<int> chain,
        Vector3 targetModelSpace,
        Vector3 poleDirectionModelSpace)
    {
        if (chain.Length < 3)
            return;

        int upper = chain[0];
        int lower = chain[1];
        int end = chain[2];

        Vector3 shoulder = model[upper].Translation;
        Vector3 elbow = model[lower].Translation;
        Vector3 wrist = model[end].Translation;

        float upperLength = Vector3.Distance(shoulder, elbow);
        float lowerLength = Vector3.Distance(elbow, wrist);
        if (upperLength < 1e-5f || lowerLength < 1e-5f)
            return;

        Vector3 toTarget = targetModelSpace - shoulder;
        float distance = toTarget.Length();
        if (distance < 1e-5f)
            return;

        Vector3 direction = toTarget / distance;
        float minReach = MathF.Abs(upperLength - lowerLength) + 1e-4f;
        float maxReach = upperLength + lowerLength - 1e-4f;
        float reached = Math.Clamp(distance, minReach, maxReach);

        // Law of cosines for the elbow position along the shoulder-to-target
        // line, then offset it onto the pole side.
        float along = (upperLength * upperLength - lowerLength * lowerLength + reached * reached)
                      / (2f * reached);
        float heightSquared = upperLength * upperLength - along * along;
        float height = MathF.Sqrt(MathF.Max(0f, heightSquared));

        Vector3 pole = poleDirectionModelSpace;
        Vector3 polePerpendicular = pole - direction * Vector3.Dot(pole, direction);
        if (polePerpendicular.LengthSquared() < 1e-6f)
        {
            Vector3 helper = MathF.Abs(direction.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
            polePerpendicular = Vector3.Cross(direction, helper);
        }
        polePerpendicular = Vector3.Normalize(polePerpendicular);

        Vector3 desiredElbow = shoulder + direction * along + polePerpendicular * height;
        Vector3 desiredWrist = shoulder + direction * reached;

        RotateBoneToward(upper, shoulder, elbow, desiredElbow, boneParents, model);
        elbow = model[lower].Translation;
        wrist = model[end].Translation;
        RotateBoneToward(lower, elbow, wrist, desiredWrist, boneParents, model);
    }

    /// <summary>
    /// FABRIK against an already-composed model-space pose. The chain must be
    /// validated with <see cref="TryValidateChain"/> first.
    /// </summary>
    internal static void SolveFabrikInModel(
        Matrix4x4[] model,
        ReadOnlySpan<int> boneParents,
        ReadOnlySpan<int> chain,
        Vector3 targetModelSpace,
        int iterations,
        float tolerance)
    {
        int jointCount = chain.Length;

        // The chain is short, so keep the work on the stack.
        Span<Vector3> joints = jointCount <= 64
            ? stackalloc Vector3[jointCount]
            : new Vector3[jointCount];
        Span<float> lengths = jointCount - 1 <= 64
            ? stackalloc float[jointCount - 1]
            : new float[jointCount - 1];

        Vector3 root = model[chain[0]].Translation;
        float totalLength = 0f;
        for (int i = 0; i < jointCount; i++)
        {
            joints[i] = model[chain[i]].Translation;
            if (i == 0)
                continue;

            float length = Vector3.Distance(joints[i - 1], joints[i]);
            if (length < 1e-5f)
                return;

            lengths[i - 1] = length;
            totalLength += length;
        }

        Vector3 toTarget = targetModelSpace - root;
        float distance = toTarget.Length();

        if (distance >= totalLength - 1e-4f)
        {
            // Out of reach: lay the chain straight toward the target.
            Vector3 direction = distance > 1e-5f ? toTarget / distance : Vector3.UnitY;
            joints[0] = root;
            for (int i = 1; i < jointCount; i++)
                joints[i] = joints[i - 1] + direction * lengths[i - 1];
        }
        else
        {
            for (int iteration = 0; iteration < Math.Max(1, iterations); iteration++)
            {
                // Backward: pin the end effector to the target, rebuild to the root.
                joints[^1] = targetModelSpace;
                for (int i = jointCount - 2; i >= 0; i--)
                {
                    Vector3 direction = NormalizeOrUp(joints[i] - joints[i + 1]);
                    joints[i] = joints[i + 1] + direction * lengths[i];
                }

                // Forward: pin the root, rebuild back out to the end effector.
                joints[0] = root;
                for (int i = 1; i < jointCount; i++)
                {
                    Vector3 direction = NormalizeOrUp(joints[i] - joints[i - 1]);
                    joints[i] = joints[i - 1] + direction * lengths[i - 1];
                }

                if (Vector3.Distance(joints[^1], targetModelSpace) <= tolerance)
                    break;
            }
        }

        // Turn the solved joint positions into rotations, root outward. Each
        // rotation is rigid, so the child lands exactly where the pass put it.
        for (int i = 0; i < jointCount - 1; i++)
        {
            int bone = chain[i];
            int child = chain[i + 1];

            RotateBoneToward(
                bone,
                model[bone].Translation,
                model[child].Translation,
                joints[i + 1],
                boneParents,
                model);
        }
    }

    /// <summary>
    /// True when <paramref name="bone"/> is <paramref name="ancestor"/> or sits
    /// below it in the hierarchy. An IK chain is only solvable when every bone
    /// is a descendant of the one before it.
    /// </summary>
    public static bool IsDescendant(
        ReadOnlySpan<int> boneParents,
        int bone,
        int ancestor) =>
        IsSelfOrDescendant(bone, ancestor, boneParents);

    /// <summary>
    /// A chain is solvable when it has at least two in-range bones and every
    /// bone sits below the one before it. The solvers rotate subtrees, so a
    /// chain that jumps across the hierarchy cannot work.
    /// </summary>
    internal static bool TryValidateChain(
        ReadOnlySpan<int> boneParents,
        ReadOnlySpan<int> chain)
    {
        if (chain.Length < 2)
            return false;

        for (int i = 0; i < chain.Length; i++)
        {
            if (chain[i] < 0 || chain[i] >= boneParents.Length)
                return false;
            if (i > 0 && !IsSelfOrDescendant(chain[i], chain[i - 1], boneParents))
                return false;
        }

        return true;
    }

    /// <summary>Composes parent-space locals into model-space matrices.</summary>
    public static Matrix4x4[] ComposeModel(
        ReadOnlySpan<Matrix4x4> boneLocals,
        ReadOnlySpan<int> boneParents)
    {
        var model = new Matrix4x4[boneLocals.Length];
        var composed = new bool[boneLocals.Length];
        ComposeInto(boneLocals, boneParents, model, composed);

        return model;
    }

    /// <summary>Model-space position of one bone (or a zero vector when invalid).</summary>
    public static Vector3 BonePosition(
        ReadOnlySpan<Matrix4x4> boneLocals,
        ReadOnlySpan<int> boneParents,
        int bone)
    {
        if (bone < 0 || bone >= boneLocals.Length) return Vector3.Zero;

        var model = new Matrix4x4[boneLocals.Length];
        var composed = new bool[boneLocals.Length];
        return Compose(bone, boneLocals, boneParents, model, composed).Translation;
    }

    internal static void ComposeInto(
        ReadOnlySpan<Matrix4x4> boneLocals,
        ReadOnlySpan<int> boneParents,
        Span<Matrix4x4> model,
        Span<bool> composed)
    {
        composed.Clear();

        for (int i = 0; i < boneLocals.Length; i++)
            Compose(i, boneLocals, boneParents, model, composed);
    }

    private static Matrix4x4 Compose(
        int index,
        ReadOnlySpan<Matrix4x4> locals,
        ReadOnlySpan<int> parents,
        Span<Matrix4x4> model,
        Span<bool> composed)
    {
        if (composed[index]) return model[index];

        int parent = parents[index];
        model[index] = parent >= 0 && parent < locals.Length
            ? locals[index] * Compose(parent, locals, parents, model, composed)
            : locals[index];

        composed[index] = true;
        return model[index];
    }

    /// <summary>Writes model-space matrices back as parent-space locals.</summary>
    internal static void WriteLocals(
        Span<Matrix4x4> boneLocals,
        ReadOnlySpan<int> boneParents,
        ReadOnlySpan<Matrix4x4> model)
    {
        for (int i = 0; i < boneLocals.Length; i++)
        {
            int parent = boneParents[i];
            boneLocals[i] = parent >= 0 &&
                            parent < model.Length &&
                            Matrix4x4.Invert(model[parent], out Matrix4x4 inverseParent)
                ? model[i] * inverseParent
                : model[i];
        }
    }

    private static Vector3 NormalizeOrUp(Vector3 value)
    {
        float length = value.Length();
        return length > 1e-6f ? value / length : Vector3.UnitY;
    }

    private static void RotateBoneToward(
        int bone,
        Vector3 pivot,
        Vector3 current,
        Vector3 desired,
        ReadOnlySpan<int> parents,
        Matrix4x4[] model)
    {
        Vector3 from = current - pivot;
        Vector3 to = desired - pivot;
        if (from.LengthSquared() < 1e-8f || to.LengthSquared() < 1e-8f)
            return;

        Quaternion rotation = RotationBetween(Vector3.Normalize(from), Vector3.Normalize(to));
        if (rotation != Quaternion.Identity)
            RotateSubtree(bone, pivot, rotation, parents, model);
    }

    /// <summary>
    /// Rotates a bone and everything below it about the bone's model-space
    /// pivot. This is the general procedural hook: gaits use it for spine lean,
    /// shoulder swing and any other additive pose work. Call it between
    /// composing and writing the locals.
    /// </summary>
    internal static void RotateBoneInModel(
        Matrix4x4[] model,
        ReadOnlySpan<int> boneParents,
        int bone,
        Quaternion rotation)
    {
        if (bone < 0 || bone >= model.Length)
            return;

        if (rotation == Quaternion.Identity)
            return;

        Quaternion normalized = Quaternion.Normalize(rotation);
        RotateSubtree(bone, model[bone].Translation, normalized, boneParents, model);
    }

    /// <summary>
    /// Rotates a bone and everything below it around <paramref name="pivot"/>.
    /// The subtree moves rigidly, so local transforms below the bone do not
    /// change; only the bone's own local gets rewritten at the end.
    /// </summary>
    private static void RotateSubtree(
        int bone,
        Vector3 pivot,
        Quaternion rotation,
        ReadOnlySpan<int> parents,
        Matrix4x4[] model)
    {
        Matrix4x4 rotate = Matrix4x4.CreateFromQuaternion(rotation);

        for (int i = 0; i < model.Length; i++)
        {
            if (!IsSelfOrDescendant(i, bone, parents))
                continue;

            Vector3 translation = model[i].Translation;
            Matrix4x4 rotated = model[i] * rotate;
            rotated.Translation = pivot + Vector3.Transform(translation - pivot, rotation);
            model[i] = rotated;
        }
    }

    private static bool IsSelfOrDescendant(int index, int ancestor, ReadOnlySpan<int> parents)
    {
        int current = index;
        int guard = 0;

        while (current >= 0 && current < parents.Length && guard++ < parents.Length)
        {
            if (current == ancestor) return true;
            current = parents[current];
        }

        return false;
    }

    /// <summary>Shortest rotation taking one unit vector to another.</summary>
    private static Quaternion RotationBetween(Vector3 from, Vector3 to)
    {
        float dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);

        if (dot > 0.999999f)
            return Quaternion.Identity;

        if (dot < -0.999999f)
        {
            // Opposite directions: any perpendicular axis is valid.
            Vector3 helper = MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
            Vector3 axis = Vector3.Normalize(Vector3.Cross(from, helper));
            return Quaternion.CreateFromAxisAngle(axis, MathF.PI);
        }

        Vector3 cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross, 1f + dot));
    }
}
