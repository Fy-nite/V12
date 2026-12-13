using System;
using System.Collections.Generic;
using System.IO;
using V12.Avatar.Components;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Skeletal.Components;

namespace V12.Avatar
{
    /// <summary>Which bone each slot attaches to when the library does not name
    /// one. These are the canonical <c>SkeletalBoneRole</c> names.</summary>
    public static class AvatarSlotBones
    {
        public static string For(AvatarSlot slot) => slot switch
        {
            AvatarSlot.Head => "Head",
            AvatarSlot.Face => "Head",
            AvatarSlot.Body => "Hips",
            AvatarSlot.HandLeft => "LeftHand",
            AvatarSlot.HandRight => "RightHand",
            AvatarSlot.ShoeLeft => "LeftFoot",
            AvatarSlot.ShoeRight => "RightFoot",
            AvatarSlot.Top => "Chest",
            AvatarSlot.Bottom => "Hips",
            AvatarSlot.Headwear => "Head",
            _ => "Hips",
        };

        /// <summary>Slots whose parts default to keeping their own size and
        /// following the bone tip, instead of stretching with the chain.</summary>
        public static bool DefaultsToDetached(AvatarSlot slot)
            => slot is AvatarSlot.HandLeft or AvatarSlot.HandRight
                    or AvatarSlot.ShoeLeft or AvatarSlot.ShoeRight;
    }

    /// <summary>
    /// Joint layout used when an avatar has NO armature - the common case for
    /// stylised block parts authored straight in Blender.
    ///
    /// Every part's GLB has its origin at its joint (the exporter centres it),
    /// so placing the part is just "translate to the slot's joint". Positions
    /// are metres, Y up (the GLB export is Y-up, as is the world), for a
    /// ~1.75 m avatar; they line up with the part sizes the exporter produces
    /// (head 0.5 tall, body block 0.5, and so on).
    ///
    /// Once a real <see cref="SkeletalManagerComponent"/> is present the bone
    /// path takes over and this table is ignored.
    /// </summary>
    public static class AvatarSlotLayout
    {
        public static (System.Numerics.Vector3 Position, System.Numerics.Vector3 RotationDegrees) For(
            AvatarSlot slot, AvatarProportions? proportions = null)
        {
            var p = proportions?.Sanitized();

            // Leg/arm sliders move the joints, so proportions still work
            // without a rig.
            float leg = p?.LegLength ?? 1f;
            float arm = p?.ArmLength ?? 1f;

            return slot switch
            {
                // Hips: the shared seat of the body block and the waistband.
                AvatarSlot.Body => (new(0f, 0.625f * leg, 0f), default),
                AvatarSlot.Bottom => (new(0f, 0.625f * leg, 0f), default),

                // Chest: the shirt hangs from its hem, overlapping the body top.
                AvatarSlot.Top => (new(0f, 1.09f * leg, 0f), default),

                // Neck.
                AvatarSlot.Head => (new(0f, 1.25f * leg, 0f), default),
                AvatarSlot.Headwear => (new(0f, 1.84f * leg, 0f), default),
                AvatarSlot.Face => (new(0f, 1.55f * leg, 0.25f), default),

                // Wrists, rotated so the fingers hang down (the GLB's fingers
                // point +Y, so pitch 180 puts them along -Y).
                AvatarSlot.HandLeft => (new(0.375f * arm, 1.15f, 0f), new(180f, 0f, 0f)),
                AvatarSlot.HandRight => (new(-0.375f * arm, 1.15f, 0f), new(180f, 0f, 0f)),

                // Soles on the floor.
                AvatarSlot.ShoeLeft => (new(0.2f, 0f, 0f), default),
                AvatarSlot.ShoeRight => (new(-0.2f, 0f, 0f), default),

                _ => (System.Numerics.Vector3.Zero, default),
            };
        }
    }

    /// <summary>
    /// Builds the visible part tree for an <see cref="AvatarDefinition"/>.
    ///
    /// Parts are imported once per slot into a container under the avatar
    /// element and follow the rig through
    /// <see cref="AvatarPartAttachmentComponent"/>. A slot whose part is missing
    /// from the library falls back to the slot default, then is skipped, so a
    /// definition from another game can never produce a broken body.
    /// </summary>
    public static class AvatarAssembler
    {
        public const string ContainerName = "AvatarParts";
        public const string PartPrefix = "AvatarPart_";

