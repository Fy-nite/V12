using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using V12.Components.Renderables;
using V12.Core;
using V12.Skeletal;
using V12.Skeletal.Components;
using V12.WorldML;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Procedural locomotion is pure engine-side math, so it is tested on a synthetic
/// biped with known bone lengths. No model, renderer or clip is involved: the
/// tests check the invariants a walk has to satisfy.
/// </summary>
public sealed class SkeletalGaitTests
{
    private const float ThighLength = 0.40f;
    private const float ShinLength = 0.40f;

    [Fact]
    public void RigBindsAndMeasuresABiped()
    {
        SkeletonAsset asset = BuildBiped();

        Assert.True(HumanoidRig.TryCreate(asset, null, out HumanoidRig rig, out string? error), error);

        Assert.Equal(0, rig.Bone(SkeletalBoneRole.Hips));
        Assert.Equal(11, rig.Bone(SkeletalBoneRole.LeftUpperLeg));
        Assert.Equal(13, rig.Bone(SkeletalBoneRole.LeftFoot));
        Assert.Equal(15, rig.Bone(SkeletalBoneRole.RightUpperLeg));
        Assert.True(rig.HasArms);
        Assert.True(rig.HasSpine);

        Assert.Equal(ThighLength, rig.LeftThighLength, 2);
        Assert.Equal(ShinLength, rig.LeftShinLength, 2);
        Assert.Equal(-0.04f, rig.GroundHeight, 3);
        Assert.Equal(0.06f, rig.LeftAnkleLift, 3);

        // The left foot is at +X, so the body faces +Z.
        Assert.Equal(1f, rig.Left.X, 3);
        Assert.Equal(1f, rig.Forward.Z, 3);
    }

    [Fact]
    public void RigAcceptsExplicitOverrides()
    {
        SkeletonAsset asset = BuildBipedWithOpaqueBoneNames();
        var overrides = new Dictionary<SkeletalBoneRole, string>
        {
            [SkeletalBoneRole.Hips] = "root_1",
            [SkeletalBoneRole.LeftUpperLeg] = "l_upper",
            [SkeletalBoneRole.LeftLowerLeg] = "l_lower",
            [SkeletalBoneRole.LeftFoot] = "l_end",
            [SkeletalBoneRole.RightUpperLeg] = "r_upper",
            [SkeletalBoneRole.RightLowerLeg] = "r_lower",
            [SkeletalBoneRole.RightFoot] = "r_end",
        };

        Assert.True(HumanoidRig.TryCreate(asset, overrides, out HumanoidRig rig, out string? error), error);
        Assert.Equal(11, rig.Bone(SkeletalBoneRole.LeftUpperLeg));
    }

    [Fact]
    public void RigRejectsANonBiped()
    {
        var asset = new SkeletonAsset
        {
            BoneNames = new[] { "root" },
            BoneParents = new[] { -1 },
            ReferenceLocals = new[] { Matrix4x4.Identity },
            InverseBindPoses = new[] { Matrix4x4.Identity },
            Clips = Array.Empty<SkeletalClipData>(),
            Parts = Array.Empty<SkeletalMeshPart>(),
            BoundsMin = Vector3.Zero,
            BoundsMax = new Vector3(0f, 1f, 0f),
            Warnings = Array.Empty<string>(),
        };

        Assert.False(HumanoidRig.TryCreate(asset, null, out _, out string? error));
        Assert.NotNull(error);
    }

    [Fact]
    public void PhaseAdvancesWithDistanceNotTime()
    {
        (HumanoidRig rig, Matrix4x4[] locals, ProceduralGait gait, SkeletalPoseSolver pose) = Create();
        var settings = new GaitSettings { WalkCycleTime = 1f, WalkSpeed = 1.4f };

        const float speed = 1.2f;
        const float dt = 1f / 60f;

        float first = Solve(gait, pose, locals, rig, settings, speed, dt).Phase;
        GaitResult result = Solve(gait, pose, locals, rig, settings, speed, dt);

        Assert.True(result.Stride > 0.01f, "the gait clamped the stride to zero");
        float expectedStep = speed * dt / result.Stride;
        Assert.InRange(result.Phase - first, expectedStep - 0.002f, expectedStep + 0.002f);
    }

