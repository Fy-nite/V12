using System.Collections.Concurrent;
using System.Numerics;
using System.Text.Json;
using V12.Basic.Player;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Core.Networking;

namespace HelloMultiplayer;

/// <summary>
/// Starts the per-world link and owns the avatars.
///
/// Movement is the engine player stack: <see cref="PlayerRigComponent"/> samples
/// desktop or XR input and steps the local floor rig, and
/// <see cref="PlayerViewRigComponent"/> follows it with the camera. This component
/// only starts the session, spawns one avatar per player, assigns each client its
/// avatar, and copies the local rig pose onto that avatar through
/// <see cref="HelloAvatarSyncComponent"/>. The engine's element replication does
/// the rest.
///
///   --host / --join &lt;address&gt;[:port] / --port 7777
///   V12_MP_MODE / V12_MP_HOST / V12_MP_PORT still work.
/// </summary>
public sealed class HelloMultiplayerBootstrap : ComponentBase
{
    private IWorldElement? _owner;
    private NetworkWorldLink? _link;
    private HelloAvatarSyncComponent? _sync;
    private readonly Dictionary<long, IWorldElement> _avatars = new();
    private readonly ConcurrentQueue<long> _joined = new();
    private readonly ConcurrentQueue<long> _left = new();
    private PlayerWelcome? _welcome;
    private int _welcomeRetries;
    private IWorldElement? _ownAvatar;
    private bool _started;
    private bool _isClient;
    private bool _rigGrantedLogged;
    private bool _rigWarningLogged;
    private float _debugTimer;
    private float _reconcileTimer;
    private static readonly bool DebugLog =
        Environment.GetEnvironmentVariable("V12_MP_DEBUG") == "1";

    public override string Name => "Hello Multiplayer Bootstrap";
    public override string Description => "Starts the host or client link and owns the avatars";

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _owner = worldElement;

        if (GameRoot.Instance is not { } root) return;

        root.Registry.RegisterOrReplace(
            $"HelloMultiplayerBootstrap:{worldElement.Id}",
            new BootstrapPump(this));

        _sync = worldElement.GetComponent<HelloAvatarSyncComponent>();

