using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using V12.Core;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Loopback harness for headless multiplayer tests. One server root with a real
/// <see cref="NetworkWorldLink"/> host, plus any number of client roots that
/// connect over UDP. Neither side gets a render pipeline, which is exactly the
/// shape of a dedicated server and its peers.
/// </summary>
internal sealed class HeadlessNetworkHarness : IDisposable
{
    private NetworkWorldLink _hostLink = null!;
    private readonly List<HeadlessClient> _clients = new();
    private readonly List<long> _joins = new();
    private int _joinCursor;
    private bool _disposed;

    public HeadlessNetworkHarness(string worldName = "HeadlessWorld")
    {
        Host = new GameRoot();
        World = Host.CreateWorld(worldName);
        World.Id = Guid.NewGuid();

        Seed = new Element("Seed") { Uid = Guid.NewGuid() };
        World.AddElement(Seed);

        Initialize();
    }

    /// <summary>
    /// Drive an already-loaded world (for example the world a
    /// <c>V12.Headless</c> pak loaded) instead of creating a synthetic one.
    /// </summary>
    public HeadlessNetworkHarness(GameRoot host, World world)
    {
        Host = host ?? throw new ArgumentNullException(nameof(host));
        World = world ?? throw new ArgumentNullException(nameof(world));

        var existing = World.Root.OfType<Element>().FirstOrDefault();
        if (existing is null)
        {
            existing = new Element("Seed") { Uid = Guid.NewGuid() };
            World.AddElement(existing);
        }

        Seed = existing;
        Initialize();
    }

    private void Initialize()
    {
        Session = Host.FindWorldSession(World)
            ?? throw new ArgumentException($"World '{World.WorldName}' has no session.", nameof(World));

        Port = FreeUdpPort();
        _hostLink = NetworkWorldLink.Host(Session, IPAddress.Loopback, Port);
        _hostLink.ClientJoined += OnClientJoined;
    }

    public GameRoot Host { get; }
    public World World { get; }
    public WorldSession Session { get; private set; } = null!;
    public Element Seed { get; }
    public int Port { get; private set; }
    public NetworkWorldLink Link => _hostLink;
    public IReadOnlyList<HeadlessClient> Clients => _clients;

    public int JoinCount
    {
        get { lock (_joins) return _joins.Count; }
    }

    private void OnClientJoined(long playerId)
    {
        lock (_joins) _joins.Add(playerId);
    }

    /// <summary>
    /// Connect a peer and wait for its snapshot. Connect peers one at a time:
    /// join ids are assigned in connect order, which is what lets the harness
    /// match a player id to the peer that just joined.
    /// </summary>
    public HeadlessClient Connect(string name = "Client")
    {
        ThrowIfDisposed();

        var client = new HeadlessClient(this, name);
        int expected = ++_joinCursor;
        _clients.Add(client);

        client.Open();
        PumpUntil(
            () => JoinCount >= expected && client.World.Root.Count > 0,
            TimeSpan.FromSeconds(10));

        client.PlayerId = JoinAt(expected - 1);
        client.Session.LocalPlayerId = client.PlayerId;

        // Let the world link and the value keyframe settle before the test acts.
        PumpFor(TimeSpan.FromMilliseconds(50));
        return client;
    }

    /// <summary>Drop a peer and stop pumping it.</summary>
    public void Disconnect(HeadlessClient client)
    {
        if (!_clients.Remove(client)) return;
        client.Dispose();
    }

    public void Pump()
    {
        // The host first, then every client, mirroring a real frame boundary.
        Host.Update(1f / 60f);

        foreach (var client in _clients)
        {
            if (client.IsDisposed) continue;
            client.Session.LocalPlayerId = client.PlayerId;
            client.Root.Update(1f / 60f);
        }

        Thread.Sleep(2);
    }

    public void PumpUntil(Func<bool> condition, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < timeout && !condition())
            Pump();

        Assert.True(condition(), "timed out waiting for the headless loopback");
    }

    public void PumpFor(TimeSpan duration)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < duration)
            Pump();
    }

    private long JoinAt(int index)
    {
        lock (_joins) return _joins.Count > index ? _joins[index] : 0L;
    }

    private static int FreeUdpPort()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var client in _clients)
            client.Dispose();
        _clients.Clear();

        _hostLink.ClientJoined -= OnClientJoined;
        _hostLink.Dispose();
    }
}

/// <summary>A remote peer in <see cref="HeadlessNetworkHarness"/>.</summary>
internal sealed class HeadlessClient : IDisposable
{
    private readonly HeadlessNetworkHarness _harness;

    internal HeadlessClient(HeadlessNetworkHarness harness, string name)
    {
        _harness = harness;

        Root = new GameRoot();
        World = new World(name) { Id = Guid.NewGuid() };
        Session = Root.WorldManager.OpenWorld(
            World,
            focus: true,
            authority: WorldAuthority.Remote,
            hiddenPolicy: HiddenWorldPolicy.NetworkOnly);
    }

    public GameRoot Root { get; }
    public World World { get; }
    public WorldSession Session { get; }
    public NetworkWorldLink? Link { get; private set; }
    public long PlayerId { get; internal set; }
    public bool IsDisposed { get; private set; }

    internal void Open()
    {
        Link = NetworkWorldLink.Connect(Session, "127.0.0.1", _harness.Port);
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;

        Link?.Dispose();
        Link = null;
    }
}
