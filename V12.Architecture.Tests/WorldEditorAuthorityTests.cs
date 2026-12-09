using System;
using System.Numerics;
using V12.Basic.Commands;
using V12.Basic.Tools;
using V12.Core;
using V12.Core.Core.Interfaces;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The editor is allowed to edit what the local user simulates. A remote
/// element owned by another player must be rejected, and the gizmo must not
/// invite an edit that cannot be applied.
/// </summary>
public sealed class WorldEditorAuthorityTests
{
    private static (GameRoot Root, World World, Element Player, Element Target,
        SelectionService Selection, CommandHistory History, WorldEditorTool Tool) CreateEditor(
        bool targetIsLocal)
    {
        var root = new GameRoot();
        var world = root.CreateWorld("AuthorityWorld");
        var session = root.FindWorldSession(world)!;
        session.Authority = WorldAuthority.Remote;
        session.LocalPlayerId = 7;

        var player = new Element("Player") { Uid = Guid.NewGuid() };
        var target = new Element("Target") { Uid = Guid.NewGuid() };
        world.AddElement(player);
        world.AddElement(target);

        session.Authorities.Assign(world, player, 7);
        session.Authorities.Assign(world, target, targetIsLocal ? 7 : 42);

        var selection = new SelectionService();
        var history = new CommandHistory();
        root.Registry.Register("SelectionService", selection);
        root.Registry.Register("CommandHistory", history);

        var tool = new WorldEditorTool();
        var context = Context(root, player, target, Vector3.Zero, primary: false);
        tool.Enter(context);
        selection.Select(target);

        return (root, world, player, target, selection, history, tool);
    }

    private static ToolContext Context(
        GameRoot root,
        IWorldElement owner,
        IWorldElement? hit,
        Vector3 point,
        bool primary)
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
    public void RemoteElementEditsAreRejected()
    {
        var (root, world, player, target, _, history, tool) = CreateEditor(targetIsLocal: false);
        var before = target.LocalTransform;
        var context = Context(root, player, target, Vector3.Zero, primary: true);

        tool.Mode = WorldEditMode.Rotate;
        tool.Primary(context);

        Assert.Equal(before.Rotation, target.LocalTransform.Rotation);
        Assert.False(history.CanUndo);

        tool.Mode = WorldEditMode.Scale;
        tool.Primary(context);

        Assert.Equal(before.Scale, target.LocalTransform.Scale);
        Assert.False(history.CanUndo);

        tool.Mode = WorldEditMode.Move;
        tool.Tick(context, 0.1f);

        Assert.Equal(before.Position, target.LocalTransform.Position);
        Assert.False(history.CanUndo);

        tool.Mode = WorldEditMode.Delete;
        tool.Primary(context);

        Assert.Contains(target, world.Root);
        Assert.False(history.CanUndo);
    }

    [Fact]
    public void LocallySimulatedElementEditsAreAllowed()
    {
        var (root, world, player, target, _, history, tool) = CreateEditor(targetIsLocal: true);
        var before = target.LocalTransform;
        var context = Context(root, player, target, Vector3.Zero, primary: true);

        tool.Mode = WorldEditMode.Rotate;
        tool.Primary(context);

        Assert.NotEqual(before.Rotation, target.LocalTransform.Rotation);
        Assert.True(history.CanUndo);

        tool.Mode = WorldEditMode.Delete;
        tool.Primary(context);

        Assert.DoesNotContain(target, world.Root);

        Assert.True(history.Undo(world));
        Assert.Contains(target, world.Root);
    }

    [Fact]
    public void GizmoHidesForRemoteSelectionAndShowsForLocalSelection()
    {
        var (root, _, player, target, selection, _, tool) = CreateEditor(targetIsLocal: false);
        var gizmo = new GizmoComponent();
        player.AddComponent(gizmo);
        selection.Select(target);

        tool.Mode = WorldEditMode.Move;
        tool.Tick(Context(root, player, target, Vector3.Zero, primary: false), 0.1f);

        Assert.Null(gizmo.Target);
        Assert.False(gizmo.Root!.Active);

        var session = root.FindWorldSession(root.SelectedWorld!)!;
        session.Authorities.Assign(root.SelectedWorld!, target, 7);

        tool.Tick(Context(root, player, target, Vector3.Zero, primary: false), 0.1f);

        Assert.Same(target, gizmo.Target);
        Assert.True(gizmo.Root.Active);
    }
}
