using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Threading;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Core.Networking;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Peers own independent floating-origin bubbles. Element poses and creates
/// travel as double-precision global positions and are converted into each
/// receiver's own origin, so two peers far apart still agree on where every
/// element is in the world.
/// </summary>
public sealed class IndependentOriginSyncTests
{
    [Fact]
    public void ClientOwnedPose_ConvertsBetweenIndependentPeerOrigins()
    {
        int port = FreeUdpPort();

        var hostRoot = new GameRoot();
        var hostWorld = hostRoot.CreateWorld("HostWorld");
        hostWorld.Id = Guid.NewGuid();
        var hostElement = new Element("Probe") { Uid = Guid.NewGuid() };
        hostWorld.AddElement(hostElement);
        var hostSession = hostRoot.FindWorldSession(hostWorld)!;

        var clientRootA = new GameRoot();
        var worldA = new World("ClientA") { Id = Guid.NewGuid() };
        var sessionA = clientRootA.WorldManager.OpenWorld(
            worldA, focus: true, authority: WorldAuthority.Remote,
            hiddenPolicy: HiddenWorldPolicy.NetworkOnly);

        var clientRootB = new GameRoot();
        var worldB = new World("ClientB") { Id = Guid.NewGuid() };
        var sessionB = clientRootB.WorldManager.OpenWorld(
            worldB, focus: true, authority: WorldAuthority.Remote,
            hiddenPolicy: HiddenWorldPolicy.NetworkOnly);

        using var hostLink = NetworkWorldLink.Host(hostSession, port);
        var joins = new List<long>();
        hostLink.ClientJoined += id => { lock (joins) joins.Add(id); };

        long idA = 0, idB = 0;
        var deadline = Stopwatch.StartNew();

        void PumpAll()
        {
            sessionA.LocalPlayerId = idA;
            sessionB.LocalPlayerId = idB;
            hostRoot.Update(1f / 60f);
            clientRootA.Update(1f / 60f);
            clientRootB.Update(1f / 60f);
            Thread.Sleep(5);
        }

        using var linkA = NetworkWorldLink.Connect(sessionA, "127.0.0.1", port);
        while (deadline.Elapsed < TimeSpan.FromSeconds(8) &&
               (worldA.Root.Count == 0 || JoinCount(joins) < 1))
            PumpAll();
        idA = JoinAt(joins, 0);

        deadline.Restart();
        using var linkB = NetworkWorldLink.Connect(sessionB, "127.0.0.1", port);
        while (deadline.Elapsed < TimeSpan.FromSeconds(10) &&
               (worldB.Root.Count == 0 || JoinCount(joins) < 2))
            PumpAll();
        idB = JoinAt(joins, 1);

        Assert.True(idA > 0 && idB > 0 && idA != idB,
            $"both clients need distinct player ids (got {idA}, {idB})");
        Assert.True(hostWorld.Root.Count == 1 && worldA.Root.Count == 1 && worldB.Root.Count == 1,
            "all three peers must hold the single probe root");

        // Each peer re-centres its own bubble independently. The probe is a
        // root element, so rebasing moves its local pose by the same shift as
        // the world origin; its global position stays at zero on every peer.
        hostWorld.RebaseOrigin(new Vector3(120f, 0f, -80f));
        worldA.RebaseOrigin(new Vector3(-300f, 0f, 145f));
        worldB.RebaseOrigin(new Vector3(460f, 0f, 275f));

        // Host-authored pose: both clients must land at the same global point,
        // each stored relative to its own origin.
        var hostTarget = new Vector3(-90.5f, 8.25f, 210.75f);
        var hostTrs = hostElement.LocalTransform;
        hostTrs.Position = Local(hostTarget, hostWorld.Origin);
        hostElement.LocalTransform = hostTrs;

        deadline.Restart();
        while (deadline.Elapsed < TimeSpan.FromSeconds(6) &&
               (Distance(worldA.GlobalPositionOf(worldA.Root[0]), hostTarget) > 1e-3 ||
                Distance(worldB.GlobalPositionOf(worldB.Root[0]), hostTarget) > 1e-3))
            PumpAll();

        Assert.True(Distance(worldA.GlobalPositionOf(worldA.Root[0]), hostTarget) < 1e-3,
            $"client A landed at {worldA.GlobalPositionOf(worldA.Root[0])}, expected {hostTarget}");
        Assert.True(Distance(worldB.GlobalPositionOf(worldB.Root[0]), hostTarget) < 1e-3,
            $"client B landed at {worldB.GlobalPositionOf(worldB.Root[0])}, expected {hostTarget}");
        AssertClose(worldA.Root[0].LocalTransform.Position, Local(hostTarget, worldA.Origin));
        AssertClose(worldB.Root[0].LocalTransform.Position, Local(hostTarget, worldB.Origin));

        Assert.True(hostLink.AssignSimulatingUser(hostElement, idA));
        deadline.Restart();
        while (deadline.Elapsed < TimeSpan.FromSeconds(5) &&
               (sessionA.Authorities.GetSimulatingPlayer(worldA, worldA.Root[0]) != idA ||
                sessionB.Authorities.GetSimulatingPlayer(worldB, worldB.Root[0]) != idA))
            PumpAll();
        Assert.Equal(idA, sessionA.Authorities.GetSimulatingPlayer(worldA, worldA.Root[0]));

        // Client A authors the probe's pose in its own bubble coordinates.
        var elementA = worldA.Root[0];
        var targetGlobal = new Vector3(250.25f, 12.5f, -175.75f);
        var trs = elementA.LocalTransform;
        trs.Position = new Vector3(
            (float)(targetGlobal.X - worldA.Origin.X),
            (float)(targetGlobal.Y - worldA.Origin.Y),
            (float)(targetGlobal.Z - worldA.Origin.Z));
        elementA.LocalTransform = trs;

        deadline.Restart();
        while (deadline.Elapsed < TimeSpan.FromSeconds(6) &&
               (Distance(hostWorld.GlobalPositionOf(hostElement), targetGlobal) > 1e-3 ||
                Distance(worldB.GlobalPositionOf(worldB.Root[0]), targetGlobal) > 1e-3))
            PumpAll();

        Assert.True(Distance(hostWorld.GlobalPositionOf(hostElement), targetGlobal) < 1e-3,
            $"host landed at {hostWorld.GlobalPositionOf(hostElement)}, expected {targetGlobal}");
        Assert.True(Distance(worldB.GlobalPositionOf(worldB.Root[0]), targetGlobal) < 1e-3,
            $"client B landed at {worldB.GlobalPositionOf(worldB.Root[0])}, expected {targetGlobal}");

        // Each replica is expressed in its receiver's own origin frame.
        AssertClose(hostElement.LocalTransform.Position, Local(targetGlobal, hostWorld.Origin));
        AssertClose(worldB.Root[0].LocalTransform.Position, Local(targetGlobal, worldB.Origin));
    }

