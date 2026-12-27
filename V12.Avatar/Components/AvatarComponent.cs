using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using V12.Avatar.Components;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces;
using V12.Core.Networking;
using V12.Core.Interfaces.Renderer;
using V12.Skeletal.Components;

namespace V12.Avatar.Components
{
    /// <summary>
    /// An authorable modular avatar. Holds a data definition (slot parts +
    /// proportion sliders) and assembles the visible parts from a shared
    /// <see cref="AvatarLibrary"/>.
    ///
    /// The definition is what saves and what replicates: meshes are always
    /// rebuilt locally from the library, so a custom avatar costs a few hundred
    /// bytes on the wire instead of a model upload.
    ///
    /// Attach it to the avatar anchor element (the one carrying, or parented
    /// under, the <see cref="SkeletalManagerComponent"/>).
    /// </summary>
    [ComponentEntry("AVATAR", "Avatar", SingleInstance = true, SortOrder = 10, Icon = "person")]
    public sealed class AvatarComponent : ComponentBase
    {
        public AvatarComponent()
        {
            // Every peer renders every avatar, rebuilding the parts from the
            // replicated definition; without this only the simulating peer
            // would assemble a body and the others would see none.
            SimulationScope = ComponentSimulationScope.Everywhere;
        }

        private static readonly Dictionary<string, AvatarLibrary> LibraryCache =
            new(StringComparer.OrdinalIgnoreCase);

        private AvatarDefinition? _definition;
        private bool _pendingBuild;
        private bool _builtOnce;

        public override string Name => "Avatar";
        public override string Description => "Modular, data-driven avatar";

        /// <summary>Asset path (or filesystem path) to the library's
        /// <c>parts.json</c>.</summary>
        public string LibraryManifest { get; set; } = "";

        /// <summary>The definition as JSON. Kept as a string so the component
        /// round-trips through WorldML without a custom serializer.</summary>
        public string DefinitionJson { get; set; } = "";

        /// <summary>Assemble once when the avatar first ticks.</summary>
        public bool AutoBuild { get; set; } = true;

        /// <summary>
        /// Assign a synthetic, points-only humanoid skeleton (see
        /// <see cref="AvatarSkeleton"/>) driven by procedural locomotion,
        /// when the avatar has no authored
        /// <see cref="SkeletalManagerComponent"/>. Parts then follow the
        /// skeleton's points through the bone attachment instead of the
        /// rig-less static layout. Proportions rebuild the skeleton.
        /// </summary>
        public bool ProceduralSkeleton { get; set; }

        /// <summary>Walk tuning for the assigned procedural skeleton, metres per second.</summary>
        public float ProceduralWalkSpeed { get; set; } = 1.4f;

        /// <summary>Run tuning for the assigned procedural skeleton, metres per second.</summary>
        public float ProceduralRunSpeed { get; set; } = 4.2f;

        /// <summary>Seconds per full gait cycle at walk speed. Lower cycle time quickens cadence at a given speed.</summary>
        public float ProceduralWalkCycleTime { get; set; } = 1.0f;

        /// <summary>Seconds per full gait cycle at run speed.</summary>
        public float ProceduralRunCycleTime { get; set; } = 0.62f;

        /// <summary>Degrees the arms rotate down from the skeleton's T-pose rest.</summary>
        public float ProceduralArmRestDownDegrees { get; set; } = 55f;

        /// <summary>Pelvis settle fraction of leg length while moving; buys the stride reach room.</summary>
        public float ProceduralHipDrop { get; set; } = 0.06f;

        /// <summary>
        /// Head pitch in degrees, positive looking up, replicated from the
        /// avatar's owner (the game writes its camera/view pitch here each
        /// frame). Consumed by the procedural gait's neck bone on every
        /// peer; zero keeps the head level with the torso.
        /// </summary>
        [Sync]
        public float HeadPitchDegrees;

        /// <summary>
        /// True while the owner's tracked head pose drives this avatar's
        /// head proxy (XR). The game writes it from its rig each frame;
        /// when set, neck IK aims the head at the proxy instead of the
        /// pitch value above. Replicated like the pitch.
        /// </summary>
        [Sync]
        public bool HeadTracked;

        /// <summary>
        /// True while the owner's tracked hand poses drive this avatar's
        /// hand proxies (XR). When set, reach-limited arm IK aims the
        /// hands at the proxies; when clear the gait swings the arms.
        /// Replicated like the pitch.
        /// </summary>
        [Sync]
        public bool HandsTracked;

        /// <summary>
        /// Packed canonical finger directions for the left hand (see
        /// <see cref="AvatarHandPose"/>). Written only by the simulating owner
        /// from the XR hand skeleton; null means use
        /// <see cref="LeftHandBasePose"/>. Replicated as 40 bytes with the rest
        /// of the avatar state.
        /// </summary>
        [Sync]
        public byte[]? LeftHandPose;

        /// <summary>Packed canonical finger directions for the right hand.</summary>
        [Sync]
        public byte[]? RightHandPose;

        /// <summary>
        /// Custom fallback finger base pose for the left hand when no tracked
        /// skeleton pose is present (Relaxed, Open, Fist, Point, Pinch or Grip).
        /// Replicated so the owner can switch base pose for all peers.
        /// </summary>
        [Sync]
        public AvatarHandBasePose LeftHandBasePose { get; set; } = AvatarHandBasePose.Relaxed;

        /// <summary>Custom fallback finger base pose for the right hand.</summary>
        [Sync]
        public AvatarHandBasePose RightHandBasePose { get; set; } = AvatarHandBasePose.Relaxed;

