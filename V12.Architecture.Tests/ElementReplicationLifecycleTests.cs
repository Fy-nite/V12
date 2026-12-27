using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.NetworkCable;
using V12.Core.Networking;
using V12.Core.Systems;
using V12.Physics;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Element destruction and replication lifecycle: destroying an element tears
/// down its subtree's components and backend resources, while plain removal
/// stays non-destructive for reparenting.
/// </summary>
public sealed class ElementReplicationLifecycleTests
{
    [Fact]
    public void DestroyElement_Root_DetachesSubtreeAndReleasesPhysicsAndSync()
    {
        var root = new GameRoot();
        using var physics = new PhysicsService { AutoStep = false, Gravity = System.Numerics.Vector3.Zero };
        physics.Initialize(root);
        root.Registry.Register("Physics", physics);
        var system = new PhysicsLocomotionSystem(root);
        system.Initialize(root);
        var world = root.WorldManager.OpenWorld(new World("DestroyRoot"), focus: true).World;

        var survivor = new Element("Survivor");
        AddBody(survivor);
        var survivorProbe = new LifecycleProbe();
        survivor.AddComponent(survivorProbe);
        var survivorSync = new SyncValue<float>(UniqueSyncKey(), 1f, markDirtyInitially: false);
        survivor.AddComponent(new SyncProbe { Value = survivorSync });
        world.AddElement(survivor);

        var doomed = new Element("Doomed");
        var doomedProbe = new LifecycleProbe();
        doomed.AddComponent(doomedProbe);
        var child = new Element("Child");
        var childProbe = new LifecycleProbe();
        child.AddComponent(childProbe);
        var childSync = new SyncValue<float>(UniqueSyncKey(), 2f, markDirtyInitially: false);
        child.AddComponent(new SyncProbe { Value = childSync });
        AddBody(child);
        doomed.AddChild(child);
        world.AddElement(doomed);

        system.Update(1f / 60f);
        Assert.NotNull(child.GetComponent<PhysicsBodyComponent>()!.Body);
        Assert.Equal(2, physics.BodyCount);
        Assert.True(SyncRegistry.Default.TryGet(childSync.Key, out _));

        Assert.True(world.DestroyElement(doomed));

        Assert.Equal(1, doomedProbe.Detached);
        Assert.Equal(1, doomedProbe.Destroyed);
        Assert.Equal(1, childProbe.Detached);
        Assert.Equal(1, childProbe.Destroyed);
        Assert.Null(child.GetComponent<PhysicsBodyComponent>()!.Body);
        Assert.Equal(1, physics.BodyCount);
        Assert.False(SyncRegistry.Default.TryGet(childSync.Key, out _));
        Assert.True(SyncRegistry.Default.TryGet(survivorSync.Key, out _));
        Assert.DoesNotContain(doomed, world.Root);
        Assert.Null(world.FindElementById(doomed.Id));
        Assert.Null(world.FindElementById(child.Id));
        Assert.Equal(0, survivorProbe.Detached);
        Assert.Equal(0, survivorProbe.Destroyed);
        Assert.NotNull(survivor.GetComponent<PhysicsBodyComponent>()!.Body);
    }

    [Fact]
    public void DestroyElement_Nested_DetachesSubtreeOnlyAndRemovesFromParent()
    {
        var root = new GameRoot();
        var world = root.WorldManager.OpenWorld(new World("DestroyNested"), focus: true).World;
        var parent = new Element("Parent");
        var parentProbe = new LifecycleProbe();
        parent.AddComponent(parentProbe);
        var target = new Element("Target");
        var targetProbe = new LifecycleProbe();
        target.AddComponent(targetProbe);
        var grandchild = new Element("Grandchild");
        var grandchildProbe = new LifecycleProbe();
        grandchild.AddComponent(grandchildProbe);
        target.AddChild(grandchild);
        var sibling = new Element("Sibling");
        var siblingProbe = new LifecycleProbe();
        sibling.AddComponent(siblingProbe);
        parent.AddChild(target);
        parent.AddChild(sibling);
        world.AddElement(parent);

        Assert.True(world.DestroyElement(target));

        Assert.Equal(1, targetProbe.Detached);
        Assert.Equal(1, targetProbe.Destroyed);
        Assert.Equal(1, grandchildProbe.Detached);
        Assert.Equal(1, grandchildProbe.Destroyed);
        Assert.Equal(0, parentProbe.Detached);
        Assert.Equal(0, parentProbe.Destroyed);
        Assert.Equal(0, siblingProbe.Detached);
        Assert.Equal(0, siblingProbe.Destroyed);
        Assert.Null(target.Parent);
        Assert.DoesNotContain(target, parent.Children);
        Assert.Contains(sibling, parent.Children);
        Assert.Contains(parent, world.Root);
        Assert.Same(parent, world.FindElementById(parent.Id));
        Assert.Null(world.FindElementById(target.Id));
        Assert.Null(world.FindElementById(grandchild.Id));
    }

