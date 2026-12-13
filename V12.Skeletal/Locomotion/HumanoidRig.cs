using System.Numerics;

namespace V12.Skeletal;

/// <summary>
/// A rig measured in its reference pose: which bone is which, how long each
/// limb is, where the feet sit and which way the body is oriented.
///
/// <para>
/// Everything procedural works in the skeleton's <b>model space</b>, the space
/// the bone locals compose into. That is not always Y-up: the importer folds a
/// model's axis conversion into the root element, so a glTF exported Y-up can
/// arrive here Z-up, with the element transform rotating it upright. The rig
/// therefore derives <see cref="Up"/>, <see cref="Left"/> and
/// <see cref="Forward"/> from the bones themselves instead of assuming axes.
/// </para>
/// </summary>
public sealed class HumanoidRig
{
    private const int RoleCount = (int)SkeletalBoneRole.RightToe + 1;

    private readonly int[] _roles = new int[RoleCount];

    private HumanoidRig(SkeletonAsset asset)
    {
        Array.Fill(_roles, -1);

        BoneParents = asset.BoneParents.ToArray();
        ReferenceLocals = asset.ReferenceLocals.ToArray();
        BoneNames = asset.BoneNames.ToArray();
    }

    /// <summary>Parent index per bone, or -1 for a root. Copied from the asset.</summary>
    public int[] BoneParents { get; }

    /// <summary>Reference (bind) parent-space transforms. Copied from the asset.</summary>
    public Matrix4x4[] ReferenceLocals { get; }

    /// <summary>Bone names in asset order, for logging.</summary>
    public string[] BoneNames { get; }

    /// <summary>Model-space up, derived from the hips-to-head axis.</summary>
    public Vector3 Up { get; private set; } = Vector3.UnitY;

    /// <summary>Horizontal unit vector from the hips toward the left foot.</summary>
    public Vector3 Left { get; private set; } = Vector3.UnitX;

    /// <summary>Horizontal unit vector the body walks toward.</summary>
    public Vector3 Forward { get; private set; } = Vector3.UnitZ;

    /// <summary>Up-coordinate of the plane the soles rest on in the reference pose.</summary>
    public float GroundHeight { get; private set; }

    public Vector3 HipsRest { get; private set; }

    public Vector3 LeftThighRest { get; private set; }
    public Vector3 LeftShinRest { get; private set; }
    public Vector3 LeftAnkleRest { get; private set; }
    public Vector3 RightThighRest { get; private set; }
    public Vector3 RightShinRest { get; private set; }
    public Vector3 RightAnkleRest { get; private set; }

    public Vector3 LeftShoulderRest { get; private set; }
    public Vector3 LeftElbowRest { get; private set; }
    public Vector3 RightShoulderRest { get; private set; }
    public Vector3 RightElbowRest { get; private set; }

    /// <summary>Unit direction the left upper arm rests along, perpendicular to up.</summary>
    public Vector3 LeftArmOut { get; private set; } = Vector3.UnitX;

    /// <summary>Unit direction the right upper arm rests along, perpendicular to up.</summary>
    public Vector3 RightArmOut { get; private set; } = -Vector3.UnitX;

    public float LeftThighLength { get; private set; }
    public float LeftShinLength { get; private set; }
    public float RightThighLength { get; private set; }
    public float RightShinLength { get; private set; }

    /// <summary>Ankle height above the ground plane in the reference pose.</summary>
    public float LeftAnkleLift { get; private set; }

    /// <inheritdoc cref="LeftAnkleLift"/>
    public float RightAnkleLift { get; private set; }

    /// <summary>Foot orientation the reference pose gives, used to keep soles flat.</summary>
    public Quaternion LeftFootBindRotation { get; private set; } = Quaternion.Identity;

    /// <inheritdoc cref="LeftFootBindRotation"/>
    public Quaternion RightFootBindRotation { get; private set; } = Quaternion.Identity;

