using System.Numerics;
using V12.Basic.Commands;
using V12.Basic.Tools;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The gizmo is a world-space handle set. Only the active mode is visible, it
/// follows the selected target, and the world editor drives both mode and
/// target on every tick.
/// </summary>
public sealed class GizmoTests
{
    private static (GameRoot Root, World World, Element Player, Element Target, GizmoComponent Gizmo) CreateGizmo()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("GizmoWorld");

        var player = new Element("Player");
        world.AddElement(player);

        var target = new Element("Target");
        target.LocalTransform = new TRS(new Vector3(2f, 1f, 3f), Quaternion.Identity, Vector3.One);
        world.AddElement(target);

        var gizmo = new GizmoComponent();
        player.AddComponent(gizmo);

        return (root, world, player, target, gizmo);
    }

    [Fact]
    public void GizmoShowsOnlyTheActiveMode()
    {
        var (_, _, _, target, gizmo) = CreateGizmo();

        gizmo.SetTarget(target);
        gizmo.SetMode(GizmoMode.Move);
        gizmo.Update(0.1f);

        Assert.True(gizmo.Root!.Active);
        Assert.True(gizmo.MoveHandles!.Active);
        Assert.False(gizmo.RotateHandles!.Active);
        Assert.False(gizmo.ScaleHandles!.Active);

        gizmo.SetMode(GizmoMode.Rotate);
        gizmo.Update(0.1f);

        Assert.False(gizmo.MoveHandles.Active);
        Assert.True(gizmo.RotateHandles.Active);
        Assert.False(gizmo.ScaleHandles.Active);

        gizmo.SetMode(GizmoMode.Scale);
        gizmo.Update(0.1f);

        Assert.False(gizmo.MoveHandles.Active);
        Assert.False(gizmo.RotateHandles.Active);
        Assert.True(gizmo.ScaleHandles.Active);

        gizmo.SetMode(GizmoMode.None);
        Assert.False(gizmo.Root.Active);

        gizmo.SetMode(GizmoMode.Move);
        gizmo.SetTarget(null);
        Assert.False(gizmo.Root.Active);
    }

    [Fact]
    public void GizmoFollowsTheSelectedTarget()
    {
        var (_, _, _, target, gizmo) = CreateGizmo();

        gizmo.SetTarget(target);
        gizmo.SetMode(GizmoMode.Move);
        gizmo.Update(0.1f);

        Assert.Equal(2f, gizmo.Root!.LocalTransform.Position.X, 3);
        Assert.Equal(1f, gizmo.Root.LocalTransform.Position.Y, 3);
        Assert.Equal(3f, gizmo.Root.LocalTransform.Position.Z, 3);
    }

    [Fact]
    public void WorldEditorDrivesGizmoModeAndTarget()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("EditorGizmoWorld");

        var player = new Element("Player");
        var target = new Element("Target");
        world.AddElement(player);
        world.AddElement(target);

        var gizmo = new GizmoComponent();
        player.AddComponent(gizmo);

        var selection = new SelectionService();
        var history = new CommandHistory();
        root.Registry.Register("SelectionService", selection);
        root.Registry.Register("CommandHistory", history);

        var tool = new WorldEditorTool();
        var context = new ToolContext(root, player, null, null, default, 0.1f, false, false, false);
        tool.Enter(context);

        selection.Select(target);

        tool.Mode = WorldEditMode.Move;
        tool.Tick(context, 0.1f);

        Assert.Equal(GizmoMode.Move, gizmo.Mode);
        Assert.Same(target, gizmo.Target);
        Assert.True(gizmo.MoveHandles!.Active);

        tool.Mode = WorldEditMode.Rotate;
        tool.Tick(context, 0.1f);

        Assert.Equal(GizmoMode.Rotate, gizmo.Mode);
        Assert.True(gizmo.RotateHandles!.Active);
        Assert.False(gizmo.MoveHandles.Active);

        tool.Mode = WorldEditMode.Scale;
        tool.Tick(context, 0.1f);

        Assert.Equal(GizmoMode.Scale, gizmo.Mode);
        Assert.True(gizmo.ScaleHandles!.Active);

        tool.Mode = WorldEditMode.Select;
        tool.Tick(context, 0.1f);

        Assert.Equal(GizmoMode.None, gizmo.Mode);
        Assert.False(gizmo.Root!.Active);
    }
}