    [Fact]
    public void RemoveChild_DoesNotDetachComponents()
    {
        var root = new GameRoot();
        var world = root.WorldManager.OpenWorld(new World("ReparentSafe"), focus: true).World;
        var parent = new Element("Parent");
        var target = new Element("Target");
        var targetProbe = new LifecycleProbe();
        target.AddComponent(targetProbe);
        parent.AddChild(target);
        world.AddElement(parent);

        parent.RemoveChild(target);

        Assert.Equal(0, targetProbe.Detached);
        Assert.Equal(0, targetProbe.Destroyed);
        Assert.NotNull(targetProbe.Owner);
    }

    [Fact]
    public void ReceivedNetworkDelete_DestroysClientSubtreeAndReleasesPhysicsAndSync()
    {
        BsonConfig.Initialize();
        int port = FreeUdpPort();

        var hostRoot = new GameRoot();
        var hostWorld = hostRoot.CreateWorld("HostWorld");
        var hostCrate = new Element("Crate") { Uid = Guid.NewGuid() };
        var hostProbe = new LifecycleProbe();
        hostCrate.AddComponent(hostProbe);
        AddBody(hostCrate);
        var hostChild = new Element("Child") { Uid = Guid.NewGuid() };
        var hostChildProbe = new LifecycleProbe();
        hostChild.AddComponent(hostChildProbe);
        hostChild.AddComponent(new ClientSyncProbe());
        AddBody(hostChild);
        hostCrate.AddChild(hostChild);
        hostWorld.AddElement(hostCrate);
        var hostSession = hostRoot.FindWorldSession(hostWorld)!;

        // Created last so GameRoot.Instance resolves physics to the client that
        // owns the replicated bodies being destroyed by the received delete.
        var clientRoot = new GameRoot();
        using var clientPhysics = new PhysicsService { AutoStep = false, Gravity = System.Numerics.Vector3.Zero };
        clientPhysics.Initialize(clientRoot);
        clientRoot.Registry.Register("Physics", clientPhysics);
        var clientSystem = new PhysicsLocomotionSystem(clientRoot);
        clientSystem.Initialize(clientRoot);

        var clientWorld = new World("ClientWorld");
        var clientSession = clientRoot.WorldManager.OpenWorld(
            clientWorld,
            focus: true,
            authority: WorldAuthority.Remote,
            hiddenPolicy: HiddenWorldPolicy.NetworkOnly);

        using var hostLink = NetworkWorldLink.Host(hostSession, port);
        using var clientLink = NetworkWorldLink.Connect(clientSession, "127.0.0.1", port);

        bool ClientReady()
        {
            var crate = clientWorld.Root.FirstOrDefault(e => e.Name == "Crate");
            var child = crate?.Children.FirstOrDefault(e => e.Name == "Child");
            return crate?.GetComponent<PhysicsBodyComponent>()?.Body != null &&
                   child?.GetComponent<PhysicsBodyComponent>()?.Body != null;
        }

        Assert.True(PumpUntil(hostRoot, clientRoot, clientSystem, ClientReady, 8),
            "client never spawned a body for the replicated crate subtree");

        var clientCrate = clientWorld.Root.First(e => e.Name == "Crate");
        var clientChild = clientCrate.Children.First(e => e.Name == "Child");
        var clientProbe = clientChild.GetComponent<ClientSyncProbe>();
        Assert.True(clientProbe != null,
            "client child components: " + string.Join(", ", clientChild.Components.Select(c => c.GetType().FullName)));
        string clientSyncKey = clientProbe!.Value.Key;
        // The session channel claims a value out of the process-wide registry,
        // so the live registration lives on the client session's scoped registry.
        Assert.Contains(clientSession.Sync.Registry.AllValues(),
            v => v.Key.EndsWith("/" + clientSyncKey, StringComparison.Ordinal));
        Assert.False(SyncRegistry.Default.TryGet(clientSyncKey, out _),
            "a value claimed by the session channel must leave the legacy default registry");
        Assert.Equal(2, clientPhysics.BodyCount);

        Assert.True(hostWorld.DestroyElement(hostCrate));

        Assert.True(PumpUntil(hostRoot, clientRoot, clientSystem,
                () => clientWorld.FindElementById(hostCrate.Id) == null &&
                      clientWorld.FindElementById(hostChild.Id) == null, 8),
            "client never applied the host delete");

        Assert.Null(clientChild.GetComponent<PhysicsBodyComponent>()!.Body);
        Assert.Equal(0, clientPhysics.BodyCount);
        Assert.Equal(0, clientPhysics.StaticBodyCount);
        Assert.False(SyncRegistry.Default.TryGet(clientSyncKey, out _),
            "client sync value stayed registered after delete");
        Assert.DoesNotContain(clientSession.Sync.Registry.AllValues(),
            v => v.Key.EndsWith("/" + clientSyncKey, StringComparison.Ordinal));
        Assert.DoesNotContain(clientWorld.Root, e => e.Name == "Crate");
    }

