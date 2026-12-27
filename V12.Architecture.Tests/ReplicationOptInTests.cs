using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Threading;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Core.Networking;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Replication is opt-in per world/session and per subtree: a local-only subtree
/// stays out of every path even when components are added at runtime, a session
/// with SyncEnabled=false is skipped by the legacy global tracker, and a locally
/// suppressed element stops sending its pose and values until cleared.
/// </summary>
public sealed class ReplicationOptInTests
{
    [Fact]
    public void LocalOnlySubtree_RuntimeComponentsAndSyncValues_AreNotTracked()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("Main");
        var session = root.FindWorldSession(world)!;

        // Control: a normal element's runtime component is tracked and dirty.
        var normal = new Element("Normal");
        world.AddElement(normal);
        var normalProbe = new DirtyProbeComponent();
        normal.AddComponent(normalProbe);
        normalProbe.Touch();
        Assert.Equal(1, session.Dirty.PendingComponentCount);

        var trackedSync = new SyncValueProbeComponent();
        normal.AddComponent(trackedSync);
        session.Sync.Refresh();
        Assert.Contains(session.Sync.Registry.AllValues(),
            v => v.Key.EndsWith("/" + trackedSync.Value.Key, StringComparison.Ordinal));

        // Local-only subtree: components added after attach must not be tracked.
        int pendingBeforeLocal = session.Dirty.PendingComponentCount;

        var rig = new Element("LocalRig");
        rig.AddComponent(new LocalOnlyComponent());
        world.AddElement(rig);

        var probe = new DirtyProbeComponent();
        rig.AddComponent(probe);
        probe.Touch();
        Assert.Equal(pendingBeforeLocal, session.Dirty.PendingComponentCount);

        var localSync = new SyncValueProbeComponent();
        rig.AddComponent(localSync);
        session.Sync.Refresh();
        Assert.DoesNotContain(session.Sync.Registry.AllValues(),
            v => v.Key.EndsWith("/" + localSync.Value.Key, StringComparison.Ordinal));
        Assert.Contains(session.Sync.Registry.AllValues(),
            v => v.Key.EndsWith("/" + trackedSync.Value.Key, StringComparison.Ordinal));

