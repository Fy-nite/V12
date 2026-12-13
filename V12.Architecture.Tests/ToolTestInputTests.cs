using System;
using System.IO;
using System.Numerics;
using V12.Basic.Tools;
using V12.Core;
using V12.Core.Input;
using V12.WorldML;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The tool demo's mode keys, end to end: a raw digit edge through
/// <see cref="InputService"/>, the controller's <see cref="InputActionMap"/>, and
/// the world-editor mode. This is the case that caught a controller reading
/// GetButtonDown without pumping the map, which reports no edges at all.
/// </summary>
public sealed class ToolTestInputTests
{
    [Fact]
    public void DigitKeySwitchesTheWorldEditorMode()
    {
        var root = new GameRoot();
        // Load the sample assembly the way the host does: the WorldML parser only
        // resolves component types from assemblies that are already loaded.
        root.LoadGamepacksFromAssembly(typeof(ToolTest.ToolTestGamePack).Assembly);
        root.Initialize();

        var path = Path.Combine(
            RepoRoot(), "V12-Samples", "ToolTest", "Scenes", "Main.worldml");
        var contents = (Element)new WorldMLParser().Parse(File.ReadAllText(path));
        var world = new World("ToolTest") { TickingEnabled = true };
        world.AddElement(contents);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            for (int i = 0; i < 5; i++)
                root.FixedUpdate(1f / 60f);

            var player = contents.FindChildByNameRecursive("Player");
            var editor = player!.GetComponent<ToolComponent>()?.Tool as WorldEditorTool;
            Assert.NotNull(editor);
            Assert.Equal(WorldEditMode.Select, editor!.Mode);

            var input = GameRoot.Instance?.Registry.Get<InputService>();
            Assert.NotNull(input);

            input!.SendEvent(new InputEvent
            {
                Type = InputEventType.ButtonDown,
                Name = "D2",
                Key = InputKey.D2,
                Value = 1f,
                IsPressed = true,
            });

            root.FixedUpdate(1f / 60f);

            input.SendEvent(new InputEvent
            {
                Type = InputEventType.ButtonUp,
                Name = "D2",
                Key = InputKey.D2,
                Value = 0f,
                IsPressed = false,
            });

            root.FixedUpdate(1f / 60f);

            Assert.Equal(WorldEditMode.Move, editor.Mode);
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    /// <summary>
    /// The demo's real mouse path: a mouse_dx axis through InputService turns the
    /// player element (and therefore the camera child). This is the bug where
    /// pitch worked but yaw did not, because only the element carries yaw.
    /// </summary>
    [Fact]
    public void MouseLookTurnsThePlayerInTheDemo()
    {
        var (root, contents, session) = OpenDemo();
        try
        {
            for (int i = 0; i < 5; i++)
                root.FixedUpdate(1f / 60f);

            var player = contents.FindChildByNameRecursive("Player");
            Assert.NotNull(player);

            var before = Vector3.Transform(-Vector3.UnitZ, player!.LocalTransform.Rotation);

            var input = GameRoot.Instance?.Registry.Get<InputService>();
            Assert.NotNull(input);

            input!.SendEvent(new InputEvent
            {
                Type = InputEventType.Axis,
                Name = "mouse_dx",
                Value = 400f,
            });

            root.FixedUpdate(1f / 60f);

            var after = Vector3.Transform(-Vector3.UnitZ, player.LocalTransform.Rotation);
            Assert.True(Vector3.Dot(before, after) < 0.99f,
                $"mouse look should yaw the player, before={before} after={after}");
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    /// <summary>
    /// The aim ray starts inside the player's capsule, so every consumer must
    /// exclude the player's own body. This presses the button under the crosshair
    /// and also asserts the laser is not stuck on the player.
    /// </summary>
    [Fact]
    public void InteractPressesTheButtonUnderTheCrosshair()
    {
        var (root, contents, session) = OpenDemo();
        try
        {
            // Let the player land: the demo's buttons are at eye height, and a
            // camera still falling casts above them.
            for (int i = 0; i < 60; i++)
                root.FixedUpdate(1f / 60f);

            var player = contents.FindChildByNameRecursive("Player");
            Assert.NotNull(player);

            var laser = player!.GetComponent<LaserComponent>();
            Assert.NotNull(laser);
            Assert.True(laser!.HasHit, "the laser should be hitting the wall panel");
            Assert.NotEqual("Player", laser.Hit.Element?.Name);

            var button = contents.FindChildByNameRecursive("Button_Orange")
                ?.GetComponent<V12.Components.ButtonComponent>();
            Assert.NotNull(button);

            var input = GameRoot.Instance?.Registry.Get<InputService>();
            Assert.NotNull(input);

            input!.SendEvent(new InputEvent
            {
                Type = InputEventType.ButtonDown,
                Name = "interact",
                Value = 1f,
                IsPressed = true,
            });

            root.FixedUpdate(1f / 60f);

            Assert.True(button!.Pressed,
                "the crosshair is on the orange button, so interact should press it");
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    private static (GameRoot Root, Element Contents, WorldSession Session) OpenDemo()
    {
        var root = new GameRoot();
        root.LoadGamepacksFromAssembly(typeof(ToolTest.ToolTestGamePack).Assembly);
        root.Initialize();

        var path = Path.Combine(
            RepoRoot(), "V12-Samples", "ToolTest", "Scenes", "Main.worldml");
        var contents = (Element)new WorldMLParser().Parse(File.ReadAllText(path));
        var world = new World("ToolTest") { TickingEnabled = true };
        world.AddElement(contents);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        return (root, contents, session);
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "V12-Monorepo.slnx")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
