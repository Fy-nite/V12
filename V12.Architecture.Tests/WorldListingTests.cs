using System;
using System.Collections.Generic;
using System.Linq;
using V12.Core;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Local world listing, URI resolution, rename tracking and session events.
/// All listing/resolution APIs are pure reads: they never move or re-index
/// elements.
/// </summary>
public sealed class WorldListingTests
{
    [Fact]
    public void ListWorlds_ReportsOpenSessions_WithDistinctUrisAndPhysicsMasks()
    {
        var root = new GameRoot();
        var main = root.CreateWorld("Main");
        var overlay = new World("Overlay");
        var overlaySession = root.WorldManager.OpenWorld(overlay, focus: false);
        overlaySession.Pinned = true;

        var infos = root.ListWorlds();
        var mainInfo = infos.Single(i => i.WorldId == main.Id);
        var overlayInfo = infos.Single(i => i.WorldId == overlay.Id);

        Assert.Equal($"world://{main.Id:N}", mainInfo.Uri.ToString());
        Assert.Equal("world://Main", mainInfo.NameUri.ToString());
        Assert.True(mainInfo.IsFocused);
        Assert.True(mainInfo.Simulated);
        Assert.True(mainInfo.Visible);
        Assert.True(mainInfo.SyncEnabled);
        Assert.False(mainInfo.HasLink);

        Assert.Equal("world://Overlay", overlayInfo.NameUri.ToString());
        Assert.False(overlayInfo.IsFocused);
        Assert.True(overlayInfo.IsPinned);
        Assert.True(overlayInfo.Simulated);
        Assert.True(overlayInfo.Visible);

        var masks = new[]
        {
            mainInfo.PhysicsMask,
            overlayInfo.PhysicsMask,
            infos.Single(i => i.IsPersistent).PhysicsMask,
        };
        Assert.All(masks, mask => Assert.NotEqual(0u, mask));
        Assert.Equal(3, masks.Distinct().Count());

        // Unpinning the overlay returns it to the hidden policy (paused).
        overlaySession.Pinned = false;
        var paused = root.ListWorlds().Single(i => i.WorldId == overlay.Id);
        Assert.False(paused.Visible);
        Assert.False(paused.Simulated);
    }

    [Fact]
    public void Rename_UpdatesNameUri_KeepsIdUri_AndRaisesEvents()
    {
        var root = new GameRoot();
        var renamed = new List<(WorldSession Session, string OldName, string NewName)>();
        root.WorldManager.WorldRenamed += (session, oldName, newName) => renamed.Add((session, oldName, newName));

        var world = root.CreateWorld("OldName");
        var session = root.FindWorldSession(world)!;

        Assert.True(root.TryResolveWorldUri("world://OldName", out var resolved));
        Assert.Same(world, resolved);

        world.WorldName = "NewName";

        Assert.False(root.TryResolveWorldUri("world://OldName", out _));
        Assert.True(root.TryResolveWorldUri("world://NewName", out resolved));
        Assert.Same(world, resolved);
        Assert.True(root.TryResolveWorldUri($"world://{world.Id:N}", out resolved));
        Assert.Same(world, resolved);

        Assert.Equal("NewName", session.Descriptor.Name);
        var change = Assert.Single(renamed);
        Assert.Same(session, change.Session);
        Assert.Equal("OldName", change.OldName);
        Assert.Equal("NewName", change.NewName);

        var info = root.ListWorlds().Single(i => i.WorldId == world.Id);
        Assert.Equal("NewName", info.Name);
        Assert.Equal("world://NewName", info.NameUri.ToString());
        Assert.Equal($"world://{world.Id:N}", info.Uri.ToString());

        // Empty / whitespace names are rejected and keep the previous name.
        world.WorldName = "   ";
        Assert.Equal("NewName", world.WorldName);
        Assert.Single(renamed);
    }

    [Fact]
    public void ResolveUri_ReturnsElementAndOwningWorld_WithoutReparenting()
    {
        var root = new GameRoot();
        var worldA = root.CreateWorld("A");
        var worldB = root.CreateWorld("B");
        var element = new Element("Target") { Uid = Guid.NewGuid() };
        worldA.AddElement(element);

        Assert.True(root.TryResolveUri($"world://A/entity/{element.Id}", out var byId));
        Assert.Same(worldA, byId.World);
        Assert.Same(element, byId.Element);
        Assert.Equal($"world://A/entity/{element.Id}", byId.Uri.ToString());

        // Lookup from the focused world's point of view never drags the element
        // into the focused world.
        Assert.Same(worldB, root.SelectedWorld);
        Assert.Same(worldA, root.FindOwningWorld(element));
        Assert.Same(element, worldA.FindElementById(element.Id));
        Assert.DoesNotContain(element, worldB.Root);
        Assert.Null(element.Parent);
        Assert.Single(worldA.Root);

        // Uid form and the v12world:// alias resolve the same element.
        Assert.True(root.TryResolveUri($"v12world://{worldA.Id:N}/entity/{element.Uid:D}", out var byUid));
        Assert.Same(element, byUid.Element);
        Assert.Same(worldA, byUid.World);

        Assert.True(root.TryResolveWorldUri("world://@focused", out var focused));
        Assert.Same(worldB, focused);
        Assert.True(root.TryResolveWorldUri("world://@persistent", out var persistent));
        Assert.Same(root.PersistentWorld, persistent);

        Assert.False(root.TryResolveWorldUri("world://Nope", out _));
        Assert.False(root.TryResolveUri("world://A/entity/999999", out _));
        Assert.False(root.TryResolveUri("world://Nope/entity/1", out _));
    }

    [Fact]
    public void OpenCloseAndFocus_RaiseEvents_AndUpdateListing()
    {
        var root = new GameRoot();
        var opened = new List<WorldSession>();
        var closed = new List<WorldSession>();
        var focus = new List<WorldSession?>();
        root.WorldManager.WorldOpened += s => opened.Add(s);
        root.WorldManager.WorldClosed += s => closed.Add(s);
        root.WorldManager.FocusChanged += s => focus.Add(s);

        var world = new World("Main");
        var session = root.WorldManager.OpenWorld(world, focus: true);

        Assert.Contains(session, opened);
        Assert.Contains(session, focus);
        Assert.True(session.Applied.Visible);

        Assert.True(root.FocusSession(null));
        Assert.False(session.Applied.Visible);
        Assert.False(session.Applied.Simulated); // hidden policy is Paused by default
        Assert.Null(focus[^1]);

        var result = root.CloseWorld(session);
        Assert.Equal(WorldCloseResult.Closed, result);
        Assert.Contains(session, closed);
        Assert.DoesNotContain(root.ListWorlds(), i => i.WorldId == world.Id);
        Assert.False(root.TryResolveWorldUri("world://Main", out _));
    }
}
