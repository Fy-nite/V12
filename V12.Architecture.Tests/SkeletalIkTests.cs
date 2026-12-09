using System;
using System.Numerics;
using V12.Skeletal;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The IK solver is engine-side and backend-neutral. These use synthetic bone
/// chains so the math is checked without a model, a renderer or a headset.
/// </summary>
public sealed class SkeletalIkTests
{
    private static readonly int[] ThreeBoneParents = { -1, 0, 1 };
    private static readonly int[] ThreeBoneChain = { 0, 1, 2 };

    private static readonly int[] FourBoneParents = { -1, 0, 1, 2 };
    private static readonly int[] FourBoneChain = { 0, 1, 2, 3 };

    private static Matrix4x4[] ThreeBoneLocals() => new[]
    {
        Matrix4x4.Identity,
        Matrix4x4.CreateTranslation(0f, 1f, 0f),
        Matrix4x4.CreateTranslation(0f, 1f, 0f),
    };

    private static Matrix4x4[] FourBoneLocals() => new[]
    {
        Matrix4x4.Identity,
        Matrix4x4.CreateTranslation(0f, 1f, 0f),
        Matrix4x4.CreateTranslation(0f, 1f, 0f),
        Matrix4x4.CreateTranslation(0f, 1f, 0f),
    };

    [Fact]
    public void ReachableTargetMovesTheEndEffectorWithoutStretching()
    {
        var locals = ThreeBoneLocals();
        var target = new Vector3(1f, 0.6f, 0f);

        SkeletalIk.SolveCcd(locals, ThreeBoneParents, ThreeBoneChain, target, iterations: 24, tolerance: 0.001f);

        Matrix4x4[] model = SkeletalIk.ComposeModel(locals, ThreeBoneParents);
        Vector3 root = model[0].Translation;
        Vector3 mid = model[1].Translation;
        Vector3 end = model[2].Translation;

        Assert.True(Vector3.Distance(end, target) < 0.01f,
            $"end {end} did not reach {target}");

        Assert.Equal(1f, Vector3.Distance(root, mid), 2);
        Assert.Equal(1f, Vector3.Distance(mid, end), 2);
    }

    [Fact]
    public void UnreachableTargetFullyExtendsTheChain()
    {
        var locals = ThreeBoneLocals();
        var target = new Vector3(10f, 0f, 0f);

        SkeletalIk.SolveCcd(locals, ThreeBoneParents, ThreeBoneChain, target, iterations: 32);

        Matrix4x4[] model = SkeletalIk.ComposeModel(locals, ThreeBoneParents);
        Vector3 root = model[0].Translation;
        Vector3 end = model[2].Translation;

        // Two unit bones: the end sits on the reach sphere, not at the target.
        Assert.Equal(2f, Vector3.Distance(root, end), 2);
        Assert.True(Vector3.Distance(end, target) > 2f);
    }

    [Fact]
    public void OppositeTargetDoesNotProduceNaNs()
    {
        var locals = ThreeBoneLocals();
        var target = new Vector3(0f, -5f, 0f);

        SkeletalIk.SolveCcd(locals, ThreeBoneParents, ThreeBoneChain, target, iterations: 16);

        Matrix4x4[] model = SkeletalIk.ComposeModel(locals, ThreeBoneParents);
        Assert.All(model, matrix =>
        {
            Assert.False(float.IsNaN(matrix.M11));
            Assert.False(float.IsNaN(matrix.Translation.X));
            Assert.False(float.IsNaN(matrix.Translation.Y));
            Assert.False(float.IsNaN(matrix.Translation.Z));
        });
    }

    [Fact]
    public void SolvingOneArmDoesNotMoveTheOther()
    {
        // 0 root, 1/2 left arm, 3/4 right arm.
        var locals = new[]
        {
            Matrix4x4.Identity,
            Matrix4x4.CreateTranslation(-0.5f, 1f, 0f),
            Matrix4x4.CreateTranslation(0f, 0.8f, 0f),
            Matrix4x4.CreateTranslation(0.5f, 1f, 0f),
            Matrix4x4.CreateTranslation(0f, 0.8f, 0f),
        };
        var parents = new[] { -1, 0, 1, 0, 3 };
        // Start at the shoulder, not the shared root: rotating the root is
        // supposed to move both arms.
        var leftChain = new[] { 1, 2 };

        Matrix4x4[] before = SkeletalIk.ComposeModel(locals, parents);
        Vector3 rightBefore = before[4].Translation;

        SkeletalIk.SolveCcd(locals, parents, leftChain, new Vector3(-1f, 1.4f, 0.5f), iterations: 24);

        Matrix4x4[] after = SkeletalIk.ComposeModel(locals, parents);
        Assert.Equal(rightBefore, after[4].Translation);
    }