    [Fact]
    public void StanceFootMovesBackwardAtBodySpeed()
    {
        (HumanoidRig rig, Matrix4x4[] locals, ProceduralGait gait, SkeletalPoseSolver pose) = Create();
        var settings = new GaitSettings { WalkSpeed = 1.2f, SpeedSmoothing = 1000f };
        int foot = rig.Bone(SkeletalBoneRole.LeftFoot);

        const float speed = 1.2f;
        const float dt = 1f / 60f;

        // Warm up so the smoothed speed has settled.
        for (int i = 0; i < 30; i++)
            Solve(gait, pose, locals, rig, settings, speed, dt);

        for (int i = 0; i < 60; i++)
        {
            GaitResult before = Solve(gait, pose, locals, rig, settings, speed, dt);
            if (!before.LeftPlanted)
                continue;

            Vector3 a = rig.ModelMatrix(locals, foot).Translation;
            GaitResult after = Solve(gait, pose, locals, rig, settings, speed, dt);
            if (!after.LeftPlanted)
                continue;

            Vector3 b = rig.ModelMatrix(locals, foot).Translation;

            // The element moves forward; the planted foot stays put in the world.
            // In model space that reads as the foot sliding backward at body speed.
            float moved = a.Z - b.Z;
            Assert.InRange(moved, speed * dt - 0.01f, speed * dt + 0.01f);
            return;
        }

        Assert.Fail("no consecutive planted frames were observed");
    }

    [Fact]
    public void FeetStayWithinLegReachForAWholeCycle()
    {
        (HumanoidRig rig, Matrix4x4[] locals, ProceduralGait gait, SkeletalPoseSolver pose) = Create();
        var settings = new GaitSettings { WalkSpeed = 1.4f, SpeedSmoothing = 1000f };

        float reach = (ThighLength + ShinLength) * 1.01f;

        for (int i = 0; i < 240; i++)
        {
            Solve(gait, pose, locals, rig, settings, 1.4f, 1f / 60f);
            AssertLegReach(rig, locals, SkeletalBoneRole.LeftUpperLeg, SkeletalBoneRole.LeftFoot, reach);
            AssertLegReach(rig, locals, SkeletalBoneRole.RightUpperLeg, SkeletalBoneRole.RightFoot, reach);
        }
    }

    [Fact]
    public void SwingFootLiftsAndReturnsToTheGround()
    {
        (HumanoidRig rig, Matrix4x4[] locals, ProceduralGait gait, SkeletalPoseSolver pose) = Create();
        var settings = new GaitSettings { WalkSpeed = 1.4f, SpeedSmoothing = 1000f, StepHeight = 0.2f };

        int foot = rig.Bone(SkeletalBoneRole.LeftFoot);
        float groundAnkle = rig.GroundHeight + rig.LeftAnkleLift;

        float lowest = float.MaxValue;
        float highest = float.MinValue;

        for (int i = 0; i < 240; i++)
        {
            GaitResult result = Solve(gait, pose, locals, rig, settings, 1.4f, 1f / 60f);
            float y = rig.ModelMatrix(locals, foot).Translation.Y;

            if (result.LeftPlanted)
                lowest = MathF.Min(lowest, MathF.Abs(y - groundAnkle));
            else
                highest = MathF.Max(highest, y - groundAnkle);
        }

        Assert.True(lowest < 0.02f, $"planted foot sat {lowest:F3} m off the ground");
        Assert.True(highest > 0.05f, $"swing foot only lifted {highest:F3} m");
    }

    [Fact]
    public void StoppingReturnsBothFeetToTheRestStance()
    {
        (HumanoidRig rig, Matrix4x4[] locals, ProceduralGait gait, SkeletalPoseSolver pose) = Create();
        var settings = new GaitSettings { WalkSpeed = 1.4f, SpeedSmoothing = 14f };

        for (int i = 0; i < 60; i++)
            Solve(gait, pose, locals, rig, settings, 1.4f, 1f / 60f);

        for (int i = 0; i < 180; i++)
            Solve(gait, pose, locals, rig, settings, 0f, 1f / 60f);

        foreach (SkeletalBoneRole role in new[] { SkeletalBoneRole.LeftFoot, SkeletalBoneRole.RightFoot })
        {
            Vector3 ankle = rig.ModelMatrix(locals, rig.Bone(role)).Translation;
            Vector3 rest = role == SkeletalBoneRole.LeftFoot ? rig.LeftAnkleRest : rig.RightAnkleRest;

            Assert.InRange(MathF.Abs(ankle.X - rest.X), 0f, 0.01f);
            Assert.InRange(MathF.Abs(ankle.Z - rest.Z), 0f, 0.01f);
            Assert.InRange(MathF.Abs(ankle.Y - (rig.GroundHeight + rig.LeftAnkleLift)), 0f, 0.01f);
        }
    }

