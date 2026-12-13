using System;
using System.Numerics;
using V12.Basic.Player;
using V12.Basic.Tools;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The aim port: one ray for the laser, tools, grabbers, buttons and pickups,
/// resolved from the player tree. Desktop uses the camera child, XR uses the
/// tracked hand, and both see the parent group's transform because the elements
/// live under it.
/// </summary>
public sealed class PlayerAimTests
{
    [Fact]
    public void DesktopAim_UsesTheCameraChild()
    {
        var player = new Element("Player");
        player.LocalTransform = new TRS(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One);

        var camera = new Element("DesktopCamera");
        camera.LocalTransform = new TRS(
            new Vector3(0f, 0.6f, 0f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f),
            Vector3.One);
        camera.AddComponent(new CameraComponent());
        player.AddChild(camera);

        var aim = ToolAim.PlayerAim(player, xr: false);

        Assert.Same(camera, aim.Source);
        Assert.Equal(0f, aim.Origin.X, 3);
        Assert.Equal(1.6f, aim.Origin.Y, 3);
        // Yaw +90 maps the engine's -Z forward to -X.
        Assert.Equal(-1f, aim.Direction.X, 3);
        Assert.True(MathF.Abs(aim.Direction.Length() - 1f) < 1e-4f);
    }

    [Fact]
    public void XrAim_UsesTheTrackedHand()
    {
        var player = new Element("Player");
        var xrRoot = new Element("XRRig");
        xrRoot.LocalTransform = new TRS(new Vector3(0f, -0.9f, 0f), Quaternion.Identity, Vector3.One);
        player.AddChild(xrRoot);

        var hand = new Element("RightHand");
        hand.AddComponent(new XRHandComponent { Side = HandSide.Right });
        hand.LocalTransform = new TRS(
            new Vector3(0.2f, 1.2f, 0.3f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f),
            Vector3.One);
        xrRoot.AddChild(hand);

        var aim = ToolAim.PlayerAim(player, xr: true);

        Assert.Same(hand, aim.Source);
        Assert.Equal(0.2f, aim.Origin.X, 3);
        Assert.Equal(0.3f, aim.Origin.Y, 3);   // -0.9 rig offset + 1.2 hand height
        Assert.Equal(0.3f, aim.Origin.Z, 3);
        Assert.Equal(-1f, aim.Direction.X, 3);
    }

    /// <summary>
    /// A player under a moved and rotated group aims where its camera is drawn,
    /// which is the whole reason the tree can be nested.
    /// </summary>
    [Fact]
    public void Aim_FollowsANestedGroup()
    {
        var group = new Element("Planets");
        group.LocalTransform = new TRS(
            new Vector3(10f, 0f, 0f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
            Vector3.One);

        var player = new Element("Player");
        player.LocalTransform = new TRS(new Vector3(0f, 5f, 0f), Quaternion.Identity, Vector3.One);
        group.AddChild(player);

        var camera = new Element("DesktopCamera");
        camera.LocalTransform = new TRS(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One);
        camera.AddComponent(new CameraComponent());
        player.AddChild(camera);

        var aim = ToolAim.PlayerAim(player, xr: false);

        // Local (0,6,0) under a Z-90 group at x=10 is world (4,0,0).
        Assert.Equal(4f, aim.Origin.X, 3);
        Assert.Equal(0f, aim.Origin.Y, 3);
        // A Z rotation leaves the engine's -Z forward alone.
        Assert.Equal(-1f, aim.Direction.Z, 3);
    }

    [Fact]
    public void Aim_FallsBackToThePlayerForward()
    {
        var player = new Element("Player");
        player.LocalTransform = new TRS(new Vector3(3f, 2f, 1f), Quaternion.Identity, Vector3.One);

        var aim = ToolAim.PlayerAim(player, xr: false);

        Assert.Same(player, aim.Source);
        Assert.Equal(new Vector3(3f, 2f, 1f), aim.Origin);
        Assert.Equal(-Vector3.UnitZ, aim.Direction);
    }

    /// <summary>
    /// The camera search is scoped to the player subtree first. A second camera
    /// in the same scene (a spectator view) must not steal the aim.
    /// </summary>
    [Fact]
    public void Aim_PrefersThePlayersOwnCameraOverTheSceneCamera()
    {
        var world = new World("AimScope");

        var spectator = new Element("SpectatorCamera");
        spectator.LocalTransform = new TRS(new Vector3(0f, 50f, 0f), Quaternion.Identity, Vector3.One);
        spectator.AddComponent(new CameraComponent());
        world.AddElement(spectator);

        var player = new Element("Player");
        player.LocalTransform = new TRS(new Vector3(1f, 2f, 3f), Quaternion.Identity, Vector3.One);
        world.AddElement(player);

        var camera = new Element("DesktopCamera");
        camera.AddComponent(new CameraComponent());
        // CameraComponent seeds (0,1.7,0) at attach when the element is at the
        // origin, so place it afterwards to test the aim rather than the default.
        camera.LocalTransform = new TRS(Vector3.Zero, Quaternion.Identity, Vector3.One);
        player.AddChild(camera);

        var aim = ToolAim.PlayerAim(player, xr: false);

        Assert.Same(camera, aim.Source);
        Assert.Equal(2f, aim.Origin.Y, 3);
    }
}