    public int Bone(SkeletalBoneRole role) =>
        (uint)role < (uint)_roles.Length ? _roles[(int)role] : -1;

    public bool Has(SkeletalBoneRole role) => Bone(role) >= 0;

    public bool HasArms =>
        Has(SkeletalBoneRole.LeftUpperArm) && Has(SkeletalBoneRole.LeftLowerArm) &&
        Has(SkeletalBoneRole.RightUpperArm) && Has(SkeletalBoneRole.RightLowerArm);

    public bool HasSpine => Has(SkeletalBoneRole.Spine);

    public bool HasChest => Has(SkeletalBoneRole.Chest);

    /// <summary>
    /// Binds role names and measures the reference pose. Returns false when the
    /// asset is not a biped (a missing hips or a missing leg), with a message
    /// naming what could not be resolved.
    /// </summary>
    /// <param name="overrides">
    /// Optional explicit role-to-bone-name mapping. Anything not overridden is
    /// matched by the built-in alias table.
    /// </param>
    public static bool TryCreate(
        SkeletonAsset asset,
        IReadOnlyDictionary<SkeletalBoneRole, string>? overrides,
        out HumanoidRig rig,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(asset);

        var result = new HumanoidRig(asset);
        rig = result;
        error = null;

        if (asset.BoneCount == 0)
        {
            error = "The skeleton has no bones.";
            return false;
        }

        result.BindRoles(overrides);

        // A hips bone is nice to have; the parent of a thigh is an acceptable
        // stand-in, because that is the pivot the pelvis math needs anyway.
        if (!result.Has(SkeletalBoneRole.Hips) && result.Has(SkeletalBoneRole.LeftUpperLeg))
            result._roles[(int)SkeletalBoneRole.Hips] = result.BoneParents[result.Bone(SkeletalBoneRole.LeftUpperLeg)];

        var missing = new List<string>();
        if (!result.Has(SkeletalBoneRole.Hips))
            missing.Add("hips");
        if (!result.Has(SkeletalBoneRole.LeftUpperLeg))
            missing.Add("left upper leg");
        if (!result.Has(SkeletalBoneRole.LeftLowerLeg))
            missing.Add("left lower leg");
        if (!result.Has(SkeletalBoneRole.LeftFoot))
            missing.Add("left foot");
        if (!result.Has(SkeletalBoneRole.RightUpperLeg))
            missing.Add("right upper leg");
        if (!result.Has(SkeletalBoneRole.RightLowerLeg))
            missing.Add("right lower leg");
        if (!result.Has(SkeletalBoneRole.RightFoot))
            missing.Add("right foot");

        if (missing.Count > 0)
        {
            error = "Procedural locomotion needs a biped; could not bind: " + string.Join(", ", missing) + ".";
            return false;
        }

        result.Measure();
        return true;
    }

    /// <summary>Model-space matrix of one bone in a parent-space local array.</summary>
    public Matrix4x4 ModelMatrix(Matrix4x4[] boneLocals, int bone)
    {
        if (bone < 0 || bone >= boneLocals.Length)
            return Matrix4x4.Identity;

        Matrix4x4 model = boneLocals[bone];
        int parent = BoneParents[bone];
        int guard = 0;
        while (parent >= 0 && parent < boneLocals.Length && guard++ < boneLocals.Length)
        {
            model *= boneLocals[parent];
            parent = BoneParents[parent];
        }

        return model;
    }

    /// <summary>
    /// Overrides the ground plane (an up-coordinate). Use it when the element
    /// sits on a different floor than the bind pose assumes. Feet keep their
    /// reference height above the new plane.
    /// </summary>
    public void SetGroundHeight(float groundHeight)
    {
        if (!float.IsFinite(groundHeight))
            return;

        GroundHeight = groundHeight;
        LeftAnkleLift = MathF.Max(0f, Vector3.Dot(LeftAnkleRest, Up) - GroundHeight);
        RightAnkleLift = MathF.Max(0f, Vector3.Dot(RightAnkleRest, Up) - GroundHeight);
    }

