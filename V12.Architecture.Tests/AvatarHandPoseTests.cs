using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using V12.Avatar;
using V12.Avatar.Components;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using V12.Core.Interfaces.Renderer;
using V12.Skeletal;
using V12.Skeletal.Components;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Rigged low-poly hand pose capture/retargeting: canonical palm-frame
/// directions from OpenXR joints (including left-hand mirroring and tracking
/// space rotation), packed pose round-trip, base-pose fallbacks, and the hand
/// pose stage driving the imported 22-bone skinned hand on every frame.
/// </summary>
public sealed class AvatarHandPoseTests
{
    private static readonly string RightHandPath =
        Path.Combine(RepoRoot(), "V12.Avatar", "Samples", "parts", "hand", "hand_lowpoly_01_r.glb");

    private static readonly string LeftHandPath =
        Path.Combine(RepoRoot(), "V12.Avatar", "Samples", "parts", "hand", "hand_lowpoly_01.glb");

    [Fact]
    public void Capture_OpenXRJoints_IsOrientationIndependentAndMirrorsLeftHand()
    {
        Vector3[] intended = SampleDirections();
        Quaternion orientation = Quaternion.Normalize(
            Quaternion.CreateFromYawPitchRoll(0.6f, -0.4f, 1.1f));
        var offset = new Vector3(1.2f, -0.3f, 4.7f);

        XRHandJointSample[] rightJoints =
            BuildSyntheticJoints(HandSide.Right, intended, orientation, offset);
        XRHandJointSample[] leftJoints =
            BuildSyntheticJoints(HandSide.Left, intended, orientation, offset);

        var rightPacked = new byte[AvatarHandPose.PackedLength];
        var leftPacked = new byte[AvatarHandPose.PackedLength];
        Assert.True(AvatarHandPose.TryCapture(rightJoints, HandSide.Right, rightPacked));
        Assert.True(AvatarHandPose.TryCapture(leftJoints, HandSide.Left, leftPacked));

        // The physical left hand is the mirror of the right hand in tracking
        // space; canonicalization undoes the mirror, so both hands capture the
        // same canonical directions (at most a quantization-LSB difference at
        // a rounding boundary from the non-identical rotated float inputs).
        for (int i = 0; i < rightPacked.Length; i++)
            Assert.InRange(Math.Abs(rightPacked[i] - leftPacked[i]), 0, 1);

        var decoded = new Vector3[AvatarHandPose.DirectionCount];
        var leftDecoded = new Vector3[AvatarHandPose.DirectionCount];
        AvatarHandPose.Decode(rightPacked, decoded);
        AvatarHandPose.Decode(leftPacked, leftDecoded);
        for (int i = 0; i < AvatarHandPose.DirectionCount; i++)
        {
            Assert.True(float.IsFinite(decoded[i].X) && float.IsFinite(decoded[i].Y) && float.IsFinite(decoded[i].Z));
            Assert.InRange(decoded[i].Length(), 0.999f, 1.001f);
            // 8-bit yaw/pitch quantization: within ~1.5 degrees.
            Assert.True(Vector3.Dot(decoded[i], intended[i]) > 0.9995f,
                $"slot {i}: decoded {decoded[i]} vs intended {intended[i]}");
            Assert.True(Vector3.Dot(leftDecoded[i], decoded[i]) > 0.9999f,
                $"slot {i}: left decoded {leftDecoded[i]} vs right {decoded[i]}");
        }

        // Forearm/wrist origin and tracking-space translation cancel out; an
        // incomplete frame is rejected rather than producing garbage fingers.
        rightJoints[(int)XRHandJoint.IndexTip].PositionValid = false;
        Assert.False(AvatarHandPose.TryCapture(rightJoints, HandSide.Right, rightPacked));
    }

    [Fact]
    public void TryGetPalmFrame_UsesTrackedPalmPositionAndTracksHandOrientation()
    {
        Vector3[] intended = SampleDirections();
        Quaternion orientation = Quaternion.Normalize(
            Quaternion.CreateFromYawPitchRoll(-0.7f, 0.5f, 1.3f));
        var offset = new Vector3(-0.4f, 1.3f, 2.2f);

        foreach (HandSide side in new[] { HandSide.Left, HandSide.Right })
        {
            XRHandJointSample[] joints =
                BuildSyntheticJoints(side, intended, orientation, offset);
            Assert.True(XRHandTracking.TryGetPalmFrame(joints, side, out Vector3 palm, out Quaternion partRotation));

            // BuildSyntheticJoints builds the canonical hand geometry (mirrored
            // across X for the left hand) then rotates it by orientation, so
            // the resulting part frame aligns with orientation on both sides.
            Vector3 expectedPalm = Vector3.Transform(new Vector3(0f, 0.02f, 0.005f), orientation) + offset;
            Assert.True(Vector3.Distance(palm, expectedPalm) < 1e-4f,
                $"{side}: palm {palm} expected {expectedPalm}");
            Assert.True(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(partRotation), orientation)) > 0.9999f,
                $"{side}: rotation {partRotation} expected {orientation}");