        // The local rig is NonPersistent: it is never replicated, so the host
        // cannot delegate it. A client makes it its own simulating user locally
        // (EnsureLocalRigAuthority), and that is what lets the rig's Simulator
        // components tick on a replica world. Do not opt individual components
        // into Everywhere as a substitute; that leaves IsSimulatedLocally false
        // and every other Simulator component on the rig inert.
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_link != null)
        {
            _link.ClientJoined -= OnClientJoined;
            _link.ClientLeft -= OnClientLeft;
            _link.ServerMessage -= OnServerMessage;
            _link.Dispose();
            _link = null;
        }

        if (GameRoot.Instance is { } root)
            root.Registry.Unregister($"HelloMultiplayerBootstrap:{worldElement.Id}");

        base.OnDetach(worldElement);
    }

    internal void Tick(float deltaTime)
    {
        if (_owner == null) return;

        var root = GameRoot.Instance;
        if (root == null) return;

        // Connection events arrive on the LiteNetLib poll thread; the actual world
        // mutation and welcome send happen here on the game thread.
        ProcessClientEvents();
        TryResolveWelcome();
        EnsureLocalRigAuthority();
        ReconcileAvatars(deltaTime);

        if (DebugLog)
        {
            _debugTimer += deltaTime;
            if (_debugTimer >= 1f)
            {
                _debugTimer = 0f;
                foreach (var pair in _avatars)
                {
                    var position = pair.Value.LocalTransform.Position;
                    GameRoot.Log.Information(
                        "[HelloMultiplayer] avatar {PlayerId} at ({X:F2},{Z:F2}) active={Active}",
                        pair.Key, position.X, position.Z, pair.Value.Active);
                }
            }
        }

        if (_started) return;

        var world = root.SelectedWorld;
        if (world == null) return;

        var session = root.FindWorldSession(world);
        if (session == null) return;

        var network = ReadNetworkOptions(root);
        string mode = network.Mode;
        string host = network.Host;
        int port = network.Port;
        root.Window?.SetTitle($"Hello Multiplayer - {mode.ToUpperInvariant()}");
        GameRoot.Log.Information(
            "[HelloMultiplayer] World '{World}', mode '{Mode}', port {Port}.",
            world.WorldName, mode, port);
        if (network.IsClient)
            GameRoot.Log.Information("[HelloMultiplayer] Join target {Host}:{Port}", host, port);

        if (network.IsOff)
        {
            _started = true;
            GameRoot.Log.Information("[HelloMultiplayer] Running solo");
            LogVoiceHelp();
            return;
        }

        try
        {
            if (mode == "host")
            {
                session.Authority = WorldAuthority.Hosted;
                session.HiddenPolicy = HiddenWorldPolicy.Simulate;
                _link = NetworkWorldLink.Host(session, network.BindAddress, port);
                _link.ClientJoined += OnClientJoined;
                _link.ClientLeft += OnClientLeft;
                session.LocalPlayerId = _link.HostPlayerId;

                // The host has a body too, so clients can see and hear it.
                var hostAvatar = SpawnAvatar(_link.HostPlayerId);
                _sync?.SetAvatar(hostAvatar);

                GameRoot.Log.Information("[HelloMultiplayer] Hosting on udp/{Bind}:{Port}", network.BindAddress, port);
                LogVoiceHelp();
            }
            else if (mode == "client")
            {
                session.Authority = WorldAuthority.Remote;
                session.HiddenPolicy = HiddenWorldPolicy.NetworkOnly;
                session.KeepStale = true;
                _link = NetworkWorldLink.Connect(session, host, port);
                _isClient = true;
                _link.ServerMessage += OnServerMessage;
                GameRoot.Log.Information("[HelloMultiplayer] Connecting to {Host}:{Port}", host, port);
                LogVoiceHelp();
            }
            else
            {
                GameRoot.Log.Warning(
                    "[HelloMultiplayer] Unknown mode '{Mode}'; use host, client, or solo. " +
                    "Pass --host, --join <address>, or --mode.", mode);
            }

            _started = true;
        }
        catch (Exception ex)
        {
            GameRoot.Log.Error(ex, "[HelloMultiplayer] Could not start networking");
            _started = true;
        }
    }

    private static MultiplayerLaunchOptions ReadNetworkOptions(GameRoot root)
    {
        var args = root.LaunchArguments;
        var options = MultiplayerLaunchOptions.Parse(args);

        if (!string.IsNullOrWhiteSpace(args.ToString()))
            GameRoot.Log.Information("[HelloMultiplayer] args: {Args}", args.ToString());

        return options;
    }

    private static void LogVoiceHelp()
    {
        GameRoot.Log.Information(
            "[HelloMultiplayer] Voice: push-to-talk is on, hold V. M mutes, T toggles push-to-talk. " +
            "Use headphones: there is no echo cancellation.");
    }

    private void OnClientJoined(long playerId) => _joined.Enqueue(playerId);

    private void OnClientLeft(long playerId) => _left.Enqueue(playerId);

    /// <summary>
    /// Host safety net: a body is only kept for a player the transport still
    /// considers connected. A missed ClientLeft would otherwise leave a ghost
    /// avatar in every later snapshot, and rejoining would add another.
    /// </summary>
    private void ReconcileAvatars(float deltaTime)
    {
        if (_link is not { IsHost: true } || _avatars.Count == 0) return;

        _reconcileTimer += deltaTime;
        if (_reconcileTimer < 1f) return;
        _reconcileTimer = 0f;

        var connected = new HashSet<long>(_link.ConnectedPlayers);
        foreach (var pair in _avatars.ToArray())
        {
            if (pair.Key == _link.HostPlayerId || connected.Contains(pair.Key))
                continue;
            if (!_avatars.Remove(pair.Key))
                continue;

            var avatar = pair.Value;
            if (avatar.Parent != null)
                avatar.Parent.RemoveChild(avatar);
            else
                GameRoot.Instance?.SelectedWorld?.RemoveElement(avatar);

            GameRoot.Log.Warning(
                "[HelloMultiplayer] Removed orphan avatar {AvatarId} for player {PlayerId} (not connected)",
                avatar.Id, pair.Key);
        }
    }

    private void ProcessClientEvents()
    {
        while (_joined.TryDequeue(out long playerId))
        {
            var avatar = SpawnAvatar(playerId);
            if (avatar == null) continue;

            // The client owns its body. The engine relays its transform to the
            // host and the other peers through the normal element update path.
            _link?.AssignSimulatingUser(avatar, playerId);

            _link?.SendToClient(playerId, new MessageDTO
            {
                Sender = new Uri("networkcables://worldhost"),
                MessageType = MessageType.PlayerWelcome,
                Message = JsonSerializer.SerializeToUtf8Bytes(new PlayerWelcome
                {
                    PlayerId = playerId,
                    AvatarId = avatar.Id,
                    AvatarUid = avatar.Uid,
                }, HelloJson.Options),
            });
        }

        while (_left.TryDequeue(out long playerId))
        {
            if (!_avatars.Remove(playerId, out var avatar)) continue;

            if (avatar.Parent != null)
                avatar.Parent.RemoveChild(avatar);
            else
                GameRoot.Instance?.SelectedWorld?.RemoveElement(avatar);

            GameRoot.Log.Information(
                "[HelloMultiplayer] Removed avatar {AvatarId} for player {PlayerId}",
                avatar.Id, playerId);
        }
    }

    private void OnServerMessage(MessageDTO message)
    {
        if (message.MessageType != MessageType.PlayerWelcome) return;

        var welcome = JsonSerializer.Deserialize<PlayerWelcome>(message.Message, HelloJson.Options);
        if (welcome == null) return;

        // The avatar delta and the welcome can arrive in the same frame; defer
        // resolution until the element exists on the game thread. Keep the
        // welcome after it resolves: a snapshot replaces the element object, so
        // the local references have to be re-bound to the new copy.
        _welcome = welcome;
        TryResolveWelcome();
    }

    private void TryResolveWelcome()
    {
        if (_welcome is not { } welcome) return;

        var root = GameRoot.Instance;
        var world = root?.SelectedWorld;
        if (root == null || world == null) return;

        // Already bound to the live element: nothing to do. After a snapshot
        // replacement the old reference is still non-null but no longer indexed,
        // so ContainsElement is the check that matters.
        bool hadAvatar = _ownAvatar is not null;
        if (hadAvatar && world.ContainsElement(_ownAvatar)) return;

        var avatar = welcome.AvatarUid != Guid.Empty
            ? root.FindElementByUid(world, welcome.AvatarUid)
            : world.FindElementById(welcome.AvatarId);

        // Uid is the stable key, but a delta that arrived without it should not
        // strand the client with no body. The host names avatars Avatar_<playerId>.
        avatar ??= root.FindElement(world, e =>
            string.Equals(e.Name, $"Avatar_{welcome.PlayerId}", StringComparison.Ordinal));

        if (avatar == null)
        {
            if (++_welcomeRetries == 300)
            {
                GameRoot.Log.Warning(
                    "[HelloMultiplayer] Welcome for player {PlayerId} but avatar {Uid} ({Name}) never appeared.",
                    welcome.PlayerId, welcome.AvatarUid, $"Avatar_{welcome.PlayerId}");
            }
            return;
        }

        _welcomeRetries = 0;

        _ownAvatar = avatar;

        if (root.FindWorldSession(world) is { } session)
            session.LocalPlayerId = welcome.PlayerId;

        // Teleport only when this is the first bind. A snapshot rebind must keep
        // the rig where the player is standing; re-teleporting would yank them
        // back to spawn every time another peer joins.
        _sync?.SetAvatar(avatar, teleport: !hadAvatar);
        if (hadAvatar)
        {
            GameRoot.Log.Information(
                "[HelloMultiplayer] Rebound avatar {AvatarId} uid={Uid} for player {PlayerId} after a snapshot.",
                welcome.AvatarId, welcome.AvatarUid, welcome.PlayerId);
        }
        else
        {
            GameRoot.Log.Information(
                "[HelloMultiplayer] Assigned avatar {AvatarId} uid={Uid} for player {PlayerId} at ({X:F1},{Z:F1}).",
                welcome.AvatarId, welcome.AvatarUid, welcome.PlayerId,
                avatar.LocalTransform.Position.X, avatar.LocalTransform.Position.Z);
        }

        // The welcome is what tells the client who it is; make the local rig its
        // simulating user now, before the next fixed step.
        EnsureLocalRigAuthority();
    }

    /// <summary>
    /// A client's rig is <see cref="NonPersistentComponent"/> and never replicated,
    /// so the host has no element to delegate. The client is the only peer that can
    /// simulate it: assign it to itself in the session's authority store. Without
    /// this the rig is a replica, its <see cref="ComponentSimulationScope.Simulator"/>
    /// components never tick, and the player cannot move.
    /// <para>
    /// This is local only. Calling <c>NetworkWorldLink.AssignSimulatingUser</c>
    /// would broadcast an element the host does not have. Re-checked every tick
    /// because a later snapshot can rebind the world id and orphan the assignment.
    /// </para>
    /// </summary>
    private void EnsureLocalRigAuthority()
    {
        if (!_isClient || _owner is null) return;

        var root = GameRoot.Instance;
        var world = root?.SelectedWorld;
        if (root is null || world is null) return;

        var session = root.FindWorldSession(world);
        if (session is null || session.LocalPlayerId == 0) return;

        if (session.IsSimulatedLocally(_owner)) return;

        // Assign is keyed by Uid. The scene rig is local-only and ships without
        // one, so it needs a stable identity even though it never reaches the wire.
        if (_owner.Uid == Guid.Empty) _owner.Uid = Guid.NewGuid();

        session.Authorities.Assign(world, _owner, session.LocalPlayerId);

        if (session.IsSimulatedLocally(_owner))
        {
            if (!_rigGrantedLogged)
            {
                _rigGrantedLogged = true;
                GameRoot.Log.Information(
                    "[HelloMultiplayer] Local rig '{Name}' is now simulated by player {PlayerId}.",
                    _owner.Name, session.LocalPlayerId);
            }
        }
        else
        {
            if (!_rigWarningLogged)
            {
                _rigWarningLogged = true;
                GameRoot.Log.Warning(
                    "[HelloMultiplayer] Could not assign the local rig to player {PlayerId}; movement is disabled.",
                    session.LocalPlayerId);
            }
        }
    }

    private IWorldElement? SpawnAvatar(long playerId)
    {
        var root = GameRoot.Instance;
        var world = root?.SelectedWorld;
        if (root == null || world == null) return null;

        var element = new Element($"Avatar_{playerId}")
        {
            Uid = Guid.NewGuid(),
            LocalTransform = new TRS(SpawnPosition(_avatars.Count)),
        };

        var mesh = new BoxMesh { Size = new Vector3(0.65f, 1.3f, 0.65f) };
        element.AddComponent(mesh);
        element.AddComponent(new MeshRendererComponent { Mesh = mesh });
        element.AddComponent(new MaterialComponent(
            0.24f, 0.62f, 0.95f, 1f, metallic: 0.1f, roughness: 0.5f));
        element.AddComponent(new VoiceSpeakerComponent
        {
            PlayerId = playerId,
            Volume = 1f,
            MinDistance = 1.5f,
            MaxDistance = 30f,
        });
        // The owning peer hides its own head so the first-person camera is not
        // inside it, and drops the replicated hands while tracked XR hands are
        // drawn. Other peers still see the whole avatar.
        element.AddComponent(new LocalViewOverrideComponent
        {
            Targets = "Head",
            XrTargets = "LeftHand;RightHand",
        });

        var rig = new Element("XRRig");
        // Child poses are relative to the avatar root, which sits at the body
        // centre, so keep these offsets body-relative.
        rig.AddChild(AvatarPart("Head", new Vector3(0f, 0.95f, 0f),
            new Vector3(0.26f, 0.26f, 0.26f), new Vector3(0.92f, 0.75f, 0.60f)));
        rig.AddChild(AvatarPart("LeftHand", new Vector3(-0.30f, 0.60f, 0.10f),
            new Vector3(0.12f, 0.12f, 0.22f), new Vector3(0.30f, 0.62f, 0.95f)));
        rig.AddChild(AvatarPart("RightHand", new Vector3(0.30f, 0.60f, 0.10f),
            new Vector3(0.12f, 0.12f, 0.22f), new Vector3(0.30f, 0.62f, 0.95f)));
        element.AddChild(rig);
        element.AddChild(VoiceDot());

        var parent = world.Root.FirstOrDefault(e =>
            string.Equals(e.Name, world.WorldName, StringComparison.OrdinalIgnoreCase))
            ?? world.Root.FirstOrDefault();

        if (parent != null)
            parent.AddChild(element);
        else
            world.AddElement(element);

        _avatars[playerId] = element;
        GameRoot.Log.Information("[HelloMultiplayer] Spawned avatar {AvatarId} for player {PlayerId}",
            element.Id, playerId);
        return element;
    }

    private static Vector3 SpawnPosition(int index)
    {
        // Host spawns nearest the shared cube; later clients spawn behind it so
        // each client can see at least the host avatar in front of the camera.
        float x = index % 2 == 0 ? -0.8f : 0.8f;
        return new Vector3(x, 0.65f, index * 2f);
    }

    private static IWorldElement AvatarPart(string name, Vector3 position, Vector3 size, Vector3 color)
    {
        var part = new Element(name)
        {
            LocalTransform = new TRS(position),
        };
        var mesh = new BoxMesh { Size = size };
        part.AddComponent(mesh);
        part.AddComponent(new MeshRendererComponent { Mesh = mesh });
        part.AddComponent(new MaterialComponent(
            color.X, color.Y, color.Z, 1f, metallic: 0.05f, roughness: 0.5f));
        return part;
    }

    /// <summary>
    /// The talking marker above an avatar. Starts at scale zero; the indicator
    /// pulses it while voice packets arrive.
    /// </summary>
    private static IWorldElement VoiceDot()
    {
        var dot = new Element("VoiceDot")
        {
            LocalTransform = new TRS(new Vector3(0f, 1.35f, 0f), null, Vector3.Zero),
        };

        var mesh = new BoxMesh { Size = new Vector3(0.16f, 0.16f, 0.16f) };
        dot.AddComponent(mesh);
        dot.AddComponent(new MeshRendererComponent { Mesh = mesh });
        dot.AddComponent(new MaterialComponent(0.35f, 1f, 0.55f, 1f, metallic: 0f, roughness: 0.3f));
        dot.AddComponent(new HelloVoiceIndicatorComponent());
        return dot;
    }

    private sealed class BootstrapPump : IGameService
    {
        private readonly HelloMultiplayerBootstrap _bootstrap;

        public BootstrapPump(HelloMultiplayerBootstrap bootstrap) => _bootstrap = bootstrap;

        public void Initialize(GameRoot g) { }
        public void Update(GameRoot gameRoot) { }
        public void Update(float deltaTime) => _bootstrap.Tick(deltaTime);
    }
}
