using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Threading;
using V12.Basic.Commands;
using V12.Basic.Launcher;
using V12.Basic.Tools;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Core.Networking;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Editor edits travel as <see cref="MessageType.Command"/> messages. A client
/// sends to the host, the host checks that the sender simulates the element,
/// applies it, and forwards it to the other peers. Remote application bypasses
/// the local undo history.
/// </summary>
public sealed class EditorCommandNetworkTests
{
    private sealed class FakeHub
    {
        public List<FakeTransport> Peers { get; } = new();

        public FakeTransport Add(bool isHost, long playerId = 0L)
        {
            var peer = new FakeTransport(this) { IsHost = isHost, PlayerId = playerId };
            Peers.Add(peer);
            return peer;
        }

        public void SendToServer(FakeTransport from, MessageDTO message)
        {
            foreach (var peer in Peers)
            {
                if (peer.IsHost)
                    peer.ReceiveCommand(from.PlayerId, message);
            }
        }

        public void SendToAll(FakeTransport from, MessageDTO message)
        {
            foreach (var peer in Peers)
            {
                if (peer == from || !from.IsHost || peer.IsHost)
                    continue;

                peer.ReceiveServer(message);
            }
        }
    }

    private sealed class FakeTransport : IEditorCommandTransport
    {
        private readonly FakeHub _hub;

        public FakeTransport(FakeHub hub) => _hub = hub;

        public bool IsHost { get; init; }
        public long PlayerId { get; init; }
        public int SentCount { get; private set; }

        public bool SendToServer(MessageDTO message)
        {
            SentCount++;
            _hub.SendToServer(this, message);
            return true;
        }

        public bool SendToAll(MessageDTO message)
        {
            SentCount++;
            _hub.SendToAll(this, message);
            return true;
        }

        public event Action<long, MessageDTO>? CommandReceived;
        public event Action<MessageDTO>? ServerMessage;

        public void ReceiveCommand(long playerId, MessageDTO message)
            => CommandReceived?.Invoke(playerId, message);

        public void ReceiveServer(MessageDTO message)
            => ServerMessage?.Invoke(message);
    }

    private sealed class Pair
    {
        public GameRoot HostRoot = null!;
        public World HostWorld = null!;
        public Element HostElement = null!;
        public WorldSession HostSession = null!;

        public GameRoot ClientRoot = null!;
        public World ClientWorld = null!;
        public Element ClientElement = null!;
        public WorldSession ClientSession = null!;

        public FakeTransport HostTransport = null!;
        public FakeTransport ClientTransport = null!;
        public EditorCommandNetwork HostNetwork = null!;
        public EditorCommandNetwork ClientNetwork = null!;
    }

    private static Pair CreatePair(long ownerPlayerId = 7L, long clientPlayerId = 7L)
    {
        var uid = Guid.NewGuid();
        var pair = new Pair();

        pair.HostRoot = new GameRoot();
        pair.HostWorld = pair.HostRoot.CreateWorld("HostWorld");
        pair.HostElement = new Element("Probe")
        {
            Uid = uid,
            LocalTransform = new TRS(new Vector3(1f, 2f, 3f)),
        };
        pair.HostWorld.AddElement(pair.HostElement);
        pair.HostSession = pair.HostRoot.FindWorldSession(pair.HostWorld)!;
        pair.HostSession.Authority = WorldAuthority.Hosted;

        pair.ClientRoot = new GameRoot();
        pair.ClientWorld = pair.ClientRoot.CreateWorld("ClientWorld");
        pair.ClientWorld.Id = pair.HostWorld.Id;
        pair.ClientElement = new Element("Probe")
        {
            Uid = uid,
            LocalTransform = new TRS(new Vector3(1f, 2f, 3f)),
        };
        pair.ClientWorld.AddElement(pair.ClientElement);
        pair.ClientSession = pair.ClientRoot.FindWorldSession(pair.ClientWorld)!;
        pair.ClientSession.Authority = WorldAuthority.Remote;
        pair.ClientSession.LocalPlayerId = clientPlayerId;

        pair.HostSession.Authorities.Assign(pair.HostWorld, pair.HostElement, ownerPlayerId);
        pair.ClientSession.Authorities.Assign(pair.ClientWorld, pair.ClientElement, clientPlayerId);

        var hub = new FakeHub();
        pair.HostTransport = hub.Add(isHost: true);
        pair.ClientTransport = hub.Add(isHost: false, clientPlayerId);

        pair.HostNetwork = new EditorCommandNetwork(pair.HostSession, pair.HostTransport);
        pair.ClientNetwork = new EditorCommandNetwork(pair.ClientSession, pair.ClientTransport);
        return pair;
    }

    private static ToolContext Context(
        GameRoot root,
        IWorldElement owner,
        IWorldElement hit)
    {
        var toolHit = new ToolHit
        {
            HasHit = true,
            Element = hit,
            Point = hit.LocalTransform.Position,
            Normal = Vector3.UnitY,
        };

        return new ToolContext(root, owner, null, null, toolHit, 0.1f, false, false, false);
    }

    private sealed class ThreePeers : IDisposable
    {
        public GameRoot SecondRoot = null!;
        public World SecondWorld = null!;
        public Element SecondElement = null!;
        public WorldSession SecondSession = null!;

        public FakeTransport HostTransport = null!;
        public FakeTransport ClientTransport = null!;
        public FakeTransport SecondTransport = null!;