    [Fact]
    public void RunProducesAFlightPhase()
    {
        (HumanoidRig rig, Matrix4x4[] locals, ProceduralGait gait, SkeletalPoseSolver pose) = Create();
        var settings = new GaitSettings { RunSpeed = 4.2f, SpeedSmoothing = 1000f };

        bool flight = false;
        for (int i = 0; i < 240; i++)
        {
            GaitResult result = Solve(gait, pose, locals, rig, settings, 4.2f, 1f / 60f);
            Assert.True(result.Duty < 0.5f, $"run duty was {result.Duty:F2}");
            if (!result.LeftPlanted && !result.RightPlanted)
                flight = true;
        }

        Assert.True(flight, "a run with duty below 0.5 should have at least one flight frame");
    }

    [Fact]
    public void SolesStayFlatThroughTheCycle()
    {
        (HumanoidRig rig, Matrix4x4[] locals, ProceduralGait gait, SkeletalPoseSolver pose) = Create();
        var settings = new GaitSettings { WalkSpeed = 1.4f, SpeedSmoothing = 1000f };

        for (int i = 0; i < 120; i++)
        {
            Solve(gait, pose, locals, rig, settings, 1.4f, 1f / 60f);

            foreach (SkeletalBoneRole role in new[] { SkeletalBoneRole.LeftFoot, SkeletalBoneRole.RightFoot })
            {
                Matrix4x4 model = rig.ModelMatrix(locals, rig.Bone(role));
                Assert.True(Matrix4x4.Decompose(model, out _, out Quaternion rotation, out _));

                Quaternion bind = role == SkeletalBoneRole.LeftFoot
                    ? rig.LeftFootBindRotation
                    : rig.RightFootBindRotation;

                Assert.True(MathF.Abs(Quaternion.Dot(rotation, bind)) > 0.999f,
                    $"foot {role} tilted away from its bind orientation");
            }
        }
    }

    [Fact]
    public void PoseContainsNoNaN()
    {
        (HumanoidRig rig, Matrix4x4[] locals, ProceduralGait gait, SkeletalPoseSolver pose) = Create();
        var settings = new GaitSettings();

        for (int i = 0; i < 200; i++)
        {
            float speed = i < 100 ? 0f : 4.5f;
            Solve(gait, pose, locals, rig, settings, speed, 1f / 60f);
        }

        foreach (Matrix4x4 matrix in locals)
        {
            Assert.False(float.IsNaN(matrix.M11));
            Assert.False(float.IsNaN(matrix.M41));
            Assert.False(float.IsNaN(matrix.M42));
            Assert.False(float.IsNaN(matrix.M43));
        }
    }

    [Fact]
    public void CesiumManBindsWhenTheSampleAssetIsPresent()
    {
        string? path = FindRepositoryFile(
            Path.Combine("V12-Samples", "SkinnedCharacter", "Assets", "CesiumMan.glb"));

        if (path is null)
            return;

        SkeletonAsset? asset = ModelLoader.Load(path).Skeleton;
        if (asset is null)
            return;

        Assert.True(HumanoidRig.TryCreate(asset, null, out HumanoidRig rig, out string? error), error);

        // The importer folds the axis conversion into the root element, so this
        // rig is Z-up in model space. The rig must discover that, not assume Y.
        Assert.InRange(Vector3.Dot(rig.Up, Vector3.UnitZ), 0.95f, 1.01f);
        Assert.InRange(Vector3.Dot(rig.Forward, Vector3.UnitY), -1.01f, -0.9f);
        Assert.True(rig.HasArms);
        Assert.True(rig.HasSpine);
        Assert.InRange(rig.LeftThighLength, 0.2f, 0.35f);
        Assert.InRange(rig.LeftShinLength, 0.2f, 0.35f);
        Assert.InRange(rig.GroundHeight, 0f, 0.08f);
        Assert.InRange(rig.LeftAnkleLift, 0.03f, 0.12f);
    }