        /// <summary>
        /// (Re)assemble <paramref name="owner"/> from <paramref name="definition"/>.
        /// Returns the created part elements, in slot order.
        /// </summary>
        public static List<Element> Build(
            IWorldElement owner,
            AvatarDefinition definition,
            AvatarLibrary library,
            SkeletalManagerComponent? manager = null)
        {
            var built = new List<Element>();
            if (owner == null || definition == null || library == null) return built;

            manager ??= owner.GetComponent<SkeletalManagerComponent>()
                        ?? owner.Parent?.GetComponent<SkeletalManagerComponent>();

            var container = owner.FindChildByName(ContainerName) as Element;
            if (container == null)
            {
                container = new Element(ContainerName);
                owner.AddChild(container);
            }

            foreach (var child in container.Children.ToArray())
                container.RemoveChild(child);

            foreach (var (slot, partRef) in definition.Parts)
            {
                var part = library.Find(partRef.Id) ?? library.FindDefaultFor(slot);
                if (part == null) continue;

                // Skinned parts need the body's shared skeleton and a mesh merge
                // (phase 2). Importing one now would spawn a second skeleton per
                // part, so skip it cleanly and keep the rest of the avatar intact.
                if (part.Attach == AvatarAttach.Skinned && slot != AvatarSlot.Body)
                {
                    GameRoot.Log?.Warning(
                        "[Avatar] Skinned part '{Part}' skipped: skinned assembly is not implemented yet", part.Id);
                    continue;
                }

                string uri = library.Resolve(part);
                if (string.IsNullOrWhiteSpace(uri)) continue;

                var host = new Element($"{PartPrefix}{slot}_{part.Id}");
                container.AddChild(host);

                try
                {
                    var options = new ModelImportOptions
                    {
                        // Body parts are the rig carrier: import their skeleton but
                        // do not spawn a player/animator for them.
                        AddSkeletalPlayer = false,
                        AutoPlayFirstClip = false,
                    };
                    var modelRoot = ModelImporter.Import(host, uri, options);
                    if (modelRoot != null && string.IsNullOrEmpty(modelRoot.Name))
                        modelRoot.Name = part.Id;
                }
                catch (Exception ex)
                {
                    GameRoot.Log?.Warning(ex,
                        "[Avatar] Part '{Part}' could not be imported for slot {Slot}", part.Id, slot);
                    container.RemoveChild(host);
                    continue;
                }

                var layout = AvatarSlotLayout.For(slot, definition.Proportions);

                var attachment = new AvatarPartAttachmentComponent
                {
                    Manager = manager,
                    Bone = string.IsNullOrWhiteSpace(part.AnchorBone) ? AvatarSlotBones.For(slot) : part.AnchorBone,
                    Fit = ResolveFit(slot, partRef),
                    Offset = new System.Numerics.Vector3(part.OffsetX, part.OffsetY, part.OffsetZ),
                    RotationDegrees = new System.Numerics.Vector3(part.RotationX, part.RotationY, part.RotationZ),
                    Scale = part.Scale * (partRef.Scale <= 0f ? 1f : partRef.Scale) * ScaleForSlot(definition, slot),

                    // No armature: place the part at its slot joint directly.
                    UseStaticPlacement = manager == null,
                    StaticPosition = layout.Position,
                    StaticRotationDegrees = layout.RotationDegrees,
                };
                host.AddComponent(attachment);

                GameRoot.Log?.Information(
                    "[Avatar] {Slot} <- {Part} pos=({X:0.###},{Y:0.###},{Z:0.###}) rot=({RX:0.#},{RY:0.#},{RZ:0.#}) scale={Scale:0.###} static={Static}",
                    slot, part.Id, layout.Position.X, layout.Position.Y, layout.Position.Z,
                    layout.RotationDegrees.X, layout.RotationDegrees.Y, layout.RotationDegrees.Z,
                    attachment.Scale, attachment.UseStaticPlacement);

                if (!string.IsNullOrWhiteSpace(partRef.Tint))
                    Tint(host, partRef.Tint);

                built.Add(host);
            }

            return built;
        }

        /// <summary>A definition may set a per-part fit; when it leaves the
        /// default, hands/shoes still start Detached because that is what keeps
        /// them from stretching with the arms.</summary>
        public static AvatarFit ResolveFit(AvatarSlot slot, AvatarPartRef? partRef)
        {
            if (partRef != null && partRef.Fit != AvatarFit.Stretch) return partRef.Fit;
            return AvatarSlotBones.DefaultsToDetached(slot) ? AvatarFit.Detached : AvatarFit.Stretch;
        }

        private static float ScaleForSlot(AvatarDefinition definition, AvatarSlot slot)
        {
            var p = definition.Proportions;
            float baseScale = MathF.Max(0.01f, p.Scale);
            return slot switch
            {
                AvatarSlot.Head or AvatarSlot.Face => baseScale * MathF.Max(0.01f, p.HeadScale),
                AvatarSlot.HandLeft or AvatarSlot.HandRight => baseScale * MathF.Max(0.01f, p.HandScale),
                _ => baseScale,
            };
        }

        /// <summary>Apply a flat tint to every material under the part. Real
        /// per-slot tinting lands with the skinned phase; this is enough to see
        /// a chosen colour on an attached part.</summary>
        public static void Tint(IWorldElement element, string hex)
        {
            if (!TryParse(hex, out var rgb)) return;

            void Walk(IWorldElement node)
            {
                if (node.GetComponent<MaterialComponent>() is { } material)
                {
                    material.R = rgb.X;
                    material.G = rgb.Y;
                    material.B = rgb.Z;
                }

                foreach (var child in node.Children)
                    Walk(child);
            }

            Walk(element);
        }

        private static bool TryParse(string hex, out System.Numerics.Vector3 rgb)
        {
            rgb = default;
            if (string.IsNullOrWhiteSpace(hex)) return false;

            string value = hex.Trim().TrimStart('#');
            if (value.Length != 6) return false;

            try
            {
                rgb = new System.Numerics.Vector3(
                    Convert.ToInt32(value[..2], 16) / 255f,
                    Convert.ToInt32(value[2..4], 16) / 255f,
                    Convert.ToInt32(value[4..], 16) / 255f);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