        public EditorCommandNetwork HostNetwork = null!;
        public EditorCommandNetwork ClientNetwork = null!;
        public EditorCommandNetwork SecondNetwork = null!;

        public void Dispose()
        {
            HostNetwork.Dispose();
            ClientNetwork.Dispose();
            SecondNetwork.Dispose();
        }
    }

    private static ThreePeers CreateThreePeers(Pair pair, long secondPlayerId = 8L)
    {
        var peers = new ThreePeers();

        peers.SecondRoot = new GameRoot();
        peers.SecondWorld = peers.SecondRoot.CreateWorld("SecondClientWorld");
        peers.SecondWorld.Id = pair.HostWorld.Id;
        peers.SecondElement = new Element("Probe")
        {
            Uid = pair.HostElement.Uid,
            LocalTransform = pair.HostElement.LocalTransform,
        };
        peers.SecondWorld.AddElement(peers.SecondElement);
        peers.SecondSession = peers.SecondRoot.FindWorldSession(peers.SecondWorld)!;
        peers.SecondSession.Authority = WorldAuthority.Remote;
        peers.SecondSession.LocalPlayerId = secondPlayerId;

        var hub = new FakeHub();
        peers.HostTransport = hub.Add(isHost: true);
        peers.ClientTransport = hub.Add(isHost: false, 7L);
        peers.SecondTransport = hub.Add(isHost: false, secondPlayerId);

        peers.HostNetwork = new EditorCommandNetwork(pair.HostSession, peers.HostTransport);
        peers.ClientNetwork = new EditorCommandNetwork(pair.ClientSession, peers.ClientTransport);
        peers.SecondNetwork = new EditorCommandNetwork(peers.SecondSession, peers.SecondTransport);
        return peers;
    }

    [Fact]
    public void ClientTransformReachesHostAndIsRelayed()
    {
        var pair = CreatePair();
        var secondRoot = new GameRoot();
        var secondWorld = secondRoot.CreateWorld("SecondClientWorld");
        secondWorld.Id = pair.HostWorld.Id;
        var secondElement = new Element("Probe") { Uid = pair.HostElement.Uid };
        secondWorld.AddElement(secondElement);
        var secondSession = secondRoot.FindWorldSession(secondWorld)!;
        secondSession.Authority = WorldAuthority.Remote;
        secondSession.LocalPlayerId = 8L;

        var hub = new FakeHub();
        // Rebuild the pair's transports onto a hub with three peers so the
        // host's relay can reach the second client.
        var hostTransport = hub.Add(isHost: true);
        var clientTransport = hub.Add(isHost: false, 7L);
        var secondTransport = hub.Add(isHost: false, 8L);

        using var hostNetwork = new EditorCommandNetwork(pair.HostSession, hostTransport);
        using var clientNetwork = new EditorCommandNetwork(pair.ClientSession, clientTransport);
        using var secondNetwork = new EditorCommandNetwork(secondSession, secondTransport);

        var before = pair.ClientElement.LocalTransform;
        var after = new TRS(
            new Vector3(4f, 5f, 6f),
            Quaternion.CreateFromYawPitchRoll(0.5f, 0f, 0f),
            Vector3.One);

        Assert.True(clientNetwork.SendTransform(pair.ClientElement, before, after));

        Assert.Equal(after.Position, pair.HostElement.LocalTransform.Position);
        Assert.Equal(after.Rotation, pair.HostElement.LocalTransform.Rotation);
        Assert.Equal(1, hostNetwork.AppliedCommands);
        Assert.Equal(after.Position, secondElement.LocalTransform.Position);
        Assert.Equal(1, secondNetwork.AppliedCommands);
    }

    [Fact]
    public void ClientDeleteReachesHostAndIsRelayed()
    {
        var pair = CreatePair();
        var secondRoot = new GameRoot();
        var secondWorld = secondRoot.CreateWorld("SecondClientWorld");
        secondWorld.Id = pair.HostWorld.Id;
        var secondElement = new Element("Probe") { Uid = pair.HostElement.Uid };
        secondWorld.AddElement(secondElement);
        var secondSession = secondRoot.FindWorldSession(secondWorld)!;
        secondSession.Authority = WorldAuthority.Remote;
        secondSession.LocalPlayerId = 8L;

        var hub = new FakeHub();
        var hostTransport = hub.Add(isHost: true);
        var clientTransport = hub.Add(isHost: false, 7L);
        var secondTransport = hub.Add(isHost: false, 8L);

        using var hostNetwork = new EditorCommandNetwork(pair.HostSession, hostTransport);
        using var clientNetwork = new EditorCommandNetwork(pair.ClientSession, clientTransport);
        using var secondNetwork = new EditorCommandNetwork(secondSession, secondTransport);

        Assert.True(clientNetwork.SendDelete(pair.ClientElement));

        Assert.DoesNotContain(pair.HostElement, pair.HostWorld.Root);
        Assert.Equal(1, hostNetwork.AppliedCommands);
        Assert.DoesNotContain(secondElement, secondWorld.Root);
        Assert.Equal(1, secondNetwork.AppliedCommands);
    }