    [Fact]
    public void CesiumManWalksWithoutLeavingTheFloor()
    {
        string? path = FindRepositoryFile(
            Path.Combine("V12-Samples", "SkinnedCharacter", "Assets", "CesiumMan.glb"));

        if (path is null)
            return;

        SkeletonAsset? asset = ModelLoader.Load(path).Skeleton;
        if (asset is null || !HumanoidRig.TryCreate(asset, null, out HumanoidRig rig, out _))
            return;

        var locals = new Matrix4x4[asset.BoneCount];
        Array.Copy(rig.ReferenceLocals, locals, locals.Length);

        var gait = new ProceduralGait();
        var pose = new SkeletalPoseSolver();
        var settings = new GaitSettings { WalkSpeed = 1.2f, SpeedSmoothing = 1000f };

        float ankleHeight = rig.LeftAnkleLift;
        float stepHeight = settings.StepHeight *
            MathF.Min(rig.LeftThighLength + rig.LeftShinLength, rig.RightThighLength + rig.RightShinLength);

        float lowest = float.MaxValue;
        float highest = float.MinValue;

        for (int i = 0; i < 180; i++)
        {
            GaitResult result = gait.Solve(pose, locals, rig, settings, new GaitInput
            {
                DeltaTime = 1f / 60f,
                PlanarSpeed = 1.2f,
            });

            foreach (SkeletalBoneRole role in new[] { SkeletalBoneRole.LeftFoot, SkeletalBoneRole.RightFoot })
            {
                Vector3 ankle = rig.ModelMatrix(locals, rig.Bone(role)).Translation;
                float height = Vector3.Dot(ankle, rig.Up) - rig.GroundHeight;
                lowest = MathF.Min(lowest, height);
                highest = MathF.Max(highest, height);

                Vector3 target = role == SkeletalBoneRole.LeftFoot
                    ? result.LeftAnkleTarget
                    : result.RightAnkleTarget;
                float error = Vector3.Distance(ankle, target);
                Assert.True(error < 0.02f,
                    $"foot {role} ended {error:F3} m from its target; the stride clamp should keep it reachable");
            }

            AssertLegReach(rig, locals, SkeletalBoneRole.LeftUpperLeg, SkeletalBoneRole.LeftFoot,
                (rig.LeftThighLength + rig.LeftShinLength) * 1.01f);
            AssertLegReach(rig, locals, SkeletalBoneRole.RightUpperLeg, SkeletalBoneRole.RightFoot,
                (rig.RightThighLength + rig.RightShinLength) * 1.01f);
        }

        Assert.InRange(lowest, ankleHeight - 0.03f, ankleHeight + 0.03f);
        Assert.True(highest > ankleHeight + stepHeight * 0.4f,
            $"swing only reached {highest:F3} m above the ground");
    }

    [Fact]
    public void LocomotionComponentIsAuthorableFromWorldML()
    {
        _ = new GameRoot();
        _ = typeof(SkeletalProceduralLocomotionComponent).Assembly;

        const string xml = """
            <World name="Gait">
              <Element name="Character">
                <Component type="SkeletalProceduralLocomotionComponent"
                           WalkSpeed="1.6"
                           RunSpeed="3.6"
                           StepHeight="0.2"
                           RigOverrides="LeftUpperLeg=l_upper;LeftLowerLeg=l_lower"
                           GroundProbeDistance="1.5" />
              </Element>
            </World>
            """;

        var root = new WorldMLParser().Parse(xml);
        var character = root.FindChildByName("Character");
        Assert.NotNull(character);

        var locomotion = character!.GetComponent<SkeletalProceduralLocomotionComponent>();
        Assert.NotNull(locomotion);
        Assert.Equal(1.6f, locomotion!.WalkSpeed, 3);
        Assert.Equal(3.6f, locomotion.RunSpeed, 3);
        Assert.Equal(0.2f, locomotion.StepHeight, 3);
        Assert.Equal("LeftUpperLeg=l_upper;LeftLowerLeg=l_lower", locomotion.RigOverrides);
        Assert.Equal(1.5f, locomotion.GroundProbeDistance, 3);
    }