    [Fact]
    public void HostCreate_PlacesSpawnedElementInEachReceiversOrigin()
    {
        int port = FreeUdpPort();

        var hostRoot = new GameRoot();
        var hostWorld = hostRoot.CreateWorld("HostWorld");
        hostWorld.Id = Guid.NewGuid();
        var hostSeed = new Element("Seed") { Uid = Guid.NewGuid() };
        hostWorld.AddElement(hostSeed);
        var hostSession = hostRoot.FindWorldSession(hostWorld)!;

        var clientRoot = new GameRoot();
        var clientWorld = new World("ClientWorld") { Id = Guid.NewGuid() };
        var clientSession = clientRoot.WorldManager.OpenWorld(
            clientWorld, focus: true, authority: WorldAuthority.Remote,
            hiddenPolicy: HiddenWorldPolicy.NetworkOnly);

        using var hostLink = NetworkWorldLink.Host(hostSession, port);
        using var clientLink = NetworkWorldLink.Connect(clientSession, "127.0.0.1", port);

        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(8) && clientWorld.Root.Count == 0)
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            Thread.Sleep(5);
        }
        Assert.True(clientLink.IsConnected, "client did not connect");
        Assert.Single(clientWorld.Root);

        // Move the two bubbles apart after the join snapshot was taken.
        hostWorld.RebaseOrigin(new Vector3(600f, 0f, -250f));
        clientWorld.RebaseOrigin(new Vector3(-800f, 0f, 900f));

        var targetGlobal = new Vector3(150.5f, 3.25f, -625.75f);
        var spawned = new Element("Spawned") { Uid = Guid.NewGuid() };
        if (!Matrix4x4.Invert(hostSeed.WorldTransform, out var inverseParent))
            throw new InvalidOperationException("seed transform is not invertible");
        var hostLocal = Vector3.Transform(
            new Vector3(
                (float)(targetGlobal.X - hostWorld.Origin.X),
                (float)(targetGlobal.Y - hostWorld.Origin.Y),
                (float)(targetGlobal.Z - hostWorld.Origin.Z)),
            inverseParent);
        spawned.LocalTransform = new TRS(hostLocal, Quaternion.Identity, Vector3.One);
        hostSeed.AddChild(spawned);

        deadline.Restart();
        IWorldElement? clientSpawned = null;
        while (deadline.Elapsed < TimeSpan.FromSeconds(6))
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            Thread.Sleep(5);

            clientSpawned = FindByName(clientWorld.Root[0], "Spawned");
            if (clientSpawned != null &&
                Distance(clientWorld.GlobalPositionOf(clientSpawned), targetGlobal) < 1e-3)
                break;
        }

        Assert.NotNull(clientSpawned);
        Assert.True(Distance(clientWorld.GlobalPositionOf(clientSpawned!), targetGlobal) < 1e-3,
            $"client placed create at {clientWorld.GlobalPositionOf(clientSpawned!)}, expected {targetGlobal}");
        Assert.True(hostSeed.Children.Count == 1 &&
                    Distance(hostWorld.GlobalPositionOf(spawned), targetGlobal) < 1e-3);
        Assert.True(Distance(clientWorld.GlobalPositionOf(clientWorld.Root[0].Children[0]), targetGlobal) < 1e-3);
    }

    private static IWorldElement? FindByName(IWorldElement element, string name)
    {
        if (string.Equals(element.Name, name, StringComparison.Ordinal))
            return element;
        foreach (var child in element.Children)
        {
            var found = FindByName(child, name);
            if (found != null) return found;
        }
        return null;
    }

    private static Vector3 Local(Vector3 global, WorldOffset origin)
        => new(
            (float)(global.X - origin.X),
            (float)(global.Y - origin.Y),
            (float)(global.Z - origin.Z));

    private static double Distance(WorldOffset position, Vector3 target)
    {
        double dx = position.X - target.X;
        double dy = position.Y - target.Y;
        double dz = position.Z - target.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static void AssertClose(Vector3 actual, Vector3 expected)
    {
        Assert.True((actual - expected).Length() < 1e-3f,
            $"expected {expected}, got {actual}");
    }

    private static int JoinCount(List<long> joins)
    {
        lock (joins) return joins.Count;
    }

    private static long JoinAt(List<long> joins, int index)
    {
        lock (joins) return joins.Count > index ? joins[index] : 0L;
    }

    private static int FreeUdpPort()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
    }
}
