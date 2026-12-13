using System;
using System.IO;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Basic.Tools;
using V12.Components;
using V12.Core;
using V12.Core.Interfaces.Physics;
using V12.WorldML;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Guards the PhysicsPlayground migration: the player is one authored tree, with
/// the shared rig on the physics body element and the camera/XR origin as its
/// children. The legacy motor and locomotion must not come back.
/// </summary>
public sealed class PlayerSampleMigrationTests
{
    [Fact]
    public void PhysicsPlaygroundPlayerIsOneRigTree()
    {
        var path = Path.Combine(
            RepoRoot(), "V12-Samples", "PhysicsPlayground", "Scenes", "Main.worldml");

        var world = (Element)new WorldMLParser().Parse(File.ReadAllText(path));

        // One element: the body, the rig and the view rig live together.
        var player = world.FindChildByNameRecursive("Player");
        Assert.NotNull(player);
        Assert.Null(world.FindChildByNameRecursive("PlayerBody"));

        var rig = player!.GetComponent<PlayerRigComponent>();
        Assert.NotNull(rig);
        Assert.True(rig!.PhysicsBody);
        Assert.True(rig.Walk);
        Assert.True(rig.AutoInput);

        Assert.Null(player.GetComponent<LocomotionComponent>());

        var physics = player.GetComponent<PhysicsBodyComponent>();
        Assert.NotNull(physics);
        Assert.Equal(PhysicsBodyType.Dynamic, physics!.BodyType);
        Assert.True(physics.GroundProbeDistance > 0f,
            "a dynamic capsule needs a ground probe to jump");

        var view = player.GetComponent<PlayerViewRigComponent>();
        Assert.NotNull(view);
        Assert.True(view!.ChildrenFollow, "the migrated player tree places its camera as a child");

        // The camera and XR origin are children of the body, not siblings.
        var camera = player.FindChildByNameRecursive("DesktopCamera");
        Assert.NotNull(camera);
        Assert.Equal(player, camera!.Parent);

        var xr = player.FindChildByNameRecursive("XRRig");
        Assert.NotNull(xr);
        Assert.Equal(player, xr!.Parent);
    }

    /// <summary>
    /// The tool demo is the aim-port fixture: a player tree with a laser and the
    /// world-editor tool, and buttons that only work if ButtonSystem resolves the
    /// rig and aims through it.
    /// </summary>
    [Fact]
    public void ToolTestSampleAuthorsTheToolTree()
    {
        var path = Path.Combine(
            RepoRoot(), "V12-Samples", "ToolTest", "Scenes", "Main.worldml");

        var world = (Element)new WorldMLParser().Parse(File.ReadAllText(path));

        var player = world.FindChildByNameRecursive("Player");
        Assert.NotNull(player);
        Assert.NotNull(player!.GetComponent<PlayerRigComponent>());

        var view = player.GetComponent<PlayerViewRigComponent>();
        Assert.NotNull(view);
        Assert.True(view!.ChildrenFollow);

        Assert.NotNull(player.GetComponent<LaserComponent>());
        Assert.NotNull(player.GetComponent<ToolComponent>());
        Assert.NotNull(player.FindChildByNameRecursive("DesktopCamera"));

        foreach (string name in new[] { "Button_Blue", "Button_Orange", "Button_Green" })
        {
            var button = world.FindChildByNameRecursive(name);
            Assert.NotNull(button);
            Assert.NotNull(button!.GetComponent<V12.Components.ButtonComponent>());
            Assert.NotNull(button.GetComponent<ColliderComponent>());
            Assert.NotNull(button.GetComponent<PhysicsBodyComponent>());
        }
    }

    /// <summary>
    /// Instantiates the demo and ticks it: the tool factory builds the world
    /// editor, the laser runs, and the player lands on the floor. This catches a
    /// scene that parses but cannot actually run.
    /// </summary>
    [Fact]
    public void ToolTestSampleInstantiatesAndArmsTheTool()
    {
        var path = Path.Combine(
            RepoRoot(), "V12-Samples", "ToolTest", "Scenes", "Main.worldml");

        var root = new GameRoot();
        // Load the gamepack so the sample's component types are registered the way
        // the host does it; a referenced assembly is not a loaded one.
        root.LoadGamepacksFromAssembly(typeof(ToolTest.ToolTestGamePack).Assembly);
        root.Initialize();

        var contents = (Element)new WorldMLParser().Parse(File.ReadAllText(path));
        var world = new World("ToolTest") { TickingEnabled = true };
        world.AddElement(contents);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            for (int i = 0; i < 20; i++)
                root.FixedUpdate(1f / 60f);

            var player = contents.FindChildByNameRecursive("Player");
            Assert.NotNull(player);

            var tool = player!.GetComponent<ToolComponent>();
            Assert.NotNull(tool);
            Assert.NotNull(tool!.Tool);            // "world-editor" built by the factory
            Assert.Equal("world-editor", tool.Tool!.Name);

            var laser = player.GetComponent<LaserComponent>();
            Assert.NotNull(laser);
            Assert.True(laser!.Origin.LengthSquared() > 0f,
                "the laser should have a world origin after a tick");

            var body = player.GetComponent<PhysicsBodyComponent>();
            Assert.NotNull(body?.Body);
            Assert.True(body!.Body!.Position.Y < 1.2f,
                $"the player should have dropped to the floor, y={body.Body.Position.Y:F2}");
        }
        finally
        {
            root.CloseWorld(session);
        }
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
