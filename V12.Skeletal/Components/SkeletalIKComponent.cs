using System;
using System.Linq;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace V12.Skeletal.Components;

/// <summary>
/// Drives a rig from tracked targets: solve the arm chains toward the hands and
/// the neck chain toward the head, then turn the avatar to face where the player
/// is looking. Targets are ordinary elements carrying <see cref="XRHeadComponent"/>
/// / <see cref="XRHandComponent"/> (or any element with the configured name).
///
/// All of the solve happens here, in the engine. The renderer receives the
/// resulting bone transforms and nothing else.
/// </summary>
[ComponentEntry("GAMEPLAY", "Skeletal IK", SingleInstance = true, SortOrder = 9, Icon = "link")]
public sealed class SkeletalIKComponent : ComponentBase
{
    public SkeletalManagerComponent? Manager { get; set; }

    /// <summary>Bone names from chain root to end effector, comma separated.</summary>
    public string? LeftHandChain { get; set; } =
        "Skeleton_arm_joint_L__4_,Skeleton_arm_joint_L__3_,Skeleton_arm_joint_L__2_";

    /// <inheritdoc cref="LeftHandChain"/>
    public string? RightHandChain { get; set; } =
        "Skeleton_arm_joint_R,Skeleton_arm_joint_R__2_,Skeleton_arm_joint_R__3_";

    /// <inheritdoc cref="LeftHandChain"/>
    public string? HeadChain { get; set; } =
        "Skeleton_torso_joint_2,torso_joint_3,Skeleton_neck_joint_1,Skeleton_neck_joint_2";

    public string HeadTargetName { get; set; } = "Head";
    public string LeftTargetName { get; set; } = "LeftHand";
    public string RightTargetName { get; set; } = "RightHand";

    /// <summary>
    /// Explicit target elements, winning over the name search when set.
    /// For replicated avatars each instance must aim at its own proxy
    /// elements - a world-wide name search can only ever find one
    /// player's targets. The owner may reassign these when a snapshot
    /// replaces the elements.
    /// </summary>
    public IWorldElement? HeadTargetElement { get; set; }

    /// <inheritdoc cref="HeadTargetElement"/>
    public IWorldElement? LeftTargetElement { get; set; }

    /// <inheritdoc cref="HeadTargetElement"/>
    public IWorldElement? RightTargetElement { get; set; }

    public int Iterations { get; set; } = 12;
    public float Tolerance { get; set; } = 0.002f;

    /// <summary>
    /// Solver for the head/neck chain, and for any arm chain that
    /// <see cref="UseTwoBone"/> does not take. CCD by default; set
    /// <c>Fabrik</c> in the scene for long chains such as a spine or neck.
    /// </summary>
    public SkeletalIkSolver Solver { get; set; } = SkeletalIkSolver.Ccd;

    /// <summary>
    /// Use the analytic two-bone solver with a pole for arms and legs. When it
    /// is off, or the chain has fewer than three bones, <see cref="Solver"/> runs.
    /// </summary>
    public bool UseTwoBone { get; set; } = true;

    /// <summary>
    /// Direction the elbows should bend toward, in skeleton model space. Down and
    /// slightly back keeps arms out of the chest.
    /// </summary>
    public Vector3 PoleDirection { get; set; } = new(0f, -1f, -0.25f);

    /// <summary>Swap the left and right chains when the model faces the other way.</summary>
    public bool SwapHands { get; set; }

    /// <summary>
    /// Scale the avatar once so its head bone reaches the headset eye height,
    /// which fixes a model that is shorter or taller than the player.
    /// </summary>
    public bool AutoScaleToHead { get; set; } = true;

    /// <summary>Vertical offset of the avatar root in player space. Nudge this if the floor sits wrong.</summary>
    public float FloorOffset { get; set; }

    /// <summary>Turn the avatar to the player's head yaw each time the pose updates.</summary>
    public bool FaceHeadYaw { get; set; } = true;

    /// <summary>Added to the head yaw, for a model whose forward is not +Z.</summary>
    public float YawOffsetDegrees { get; set; }

    /// <summary>
    /// Below this world height the head target is treated as untracked, so a
    /// desktop run without a headset leaves the authored pose alone.
    /// </summary>
    public float MinimumTargetHeight { get; set; } = 0.6f;

    public override string Name => "Skeletal IK";
    public override string Description => "Solves arm and neck chains toward XR head and hand targets";