    // ── Binding ─────────────────────────────────────────────────────────

    private static readonly (SkeletalBoneRole Role, string[] Tokens)[] RoleAliases =
    {
        (SkeletalBoneRole.Hips, new[]
        {
            "skeletontorsojoint1", "hips", "pelvis", "hip", "bip01pelvis",
        }),
        (SkeletalBoneRole.Spine, new[]
        {
            "skeletontorsojoint2", "spine", "spine1", "bip01spine",
        }),
        (SkeletalBoneRole.Chest, new[]
        {
            "torsojoint3", "chest", "upperchest", "spine2", "spine3", "torso",
        }),
        (SkeletalBoneRole.Neck, new[]
        {
            "skeletonneckjoint1", "neck", "neck1", "neck2",
        }),
        (SkeletalBoneRole.Head, new[]
        {
            "skeletonneckjoint2", "head", "head1", "skull",
        }),

        (SkeletalBoneRole.LeftUpperLeg, new[]
        {
            "legjointl1", "leftupleg", "leftupperleg", "leftthigh", "upperlegl",
            "uplegl", "thighl", "thigh_l", "upperleg_l", "lthigh",
        }),
        (SkeletalBoneRole.LeftLowerLeg, new[]
        {
            "legjointl2", "leftlowerleg", "leftshin", "leftcalf", "leftleg_l",
            "lowerlegl", "calfl", "shinl", "shin_l", "calf_l", "lshin", "lcalf",
            "leftleg",
        }),
        (SkeletalBoneRole.LeftFoot, new[]
        {
            "legjointl3", "leftfoot", "footl", "foot_l", "lfoot",
        }),
        (SkeletalBoneRole.LeftToe, new[]
        {
            "legjointl5", "legjointl4", "lefttoebase", "lefttoe", "toel", "toe_l", "ltoe",
        }),
        (SkeletalBoneRole.RightUpperLeg, new[]
        {
            "legjointr1", "rightupleg", "rightupperleg", "rightthigh", "upperlegr",
            "uplegr", "thighr", "thigh_r", "upperleg_r", "rthigh",
        }),
        (SkeletalBoneRole.RightLowerLeg, new[]
        {
            "legjointr2", "rightlowerleg", "rightshin", "rightcalf", "rightleg_r",
            "lowerlegr", "calfr", "shinr", "shin_r", "calf_r", "rshin", "rcalf",
            "rightleg",
        }),
        (SkeletalBoneRole.RightFoot, new[]
        {
            "legjointr3", "rightfoot", "footr", "foot_r", "rfoot",
        }),
        (SkeletalBoneRole.RightToe, new[]
        {
            "legjointr5", "legjointr4", "righttoebase", "righttoe", "toer", "toe_r", "rtoe",
        }),

        (SkeletalBoneRole.LeftUpperArm, new[]
        {
            "skeletonarmjointl4", "leftupperarm", "leftuparm", "leftarm",
            "upperarml", "upperarm_l", "lupperarm", "larm",
        }),
        (SkeletalBoneRole.LeftLowerArm, new[]
        {
            "skeletonarmjointl3", "leftforearm", "leftlowerarm", "forearml",
            "forearm_l", "lowerarml", "lowerarm_l", "lforearm",
        }),
        (SkeletalBoneRole.LeftHand, new[]
        {
            "skeletonarmjointl2", "lefthand", "handl", "hand_l", "lhand", "leftwrist",
        }),
        (SkeletalBoneRole.RightUpperArm, new[]
        {
            "skeletonarmjointr", "rightupperarm", "rightuparm", "rightarm",
            "upperarmr", "upperarm_r", "rupperarm", "rarm",
        }),
        (SkeletalBoneRole.RightLowerArm, new[]
        {
            "skeletonarmjointr2", "rightforearm", "rightlowerarm", "forearmr",
            "forearm_r", "lowerarmr", "lowerarm_r", "rforearm",
        }),
        (SkeletalBoneRole.RightHand, new[]
        {
            "skeletonarmjointr3", "righthand", "handr", "hand_r", "rhand", "rightwrist",
        }),
    };