    [Fact]
    public void IdleArmsHangBelowTheShoulders()
    {
        string? path = FindRepositoryFile(
            Path.Combine("V12-Samples", "SkinnedCharacter", "Assets", "CesiumMan.glb"));

        if (path is null)
            return;

        SkeletonAsset? asset = ModelLoader.Load(path).Skeleton;
        if (asset is null || !HumanoidRig.TryCreate(asset, null, out HumanoidRig rig, out _))
            return;

        if (!rig.HasArms)
            return;

        var locals = new Matrix4x4[asset.BoneCount];
        Array.Copy(rig.ReferenceLocals, locals, locals.Length);

        var gait = new ProceduralGait();
        var pose = new SkeletalPoseSolver();
        var settings = new GaitSettings { ArmRestDownDegrees = 58f };

        for (int i = 0; i < 60; i++)
            gait.Solve(pose, locals, rig, settings, GaitInput.Stationary(1f / 60f));

        float ShoulderHeight(SkeletalBoneRole role) =>
            Vector3.Dot(rig.ModelMatrix(locals, rig.Bone(role)).Translation, rig.Up);

        float shoulder = (ShoulderHeight(SkeletalBoneRole.LeftUpperArm) +
                          ShoulderHeight(SkeletalBoneRole.RightUpperArm)) * 0.5f;
        float hand = (ShoulderHeight(SkeletalBoneRole.LeftHand) +
                      ShoulderHeight(SkeletalBoneRole.RightHand)) * 0.5f;

        Assert.True(hand < shoulder - 0.1f,
            $"idle hands sat at {hand:F2} against shoulders at {shoulder:F2}; the arms never came down");
    }

    [Fact]
    public void RotatingABoneMovesItsSubtreeOnly()
    {        (HumanoidRig rig, Matrix4x4[] locals, _, SkeletalPoseSolver pose) = Create();

        pose.Compose(locals, rig.BoneParents);
        Vector3 headBefore = pose.BoneModelMatrix(rig.Bone(SkeletalBoneRole.Head)).Translation;
        Vector3 footBefore = pose.BoneModelMatrix(rig.Bone(SkeletalBoneRole.LeftFoot)).Translation;

        Assert.True(pose.RotateBone(
            rig.Bone(SkeletalBoneRole.Spine),
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.2f)));
        pose.WriteLocals();

        Vector3 headAfter = rig.ModelMatrix(locals, rig.Bone(SkeletalBoneRole.Head)).Translation;
        Vector3 footAfter = rig.ModelMatrix(locals, rig.Bone(SkeletalBoneRole.LeftFoot)).Translation;