    private SkeletalManagerComponent? _manager;
    private int[]? _leftHand;
    private int[]? _rightHand;
    private int[]? _head;
    private IWorldElement? _headTarget;
    private IWorldElement? _leftTarget;
    private IWorldElement? _rightTarget;
    private bool _subscribed;
    private bool _warned;
    private bool _chainsResolved;
    private bool _scaled;
    private readonly SkeletalPoseSolver _pose = new();

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        ResolveManager(worldElement);
        TryResolveChains();
        ResolveTargets();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_subscribed && _manager is not null)
            _manager.RemovePoseStage(OnPoseUpdated);

        _subscribed = false;
        _manager = null;

        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        // Components attach before the parser has necessarily added the XR rig
        // children, so keep looking until the targets exist.
        if (_manager is null)
            ResolveManager(Owner);
        if (_manager is not null && !_chainsResolved)
            TryResolveChains();
        if (_headTarget is null || _leftTarget is null || _rightTarget is null
            || (HeadTargetElement is not null && !ReferenceEquals(_headTarget, HeadTargetElement))
            || (LeftTargetElement is not null && !ReferenceEquals(_leftTarget, LeftTargetElement))
            || (RightTargetElement is not null && !ReferenceEquals(_rightTarget, RightTargetElement)))
            ResolveTargets();
    }

    private void ResolveManager(IWorldElement? owner)
    {
        if (owner is null) return;

        _manager = Manager
                   ?? owner.GetComponent<SkeletalManagerComponent>()
                   ?? owner.Parent?.GetComponent<SkeletalManagerComponent>()
                   ?? GameRoot.Instance?.SelectedWorld?
                       .FindElementWithComponentRecursive<SkeletalManagerComponent>()?
                       .GetComponent<SkeletalManagerComponent>();

        if (_manager is null)
        {
            if (!_warned)
            {
                GameRoot.Log?.Warning("[SkeletalIK] No SkeletalManagerComponent found; IK disabled.");
                _warned = true;
            }
            return;
        }

        if (_subscribed) return;

        _manager.AddPoseStage(SkeletalPoseStage.Ik, OnPoseUpdated);
        _subscribed = true;
    }

    private void TryResolveChains()
    {
        // The asset can finish loading after this component attaches.
        if (_manager?.Asset is null) return;

        _leftHand = ResolveChain(_manager, LeftHandChain, "left hand");
        _rightHand = ResolveChain(_manager, RightHandChain, "right hand");
        _head = ResolveChain(_manager, HeadChain, "head");
        _chainsResolved = true;
    }

    private void ResolveTargets()
    {
        _headTarget = HeadTargetElement;
        _leftTarget = LeftTargetElement;
        _rightTarget = RightTargetElement;
        if (_headTarget is not null && _leftTarget is not null && _rightTarget is not null)
            return;

        var root = GameRoot.Instance;
        if (root is null) return;

        _headTarget ??= Find(root, HeadTargetName);
        _leftTarget ??= Find(root, LeftTargetName);
        _rightTarget ??= Find(root, RightTargetName);
    }

    private static int[]? ResolveChain(SkeletalManagerComponent manager, string? names, string label)
    {
        if (string.IsNullOrWhiteSpace(names)) return null;

        int[] indices = names
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(manager.IndexOfBone)
            .Where(index => index >= 0)
            .ToArray();

        if (indices.Length < 2)
        {
            GameRoot.Log?.Warning(
                "[SkeletalIK] {Label} chain needs at least two bones; got {Count} from '{Names}'.",
                label, indices.Length, names);
            return null;
        }

        // The solver rotates subtrees, so a chain that skips across the
        // hierarchy silently does nothing. Say which link is wrong instead.
        ReadOnlySpan<int> parents = manager.BoneParents;
        if (parents.Length == 0)
            return indices;

        for (int i = 0; i < indices.Length - 1; i++)
        {
            if (SkeletalIk.IsDescendant(parents, indices[i + 1], indices[i]))
                continue;

            GameRoot.Log?.Warning(
                "[SkeletalIK] {Label} chain is not parent-to-child at '{Parent}' -> '{Child}'; IK will skip it.",
                label,
                BoneName(manager, indices[i]),
                BoneName(manager, indices[i + 1]));
            return null;
        }

        return indices;
    }

    private static string BoneName(SkeletalManagerComponent manager, int index) =>
        manager.Asset is { } asset && index >= 0 && index < asset.BoneNames.Count
            ? asset.BoneNames[index]
            : index.ToString();

    private static IWorldElement? Find(GameRoot root, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        return root.FindElement(element =>
            string.Equals(element.Name, name, StringComparison.Ordinal));
    }

    private void OnPoseUpdated(SkeletalManagerComponent manager)
    {
        if (!ReferenceEquals(manager, _manager) || _manager.Owner is not { } owner)
            return;

        // No headset (or the rig has not been written yet): leave the pose alone.
        if (_headTarget is null ||
            _headTarget.WorldTransform.Translation.Y < MinimumTargetHeight)
        {
            return;
        }

        if (AutoScaleToHead && !_scaled)
            ApplyAutoScale(owner, _manager, _headTarget);

        if (!Matrix4x4.Invert(owner.WorldTransform, out Matrix4x4 toModel))
            return;

        SolvePose(toModel);

        if (FaceHeadYaw)
            ApplyHeadYaw(owner, _headTarget);
    }

    /// <summary>
    /// Solves the head and both arms against one composed pose, then writes the
    /// locals once. Solving on a shared model-space pose means each chain starts
    /// from the bones the previous chain moved.
    /// </summary>
    private void SolvePose(Matrix4x4 toModel)
    {
        if (_manager is null)
            return;

        int[]? leftChain = SwapHands ? _rightHand : _leftHand;
        IWorldElement? leftTarget = SwapHands ? _rightTarget : _leftTarget;
        int[]? rightChain = SwapHands ? _leftHand : _rightHand;
        IWorldElement? rightTarget = SwapHands ? _leftTarget : _rightTarget;

        bool anyChain = (_head is not null && _headTarget is not null)
                        || (leftChain is not null && leftTarget is not null)
                        || (rightChain is not null && rightTarget is not null);

        if (!anyChain)
            return;

        Matrix4x4[] locals = _manager.BoneLocals;
        int[] parents = _manager.BoneParents;
        if (locals.Length == 0 || parents.Length != locals.Length)
            return;

        _pose.Compose(locals, parents);

        SolveChain(_head, _headTarget, toModel, Solver);
        SolveArm(leftChain, leftTarget, toModel);
        SolveArm(rightChain, rightTarget, toModel);

        _pose.WriteLocals();
    }

    private void SolveArm(
        int[]? chain,
        IWorldElement? target,
        Matrix4x4 toModel)
    {
        if (chain is null || target is null) return;

        SolveChain(
            chain,
            target,
            toModel,
            UseTwoBone && chain.Length >= 3 ? SkeletalIkSolver.TwoBone : Solver);
    }

    private void ApplyAutoScale(
        IWorldElement owner,
        SkeletalManagerComponent manager,
        IWorldElement headTarget)
    {
        if (_head is null) return;

        float eyeHeight = headTarget.WorldTransform.Translation.Y - owner.WorldTransform.Translation.Y;
        float modelHeadHeight = SkeletalIk.BonePosition(
            manager.BoneLocals,
            manager.BoneParents,
            _head[^1]).Y;

        if (eyeHeight < 0.5f || modelHeadHeight < 0.2f)
            return;

        float scale = Math.Clamp(eyeHeight / modelHeadHeight, 0.5f, 2.5f);
        TRS local = owner.LocalTransform;
        owner.LocalTransform = new TRS(
            new Vector3(local.Position.X, FloorOffset, local.Position.Z),
            local.Rotation,
            new Vector3(scale));

        _scaled = true;
    }

    private void SolveChain(
        int[]? chain,
        IWorldElement? target,
        Matrix4x4 toModel,
        SkeletalIkSolver solver)
    {
        if (chain is null || target is null) return;

        Vector3 targetModel = Vector3.Transform(target.WorldTransform.Translation, toModel);

        switch (solver)
        {
            case SkeletalIkSolver.Fabrik:
                _pose.SolveFabrik(chain, targetModel, Iterations, Tolerance);
                break;

            case SkeletalIkSolver.TwoBone when chain.Length >= 3:
                _pose.SolveTwoBone(chain, targetModel, PoleDirection);
                break;

            default:
                _pose.SolveCcd(chain, targetModel, Iterations, Tolerance);
                break;
        }
    }

    private void ApplyHeadYaw(IWorldElement owner, IWorldElement headTarget)
    {
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, headTarget.LocalTransform.Rotation);
        float yaw = MathF.Atan2(forward.X, forward.Z) + YawOffsetDegrees * (MathF.PI / 180f);

        TRS local = owner.LocalTransform;
        owner.LocalTransform = new TRS(
            local.Position,
            Quaternion.CreateFromYawPitchRoll(yaw, 0f, 0f),
            local.Scale);
    }

    public override IWorldElement BuildUI() => new Element();
}
