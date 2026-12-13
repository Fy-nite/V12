using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace V12.Avatar
{
    /// <summary>Slots an avatar part can occupy. Mirrors the parts a body is
    /// assembled from: a head, an optional face plate, a body, two hands and
    /// shoes are the core set; the optional tail exists because end pieces are
    /// frequently missing on purpose.</summary>
    public enum AvatarSlot
    {
        Body,
        Head,
        Face,
        HandLeft,
        HandRight,

        /// <summary>Left shoe/foot.</summary>
        ShoeLeft,

        /// <summary>Right shoe/foot.</summary>
        ShoeRight,

        /// <summary>Shirt, jacket, coat: anchored to the chest.</summary>
        Top,

        /// <summary>Skirt, trousers, shorts: anchored to the hips.</summary>
        Bottom,

        /// <summary>Hat, ears, helmet: anchored to the head.</summary>
        Headwear,

        /// <summary>Any other accessory (tail, wings, backpack), anchored by
        /// the part's own anchor bone.</summary>
        Optional,
    }

    /// <summary>
    /// How a part responds to the avatar's proportion sliders.
    /// </summary>
    public enum AvatarFit
    {
        /// <summary>Scale with the bone chain it lives on (shoulder pads follow
        /// a longer arm, a body stretches with the spine).</summary>
        Stretch = 0,

        /// <summary>Keep the part's own size and anchor to the bone TIP, so a
        /// hand stays a hand however long the arms get. This is the default for
        /// hands and shoes.</summary>
        Detached = 1,

        /// <summary>Anchor to the bone's rest transform, never scale.</summary>
        Rigid = 2,
    }

    /// <summary>One selected part inside an avatar definition.</summary>
    public sealed class AvatarPartRef
    {
        public string Id { get; set; } = "";
        public AvatarFit Fit { get; set; } = AvatarFit.Stretch;

        /// <summary>Colour tint applied to the part's first material slots.</summary>
        public string Tint { get; set; } = "";

        /// <summary>Per-part scale multiplier on top of proportions.</summary>
        public float Scale { get; set; } = 1f;

        /// <summary>Blendshape weights by name; expressions arrive later but the
        /// definition already carries them so files survive the upgrade.</summary>
        public Dictionary<string, float> Blendshapes { get; set; } = new();
    }

    /// <summary>
    /// Per-avatar proportion overrides. These drive bone lengths (and therefore
    /// reach): a player with short arms has a shorter max reach in VR, and
    /// Detached parts re-anchor at the wrist instead of stretching.
    /// </summary>
    public sealed class AvatarProportions
    {
        public float Scale { get; set; } = 1f;
        public float SpineLength { get; set; } = 1f;
        public float ArmLength { get; set; } = 1f;
        public float LegLength { get; set; } = 1f;
        public float HandScale { get; set; } = 1f;
        public float HeadScale { get; set; } = 1f;

        public AvatarProportions Clone() => new()
        {
            Scale = Scale,
            SpineLength = SpineLength,
            ArmLength = ArmLength,
            LegLength = LegLength,
            HandScale = HandScale,
            HeadScale = HeadScale,
        };

        /// <summary>Clamp every slider into a sane range so a malformed file or a
        /// UI slip cannot produce a body with negative or absurd proportions.</summary>
        public AvatarProportions Sanitized()
        {
            return new AvatarProportions
            {
                Scale = Clamp(Scale, 0.2f, 5f),
                SpineLength = Clamp(SpineLength, 0.3f, 3f),
                ArmLength = Clamp(ArmLength, 0.3f, 3f),
                LegLength = Clamp(LegLength, 0.3f, 3f),
                HandScale = Clamp(HandScale, 0.2f, 3f),
                HeadScale = Clamp(HeadScale, 0.3f, 3f),
            };
        }

        private static float Clamp(float v, float min, float max)
            => float.IsNaN(v) ? 1f : Math.Clamp(v, min, max);
    }

    /// <summary>
    /// A complete avatar as data: which library it came from, which part fills
    /// each slot, and the proportions. This is what saves to a
    /// <c>.v12avatar</c> file, and it is the only thing replicated over the
    /// network - meshes are rebuilt locally from the shared library.
    /// </summary>
    public sealed class AvatarDefinition
    {
        /// <summary>Format version of the file/definition itself.</summary>
        public int Version { get; set; } = 1;

        /// <summary>Library id + version, e.g. <c>core-avatars@1</c>. A game must
        /// have a matching library to reproduce the avatar; mismatches fall back
        /// per slot instead of rendering a broken body.</summary>
        public string Library { get; set; } = "";

        /// <summary>Base rig/body id inside the library.</summary>
        public string Base { get; set; } = "";

        public AvatarProportions Proportions { get; set; } = new();

        public Dictionary<AvatarSlot, AvatarPartRef> Parts { get; set; } = new();

        public AvatarPartRef? Get(AvatarSlot slot)
            => Parts.TryGetValue(slot, out var part) ? part : null;

        public void Set(AvatarSlot slot, string partId, AvatarFit fit = AvatarFit.Stretch)
            => Parts[slot] = new AvatarPartRef { Id = partId, Fit = fit };

        public AvatarDefinition Clone()
        {
            var copy = new AvatarDefinition
            {
                Version = Version,
                Library = Library,
                Base = Base,
                Proportions = Proportions.Clone(),
            };

            foreach (var (slot, part) in Parts)
            {
                copy.Parts[slot] = new AvatarPartRef
                {
                    Id = part.Id,
                    Fit = part.Fit,
                    Tint = part.Tint,
                    Scale = part.Scale,
                    Blendshapes = new Dictionary<string, float>(part.Blendshapes),
                };
            }

            return copy;
        }

        private static readonly JsonSerializerOptions FileJson = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
        };

        public string ToJson() => JsonSerializer.Serialize(this, FileJson);

        public static AvatarDefinition? FromJson(string json)
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<AvatarDefinition>(json, FileJson);
                if (parsed == null) return null;
                parsed.Proportions = parsed.Proportions.Sanitized();
                parsed.Parts ??= new Dictionary<AvatarSlot, AvatarPartRef>();
                return parsed;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