    [Fact]
    public void CommandFromAnUnassignedPlayerIsRejected()
    {
        var pair = CreatePair(ownerPlayerId: 42L, clientPlayerId: 7L);
        var before = pair.HostElement.LocalTransform;
        var after = new TRS(new Vector3(9f, 9f, 9f));

        Assert.True(pair.ClientNetwork.SendTransform(pair.ClientElement, before, after));

        Assert.Equal(before.Position, pair.HostElement.LocalTransform.Position);
        Assert.Equal(0, pair.HostNetwork.AppliedCommands);
    }

    [Fact]
    public void HostTransformReachesClient()
    {
        var pair = CreatePair();
        var before = pair.HostElement.LocalTransform;
        var after = new TRS(new Vector3(-1f, -2f, -3f));

        Assert.True(pair.HostNetwork.SendTransform(pair.HostElement, before, after));

        Assert.Equal(after.Position, pair.ClientElement.LocalTransform.Position);
        Assert.Equal(1, pair.ClientNetwork.AppliedCommands);
    }

    [Fact]
    public void WorldEditorRotateAndDeleteReplicateThroughTheNetwork()
    {
        var pair = CreatePair();
        var selection = new SelectionService();
        var history = new CommandHistory();
        pair.ClientRoot.Registry.Register("SelectionService", selection);
        pair.ClientRoot.Registry.Register("CommandHistory", history);

        var tool = new WorldEditorTool
        {
            CommandNetwork = pair.ClientNetwork,
            Mode = WorldEditMode.Rotate,
        };

        var context = Context(pair.ClientRoot, pair.ClientElement, pair.ClientElement);
        tool.Enter(context);
        selection.Select(pair.ClientElement);

        var before = pair.ClientElement.LocalTransform;
        tool.Primary(context);

        Assert.NotEqual(before.Rotation, pair.ClientElement.LocalTransform.Rotation);
        Assert.Equal(
            pair.ClientElement.LocalTransform.Rotation,
            pair.HostElement.LocalTransform.Rotation);
        Assert.Equal(1, pair.HostNetwork.AppliedCommands);
        Assert.True(history.CanUndo);

        tool.Mode = WorldEditMode.Delete;
        tool.Primary(context);

        Assert.DoesNotContain(pair.ClientElement, pair.ClientWorld.Root);
        Assert.DoesNotContain(pair.HostElement, pair.HostWorld.Root);
        Assert.Equal(2, pair.HostNetwork.AppliedCommands);
    }