        // Nested under a local-only root is excluded too.
        var child = new Element("Hand");
        rig.AddChild(child);
        var childProbe = new DirtyProbeComponent();
        child.AddComponent(childProbe);
        childProbe.Touch();
        Assert.Equal(pendingBeforeLocal, session.Dirty.PendingComponentCount);
    }

    [Fact]
    public void SyncEnabledFalse_SessionIsSkippedByLegacyGlobalTracker()
    {
        var root = new GameRoot();
        var main = root.CreateWorld("Main");
        Assert.True(root.FindWorldSession(main)!.SyncEnabled);

        var overlay = new World("Overlay");
        var overlaySession = root.WorldManager.OpenWorld(overlay, focus: false);
        overlaySession.SyncEnabled = false;
        overlaySession.Pinned = true;

        int port = FreeUdpPort();
        root.SetupNetworking(port, isServer: true);
        try
        {
            var tracker = root.Registry.Get<DirtyTracker>("DirtyTracker");
            Assert.NotNull(tracker);

            var overlayElement = new Element("OverlayThing");
            overlay.AddElement(overlayElement);
            var overlayProbe = new DirtyProbeComponent();
            overlayElement.AddComponent(overlayProbe);
            overlayProbe.Touch();
            Assert.Equal(0, tracker!.PendingComponentCount);

            // A SyncValue created in the disabled world must leave the legacy
            // registry on the next session pump so no bridge can flush it.
            string legacyKey = $"test/optin/legacy/{Guid.NewGuid():N}";
            var syncElement = new Element("OverlaySync");
            syncElement.AddComponent(new LegacySyncProbeComponent
            {
                Value = new SyncValue<float>(legacyKey, 1f, markDirtyInitially: false),
            });
            overlay.AddElement(syncElement);
            Assert.True(SyncRegistry.Default.TryGet(legacyKey, out _));
            overlaySession.PumpReplication(1f / 60f);
            Assert.False(SyncRegistry.Default.TryGet(legacyKey, out _),
                "a SyncEnabled=false session must claim its values out of the legacy default registry");

            // A replicated world on the same root still reaches the tracker.
            var mainElement = new Element("MainThing");
            main.AddElement(mainElement);
            var mainProbe = new DirtyProbeComponent();
            mainElement.AddComponent(mainProbe);
            mainProbe.Touch();
            Assert.True(tracker.PendingComponentCount > 0);
        }
        finally
        {
            root.Shutdown();
        }
    }

    [Fact]
    public void SuppressedElement_StopsPoseAndValueReplication_UntilCleared()
    {
        BsonConfig.Initialize();
        int port = FreeUdpPort();

        var hostRoot = new GameRoot();
        var hostWorld = hostRoot.CreateWorld("HostWorld");
        hostWorld.Id = Guid.NewGuid();
        hostWorld.AddElement(new Element("Seed") { Uid = Guid.NewGuid() });
        var hostSession = hostRoot.FindWorldSession(hostWorld)!;

        var clientRoot = new GameRoot();
        var clientWorld = new World("ClientWorld") { Id = Guid.NewGuid() };
        var clientSession = clientRoot.WorldManager.OpenWorld(
            clientWorld,
            focus: true,
            authority: WorldAuthority.Remote,
            hiddenPolicy: HiddenWorldPolicy.NetworkOnly);

        using var hostLink = NetworkWorldLink.Host(hostSession, port);
        using var clientLink = NetworkWorldLink.Connect(clientSession, "127.0.0.1", port);

        Assert.True(PumpUntil(hostRoot, clientRoot,
                () => clientWorld.Root.Any(e => e.Name == "Seed"), 8),
            "client never applied the join snapshot");

        var avatar = new Element("Avatar") { Uid = Guid.NewGuid() };
        var probe = new AvatarProbeComponent();
        avatar.AddComponent(probe);
        hostWorld.AddElement(avatar);

        Assert.True(PumpUntil(hostRoot, clientRoot,
                () => clientWorld.Root.Any(e => e.Name == "Avatar"), 8),
            "client never received the avatar create");
        var clientAvatar = clientWorld.Root.First(e => e.Name == "Avatar");
        var clientProbe = clientAvatar.GetComponent<AvatarProbeComponent>();
        Assert.NotNull(clientProbe);

        hostSession.SuppressReplication(avatar);
        Assert.True(hostSession.IsReplicationSuppressed(avatar));

        // Pose change and SyncValue change while suppressed: neither travels.
        avatar.LocalTransform = new TRS(new Vector3(5f, 0f, 0f), Quaternion.Identity, Vector3.One);
        probe.Value.Set(5f);
        PumpFor(hostRoot, clientRoot, TimeSpan.FromMilliseconds(600));

        Assert.Equal(0f, clientAvatar.LocalTransform.Position.X, 2);
        Assert.Equal(0f, clientProbe!.Value.Value, 2);

        // Clearing resumes replication: the next change reaches the client.
        hostSession.ClearReplicationSuppression(avatar);
        Assert.False(hostSession.IsReplicationSuppressed(avatar));
        avatar.LocalTransform = new TRS(new Vector3(9f, 0f, 0f), Quaternion.Identity, Vector3.One);
        probe.Value.Set(9f);

        Assert.True(PumpUntil(hostRoot, clientRoot,
                () => clientAvatar.LocalTransform.Position.X > 8f && clientProbe.Value.Value > 8f, 8),
            $"suppressed element did not resume replicating (x={clientAvatar.LocalTransform.Position.X}, v={clientProbe.Value.Value})");
    }

    private static bool PumpUntil(GameRoot host, GameRoot client, Func<bool> condition, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            host.Update(1f / 60f);
            client.Update(1f / 60f);
            if (condition()) return true;
            Thread.Sleep(5);
        }
        return condition();
    }

    private static void PumpFor(GameRoot host, GameRoot client, TimeSpan duration)
    {
        var deadline = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < deadline)
        {
            host.Update(1f / 60f);
            client.Update(1f / 60f);
            Thread.Sleep(5);
        }
    }

    private static int FreeUdpPort()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
    }

    private sealed class DirtyProbeComponent : ComponentBase
    {
        public void Touch() => MarkDirty();
    }

    private sealed class SyncValueProbeComponent : ComponentBase
    {
        public SyncValue<float> Value { get; } =
            new($"test/optin/{Guid.NewGuid():N}", 1f, markDirtyInitially: false, registerInGlobalRegistry: false);
    }

    private sealed class AvatarProbeComponent : ComponentBase
    {
        public SyncValue<float> Value { get; set; } =
            new("test/optin/avatar/value", 0f, markDirtyInitially: false, registerInGlobalRegistry: false);
    }

    private sealed class LegacySyncProbeComponent : ComponentBase
    {
        public SyncValue<float> Value { get; set; } = null!;
    }
}
