using System;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;

namespace V12.Avatar.Components
{
    /// <summary>
    /// Owner-side producer for finger tracking: samples the renderer's
    /// <see cref="IXRHandTrackingSource"/> (OpenXR hand joints, including
    /// SteamVR/Index controller-inferred skeletal input) and publishes compact
    /// canonical finger directions on the avatar's replicated
    /// <see cref="AvatarComponent.LeftHandPose"/>/<see cref="AvatarComponent.RightHandPose"/>.
    ///
    /// Default simulation scope is Simulator, so only the peer that simulates
    /// the avatar runs it - its owner. Remote peers receive the packed poses
    /// through the normal [Sync] value channel and their local
    /// <see cref="AvatarHandPoseComponent"/> poses the hand skeleton.
    /// </summary>
    [ComponentEntry("AVATAR", "Avatar Hand Tracking", SingleInstance = true, SortOrder = 24, Icon = "hand")]
    public sealed class AvatarHandTrackingComponent : ComponentBase
    {
        private AvatarComponent? _avatar;
        private IXRHandTrackingSource? _source;

        private readonly XRHandJointSample[] _leftJoints = new XRHandJointSample[XRHandTracking.JointCount];
        private readonly XRHandJointSample[] _rightJoints = new XRHandJointSample[XRHandTracking.JointCount];
        private readonly byte[] _scratch = new byte[AvatarHandPose.PackedLength];

        public override string Name => "Avatar Hand Tracking";
        public override string Description => "Samples the XR driver hand skeleton and syncs finger poses from the avatar owner";

        /// <summary>True when a renderer hand-tracking source was registered on the last tick.</summary>
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
        public bool HasTrackingSource { get; private set; }

        public override void OnDetach(IWorldElement worldElement)
        {
            _avatar = null;
            _source = null;
            HasTrackingSource = false;
            base.OnDetach(worldElement);
        }

        public override void Update(float deltaTime)
        {
            var owner = Owner;
            if (owner is null) return;

            _avatar ??= owner.GetComponent<AvatarComponent>();
            if (_avatar is null) return;

            // The runtime service appears when XR activates and unregisters when
            // it stops; re-resolve every tick so starting XR after spawn works.
            var registry = GameRoot.Instance?.Registry;
            _source = registry?.Get<IXRHandTrackingSource>("XRTrackingService")
                      ?? registry?.Get<IXRHandTrackingSource>();
            HasTrackingSource = _source is not null;

            UpdateHand(HandSide.Left, _leftJoints, ref _avatar.LeftHandPose);
            UpdateHand(HandSide.Right, _rightJoints, ref _avatar.RightHandPose);
        }

        private void UpdateHand(HandSide side, XRHandJointSample[] joints, ref byte[]? field)
        {
            bool captured = _source is not null
                            && _source.TryGetHandJoints(side, joints, out _)
                            && AvatarHandPose.TryCapture(joints, side, _scratch);
            if (!captured)
            {
                if (field is not null)
                    field = null;
                return;
            }

            if (field is not null && field.Length == AvatarHandPose.PackedLength)
            {
                bool same = true;
                for (int i = 0; i < AvatarHandPose.PackedLength; i++)
                {
                    if (field[i] == _scratch[i]) continue;
                    same = false;
                    break;
                }
                if (same) return;
            }

            // A fresh array reference is required: [Sync] array polling
            // compares by reference and publishes the new snapshot.
            var pose = new byte[AvatarHandPose.PackedLength];
            Array.Copy(_scratch, pose, pose.Length);
            field = pose;
        }

        public override IWorldElement BuildUI() => new Element();
    }
}
