using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace V12.Avatar
{
    /// <summary>How a part is anchored to the avatar's rig.</summary>
    public enum AvatarAttach
    {
        /// <summary>Rigid part parented to a named bone (hands, shoes, hats).</summary>
        Bone = 0,

        /// <summary>Skinned to the body's shared skeleton (organic bodies).</summary>
        Skinned = 1,
    }

    /// <summary>One exportable part. The GLB lives beside the library manifest.</summary>
    public sealed class AvatarPart
    {
        public string Id { get; set; } = "";
        public AvatarSlot Slot { get; set; } = AvatarSlot.Optional;
        public AvatarAttach Attach { get; set; } = AvatarAttach.Bone;

        /// <summary>Asset URI or path relative to the library root.</summary>
        public string Model { get; set; } = "";

        /// <summary>Bone this part follows when <see cref="Attach"/> is Bone.
        /// Empty uses the slot's default bone.</summary>
        public string AnchorBone { get; set; } = "";

        /// <summary>Anchor at the bone's TIP (wrist/ankle end) instead of its
        /// origin. Required for Detached hands/shoes so they stay put when the
        /// arm length changes.</summary>
        public bool AnchorAtBoneTip { get; set; }

        /// <summary>Offset in bone space, metres.</summary>
        public float OffsetX { get; set; }
        public float OffsetY { get; set; }
        public float OffsetZ { get; set; }

        /// <summary>Rotation in degrees, XYZ, applied at the anchor.</summary>
        public float RotationX { get; set; }
        public float RotationY { get; set; }
        public float RotationZ { get; set; }

        /// <summary>Default scale for an unmodified part.</summary>
        public float Scale { get; set; } = 1f;

        /// <summary>Empty means any body; otherwise the body ids this part fits
        /// (e.g. a hand authored for one wrist thickness).</summary>
        public List<string> CompatibleBodies { get; set; } = new();

        /// <summary>Content hash used for library identity / join validation.</summary>
        public string Hash { get; set; } = "";
    }

    /// <summary>
    /// The part catalogue an avatar is assembled from. One manifest
    /// (<c>parts.json</c>) plus one GLB per part.
    /// </summary>
    public sealed class AvatarLibrary
    {
        public string Id { get; set; } = "";
        public int Version { get; set; } = 1;

        /// <summary>Canonical bone names this library is authored against. Kept
        /// in the manifest so a library authored for a different rig is rejected
        /// instead of silently producing a broken avatar.</summary>
        public List<string> Bones { get; set; } = new();

        public List<AvatarPart> Parts { get; set; } = new();

        [JsonIgnore]
        public string RootDirectory { get; private set; } = "";

        /// <summary>Identity string used on the wire and in definitions.</summary>
        public string LibraryId => string.IsNullOrEmpty(Id) ? "avatar" : $"{Id}@{Version}";

        private readonly Dictionary<string, AvatarPart> _byId = new(StringComparer.OrdinalIgnoreCase);

        private static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() },
        };

        public static AvatarLibrary Load(string manifestPath)
        {
            var library = JsonSerializer.Deserialize<AvatarLibrary>(
                File.ReadAllText(manifestPath), Json) ?? new AvatarLibrary();

            library.RootDirectory = Path.GetDirectoryName(Path.GetFullPath(manifestPath)) ?? "";
            library.RebuildIndex();
            return library;
        }

        public static AvatarLibrary Parse(string json, string rootDirectory = "")
        {
            var library = JsonSerializer.Deserialize<AvatarLibrary>(json, Json) ?? new AvatarLibrary();
            library.RootDirectory = rootDirectory;
            library.RebuildIndex();
            return library;
        }

        private void RebuildIndex()
        {
            _byId.Clear();
            foreach (var part in Parts)
            {
                if (string.IsNullOrWhiteSpace(part.Id)) continue;
                _byId[part.Id] = part;
            }
        }

        public AvatarPart? Find(string partId)
            => !string.IsNullOrWhiteSpace(partId) && _byId.TryGetValue(partId, out var part) ? part : null;

        /// <summary>The first part for a slot, used as the fallback when a
        /// definition references a part this library does not ship.</summary>
        public AvatarPart? FindDefaultFor(AvatarSlot slot)
        {
            foreach (var part in Parts)
                if (part.Slot == slot)
                    return part;
            return null;
        }

        /// <summary>Resolve a part's GLB to an asset URI usable by the importer.</summary>
        public string Resolve(AvatarPart part)
        {
            if (string.IsNullOrWhiteSpace(part.Model)) return "";
            if (part.Model.Contains("://", StringComparison.Ordinal)) return part.Model;

            string root = string.IsNullOrEmpty(RootDirectory) ? "" : RootDirectory;
            string full = string.IsNullOrEmpty(root)
                ? part.Model
                : Path.Combine(root, part.Model.Replace('/', Path.DirectorySeparatorChar));
            return full;
        }

        /// <summary>Stable identity of the catalogue + part hashes. A joining
        /// client compares this with the host so avatars never render as a
        /// mismatched assembly.</summary>
        public string LibraryHash()
        {
            var text = string.Join("|", Parts.ConvertAll(p => $"{p.Id}:{p.Slot}:{p.Hash}"));
            return $"{LibraryId}:{text.Length}:{text.GetHashCode():X8}";
        }
    }
}
