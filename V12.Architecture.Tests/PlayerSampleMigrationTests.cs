using System;
using System.IO;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Core;
using V12.Core.Interfaces.Physics;
using V12.WorldML;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Guards the PhysicsPlayground migration: the player body is a dynamic capsule
/// driven by the shared rig, and the floor rig carries the camera through the
/// view rig. The legacy motor and locomotion must not come back.
/// </summary>
public sealed class PlayerSampleMigrationTests
{
    [Fact]
    public void PhysicsPlaygroundPlayerUsesTheSharedRig()
    {
        var path = Path.Combine(
            RepoRoot(), "V12-Samples", "PhysicsPlayground", "Scenes", "Main.worldml");

        var world = (Element)new WorldMLParser().Parse(File.ReadAllText(path));

        var body = world.FindChildByNameRecursive("PlayerBody");
        Assert.NotNull(body);

        var rig = body!.GetComponent<PlayerRigComponent>();
        Assert.NotNull(rig);
        Assert.True(rig!.PhysicsBody);
        Assert.True(rig.Walk);
        Assert.True(rig.AutoInput);

        Assert.Null(body.GetComponent<LocomotionComponent>());

        var physics = body.GetComponent<PhysicsBodyComponent>();
        Assert.NotNull(physics);
        Assert.Equal(PhysicsBodyType.Dynamic, physics!.BodyType);
        Assert.True(physics.GroundProbeDistance > 0f,
            "a dynamic capsule needs a ground probe to jump");

        var player = world.FindChildByNameRecursive("Player");
        Assert.NotNull(player);
        Assert.NotNull(player!.GetComponent<PlayerViewRigComponent>());
        Assert.Null(player.GetComponent<PlayerMotorComponent>());
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "V12-Monorepo.slnx")))
            directory = directory.Parent;

        return directory?.FullName
               ?? throw new InvalidOperationException("Could not find the repository root.");
    }
}
