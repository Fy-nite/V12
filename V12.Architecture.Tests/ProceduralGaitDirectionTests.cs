using System;
using System.Numerics;
using V12.Avatar;
using V12.Components.Renderables;
using V12.Skeletal;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Direction-aware gait: feet step along the direction actually
/// travelled (backward and sideways included), not always forward.
/// </summary>
public sealed class ProceduralGaitDirectionTests
{
    private static GaitSettings Settings() => new()
    {
        WalkSpeed = 2.0f,
        RunSpeed = 3.4f,
        ArmRestDownDegrees = 78f,
        ArmSwingDegrees = 30f,
        HipDrop = 0.09f,
        MaxReachFraction = 0.99f,
    };

    private static (HumanoidRig Rig, Matrix4x4[] Locals, ProceduralGait Gait, SkeletalPoseSolver Pose) Create()
    {
        SkeletonAsset asset = AvatarSkeleton.Create();
        Assert.True(HumanoidRig.TryCreate(asset, null, out HumanoidRig rig, out string? error), error);
        var locals = new Matrix4x4[asset.BoneCount];
        Array.Copy(rig.ReferenceLocals, locals, locals.Length);
        return (rig, locals, new ProceduralGait(), new SkeletalPoseSolver());
    }

    private static GaitResult[] Run(
        out HumanoidRig rig,
        Func<GaitInput> input)
    {
        (rig, var locals, var gait, var pose) = Create();
        var settings = Settings();
        var results = new GaitResult[240];
        for (int i = 0; i < results.Length; i++)
            results[i] = gait.Solve(pose, locals, rig, settings, input());
        return results;
    }

    [Fact]
    public void Backward_WalksBackward()
    {
        GaitResult[] results = Run(out HumanoidRig rig, () => new GaitInput
        {
            DeltaTime = 1f / 60f,
            PlanarSpeed = 2f,
            ForwardSpeed = -2f,
            LateralSpeed = 0f,
            HasMoveDirection = true,
        });

        Assert.Contains(results, r => r.Stride > 0.15f);
        Assert.Contains(results, r => r.LeftPlanted != r.RightPlanted);

        // Facing -Z: stepping backward puts planted targets at +Z of rest.
        float restZ = rig.LeftAnkleRest.Z;
        Assert.Contains(results, r => r.LeftAnkleTarget.Z > restZ + 0.08f);
        Assert.Contains(results, r => r.RightAnkleTarget.Z > rig.RightAnkleRest.Z + 0.08f);
    }

    [Fact]
    public void Lateral_SidestepsLeft()
    {
        GaitResult[] results = Run(out HumanoidRig rig, () => new GaitInput
        {
            DeltaTime = 1f / 60f,
            PlanarSpeed = 2f,
            ForwardSpeed = 0f,
            LateralSpeed = 2f,
            HasMoveDirection = true,
        });

        Assert.Contains(results, r => r.Stride > 0.15f);

        // Left is -X for this rig: both feet step toward -X in turn.
        Assert.Contains(results, r => r.LeftAnkleTarget.X < rig.LeftAnkleRest.X - 0.08f);
        Assert.Contains(results, r => r.RightAnkleTarget.X < rig.RightAnkleRest.X - 0.08f);
    }

    [Fact]
    public void WalkSpeed_CadenceStaysPlanted()
    {
        // The game's tuning shape: top rig speed is the gait's walk
        // speed, so duty never blends into run-float at normal speeds.
        (HumanoidRig rig, Matrix4x4[] locals, ProceduralGait gait, SkeletalPoseSolver pose) = Create();
        var settings = new GaitSettings
        {
            WalkSpeed = 3.2f,
            RunSpeed = 5.2f,
            WalkCycleTime = 0.7f,
            RunCycleTime = 0.7f,
            HipDrop = 0.12f,
            MaxReachFraction = 0.99f,
            ArmRestDownDegrees = 78f,
        };

        foreach (float speed in new[] { 1.6f, 3.2f })
        {
            var g = new ProceduralGait();
            float prevPhase = 0f;
            int wraps = 0;
            float stride = 0f, duty = 0f, maxPlantErr = 0f;
            Vector3 prevAnkle = default;
            bool prevPlanted = false;

            for (int step = 0; step < 600; step++)
            {
                GaitResult r = g.Solve(pose, locals, rig, settings, new GaitInput
                {
                    DeltaTime = 1f / 60f,
                    PlanarSpeed = speed,
                    ForwardSpeed = speed,
                    HasMoveDirection = true,
                });
                stride = r.Stride;
                duty = r.Duty;
                if (r.Phase < prevPhase) wraps++;
                prevPhase = r.Phase;

                // Steady stance: the planted ankle target must travel
                // backward through model space at body speed (forward -Z).
                if (step > 120 && r.LeftPlanted && prevPlanted)
                {
                    float backSpeed = (r.LeftAnkleTarget.Z - prevAnkle.Z) * 60f;
                    maxPlantErr = Math.Max(maxPlantErr, Math.Abs(backSpeed - speed));
                }
                prevAnkle = r.LeftAnkleTarget;
                prevPlanted = r.LeftPlanted;
            }

            float cadence = wraps / 10f;
            Assert.True(stride > 0.8f, $"speed {speed}: stride {stride:F2}");
            Assert.True(cadence <= 3.1f, $"speed {speed}: cadence {cadence:F2} cyc/s");
            Assert.True(duty >= 0.6f, $"speed {speed}: duty {duty:F2} (run-float at walk speed)");
            Assert.True(maxPlantErr < 0.35f, $"speed {speed}: planting error {maxPlantErr:F2} m/s");
        }
    }

