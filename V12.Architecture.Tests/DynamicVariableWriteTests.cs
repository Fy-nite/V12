using System;
using V12.Basic.Launcher;
using V12.Basic.Variables;
using V12.Core;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Dynamic variables are writable through the space. The write must resolve the
/// same scoped provider as a read, reject read-only providers, and refuse a
/// remote-owned element unless the local user simulates it.
/// </summary>
public sealed class DynamicVariableWriteTests
{
    private static (GameRoot Root, World World, Element Element, DynamicVariableSpaceComponent Space, DynamicVariableComponent Variable) CreateVariable(
        string worldName = "DynamicWriteWorld")
    {
        var root = new GameRoot();
        var world = root.CreateWorld(worldName);
        var element = new Element("Variables")
        {
            Uid = Guid.NewGuid(),
        };
        world.AddElement(element);

        var space = new DynamicVariableSpaceComponent
        {
            SpaceName = "Game",
            Namespace = "game",
        };
        var variable = new DynamicVariableComponent
        {
            VariableName = "score",
            Type = DynamicVariableType.Int,
            IntValue = 1,
        };

        element.AddComponent(space);
        element.AddComponent(variable);
        return (root, world, element, space, variable);
    }

    [Fact]
    public void TrySetWritesTypedValueAndRaisesChanged()
    {
        var (_, _, _, space, variable) = CreateVariable();
        int changes = 0;
        space.Changed += (_, _) => changes++;

        Assert.True(space.TrySetInt("game/score", 42));

        Assert.True(space.TryGet("game/score", out var value));
        Assert.True(value.TryGetInt(out int score));
        Assert.Equal(42, score);
        Assert.Equal(42, variable.IntValue);
        Assert.Equal(1, changes);

        Assert.False(space.TrySetString("game/score", "not an int"));
        Assert.True(space.TryGet("game/score", out value));
        Assert.True(value.TryGetInt(out score));
        Assert.Equal(42, score);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void TrySetRejectsRemoteOwnedProviderUntilLocallySimulated()
    {
        var (root, world, element, space, variable) = CreateVariable("AuthorityWriteWorld");
        var session = root.FindWorldSession(world)!;
        session.Authority = WorldAuthority.Remote;
        session.LocalPlayerId = 7L;
        session.Authorities.Assign(world, element, 42L);

        int changes = 0;
        space.Changed += (_, _) => changes++;

        Assert.False(space.TrySetInt("game/score", 99));
        Assert.Equal(1, variable.IntValue);
        Assert.Equal(0, changes);

        session.Authorities.Assign(world, element, 7L);

        Assert.True(space.TrySetInt("game/score", 99));
        Assert.Equal(99, variable.IntValue);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void WritableMediaProviderAcceptsMetadataWrites()
    {
        var (_, world, element, space, _) = CreateVariable("WritableMediaWorld");
        space.Namespace = "media";

        var media = new Element("Media") { Uid = Guid.NewGuid() };
        var component = new MediaItemComponent
        {
            MediaId = "relic-alpha",
            Pak = "OldPak",
            Label = "OldLabel",
            Writable = true,
        };
        media.AddComponent(component);
        world.AddElement(media);
        element.AddChild(media);

        Assert.True(space.TrySetString("media/pak", "NewPak"));
        Assert.True(space.TrySetString("media/label", "NewLabel"));

        Assert.Equal("NewPak", component.Pak);
        Assert.Equal("NewLabel", component.Label);
        Assert.True(space.TryGetString("media/pak", out string pak));
        Assert.Equal("NewPak", pak);
    }

    [Fact]
    public void ReadOnlyMediaProviderRejectsTrySet()
    {
        var (_, world, element, space, _) = CreateVariable("ReadOnlyWriteWorld");
        space.Namespace = "media";

        var media = new Element("Media");
        media.AddComponent(new MediaItemComponent
        {
            MediaId = "relic-alpha",
            Pak = "OldPak",
        });
        world.AddElement(media);
        element.AddChild(media);

        Assert.True(space.TryGetString("media/pak", out string pak));
        Assert.Equal("OldPak", pak);

        Assert.False(space.TrySetString("media/pak", "NewPak"));
        Assert.True(space.TryGetString("media/pak", out pak));
        Assert.Equal("OldPak", pak);
    }

    [Fact]
    public void TrySetOnlyReachesProvidersInsideTheSpace()
    {
        var (_, world, element, space, _) = CreateVariable("ScopedWriteWorld");
        space.IncludeSelf = false;

        var child = new Element("Child");
        var childVariable = new DynamicVariableComponent
        {
            VariableName = "score",
            Type = DynamicVariableType.Int,
            IntValue = 2,
        };
        child.AddComponent(childVariable);
        element.AddChild(child);

        var outside = new Element("Outside");
        var outsideVariable = new DynamicVariableComponent
        {
            VariableName = "outside",
            Type = DynamicVariableType.Int,
            IntValue = 3,
        };
        outside.AddComponent(outsideVariable);
        world.AddElement(outside);

        Assert.True(space.TrySetInt("score", 12));
        Assert.Equal(12, childVariable.IntValue);

        Assert.False(space.TrySetInt("outside", 13));
        Assert.Equal(3, outsideVariable.IntValue);
    }
}
