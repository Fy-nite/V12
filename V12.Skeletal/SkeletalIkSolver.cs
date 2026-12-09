namespace V12.Skeletal;

/// <summary>
/// Which engine-side solver a chain uses. All of them work on the same
/// parent-space bone transforms, so switching solvers is a pose change and
/// never a backend change.
/// </summary>
public enum SkeletalIkSolver
{
    /// <summary>
    /// Cyclic coordinate descent. Cheap per joint, walks toward the target, and
    /// the only option without extra setup. Fine for short chains.
    /// </summary>
    Ccd,

    /// <summary>
    /// Analytic two-bone solve with a pole direction. Needs three bones or more;
    /// falls back to <see cref="Ccd"/> for shorter chains. Best for arms and legs.
    /// </summary>
    TwoBone,

    /// <summary>
    /// Forward and backward reaching IK. Fixed segment lengths, fast on long
    /// chains, and keeps the bend plane the pose already had. Best for spines,
    /// necks and tails.
    /// </summary>
    Fabrik,
}