    private void BindRoles(IReadOnlyDictionary<SkeletalBoneRole, string>? overrides)
    {
        if (overrides is not null)
        {
            foreach (var pair in overrides)
            {
                int bone = IndexOfBone(pair.Value);
                if (bone >= 0)
                    _roles[(int)pair.Key] = bone;
            }
        }

        var normalized = new string[BoneNames.Length];
        for (int i = 0; i < BoneNames.Length; i++)
            normalized[i] = Normalize(BoneNames[i]);

        var used = new HashSet<int>();
        for (int r = 0; r < _roles.Length; r++)
        {
            if (_roles[r] >= 0)
                used.Add(_roles[r]);
        }

        foreach (var (role, tokens) in RoleAliases)
        {
            if (_roles[(int)role] >= 0)
                continue;

            foreach (string token in tokens)
            {
                int found = -1;
                for (int bone = 0; bone < normalized.Length; bone++)
                {
                    if (used.Contains(bone))
                        continue;

                    string name = normalized[bone];
                    if (name.Length == 0)
                        continue;

                    if (name.Equals(token, StringComparison.Ordinal) ||
                        name.EndsWith(token, StringComparison.Ordinal))
                    {
                        found = bone;
                        break;
                    }
                }

                if (found < 0)
                    continue;

                _roles[(int)role] = found;
                used.Add(found);
                break;
            }
        }
    }

