using System;
using System.Linq;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Networking;
using V12.Core.Persistence;
using V12.WorldML;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// <see cref="LocalOnlyComponent"/> splits two jobs that
/// <see cref="NonPersistentComponent"/> used to do together: a local-only
/// subtree (a peer's authored rig) is written to WorldML so it survives an
/// editor save, but it is still excluded from network sync and runtime
/// world-state saves. Transient subtrees keep the old behavior everywhere.
/// </summary>
public sealed class LocalOnlyComponentTests
{
    [Fact]
    public void Serializer_WritesLocalOnlySubtrees_ButOmitsTransientOnes()
    {
        var xml = """
            <World name="Markers">
              <Element name="Player">
                <Component type="LocalOnlyComponent" />
                <Element name="Camera" />
              </Element>
              <Element name="Gizmo">
                <Component type="NonPersistentComponent" />
              </Element>
              <Element name="Crate" />
            </World>
            """;

        var world = (Element)new WorldMLParser().Parse(xml);
        var saved = WorldMLSerializer.Serialize(world.Children.ToArray(), "Markers");

        Assert.Contains("Player", saved);
        Assert.Contains("LocalOnlyComponent", saved);
        Assert.Contains("Camera", saved);
        Assert.Contains("Crate", saved);
        Assert.DoesNotContain("Gizmo", saved);
        Assert.DoesNotContain("NonPersistentComponent", saved);

        var reparsed = (Element)new WorldMLParser().Parse(saved);
        var player = reparsed.FindChildByName("Player");

        Assert.NotNull(player);
        Assert.NotNull(player!.GetComponent<LocalOnlyComponent>());
        Assert.NotNull(player.FindChildByName("Camera"));
    }

    [Fact]
    public void SyncExclusion_CoversLocalOnlyAndTransient_AndInheritsToChildren()
    {
        var player = new Element("Player");
        player.AddComponent(new LocalOnlyComponent());
        var child = new Element("Camera");
        player.AddChild(child);

        Assert.True(LocalOnlyComponent.IsLocalOnly(player));
        Assert.True(LocalOnlyComponent.IsExcludedFromSync(player));
        Assert.True(LocalOnlyComponent.IsExcludedFromSync(child));
        Assert.False(NonPersistentComponent.IsTransient(player));
        Assert.Null(AncientCompressor.CompressElement(player));
        Assert.Null(AncientCompressor.CompressElement(child));

        var gizmo = new Element("Gizmo");
        gizmo.AddComponent(new NonPersistentComponent());

        Assert.True(NonPersistentComponent.IsTransient(gizmo));
        Assert.True(LocalOnlyComponent.IsExcludedFromSync(gizmo));
        Assert.Null(AncientCompressor.CompressElement(gizmo));

        var crate = new Element("Crate");

        Assert.False(LocalOnlyComponent.IsExcludedFromSync(crate));
        Assert.NotNull(AncientCompressor.CompressElement(crate));
    }

    [Fact]
    public void RestoreIntoLiveWorld_PreservesLocalOnlySubtrees_AndDoesNotSaveThem()
    {
        var root = new GameRoot();
        var world = new World("Live");
        var content = new Element("Content") { Uid = Guid.NewGuid() };
        content.AddComponent(new MeshComponent(MeshShape.Box, 1, 1, 1));
        world.AddElement(content);

        var player = new Element("Player") { Uid = Guid.NewGuid() };
        player.AddComponent(new LocalOnlyComponent());
        world.AddElement(player);

        root.WorldManager.OpenWorld(world, focus: true);
        var state = root.CaptureWorldState(world);
        Assert.Single(state.Elements); // player is local-only and is not saved

        var result = root.RestoreWorldState(state, target: world, options: new WorldLoadOptions
        {
            PreserveLocalOnly = true,
        });

        Assert.True(result.ReplacedExisting);
        Assert.Contains(world.Root, e => e.Name == "Player");
        Assert.Contains(world.Root, e => e.Name == "Content");
    }
}