    [Fact]
    public void TwoBonePutsTheElbowOnThePoleSide()
    {
        var locals = ThreeBoneLocals();
        var target = new Vector3(1f, 1.2f, 0f);
        var pole = new Vector3(0f, 0f, 1f);

        SkeletalIk.SolveTwoBone(locals, ThreeBoneParents, ThreeBoneChain, target, pole);

        Matrix4x4[] model = SkeletalIk.ComposeModel(locals, ThreeBoneParents);
        Vector3 shoulder = model[0].Translation;
        Vector3 elbow = model[1].Translation;
        Vector3 wrist = model[2].Translation;

        Assert.True(Vector3.Distance(wrist, target) < 0.01f,
            $"wrist {wrist} did not reach {target}");

        Vector3 direction = Vector3.Normalize(wrist - shoulder);
        Vector3 offset = (elbow - shoulder) - direction * Vector3.Dot(elbow - shoulder, direction);
        Assert.True(Vector3.Dot(offset, pole) > 0f,
            $"elbow {elbow} is not on the {pole} side");
    }

    [Fact]
    public void FabrikReachesATargetWithoutStretching()
    {
        var locals = FourBoneLocals();
        var target = new Vector3(1f, 1.4f, 0.6f);

        SkeletalIk.SolveFabrik(locals, FourBoneParents, FourBoneChain, target, iterations: 24, tolerance: 0.001f);

        Matrix4x4[] model = SkeletalIk.ComposeModel(locals, FourBoneParents);

        Assert.True(Vector3.Distance(model[3].Translation, target) < 0.01f,
            $"end {model[3].Translation} did not reach {target}");

        Assert.Equal(1f, Vector3.Distance(model[0].Translation, model[1].Translation), 2);
        Assert.Equal(1f, Vector3.Distance(model[1].Translation, model[2].Translation), 2);
        Assert.Equal(1f, Vector3.Distance(model[2].Translation, model[3].Translation), 2);
    }

    [Fact]
    public void FabrikUnreachableTargetFullyExtendsTheChain()
    {
        var locals = FourBoneLocals();
        var target = new Vector3(10f, 0f, 0f);

        SkeletalIk.SolveFabrik(locals, FourBoneParents, FourBoneChain, target, iterations: 16);

        Matrix4x4[] model = SkeletalIk.ComposeModel(locals, FourBoneParents);
        Vector3 root = model[0].Translation;
        Vector3 end = model[3].Translation;

        // Three unit bones: the end sits on the reach sphere, not at the target.
        Assert.Equal(3f, Vector3.Distance(root, end), 2);
        Assert.True(Vector3.Distance(end, target) > 3f);

        Vector3 direction = Vector3.Normalize(end - root);
        Assert.Equal(1f, Vector3.Dot(direction, Vector3.UnitX), 2);
    }

    [Fact]
    public void FabrikOppositeTargetDoesNotProduceNaNs()
    {
        var locals = FourBoneLocals();
        var target = new Vector3(0f, -5f, 0f);

        SkeletalIk.SolveFabrik(locals, FourBoneParents, FourBoneChain, target, iterations: 16);

        Matrix4x4[] model = SkeletalIk.ComposeModel(locals, FourBoneParents);
        Assert.All(model, matrix =>
        {
            Assert.False(float.IsNaN(matrix.M11));
            Assert.False(float.IsNaN(matrix.Translation.X));
            Assert.False(float.IsNaN(matrix.Translation.Y));
            Assert.False(float.IsNaN(matrix.Translation.Z));
        });
    }

    [Fact]
    public void FabrikSolvingOneArmDoesNotMoveTheOther()
    {
        var locals = new[]
        {
            Matrix4x4.Identity,
            Matrix4x4.CreateTranslation(-0.5f, 1f, 0f),
            Matrix4x4.CreateTranslation(0f, 0.8f, 0f),
            Matrix4x4.CreateTranslation(0.5f, 1f, 0f),
            Matrix4x4.CreateTranslation(0f, 0.8f, 0f),
        };
        var parents = new[] { -1, 0, 1, 0, 3 };
        var leftChain = new[] { 1, 2 };

        Vector3 rightBefore = SkeletalIk.ComposeModel(locals, parents)[4].Translation;

        SkeletalIk.SolveFabrik(locals, parents, leftChain, new Vector3(-1f, 1.4f, 0.5f), iterations: 16);

        Matrix4x4[] after = SkeletalIk.ComposeModel(locals, parents);
        Assert.Equal(rightBefore, after[4].Translation);
    }

