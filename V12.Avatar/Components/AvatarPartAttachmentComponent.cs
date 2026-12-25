using System;
using System.Numerics;
using V12.Avatar;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Skeletal.Components;

namespace V12.Avatar.Components
{
    /// <summary>
    /// Positions an avatar part on a bone of a <see cref="SkeletalManagerComponent"/>.
    ///
    /// Unlike the generic bone attachment this one understands the avatar's fit
    /// rules:
    /// <list type="bullet">
    /// <item><b>Rigid</b> - follows the bone's origin, never scales.</item>
    /// <item><b>Stretch</b> - follows the bone and scales by the part's scale
    /// (a body/shoulder pad that grows with its owner).</item>
    /// <item><b>Detached</b> - anchored at the bone TIP (the first child bone's
    /// position), so a hand stays at the wrist however long the arm is and keeps
    /// its own size; it never inherits the arm's proportion scale.</item>
    /// </list>
    ///
    /// The part element's own transform is overwritten each tick, which is what
    /// makes it follow the animated pose without a hierarchy inside the skeleton.
    /// </summary>
    [ComponentEntry("AVATAR", "Avatar Part Attachment", SingleInstance = true, SortOrder = 20, Icon = "link")]
    public sealed class AvatarPartAttachmentComponent : ComponentBase
    {
        public AvatarPartAttachmentComponent()
        {
            // The parts tree is rebuilt locally on every peer (see
            // AvatarAssembler) and host elements created that way carry no
            // authority assignment, so the default Simulator scope is
            // host-simulated: on a client this never ticked and every part
            // stayed stacked at the avatar origin (the host's body looked
            // like a head on a blob), while on the host the client's body
            // laid out correctly. Presentation only writes local, fake
            // transforms, so it must run everywhere like AvatarComponent.
            SimulationScope = ComponentSimulationScope.Everywhere;
        }

        private SkeletalManagerComponent? _manager;
        private int _boneIndex = -1;

        public override string Name => "Avatar Part Attachment";
        public override string Description => "Anchors an avatar part to a rig bone";

        public SkeletalManagerComponent? Manager { get; set; }
        public string Bone { get; set; } = "";
        public AvatarFit Fit { get; set; } = AvatarFit.Rigid;

        /// <summary>Offset in bone space (or in tip space when the anchor is at
        /// the tip), metres.</summary>
        public Vector3 Offset { get; set; }

        public Vector3 RotationDegrees { get; set; }
        public float Scale { get; set; } = 1f;

        /// <summary>Place the part at <see cref="StaticPosition"/> when there is
        /// no armature to follow. Blocky, hand-authored parts use this.</summary>
        public bool UseStaticPlacement { get; set; }

        /// <summary>Joint position relative to the avatar, metres, Y up.</summary>
        public Vector3 StaticPosition { get; set; }

        /// <summary>Joint orientation in degrees, XYZ.</summary>
        public Vector3 StaticRotationDegrees { get; set; }

        public override void Update(float deltaTime)
        {
            var owner = Owner;
            if (owner is null) return;

            Resolve();

            Matrix4x4 anchor;
            Matrix4x4 baseWorld;

            if (_manager is not null && _boneIndex >= 0)
            {
                Matrix4x4 model = _manager.GetBoneModelMatrix(_boneIndex);
                anchor = Fit == AvatarFit.Detached ? TipMatrix(model) : model;
                baseWorld = _manager.Owner?.WorldTransform ?? Matrix4x4.Identity;
            }
            else if (UseStaticPlacement)
            {
                // Rig-less: the container under the avatar element is the frame.
                anchor = Matrix4x4.CreateTranslation(StaticPosition)
                         * Rotation(StaticRotationDegrees);
                baseWorld = owner.Parent?.WorldTransform ?? Matrix4x4.Identity;
            }
            else
            {
                return;
            }

            Matrix4x4 local =
                Matrix4x4.CreateTranslation(Offset)
                * Rotation(RotationDegrees)
                * Matrix4x4.CreateScale(Scale);

            Matrix4x4 partModel = local * anchor * baseWorld;

            Matrix4x4 parentWorld = owner.Parent?.WorldTransform ?? Matrix4x4.Identity;
            Matrix4x4 final = Matrix4x4.Invert(parentWorld, out var inv) ? partModel * inv : partModel;

            if (Matrix4x4.Decompose(final, out Vector3 scale, out Quaternion rotation, out Vector3 position))
                owner.LocalTransform = new TRS(position, rotation, scale);
        }

        /// <summary>Model matrix translated to the end of the bone: the position
        /// of its first child bone (wrist/ankle/tip), falling back to a short
        /// offset along the bone's local axis when the bone is terminal.</summary>
        private Matrix4x4 TipMatrix(Matrix4x4 boneModel)
        {
            if (_manager is null) return boneModel;

            int child = FirstChildBone(_boneIndex);
            if (child >= 0)
                return Matrix4x4.CreateTranslation(_manager.GetBoneModelMatrix(child).Translation);

            // Terminal bone: nudge along its own +Y by a small default. Parts
            // with an authored tip offset correct this themselves via Offset.
            return boneModel * Matrix4x4.CreateTranslation(0f, 0.08f, 0f);
        }

        private int FirstChildBone(int parent)
        {
            var parents = _manager!.BoneParents;
            for (int i = 0; i < parents.Length; i++)
                if (parents[i] == parent)
                    return i;
            return -1;
        }

        private static Matrix4x4 Rotation(Vector3 degrees)
        {
            const float toRad = MathF.PI / 180f;
            return Matrix4x4.CreateFromYawPitchRoll(
                degrees.Y * toRad, degrees.X * toRad, degrees.Z * toRad);
        }

        private void Resolve()
        {
            if (_manager is null)
            {
                var owner = Owner;
                _manager = Manager
                           ?? owner?.GetComponent<SkeletalManagerComponent>()
                           ?? owner?.Parent?.GetComponent<SkeletalManagerComponent>()
                           ?? owner?.Parent?.Parent?.GetComponent<SkeletalManagerComponent>();
            }

            if (_manager is not null && _boneIndex < 0 && !string.IsNullOrWhiteSpace(Bone))
                _boneIndex = _manager.IndexOfBone(Bone);
        }

        public override IWorldElement BuildUI() => new Element();
    }
}
