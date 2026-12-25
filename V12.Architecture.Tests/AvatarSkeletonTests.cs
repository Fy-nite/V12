using System;
using System.Numerics;
using V12.Avatar;
using V12.Components.Renderables;
using V12.Skeletal;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The synthetic points-only avatar skeleton: canonical binding, engine
/// frame derivation, and a gait solve that actually steps and swings.
/// </summary>
public sealed class AvatarSkeletonTests
{
    [Fact]
    public void Create_BindsAsForwardFacingBiped()
    {
        SkeletonAsset asset = AvatarSkeleton.Create();

        Assert.Equal(19, asset.BoneCount);
        Assert.True(HumanoidRig.TryCreate(asset, null, out HumanoidRig rig, out string? error), error);

        // Facing -Z like the player rig: toes define forward, ankles define left.
        Assert.True(Vector3.Dot(rig.Forward, -Vector3.UnitZ) > 0.99f, $"forward={rig.Forward}");
        Assert.True(Vector3.Dot(rig.Left, -Vector3.UnitX) > 0.99f, $"left={rig.Left}");
        Assert.True(rig.HasArms && rig.HasSpine && rig.HasChest);
        Assert.True(rig.LeftThighLength + rig.LeftShinLength > 0.5f);
        Assert.InRange(rig.GroundHeight, 0f, 0.05f);
    }

    [Fact]
    public void Create_ScalesWithProportions()
    {
        var asset = AvatarSkeleton.Create(new AvatarProportions { Scale = 2f });
        Assert.True(HumanoidRig.TryCreate(asset, null, out HumanoidRig rig, out string? error), error);

        Assert.True(rig.HipsRest.Y > 1.2f, $"hips y={rig.HipsRest.Y}");
        Assert.True(rig.LeftThighLength + rig.LeftShinLength > 1.0f);
    }

    [Fact]
    public void Gait_StepsFeetAndSwingsHandsDown()
    {
        SkeletonAsset asset = AvatarSkeleton.Create();
        Assert.True(HumanoidRig.TryCreate(asset, null, out HumanoidRig rig, out string? error), error);

        var locals = new Matrix4x4[asset.BoneCount];
        Array.Copy(rig.ReferenceLocals, locals, locals.Length);
        var gait = new ProceduralGait();
        var pose = new SkeletalPoseSolver();
        var settings = new GaitSettings
        {
            WalkSpeed = 2.0f,
            RunSpeed = 3.4f,
            ArmRestDownDegrees = 78f,
            ArmSwingDegrees = 30f,
            HipDrop = 0.09f,
            MaxReachFraction = 0.99f,
        };

        bool sawPlantedSplit = false;
        bool sawHandSwing = false;
        float stride = 0f;
        Vector3 leftHandAtPhaseA = default;
        Vector3 leftHandAtPhaseB = default;
        bool capturedA = false;

        for (int step = 0; step < 240; step++)
        {
            GaitResult result = gait.Solve(pose, locals, rig, settings, new GaitInput
            {
                DeltaTime = 1f / 60f,
                PlanarSpeed = 2.2f,
            });
            stride = result.Stride;
            if (result.LeftPlanted != result.RightPlanted)
                sawPlantedSplit = true;

            Vector3 leftHand = rig.ModelMatrix(locals, rig.Bone(SkeletalBoneRole.LeftHand)).Translation;
            Vector3 rightHand = rig.ModelMatrix(locals, rig.Bone(SkeletalBoneRole.RightHand)).Translation;

            // Arms rest down from the T-pose: wrists well below shoulders.
            Assert.True(leftHand.Y < 0.9f, $"left hand y={leftHand.Y:0.00} at step {step}");

            // Counter-swing: hands pass each other fore-aft.
            if (!capturedA && leftHand.Z < rightHand.Z - 0.05f)
            {
                leftHandAtPhaseA = leftHand;
                capturedA = true;
            }
            else if (capturedA && leftHand.Z > rightHand.Z + 0.05f)
            {
                leftHandAtPhaseB = leftHand;
                sawHandSwing = true;
                break;
            }
        }

        Assert.True(stride > 0.15f, $"stride={stride:F3}");
        Assert.True(sawPlantedSplit, "feet never alternated planted/swing");
        Assert.True(sawHandSwing,
            $"hands never counter-swung (A z={leftHandAtPhaseA.Z:0.00}, B z={leftHandAtPhaseB.Z:0.00})");
    }
}