    [Fact]
    public void ApplyWorldSync_TearsDownDiscardedElementsButPreservesLocalOnlySubtrees()
    {
        BsonConfig.Initialize();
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

        var discarded = new Element("OldDiscarded");
        var discardedProbe = new LifecycleProbe();
        discarded.AddComponent(discardedProbe);
        var discardedSync = new SyncValue<float>(UniqueSyncKey(), 1f, markDirtyInitially: false);
        discarded.AddComponent(new SyncProbe { Value = discardedSync });
        clientWorld.AddElement(discarded);

        var preserved = new Element("LocalRig");
        preserved.AddComponent(new LocalOnlyComponent());
        var preservedProbe = new LifecycleProbe();
        preserved.AddComponent(preservedProbe);
        var preservedSync = new SyncValue<float>(UniqueSyncKey(), 2f, markDirtyInitially: false);
        preserved.AddComponent(new SyncProbe { Value = preservedSync });
        var preservedChild = new Element("Hand");
        var preservedChildProbe = new LifecycleProbe();
        preservedChild.AddComponent(preservedChildProbe);
        preserved.AddChild(preservedChild);
        clientWorld.AddElement(preserved);

        using var hostLink = NetworkWorldLink.Host(hostSession, port);
        using var clientLink = NetworkWorldLink.Connect(clientSession, "127.0.0.1", port);

        Assert.True(WaitUntil(() =>
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            return clientWorld.Root.Any(e => e.Name == "Seed");
        }, 8), "client never applied the host snapshot");

        Assert.Equal(1, discardedProbe.Detached);
        Assert.Equal(1, discardedProbe.Destroyed);
        Assert.False(SyncRegistry.Default.TryGet(discardedSync.Key, out _),
            "discarded snapshot element kept its sync registration");
        Assert.DoesNotContain(discarded, clientWorld.Root);
        Assert.Null(clientWorld.FindElementById(discarded.Id));

