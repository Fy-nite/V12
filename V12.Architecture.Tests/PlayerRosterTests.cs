using System;
using V12.Core;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>The session player roster, its typed ids and the id-fallback reference.</summary>
public sealed class PlayerRosterTests
{
    private static (GameRoot Root, WorldSession Session) NewSession()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("Players");
        return (root, root.FindWorldSession(world)!);
    }

    [Fact]
    public void GetOrAdd_AddsOnce_ThenMerges()
    {
        var (_, session) = NewSession();
        int joined = 0;
        session.Players.Joined += _ => joined++;

        var player = session.Players.GetOrAdd(new PlayerId(1000), "Host", isHost: true);
        Assert.Equal("Host", player.DisplayName);
        Assert.True(player.IsHost);
        Assert.Equal(PlayerConnectionState.Connected, player.State);

        var again = session.Players.GetOrAdd(new PlayerId(1000), "Renamed");
        Assert.Same(player, again);
        Assert.Equal("Renamed", again.DisplayName);
        Assert.True(again.IsHost, "a merge must not clear a field the update did not carry");
        Assert.Equal(1, joined);
    }

    [Fact]
    public void Remove_MarksDisconnected_AndRaisesLeft()
    {
        var (_, session) = NewSession();
        Player? left = null;
        session.Players.Left += player => left = player;

        var player = session.Players.GetOrAdd(new PlayerId(1001));
        Assert.Equal("Player 1001", player.DisplayName);

        Assert.True(session.Players.Remove(player.Id));
        Assert.Same(player, left);
        Assert.Equal(PlayerConnectionState.Disconnected, player.State);
        Assert.Null(session.Players.Find(player.Id));
        Assert.False(session.Players.Remove(player.Id));
    }

    [Fact]
    public void NoneIsNeverARosterEntry()
    {
        var (_, session) = NewSession();

        Assert.Null(session.Players.Find(PlayerId.None));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Players.GetOrAdd(PlayerId.None));
    }

    [Fact]
    public void LocalAndHost_ResolveThroughSessionIds()
    {
        var (_, session) = NewSession();
        var host = session.Players.GetOrAdd(new PlayerId(1000), "Host", isHost: true);
        var client = session.Players.GetOrAdd(new PlayerId(1001), "Client");

        session.LocalPlayerId = client.Id.Value;
        Assert.Same(client, session.Players.Local);
        Assert.Same(host, session.Players.Host);

        session.LocalPlayerId = 0;
        Assert.Null(session.Players.Local);
    }

    [Fact]
    public void PlayerRef_RoundTrips_AsIdAndAsStableId()
    {
        var byId = new PlayerRef(new PlayerId(1001), null);
        Assert.Equal("1001", byId.ToString());
        Assert.Equal(byId, PlayerRef.Parse(byId.ToString()));

        var byStable = new PlayerRef(PlayerId.None, "U-abc123");
        Assert.Equal(byStable, PlayerRef.Parse(byStable.ToString()));

        Assert.Equal(PlayerRef.None, PlayerRef.Parse(null));
        Assert.Equal(PlayerRef.None, PlayerRef.Parse("   "));
        Assert.True(PlayerRef.None.IsNone);
    }

    [Fact]
    public void PlayerRef_ResolvesById_ThenByStableId()
    {
        var (_, session) = NewSession();
        var player = session.Players.GetOrAdd(new PlayerId(1002), "Charlie");
        player.StableId = "U-charlie";

        Assert.Same(player, new PlayerRef(player.Id, null).Resolve(session));

        // A rejoin under a new numeric id still resolves through the stable id.
        session.Players.Remove(player.Id);
        var rejoined = session.Players.GetOrAdd(new PlayerId(1005), "Charlie");
        rejoined.StableId = "U-charlie";

        Assert.Same(rejoined, new PlayerRef(new PlayerId(1002), "U-charlie").Resolve(session));
        Assert.Null(new PlayerRef(new PlayerId(9999), null).Resolve(session));
    }

    [Fact]
    public void GetSimulatingPlayer_TreatsUnassignedAsHost()
    {
        var (_, session) = NewSession();
        var host = session.Players.GetOrAdd(new PlayerId(1000), "Host", isHost: true);
        var client = session.Players.GetOrAdd(new PlayerId(1001), "Client");

        var element = new Element("E") { Uid = Guid.NewGuid() };
        session.World.AddElement(element);

        Assert.Same(host, session.GetSimulatingPlayer(element));
        Assert.True(session.IsSimulatedBy(element, host.Id));

        session.Authorities.Assign(session.World, element, client.Id.Value);
        Assert.Same(client, session.GetSimulatingPlayer(element));
        Assert.False(session.IsSimulatedBy(element, host.Id));
    }

    [Fact]
    public void AuthorityStore_ExposesTypedPlayerId()
    {
        var world = new World("W");
        var element = new Element("E") { Uid = Guid.NewGuid() };
        world.AddElement(element);
        var store = new EntityAuthorityStore();

        Assert.True(store.GetSimulatingPlayerId(world, element).IsNone);
        store.Assign(world, element, 7);
        Assert.Equal(new PlayerId(7), store.GetSimulatingPlayerId(world, element));
    }
}
