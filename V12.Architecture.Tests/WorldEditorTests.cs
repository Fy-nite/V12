using System.Numerics;
using V12.Basic.Commands;
using V12.Basic.Tools;
using V12.Core;
using V12.Core.Core.Interfaces;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The world editor is a normal ITool: select, move, rotate, scale, spawn and
/// delete all go through the shared selection and command history. These tests
/// exercise the tool directly, without a laser or a renderer.
/// </summary>
public sealed class WorldEditorTests
{
    private static (GameRoot Root, World World, Element Player, Element Target,
        SelectionService Selection, CommandHistory History, WorldEditorTool Tool) CreateEditor()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("EditWorld");

        var player = new Element("Player");
        world.AddElement(player);

        var target = new Element("Target");
        world.AddElement(target);

        var selection = new SelectionService();
        var history = new CommandHistory();
        root.Registry.Register("SelectionService", selection);
        root.Registry.Register("CommandHistory", history);

        var tool = new WorldEditorTool();
        tool.Enter(Context(root, player));

        return (root, world, player, target, selection, history, tool);
    }

    private static ToolContext Context(
        GameRoot root,
        IWorldElement owner,
        IWorldElement? hit = null,
        Vector3 point = default,
        bool primary = false)
    {
        var toolHit = hit == null
            ? default
            : new ToolHit
            {
                HasHit = true,
                Element = hit,
                Point = point,
                Normal = Vector3.UnitY,
            };

        return new ToolContext(root, owner, null, null, toolHit, 0.1f, primary, false, false);
    }

    [Fact]
    public void SelectPicksTheHitElement()
    {
        var (root, _, player, target, selection, _, tool) = CreateEditor();
        tool.Mode = WorldEditMode.Select;

        tool.Primary(Context(root, player, target));

        Assert.Same(target, selection.Selected);
    }

    [Fact]
    public void DeleteRemovesAndUndoRestores()
    {
        var (root, world, player, target, selection, history, tool) = CreateEditor();
        selection.Select(target);
        tool.Mode = WorldEditMode.Delete;

        tool.Primary(Context(root, player, target));

        Assert.DoesNotContain(target, world.Root);
        Assert.Null(selection.Selected);

        Assert.True(history.Undo(world));
        Assert.Contains(target, world.Root);
    }

    [Fact]
    public void SpawnCreatesAndUndoRemoves()
    {
        var (root, world, player, _, selection, history, tool) = CreateEditor();
        tool.Mode = WorldEditMode.Spawn;

        int before = world.Root.Count;
        tool.Primary(Context(root, player, player, new Vector3(0f, 0f, 0f)));

        Assert.Equal(before + 1, world.Root.Count);
        Assert.NotNull(selection.Selected);

        Assert.True(history.Undo(world));
        Assert.Equal(before, world.Root.Count);
    }

    [Fact]
    public void MovePreviewsAndCommitsOneCommandOnRelease()
    {
        var (root, world, player, target, selection, history, tool) = CreateEditor();
        selection.Select(target);
        tool.Mode = WorldEditMode.Move;

        tool.Tick(Context(root, player, target, Vector3.Zero, primary: true), 0.1f);
        tool.Tick(Context(root, player, target, new Vector3(1f, 0f, 0f), primary: true), 0.1f);

        Assert.Equal(1f, target.LocalTransform.Position.X, 3);

        tool.Tick(Context(root, player, target, new Vector3(1f, 0f, 0f), primary: false), 0.1f);

        Assert.True(history.CanUndo);
        Assert.True(history.Undo(world));
        Assert.Equal(0f, target.LocalTransform.Position.X, 3);
    }

    [Fact]
    public void RotatePushesATransformCommand()
    {
        var (root, world, player, target, selection, history, tool) = CreateEditor();
        selection.Select(target);
        tool.Mode = WorldEditMode.Rotate;

        tool.Primary(Context(root, player, target));

        Assert.NotEqual(Quaternion.Identity, target.LocalTransform.Rotation);

        Assert.True(history.Undo(world));
        Assert.Equal(Quaternion.Identity, target.LocalTransform.Rotation);
    }

    [Fact]
    public void CommandHistoryRedoes()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("HistoryWorld");
        var element = new Element("Thing");
        world.AddElement(element);

        var before = element.LocalTransform;
        var after = before;
        after.Position = new Vector3(2f, 0f, 0f);

        var history = new CommandHistory();
        history.Execute(new TransformCommand(element, before, after), world);
        Assert.Equal(2f, element.LocalTransform.Position.X, 3);

        Assert.True(history.Undo(world));
        Assert.Equal(0f, element.LocalTransform.Position.X, 3);

        Assert.True(history.Redo(world));
        Assert.Equal(2f, element.LocalTransform.Position.X, 3);
    }
}