        /// <summary>The live definition. Falls back to a default built from the
        /// library when none was authored, so an avatar element is never empty.</summary>
        public AvatarDefinition Definition
        {
            get
            {
                if (_definition != null) return _definition;

                _definition = AvatarDefinition.FromJson(DefinitionJson) ?? new AvatarDefinition();
                return _definition;
            }
        }

        public AvatarLibrary? Library { get; private set; }

        /// <summary>Part elements built by the last assembly.</summary>
        public IReadOnlyList<Element> Parts => _parts;
        private readonly List<Element> _parts = new();

        public override void OnAttach(IWorldElement worldElement)
        {
            base.OnAttach(worldElement);
            EnsureLibrary();
        }

        public override void Update(float deltaTime)
        {
            if (_builtOnce || !AutoBuild) return;
            _builtOnce = true;
            RequestBuild();
        }

        /// <summary>Change one slot and rebuild. This is the call a part picker
        /// or an in-game editor uses.</summary>
        public void SetPart(AvatarSlot slot, string partId, AvatarFit? fit = null)
        {
            var def = Definition;
            def.Set(slot, partId, fit ?? AvatarAssembler.ResolveFit(slot, null));
            PersistAndRebuild();
        }

        public void SetProportions(AvatarProportions proportions)
        {
            Definition.Proportions = proportions.Sanitized();
            PersistAndRebuild();
        }

        /// <summary>Replace the whole definition (load a saved avatar).</summary>
        public void Apply(AvatarDefinition definition)
        {
            _definition = definition?.Clone() ?? new AvatarDefinition();
            PersistAndRebuild();
        }

        /// <summary>Serialise the current definition, e.g. to write a
        /// <c>.v12avatar</c> file.</summary>
        public string ExportDefinition() => Definition.ToJson();

        private void PersistAndRebuild()
        {
            DefinitionJson = Definition.ToJson();
            RequestBuild();
        }

        private void RequestBuild()
        {
            var owner = Owner;
            if (owner == null) return;

            EnsureLibrary();

            var world = GameRoot.Instance?.GetWorldForElement(owner);
            if (world != null)
                world.EnqueueAfterUpdate(Build);
            else
                Build();
        }

        private void Build()
        {
            var owner = Owner;
            if (owner == null) return;

            EnsureLibrary();
            if (Library == null)
            {
                GameRoot.Log?.Warning(
                    "[Avatar] No library at '{Manifest}' for {Owner}", LibraryManifest, owner.Name);
                return;
            }

            _definition ??= AvatarDefinition.FromJson(DefinitionJson) ?? DefaultFrom(Library);

            _parts.Clear();
            _parts.AddRange(AvatarAssembler.Build(owner, _definition, Library,
                owner.GetComponent<SkeletalManagerComponent>()
                ?? owner.Parent?.GetComponent<SkeletalManagerComponent>(),
                ProceduralSkeleton, ProceduralWalkSpeed, ProceduralRunSpeed,
                ProceduralArmRestDownDegrees, ProceduralHipDrop,
                ProceduralWalkCycleTime, ProceduralRunCycleTime));

            GameRoot.Log?.Information(
                "[Avatar] Assembled {Count} part(s) for {Owner} from {Library}",
                _parts.Count, owner.Name, Library.LibraryId);
        }

        private void EnsureLibrary()
        {
            if (Library != null || string.IsNullOrWhiteSpace(LibraryManifest)) return;

            if (LibraryCache.TryGetValue(LibraryManifest, out var cached))
            {
                Library = cached;
                return;
            }

            try
            {
                string path = Resolve(LibraryManifest);
                if (!File.Exists(path)) return;

                Library = AvatarLibrary.Load(path);
                LibraryCache[LibraryManifest] = Library;
            }
            catch (Exception ex)
            {
                GameRoot.Log?.Warning(ex, "[Avatar] Library '{Manifest}' failed to load", LibraryManifest);
            }
        }

        private static string Resolve(string manifest)
        {
            if (File.Exists(manifest)) return manifest;

            // "v12://..." resolves through the asset resolver like any asset.
            var resolver = GameRoot.Instance?.Registry.Get<IAssetResolver>();
            if (resolver != null && manifest.Contains("://", StringComparison.Ordinal))
            {
                try
                {
                    string resolved = resolver.Resolve(manifest);
                    if (!string.IsNullOrWhiteSpace(resolved)) return resolved;
                }
                catch
                {
                    // Unresolvable asset: fall through to the raw path.
                }
            }

            return manifest;
        }

        /// <summary>Default avatar: base body plus each slot's first part.</summary>
        public static AvatarDefinition DefaultFrom(AvatarLibrary library)
        {
            var def = new AvatarDefinition { Library = library.LibraryId };

            var body = library.FindDefaultFor(AvatarSlot.Body);
            if (body != null) def.Set(AvatarSlot.Body, body.Id, AvatarFit.Stretch);

            foreach (var slot in new[]
            {
                AvatarSlot.Head, AvatarSlot.Face, AvatarSlot.HandLeft,
                AvatarSlot.HandRight, AvatarSlot.ShoeLeft, AvatarSlot.ShoeRight,
                AvatarSlot.Top, AvatarSlot.Bottom, AvatarSlot.Headwear,
            })
            {
                var part = library.FindDefaultFor(slot);
                if (part != null)
                    def.Set(slot, part.Id, AvatarAssembler.ResolveFit(slot, null));
            }

            return def;
        }

        public override IWorldElement BuildUI() => new Element();
    }
}
