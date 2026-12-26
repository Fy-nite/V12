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

        /// <summary>
        /// Optional world-space hand bone rotation targets. When set alongside
        /// the position target, the hand bone is turned to this rotation after
        /// the arm solve (the wrist stays where the chain reached).
        /// </summary>
        public Quaternion? LeftTargetRotation { get; set; }
        public Quaternion? RightTargetRotation { get; set; }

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
            bool leftSolved = Solve(manager, _leftChain, LeftTarget, LeftPole, _leftRestReach, true);
            bool rightSolved = Solve(manager, _rightChain, RightTarget, RightPole, _rightRestReach, false);

            if ((leftSolved && LeftTargetRotation.HasValue)
                || (rightSolved && RightTargetRotation.HasValue))
            {
                ApplyHandRotations(manager, leftSolved, rightSolved);
            }
        }

        private bool Solve(
            SkeletalManagerComponent manager,
            int[] chain,
            Vector3? worldTarget,
            Vector3 pole,
            float restReach,
            bool isLeft)
        {
            if (worldTarget is not { } target) return false;
            if (chain[0] < 0 || chain[1] < 0 || chain[2] < 0) return false;
            if (restReach <= 0f) return false;

            var locals = manager.BoneLocals;
            if (locals.Length == 0) return false;

            Matrix4x4 world = manager.Owner?.WorldTransform ?? Matrix4x4.Identity;
            if (!Matrix4x4.Invert(world, out var inv)) return false;

            Vector3 targetModel = Vector3.Transform(target, inv);
            float budget = restReach * MathF.Max(0.01f, ArmScale) + ReachBonus;

            SkeletalIk.SolveTwoBoneLimited(
                locals.AsSpan(), manager.BoneParents, chain,
                targetModel, pole, budget, out float residual);

            if (isLeft) LeftOverreach = residual;
            else RightOverreach = residual;
            return true;
        }

        /// <summary>
        /// Turns each solved hand bone to its full-pose target rotation (XR
        /// hand markers carry controller orientation as well as position), so
        /// the avatar hand follows the controller instead of the forearm.
        /// </summary>
        private void ApplyHandRotations(
            SkeletalManagerComponent manager,
            bool leftSolved,
            bool rightSolved)
        {
            var locals = manager.BoneLocals;
            int[] parents = manager.BoneParents;
            if (locals.Length == 0 || parents.Length != locals.Length) return;

            Matrix4x4 ownerWorld = manager.Owner?.WorldTransform ?? Matrix4x4.Identity;
            if (!Matrix4x4.Decompose(ownerWorld, out _, out Quaternion ownerWorldRot, out _))
                return;

            Matrix4x4[] model = SkeletalIk.ComposeModel(locals, parents);
            if (leftSolved)
                ApplyHandRotation(locals, parents, model, _leftChain[2], LeftTargetRotation, ownerWorldRot);
            if (rightSolved)
                ApplyHandRotation(locals, parents, model, _rightChain[2], RightTargetRotation, ownerWorldRot);
        }

        private static void ApplyHandRotation(
            Matrix4x4[] locals,
            int[] parents,
            Matrix4x4[] model,
            int hand,
            Quaternion? worldRot,
            Quaternion ownerWorldRot)
        {
            if (worldRot is not { } rotation)
                return;
            if (hand < 0 || hand >= locals.Length || hand >= model.Length)
                return;

            // world = model * owner (row matrices) => model = world * owner^-1.
            // System.Numerics Multiply(a, b) yields M(b) * M(a), hence
            // Multiply(owner^-1, world).
            Quaternion modelRot = Quaternion.Normalize(Quaternion.Multiply(
                Quaternion.Inverse(ownerWorldRot), rotation));

            Matrix4x4 desired = Matrix4x4.CreateFromQuaternion(modelRot);
            desired.Translation = model[hand].Translation;

            int parent = hand < parents.Length ? parents[hand] : -1;
            Matrix4x4 parentModel = parent >= 0 && parent < model.Length
                ? model[parent]
                : Matrix4x4.Identity;
            locals[hand] = Matrix4x4.Invert(parentModel, out var inverseParent)
                ? desired * inverseParent
                : desired;
        }

        public override IWorldElement BuildUI() => new Element();
    }
}
