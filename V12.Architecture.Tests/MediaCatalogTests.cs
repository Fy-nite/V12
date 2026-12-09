using System.Linq;
using V12.Basic.Launcher;
using V12.Core;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The shared MediaCatalog is the launcher's lore library. Media items publish
/// their metadata on attach, the codex reads that one catalog, and the launcher
/// save carries the unlock list across a restore.
/// </summary>
public sealed class MediaCatalogTests
{
    private static MediaEntry Entry(
        string id,
        string series = "",
        int order = 0,
        string label = "")
        => new()
        {
            MediaId = id,
            Series = series,
            Order = order,
            Label = label,
        };

    [Fact]
    public void CatalogSortsBySeriesThenOrderThenName()
    {
        var catalog = new MediaCatalog();

        catalog.Register(Entry("third", "Series B", 2, "Third"));
        catalog.Register(Entry("second", "Series A", 5, "Second"));
        catalog.Register(Entry("first", "Series A", 1, "First"));

        Assert.Equal(3, catalog.Count);
        Assert.Equal(
            new[] { "first", "second", "third" },
            catalog.All.Select(entry => entry.MediaId));
    }

    [Fact]
    public void CatalogReplacesDuplicateIdsAndUnregistersCaseInsensitively()
    {
        var catalog = new MediaCatalog();

        catalog.Register(Entry("cart-1", label: "Old"));
        catalog.Register(Entry("CART-1", label: "New"));

        Assert.Equal(1, catalog.Count);
        Assert.True(catalog.TryGet("cart-1", out var entry));
        Assert.Equal("New", entry.Label);

        Assert.True(catalog.Unregister("Cart-1"));
        Assert.False(catalog.Unregister("cart-1"));
        Assert.Equal(0, catalog.Count);
    }

    [Fact]
    public void CatalogIgnoresEntriesWithoutAnId()
    {
        var catalog = new MediaCatalog();

        catalog.Register(Entry(""));
        catalog.Register(Entry("   "));
        catalog.Register(Entry("kept"));

        Assert.Equal(1, catalog.Count);
        Assert.True(catalog.TryGet("kept", out _));
    }

    [Fact]
    public void MediaItemMapsMetadataAndPublishes()
    {
        var catalog = new MediaCatalog();
        var item = new MediaItemComponent
        {
            MediaId = "cart-1",
            Kind = MediaKind.Cartridge,
            Label = "Cartridge One",
            Pak = "Scramble-Studio",
            World = "MainPoint",
            Icon = "cartridge",
            Series = "Relics",
            Order = 3,
            LoreTitle = "Relic of the Twelve",
            LoreBody = "A cartridge that remembers a room.",
            Writable = true,
        };

        Assert.True(item.PublishTo(catalog));
        Assert.True(catalog.TryGet("cart-1", out var entry));

        Assert.Equal(MediaKind.Cartridge, entry.Kind);
        Assert.Equal("Cartridge One", entry.Label);
        Assert.Equal("Scramble-Studio", entry.Pak);
        Assert.Equal("MainPoint", entry.World);
        Assert.Equal("cartridge", entry.Icon);
        Assert.Equal("Relics", entry.Series);
        Assert.Equal(3, entry.Order);
        Assert.Equal("Relic of the Twelve", entry.LoreTitle);
        Assert.Equal("A cartridge that remembers a room.", entry.LoreBody);
        Assert.True(entry.Writable);
        Assert.Equal("Cartridge One", entry.DisplayName);
        Assert.Equal("Relic of the Twelve", entry.Summary);
    }

    [Fact]
    public void MediaItemWithoutIdDoesNotPublish()
    {
        var catalog = new MediaCatalog();
        var item = new MediaItemComponent { MediaId = "" };

        Assert.False(item.PublishTo(catalog));
        Assert.Equal(0, catalog.Count);
    }

    [Fact]
    public void CodexUnlocksSelectsAndImports()
    {
        var catalog = new MediaCatalog();
        catalog.Register(Entry("alpha", "Relics", 1, "Alpha"));
        catalog.Register(Entry("beta", "Relics", 2, "Beta"));

        var codex = new CodexComponent();
        codex.Bind(catalog);

        int changes = 0;
        codex.Changed += _ => changes++;

        Assert.Equal(2, codex.Count);
        Assert.Equal(new[] { "alpha", "beta" }, codex.Entries.Select(e => e.MediaId));

        Assert.True(codex.Unlock("alpha"));
        Assert.False(codex.Unlock("ALPHA"));
        Assert.True(codex.IsUnlocked("alpha"));
        Assert.Equal(1, changes);

        Assert.True(codex.Select("beta"));
        Assert.False(codex.Select("beta"));
        Assert.Equal("Beta", codex.SelectedEntry!.DisplayName);

        codex.ImportUnlocked(new[] { "beta", "beta", " " });
        Assert.Single(codex.Unlocked);
        Assert.Equal("beta", codex.ExportUnlocked()[0]);
        Assert.False(codex.IsUnlocked("alpha"));
    }

    [Fact]
    public void BoundCodexRefreshesWhenCatalogChanges()
    {
        var catalog = new MediaCatalog();
        var codex = new CodexComponent();
        codex.Bind(catalog);

        int changes = 0;
        codex.Changed += _ => changes++;

        catalog.Register(Entry("alpha", label: "Alpha"));

        Assert.Equal(1, codex.Count);
        Assert.Equal(1, changes);
        Assert.Equal("Alpha", codex.Entries[0].DisplayName);
    }

    [Fact]
    public void LauncherStateCapturesAndRestoresCodexUnlocks()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("CodexWorld");

        var codexElement = new Element("Codex");
        var codex = new CodexComponent();
        codexElement.AddComponent(codex);
        world.AddElement(codexElement);

        codex.Unlock("alpha");
        codex.Unlock("beta");

        var state = new LauncherStateComponent();
        var stateElement = new Element("LauncherState");
        stateElement.AddComponent(state);
        world.AddElement(stateElement);

        state.Capture();
        Assert.Equal(new[] { "alpha", "beta" }, state.UnlockedMedia);

        codex.ImportUnlocked(System.Array.Empty<string>());
        Assert.Empty(codex.Unlocked);

        state.Restore();

        Assert.True(codex.IsUnlocked("alpha"));
        Assert.True(codex.IsUnlocked("beta"));
    }
}