            Vector3 fingers = Vector3.Transform(Vector3.UnitY, partRotation);
            Assert.True(Vector3.Dot(fingers, Vector3.Transform(Vector3.UnitY, orientation)) > 0.9999f);
        }

        XRHandJointSample[] incomplete = BuildSyntheticJoints(HandSide.Right, intended);
        incomplete[(int)XRHandJoint.LittleProximal].PositionValid = false;
        Assert.False(XRHandTracking.TryGetPalmFrame(incomplete, HandSide.Right, out _, out _));
    }

    [Fact]
    public void TrackedHandProxy_RoundTripsThroughTheLegacyPoseDriverToTheDesiredPartPose()
    {
        const float handTipOffset = 0.08f;
        var handPalmLocal = new Vector3(0f, 0.0752f, 0.0344f);
        var ownerRotation = Quaternion.Normalize(
            Quaternion.CreateFromYawPitchRoll(0.8f, 0f, 0f));
        var partRotation = Quaternion.Normalize(
            Quaternion.CreateFromYawPitchRoll(0.35f, -0.45f, 0.9f));
        var palmWorld = new Vector3(1.2f, 1.45f, -0.6f);

        foreach (HandSide side in new[] { HandSide.Left, HandSide.Right })
        {
            var legacyDriver = new AvatarPoseDriverComponent();
            Quaternion calibration = side == HandSide.Left
                ? legacyDriver.LeftHandTrackerRotation
                : legacyDriver.RightHandTrackerRotation;
            Quaternion partLocalRotation = AvatarPoseDriverComponent.HandPartLocalRotation(side);

            // The shared part->tracker mapping must stay exactly the legacy
            // hand proxy calibration (used for placement offsets).
            Matrix4x4 partToTracker = Matrix4x4.CreateFromQuaternion(partLocalRotation)
                                      * Matrix4x4.CreateFromQuaternion(calibration);
            float[,] expected = side == HandSide.Left
                ? new float[,] { { 0f, -1f, 0f }, { 0f, 0f, -1f }, { 1f, 0f, 0f } }
                : new float[,] { { 0f, 0f, 1f }, { 0f, 1f, 0f }, { -1f, 0f, 0f } };
            float[,] actual =
            {
                { partToTracker.M11, partToTracker.M12, partToTracker.M13 },
                { partToTracker.M21, partToTracker.M22, partToTracker.M23 },
                { partToTracker.M31, partToTracker.M32, partToTracker.M33 },
            };
            for (int row = 0; row < 3; row++)
                for (int column = 0; column < 3; column++)
                    Assert.InRange(MathF.Abs(actual[row, column] - expected[row, column]), 0f, 1e-5f);

            Assert.True(AvatarPoseDriverComponent.TryComputeTrackedHandProxy(
                side, partRotation, palmWorld,
                out Vector3 proxyPosition, out Quaternion proxyRotation));

            // FeedTrackedHands: target world rotation = Multiply(proxy, calibration).
            Quaternion handBoneWorld = Quaternion.Normalize(
                Quaternion.Multiply(proxyRotation, calibration));
            Quaternion actualPartRotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(
                Matrix4x4.CreateFromQuaternion(partLocalRotation)
                * Matrix4x4.CreateFromQuaternion(handBoneWorld)));

            // HandBoneTargetWorld: proxy offset around HandPalmLocal, then the
            // terminal-bone tip offset is subtracted along avatar-model up.
            Vector3 handOriginInTracker = -Vector3.Transform(handPalmLocal, partToTracker);
            Matrix4x4 proxyWorld = Matrix4x4.CreateFromQuaternion(proxyRotation)
                                   * Matrix4x4.CreateTranslation(proxyPosition);
            Vector3 partOriginFromProxy = Vector3.Transform(handOriginInTracker, proxyWorld);
            Vector3 ownerUp = Vector3.Transform(Vector3.UnitY, ownerRotation);
            Vector3 handBoneHead = partOriginFromProxy - ownerUp * handTipOffset;

            // AvatarPartAttachmentComponent's terminal-bone tip is a
            // model-frame translation (boneModel * T(0, 0.08, 0) adds along
            // avatar-model up, not the bone's local Y), so the hand part origin
            // returns to partOriginFromProxy; the tracked palm point must land
            // on palmWorld.
            Vector3 partOrigin = handBoneHead + ownerUp * handTipOffset;
            Vector3 actualPalmWorld = partOrigin
                                      + Vector3.Transform(AvatarPoseDriverComponent.TrackedPalmLocal, actualPartRotation);

            Assert.True(MathF.Abs(Quaternion.Dot(actualPartRotation, partRotation)) > 0.9999f,
                $"{side}: part rotation {actualPartRotation} expected {partRotation}");
            Assert.True(Vector3.Distance(actualPalmWorld, palmWorld) < 1e-4f,
                $"{side}: palm world {actualPalmWorld} expected {palmWorld}");
        }
    }

    [Fact]
    public void TrackedPalmAndProxy_MapFingerDirectionsToPhysicalWorldDirectionsOnBothHands()
    {
        Vector3[] intended = SampleDirections();
        Quaternion orientation = Quaternion.Normalize(
            Quaternion.CreateFromYawPitchRoll(0.45f, -0.35f, 0.7f));
        var offset = new Vector3(0.3f, 1.2f, -0.5f);

        foreach (HandSide side in new[] { HandSide.Left, HandSide.Right })
        {
            XRHandJointSample[] joints = BuildSyntheticJoints(side, intended, orientation, offset);
            var packed = new byte[AvatarHandPose.PackedLength];
            Assert.True(AvatarHandPose.TryCapture(joints, side, packed));
            var decoded = new Vector3[AvatarHandPose.DirectionCount];
            AvatarHandPose.Decode(packed, decoded);

            Assert.True(XRHandTracking.TryGetPalmFrame(joints, side, out Vector3 palm, out Quaternion partRotation));
            Assert.True(AvatarPoseDriverComponent.TryComputeTrackedHandProxy(
                side, partRotation, palm, out _, out Quaternion proxyRotation));

            var driver = new AvatarPoseDriverComponent();
            Quaternion calibration = side == HandSide.Left
                ? driver.LeftHandTrackerRotation
                : driver.RightHandTrackerRotation;
            Quaternion handBoneWorld = Quaternion.Normalize(Quaternion.Multiply(proxyRotation, calibration));
            Quaternion actualPartRotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(
                Matrix4x4.CreateFromQuaternion(AvatarPoseDriverComponent.HandPartLocalRotation(side))
                * Matrix4x4.CreateFromQuaternion(handBoneWorld)));

            for (int i = 0; i < AvatarHandPose.DirectionCount; i++)
            {
                Vector3 actualWorldDirection = Vector3.Transform(
                    AvatarHandPose.ModelFromCanonical(decoded[i], side), actualPartRotation);
                Vector3 expectedWorldDirection = Vector3.Transform(
                    AvatarHandPose.ModelFromCanonical(intended[i], side), orientation);
                Assert.True(Vector3.Dot(actualWorldDirection, expectedWorldDirection) > 0.9995f,
                    $"{side} slot {i}: actual {actualWorldDirection}, expected {expectedWorldDirection}");
            }
        }
    }

    [Fact]
    public void TrackedHandProxy_ThroughRealArmIkAndAttachment_PlacesPalmAtTrackedPoint()
    {
        var root = new Element("Root");
        var avatar = new Element("Avatar");
        root.AddChild(avatar);
        var avatarComponent = new AvatarComponent { HandsTracked = true };
        avatar.AddComponent(avatarComponent);

        var container = new Element("AvatarParts");
        avatar.AddChild(container);
        var manager = new SkeletalManagerComponent();
        container.AddComponent(manager);
        manager.SetAsset(AvatarSkeleton.Create());
        var driver = new AvatarPoseDriverComponent();
        container.AddComponent(driver);
        var armIk = new AvatarArmIkComponent();
        container.AddComponent(armIk);
        var leftProxy = new Element(AvatarAssembler.LeftHandProxyName);
        var rightProxy = new Element(AvatarAssembler.RightHandProxyName);
        avatar.AddChild(leftProxy);
        avatar.AddChild(rightProxy);

        var handHost = new Element("HandHost");
        container.AddChild(handHost);
        var attachment = new AvatarPartAttachmentComponent
        {
            Manager = manager,
            Bone = "RightHand",
            Fit = AvatarFit.Detached,
            RotationDegrees = new Vector3(0f, 0f, -90f),
            Scale = 1f,
        };
        handHost.AddComponent(attachment);

        // Right hand held up, fingers vertical, palm facing forward (-Z).
        // Model part frame: +X thumb/index side, +Y fingers, +Z palm normal.
        var partRotation = Quaternion.Normalize(
            Quaternion.CreateFromYawPitchRoll(MathF.PI, 0f, 0f)); // +Y up, +X -> -X, +Z -> -Z
        var palmWorld = new Vector3(0.08f, 1.48f, 0.30f);
        Assert.True(AvatarPoseDriverComponent.TryComputeTrackedHandProxy(
            HandSide.Right, partRotation, palmWorld,
            out Vector3 proxyPos, out Quaternion proxyRot));
        rightProxy.LocalTransform = new TRS(proxyPos, proxyRot, Vector3.One);
        leftProxy.LocalTransform = new TRS(new Vector3(-0.2f, 0.9f, 0.2f), Quaternion.Identity, Vector3.One);

        armIk.Update(0f);
        avatarComponent.HandsTracked = true;
        driver.Update(0f);
        manager.Update(1f / 60f);
        attachment.Update(0f);

        Matrix4x4 hostWorld = handHost.WorldTransform;
        Vector3 actualPalm = Vector3.Transform(AvatarPoseDriverComponent.TrackedPalmLocal, hostWorld);
        Quaternion actualRotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(hostWorld));
        Assert.True(MathF.Abs(Quaternion.Dot(actualRotation, partRotation)) > 0.9995f,
            $"actual rotation {actualRotation}, expected {partRotation}, host pos {hostWorld.Translation}, palm {actualPalm}");
        Assert.True(Vector3.Distance(actualPalm, palmWorld) < 0.002f,
            $"actual palm {actualPalm}, expected {palmWorld}, delta {Vector3.Distance(actualPalm, palmWorld):F3}, rot {actualRotation}, " +
            $"proxy {proxyPos}/{proxyRot}, target {armIk.RightTarget}, over {armIk.RightOverreach}, " +
            $"bone {manager.GetBoneModelMatrix(manager.IndexOfBone("RightHand")).Translation}, hostPos {hostWorld.Translation}");
    }

    [Fact]
    public void ImportedHands_AreSkinnedCanonical22BoneRigsInThePartFrame()
    {
        SkeletonAsset right = LoadHand(RightHandPath);
        SkeletonAsset left = LoadHand(LeftHandPath);

        foreach (SkeletonAsset asset in new[] { right, left })
        {
            Assert.Equal(22, asset.BoneCount);
            foreach (string[] chain in AvatarHandPose.FingerBones)
                foreach (string bone in chain)
                    Assert.True(asset.IndexOfBone(bone) >= 0, $"missing bone {bone}");

            Assert.Single(asset.Parts);
            SkeletalMeshPart part = asset.Parts[0];
            int vertexCount = part.Points.Length / 3;
            Assert.InRange(vertexCount, 4000, 5000);
            Assert.Equal(vertexCount * 4, part.BoneWeights.Length);
            Assert.Equal(vertexCount * 4, part.BoneIndices.Length);
            for (int v = 0; v < vertexCount; v++)
            {
                float sum = part.BoneWeights[v * 4] + part.BoneWeights[v * 4 + 1]
                            + part.BoneWeights[v * 4 + 2] + part.BoneWeights[v * 4 + 3];
                Assert.InRange(sum, 0.999f, 1.001f);
            }

            // Inverse binds must invert the composed reference locals exactly
            // (a root scale left on the armature would skew skinning here).
            var parents = asset.BoneParents.ToArray();
            var locals = new Matrix4x4[asset.BoneCount];
            for (int i = 0; i < locals.Length; i++)
                locals[i] = asset.ReferenceLocals[i];
            Matrix4x4[] model = SkeletalIk.ComposeModel(locals, parents);
            for (int bone = 0; bone < asset.BoneCount; bone++)
            {
                Matrix4x4 bind = model[bone] * asset.InverseBindPoses[bone];
                Assert.InRange(MathF.Abs(bind.M11 - 1f), 0f, 0.01f);
                Assert.InRange(MathF.Abs(bind.M22 - 1f), 0f, 0.01f);
                Assert.InRange(MathF.Abs(bind.M33 - 1f), 0f, 0.01f);
                Assert.InRange(MathF.Abs(bind.M41), 0f, 0.01f);
                Assert.InRange(MathF.Abs(bind.M42), 0f, 0.01f);
                Assert.InRange(MathF.Abs(bind.M43), 0f, 0.01f);
            }

            // Finger vertices actually carry finger bone weights.
            int indexProximal = asset.IndexOfBone("IndexProximal");
            bool weightedToFinger = false;
            for (int i = 0; i < part.BoneIndices.Length; i++)
            {
                if (part.BoneIndices[i] == indexProximal && part.BoneWeights[i] > 0.01f)
                {
                    weightedToFinger = true;
                    break;
                }
            }
            Assert.True(weightedToFinger, "no vertex weight on IndexProximal");
        }

        // Right hand thumb sits on +X, left hand is the X mirror (thumb -X).
        Assert.True(right.BoundsMax.X > 0.07f && right.BoundsMin.X > -0.06f);
        Assert.True(left.BoundsMin.X < -0.07f && left.BoundsMax.X < 0.06f);
        Assert.InRange(right.BoundsMin.Y, -0.132f, -0.126f);
        Assert.InRange(right.BoundsMax.Y, 0.186f, 0.195f);
        Assert.InRange(left.BoundsMin.Y, -0.132f, -0.126f);
        Assert.InRange(left.BoundsMax.Y, 0.186f, 0.195f);
    }

    [Fact]
    public void RestCanonical_MatchesBetweenMirroredHandsAndBasePosesCurlToPalm()
    {
        SkeletonAsset right = LoadHand(RightHandPath);
        SkeletonAsset left = LoadHand(LeftHandPath);

        int[] rightBones = ResolveBones(right);
        int[] leftBones = ResolveBones(left);
        var rightRest = new Vector3[AvatarHandPose.DirectionCount];
        var leftRest = new Vector3[AvatarHandPose.DirectionCount];
        Assert.True(AvatarHandRig.ReadRestCanonical(right, rightBones, HandSide.Right, rightRest));
        Assert.True(AvatarHandRig.ReadRestCanonical(left, leftBones, HandSide.Left, leftRest));

        for (int i = 0; i < AvatarHandPose.DirectionCount; i++)
        {
            Assert.True(Vector3.Dot(rightRest[i], leftRest[i]) > 0.9999f,
                $"rest canonical mismatch at {i}: right {rightRest[i]}, left {leftRest[i]}");
            Assert.InRange(rightRest[i].Length(), 0.999f, 1.001f);
        }

        // Sanity-check the palm-frame sign: the rest fingers already curve
        // toward the palm, so at least some rest segments have positive Z.
        Assert.True(rightRest.Skip(AvatarHandPose.SegmentsPerFinger).Any(d => d.Z > 0.05f),
            "rest canonical directions do not point toward the +Z palm");

        var open = new Vector3[AvatarHandPose.DirectionCount];
        var relaxed = new Vector3[AvatarHandPose.DirectionCount];
        var fist = new Vector3[AvatarHandPose.DirectionCount];
        var point = new Vector3[AvatarHandPose.DirectionCount];
        var pinch = new Vector3[AvatarHandPose.DirectionCount];
        var grip = new Vector3[AvatarHandPose.DirectionCount];

        AvatarHandPose.BuildBasePose(AvatarHandBasePose.Open, rightRest, open);
        AvatarHandPose.BuildBasePose(AvatarHandBasePose.Relaxed, rightRest, relaxed);
        AvatarHandPose.BuildBasePose(AvatarHandBasePose.Fist, rightRest, fist);
        AvatarHandPose.BuildBasePose(AvatarHandBasePose.Point, rightRest, point);
        AvatarHandPose.BuildBasePose(AvatarHandBasePose.Pinch, rightRest, pinch);
        AvatarHandPose.BuildBasePose(AvatarHandBasePose.Grip, rightRest, grip);

        for (int i = 0; i < AvatarHandPose.DirectionCount; i++)
        {
            Assert.True(Vector3.Dot(open[i], rightRest[i]) > 0.99999f, $"Open changed rest slot {i}");
            foreach (Vector3[] pose in new[] { relaxed, fist, point, pinch, grip })
            {
                Assert.True(float.IsFinite(pose[i].X) && float.IsFinite(pose[i].Y) && float.IsFinite(pose[i].Z));
                Assert.InRange(pose[i].Length(), 0.999f, 1.001f);
            }
        }

        // Index proximal (slot 4 + 1) curls toward +Z palm as the pose closes.
        int indexProximal = AvatarHandPose.Index * AvatarHandPose.SegmentsPerFinger + 1;
        Assert.True(relaxed[indexProximal].Z > open[indexProximal].Z + 0.05f);
        Assert.True(fist[indexProximal].Z > 0.8f, $"fist index z={fist[indexProximal].Z}");
        Assert.True(grip[indexProximal].Z > 0.8f, $"grip index z={grip[indexProximal].Z}");
        Assert.True(fist[indexProximal].Z > relaxed[indexProximal].Z + 0.5f);
        Assert.True(pinch[indexProximal].Z > 0.4f && pinch[indexProximal].Z < fist[indexProximal].Z);

        // Point keeps the index extended and curls the other three fingers.
        Assert.True(Vector3.Dot(point[indexProximal], open[indexProximal]) > 0.9999f);
        int middleProximal = AvatarHandPose.Middle * AvatarHandPose.SegmentsPerFinger + 1;
        Assert.True(point[middleProximal].Z > 0.8f);

        // Thumb curls/opposes toward the palm in Fist and Grip.
        int thumbProximal = AvatarHandPose.Thumb * AvatarHandPose.SegmentsPerFinger + 1;
        Assert.True(fist[thumbProximal].Z > open[thumbProximal].Z + 0.05f,
            $"thumb fist z={fist[thumbProximal].Z}, open z={open[thumbProximal].Z}");
        Assert.True(fist[thumbProximal].X < open[thumbProximal].X,
            $"thumb should oppose toward fingers: fist x={fist[thumbProximal].X}, open x={open[thumbProximal].X}");
    }

    [Fact]
    public void PoseStage_RightHand_AimsFromBasePoseAndTrackedPoseWithoutAccumulating()
    {
        SkeletonAsset asset = LoadHand(RightHandPath);
        var rig = CreateHandRig(asset, HandSide.Right);
        int[] bones = ResolveBones(asset);
        var rest = new Vector3[AvatarHandPose.DirectionCount];
        Assert.True(AvatarHandRig.ReadRestCanonical(asset, bones, HandSide.Right, rest));

        rig.Avatar.RightHandBasePose = AvatarHandBasePose.Relaxed;
        rig.Presenter.Update(0f);
        rig.Manager.Update(1f / 60f);
        var expected = new Vector3[AvatarHandPose.DirectionCount];
        AvatarHandPose.BuildBasePose(AvatarHandBasePose.Relaxed, rest, expected);
        AssertMatchesCanonical(asset, rig.Manager, bones, HandSide.Right, expected);
        Vector3 relaxedIndex = CurrentDirection(asset, rig.Manager, bones[AvatarHandPose.Index * 4 + 1]);

        rig.Avatar.RightHandBasePose = AvatarHandBasePose.Fist;
        rig.Manager.Update(1f / 60f);
        AvatarHandPose.BuildBasePose(AvatarHandBasePose.Fist, rest, expected);
        AssertMatchesCanonical(asset, rig.Manager, bones, HandSide.Right, expected);
        Vector3 fistIndex = CurrentDirection(asset, rig.Manager, bones[AvatarHandPose.Index * 4 + 1]);
        Assert.True(Vector3.Dot(relaxedIndex, fistIndex) < 0.9f, "fist did not change the finger pose");

        // Back to Relaxed: the stage must start from the animator's rest pose
        // each frame, not compound the previous frame's solve.
        rig.Avatar.RightHandBasePose = AvatarHandBasePose.Relaxed;
        rig.Manager.Update(1f / 60f);
        AvatarHandPose.BuildBasePose(AvatarHandBasePose.Relaxed, rest, expected);
        AssertMatchesCanonical(asset, rig.Manager, bones, HandSide.Right, expected);

        // Tracked driver pose overrides the base pose and uses the packed bytes.
        var tracked = new Vector3[AvatarHandPose.DirectionCount];
        AvatarHandPose.BuildBasePose(AvatarHandBasePose.Fist, rest, tracked);
        XRHandJointSample[] joints = BuildSyntheticJoints(HandSide.Right, tracked);
        var packed = new byte[AvatarHandPose.PackedLength];
        Assert.True(AvatarHandPose.TryCapture(joints, HandSide.Right, packed));
        rig.Avatar.RightHandPose = packed;
        rig.Manager.Update(1f / 60f);
        var decoded = new Vector3[AvatarHandPose.DirectionCount];
        AvatarHandPose.Decode(packed, decoded);
        AssertMatchesCanonical(asset, rig.Manager, bones, HandSide.Right, decoded);
        AvatarHandPose.BuildBasePose(AvatarHandBasePose.Relaxed, rest, expected);
        int indexProximalSlot = AvatarHandPose.Index * AvatarHandPose.SegmentsPerFinger + 1;
        Assert.True(Vector3.Dot(decoded[indexProximalSlot], expected[indexProximalSlot]) < 0.9f,
            "tracked pose should differ from the relaxed base pose");

        // Clearing the tracked pose (or a malformed payload) falls back.
        rig.Avatar.RightHandPose = new byte[3];
        rig.Manager.Update(1f / 60f);
        AvatarHandPose.BuildBasePose(AvatarHandBasePose.Relaxed, rest, expected);
        AssertMatchesCanonical(asset, rig.Manager, bones, HandSide.Right, expected);
    }

    [Fact]
    public void PoseStage_LeftHand_MirrorsCanonicalDirectionsIntoTheLeftModel()
    {
        SkeletonAsset asset = LoadHand(LeftHandPath);
        var rig = CreateHandRig(asset, HandSide.Left);
        int[] bones = ResolveBones(asset);
        var rest = new Vector3[AvatarHandPose.DirectionCount];
        Assert.True(AvatarHandRig.ReadRestCanonical(asset, bones, HandSide.Left, rest));

        rig.Avatar.LeftHandBasePose = AvatarHandBasePose.Open;
        rig.Presenter.Update(0f);
        rig.Manager.Update(1f / 60f);
        var expected = new Vector3[AvatarHandPose.DirectionCount];
        AvatarHandPose.BuildBasePose(AvatarHandBasePose.Open, rest, expected);
        AssertMatchesCanonical(asset, rig.Manager, bones, HandSide.Left, expected);

        // Tracked pose in canonical coordinates lands mirrored on the left
        // model: canonical +X (index side) points to model -X.
        Vector3[] tracked = SampleDirections();
        XRHandJointSample[] joints = BuildSyntheticJoints(HandSide.Left, tracked);
        var packed = new byte[AvatarHandPose.PackedLength];
        Assert.True(AvatarHandPose.TryCapture(joints, HandSide.Left, packed));
        rig.Avatar.LeftHandPose = packed;
        rig.Manager.Update(1f / 60f);
        var decoded = new Vector3[AvatarHandPose.DirectionCount];
        AvatarHandPose.Decode(packed, decoded);
        AssertMatchesCanonical(asset, rig.Manager, bones, HandSide.Left, decoded);

        int thumbMcp = bones[AvatarHandPose.Thumb * AvatarHandPose.SegmentsPerFinger];
        Vector3 actual = CurrentDirection(asset, rig.Manager, thumbMcp);
        Vector3 expectedModel = AvatarHandPose.ModelFromCanonical(decoded[0], HandSide.Left);
        Assert.True(actual.X < 0f && expectedModel.X < 0f,
            $"left thumb should point to model -X: actual={actual}, expected={expectedModel}");
    }

    [Fact]
    public void HandTrackingComponent_SamplesRegisteredSourceAndPublishesOwnerPose()
    {
        Vector3[] rightDirs = SampleDirections();
        Vector3[] leftDirs = SampleDirections();
        var source = new FakeHandSource
        {
            Right = BuildSyntheticJoints(HandSide.Right, rightDirs),
            Left = BuildSyntheticJoints(HandSide.Left, leftDirs),
        };

        var root = new GameRoot();
        var registry = root.Registry;
        registry.RegisterOrReplace("XRTrackingService", source);
        try
        {
            var avatarEl = new Element("AvatarTest");
            var avatar = new AvatarComponent();
            avatarEl.AddComponent(avatar);
            var producer = new AvatarHandTrackingComponent();
            avatarEl.AddComponent(producer);

            producer.Update(1f / 60f);
            Assert.True(producer.HasTrackingSource);
            Assert.NotNull(avatar.LeftHandPose);
            Assert.NotNull(avatar.RightHandPose);

            var expectedLeft = new byte[AvatarHandPose.PackedLength];
            var expectedRight = new byte[AvatarHandPose.PackedLength];
            Assert.True(AvatarHandPose.TryCapture(source.Left, HandSide.Left, expectedLeft));
            Assert.True(AvatarHandPose.TryCapture(source.Right, HandSide.Right, expectedRight));
            Assert.Equal(expectedLeft, avatar.LeftHandPose);
            Assert.Equal(expectedRight, avatar.RightHandPose);

            // Same joints next frame: no new array is allocated (reference
            // equality drives [Sync] array publication).
            byte[] previousRight = avatar.RightHandPose!;
            byte[] previousLeft = avatar.LeftHandPose!;
            producer.Update(1f / 60f);
            Assert.Same(previousRight, avatar.RightHandPose);
            Assert.Same(previousLeft, avatar.LeftHandPose);

            // Runtime without a valid hand for one side clears only that side.
            source.LeftValid = false;
            producer.Update(1f / 60f);
            Assert.Null(avatar.LeftHandPose);
            Assert.NotNull(avatar.RightHandPose);

            // XR stopping unregisters the service: both fall back to null.
            source.LeftValid = true;
            registry.Unregister("XRTrackingService");
            producer.Update(1f / 60f);
            Assert.False(producer.HasTrackingSource);
            Assert.Null(avatar.LeftHandPose);
            Assert.Null(avatar.RightHandPose);

            // XR starting later is picked up without respawning the avatar.
            registry.RegisterOrReplace("XRTrackingService", source);
            producer.Update(1f / 60f);
            Assert.True(producer.HasTrackingSource);
            Assert.NotNull(avatar.LeftHandPose);
            Assert.NotNull(avatar.RightHandPose);
        }
        finally
        {
            registry.Unregister("XRTrackingService");
        }
    }

    [Fact]
    public void AvatarHandFields_AreBoundAsSyncValuesAndRoundTripOnTheWire()
    {
        var avatar = new AvatarComponent();
        string[] keys = avatar.GetSyncValues().Select(v => v.Key).ToArray();
        foreach (string member in new[]
                 {
                     "LeftHandPose", "RightHandPose",
                     "LeftHandBasePose", "RightHandBasePose",
                 })
        {
            Assert.Contains(keys, key => key == member || key.EndsWith("/" + member, StringComparison.Ordinal));
        }

        // byte[] poses (including the null fallback) and base-pose enums survive
        // the generic [Sync] encoder used by the replication channel.
        byte[] packed = new byte[AvatarHandPose.PackedLength];
        for (int i = 0; i < packed.Length; i++)
            packed[i] = (byte)(i * 5 + 3);
        avatar.LeftHandPose = packed;
        avatar.RightHandBasePose = AvatarHandBasePose.Grip;
        avatar.PollSyncValues();

        V12.Core.Networking.SyncValue<byte[]?> left = RoundTrip<byte[]?>(avatar, "LeftHandPose");
        Assert.Equal(packed, left.Value);
        Assert.Equal(AvatarHandBasePose.Grip,
            RoundTrip<AvatarHandBasePose>(avatar, "RightHandBasePose").Value);

        avatar.LeftHandPose = null;
        avatar.PollSyncValues();
        left = RoundTrip<byte[]?>(avatar, "LeftHandPose");
        Assert.Null(left.Value);

        static V12.Core.Networking.SyncValue<T> RoundTrip<T>(AvatarComponent source, string member)
        {
            V12.Core.Networking.ISyncValue field = source.GetSyncValues()
                .Single(v => v.Key == member || v.Key.EndsWith("/" + member, StringComparison.Ordinal));
            var mirror = new V12.Core.Networking.SyncValue<T>(member, default!);
            Assert.True(mirror.ApplyRemotePayload(field.ToByteArray()));
            return mirror;
        }
    }

    [Fact]
    public void TrackedPose_KeepsPhalangesRollAlignedToTheFingerPlane()
    {
        foreach ((string path, HandSide side) in new[]
                 {
                     (RightHandPath, HandSide.Right),
                     (LeftHandPath, HandSide.Left),
                 })
        {
            SkeletonAsset asset = LoadHand(path);
            var rig = CreateHandRig(asset, side);
            int[] bones = ResolveBones(asset);
            var rest = new Vector3[AvatarHandPose.DirectionCount];
            Assert.True(AvatarHandRig.ReadRestCanonical(asset, bones, side, rest));

            // Spread + curl in each finger's own plane: the old per-bone shortest
            // arc accumulated roll down the finger, twisting the phalanges around
            // their own axes. Every phalanx must share the finger's plane normal.
            var dirs = new Vector3[AvatarHandPose.DirectionCount];
            var relaxed = new Vector3[AvatarHandPose.DirectionCount];
            AvatarHandPose.BuildBasePose(AvatarHandBasePose.Relaxed, rest, relaxed);
            Array.Copy(relaxed, dirs, 4);
            float[] fans = { 0f, 0.20f, 0.08f, -0.08f, -0.28f };
            float[] curl = { 60f, 70f, 35f };
            for (int finger = AvatarHandPose.Index; finger <= AvatarHandPose.Little; finger++)
            {
                int offset = finger * AvatarHandPose.SegmentsPerFinger;
                Vector3 b = D(fans[finger], 1f, 0.03f);
                Vector3 hinge = Vector3.Normalize(Vector3.Cross(b, Vector3.UnitZ));
                dirs[offset + 0] = D(fans[finger] * 0.7f, 1f, 0.015f);
                float cumulative = 0f;
                for (int segment = 1; segment < 4; segment++)
                {
                    cumulative += curl[segment - 1] * MathF.PI / 180f;
                    dirs[offset + segment] = Vector3.Normalize(
                        Vector3.Transform(b, Quaternion.CreateFromAxisAngle(hinge, cumulative)));
                }
            }

            XRHandJointSample[] joints = BuildSyntheticJoints(side, dirs);
            var packed = new byte[AvatarHandPose.PackedLength];
            Assert.True(AvatarHandPose.TryCapture(joints, side, packed));
            if (side == HandSide.Left)
                rig.Avatar.LeftHandPose = packed;
            else
                rig.Avatar.RightHandPose = packed;
            rig.Presenter.Update(0f);
            rig.Manager.Update(1f / 60f);

            var parents = asset.BoneParents.ToArray();
            Matrix4x4[] restModel = SkeletalIk.ComposeModel(asset.ReferenceLocals.ToArray(), parents);
            Matrix4x4[] posedModel = SkeletalIk.ComposeModel(rig.Manager.BoneLocals, parents);
            for (int finger = AvatarHandPose.Index; finger <= AvatarHandPose.Little; finger++)
            {
                int offset = finger * AvatarHandPose.SegmentsPerFinger;
                Vector3 previousLateral = default;
                for (int segment = 1; segment < 4; segment++)
                {
                    int bone = bones[offset + segment];
                    Matrix4x4 rotation = Matrix4x4.Invert(restModel[bone], out var inverse)
                        ? inverse * posedModel[bone]
                        : Matrix4x4.Identity;
                    Vector3 restDir = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, restModel[bone]));
                    Vector3 restLateral = Vector3.Normalize(Vector3.Cross(restDir, Vector3.UnitZ));
                    Vector3 lateral = Vector3.Normalize(Vector3.TransformNormal(restLateral, rotation));
                    if (segment > 1)
                    {
                        Assert.True(Vector3.Dot(previousLateral, lateral) > 0.999f,
                            $"{side} finger {finger} segment {segment} lateral {lateral} vs previous {previousLateral} (dot {Vector3.Dot(previousLateral, lateral):F3})");
                    }
                    previousLateral = lateral;
                }
            }
        }
    }

    [Fact]
    public void TrackedCurl_BendsAtTheKnuckleAndKeepsTheMetacarpalInThePalm()
    {
        foreach ((string path, HandSide side) in new[]
                 {
                     (RightHandPath, HandSide.Right),
                     (LeftHandPath, HandSide.Left),
                 })
        {
            SkeletonAsset asset = LoadHand(path);
            var rig = CreateHandRig(asset, side);
            int[] bones = ResolveBones(asset);
            var rest = new Vector3[AvatarHandPose.DirectionCount];
            Assert.True(AvatarHandRig.ReadRestCanonical(asset, bones, side, rest));

            // Rest hand with the index finger curled through all three
            // phalanges while its metacarpal keeps the rest direction.
            var dirs = (Vector3[])rest.Clone();
            int indexOffset = AvatarHandPose.Index * AvatarHandPose.SegmentsPerFinger;
            Vector3 hinge = Vector3.Normalize(Vector3.Cross(rest[indexOffset + 1], Vector3.UnitZ));
            float[] curl = { 55f, 70f, 35f };
            float cumulative = 0f;
            for (int segment = 1; segment < AvatarHandPose.SegmentsPerFinger; segment++)
            {
                cumulative += curl[segment - 1] * MathF.PI / 180f;
                dirs[indexOffset + segment] = Vector3.Normalize(
                    Vector3.Transform(rest[indexOffset + 1],
                        Quaternion.CreateFromAxisAngle(hinge, cumulative)));
            }

            XRHandJointSample[] joints = BuildSyntheticJoints(side, dirs);
            var packed = new byte[AvatarHandPose.PackedLength];
            Assert.True(AvatarHandPose.TryCapture(joints, side, packed));
            if (side == HandSide.Left)
                rig.Avatar.LeftHandPose = packed;
            else
                rig.Avatar.RightHandPose = packed;
            rig.Presenter.Update(0f);
            rig.Manager.Update(1f / 60f);

            var parents = asset.BoneParents.ToArray();
            Matrix4x4[] restModel = SkeletalIk.ComposeModel(asset.ReferenceLocals.ToArray(), parents);
            Matrix4x4[] posedModel = SkeletalIk.ComposeModel(rig.Manager.BoneLocals, rig.Manager.BoneParents);
            for (int slot = 0; slot < AvatarHandPose.SegmentsPerFinger; slot++)
            {
                int bone = bones[indexOffset + slot];
                Vector3 posedDir = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, posedModel[bone]));
                Vector3 expected = AvatarHandPose.ModelFromCanonical(dirs[indexOffset + slot], side);
                Assert.True(Vector3.Dot(posedDir, expected) > 0.999f,
                    $"{side} slot {slot} bone {asset.BoneNames[bone]}: posed {posedDir} expected {expected}");
            }

            // The metacarpal is a bone inside the palm, not a finger segment:
            // the curl must leave it on its rest aim and bend the proximal bone
            // at the knuckle instead of swinging the whole finger out of the palm.
            int metaBone = bones[indexOffset];
            int proxBone = bones[indexOffset + 1];
            Vector3 metaRest = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, restModel[metaBone]));
            Vector3 metaPosed = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, posedModel[metaBone]));
            Assert.True(Vector3.Dot(metaPosed, metaRest) > 0.999f,
                $"{side} metacarpal rotated with the finger curl: {metaRest} -> {metaPosed}");
            Vector3 proxRest = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, restModel[proxBone]));
            Vector3 proxPosed = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, posedModel[proxBone]));
            Assert.True(Vector3.Dot(proxPosed, proxRest) < 0.9f,
                $"{side} proximal bone did not take the knuckle curl");
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "V12-Monorepo.slnx")))
            directory = directory.Parent;
        return directory?.FullName
               ?? throw new InvalidOperationException("Could not find the V12-Monorepo root.");
    }

    private static SkeletonAsset LoadHand(string path)
    {
        SkeletonAsset? asset = ModelLoader.Load(path).Skeleton;
        Assert.NotNull(asset);
        return asset!;
    }

    private static int[] ResolveBones(SkeletonAsset asset)
    {
        var bones = new int[AvatarHandPose.DirectionCount];
        Assert.True(AvatarHandRig.TryResolveFingerBones(asset, bones));
        return bones;
    }

    private static Vector3 D(float x, float y, float z) => Vector3.Normalize(new Vector3(x, y, z));

    private static Vector3[] SampleDirections() => new[]
    {
        // Thumb: CMC -> MCP, MCP -> IP, IP -> tip, and the shared distal slot.
        D(0.82f, 0.52f, 0.22f), D(0.72f, 0.66f, 0.20f), D(0.62f, 0.75f, 0.22f), D(0.62f, 0.75f, 0.22f),
        // Fingers: metacarpal (carpal base -> knuckle), proximal (knuckle ->
        // PIP), intermediate (PIP -> DIP) and distal (DIP -> tip).
        D(0.24f, 0.95f, 0.20f), D(0.22f, 0.97f, 0.12f), D(0.20f, 0.98f, 0.04f), D(0.18f, 0.98f, 0.06f),
        D(0.05f, 0.98f, 0.18f), D(0.04f, 0.97f, 0.24f), D(0.03f, 0.97f, 0.16f), D(0.02f, 0.98f, 0.18f),
        D(-0.12f, 0.98f, 0.14f), D(-0.13f, 0.97f, 0.20f), D(-0.14f, 0.97f, 0.12f), D(-0.15f, 0.98f, 0.10f),
        D(-0.38f, 0.90f, 0.16f), D(-0.40f, 0.89f, 0.22f), D(-0.42f, 0.89f, 0.14f), D(-0.43f, 0.89f, 0.12f),
    };

    private static XRHandJointSample[] BuildSyntheticJoints(
        HandSide side,
        Vector3[] dirs,
        Quaternion? orientation = null,
        Vector3? offset = null)
    {
        Quaternion rot = orientation ?? Quaternion.Identity;
        Vector3 shift = offset ?? Vector3.Zero;
        var samples = new XRHandJointSample[XRHandTracking.JointCount];

        void Set(XRHandJoint joint, Vector3 canonicalPosition)
        {
            Vector3 physical = side == HandSide.Left
                ? new Vector3(-canonicalPosition.X, canonicalPosition.Y, canonicalPosition.Z)
                : canonicalPosition;
            samples[(int)joint] = new XRHandJointSample
            {
                Position = Vector3.Transform(physical, rot) + shift,
                Rotation = rot,
                PositionValid = true,
                OrientationValid = true,
            };
        }

        // Palm frame anchors: up = middleProximal - wrist, side =
        // indexProximal - littleProximal, palm normal = +Z for a right hand.
        Set(XRHandJoint.Palm, new Vector3(0f, 0.02f, 0.005f));
        Set(XRHandJoint.Wrist, Vector3.Zero);
        Set(XRHandJoint.IndexProximal, new Vector3(0.032f, 0.08f, 0f));
        Set(XRHandJoint.MiddleProximal, new Vector3(0f, 0.08f, 0f));
        Set(XRHandJoint.LittleProximal, new Vector3(-0.032f, 0.08f, 0f));

        // OpenXR's ThumbMetacarpal joint is the thumb CMC; the three
        // segments (CMC -> MCP -> IP -> tip) fill the four thumb bones with
        // the distal direction shared by the terminal two.
        Vector3 thumbCmc = new Vector3(0.02f, 0.02f, 0.005f);
        Vector3 thumbProximal = thumbCmc + dirs[0] * 0.036f;
        Vector3 thumbDistal = thumbProximal + dirs[1] * 0.034f;
        Set(XRHandJoint.ThumbMetacarpal, thumbCmc);
        Set(XRHandJoint.ThumbProximal, thumbProximal);
        Set(XRHandJoint.ThumbDistal, thumbDistal);
        Set(XRHandJoint.ThumbTip, thumbDistal + dirs[2] * 0.021f);

        SetFinger(XRHandJoint.IndexMetacarpal, new Vector3(0.032f, 0.08f, 0f), dirs, AvatarHandPose.Index, 0.08f, 0.08f);
        SetFinger(XRHandJoint.MiddleMetacarpal, new Vector3(0f, 0.08f, 0f), dirs, AvatarHandPose.Middle, 0.085f, 0.08f);
        SetFinger(XRHandJoint.RingMetacarpal, new Vector3(-0.012f, 0.08f, 0f), dirs, AvatarHandPose.Ring, 0.08f, 0.08f);
        SetFinger(XRHandJoint.LittleMetacarpal, new Vector3(-0.032f, 0.08f, 0f), dirs, AvatarHandPose.Little, 0.08f, 0.08f);
        return samples;

        void SetFinger(XRHandJoint metacarpal, Vector3 proximal, Vector3[] allDirs, int finger, float metaLength, float proxLength)
        {
            int offsetIndex = finger * AvatarHandPose.SegmentsPerFinger;
            // Every OpenXR finger segment drives its own rig bone: the
            // metacarpal joint sits a palm-length behind the knuckle, then
            // proximal, intermediate and distal run to the tip.
            Set(metacarpal, proximal - allDirs[offsetIndex] * metaLength);
            Set((XRHandJoint)((int)metacarpal + 1), proximal);
            Vector3 intermediate = proximal + allDirs[offsetIndex + 1] * proxLength;
            Vector3 distal = intermediate + allDirs[offsetIndex + 2] * 0.021f;
            Vector3 tip = distal + allDirs[offsetIndex + 3] * 0.015f;
            Set((XRHandJoint)((int)metacarpal + 2), intermediate);
            Set((XRHandJoint)((int)metacarpal + 3), distal);
            Set((XRHandJoint)((int)metacarpal + 4), tip);
        }
    }

    private static (AvatarComponent Avatar, SkeletalManagerComponent Manager, AvatarHandPoseComponent Presenter)
        CreateHandRig(SkeletonAsset asset, HandSide side)
    {
        var avatarEl = new Element("AvatarTest");
        var avatar = new AvatarComponent();
        avatarEl.AddComponent(avatar);

        var handRoot = new Element("HandModel");
        var manager = new SkeletalManagerComponent
        {
            SimulationScope = ComponentSimulationScope.Everywhere,
        };
        handRoot.AddComponent(manager);
        var presenter = new AvatarHandPoseComponent { Side = side };
        handRoot.AddComponent(presenter);
        avatarEl.AddChild(handRoot);

        manager.SetAsset(asset);
        Assert.NotNull(manager.Asset);
        return (avatar, manager, presenter);
    }

    private static Vector3 CurrentDirection(SkeletonAsset asset, SkeletalManagerComponent manager, int bone)
    {
        Matrix4x4[] model = SkeletalIk.ComposeModel(manager.BoneLocals, manager.BoneParents);
        return Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, model[bone]));
    }

    private static void AssertMatchesCanonical(
        SkeletonAsset asset,
        SkeletalManagerComponent manager,
        int[] fingerBones,
        HandSide side,
        Vector3[] canonicalDirections)
    {
        Matrix4x4[] model = SkeletalIk.ComposeModel(manager.BoneLocals, manager.BoneParents);
        for (int i = 0; i < AvatarHandPose.DirectionCount; i++)
        {
            int bone = fingerBones[i];
            Assert.True(bone >= 0, $"finger bone slot {i} unresolved on {asset.SourcePath}");
            Vector3 actual = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, model[bone]));
            Vector3 expected = AvatarHandPose.ModelFromCanonical(canonicalDirections[i], side);
            Assert.True(Vector3.Dot(actual, expected) > 0.9995f,
                $"slot {i} bone {asset.BoneNames[bone]}: actual {actual}, expected {expected}");
        }
    }

    private sealed class FakeHandSource : IXRHandTrackingSource
    {
        public XRHandJointSample[] Left { get; set; } = new XRHandJointSample[XRHandTracking.JointCount];
        public XRHandJointSample[] Right { get; set; } = new XRHandJointSample[XRHandTracking.JointCount];
        public bool LeftValid { get; set; } = true;
        public bool RightValid { get; set; } = true;

        public bool TryGetHandJoints(HandSide side, XRHandJointSample[] destination, out XRHandTrackingSource source)
        {
            source = XRHandTrackingSource.Controller;
            if (destination.Length < XRHandTracking.JointCount)
                return false;

            if (side == HandSide.Left ? !LeftValid : !RightValid)
                return false;

            XRHandJointSample[] samples = side == HandSide.Left ? Left : Right;
            Array.Copy(samples, destination, XRHandTracking.JointCount);
            return true;
        }

        public bool TryGetHandPose(HandSide side, out XRHandTrackingPose pose)
        {
            pose = default;
            return false;
        }
    }
}