        Assert.True(Vector3.Distance(headBefore, headAfter) > 0.01f);
        Assert.True(Vector3.Distance(footBefore, footAfter) < 1e-4f);
    }

    // ── Helpers ─────────────────────────────────────────────────────────

    private static (HumanoidRig Rig, Matrix4x4[] Locals, ProceduralGait Gait, SkeletalPoseSolver Pose) Create()
    {
        SkeletonAsset asset = BuildBiped();
        Assert.True(HumanoidRig.TryCreate(asset, null, out HumanoidRig rig, out string? error), error);

        var locals = new Matrix4x4[asset.BoneCount];
        Array.Copy(rig.ReferenceLocals, locals, locals.Length);

        return (rig, locals, new ProceduralGait(), new SkeletalPoseSolver());
    }

    private static GaitResult Solve(
        ProceduralGait gait,
        SkeletalPoseSolver pose,
        Matrix4x4[] locals,
        HumanoidRig rig,
        GaitSettings settings,
        float speed,
        float dt) =>
        gait.Solve(pose, locals, rig, settings, new GaitInput
        {
            DeltaTime = dt,
            PlanarSpeed = speed,
        });

    private static void AssertLegReach(
        HumanoidRig rig,
        Matrix4x4[] locals,
        SkeletalBoneRole thigh,
        SkeletalBoneRole foot,
        float reach)
    {
        Vector3 hip = rig.ModelMatrix(locals, rig.Bone(thigh)).Translation;
        Vector3 ankle = rig.ModelMatrix(locals, rig.Bone(foot)).Translation;
        float distance = Vector3.Distance(hip, ankle);

        Assert.True(distance <= reach, $"leg overextended to {distance:F3} m (limit {reach:F3})");
    }

    /// <summary>
    /// Hips, spine, neck, arms and both legs. Every local is a translation so the
    /// reference pose is a straight standing figure; lengths are exact.
    /// </summary>
    private static SkeletonAsset BuildBiped()
    {
        var names = new[]
        {
            "Hips", "Spine", "Chest", "Neck", "Head",
            "LeftUpperArm", "LeftLowerArm", "LeftHand",
            "RightUpperArm", "RightLowerArm", "RightHand",
            "LeftUpperLeg", "LeftLowerLeg", "LeftFoot", "LeftToe",
            "RightUpperLeg", "RightLowerLeg", "RightFoot", "RightToe",
        };

        var parents = new[]
        {
            -1, 0, 1, 2, 3,
            2, 5, 6,
            2, 8, 9,
            0, 11, 12, 13,
            0, 15, 16, 17,
        };

        var locals = new[]
        {
            Translation(0f, 0.90f, 0f),      // Hips
            Translation(0f, 0.18f, 0f),      // Spine
            Translation(0f, 0.18f, 0f),      // Chest
            Translation(0f, 0.10f, 0f),      // Neck
            Translation(0f, 0.10f, 0f),      // Head
            Translation(0.16f, 0.10f, 0f),   // LeftUpperArm
            Translation(0.24f, -0.24f, 0f),  // LeftLowerArm
            Translation(0.24f, 0f, 0f),      // LeftHand
            Translation(-0.16f, 0.10f, 0f),  // RightUpperArm
            Translation(-0.24f, -0.24f, 0f), // RightLowerArm
            Translation(-0.24f, 0f, 0f),     // RightHand
            Translation(0.10f, -0.08f, 0f),  // LeftUpperLeg
            Translation(0f, -ThighLength, 0f),
            Translation(0f, -ShinLength, 0f),
            Translation(0f, -0.06f, 0.12f),  // LeftToe
            Translation(-0.10f, -0.08f, 0f), // RightUpperLeg
            Translation(0f, -ThighLength, 0f),
            Translation(0f, -ShinLength, 0f),
            Translation(0f, -0.06f, 0.12f),  // RightToe
        };

        return new SkeletonAsset
        {
            BoneNames = names,
            BoneParents = parents,
            ReferenceLocals = locals,
            InverseBindPoses = locals,
            Clips = Array.Empty<SkeletalClipData>(),
            Parts = Array.Empty<SkeletalMeshPart>(),
            BoundsMin = new Vector3(-0.7f, -0.04f, -0.3f),
            BoundsMax = new Vector3(0.7f, 1.5f, 0.3f),
            Warnings = Array.Empty<string>(),
        };
    }

    private static SkeletonAsset BuildBipedWithOpaqueBoneNames()
    {
        SkeletonAsset source = BuildBiped();
        var renamed = new List<string>(source.BoneNames);
        renamed[0] = "root_1";
        renamed[11] = "l_upper";
        renamed[12] = "l_lower";
        renamed[13] = "l_end";
        renamed[15] = "r_upper";
        renamed[16] = "r_lower";
        renamed[17] = "r_end";

        return new SkeletonAsset
        {
            BoneNames = renamed,
            BoneParents = source.BoneParents,
            ReferenceLocals = source.ReferenceLocals,
            InverseBindPoses = source.InverseBindPoses,
            Clips = source.Clips,
            Parts = source.Parts,
            BoundsMin = source.BoundsMin,
            BoundsMax = source.BoundsMax,
            Warnings = source.Warnings,
        };
    }

    private static Matrix4x4 Translation(float x, float y, float z) =>
        Matrix4x4.CreateTranslation(x, y, z);

    /// <summary>
    /// Finds a committed file by walking up from the test binaries. Returns null
    /// when the test is running outside a full checkout, so the suite stays green
    /// without the sample assets.
    /// </summary>
    private static string? FindRepositoryFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (int depth = 0; depth < 8 && directory is not null; depth++, directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }
}
