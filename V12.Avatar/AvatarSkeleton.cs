using System;
using System.Numerics;
using V12.Components.Renderables;

namespace V12.Avatar
{
    /// <summary>
    /// Builds a points-only humanoid skeleton for rig-less block avatars:
    /// named joints, no mesh, no clips. The joints are assigned to the
    /// avatar's parts through the normal bone attachment (each library
    /// part already declares its anchor bone), and
    /// <c>SkeletalProceduralLocomotionComponent</c> drives the points.
    ///
    /// Bone names and order are the canonical library set (the
    /// <c>bones</c> list in <c>parts.json</c>), which also matches the
    /// <c>SkeletalBoneRole</c> alias table, so role binding needs no
    /// mapping. The frame faces -Z like the engine player rig: left is
    /// -X, toes point -Z, and the arms rest out sideways (T-pose) for the
    /// gait to rotate down. Legs carry a slight knee bend so the pelvis
    /// solve has reach room at rest.
    /// </summary>
    public static class AvatarSkeleton
    {
        /// <summary>Canonical bone names, parents before children.</summary>
        public static readonly string[] BoneNames =
        {
            "Hips", "Spine", "Chest", "Neck", "Head",
            "LeftUpperArm", "LeftLowerArm", "LeftHand",
            "RightUpperArm", "RightLowerArm", "RightHand",
            "LeftUpperLeg", "LeftLowerLeg", "LeftFoot", "LeftToe",
            "RightUpperLeg", "RightLowerLeg", "RightFoot", "RightToe",
        };

        private static readonly int[] Parents =
        {
            -1, 0, 1, 2, 3,
            2, 5, 6,
            2, 8, 9,
            0, 11, 12, 13,
            0, 15, 16, 17,
        };

        /// <summary>
        /// A synthetic skeleton at the avatar's proportions. Vertical leg
        /// joints scale with LegLength, arm segments with ArmLength, and
        /// everything with Scale, mirroring how the rig-less slot layout
        /// moves its joints.
        /// </summary>
        public static SkeletonAsset Create(AvatarProportions? proportions = null)
        {
            var p = (proportions ?? new AvatarProportions()).Sanitized();
            float s = p.Scale;
            float l = p.LegLength;
            float a = p.ArmLength;

            // Rest-position points in model space (metres, facing -Z).
            // Legs are long relative to the torso on purpose: stride
            // length is reach-limited, and short straight legs would
            // force a frantic cadence at any walking speed.
            var points = new Vector3[BoneNames.Length];
            points[0] = new(0f, 0.72f * l * s, 0f);                              // Hips
            points[1] = new(0f, 0.89f * l * s, 0f);                              // Spine
            points[2] = new(0f, 1.03f * l * s, 0f);                              // Chest
            points[3] = new(0f, 1.14f * l * s, 0f);                              // Neck
            points[4] = new(0f, 1.26f * l * s, 0f);                              // Head
            // Arms: extended reach (0.38 + 0.34 = 0.72 m at ArmLength 1).
            // The earlier 0.54 m chain clamped VR hands short of where the
            // player's real hand was held.
            points[5] = new(-0.20f * s, 1.22f * l * s, 0f);                      // LeftUpperArm
            points[6] = new(-(0.20f + 0.38f * a) * s, 1.22f * l * s, 0f);        // LeftLowerArm
            points[7] = new(-(0.20f + 0.72f * a) * s, 1.22f * l * s, 0f);        // LeftHand
            points[8] = new(0.20f * s, 1.22f * l * s, 0f);                       // RightUpperArm
            points[9] = new((0.20f + 0.38f * a) * s, 1.22f * l * s, 0f);         // RightLowerArm
            points[10] = new((0.20f + 0.72f * a) * s, 1.22f * l * s, 0f);         // RightHand
            points[11] = new(-0.11f * s, 0.71f * l * s, 0f);                     // LeftUpperLeg
            points[12] = new(-0.13f * s, 0.38f * l * s, -0.07f * l * s);         // LeftLowerLeg
            points[13] = new(-0.15f * s, 0.07f * l * s, 0.01f * s);              // LeftFoot
            points[14] = new(-0.15f * s, 0.03f * l * s, -0.10f * s);             // LeftToe
            points[15] = new(0.11f * s, 0.71f * l * s, 0f);                      // RightUpperLeg
            points[16] = new(0.13f * s, 0.38f * l * s, -0.07f * l * s);          // RightLowerLeg
            points[17] = new(0.15f * s, 0.07f * l * s, 0.01f * s);               // RightFoot
            points[18] = new(0.15f * s, 0.03f * l * s, -0.10f * s);              // RightToe

            var locals = new Matrix4x4[points.Length];
            var inverseBinds = new Matrix4x4[points.Length];
            var boundsMin = new Vector3(float.MaxValue);
            var boundsMax = new Vector3(float.MinValue);

            for (int i = 0; i < points.Length; i++)
            {
                int parent = Parents[i];
                Vector3 local = points[i] - (parent >= 0 ? points[parent] : Vector3.Zero);
                locals[i] = Matrix4x4.CreateTranslation(local);

                // Parents precede children in BoneNames, so the model
                // matrix is a single multiply down the chain.
                Matrix4x4 model = ModelOf(i, locals);
                inverseBinds[i] = Matrix4x4.Invert(model, out var inv) ? inv : Matrix4x4.Identity;

                boundsMin = Vector3.Min(boundsMin, points[i]);
                boundsMax = Vector3.Max(boundsMax, points[i]);
            }

            // Head bone sits at the neck; give the bounds a head of room.
            boundsMax.Y = points[4].Y + 0.25f * s;

            return new SkeletonAsset
            {
                BoneNames = BoneNames,
                BoneParents = Parents,
                ReferenceLocals = locals,
                InverseBindPoses = inverseBinds,
                Clips = Array.Empty<SkeletalClipData>(),
                Parts = Array.Empty<SkeletalMeshPart>(),
                BoundsMin = boundsMin,
                BoundsMax = boundsMax,
                Warnings = Array.Empty<string>(),
            };

            // Model matrix of bone i from the locals built so far. Kept
            // local so the loop above stays a single pass; parents are
            // always already built when their children are reached.
            static Matrix4x4 ModelOf(int bone, Matrix4x4[] locals)
            {
                Matrix4x4 model = locals[bone];
                int parent = Parents[bone];
                while (parent >= 0)
                {
                    model *= locals[parent];
                    parent = Parents[parent];
                }
                return model;
            }
        }
    }
}
