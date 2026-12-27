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
    /// The frame faces -Z, the engine's forward (<c>PlayerRigComponent</c>,
    /// cameras): the left hand/shoe sit at -X, the face plate at -Z. Blender
    /// parts are authored facing +Z (eyes, shoe toe), so every placement
    /// carries a 180-degree yaw that turns the geometry into this frame, and
    /// an avatar element can copy the rig rotation unchanged. Hands keep
    /// their pitch instead: pitch 180 already turns the +Y fingers down and
    /// the +Z palm to -Z.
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

            // Facing -Z (see class notes): yaw 180 turns the +Z-authored
            // geometry around.
            var turn = new System.Numerics.Vector3(0f, 180f, 0f);

            return slot switch
            {
                // Hips: the shared seat of the body block and the waistband.
                AvatarSlot.Body => (new(0f, 0.625f * leg, 0f), turn),
                AvatarSlot.Bottom => (new(0f, 0.625f * leg, 0f), turn),

                // Chest: the shirt hangs from its hem, overlapping the body top.
                AvatarSlot.Top => (new(0f, 1.09f * leg, 0f), turn),

                // Neck.
                AvatarSlot.Head => (new(0f, 1.25f * leg, 0f), turn),
                AvatarSlot.Headwear => (new(0f, 1.84f * leg, 0f), turn),
                AvatarSlot.Face => (new(0f, 1.55f * leg, -0.25f), turn),

                // Wrists: left is -X when facing -Z. Pitch 180 hangs the
                // fingers down (the GLB's fingers point +Y) and puts the
                // palm on the -Z face in the same move.
                AvatarSlot.HandLeft => (new(-0.375f * arm, 1.15f, 0f), new(180f, 0f, 0f)),
                AvatarSlot.HandRight => (new(0.375f * arm, 1.15f, 0f), new(180f, 0f, 0f)),

                // Soles on the floor.
                AvatarSlot.ShoeLeft => (new(-0.2f, 0f, 0f), turn),
                AvatarSlot.ShoeRight => (new(0.2f, 0f, 0f), turn),

                _ => (System.Numerics.Vector3.Zero, turn),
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

        /// <summary>Name of the tracked-head proxy element under the avatar.</summary>
        public const string HeadProxyName = "HeadProxy";

        /// <summary>Name of the tracked-left-hand proxy element under the avatar.</summary>
        public const string LeftHandProxyName = "LeftHandProxy";

        /// <summary>Name of the tracked-right-hand proxy element under the avatar.</summary>
        public const string RightHandProxyName = "RightHandProxy";

        /// <summary>
        /// (Re)assemble <paramref name="owner"/> from <paramref name="definition"/>.
        /// Returns the created part elements, in slot order.
        /// </summary>
        public static List<Element> Build(
            IWorldElement owner,
            AvatarDefinition definition,
            AvatarLibrary library,
            SkeletalManagerComponent? manager = null,
            bool proceduralSkeleton = false,
            float proceduralWalkSpeed = 1.4f,
            float proceduralRunSpeed = 4.2f,
            float proceduralArmRestDownDegrees = 55f,
            float proceduralHipDrop = 0.06f,
            float proceduralWalkCycleTime = 1.0f,
            float proceduralRunCycleTime = 0.62f)
        {
            var built = new List<Element>();
            if (owner == null || definition == null || library == null) return built;

            manager ??= owner.GetComponent<SkeletalManagerComponent>()
                        ?? owner.Parent?.GetComponent<SkeletalManagerComponent>();

            var container = owner.FindChildByName(ContainerName) as Element;
            if (container == null)
            {
                container = new Element(ContainerName);
                // Rebuilt locally on every peer from the replicated definition:
                // never save it and never send it over the wire, or each peer's
                // build would replicate on top of everyone else's.
                container.AddComponent(new NonPersistentComponent());
                owner.AddChild(container);
            }

            // Points-only procedural rig: assigned locally on this peer
            // (the container never replicates) when no authored manager
            // exists. Parts below then follow bones instead of the
            // rig-less static layout.
            if (manager == null && proceduralSkeleton)
            {
                EnsureProxy(owner, HeadProxyName);
                EnsureProxy(owner, LeftHandProxyName);
                EnsureProxy(owner, RightHandProxyName);

                manager = CreateProceduralRig(container, definition.Proportions,
                    proceduralWalkSpeed, proceduralRunSpeed,
                    proceduralArmRestDownDegrees, proceduralHipDrop,
                    proceduralWalkCycleTime, proceduralRunCycleTime);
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

                    // A skinned hand brings its own 22-bone skeleton. The hand
                    // manager is presentation rebuilt locally on every peer, so
                    // it and its finger presenter must tick everywhere (the
                    // default Simulator scope leaves locally created rigs frozen
                    // on clients).
                    if (modelRoot?.GetComponent<SkeletalManagerComponent>() is { } handManager
                        && slot is AvatarSlot.HandLeft or AvatarSlot.HandRight)
                    {
                        handManager.SimulationScope = ComponentSimulationScope.Everywhere;
                        if (modelRoot.GetComponent<AvatarHandPoseComponent>() is null)
                        {
                            modelRoot.AddComponent(new AvatarHandPoseComponent
                            {
                                Side = slot == AvatarSlot.HandLeft ? HandSide.Left : HandSide.Right,
                            });
                        }
                    }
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
                    // A part's rotation is authored in bone space (the
                    // exporter's right-hand mirror is rotationZ 180 there).
                    // In the rig-less frame the slot layout above owns the
                    // orientation outright; applying the bone-space rotation
                    // on top put the right hand's fingers pointing up.
                    RotationDegrees = manager == null
                        ? default
                        : new System.Numerics.Vector3(part.RotationX, part.RotationY, part.RotationZ),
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

        /// <summary>
        /// Assigns (or refreshes) the points-only procedural rig on the
        /// parts container: a synthetic canonical skeleton driven by
        /// procedural locomotion. Runs locally on every peer - the
        /// container is non-persistent - and both components tick
        /// everywhere, because the gait pose is presentation generated
        /// from the avatar's replicated root motion; remote avatars must
        /// gait on peers that do not simulate them. The locomotion
        /// component is added first (manager preset) so measurement runs
        /// before the manager copies the pose in their shared tick.
        /// </summary>
        public static SkeletalManagerComponent CreateProceduralRig(
            IWorldElement container,
            AvatarProportions? proportions,
            float walkSpeed,
            float runSpeed,
            float armRestDownDegrees,
            float hipDrop,
            float walkCycleTime = 1.0f,
            float runCycleTime = 0.62f)
        {
            // Rebuilds (definition/proportion changes) reuse the rig
            // already on the container; only the skeleton is refreshed.
            if (container.GetComponent<SkeletalManagerComponent>() is { } existing)
            {
                existing.SetAsset(AvatarSkeleton.Create(proportions));
                return existing;
            }

            var manager = new SkeletalManagerComponent
            {
                SimulationScope = ComponentSimulationScope.Everywhere,
            };
            var locomotion = new SkeletalProceduralLocomotionComponent
            {
                Manager = manager,
                WalkSpeed = walkSpeed,
                RunSpeed = runSpeed,
                WalkCycleTime = walkCycleTime,
                RunCycleTime = runCycleTime,
                ArmRestDownDegrees = armRestDownDegrees,
                HipDrop = hipDrop,
                MaxReachFraction = 0.99f,
            };

            // Neck IK toward the tracked-head proxy only: arms are the
            // reach-limited arm IK's job, and the avatar root must not be
            // yawed or rescaled here (replication owns the root, the
            // skeleton is already sized). Pose stages run on every peer
            // through the manager, so all of it is Everywhere.
            //
            // The IK starts with NO target on purpose: the pose driver
            // assigns the proxy only while a head is actually tracked.
            // An untracked proxy sits at the avatar origin, and solving
            // toward it would fold the neck chain down to the feet.
            var neckIk = new SkeletalIKComponent
            {
                Manager = manager,
                HeadChain = "Spine,Chest,Neck,Head",
                LeftHandChain = null,
                RightHandChain = null,
                HeadTargetElement = null,
                HeadTargetName = "",
                FaceHeadYaw = false,
                AutoScaleToHead = false,
                MinimumTargetHeight = float.NegativeInfinity,
                SimulationScope = ComponentSimulationScope.Everywhere,
            };
            var armIk = new AvatarArmIkComponent
            {
                // Model space faces -Z: elbows bend down and back (+Z).
                LeftPole = new System.Numerics.Vector3(-0.3f, -1f, 0.25f),
                RightPole = new System.Numerics.Vector3(0.3f, -1f, 0.25f),
                SimulationScope = ComponentSimulationScope.Everywhere,
            };

            container.AddComponent(new AvatarPoseDriverComponent());
            container.AddComponent(locomotion);
            container.AddComponent(neckIk);
            container.AddComponent(armIk);
            container.AddComponent(manager);
            manager.SetAsset(AvatarSkeleton.Create(proportions));
            return manager;
        }

        /// <summary>
        /// Finds or creates a tracked-pose proxy element directly under
        /// the avatar element. Proxies are ordinary replicated elements
        /// (not in the non-persistent parts container): the owner writes
        /// tracked poses into them and the transforms replicate, so every
        /// peer solves IK against the same targets. Reused when a
        /// snapshot already brought one across.
        /// </summary>
        private static IWorldElement EnsureProxy(IWorldElement owner, string name)
        {
            if (owner.FindChildByName(name) is { } existing)
                return existing;

            var proxy = new Element(name) { Uid = Guid.NewGuid() };
            owner.AddChild(proxy);
            return proxy;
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
