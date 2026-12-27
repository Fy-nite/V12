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
                    FeedTrackedHands(owner, _leftHandProxy, _rightHandProxy);
                }
                else
                {
                    ClearHandTargets();
                }
            }
        }

        /// <summary>
        /// Feeds the tracked hand markers (controller pose mirrored into the
        /// avatar's hand proxies) into the skeletal IK as full hand targets:
        /// position for the arm chain and rotation for the hand bone.
        /// </summary>
        private void FeedTrackedHands(
            IWorldElement container,
            IWorldElement leftProxy,
            IWorldElement rightProxy)
        {
            if (_armIk is null)
                return;

            if (!Matrix4x4.Decompose(container.WorldTransform, out _, out Quaternion ownerWorldRot, out _))
            {
                ClearHandTargets();
                return;
            }

            _armIk.LeftTarget = HandBoneTargetWorld(leftProxy, LeftHandOriginInTracker, ownerWorldRot);
            _armIk.RightTarget = HandBoneTargetWorld(rightProxy, RightHandOriginInTracker, ownerWorldRot);

            _armIk.LeftTargetRotation = Matrix4x4.Decompose(
                leftProxy.WorldTransform, out _, out Quaternion leftProxyRot, out _)
                ? HandBoneTargetWorldRotation(leftProxyRot, LeftHandTrackerRotation)
                : null;
            _armIk.RightTargetRotation = Matrix4x4.Decompose(
                rightProxy.WorldTransform, out _, out Quaternion rightProxyRot, out _)
                ? HandBoneTargetWorldRotation(rightProxyRot, RightHandTrackerRotation)
                : null;
        }

        private void ClearHandTargets()
        {
            if (_armIk is null)
                return;

            _armIk.LeftTarget = null;
            _armIk.RightTarget = null;
            _armIk.LeftTargetRotation = null;
            _armIk.RightTargetRotation = null;
        }

        /// <summary>
        /// World position of the hand bone so the avatar hand part's palm/grip
        /// centre lands on the tracked marker. The attachment puts the part
        /// origin HandTipOffset (avatar-model up) above the hand bone.
        /// </summary>
        private static Vector3 HandBoneTargetWorld(
            IWorldElement proxy,
            Vector3 handOriginInTracker,
            Quaternion ownerWorldRot)
        {
            Vector3 partOriginWorld = Vector3.Transform(handOriginInTracker, proxy.WorldTransform);
            Vector3 ownerUp = Vector3.Transform(Vector3.UnitY, ownerWorldRot);
            return partOriginWorld - ownerUp * HandTipOffset;
        }

        /// <summary>
        /// World rotation for the hand bone: the calibration maps the hand
        /// bone's visible axes into the tracked controller frame, so the hand
        /// bone's world rotation is handFromTracker * proxyRotation (row
        /// matrices). Multiply(a, b) yields M(b) * M(a), hence Multiply(proxy, calibration).
        /// </summary>
        private static Quaternion HandBoneTargetWorldRotation(
            Quaternion proxyWorldRot,
            Quaternion handFromTracker)
        {
            return Quaternion.Normalize(Quaternion.Multiply(proxyWorldRot, handFromTracker));
        }

        /// <summary>
        /// Maps the right hand bone's model frame into the tracked controller
        /// frame for a closed grip hand: knuckles up (+Y), palm inward (-X)
        /// and the grip tunnel along the controller's forward axis (+Z / -Z).
        /// Matches EcoVR's held-tool grip (manifest rotationZ -90).
        /// </summary>
        public Quaternion RightHandTrackerRotation { get; set; } = CreateRightHandTrackerRotation();

        /// <summary>
        /// Maps the left hand bone's model frame into the tracked controller
        /// frame for the open hand: fingers forward (-Z), thumb up (+Y), palm
        /// inward (+X). Manifest rotationZ +90.
        /// </summary>
        public Quaternion LeftHandTrackerRotation { get; set; } = CreateLeftHandTrackerRotation();

        private static Quaternion CreateRightHandTrackerRotation()
        {
            var m = Matrix4x4.Identity;
            m.M11 = 0f;  m.M12 = 1f;  m.M13 = 0f;
            m.M21 = 0f;  m.M22 = 0f;  m.M23 = -1f;
            m.M31 = -1f; m.M32 = 0f;  m.M33 = 0f;
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
        }

        private static Quaternion CreateLeftHandTrackerRotation()
        {
            var m = Matrix4x4.Identity;
            m.M11 = 0f; m.M12 = 0f;  m.M13 = 1f;
            m.M21 = 0f; m.M22 = -1f; m.M23 = 0f;
            m.M31 = 1f; m.M32 = 0f;  m.M33 = 0f;
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
        }

        // Where the hand marker sits inside the hand part (part-local): the
        // palm/grip centre, 7.52 cm along the fingers (+Y) and 3.44 cm toward
        // the palm (+Z). The hand is placed so this point lands on the tracked
        // marker instead of the wrist origin.
        private static readonly Vector3 HandPalmLocal = new(0f, 0.0752f, 0.0344f);

        /// <summary>
        /// Part-local palm centre aligned with an OpenXR hand-tracking palm
        /// joint (mid-palm rather than the controller grip tunnel marker).
        /// </summary>
        public static readonly Vector3 TrackedPalmLocal = new(0f, 0.04f, 0.006f);

        /// <summary>
        /// Part-local rotation the avatar catalog applies to the hand mesh:
        /// +90 degrees around Z for the left hand and -90 for the right (the
        /// hand parts' manifest <c>rotationZ</c>). Maps the canonical hand part
        /// frame (+Y fingers, +Z palm, +X thumb side on the right / mirrored
        /// on the left) into the hand bone's frame.
        /// </summary>
        public static Quaternion HandPartLocalRotation(HandSide side)
            => Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(
                0f, 0f, (side == HandSide.Left ? MathF.PI * 0.5f : -MathF.PI * 0.5f)));

        /// <summary>
        /// Combined part-frame -> tracker-frame matrix used by the hand proxy
        /// conversions below: manifest hand rotation followed by the controller
        /// calibration rotation.
        /// </summary>
        private static Matrix4x4 PartToTrackerMatrix(HandSide side)
            => Matrix4x4.CreateFromQuaternion(HandPartLocalRotation(side))
               * Matrix4x4.CreateFromQuaternion(side == HandSide.Left
                   ? CreateLeftHandTrackerRotation()
                   : CreateRightHandTrackerRotation());

        // Part-local palm point expressed in the tracked controller frame,
        // negated: the hand part origin's offset from the marker.
        private static readonly Vector3 RightHandOriginInTracker =
            -Vector3.Transform(HandPalmLocal, PartToTrackerMatrix(HandSide.Right));

        private static readonly Vector3 LeftHandOriginInTracker =
            -Vector3.Transform(HandPalmLocal, PartToTrackerMatrix(HandSide.Left));

        // AvatarPartAttachmentComponent puts a terminal hand part this far
        // above the hand bone (along the hand bone's local +Y axis).
        private const float HandTipOffset = 0.08f;

        /// <summary>
        /// Converts a driver-tracked palm pose (canonical hand part frame
        /// orientation and palm-centre world position) into the legacy
        /// tracker-frame world pose that the hand proxy elements carry into
        /// <see cref="FeedTrackedHands"/>.
        ///
        /// The existing proxy convention maps the proxy rotation through the
        /// controller calibration and places the part's
        /// <see cref="HandPalmLocal"/> point at the proxy marker. Pre-applying
        /// those known offsets here lets tracked hands reuse the exact same
        /// replicated proxy transform and arm IK path as controllers, while
        /// landing the hand part at the true palm orientation and position
        /// (including the terminal-bone tip offset).
        /// </summary>
        public static bool TryComputeTrackedHandProxy(
            HandSide side,
            Quaternion partWorldRotation,
            Vector3 palmWorldPosition,
            Quaternion ownerWorldRotation,
            out Vector3 proxyWorldPosition,
            out Quaternion proxyWorldRotation)
        {
            proxyWorldPosition = default;
            proxyWorldRotation = Quaternion.Identity;
            if (!float.IsFinite(partWorldRotation.X) || !float.IsFinite(partWorldRotation.W))
                return false;

            Matrix4x4 partWorld = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(partWorldRotation));
            Matrix4x4 partToTracker = PartToTrackerMatrix(side);
            Matrix4x4 handPartLocal = Matrix4x4.CreateFromQuaternion(HandPartLocalRotation(side));
            if (!Matrix4x4.Invert(partToTracker, out Matrix4x4 trackerToPart)
                || !Matrix4x4.Invert(handPartLocal, out Matrix4x4 partToHandBone))
                return false;

            // Legacy target hand world rotation W = C * P; part orientation is
            // R_local * W = (R_local * C) * P, so P = (R_local * C)^-1 * D.
            Matrix4x4 proxyRotation = trackerToPart * partWorld;
            Matrix4x4 handBoneWorldRotation = partToHandBone * partWorld;
            proxyWorldRotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(proxyRotation));
            Quaternion handBoneWorld = Quaternion.Normalize(
                Quaternion.CreateFromRotationMatrix(handBoneWorldRotation));

            // The proxy offset places part-local HandPalmLocal at the proxy
            // origin; shift so the tracked palm point lands at palmWorldPosition
            // and cancel the legacy terminal-tip offset (part origin sits
            // HandTipOffset along the hand bone's +Y from the hand bone head,
            // while the legacy hand-bone target subtracts owner-up * the same).
            Vector3 ownerUp = Vector3.Transform(Vector3.UnitY, Quaternion.Normalize(ownerWorldRotation));
            Vector3 boneUp = Vector3.Transform(Vector3.UnitY, handBoneWorld);
            Vector3 palmShift = Vector3.Transform(HandPalmLocal - TrackedPalmLocal, partWorld);
            proxyWorldPosition = palmWorldPosition + palmShift + (ownerUp - boneUp) * HandTipOffset;
            return true;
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
