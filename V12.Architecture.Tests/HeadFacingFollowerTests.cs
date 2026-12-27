using System;
using V12.Basic.Player;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// XR body facing: a comfort cone keeps the body still for small left/right
/// looks and turns it to keep the head inside the cone once the look exceeds it.
/// </summary>
public sealed class HeadFacingFollowerTests
{
    private const float Deg = MathF.PI / 180f;

    [Fact]
    public void Follow_InsideDeadzone_LeavesTheBodyStill()
    {
        var follower = new HeadFacingFollower { DeadzoneDegrees = 30f, FollowDegreesPerSecond = 180f };
        for (int i = 0; i < 60; i++)
        {
            float offset = follower.Follow(25f * Deg, 1f / 60f);
            Assert.Equal(0f, offset, 5);
        }

        for (int i = 0; i < 60; i++)
            Assert.Equal(0f, follower.Follow(-29f * Deg, 1f / 60f), 5);
    }

    [Fact]
    public void Follow_PastDeadzone_TurnsTheBodyToTheConeEdgeInBothDirections()
    {
        var follower = new HeadFacingFollower { DeadzoneDegrees = 30f, FollowDegreesPerSecond = 180f };
        for (int i = 0; i < 30; i++)
            follower.Follow(65f * Deg, 1f / 60f);

        Assert.InRange(HeadFacingFollower.WrapAngle(follower.OffsetYaw - 35f * Deg), -1e-4f, 1e-4f);

        follower.Reset();
        for (int i = 0; i < 30; i++)
            follower.Follow(-65f * Deg, 1f / 60f);

        Assert.InRange(HeadFacingFollower.WrapAngle(follower.OffsetYaw + 35f * Deg), -1e-4f, 1e-4f);
    }

    [Fact]
    public void Follow_RateLimitsTheCatchUp()
    {
        var follower = new HeadFacingFollower { DeadzoneDegrees = 30f, FollowDegreesPerSecond = 90f };
        // 90 deg/s for 0.1 s = 9 deg of catch-up, well short of the 60 deg target.
        float offset = follower.Follow(90f * Deg, 0.1f);
        Assert.InRange(HeadFacingFollower.WrapAngle(offset - 9f * Deg), -1e-4f, 1e-4f);
    }

    [Fact]
    public void Follow_KeepsTrackingAsTheHeadKeepsTurningPastTheCone()
    {
        var follower = new HeadFacingFollower { DeadzoneDegrees = 30f, FollowDegreesPerSecond = 360f };
        for (int i = 0; i < 30; i++)
            follower.Follow(40f * Deg, 1f / 60f);
        Assert.InRange(HeadFacingFollower.WrapAngle(follower.OffsetYaw - 10f * Deg), -1e-4f, 1e-4f);

        for (int i = 0; i < 30; i++)
            follower.Follow(50f * Deg, 1f / 60f);
        Assert.InRange(HeadFacingFollower.WrapAngle(follower.OffsetYaw - 20f * Deg), -1e-4f, 1e-4f);

        // Turning back inside the cone keeps the body where it is.
        for (int i = 0; i < 30; i++)
            follower.Follow(25f * Deg, 1f / 60f);
        Assert.InRange(HeadFacingFollower.WrapAngle(follower.OffsetYaw - 20f * Deg), -1e-4f, 1e-4f);
    }

    [Fact]
    public void Follow_AcrossPi_TakesTheShortWayAround()
    {
        var follower = new HeadFacingFollower { DeadzoneDegrees = 30f, FollowDegreesPerSecond = 360f };
        for (int i = 0; i < 120; i++)
            follower.Follow(175f * Deg, 1f / 60f);
        Assert.InRange(HeadFacingFollower.WrapAngle(follower.OffsetYaw - 145f * Deg), -1e-3f, 1e-3f);

        // Moving the head 10 deg further left across the +-180 seam must turn
        // the body 10 deg further left, not swing it all the way back.
        for (int i = 0; i < 20; i++)
            follower.Follow(-175f * Deg, 1f / 60f);
        Assert.InRange(HeadFacingFollower.WrapAngle(follower.OffsetYaw - 155f * Deg), -1e-3f, 1e-3f);
    }

    [Fact]
    public void Recenter_BringsTheBodyBackToTheRigHeadingAtTheFollowRate()
    {
        var follower = new HeadFacingFollower { DeadzoneDegrees = 30f, FollowDegreesPerSecond = 180f };
        for (int i = 0; i < 60; i++)
            follower.Follow(90f * Deg, 1f / 60f);
        Assert.InRange(HeadFacingFollower.WrapAngle(follower.OffsetYaw - 60f * Deg), -1e-3f, 1e-3f);

        float afterOneFrame = follower.Recenter(1f / 60f);
        Assert.InRange(HeadFacingFollower.WrapAngle(afterOneFrame - 57f * Deg), -1e-3f, 1e-3f);

        for (int i = 0; i < 60; i++)
            follower.Recenter(1f / 60f);
        Assert.InRange(MathF.Abs(follower.OffsetYaw), 0f, 1e-5f);
    }
}