        Assert.Equal(0, preservedProbe.Detached);
        Assert.Equal(0, preservedProbe.Destroyed);
        Assert.Equal(0, preservedChildProbe.Detached);
        Assert.Equal(0, preservedChildProbe.Destroyed);
        Assert.Contains(preserved, clientWorld.Root);
        Assert.Same(preserved, clientWorld.FindElementById(preserved.Id));
        Assert.Contains(preservedChild, preserved.Children);
        Assert.True(SyncRegistry.Default.TryGet(preservedSync.Key, out _),
            "preserved local-only subtree lost its sync registration");
    }

    [Fact]
    public void WorldSyncHandlerSnapshot_TearsDownDiscardedElementsButPreservesLocalOnlySubtrees()
    {
        BsonConfig.Initialize();

        var root = new GameRoot();
        var oldWorld = new World("Server_Shared");
        root.WorldManager.OpenWorld(oldWorld, focus: true);

        var discarded = new Element("OldDiscarded");
        var discardedProbe = new LifecycleProbe();
        discarded.AddComponent(discardedProbe);
        var discardedSync = new SyncValue<float>(UniqueSyncKey(), 1f, markDirtyInitially: false);
        discarded.AddComponent(new SyncProbe { Value = discardedSync });
        oldWorld.AddElement(discarded);

        var preserved = new Element("LocalRig");
        preserved.AddComponent(new LocalOnlyComponent());
        var preservedProbe = new LifecycleProbe();
        preserved.AddComponent(preservedProbe);
        var preservedChild = new Element("Hand");
        var preservedChildProbe = new LifecycleProbe();
        preservedChild.AddComponent(preservedChildProbe);
        preserved.AddChild(preservedChild);
        oldWorld.AddElement(preserved);

        var incoming = new World("Shared");
        incoming.AddElement(new Element("Seed"));
        var message = new MessageDTO
        {
            Sender = new Uri("networkcables://test"),
            MessageType = MessageType.WorldSync,
            Message = AncientCompressor.Compress(incoming),
        };

        new WorldSyncHandler(root).HandleWorldSync(message, debugMode: false);

        Assert.Same(oldWorld, root.SelectedWorld);
        Assert.Equal(1, discardedProbe.Detached);
        Assert.Equal(1, discardedProbe.Destroyed);
        Assert.False(SyncRegistry.Default.TryGet(discardedSync.Key, out _),
            "discarded snapshot element kept its sync registration");
        Assert.DoesNotContain(discarded, oldWorld.Root);
        Assert.Null(oldWorld.FindElementById(discarded.Id));

        Assert.Equal(0, preservedProbe.Detached);
        Assert.Equal(0, preservedProbe.Destroyed);
        Assert.Equal(0, preservedChildProbe.Detached);
        Assert.Equal(0, preservedChildProbe.Destroyed);
        Assert.Contains(preserved, oldWorld.Root);
        Assert.Same(preserved, oldWorld.FindElementById(preserved.Id));
        Assert.Contains(preservedChild, preserved.Children);
        Assert.Contains(oldWorld.Root, e => e.Name == "Seed");
    }

    [Fact]
    public void MoveThenDeleteInOneFlush_StillSendsDelete()
    {
        BsonConfig.Initialize();
        var cables = new NetworkCables();
        var tracker = new DirtyTracker(cables, "test://move-delete")
        {
            IsAuthority = true,
            HasConnectedPeer = () => true,
            MaxBatchSize = 0,
        };
        var root = new GameRoot();
        var world = root.CreateWorld("MoveDelete");
        tracker.TrackWorld(world);

        var parentA = new Element("A");
        var target = new Element("Target");
        parentA.AddChild(target);
        var parentB = new Element("B");
        world.AddElement(parentA);
        world.AddElement(parentB);
        tracker.SendDirtyUpdates();

        var initial = DrainWorldDeltas(cables);
        Assert.Contains(initial.SelectMany(d => d.Creates), c => c.Element.Id == parentA.Id);

        parentB.AddChild(target);
        Assert.True(world.DestroyElement(target));
        tracker.SendDirtyUpdates();

        var after = DrainWorldDeltas(cables);
        Assert.Contains(target.Id, after.SelectMany(d => d.Deletes));
        Assert.DoesNotContain(after.SelectMany(d => d.Creates), c => c.Element.Id == target.Id);
    }

    [Fact]
    public void MoveInsideReparentPendingParent_DoesNotQueueDeleteForChild()
    {
        BsonConfig.Initialize();
        var cables = new NetworkCables();
        var tracker = new DirtyTracker(cables, "test://reparent-pending")
        {
            IsAuthority = true,
            HasConnectedPeer = () => true,
            MaxBatchSize = 0,
        };
        var root = new GameRoot();
        var world = root.CreateWorld("ReparentPending");
        tracker.TrackWorld(world);

        var oldParent = new Element("OldParent");
        var pendingParent = new Element("PendingParent");
        var dest = new Element("Dest");
        var child = new Element("Child");
        pendingParent.AddChild(dest);
        pendingParent.AddChild(child);
        oldParent.AddChild(pendingParent);
        var newParent = new Element("NewParent");
        world.AddElement(oldParent);
        world.AddElement(newParent);
        tracker.SendDirtyUpdates();

        var initial = DrainWorldDeltas(cables);
        Assert.Contains(initial.SelectMany(d => d.Creates), c => c.Element.Id == oldParent.Id);

        // Parent is reparented, giving it a pending reparent create; child moves
        // within that pending-create parent before the flush.
        newParent.AddChild(pendingParent);
        dest.AddChild(child);
        tracker.SendDirtyUpdates();

        var after = DrainWorldDeltas(cables);
        Assert.DoesNotContain(child.Id, after.SelectMany(d => d.Deletes));
        Assert.Contains(after.SelectMany(d => d.Creates),
            c => c.Element.Id == pendingParent.Id && c.ParentId == newParent.Id);
        Assert.Contains(after.SelectMany(d => d.Creates),
            c => c.Element.Id == child.Id && c.ParentId == dest.Id);
    }

    [Fact]
    public void MoveInsideFreshPendingParent_DoesNotQueueDeleteForChild()
    {
        BsonConfig.Initialize();
        var cables = new NetworkCables();
        var tracker = new DirtyTracker(cables, "test://fresh-pending")
        {
            IsAuthority = true,
            HasConnectedPeer = () => true,
            MaxBatchSize = 0,
        };
        var root = new GameRoot();
        var world = root.CreateWorld("FreshPending");
        tracker.TrackWorld(world);

        var pendingParent = new Element("PendingParent");
        var dest = new Element("Dest");
        var child = new Element("Child");
        pendingParent.AddChild(dest);
        pendingParent.AddChild(child);
        world.AddElement(pendingParent);
        dest.AddChild(child);
        tracker.SendDirtyUpdates();

        var after = DrainWorldDeltas(cables);
        Assert.DoesNotContain(child.Id, after.SelectMany(d => d.Deletes));
        Assert.Contains(after.SelectMany(d => d.Creates), c => c.Element.Id == pendingParent.Id);
    }

    [Fact]
    public void AddElement_OnNestedElement_RemovesItFromOldParent()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("NestedToRoot");
        var oldParent = new Element("OldParent");
        var child = new Element("Child");
        var grandchild = new Element("Grandchild");
        child.AddChild(grandchild);
        oldParent.AddChild(child);
        world.AddElement(oldParent);

        world.AddElement(child);

        Assert.Null(child.Parent);
        Assert.DoesNotContain(child, oldParent.Children);
        Assert.Contains(child, world.Root);
        Assert.Contains(oldParent, world.Root);
        Assert.Same(child, world.FindElementById(child.Id));
        Assert.Same(grandchild, world.FindElementById(grandchild.Id));
    }

    [Fact]
    public void SpawnParentAndMoveReplicatedChildIntoItInOneFlush_ClientHasSingleChildUnderNewParent()
    {
        BsonConfig.Initialize();
        int port = FreeUdpPort();

        var hostRoot = new GameRoot();
        var hostWorld = hostRoot.CreateWorld("HostWorld");
        var hostA = new Element("A") { Uid = Guid.NewGuid() };
        var hostX = new Element("X") { Uid = Guid.NewGuid() };
        hostX.AddComponent(new LifecycleProbe());
        hostA.AddChild(hostX);
        hostWorld.AddElement(hostA);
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

        // GameRoot.Instance is process-global; a real host and client live in
        // separate processes. Switch it around each side's work in-process.
        var instanceProperty = typeof(GameRoot).GetProperty(
            nameof(GameRoot.Instance), BindingFlags.Public | BindingFlags.Static)!;
        void SetInstance(GameRoot root) => instanceProperty.SetValue(null, root);
        void Pump(GameRoot root)
        {
            SetInstance(root);
            root.Update(1f / 60f);
        }

        bool ClientHasAWithX()
        {
            Pump(hostRoot);
            Pump(clientRoot);
            var a = clientWorld.Root.FirstOrDefault(e => e.Name == "A");
            return a != null && a.Children.Any(e => e.Name == "X" && e.Uid == hostX.Uid);
        }

        Assert.True(WaitUntil(ClientHasAWithX, 8), "client never replicated A with child X");

        var clientXBefore = clientWorld.Root.Single(e => e.Name == "A")
            .Children.Single(e => e.Name == "X" && e.Uid == hostX.Uid);
        var clientProbeBefore = clientXBefore.GetComponent<LifecycleProbe>();
        Assert.NotNull(clientProbeBefore);
        clientXBefore.Description = "runtime-state";

        // Same flush: spawn P as a root, then move the already-replicated X
        // from A into P before either change is pumped.
        SetInstance(hostRoot);
        var hostP = new Element("P") { Uid = Guid.NewGuid() };
        hostWorld.AddElement(hostP);
        hostP.AddChild(hostX);

        bool ClientHasP()
        {
            Pump(hostRoot);
            Pump(clientRoot);
            return clientWorld.Root.Any(e => e.Name == "P" && e.Uid == hostP.Uid);
        }

        Assert.True(WaitUntil(ClientHasP, 8), "client never replicated the new parent P");

        // Pump a short grace period so any trailing delta is applied before checking.
        for (int i = 0; i < 15; i++)
        {
            Pump(hostRoot);
            Pump(clientRoot);
            Thread.Sleep(5);
        }
        SetInstance(clientRoot);

        var clientA = clientWorld.Root.Single(e => e.Name == "A");
        var clientP = clientWorld.Root.Single(e => e.Name == "P");
        var allX = Enumerate(clientWorld.Root)
            .Where(e => e.Name == "X" && e.Uid == hostX.Uid)
            .ToList();

        Assert.True(allX.Count == 1,
            $"client has {allX.Count} X element(s) for uid {hostX.Uid}: " +
            string.Join(", ", allX.Select(x => $"parent={x.Parent?.Name ?? "root"} id={x.Id}")));
        Assert.Same(clientP, allX[0].Parent);
        Assert.Contains(allX[0], clientP.Children);
        Assert.DoesNotContain(clientA.Children, e => e.Name == "X");
        Assert.Same(clientXBefore, allX[0]);
        Assert.Same(clientProbeBefore, allX[0].GetComponent<LifecycleProbe>());
        Assert.Equal("runtime-state", allX[0].Description);
        Assert.Equal(0, clientProbeBefore!.Detached);
        Assert.Equal(0, clientProbeBefore.Destroyed);
    }

    [Fact]
    public void DirtyTracker_ChildAdd_ResolvesOwningWorldFromTrackedWorldsNotGlobalRoot()
    {
        BsonConfig.Initialize();
        var cables = new NetworkCables();
        var tracker = new DirtyTracker(cables, "test://owning-world")
        {
            IsAuthority = true,
            HasConnectedPeer = () => true,
            MaxBatchSize = 0,
        };

        var hostRoot = new GameRoot();
        var hostWorld = hostRoot.CreateWorld("HostWorld");
        var parent = new Element("Parent");
        hostWorld.AddElement(parent);
        tracker.TrackWorld(hostWorld);
        tracker.SendDirtyUpdates();
        DrainWorldDeltas(cables);

        // Another root becomes the process-wide instance, as if a client were
        // created in the same process after the host.
        var otherRoot = new GameRoot();
        Assert.Same(otherRoot, GameRoot.Instance);

        var child = new Element("Child");
        parent.AddChild(child);
        tracker.SendDirtyUpdates();

        var creates = DrainWorldDeltas(cables).SelectMany(d => d.Creates).ToList();
        Assert.Contains(creates, c =>
            c.Element.Id == child.Id &&
            c.ParentId == parent.Id &&
            c.WorldId == hostWorld.Id);
    }

    private static IEnumerable<IWorldElement> Enumerate(IEnumerable<IWorldElement> roots)
    {
        foreach (var root in roots)
        {
            yield return root;
            foreach (var child in Enumerate(root.Children))
                yield return child;
        }
    }

    private static List<WorldDeltaDTO> DrainWorldDeltas(NetworkCables cables)
    {
        var deltas = new List<WorldDeltaDTO>();
        while (cables.SendQueue.TryDequeue(out var message))
        {
            if (message.MessageType != MessageType.WorldDelta) continue;
            var dto = AncientCompressor.Decompress<WorldDeltaDTO>(message.Message);
            if (dto != null) deltas.Add(dto);
        }
        return deltas;
    }

    private static bool WaitUntil(Func<bool> condition, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(5);
        }

        return condition();
    }

    private static bool PumpUntil(
        GameRoot hostRoot,
        GameRoot clientRoot,
        PhysicsLocomotionSystem clientSystem,
        Func<bool> condition,
        int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            clientSystem.Update(1f / 60f);
            if (condition()) return true;
            Thread.Sleep(5);
        }

        return condition();
    }

    private static int FreeUdpPort()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
    }

    private static void AddBody(Element element)
    {
        element.AddComponent(new PhysicsBodyComponent());
        element.AddComponent(new ColliderComponent(MeshShape.Box, 1f, 1f, 1f));
    }

    private static string UniqueSyncKey() => $"test/lifecycle/{Guid.NewGuid():N}";

    private sealed class LifecycleProbe : ComponentBase
    {
        public int Detached;
        public int Destroyed;

        public override void OnDetach(IWorldElement worldElement)
        {
            Detached++;
            base.OnDetach(worldElement);
        }

        public override void OnDestroy()
        {
            Destroyed++;
            base.OnDestroy();
        }
    }

    private sealed class SyncProbe : ComponentBase
    {
        public SyncValue<float> Value { get; set; } =
            new($"test/lifecycle/default/{Guid.NewGuid():N}", 0f, markDirtyInitially: false);
    }

    private sealed class ClientSyncProbe : ComponentBase
    {
        public SyncValue<float> Value { get; set; } =
            new("test/lifecycle/client/value", 0f, markDirtyInitially: true);
    }
}
