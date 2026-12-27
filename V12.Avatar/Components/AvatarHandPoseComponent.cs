using System;
using System.Numerics;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Skeletal;
using V12.Skeletal.Components;

namespace V12.Avatar.Components
{
    /// <summary>
    /// Local presentation for one hand part's skeleton: registers a
    /// <see cref="SkeletalPoseStage.Procedural"/> pose stage on the hand's
    /// <see cref="SkeletalManagerComponent"/> and aims its 20 finger bones every
    /// posed frame.
    ///
    /// The target directions come from the replicated
    /// <see cref="AvatarComponent.LeftHandPose"/>/<see cref="AvatarComponent.RightHandPose"/>
    /// bytes when the owner has driver hand tracking; otherwise (or for a
    /// malformed payload) the hand falls back to the avatar's custom
    /// <see cref="AvatarComponent.LeftHandBasePose"/>/<see cref="AvatarComponent.RightHandBasePose"/>.
    ///
    /// Attached by <see cref="AvatarAssembler"/> to each imported skinned hand
    /// model root (inside the locally rebuilt, non-persistent parts tree), so it
    /// runs on every peer with no replication of its own.
    /// </summary>
    [ComponentEntry("AVATAR", "Avatar Hand Pose", SingleInstance = true, SortOrder = 25, Icon = "hand")]
    public sealed class AvatarHandPoseComponent : ComponentBase
    {
        public AvatarHandPoseComponent()
        {
            SimulationScope = ComponentSimulationScope.Everywhere;
        }

        private SkeletalManagerComponent? _manager;
        private AvatarComponent? _avatar;
        private SkeletonAsset? _boundAsset;
        private bool _stageRegistered;
        private bool _warnedMissingFingers;
        private Action<SkeletalManagerComponent>? _poseHandler;

        private int[] _fingerBones = Array.Empty<int>();
        private readonly Vector3[] _restCanonical = new Vector3[AvatarHandPose.DirectionCount];
        private readonly Vector3[] _directions = new Vector3[AvatarHandPose.DirectionCount];
        private readonly SkeletalPoseSolver _solver = new();

        /// <summary>Which hand part this presenter drives.</summary>
        public HandSide Side { get; set; } = HandSide.Right;

        public override string Name => "Avatar Hand Pose";
        public override string Description => "Aims the hand skeleton's finger bones from replicated poses or base-pose fallback";

        public override void OnAttach(IWorldElement worldElement)
        {
            base.OnAttach(worldElement);
            Resolve();
        }

        public override void OnDetach(IWorldElement worldElement)
        {
            if (_stageRegistered && _manager is not null)
                _manager.RemovePoseStage(_poseHandler ??= OnPose);
            _stageRegistered = false;
            _manager = null;
            _avatar = null;
            _boundAsset = null;
            base.OnDetach(worldElement);
        }

        public override void Update(float deltaTime)
        {
            Resolve();
        }

        private void Resolve()
        {
            if (_manager is null)
                _manager = Owner?.GetComponent<SkeletalManagerComponent>();

            if (_avatar is null)
            {
                for (var current = Owner?.Parent; current is not null; current = current.Parent)
                {
                    if (current.GetComponent<AvatarComponent>() is { } avatar)
                    {
                        _avatar = avatar;
                        break;
                    }
                }
            }

            if (_manager is not null && !_stageRegistered)
            {
                _poseHandler ??= OnPose;
                _manager.AddPoseStage(SkeletalPoseStage.Procedural, _poseHandler);
                _stageRegistered = true;
            }
        }

        private void OnPose(SkeletalManagerComponent manager)
        {
            if (!ReferenceEquals(manager, _manager))
                return;

            if (_avatar is null)
                Resolve();
            if (_avatar is null || manager.Asset is not { } asset)
                return;

            if (!ReferenceEquals(asset, _boundAsset))
                Bind(asset);

            Matrix4x4[] locals = manager.BoneLocals;
            int[] parents = manager.BoneParents;
            if (locals.Length == 0 || locals.Length != parents.Length)
                return;

            byte[]? packed = Side == HandSide.Left ? _avatar.LeftHandPose : _avatar.RightHandPose;
            bool tracked = packed is not null && AvatarHandPose.IsValidPacked(packed);
            if (tracked)
            {
                AvatarHandPose.Decode(packed, _directions);
            }
            else
            {
                AvatarHandBasePose basePose = Side == HandSide.Left
                    ? _avatar.LeftHandBasePose
                    : _avatar.RightHandBasePose;
                AvatarHandPose.BuildBasePose(basePose, _restCanonical, _directions);
            }

            _solver.Compose(locals, parents);
            if (tracked)
                AvatarHandRig.ApplyTracked(_solver, _fingerBones, Side, _directions, _restCanonical);
            else
                AvatarHandRig.Apply(_solver, _fingerBones, Side, _directions);
            _solver.WriteLocals();
        }

        private void Bind(SkeletonAsset asset)
        {
            _boundAsset = asset;
            if (_fingerBones.Length != AvatarHandPose.DirectionCount)
                _fingerBones = new int[AvatarHandPose.DirectionCount];

            bool complete = AvatarHandRig.TryResolveFingerBones(asset, _fingerBones);
            if (!complete && !_warnedMissingFingers)
            {
                _warnedMissingFingers = true;
                GameRoot.Log?.Warning(
                    "[AvatarHandPose] '{Asset}' is missing canonical finger bones; only present chains are posed.",
                    asset.SourcePath ?? "(asset)");
            }

            AvatarHandRig.ReadRestCanonical(asset, _fingerBones, Side, _restCanonical);
        }

        public override IWorldElement BuildUI() => new Element();
    }
}