    [Fact]
    public void ForwardWithDirection_StepsForward()
    {
        GaitResult[] results = Run(out HumanoidRig rig, () => new GaitInput
        {
            DeltaTime = 1f / 60f,
            PlanarSpeed = 2f,
            ForwardSpeed = 2f,
            LateralSpeed = 0f,
            HasMoveDirection = true,
        });

        Assert.Contains(results, r => r.LeftAnkleTarget.Z < rig.LeftAnkleRest.Z - 0.08f);
    }

    private static (HumanoidRig Rig, Matrix4x4[] Locals, ProceduralGait Gait, SkeletalPoseSolver Pose) CreateGait()
        => Create();

    private static Vector3 BonePos(HumanoidRig rig, Matrix4x4[] locals, SkeletalBoneRole role)
        => rig.ModelMatrix(locals, rig.Bone(role)).Translation;

    [Fact]
    public void Jump_TucksLegsThenLandingDips()
    {
        (HumanoidRig rig, Matrix4x4[] locals, ProceduralGait gait, SkeletalPoseSolver pose) = CreateGait();
        var settings = Settings();
        float restFootY = rig.LeftAnkleRest.Y;
        float restHipsY = rig.HipsRest.Y;

        // Airborne: vertical speed past the gait's air threshold.
        for (int i = 0; i < 60; i++)
        {
            gait.Solve(pose, locals, rig, settings, new GaitInput
            {
                DeltaTime = 1f / 60f,
                VerticalSpeed = 4f,
            });
        }

        Vector3 knee = BonePos(rig, locals, SkeletalBoneRole.LeftLowerLeg);
        Vector3 thigh = BonePos(rig, locals, SkeletalBoneRole.LeftUpperLeg);
        Vector3 foot = BonePos(rig, locals, SkeletalBoneRole.LeftFoot);
        Assert.True(foot.Y > restFootY + 0.04f, $"foot y={foot.Y:0.00} rest={restFootY:0.00}");
        Assert.True(knee.Z < thigh.Z - 0.05f, $"knee z={knee.Z:0.00} thigh z={thigh.Z:0.00}");

        // Touch down: pelvis dips under the reference height, then recovers.
        float minHipsY = float.MaxValue;
        for (int i = 0; i < 90; i++)
        {
            gait.Solve(pose, locals, rig, settings, new GaitInput
            {
                DeltaTime = 1f / 60f,
                VerticalSpeed = 0f,
            });
            float hipsY = BonePos(rig, locals, SkeletalBoneRole.Hips).Y;
            if (i < 30)
                minHipsY = Math.Min(minHipsY, hipsY);
        }

        Assert.True(minHipsY < restHipsY - 0.025f, $"min hips y={minHipsY:0.00} rest={restHipsY:0.00}");
        Vector3 settled = BonePos(rig, locals, SkeletalBoneRole.Hips);
        Assert.True(settled.Y > restHipsY - 0.03f, $"settled hips y={settled.Y:0.00}");
    }

    [Fact]
    public void Seated_BendsHipsAndKnees()
    {
        (HumanoidRig rig, Matrix4x4[] locals, ProceduralGait gait, SkeletalPoseSolver pose) = CreateGait();
        var settings = Settings();

        for (int i = 0; i < 10; i++)
        {
            gait.Solve(pose, locals, rig, settings, new GaitInput
            {
                DeltaTime = 1f / 60f,
                SeatedBlend = 1f,
            });
        }

        Vector3 thigh = BonePos(rig, locals, SkeletalBoneRole.LeftUpperLeg);
        Vector3 knee = BonePos(rig, locals, SkeletalBoneRole.LeftLowerLeg);
        Vector3 foot = BonePos(rig, locals, SkeletalBoneRole.LeftFoot);

        // Facing -Z: seated knees point forward, shins drop back down.
        Assert.True(knee.Z < thigh.Z - 0.15f, $"knee z={knee.Z:0.00} thigh z={thigh.Z:0.00}");
        Assert.True(foot.Y < knee.Y - 0.08f, $"foot y={foot.Y:0.00} knee y={knee.Y:0.00}");
        Assert.True(foot.Y > -0.05f, $"foot y={foot.Y:0.00} (through floor)");
    }

    [Fact]
    public void HeadPitch_TiltsFaceWithSign()
    {
        foreach (float pitch in new[] { 0.5f, -0.5f })
        {
            (HumanoidRig rig, Matrix4x4[] locals, ProceduralGait gait, SkeletalPoseSolver pose) = CreateGait();
            var settings = Settings();

            gait.Solve(pose, locals, rig, settings, new GaitInput
            {
                DeltaTime = 1f / 60f,
                HeadPitchRad = pitch,
            });

            Matrix4x4 neckModel = rig.ModelMatrix(locals, rig.Bone(SkeletalBoneRole.Neck));
            Assert.True(Matrix4x4.Decompose(neckModel, out _, out Quaternion rotation, out _));
            Vector3 faceNow = Vector3.Transform(rig.Forward, rotation);

            // Positive pitch looks up: the face direction gains +Y.
            if (pitch > 0f)
                Assert.True(faceNow.Y > 0.3f, $"face={faceNow}");
            else
                Assert.True(faceNow.Y < -0.3f, $"face={faceNow}");
        }
    }
}
