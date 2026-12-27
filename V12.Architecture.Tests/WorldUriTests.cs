using System;
using V12.Core;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Grammar of world:// URIs: canonical id form, name form, aliases, entity and
/// the binding property tail, plus the v12world:// alias.
/// </summary>
public sealed class WorldUriTests
{
    [Fact]
    public void WorldId_IsCanonical_AndRoundTrips()
    {
        var world = new World("Main Room");
        var uri = WorldUri.ForWorld(world);

        Assert.Equal($"world://{world.Id:N}", uri.ToString());
        Assert.True(WorldUri.TryParse(uri.ToString(), out var parsed));
        Assert.Equal(world.Id, parsed.WorldId);
        Assert.Equal(world.Id.ToString("N"), parsed.WorldKey);
        Assert.Null(parsed.ElementKey);
        Assert.True(parsed.IsWorldOnly);
        Assert.Equal(uri, parsed);
    }

    [Fact]
    public void WorldName_WithSpacesEscapesAndDecodes()
    {
        var uri = WorldUri.ForWorldName("Main Room");
        Assert.Equal("world://Main%20Room", uri.ToString());
        Assert.True(WorldUri.TryParse("world://Main%20Room", out var parsed));
        Assert.Equal("Main Room", parsed.WorldKey);
        Assert.Null(parsed.WorldId);
    }

    [Fact]
    public void V12WorldAlias_Parses_AndCanonicalizesToWorldScheme()
    {
        Assert.True(WorldUri.TryParse("v12world://Main/entity/42", out var parsed));
        Assert.Equal("Main", parsed.WorldKey);
        Assert.Equal(42, parsed.ElementId);
        Assert.Equal("world://Main/entity/42", parsed.ToString());
    }

    [Fact]
    public void Aliases_StayReadable()
    {
        Assert.Equal("world://@focused", WorldUri.ForFocusedWorld().ToString());
        Assert.Equal("world://@persistent", WorldUri.ForPersistentWorld().ToString());
        Assert.True(WorldUri.TryParse("world://@focused", out var focused));
        Assert.True(focused.IsFocusedAlias);
        Assert.True(WorldUri.TryParse("WORLD://@Persistent", out var persistent));
        Assert.True(persistent.IsPersistentAlias);
    }

    [Fact]
    public void Element_ByNumericId_AndByUid()
    {
        Assert.True(WorldUri.TryParse("world://Main/entity/42", out var byId));
        Assert.Equal(42, byId.ElementId);
        Assert.Null(byId.ElementUid);

        var uid = Guid.NewGuid();
        Assert.True(WorldUri.TryParse($"world://Main/entity/{uid:D}", out var byUid));
        Assert.Equal(uid, byUid.ElementUid);
        Assert.Null(byUid.ElementId);
    }

    [Fact]
    public void BindingTail_ComponentAndProperty()
    {
        Assert.True(WorldUri.TryParse("world://Main/entity/42/component/8/property/Position", out var parsed));
        Assert.Equal("Main", parsed.WorldKey);
        Assert.Equal(42, parsed.ElementId);
        Assert.Equal("8", parsed.ComponentKey);
        Assert.Equal("Position", parsed.PropertyName);
        Assert.Equal("world://Main/entity/42/component/8/property/Position", parsed.ToString());

        // Same grammar under the alias scheme, as the binding layer now shares it.
        Assert.True(WorldUri.TryParse("v12world://Arena/entity/7/component/2/property/Value", out var alias));
        Assert.Equal("Arena", alias.WorldKey);
        Assert.Equal("Value", alias.PropertyName);
    }

    [Fact]
    public void InvalidUris_AreRejected()
    {
        Assert.False(WorldUri.TryParse(null, out _));
        Assert.False(WorldUri.TryParse("", out _));
        Assert.False(WorldUri.TryParse("world://", out _));
        Assert.False(WorldUri.TryParse("http://Main", out _));
        Assert.False(WorldUri.TryParse("world://Main/entity", out _));
        Assert.False(WorldUri.TryParse("world://Main/entity/42/entity/1", out _));
        Assert.False(WorldUri.TryParse("world://Main/entity/42/component/8", out _));
        Assert.False(WorldUri.TryParse("world://Main/entity//component/8/property/X", out _));
        Assert.Throws<ArgumentException>(() => WorldUri.Parse("not a uri"));
    }
}
