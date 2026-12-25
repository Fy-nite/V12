using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Skeletal;
using V12.Skeletal.Components;

namespace V12.Avatar.Components
{
    /// <summary>
    /// Bridges replicated avatar state into the local presentation rig
    /// each tick, on the parts container before locomotion and the
    /// manager copy the pose:
    ///
    /// - head pitch: copied from the synced
    ///   <see cref="AvatarComponent.HeadPitchDegrees"/> into locomotion,
    ///   or zeroed when a tracked head proxy owns the neck instead;
    /// - hand targets: when <see cref="AvatarComponent.HandsTracked"/>,
    ///   the replicated hand proxies' world positions become the arm IK
    ///   targets, else the targets clear and the gait swings the arms;
    /// - head proxy: wired into the neck IK as its explicit target.
    ///
    /// It also registers a Final pose stage that aligns the head bone's
    /// rotation to the tracked head proxy, so the head looks where the
    /// owner looks (yaw and pitch), not just sits where the neck chain
    /// reaches. Everything here is local presentation: the proxies'
    /// transforms are the replicated input, the bones are rebuilt
    /// per peer like the parts.
    /// </summary>
    [ComponentEntry("AVATAR", "Avatar Pose Driver", SingleInstance = true, SortOrder = 23, Icon = "eye")]
    public sealed class AvatarPoseDriverComponent : ComponentBase
    {
        public AvatarPoseDriverComponent()
        {
            SimulationScope = ComponentSimulationScope.Everywhere;
        }

        private AvatarComponent? _avatar;
        private SkeletalProceduralLocomotionComponent? _locomotion;
        private SkeletalIKComponent? _neckIk;
        private AvatarArmIkComponent? _armIk;
        private SkeletalManagerComponent? _manager;
        private IWorldElement? _headProxy;
        private IWorldElement? _leftHandProxy;
        private IWorldElement? _rightHandProxy;
        private bool _hooked;

        public override string Name => "Avatar Pose Driver";
        public override string Description => "Drives procedural pose inputs from replicated avatar state and proxies";

        public override void OnDetach(IWorldElement worldElement)
        {
            if (_hooked && _manager is not null)
                _manager.RemovePoseStage(OnFinalPose);

            _hooked = false;
            _avatar = null;
            _locomotion = null;
            _neckIk = null;
            _armIk = null;
            _manager = null;
            base.OnDetach(worldElement);
        }

        public override void Update(float deltaTime)
        {
            var owner = Owner;
            if (owner is null) return;

            _avatar ??= owner.Parent?.GetComponent<AvatarComponent>();
            if (_avatar is null) return;

            var avatarElement = owner.Parent;
            if (avatarElement is not null)
            {
                _headProxy ??= avatarElement.FindChildByName(AvatarAssembler.HeadProxyName);
                _leftHandProxy ??= avatarElement.FindChildByName(AvatarAssembler.LeftHandProxyName);
                _rightHandProxy ??= avatarElement.FindChildByName(AvatarAssembler.RightHandProxyName);
            }

            _locomotion ??= owner.GetComponent<SkeletalProceduralLocomotionComponent>();
            _neckIk ??= owner.GetComponent<SkeletalIKComponent>();
            _armIk ??= owner.GetComponent<AvatarArmIkComponent>();
            _manager ??= owner.GetComponent<SkeletalManagerComponent>();

            if (_manager is not null && !_hooked)
            {
                _manager.AddPoseStage(SkeletalPoseStage.Final, OnFinalPose);
                _hooked = true;
            }

            if (_locomotion is not null)
            {
                // A tracked head owns the neck through IK; the pitch
                // channel would double-rotate it.
                _locomotion.HeadPitchDegrees = _avatar.HeadTracked
                    ? 0f
                    : _avatar.HeadPitchDegrees;
            }

            if (_neckIk is not null)
            {
                // Only engage neck IK while a head is tracked. Untracked,
                // the proxy sits at the avatar origin and solving toward
                // it would fold the neck chain down to the feet - clear
                // the target so the IK stage stands down entirely.
                var desiredHeadTarget = _avatar.HeadTracked ? _headProxy : null;
                if (!ReferenceEquals(_neckIk.HeadTargetElement, desiredHeadTarget))
                    _neckIk.HeadTargetElement = desiredHeadTarget;
            }

            if (_armIk is not null)
            {
                if (_avatar.HandsTracked && _leftHandProxy is not null && _rightHandProxy is not null)
                {
                    _armIk.LeftTarget = _leftHandProxy.WorldTransform.Translation;
                    _armIk.RightTarget = _rightHandProxy.WorldTransform.Translation;
                }
                else
                {
                    _armIk.LeftTarget = null;
                    _armIk.RightTarget = null;
                }
            }
        }

        /// <summary>
        /// Final stage: turn the head bone to the tracked head proxy's
        /// rotation (model space), keeping the position the neck chain
        /// solved to. Runs after gait and IK have shaped the pose.
        /// </summary>
        private void OnFinalPose(SkeletalManagerComponent manager)
        {
            if (_avatar is null || !_avatar.HeadTracked || _headProxy is null
                || manager.Owner is not { } owner)
                return;

            int head = manager.IndexOfBone("Head");
            if (head < 0 || head >= manager.BoneLocals.Length)
                return;

            Matrix4x4[] locals = manager.BoneLocals;
            int[] parents = manager.BoneParents;
            Matrix4x4[] model = SkeletalIk.ComposeModel(locals, parents);

            if (!Matrix4x4.Decompose(_headProxy.WorldTransform, out _, out Quaternion proxyWorldRot, out _)
                || !Matrix4x4.Decompose(owner.WorldTransform, out _, out Quaternion ownerWorldRot, out _))
                return;

            // Bone model rotation q satisfies world = model * owner
            // (row convention), so model = proxy * owner^-1. System.Numerics
            // Multiply(a, b) produces M(b) * M(a), hence Multiply(owner^-1, proxy).
            Quaternion desiredModelRot = Quaternion.Multiply(
                Quaternion.Inverse(ownerWorldRot), proxyWorldRot);

            Matrix4x4 desired = Matrix4x4.CreateFromQuaternion(desiredModelRot);
            desired.Translation = model[head].Translation;

            int parent = head < parents.Length ? parents[head] : -1;
            Matrix4x4 parentModel = parent >= 0 && parent < model.Length
                ? model[parent]
                : Matrix4x4.Identity;

            locals[head] = Matrix4x4.Invert(parentModel, out var inverseParent)
                ? desired * inverseParent
                : desired;
        }

        public override IWorldElement BuildUI() => new Element();
    }
}