    [Fact]
    public void FabrikRejectsAChainThatIsNotParentToChild()
    {
        var locals = ThreeBoneLocals();
        Matrix4x4[] before = SkeletalIk.ComposeModel(locals, ThreeBoneParents);

        // 2 is a child of 1, so 0 -> 2 -> 1 is not a chain.
        SkeletalIk.SolveFabrik(locals, ThreeBoneParents, new[] { 0, 2, 1 }, new Vector3(2f, 0f, 0f));

        Matrix4x4[] after = SkeletalIk.ComposeModel(locals, ThreeBoneParents);
        Assert.Equal(before[2].Translation, after[2].Translation);
    }

    [Fact]
    public void IsDescendantWalksTheWholeBranch()
    {
        var parents = new[] { -1, 0, 1, 2 };

        Assert.True(SkeletalIk.IsDescendant(parents, 3, 0));
        Assert.True(SkeletalIk.IsDescendant(parents, 2, 2));
        Assert.False(SkeletalIk.IsDescendant(parents, 0, 3));
    }

    [Fact]
    public void PoseSolverSolvesTwoChainsFromOneCompose()
    {
        // 0 root, 1/2/3 left arm, 4/5/6 right arm.
        var locals = new[]
        {
            Matrix4x4.Identity,
            Matrix4x4.CreateTranslation(-0.5f, 1f, 0f),
            Matrix4x4.CreateTranslation(0f, 0.4f, 0f),
            Matrix4x4.CreateTranslation(0f, 0.4f, 0f),
            Matrix4x4.CreateTranslation(0.5f, 1f, 0f),
            Matrix4x4.CreateTranslation(0f, 0.4f, 0f),
            Matrix4x4.CreateTranslation(0f, 0.4f, 0f),
        };
        var parents = new[] { -1, 0, 1, 2, 0, 4, 5 };
        var leftTarget = new Vector3(-1f, 1.3f, 0.4f);
        var rightTarget = new Vector3(1f, 1.3f, 0.4f);

        var pose = new SkeletalPoseSolver();
        pose.Compose(locals, parents);

        Assert.True(pose.SolveFabrik(new[] { 1, 2, 3 }, leftTarget, iterations: 16));
        Assert.True(pose.SolveFabrik(new[] { 4, 5, 6 }, rightTarget, iterations: 16));

        pose.WriteLocals();

        Matrix4x4[] model = SkeletalIk.ComposeModel(locals, parents);
        Assert.True(Vector3.Distance(model[3].Translation, leftTarget) < 0.01f,
            $"left hand {model[3].Translation} did not reach {leftTarget}");
        Assert.True(Vector3.Distance(model[6].Translation, rightTarget) < 0.01f,
            $"right hand {model[6].Translation} did not reach {rightTarget}");
    }

    [Fact]
    public void PoseSolverMatchesTheSingleShotSolver()
    {
        var single = FourBoneLocals();
        var batched = FourBoneLocals();
        var target = new Vector3(1f, 1.4f, 0.6f);

        SkeletalIk.SolveFabrik(single, FourBoneParents, FourBoneChain, target, iterations: 16);

        var pose = new SkeletalPoseSolver();
        pose.Compose(batched, FourBoneParents);
        pose.SolveFabrik(FourBoneChain, target, iterations: 16);
        pose.WriteLocals();

        Matrix4x4[] expected = SkeletalIk.ComposeModel(single, FourBoneParents);
        Matrix4x4[] actual = SkeletalIk.ComposeModel(batched, FourBoneParents);

        for (int i = 0; i < expected.Length; i++)
        {
            Assert.True(
                Vector3.Distance(expected[i].Translation, actual[i].Translation) < 1e-4f,
                $"bone {i} diverged: {expected[i].Translation} vs {actual[i].Translation}");
        }
    }

    [Fact]
    public void PoseSolverSkipsMalformedChains()
    {
        var locals = ThreeBoneLocals();
        Matrix4x4[] before = SkeletalIk.ComposeModel(locals, ThreeBoneParents);

        var pose = new SkeletalPoseSolver();
        pose.Compose(locals, ThreeBoneParents);

        Assert.False(pose.SolveFabrik(new[] { 0, 2, 1 }, new Vector3(2f, 0f, 0f)));
        Assert.False(pose.SolveTwoBone(new[] { 0, 1 }, new Vector3(2f, 0f, 0f), Vector3.UnitZ));
        Assert.False(pose.SolveCcd(new[] { 0, 9 }, new Vector3(2f, 0f, 0f)));

        pose.WriteLocals();

        Matrix4x4[] after = SkeletalIk.ComposeModel(locals, ThreeBoneParents);
        Assert.True(Vector3.Distance(before[2].Translation, after[2].Translation) < 1e-5f);
    }

    [Fact]
    public void BonePositionMatchesComposedModel()
    {
        var locals = ThreeBoneLocals();
        Matrix4x4[] model = SkeletalIk.ComposeModel(locals, ThreeBoneParents);

        Assert.Equal(model[2].Translation, SkeletalIk.BonePosition(locals, ThreeBoneParents, 2));
    }
}
