using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using V12.Components;
using V12.Core;
using V12.Core.NetworkCable;
using V12.Core.Networking;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class NetworkWorldLinkTests
{
    [Fact]
    public void DeliveryFor_EscalatesOnPerPeerCapNotGlobalConstant()
    {
        // A peer mid-MTU-discovery reports a smaller cap than the global
        // NetConstants.MaxUnreliableDataSize; payloads over the peer cap must
        // escalate even when they fit under the global constant. State goes
        // Sequenced on its own channel and escalates to ReliableUnordered on
        // that same channel, never onto the ordered lifecycle channel.
        var update = new MessageDTO { MessageType = MessageType.WorldElementUpdate };
        Assert.Equal(
            LiteNetLib.DeliveryMethod.Sequenced,
            LiteNetWire.DeliveryFor(update, payloadSize: 500, maxSinglePacketSize: 1023).Method);
        var escalated = LiteNetWire.DeliveryFor(update, payloadSize: 1100, maxSinglePacketSize: 1023);
        Assert.Equal(LiteNetLib.DeliveryMethod.ReliableUnordered, escalated.Method);
        Assert.Equal(LiteNetWire.UnreliableChannel, escalated.Channel);

        // Reliable types are never demoted regardless of cap.
        var lifecycle = new MessageDTO { MessageType = MessageType.WorldSync };
        Assert.Equal(
            LiteNetLib.DeliveryMethod.ReliableOrdered,
            LiteNetWire.DeliveryFor(lifecycle, payloadSize: 500, maxSinglePacketSize: 1023).Method);
    }

    [Fact]
    public void HostAndClient_ExchangeSnapshotAndScopedSyncValue()
    {
        int port = FreeUdpPort();

        var hostRoot = new GameRoot();
        var hostWorld = hostRoot.CreateWorld("HostWorld");
        hostWorld.Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var hostProbe = new NetworkProbeComponent();
        var hostElement = new Element("Probe") { Uid = Guid.Parse("22222222-2222-2222-2222-222222222222") };
        hostElement.AddComponent(hostProbe);
        hostWorld.AddElement(hostElement);

        // GameRoot.Instance is process-global. Create the client root last so
        // snapshot application resolves the client's WorldManager.
        var clientRoot = new GameRoot();
        var clientWorld = new World("ClientWorld");
        clientWorld.Id = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var clientSession = clientRoot.WorldManager.OpenWorld(
            clientWorld,
            focus: true,
            authority: WorldAuthority.Remote,
            hiddenPolicy: HiddenWorldPolicy.NetworkOnly);

        var hostSession = hostRoot.FindWorldSession(hostWorld)!;
        hostSession.Sync.Refresh();

        using var hostLink = NetworkWorldLink.Host(hostSession, port);
        using var clientLink = NetworkWorldLink.Connect(clientSession, "127.0.0.1", port);

        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline)
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            Thread.Sleep(5);

            if (clientWorld.Root.Count > 0 &&
                clientWorld.Root[0].GetComponent<NetworkProbeComponent>()?.Value.Value > 0.25f)
                break;
        }

        var clientElement = Assert.Single(clientWorld.Root);
        var clientProbe = clientElement.GetComponent<NetworkProbeComponent>();
        Assert.NotNull(clientProbe);
        Assert.Equal(hostWorld.Id, clientWorld.Id);
        Assert.True(clientProbe!.Value.Value > 0.25f,
            $"expected a host value, got {clientProbe.Value.Value}");
    }

    [Fact]
    public async System.Threading.Tasks.Task ClientCommand_ReachesHostWithServerPlayerId()
    {
        int port = FreeUdpPort();

        var hostRoot = new GameRoot();
        var hostWorld = hostRoot.CreateWorld("HostWorld");
        hostWorld.AddElement(new Element("Seed"));
        var hostSession = hostRoot.FindWorldSession(hostWorld)!;

        var clientRoot = new GameRoot();
        var clientWorld = new World("ClientWorld");
        var clientSession = clientRoot.WorldManager.OpenWorld(
            clientWorld,
            focus: true,
            authority: WorldAuthority.Remote,
            hiddenPolicy: HiddenWorldPolicy.NetworkOnly);

        using var hostLink = NetworkWorldLink.Host(hostSession, port);
        using var clientLink = NetworkWorldLink.Connect(clientSession, "127.0.0.1", port);

        var received = new System.Threading.Tasks.TaskCompletionSource<(long PlayerId, string Text)>(
            System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        hostLink.CommandReceived += (playerId, message) =>
            received.TrySetResult((playerId, Encoding.UTF8.GetString(message.Message)));

        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline && clientWorld.Root.Count == 0)
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            Thread.Sleep(5);
        }

        Assert.True(clientLink.IsConnected, "client did not connect");
        clientLink.SendToServer(new MessageDTO
        {
            Sender = new Uri("networkcables://client"),
            MessageType = MessageType.Command,
            Message = Encoding.UTF8.GetBytes("move-forward"),
        });

        while (DateTime.UtcNow < deadline && !received.Task.IsCompleted)
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            Thread.Sleep(5);
        }

        Assert.True(received.Task.IsCompleted, "host did not receive the client command");
        var result = await received.Task;
        Assert.True(result.PlayerId > 0, "host did not attach a server player id");
        Assert.Equal("move-forward", result.Text);
    }

    [Fact]
    public void HostSpawnedElement_ReplicatesToClient()
    {
        int port = FreeUdpPort();

        var hostRoot = new GameRoot();
        var hostWorld = hostRoot.CreateWorld("HostWorld");
        hostWorld.AddElement(new Element("Seed"));
        var hostSession = hostRoot.FindWorldSession(hostWorld)!;

        var clientRoot = new GameRoot();
        var clientWorld = new World("ClientWorld");
        var clientSession = clientRoot.WorldManager.OpenWorld(
            clientWorld,
            focus: true,
            authority: WorldAuthority.Remote,
            hiddenPolicy: HiddenWorldPolicy.NetworkOnly);

        using var hostLink = NetworkWorldLink.Host(hostSession, port);
        using var clientLink = NetworkWorldLink.Connect(clientSession, "127.0.0.1", port);

        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline && clientWorld.Root.Count == 0)
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            Thread.Sleep(5);
        }

        Assert.True(clientLink.IsConnected, "client did not connect");

        hostWorld.AddElement(new Element("SpawnedAvatar"));

        while (DateTime.UtcNow < deadline &&
               !clientWorld.Root.Any(e => e.Name == "SpawnedAvatar"))
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            Thread.Sleep(5);
        }

        Assert.Contains(clientWorld.Root, e => e.Name == "SpawnedAvatar");
    }

    [Fact]
    public void CreateDelta_WhenPeerLocalElementSquatsOnHostId_RenamesSquatterAndAppliesCreate()
    {
        int port = FreeUdpPort();

        var hostRoot = new GameRoot();
        var hostWorld = hostRoot.CreateWorld("HostWorld");
        hostWorld.AddElement(new Element("Seed"));
        var hostSession = hostRoot.FindWorldSession(hostWorld)!;

        var clientRoot = new GameRoot();
        var clientWorld = new World("ClientWorld");
        var clientSession = clientRoot.WorldManager.OpenWorld(
            clientWorld,
            focus: true,
            authority: WorldAuthority.Remote,
            hiddenPolicy: HiddenWorldPolicy.NetworkOnly);

        using var hostLink = NetworkWorldLink.Host(hostSession, port);
        using var clientLink = NetworkWorldLink.Connect(clientSession, "127.0.0.1", port);

        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline && clientWorld.Root.Count == 0)
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            Thread.Sleep(5);
        }

        Assert.True(clientLink.IsConnected, "client did not connect");

        // A peer-local element (preserved rig, locally generated chunk) that
        // happens to hold the id the host is about to mint for the spawn.
        // Before the fix the create was misread as a reparent of the squatter
        // and the spawned element never appeared on this client.
        var spawned = new Element("SpawnedAvatar") { Uid = Guid.NewGuid() };
        var squatter = new Element("LocalChunk") { Uid = Guid.NewGuid() };
        squatter.Id = spawned.Id;
        long squattedId = squatter.Id;
        clientWorld.AddElement(squatter);

        hostWorld.AddElement(spawned);

        while (DateTime.UtcNow < deadline &&
               !clientWorld.Root.Any(e => e.Name == "SpawnedAvatar"))
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            Thread.Sleep(5);
        }

        Assert.Contains(clientWorld.Root, e => e.Name == "SpawnedAvatar" && e.Uid == spawned.Uid);
        Assert.Contains(clientWorld.Root, e => e.Name == "LocalChunk");
        Assert.NotEqual(squattedId, squatter.Id);
        Assert.Equal("SpawnedAvatar", clientWorld.FindElementById(spawned.Id)?.Name);
        Assert.Same(squatter, clientWorld.FindElementById(squatter.Id));
    }

    [Fact]
    public void HostBoundToOneAddress_AcceptsClientsOnThatAddress()
    {
        int port = FreeUdpPort();

        var hostRoot = new GameRoot();
        var hostWorld = hostRoot.CreateWorld("HostWorld");
        hostWorld.AddElement(new Element("Seed"));
        var hostSession = hostRoot.FindWorldSession(hostWorld)!;

        var clientRoot = new GameRoot();
        var clientWorld = new World("ClientWorld");
        var clientSession = clientRoot.WorldManager.OpenWorld(
            clientWorld,
            focus: true,
            authority: WorldAuthority.Remote,
            hiddenPolicy: HiddenWorldPolicy.NetworkOnly);

        using var hostLink = NetworkWorldLink.Host(hostSession, "127.0.0.1", port);
        Assert.Equal(IPAddress.Loopback, hostLink.BindAddress);

        using var clientLink = NetworkWorldLink.Connect(clientSession, "127.0.0.1", port);

        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline && clientWorld.Root.Count == 0)
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            Thread.Sleep(5);
        }

        Assert.True(clientLink.IsConnected, "client did not connect to the loopback-bound host");
        Assert.NotEmpty(clientWorld.Root);
    }

    [Fact]
    public void JoiningPeerGetsSnapshot_ExistingClientDoesNot()
    {
        // A join snapshot is for the joining peer. Broadcasting it replaces every
        // existing client's world: their own avatar and controller references
        // point at the old elements, so the fresh copy reappears and stops
        // following the rig. This test pins the targeted send.
        int port = FreeUdpPort();

        var hostRoot = new GameRoot();
        var hostWorld = hostRoot.CreateWorld("HostWorld");
        hostWorld.AddElement(new Element("Seed"));
        var hostSession = hostRoot.FindWorldSession(hostWorld)!;
        using var hostLink = NetworkWorldLink.Host(hostSession, port);

        var firstCables = new NetworkCables();
        using var firstClient = new NetworkClient("127.0.0.1", port, firstCables);
        _ = firstClient.ConnectAsync();
        Assert.True(WaitUntil(() => firstClient.IsConnected, 8),
            "first client did not connect");

        // The join burst is drained after a world update (it mutates the tree on
        // the game thread), so a host that never ticks never sends a snapshot.
        Assert.True(PumpHostUntil(hostRoot, () => firstCables.ReceiveQueue.Any(
                message => message.MessageType == MessageType.WorldSync), 8),
            "first client did not receive its join snapshot");

        // Drain the join snapshot so the assertion below can only see a second one.
        firstCables.ReceiveQueue.Clear();

        var secondCables = new NetworkCables();
        using var secondClient = new NetworkClient("127.0.0.1", port, secondCables);
        _ = secondClient.ConnectAsync();
        Assert.True(WaitUntil(() => secondClient.IsConnected, 8),
            "second client did not connect");
        Assert.True(PumpHostUntil(hostRoot, () => secondCables.ReceiveQueue.Any(
                message => message.MessageType == MessageType.WorldSync), 8),
            "second client did not receive its join snapshot");

        PumpHostFor(hostRoot, TimeSpan.FromMilliseconds(500));
        Assert.DoesNotContain(firstCables.ReceiveQueue,
            message => message.MessageType == MessageType.WorldSync);
    }

    [Fact]
    public void ComponentSnapshot_WritesIntoTheLiveInstanceAndKeepsCachedReferencesAlive()
    {
        int port = FreeUdpPort();

        var hostRoot = new GameRoot();
        var hostWorld = hostRoot.CreateWorld("HostWorld");
        var hostProbe = new Element("Probe");
        var hostSource = new ClockSourceComponent { Ticks = 1.5 };
        hostProbe.AddComponent(hostSource);
        hostProbe.AddComponent(new ClockWatcherComponent());
        hostWorld.AddElement(hostProbe);
        var hostSession = hostRoot.FindWorldSession(hostWorld)!;

        var clientRoot = new GameRoot();
        var clientWorld = new World("ClientWorld");
        var clientSession = clientRoot.WorldManager.OpenWorld(
            clientWorld,
            focus: true,
            authority: WorldAuthority.Remote,
            hiddenPolicy: HiddenWorldPolicy.NetworkOnly);

        using var hostLink = NetworkWorldLink.Host(hostSession, port);
        using var clientLink = NetworkWorldLink.Connect(clientSession, "127.0.0.1", port);

        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline && clientWorld.Root.Count == 0)
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            Thread.Sleep(5);
        }

        Assert.True(clientLink.IsConnected, "client did not connect");
        var clientElement = Assert.Single(clientWorld.Root);
        var clientSource = Assert.IsType<ClockSourceComponent>(
            clientElement.GetComponent<ClockSourceComponent>());
        var clientWatcher = Assert.IsType<ClockWatcherComponent>(
            clientElement.GetComponent<ClockWatcherComponent>());
        Assert.Same(clientSource, clientWatcher.Source);

        // Changing a [Sync] property on the host queues a component snapshot.
        // The client must hydrate the live component, not swap in a new
        // instance: a swap orphans cached references and [Sync] bindings.
        hostSource.Ticks = 1234.5;

        deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline && Math.Abs(clientSource.Ticks - 1234.5) > 0.001)
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            Thread.Sleep(5);
        }

        Assert.Equal(1234.5, clientSource.Ticks, 3);
        Assert.Same(clientSource, clientElement.GetComponent<ClockSourceComponent>());
        Assert.Same(clientSource, clientWatcher.Source);
        Assert.Equal(1234.5, clientWatcher.SeenTicks, 3);
    }

    /// <summary>Ticks the host while waiting: the join burst runs after an update.</summary>
    private static bool PumpHostUntil(GameRoot hostRoot, Func<bool> condition, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            hostRoot.Update(1f / 60f);
            if (condition()) return true;
            Thread.Sleep(5);
        }

        return condition();
    }

    private static void PumpHostFor(GameRoot hostRoot, TimeSpan duration)
    {
        var deadline = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < deadline)
        {
            hostRoot.Update(1f / 60f);
            Thread.Sleep(5);
        }
    }

    private static bool WaitUntil(Func<bool> condition, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(10);
        }

        return condition();
    }

    private static int FreeUdpPort()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
    }

    private sealed class NetworkProbeComponent : ComponentBase
    {
        public SyncValue<float> Value { get; set; } = new("probe/value", 0f, markDirtyInitially: true);
        private float _elapsed;

        public override void Update(float deltaTime)
        {
            _elapsed += deltaTime;
            Value.Set(_elapsed);
        }

        public override void OnAttach(V12.Core.Core.Interfaces.IWorldElement worldElement)
        {
            base.OnAttach(worldElement);
            Value.OnRemoteApplied += (value, _) => _elapsed = value;
        }
    }

    private sealed class ClockSourceComponent : ComponentBase
    {
        private double _ticks;

        [Sync]
        public double Ticks
        {
            get => _ticks;
            set
            {
                if (_ticks == value) return;
                _ticks = value;
                MarkDirty();
            }
        }
    }

    /// <summary>Caches a sibling component at attach, the way SunLightComponent caches the world clock.</summary>
    private sealed class ClockWatcherComponent : ComponentBase
    {
        private ClockSourceComponent? _source;

        public ClockSourceComponent? Source => _source;

        public double SeenTicks => _source?.Ticks ?? -1;

        public override void OnAttach(V12.Core.Core.Interfaces.IWorldElement worldElement)
        {
            base.OnAttach(worldElement);
            _source = worldElement.GetComponent<ClockSourceComponent>();
        }
    }
}