    private int IndexOfBone(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return -1;

        for (int i = 0; i < BoneNames.Length; i++)
        {
            if (string.Equals(BoneNames[i], name, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return -1;
    }

    private static string Normalize(string name)
    {
        Span<char> buffer = name.Length <= 128 ? stackalloc char[name.Length] : new char[name.Length];
        int length = 0;
        foreach (char c in name)
        {
            if (char.IsLetterOrDigit(c))
                buffer[length++] = char.ToLowerInvariant(c);
        }

        return new string(buffer[..length]);
    }

    // ── Measurement ─────────────────────────────────────────────────────

    private void Measure()
    {
        Matrix4x4[] model = SkeletalIk.ComposeModel(ReferenceLocals, BoneParents);

        HipsRest = model[Bone(SkeletalBoneRole.Hips)].Translation;

        LeftThighRest = model[Bone(SkeletalBoneRole.LeftUpperLeg)].Translation;
        LeftShinRest = model[Bone(SkeletalBoneRole.LeftLowerLeg)].Translation;
        LeftAnkleRest = model[Bone(SkeletalBoneRole.LeftFoot)].Translation;
        RightThighRest = model[Bone(SkeletalBoneRole.RightUpperLeg)].Translation;
        RightShinRest = model[Bone(SkeletalBoneRole.RightLowerLeg)].Translation;
        RightAnkleRest = model[Bone(SkeletalBoneRole.RightFoot)].Translation;

        LeftThighLength = Vector3.Distance(LeftThighRest, LeftShinRest);
        LeftShinLength = Vector3.Distance(LeftShinRest, LeftAnkleRest);
        RightThighLength = Vector3.Distance(RightThighRest, RightShinRest);
        RightShinLength = Vector3.Distance(RightShinRest, RightAnkleRest);

        // Up is the body axis. The head is the best signal; fall back to the
        // hips-to-feet line when a rig has no neck or head bone.
        Vector3 up = default;
        if (Has(SkeletalBoneRole.Head))
            up = model[Bone(SkeletalBoneRole.Head)].Translation - HipsRest;
        else if (Has(SkeletalBoneRole.Neck))
            up = model[Bone(SkeletalBoneRole.Neck)].Translation - HipsRest;

        if (up.LengthSquared() < 1e-8f)
            up = HipsRest - (LeftAnkleRest + RightAnkleRest) * 0.5f;
        if (up.LengthSquared() < 1e-8f)
            up = Vector3.UnitY;

        Up = Vector3.Normalize(up);

        // Left and forward both lie on the ground plane. Left comes from the
        // feet; forward from the toes when there are any.
        Vector3 lateral = Perpendicular(LeftAnkleRest - RightAnkleRest, Up);
        if (lateral.LengthSquared() < 1e-8f)
            lateral = Perpendicular(LeftAnkleRest - HipsRest, Up);
        if (lateral.LengthSquared() < 1e-8f)
            lateral = Perpendicular(Vector3.UnitX, Up);

        Left = Vector3.Normalize(lateral);

        Vector3 forward = default;
        if (Has(SkeletalBoneRole.LeftToe))
        {
            Vector3 toe = model[Bone(SkeletalBoneRole.LeftToe)].Translation;
            forward = Perpendicular(toe - LeftAnkleRest, Up);
        }

        if (forward.LengthSquared() < 1e-8f)
            forward = Vector3.Cross(Left, Up);

        if (forward.LengthSquared() < 1e-8f)
            forward = Vector3.Cross(Vector3.UnitZ, Up);

        Forward = Vector3.Normalize(forward);

        // Ground plane: the lowest foot or toe joint. Using bones instead of the
        // mesh AABB keeps this correct when the importer's bounds are computed in
        // a different pose than the bind pose.
        float ground = MathF.Min(
            Vector3.Dot(LeftAnkleRest, Up),
            Vector3.Dot(RightAnkleRest, Up));
        if (Has(SkeletalBoneRole.LeftToe))
            ground = MathF.Min(ground, Vector3.Dot(model[Bone(SkeletalBoneRole.LeftToe)].Translation, Up));
        if (Has(SkeletalBoneRole.RightToe))
            ground = MathF.Min(ground, Vector3.Dot(model[Bone(SkeletalBoneRole.RightToe)].Translation, Up));

        GroundHeight = ground;
        LeftAnkleLift = MathF.Max(0f, Vector3.Dot(LeftAnkleRest, Up) - GroundHeight);
        RightAnkleLift = MathF.Max(0f, Vector3.Dot(RightAnkleRest, Up) - GroundHeight);

        LeftFootBindRotation = DecomposeRotation(model[Bone(SkeletalBoneRole.LeftFoot)]);
        RightFootBindRotation = DecomposeRotation(model[Bone(SkeletalBoneRole.RightFoot)]);

        if (Has(SkeletalBoneRole.LeftUpperArm))
        {
            LeftShoulderRest = model[Bone(SkeletalBoneRole.LeftUpperArm)].Translation;
            if (Has(SkeletalBoneRole.LeftLowerArm))
                LeftElbowRest = model[Bone(SkeletalBoneRole.LeftLowerArm)].Translation;
            LeftArmOut = Direction(LeftElbowRest - LeftShoulderRest, Left);
        }

        if (Has(SkeletalBoneRole.RightUpperArm))
        {
            RightShoulderRest = model[Bone(SkeletalBoneRole.RightUpperArm)].Translation;
            if (Has(SkeletalBoneRole.RightLowerArm))
                RightElbowRest = model[Bone(SkeletalBoneRole.RightLowerArm)].Translation;
            RightArmOut = Direction(RightElbowRest - RightShoulderRest, -Left);
        }
    }

    private static Vector3 Perpendicular(Vector3 value, Vector3 up) =>
        value - up * Vector3.Dot(value, up);

    private Vector3 Direction(Vector3 value, Vector3 fallback)
    {
        Vector3 horizontal = Perpendicular(value, Up);
        return horizontal.LengthSquared() > 1e-8f
            ? Vector3.Normalize(horizontal)
            : fallback;
    }

    private static Quaternion DecomposeRotation(Matrix4x4 matrix) =>
        Matrix4x4.Decompose(matrix, out _, out Quaternion rotation, out _)
            ? rotation
            : Quaternion.Identity;
}