    [Fact]
    public void RealWorldLinkCarriesAnEditorTransformToTheClient()
    {
        int port = FreeUdpPort();
        var uid = Guid.NewGuid();

        var hostRoot = new GameRoot();
        var hostWorld = hostRoot.CreateWorld("HostWorld");
        var hostElement = new Element("Probe")
        {
            Uid = uid,
            LocalTransform = new TRS(Vector3.Zero),
        };
        hostWorld.AddElement(hostElement);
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

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !clientWorld.Root.Any(e => e.Uid == uid))
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            Thread.Sleep(5);
        }

        var clientElement = clientWorld.Root.FirstOrDefault(e => e.Uid == uid);
        Assert.NotNull(clientElement);

        using var hostNetwork = EditorCommandNetwork.Attach(hostSession);
        using var clientNetwork = EditorCommandNetwork.Attach(clientSession);
        Assert.NotNull(hostNetwork);
        Assert.NotNull(clientNetwork);

        var after = new TRS(new Vector3(7f, 8f, 9f));
        hostElement.LocalTransform = after;

        Assert.True(hostNetwork!.SendTransform(hostElement, default, after));

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
               && Vector3.Distance(clientElement!.LocalTransform.Position, after.Position) > 1e-4f)
        {
            hostRoot.Update(1f / 60f);
            clientRoot.Update(1f / 60f);
            Thread.Sleep(5);
        }

        Assert.Equal(after.Position, clientElement!.LocalTransform.Position);
        Assert.True(clientNetwork!.AppliedCommands >= 1,
            "client did not apply the editor command");
    }

    [Fact]
    public void ClientSpawnAppearsOnHostAndBothClients()
    {
        var pair = CreatePair();
        var secondRoot = new GameRoot();
        var secondWorld = secondRoot.CreateWorld("SecondClientWorld");
        secondWorld.Id = pair.HostWorld.Id;
        var secondSession = secondRoot.FindWorldSession(secondWorld)!;
        secondSession.Authority = WorldAuthority.Remote;
        secondSession.LocalPlayerId = 8L;

        var hub = new FakeHub();
        var hostTransport = hub.Add(isHost: true);
        var clientTransport = hub.Add(isHost: false, 7L);
        var secondTransport = hub.Add(isHost: false, 8L);

        using var hostNetwork = new EditorCommandNetwork(pair.HostSession, hostTransport);
        using var clientNetwork = new EditorCommandNetwork(pair.ClientSession, clientTransport);
        using var secondNetwork = new EditorCommandNetwork(secondSession, secondTransport);

        var uid = Guid.NewGuid();
        var authored = new Element("Spawned")
        {
            Uid = uid,
            LocalTransform = new TRS(new Vector3(1f, 2f, 3f)),
        };
        authored.AddComponent(new MeshComponent
        {
            Name = "Mesh",
            Shape = MeshShape.Box,
            Width = 2f,
            Height = 3f,
            Depth = 4f,
        });

        Assert.True(clientNetwork.SendSpawn(authored, actor: pair.ClientElement));

        var hostSpawn = pair.HostWorld.Root.FirstOrDefault(e => e.Uid == uid);
        Assert.NotNull(hostSpawn);
        Assert.NotEqual(authored.Id, hostSpawn!.Id);
        Assert.Equal(new Vector3(1f, 2f, 3f), hostSpawn.LocalTransform.Position);
        Assert.NotNull(hostSpawn.GetComponent<MeshComponent>());

        var authorSpawn = pair.ClientWorld.Root.FirstOrDefault(e => e.Uid == uid);
        var secondSpawn = secondWorld.Root.FirstOrDefault(e => e.Uid == uid);
        Assert.NotNull(authorSpawn);
        Assert.NotNull(secondSpawn);
        Assert.Equal(hostSpawn.Id, authorSpawn!.Id);
        Assert.Equal(hostSpawn.Id, secondSpawn!.Id);

        Assert.Equal(1, hostNetwork.AppliedCommands);
        Assert.Equal(1, clientNetwork.AppliedCommands);
        Assert.Equal(1, secondNetwork.AppliedCommands);
    }

    [Fact]
    public void WorldEditorSpawnOnClientReplicatesToHostAndBack()
    {
        var pair = CreatePair();
        var selection = new SelectionService();
        var history = new CommandHistory();
        pair.ClientRoot.Registry.Register("SelectionService", selection);
        pair.ClientRoot.Registry.Register("CommandHistory", history);

        var tool = new WorldEditorTool
        {
            CommandNetwork = pair.ClientNetwork,
            Mode = WorldEditMode.Spawn,
        };

        var context = Context(pair.ClientRoot, pair.ClientElement, pair.ClientElement);
        tool.Enter(context);
        tool.Primary(context);

        var hostSpawn = pair.HostWorld.Root.FirstOrDefault(e => e.Name == "Spawned");
        Assert.NotNull(hostSpawn);
        Assert.NotEqual(Guid.Empty, hostSpawn!.Uid);
        Assert.NotNull(hostSpawn.GetComponent<MeshComponent>());

        var clientSpawn = pair.ClientWorld.Root.FirstOrDefault(e => e.Uid == hostSpawn.Uid);
        Assert.NotNull(clientSpawn);
        Assert.Equal(hostSpawn.Id, clientSpawn!.Id);

        Assert.Equal(1, pair.HostNetwork.AppliedCommands);
        Assert.Equal(1, pair.ClientNetwork.AppliedCommands);
        Assert.False(history.CanUndo);
    }

    [Fact]
    public void HostSpawnReachesClientWithTheHostId()
    {
        var pair = CreatePair();
        var spawn = new Element("HostSpawn")
        {
            Uid = Guid.NewGuid(),
            LocalTransform = new TRS(new Vector3(5f, 6f, 7f)),
        };
        spawn.AddComponent(new MeshComponent
        {
            Name = "Mesh",
            Shape = MeshShape.Box,
        });
        pair.HostWorld.AddElement(spawn);

        Assert.True(pair.HostNetwork.SendSpawn(spawn));

        var clientSpawn = pair.ClientWorld.Root.FirstOrDefault(e => e.Uid == spawn.Uid);
        Assert.NotNull(clientSpawn);
        Assert.Equal(spawn.Id, clientSpawn!.Id);
        Assert.Equal(new Vector3(5f, 6f, 7f), clientSpawn.LocalTransform.Position);
        Assert.NotNull(clientSpawn.GetComponent<MeshComponent>());
        Assert.Equal(1, pair.ClientNetwork.AppliedCommands);
    }

    [Fact]
    public void SpawnFromAnUnassignedActorIsRejected()
    {
        var pair = CreatePair(ownerPlayerId: 42L, clientPlayerId: 7L);
        var authored = new Element("Spawned")
        {
            Uid = Guid.NewGuid(),
            LocalTransform = new TRS(new Vector3(1f, 1f, 1f)),
        };

        Assert.True(pair.ClientNetwork.SendSpawn(authored, actor: pair.ClientElement));

        Assert.DoesNotContain(pair.HostWorld.Root, e => e.Uid == authored.Uid);
        Assert.Equal(0, pair.HostNetwork.AppliedCommands);
    }

    [Fact]
    public void ClientUndoAndRedoTransformReachHostAndAnotherClient()
    {
        var pair = CreatePair();
        using var peers = CreateThreePeers(pair);

        var selection = new SelectionService();
        var history = new CommandHistory();
        pair.ClientRoot.Registry.Register("SelectionService", selection);
        pair.ClientRoot.Registry.Register("CommandHistory", history);

        var tool = new WorldEditorTool
        {
            CommandNetwork = peers.ClientNetwork,
            Mode = WorldEditMode.Rotate,
        };

        var context = Context(pair.ClientRoot, pair.ClientElement, pair.ClientElement);
        tool.Enter(context);
        selection.Select(pair.ClientElement);

        var original = pair.ClientElement.LocalTransform;
        tool.Primary(context);
        var rotated = pair.ClientElement.LocalTransform;

        Assert.NotEqual(original.Rotation, rotated.Rotation);
        Assert.Equal(rotated.Rotation, pair.HostElement.LocalTransform.Rotation);
        Assert.Equal(rotated.Rotation, peers.SecondElement.LocalTransform.Rotation);

        tool.Use(context);

        Assert.Equal(original.Rotation, pair.ClientElement.LocalTransform.Rotation);
        Assert.Equal(original.Rotation, pair.HostElement.LocalTransform.Rotation);
        Assert.Equal(original.Rotation, peers.SecondElement.LocalTransform.Rotation);
        Assert.True(history.CanRedo);

        tool.Redo(context);

        Assert.Equal(rotated.Rotation, pair.ClientElement.LocalTransform.Rotation);
        Assert.Equal(rotated.Rotation, pair.HostElement.LocalTransform.Rotation);
        Assert.Equal(rotated.Rotation, peers.SecondElement.LocalTransform.Rotation);
    }

    [Fact]
    public void ClientUndoAndRedoDeleteReachHostAndAnotherClient()
    {
        var pair = CreatePair();
        using var peers = CreateThreePeers(pair);
        var uid = pair.ClientElement.Uid;

        var selection = new SelectionService();
        var history = new CommandHistory();
        pair.ClientRoot.Registry.Register("SelectionService", selection);
        pair.ClientRoot.Registry.Register("CommandHistory", history);

        var ownerUid = Guid.NewGuid();
        var clientOwner = new Element("Editor") { Uid = ownerUid };
        pair.ClientWorld.AddElement(clientOwner);
        pair.ClientSession.Authorities.Assign(pair.ClientWorld, clientOwner, 7L);

        var hostOwner = new Element("Editor") { Uid = ownerUid };
        pair.HostWorld.AddElement(hostOwner);
        pair.HostSession.Authorities.Assign(pair.HostWorld, hostOwner, 7L);

        var tool = new WorldEditorTool
        {
            CommandNetwork = peers.ClientNetwork,
            Mode = WorldEditMode.Delete,
        };

        var context = Context(pair.ClientRoot, clientOwner, pair.ClientElement);
        tool.Enter(context);
        selection.Select(pair.ClientElement);
        tool.Primary(context);

        Assert.DoesNotContain(pair.HostWorld.Root, e => e.Uid == uid);
        Assert.DoesNotContain(peers.SecondWorld.Root, e => e.Uid == uid);

        tool.Use(context);

        var clientRestored = pair.ClientWorld.Root.FirstOrDefault(e => e.Uid == uid);
        var hostRestored = pair.HostWorld.Root.FirstOrDefault(e => e.Uid == uid);
        var secondRestored = peers.SecondWorld.Root.FirstOrDefault(e => e.Uid == uid);

        Assert.NotNull(clientRestored);
        Assert.NotNull(hostRestored);
        Assert.NotNull(secondRestored);
        Assert.Equal(clientRestored!.Id, hostRestored!.Id);
        Assert.Equal(clientRestored.Id, secondRestored!.Id);
        Assert.True(history.CanRedo);

        tool.Redo(context);

        Assert.DoesNotContain(pair.ClientWorld.Root, e => e.Uid == uid);
        Assert.DoesNotContain(pair.HostWorld.Root, e => e.Uid == uid);
        Assert.DoesNotContain(peers.SecondWorld.Root, e => e.Uid == uid);
    }

    [Fact]
    public void HostUndoAndRedoSpawnReachClient()
    {
        var pair = CreatePair();
        var selection = new SelectionService();
        var history = new CommandHistory();
        pair.HostRoot.Registry.Register("SelectionService", selection);
        pair.HostRoot.Registry.Register("CommandHistory", history);

        var tool = new WorldEditorTool
        {
            CommandNetwork = pair.HostNetwork,
            Mode = WorldEditMode.Spawn,
        };

        var hostOwner = new Element("Editor");
        pair.HostWorld.AddElement(hostOwner);

        var context = Context(pair.HostRoot, hostOwner, pair.HostElement);
        tool.Enter(context);
        tool.Primary(context);

        var hostSpawn = pair.HostWorld.Root.FirstOrDefault(e => e.Name == "Spawned");
        Assert.NotNull(hostSpawn);
        var uid = hostSpawn!.Uid;
        Assert.NotNull(pair.ClientWorld.Root.FirstOrDefault(e => e.Uid == uid));

        tool.Use(context);

        Assert.DoesNotContain(pair.HostWorld.Root, e => e.Uid == uid);
        Assert.DoesNotContain(pair.ClientWorld.Root, e => e.Uid == uid);

        tool.Redo(context);

        var hostAgain = pair.HostWorld.Root.FirstOrDefault(e => e.Uid == uid);
        var clientAgain = pair.ClientWorld.Root.FirstOrDefault(e => e.Uid == uid);
        Assert.NotNull(hostAgain);
        Assert.NotNull(clientAgain);
        Assert.Equal(hostAgain!.Id, clientAgain!.Id);
    }

    [Fact]
    public void ClientReparentReachesHostAndAnotherClient()
    {
        var pair = CreatePair();
        using var peers = CreateThreePeers(pair);

        var parentUid = Guid.NewGuid();
        var parentPosition = new Vector3(10f, 0f, 0f);
        var hostParent = new Element("Parent")
        {
            Uid = parentUid,
            LocalTransform = new TRS(parentPosition),
        };
        pair.HostWorld.AddElement(hostParent);

        var clientParent = new Element("Parent")
        {
            Uid = parentUid,
            LocalTransform = new TRS(parentPosition),
        };
        pair.ClientWorld.AddElement(clientParent);

        var secondParent = new Element("Parent")
        {
            Uid = parentUid,
            LocalTransform = new TRS(parentPosition),
        };
        peers.SecondWorld.AddElement(secondParent);

        var selection = new SelectionService();
        var history = new CommandHistory();
        pair.ClientRoot.Registry.Register("SelectionService", selection);
        pair.ClientRoot.Registry.Register("CommandHistory", history);

        var tool = new WorldEditorTool { CommandNetwork = peers.ClientNetwork };
        var context = Context(pair.ClientRoot, pair.ClientElement, pair.ClientElement);
        tool.Enter(context);
        selection.Select(pair.ClientElement);

        var originalWorld = pair.ClientElement.WorldTransform.Translation;
        Assert.True(tool.Reparent(context, clientParent));

        Assert.Same(clientParent, pair.ClientElement.Parent);
        Assert.Same(hostParent, pair.HostElement.Parent);
        Assert.Same(secondParent, peers.SecondElement.Parent);
        AssertWorldPosition(originalWorld, pair.HostElement.WorldTransform.Translation);
        AssertWorldPosition(originalWorld, peers.SecondElement.WorldTransform.Translation);
        Assert.True(history.CanUndo);

        tool.Use(context);

        Assert.Null(pair.ClientElement.Parent);
        Assert.Null(pair.HostElement.Parent);
        Assert.Null(peers.SecondElement.Parent);
        AssertWorldPosition(originalWorld, pair.HostElement.WorldTransform.Translation);
        AssertWorldPosition(originalWorld, peers.SecondElement.WorldTransform.Translation);
        Assert.True(history.CanRedo);

        tool.Redo(context);

        Assert.Same(clientParent, pair.ClientElement.Parent);
        Assert.Same(hostParent, pair.HostElement.Parent);
        Assert.Same(secondParent, peers.SecondElement.Parent);
        AssertWorldPosition(originalWorld, pair.HostElement.WorldTransform.Translation);
    }

    [Fact]
    public void ReparentUnderOwnChildIsRejected()
    {
        var pair = CreatePair();
        var selection = new SelectionService();
        var history = new CommandHistory();
        pair.ClientRoot.Registry.Register("SelectionService", selection);
        pair.ClientRoot.Registry.Register("CommandHistory", history);

        var child = new Element("Child") { Uid = Guid.NewGuid() };
        pair.ClientElement.AddChild(child);

        var tool = new WorldEditorTool { CommandNetwork = pair.ClientNetwork };
        var context = Context(pair.ClientRoot, pair.ClientElement, pair.ClientElement);
        tool.Enter(context);
        selection.Select(pair.ClientElement);

        Assert.False(tool.Reparent(context, child));
        Assert.Null(pair.ClientElement.Parent);
        Assert.False(history.CanUndo);
    }

    [Fact]
    public void ClientPropertyChangeReachesHostAndAnotherClient()
    {
        var pair = CreatePair();
        using var peers = CreateThreePeers(pair);

        var clientTag = new TagComponent { Tags = "before" };
        var hostTag = new TagComponent { Tags = "before" };
        var secondTag = new TagComponent { Tags = "before" };
        pair.ClientElement.AddComponent(clientTag);
        pair.HostElement.AddComponent(hostTag);
        peers.SecondElement.AddComponent(secondTag);

        var selection = new SelectionService();
        var history = new CommandHistory();
        pair.ClientRoot.Registry.Register("SelectionService", selection);
        pair.ClientRoot.Registry.Register("CommandHistory", history);

        var tool = new WorldEditorTool { CommandNetwork = peers.ClientNetwork };
        var context = Context(pair.ClientRoot, pair.ClientElement, pair.ClientElement);
        tool.Enter(context);
        selection.Select(pair.ClientElement);

        Assert.True(tool.SetProperty(context, clientTag, "Tags", "after"));

        Assert.Equal("after", clientTag.Tags);
        Assert.Equal("after", hostTag.Tags);
        Assert.Equal("after", secondTag.Tags);
        Assert.True(history.CanUndo);

        tool.Use(context);

        Assert.Equal("before", clientTag.Tags);
        Assert.Equal("before", hostTag.Tags);
        Assert.Equal("before", secondTag.Tags);
        Assert.True(history.CanRedo);

        tool.Redo(context);

        Assert.Equal("after", clientTag.Tags);
        Assert.Equal("after", hostTag.Tags);
        Assert.Equal("after", secondTag.Tags);
    }

    [Fact]
    public void ClientMaterialChangeReachesHostAndAnotherClient()
    {
        var pair = CreatePair();
        using var peers = CreateThreePeers(pair);

        var clientMaterial = new MaterialComponent(1f, 1f, 1f);
        var hostMaterial = new MaterialComponent(1f, 1f, 1f);
        var secondMaterial = new MaterialComponent(1f, 1f, 1f);
        pair.ClientElement.AddComponent(clientMaterial);
        pair.HostElement.AddComponent(hostMaterial);
        peers.SecondElement.AddComponent(secondMaterial);

        var selection = new SelectionService();
        var history = new CommandHistory();
        pair.ClientRoot.Registry.Register("SelectionService", selection);
        pair.ClientRoot.Registry.Register("CommandHistory", history);

        var tool = new WorldEditorTool { CommandNetwork = peers.ClientNetwork };
        var context = Context(pair.ClientRoot, pair.ClientElement, pair.ClientElement);
        tool.Enter(context);
        selection.Select(pair.ClientElement);

        var after = MaterialState.Capture(clientMaterial);
        after.R = 0.2f;
        after.G = 0.4f;
        after.B = 0.6f;
        after.Metallic = 0.8f;
        after.Roughness = 0.1f;
        after.DoubleSided = true;

        Assert.True(tool.SetMaterial(context, clientMaterial, after));

        AssertMaterial(hostMaterial, after);
        AssertMaterial(secondMaterial, after);
        Assert.True(history.CanUndo);

        tool.Use(context);

        AssertMaterial(clientMaterial, 1f, 1f, 1f, metallic: 0f, roughness: 0.5f);
        AssertMaterial(hostMaterial, 1f, 1f, 1f, metallic: 0f, roughness: 0.5f);
        AssertMaterial(secondMaterial, 1f, 1f, 1f, metallic: 0f, roughness: 0.5f);
        Assert.True(history.CanRedo);

        tool.Redo(context);

        AssertMaterial(hostMaterial, after);
        AssertMaterial(secondMaterial, after);
    }

    [Fact]
    public void ClientSocketInsertAndEjectReachHostAndAnotherClient()
    {
        var pair = CreatePair();
        using var peers = CreateThreePeers(pair);

        var clientSocket = new SocketComponent { SocketType = "Scramble", AutoInsert = false };
        var hostSocket = new SocketComponent { SocketType = "Scramble", AutoInsert = false };
        var secondSocket = new SocketComponent { SocketType = "Scramble", AutoInsert = false };
        pair.ClientElement.AddComponent(clientSocket);
        pair.HostElement.AddComponent(hostSocket);
        peers.SecondElement.AddComponent(secondSocket);

        var itemUid = Guid.NewGuid();
        var hostItem = new Element("Cartridge") { Uid = itemUid };
        hostItem.AddComponent(new SocketableComponent { SocketType = "Scramble" });
        pair.HostWorld.AddElement(hostItem);

        var clientItem = new Element("Cartridge") { Uid = itemUid };
        clientItem.AddComponent(new SocketableComponent { SocketType = "Scramble" });
        pair.ClientWorld.AddElement(clientItem);

        var secondItem = new Element("Cartridge") { Uid = itemUid };
        secondItem.AddComponent(new SocketableComponent { SocketType = "Scramble" });
        peers.SecondWorld.AddElement(secondItem);

        pair.HostSession.Authorities.Assign(pair.HostWorld, hostItem, 7L);
        pair.ClientSession.Authorities.Assign(pair.ClientWorld, clientItem, 7L);

        var selection = new SelectionService();
        var history = new CommandHistory();
        pair.ClientRoot.Registry.Register("SelectionService", selection);
        pair.ClientRoot.Registry.Register("CommandHistory", history);

        var tool = new WorldEditorTool { CommandNetwork = peers.ClientNetwork };
        var context = Context(pair.ClientRoot, pair.ClientElement, pair.ClientElement);
        tool.Enter(context);
        selection.Select(pair.ClientElement);

        Assert.True(tool.SetSocket(context, clientSocket, clientItem, insert: true));
        Assert.Same(clientItem, clientSocket.Occupant);
        Assert.Same(hostItem, hostSocket.Occupant);
        Assert.Same(secondItem, secondSocket.Occupant);
        Assert.True(history.CanUndo);

        tool.Use(context);
        Assert.Null(clientSocket.Occupant);
        Assert.Null(hostSocket.Occupant);
        Assert.Null(secondSocket.Occupant);
        Assert.True(history.CanRedo);

        tool.Redo(context);
        Assert.Same(clientItem, clientSocket.Occupant);
        Assert.Same(hostItem, hostSocket.Occupant);
        Assert.Same(secondItem, secondSocket.Occupant);

        Assert.True(tool.SetSocket(context, clientSocket, null, insert: false));
        Assert.Null(clientSocket.Occupant);
        Assert.Null(hostSocket.Occupant);
        Assert.Null(secondSocket.Occupant);

        tool.Use(context);
        Assert.Same(clientItem, clientSocket.Occupant);
        Assert.Same(hostItem, hostSocket.Occupant);
        Assert.Same(secondItem, secondSocket.Occupant);

        tool.Redo(context);
        Assert.Null(clientSocket.Occupant);
        Assert.Null(hostSocket.Occupant);
        Assert.Null(secondSocket.Occupant);
    }

    [Fact]
    public void ClientDuplicateAppearsOnHostAndAnotherClient()
    {
        var pair = CreatePair();
        using var peers = CreateThreePeers(pair);

        pair.ClientElement.AddComponent(new TagComponent { Tags = "source" });
        var child = new Element("Child") { Uid = Guid.NewGuid() };
        child.AddComponent(new TagComponent { Tags = "child" });
        pair.ClientElement.AddChild(child);

        var selection = new SelectionService();
        var history = new CommandHistory();
        pair.ClientRoot.Registry.Register("SelectionService", selection);
        pair.ClientRoot.Registry.Register("CommandHistory", history);

        var tool = new WorldEditorTool { CommandNetwork = peers.ClientNetwork };
        var context = Context(pair.ClientRoot, pair.ClientElement, pair.ClientElement);
        tool.Enter(context);
        selection.Select(pair.ClientElement);

        Assert.True(tool.Duplicate(context));

        var duplicate = selection.Selected;
        Assert.NotNull(duplicate);
        Assert.NotSame(pair.ClientElement, duplicate);
        Assert.NotEqual(pair.ClientElement.Uid, duplicate!.Uid);
        Assert.Equal("source", duplicate.GetComponent<TagComponent>()?.Tags);

        var childCopy = duplicate.FindChildByName("Child");
        Assert.NotNull(childCopy);
        Assert.NotSame(child, childCopy);
        Assert.NotEqual(child.Uid, childCopy!.Uid);
        Assert.Equal("child", childCopy.GetComponent<TagComponent>()?.Tags);

        var hostDuplicate = pair.HostWorld.Root.FirstOrDefault(e => e.Uid == duplicate.Uid);
        var secondDuplicate = peers.SecondWorld.Root.FirstOrDefault(e => e.Uid == duplicate.Uid);
        Assert.NotNull(hostDuplicate);
        Assert.NotNull(secondDuplicate);
        Assert.Equal("source", hostDuplicate!.GetComponent<TagComponent>()?.Tags);
        Assert.NotNull(hostDuplicate.FindChildByName("Child"));
        Assert.NotNull(secondDuplicate!.FindChildByName("Child"));
        Assert.True(history.CanUndo);

        tool.Use(context);

        Assert.DoesNotContain(pair.ClientWorld.Root, e => e.Uid == duplicate.Uid);
        Assert.DoesNotContain(pair.HostWorld.Root, e => e.Uid == duplicate.Uid);
        Assert.DoesNotContain(peers.SecondWorld.Root, e => e.Uid == duplicate.Uid);
        Assert.True(history.CanRedo);

        tool.Redo(context);

        Assert.NotNull(pair.ClientWorld.Root.FirstOrDefault(e => e.Uid == duplicate.Uid));
        Assert.NotNull(pair.HostWorld.Root.FirstOrDefault(e => e.Uid == duplicate.Uid));
        Assert.NotNull(peers.SecondWorld.Root.FirstOrDefault(e => e.Uid == duplicate.Uid));
    }

    [Fact]
    public void ClientPaintModeReachesHostAndAnotherClient()
    {
        var pair = CreatePair();
        using var peers = CreateThreePeers(pair);

        var clientMaterial = new MaterialComponent(1f, 1f, 1f);
        var hostMaterial = new MaterialComponent(1f, 1f, 1f);
        var secondMaterial = new MaterialComponent(1f, 1f, 1f);
        pair.ClientElement.AddComponent(clientMaterial);
        pair.HostElement.AddComponent(hostMaterial);
        peers.SecondElement.AddComponent(secondMaterial);

        var selection = new SelectionService();
        var history = new CommandHistory();
        pair.ClientRoot.Registry.Register("SelectionService", selection);
        pair.ClientRoot.Registry.Register("CommandHistory", history);

        var tool = new WorldEditorTool
        {
            CommandNetwork = peers.ClientNetwork,
            Mode = WorldEditMode.Paint,
            PaintColorR = 0.2f,
            PaintColorG = 0.4f,
            PaintColorB = 0.6f,
            PaintColorA = 1f,
            PaintMetallic = 0.8f,
            PaintRoughness = 0.1f,
        };

        var context = Context(pair.ClientRoot, pair.ClientElement, pair.ClientElement);
        tool.Enter(context);
        tool.Primary(context);

        AssertMaterial(clientMaterial, 0.2f, 0.4f, 0.6f, metallic: 0.8f, roughness: 0.1f);
        AssertMaterial(hostMaterial, 0.2f, 0.4f, 0.6f, metallic: 0.8f, roughness: 0.1f);
        AssertMaterial(secondMaterial, 0.2f, 0.4f, 0.6f, metallic: 0.8f, roughness: 0.1f);
        Assert.True(history.CanUndo);

        tool.Use(context);

        AssertMaterial(clientMaterial, 1f, 1f, 1f, metallic: 0f, roughness: 0.5f);
        AssertMaterial(hostMaterial, 1f, 1f, 1f, metallic: 0f, roughness: 0.5f);
        AssertMaterial(secondMaterial, 1f, 1f, 1f, metallic: 0f, roughness: 0.5f);
        Assert.True(history.CanRedo);

        tool.Redo(context);

        AssertMaterial(clientMaterial, 0.2f, 0.4f, 0.6f, metallic: 0.8f, roughness: 0.1f);
        AssertMaterial(hostMaterial, 0.2f, 0.4f, 0.6f, metallic: 0.8f, roughness: 0.1f);
        AssertMaterial(secondMaterial, 0.2f, 0.4f, 0.6f, metallic: 0.8f, roughness: 0.1f);
    }

    private static void AssertMaterial(MaterialComponent material, MaterialState state)
    {
        AssertMaterial(
            material,
            state.R, state.G, state.B,
            state.Metallic, state.Roughness);
        Assert.Equal(state.DoubleSided, material.DoubleSided);
    }

    private static void AssertMaterial(
        MaterialComponent material,
        float r, float g, float b,
        float metallic, float roughness)
    {
        Assert.Equal(r, material.R, 3);
        Assert.Equal(g, material.G, 3);
        Assert.Equal(b, material.B, 3);
        Assert.Equal(metallic, material.Metallic, 3);
        Assert.Equal(roughness, material.Roughness, 3);
    }

    private static void AssertWorldPosition(Vector3 expected, Vector3 actual)
    {
        Assert.True(
            Vector3.Distance(expected, actual) < 1e-3f,
            $"expected world position {expected}, got {actual}");
    }

    private static int FreeUdpPort()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
    }
}
