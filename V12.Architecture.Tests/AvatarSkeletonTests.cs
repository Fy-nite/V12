using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;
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

    [Fact]
    public void ImportedBodyParts_FaceForwardAfterManifestRotation()
    {
        // Blender-authored part geometry faces +Z; the skeleton faces -Z.
        // The manifest's bone-space rotationY 180 is what turns body parts
        // around in the bone path - without it shoes and the head face
        // backwards (toes/face toward +Z while the skeleton faces -Z).
        string samplesRoot = Path.Combine(RepoRoot(), "V12.Avatar", "Samples");
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(samplesRoot, "parts.json")));
        var rotationYById = new Dictionary<string, float>();
        foreach (var part in manifest.RootElement.GetProperty("parts").EnumerateArray())
        {
            string id = part.GetProperty("id").GetString() ?? "";
            rotationYById[id] = part.TryGetProperty("rotationY", out var r) ? r.GetSingle() : 0f;
        }

        foreach (string id in new[] { "shoe_block_01", "shoe_block_01_r" })
        {
            Assert.True(rotationYById.TryGetValue(id, out float rotY) && MathF.Abs(rotY - 180f) < 0.01f,
                $"{id}: expected manifest rotationY 180");
            float toeSign = ShoeToeSign(Path.Combine(samplesRoot, "parts", "shoes", id + ".glb"));
            Assert.True(toeSign > 0f, $"{id}: authored toe should point +Z before rotation, got {toeSign:F2}");
            Assert.True(toeSign * YawSign(rotY) < 0f, $"{id}: toe must face -Z after manifest rotation");
        }

        Assert.True(rotationYById.TryGetValue("head_cat_01", out float headRotY)
                    && MathF.Abs(headRotY - 180f) < 0.01f, "head_cat_01: expected manifest rotationY 180");
        float faceSign = HeadFaceSign(Path.Combine(samplesRoot, "parts", "head", "head_cat_01.glb"));
        Assert.True(faceSign > 0f, $"head_cat_01: authored face mass should sit +Z before rotation, got {faceSign:F2}");
        Assert.True(faceSign * YawSign(headRotY) < 0f, "head_cat_01: face must point -Z after manifest rotation");
    }

    private static float YawSign(float rotationYDegrees)
        => MathF.Sign(MathF.Cos(rotationYDegrees * MathF.PI / 180f));

    private static float ShoeToeSign(string path)
    {
        // Toe end of a block shoe is the low-profile end: split the flattened
        // points into Z thirds and report which side the lowest third sits on.
        double[] pts = ModelLoader.Load(path).Points;
        int n = pts.Length / 3;
        double minZ = double.MaxValue, maxZ = double.MinValue;
        for (int v = 0; v < n; v++)
        {
            minZ = Math.Min(minZ, pts[v * 3 + 2]);
            maxZ = Math.Max(maxZ, pts[v * 3 + 2]);
        }
        double center = (minZ + maxZ) * 0.5;
        int toeThird = -1;
        double toeMaxY = double.MaxValue;
        for (int s = 0; s < 3; s++)
        {
            double lo = minZ + (maxZ - minZ) * s / 3.0;
            double hi = minZ + (maxZ - minZ) * (s + 1) / 3.0;
            double maxY = double.MinValue;
            for (int v = 0; v < n; v++)
            {
                double z = pts[v * 3 + 2];
                if (z < lo || z > hi) continue;
                maxY = Math.Max(maxY, pts[v * 3 + 1]);
            }
            if (maxY < toeMaxY)
            {
                toeMaxY = maxY;
                toeThird = s;
            }
        }
        double toeCenter = minZ + (maxZ - minZ) * (toeThird + 0.5) / 3.0;
        return (float)(toeCenter - center);
    }

    private static float HeadFaceSign(string path)
    {
        double[] pts = ModelLoader.Load(path).Points;
        int n = pts.Length / 3;
        double sumZ = 0;
        for (int v = 0; v < n; v++)
            sumZ += pts[v * 3 + 2];
        return (float)(sumZ / Math.Max(1, n));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "V12-Monorepo.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Could not find the V12-Monorepo root.");
    }
}
