using V12.Components;
using V12.Core;
using V12.Headless;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Multiplayer connection coverage for a headless server: real UDP loopback,
/// real <see cref="NetworkWorldLink"/> hosts and clients, and no render
/// pipeline on either side.
/// </summary>
public sealed class HeadlessConnectionTests : IDisposable
{
    private readonly string _root;

    public HeadlessConnectionTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "v12headlessnet-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void TwoClientsConnectWithoutARenderer()
    {
        using var harness = new HeadlessNetworkHarness();

        var alpha = harness.Connect("Alpha");
        var beta = harness.Connect("Beta");

        Assert.Null(harness.Host.RenderPipeline);
        Assert.Null(alpha.Root.RenderPipeline);
        Assert.Null(beta.Root.RenderPipeline);

        Assert.True(alpha.PlayerId > 0, "the host never assigned Alpha a player id");
        Assert.True(beta.PlayerId > 0, "the host never assigned Beta a player id");
        Assert.NotEqual(alpha.PlayerId, beta.PlayerId);

        Assert.True(alpha.Link!.IsConnected);
        Assert.True(beta.Link!.IsConnected);
        Assert.Equal(2, harness.Link.ConnectedPlayers.Count);

        Assert.Equal(harness.World.Id, alpha.World.Id);
        Assert.Equal(harness.World.Id, beta.World.Id);
        Assert.Contains(alpha.World.Root, e => e.Name == "Seed");
        Assert.Contains(beta.World.Root, e => e.Name == "Seed");
    }

    [Fact]
    public void LateJoinReceivesTheLiveWorldWithoutReplacingTheFirstClient()
    {
        using var harness = new HeadlessNetworkHarness();
        var first = harness.Connect("First");

        var seedBefore = Assert.Single(first.World.Root, e => e.Name == "Seed");

        harness.World.AddElement(new Element("LateSpawn"));
        harness.PumpUntil(
            () => first.World.Root.Any(e => e.Name == "LateSpawn"),
            TimeSpan.FromSeconds(5));

        var second = harness.Connect("Second");
        harness.PumpFor(TimeSpan.FromMilliseconds(200));

        // The join snapshot is targeted: the first client must keep the exact
        // element instances it already had, not receive a second copy.
        Assert.Same(seedBefore, Assert.Single(first.World.Root, e => e.Name == "Seed"));
        Assert.Contains(second.World.Root, e => e.Name == "LateSpawn");
        Assert.Contains(second.World.Root, e => e.Name == "Seed");
    }

    [Fact]
    public void DisconnectReleasesTheDelegatedElementAndDropsThePeer()
    {
        using var harness = new HeadlessNetworkHarness();
        var owner = harness.Connect("Owner");

        Assert.True(harness.Link.AssignSimulatingUser(harness.Seed, owner.PlayerId));
        harness.PumpUntil(
            () => !harness.Session.IsSimulatedLocally(harness.Seed),
            TimeSpan.FromSeconds(5));

        harness.Disconnect(owner);

        harness.PumpUntil(
            () => harness.Session.IsSimulatedLocally(harness.Seed),
            TimeSpan.FromSeconds(5));
        harness.PumpUntil(
            () => harness.Link.ConnectedPlayers.Count == 0,
            TimeSpan.FromSeconds(5));

        Assert.Equal(0, harness.Session.Authorities.GetSimulatingPlayer(harness.World, harness.Seed));
    }

    [Fact]
    public void WorldTicksOnAServerWithNoPipeline()
    {
        using var harness = new HeadlessNetworkHarness();

        var probe = new TickProbe();
        var element = new Element("Probe");
        element.AddComponent(probe);
        harness.World.AddElement(element);

        harness.PumpFor(TimeSpan.FromMilliseconds(250));

        Assert.Null(harness.Host.RenderPipeline);
        Assert.True(probe.Ticks > 0, "the headless server world did not tick");
    }

    [Fact]
    public void PakLoadedByTheHeadlessHostServesClients()
    {
        string content = Path.Combine(_root, "content");
        string worlds = Path.Combine(content, "worlds", "HeadlessPak");
        Directory.CreateDirectory(worlds);
        File.WriteAllText(
            Path.Combine(worlds, "world.xml"),
            """
            <?xml version="1.0" encoding="utf-8"?>
            <World name="HeadlessPak">
              <Element name="Marker" />
            </World>
            """);

        string pak = Path.Combine(content, "HeadlessPak.v12pak");
        V12.Pak.V12PakBuilder.Build(content, pak);

        var options = HeadlessOptions.Parse(new[] { "--pak", pak, "--silent" });
        using var game = new HeadlessGame(options).Start();

        var world = game.Root.SelectedWorld;
        Assert.NotNull(world);
        Assert.Equal("HeadlessPak", world!.WorldName);
        Assert.True(game.Host!.IsHeadless);

        using var harness = new HeadlessNetworkHarness(game.Root, world);
        var client = harness.Connect("Client");

        Assert.True(client.PlayerId > 0);
        Assert.Equal(world.Id, client.World.Id);

        var rootElement = Assert.IsAssignableFrom<Element>(Assert.Single(client.World.Root));
        Assert.NotNull(rootElement.FindChildByNameRecursive("Marker"));
    }

    public void Dispose()
    {
        V12.Pak.V12PakCache.Purge();

        try { Directory.Delete(_root, true); }
        catch
        {
            // Best effort; the OS temp directory is disposable.
        }
    }

    private sealed class TickProbe : ComponentBase
    {
        public int Ticks;
        public override void Update(float deltaTime) => Ticks++;
    }
}
