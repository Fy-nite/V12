using System;
using System.Numerics;
using V12.Core.Diagnostics;

namespace V12.Skeletal;

/// <summary>
/// One composed skeleton pose, solved for several chains and written back once.
///
/// The single-shot solvers in <see cref="SkeletalIk"/> compose the whole skeleton
/// and write every local on each call, so a neck plus two arms costs three
/// composes and three write-backs per frame. This session composes once, lets
/// every chain solve against the same model-space pose, then writes the locals
/// once. A chain therefore sees the bones the previous solve moved instead of a
/// stale copy, and the frame pays for one compose instead of three.
///
/// Instances are reusable: keep one per skeleton and call <see cref="Compose"/>
/// every frame. The scratch arrays grow once and are reused after that, so a
/// steady-state solve does not allocate.
/// </summary>
public sealed class SkeletalPoseSolver
{
    private Matrix4x4[] _boneLocals = Array.Empty<Matrix4x4>();
    private int[] _boneParents = Array.Empty<int>();
    private Matrix4x4[] _model = Array.Empty<Matrix4x4>();
    private bool[] _composed = Array.Empty<bool>();

    /// <summary>Number of bones in the pose composed last.</summary>
    public int BoneCount => _boneLocals.Length;

    /// <summary>
    /// Model-space matrix of one bone from the pose composed last. Rotations
    /// applied with <see cref="RotateBone"/> are visible here immediately, so a
    /// procedural solve can read the joints it just moved.
    /// </summary>
    public Matrix4x4 BoneModelMatrix(int bone) =>
        (uint)bone < (uint)_model.Length ? _model[bone] : Matrix4x4.Identity;

    /// <summary>
    /// Rotates one bone and its subtree about the bone's model-space pivot.
    /// Call between <see cref="Compose"/> and <see cref="WriteLocals"/>.
    /// Returns false when the bone index is out of range.
    /// </summary>
    public bool RotateBone(int bone, Quaternion rotationModelSpace)
    {
        if ((uint)bone >= (uint)_model.Length)
            return false;

        SkeletalIk.RotateBoneInModel(_model, _boneParents, bone, rotationModelSpace);
        return true;
    }

    /// <summary>
    /// Composes <paramref name="boneLocals"/> into model space. Call once per
    /// frame before any solve; the arrays are held until the next call, and
    /// <see cref="WriteLocals"/> writes into these same locals.
    /// </summary>
    public void Compose(Matrix4x4[] boneLocals, int[] boneParents)
    {
        ArgumentNullException.ThrowIfNull(boneLocals);
        ArgumentNullException.ThrowIfNull(boneParents);

        using var _zone = V12Profiler.BeginZone("Skeletal.Pose.Compose", V12Profiler.Colors.World);

        if (boneParents.Length != boneLocals.Length)
            throw new ArgumentException("Every bone needs a parent entry.", nameof(boneParents));

        if (_model.Length != boneLocals.Length)
        {
            _model = new Matrix4x4[boneLocals.Length];
            _composed = new bool[boneLocals.Length];
        }

        _boneLocals = boneLocals;
        _boneParents = boneParents;
        SkeletalIk.ComposeInto(boneLocals, boneParents, _model, _composed);
    }

    /// <summary>
    /// Solves a chain with CCD against the composed pose. Returns false, and
    /// leaves the pose alone, when the chain is malformed.
    /// </summary>
    public bool SolveCcd(
        ReadOnlySpan<int> chain,
        Vector3 targetModelSpace,
        int iterations = 12,
        float tolerance = 0.002f)
    {
        using var _zone = V12Profiler.BeginZone("Skeletal.Ik.Ccd", V12Profiler.Colors.World);

        if (!SkeletalIk.TryValidateChain(_boneParents, chain))
            return false;

        SkeletalIk.SolveCcdInModel(
            _model, _boneParents, chain, targetModelSpace, iterations, tolerance);
        return true;
    }

    /// <summary>
    /// Solves a chain with the analytic two-bone solver against the composed
    /// pose. Needs three in-range bones; returns false otherwise.
    /// </summary>
    public bool SolveTwoBone(
        ReadOnlySpan<int> chain,
        Vector3 targetModelSpace,
        Vector3 poleDirectionModelSpace)
    {
        using var _zone = V12Profiler.BeginZone("Skeletal.Ik.TwoBone", V12Profiler.Colors.World);

        if (chain.Length < 3 || !SkeletalIk.TryValidateChain(_boneParents, chain))
            return false;

        SkeletalIk.SolveTwoBoneInModel(
            _model, _boneParents, chain, targetModelSpace, poleDirectionModelSpace);
        return true;
    }

    /// <summary>
    /// Solves a chain with FABRIK against the composed pose. Returns false, and
    /// leaves the pose alone, when the chain is malformed.
    /// </summary>
    public bool SolveFabrik(
        ReadOnlySpan<int> chain,
        Vector3 targetModelSpace,
        int iterations = 10,
        float tolerance = 0.002f)
    {
        using var _zone = V12Profiler.BeginZone("Skeletal.Ik.Fabrik", V12Profiler.Colors.World);

        if (!SkeletalIk.TryValidateChain(_boneParents, chain))
            return false;

        SkeletalIk.SolveFabrikInModel(
            _model, _boneParents, chain, targetModelSpace, iterations, tolerance);
        return true;
    }

    /// <summary>
    /// Writes the solved model-space pose back into the parent-space locals
    /// handed to <see cref="Compose"/>. Call once after all chains are solved.
    /// </summary>
    public void WriteLocals() =>
        SkeletalIk.WriteLocals(_boneLocals, _boneParents, _model);
}
