using System;
using System.Numerics;
using V12.Core;
using V12.Components;
using V12.Core.Core.Interfaces;
using V12.Skeletal;
using V12.Skeletal.Components;

namespace V12.Avatar.Components
{
    /// <summary>
    /// Drives an avatar's arm chains from tracked hand targets with a hard reach
    /// limit.
    ///
    /// VR rule: the avatar's hand follows the controller, but the arm never
    /// stretches past what the avatar's proportions allow. When a tracked hand
    /// is further than the arm can reach, the target is clamped to the reachable
    /// sphere and the arm solves fully extended toward it;
    /// <see cref="LeftOverreach"/>/<see cref="RightOverreach"/> report how far the
    /// hand fell short so a game can draw a controller at the true position.
    ///
    /// Runs as an <see cref="SkeletalPoseStage.Ik"/> stage: after animation has
    /// written the pose, before attachments read it.
    /// </summary>
    [ComponentEntry("AVATAR", "Avatar Arm IK", SingleInstance = true, SortOrder = 21, Icon = "move")]
    public sealed class AvatarArmIkComponent : ComponentBase
    {
        private SkeletalManagerComponent? _manager;
        private bool _hooked;

        private readonly int[] _leftChain = new int[3];
        private readonly int[] _rightChain = new int[3];
        private float _leftRestReach;
        private float _rightRestReach;

        public override string Name => "Avatar Arm IK";
        public override string Description => "Reach-limited two-bone arm IK from tracked hands";

        public string LeftUpperArmBone { get; set; } = "LeftUpperArm";
        public string LeftLowerArmBone { get; set; } = "LeftLowerArm";
        public string LeftHandBone { get; set; } = "LeftHand";
        public string RightUpperArmBone { get; set; } = "RightUpperArm";
        public string RightLowerArmBone { get; set; } = "RightLowerArm";
        public string RightHandBone { get; set; } = "RightHand";

        /// <summary>Arm proportion from the avatar's sliders; reach is the rig's
        /// own rest length times this.</summary>
        public float ArmScale { get; set; } = 1f;

        /// <summary>Extra reach budget in metres (a shoulder offset, usually).</summary>
        public float ReachBonus { get; set; }

        /// <summary>Elbow bend direction in model space; down and slightly back
        /// keeps human elbows from flipping.</summary>
        public Vector3 LeftPole { get; set; } = new(0.2f, -1f, -0.2f);
        public Vector3 RightPole { get; set; } = new(-0.2f, -1f, -0.2f);

        /// <summary>World-space hand targets. Null disables that arm.</summary>
        public Vector3? LeftTarget { get; set; }
        public Vector3? RightTarget { get; set; }

        /// <summary>How far the hand fell short of its target, in metres.</summary>
        public float LeftOverreach { get; private set; }
        public float RightOverreach { get; private set; }

        public SkeletalManagerComponent? Manager => _manager;

        public override void Update(float deltaTime)
        {
            if (!_hooked) Hook();
        }

        private void Hook()
        {
            var owner = Owner;
            _manager = owner?.GetComponent<SkeletalManagerComponent>()
                       ?? owner?.Parent?.GetComponent<SkeletalManagerComponent>();
            if (_manager == null) return;

            _leftChain[0] = _manager.IndexOfBone(LeftUpperArmBone);
            _leftChain[1] = _manager.IndexOfBone(LeftLowerArmBone);
            _leftChain[2] = _manager.IndexOfBone(LeftHandBone);
            _rightChain[0] = _manager.IndexOfBone(RightUpperArmBone);
            _rightChain[1] = _manager.IndexOfBone(RightLowerArmBone);
            _rightChain[2] = _manager.IndexOfBone(RightHandBone);

            _leftRestReach = ChainLength(_leftChain);
            _rightRestReach = ChainLength(_rightChain);

            _manager.AddPoseStage(SkeletalPoseStage.Ik, OnPose);
            _hooked = true;

            GameRoot.Log?.Information(
                "[Avatar] Arm IK hooked (left={L:0.00}m right={R:0.00}m)",
                _leftRestReach, _rightRestReach);
        }

        public override void OnDetach(IWorldElement worldElement)
        {
            if (_hooked && _manager != null)
                _manager.RemovePoseStage(OnPose);
            _hooked = false;
            base.OnDetach(worldElement);
        }

        /// <summary>Bind-pose length of a three-bone chain: how far this arm can
        /// physically reach before any proportion scaling.</summary>
        private float ChainLength(int[] chain)
        {
            if (_manager == null) return 0f;
            if (chain[0] < 0 || chain[1] < 0 || chain[2] < 0) return 0f;

            Vector3 a = _manager.GetBoneModelMatrix(chain[0]).Translation;
            Vector3 b = _manager.GetBoneModelMatrix(chain[1]).Translation;
            Vector3 c = _manager.GetBoneModelMatrix(chain[2]).Translation;
            return Vector3.Distance(a, b) + Vector3.Distance(b, c);
        }

        private void OnPose(SkeletalManagerComponent manager)
        {
            Solve(manager, _leftChain, LeftTarget, LeftPole, _leftRestReach, true);
            Solve(manager, _rightChain, RightTarget, RightPole, _rightRestReach, false);
        }

        private void Solve(
            SkeletalManagerComponent manager,
            int[] chain,
            Vector3? worldTarget,
            Vector3 pole,
            float restReach,
            bool isLeft)
        {
            if (worldTarget is not { } target) return;
            if (chain[0] < 0 || chain[1] < 0 || chain[2] < 0) return;
            if (restReach <= 0f) return;

            var locals = manager.BoneLocals;
            if (locals.Length == 0) return;

            Matrix4x4 world = manager.Owner?.WorldTransform ?? Matrix4x4.Identity;
            if (!Matrix4x4.Invert(world, out var inv)) return;

            Vector3 targetModel = Vector3.Transform(target, inv);
            float budget = restReach * MathF.Max(0.01f, ArmScale) + ReachBonus;

            SkeletalIk.SolveTwoBoneLimited(
                locals.AsSpan(), manager.BoneParents, chain,
                targetModel, pole, budget, out float residual);

            if (isLeft) LeftOverreach = residual;
            else RightOverreach = residual;
        }

        public override IWorldElement BuildUI() => new Element();
    }
}
