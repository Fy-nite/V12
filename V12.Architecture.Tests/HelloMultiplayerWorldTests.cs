using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using HelloMultiplayer;
using V12.Basic.Player;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Audio;
using V12.Core.Input;
using V12.Core.Interfaces.Renderer;
using V12.WorldML;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Smoke tests for the Hello Multiplayer sample: the engine player stack is wired,
/// it moves the local rig and camera, the avatar sync follows, voice is attached,
/// and the launch arguments reach the gamepak.
/// </summary>
public sealed class HelloMultiplayerWorldTests
{
    [Fact]
    public void SampleWorld_UsesEnginePlayerRigAndVoice()
    {
        _ = typeof(PlayerRigComponent);

        var path = Path.Combine(RepoRoot(), "V12-Samples", "HelloMultiplayer", "Scenes", "Main.worldml");

        var root = new GameRoot();
        var contents = new WorldMLParser().ParseFile(path);
        var world = new World("HelloMultiplayer");
        world.AddElement(contents);
        root.Worlds.Add(world);
        root.SelectWorld(world);

        var player = root.FindElement(world, e => e.Name == "Player");
        Assert.NotNull(player);
        Assert.True(NonPersistentComponent.IsTransient(player), "the player rig must stay local to each peer");

        // Movement and look are the engine's composition root, not a sample copy.
        var rig = player!.GetComponent<PlayerRigComponent>();
        Assert.NotNull(rig);
        Assert.True(rig!.AutoInput);
        Assert.True(rig.Walk);
        Assert.NotNull(player.GetComponent<PlayerViewRigComponent>());
        Assert.NotNull(player.GetComponent<HelloVoiceInputComponent>());
        Assert.NotNull(player.GetComponent<HelloAvatarSyncComponent>());
        Assert.NotNull(player.GetComponent<HelloMultiplayerBootstrap>());

        var microphone = player.GetComponent<VoiceMicrophoneComponent>();
        Assert.NotNull(microphone);
        Assert.True(microphone!.Enabled);
        Assert.False(microphone.Muted);

        var camera = player.FindChildByNameRecursive("DesktopCamera");
        Assert.NotNull(camera);
        Assert.NotNull(camera!.GetComponent<AudioListenerComponent>());

        var audio = root.FindElement(world, e => e.Name == "Audio");
        Assert.NotNull(audio);
        Assert.NotNull(audio!.GetComponent<AudioMixerComponent>());

        var cube = root.FindElement(world, e => e.Name == "SharedCube");
        Assert.NotNull(cube);
        Assert.NotNull(cube!.GetComponent<HelloCubeComponent>());
    }

    [Fact]
    public void GamepackStart_FindsTheSpawnTeleportOverload()
    {
        // GetMethod("Teleport") is ambiguous now that the yaw overload exists; it
        // used to throw here and fail the whole gamepak start.
        _ = new GameRoot();
        new HelloMultiplayerGamePack().OnStart();
    }

    [Fact]
    public void LocalRig_MovesPlayerAndCamera()
    {
        var path = Path.Combine(RepoRoot(), "V12-Samples", "HelloMultiplayer", "Scenes", "Main.worldml");

        var root = new GameRoot();
        var contents = new WorldMLParser().ParseFile(path);
        var world = root.CreateWorld("HelloMultiplayer");
        world.AddElement(contents);
        root.SelectWorld(world);
        root.LaunchArguments = LaunchArguments.Parse(new[] { "--solo" });

        root.Initialize();

        // Let the rig's input source attach before injecting the key.
        root.FixedUpdate(1f / 60f);
        root.FixedUpdate(1f / 60f);

        var player = root.FindElement(world, e => e.Name == "Player");
        Assert.NotNull(player);
        var camera = player!.FindChildByNameRecursive("DesktopCamera");
        Assert.NotNull(camera);

        var start = player.LocalTransform.Position;
        var cameraStart = camera!.WorldTransform.Translation;

        // The rig element is the floor, so the eye must sit exactly at
        // EyeHeight. A capsule-style FloorOffset here sinks the camera.
        Assert.Equal(1.55f, cameraStart.Y, 2);
        Assert.Equal(1.55f, ElementPlacement.RenderWorldMatrix(camera).Translation.Y, 2);

        var input = root.Registry.Get<InputService>();
        Assert.NotNull(input);
        input!.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonDown,
            Name = "W",
            Key = InputKey.W,
            IsPressed = true,
            Value = 1f,
        });

        for (int i = 0; i < 30; i++)
            root.FixedUpdate(1f / 60f);

        Assert.True(
            player.LocalTransform.Position.Z < start.Z - 0.01f,
            $"the engine player rig did not move, start={start.Z}, end={player.LocalTransform.Position.Z}");

        Assert.True(
            Vector3.Distance(cameraStart, camera.WorldTransform.Translation) > 0.01f,
            "the desktop camera did not follow the player rig");
    }

    [Fact]
    public void ClientGrant_TicksTheLocalRigAndMovesThePresentedCamera()
    {
        var path = Path.Combine(RepoRoot(), "V12-Samples", "HelloMultiplayer", "Scenes", "Main.worldml");

        var root = new GameRoot { RenderInterpolation = true };
        var contents = new WorldMLParser().ParseFile(path);
        var world = root.CreateWorld("HelloMultiplayer");
        world.AddElement(contents);
        root.SelectWorld(world);
        root.LaunchArguments = LaunchArguments.Parse(new[] { "--solo" });
        root.Initialize();

        // Stand in for a joined client: the sample switches the session to Remote
        // and the welcome tells it which player it is. The local rig is
        // NonPersistent, so the host has nothing to delegate; the client makes it
        // its own simulating user locally. That is what makes its Simulator
        // components tick on a replica world.
        var session = root.FindWorldSession(world);
        Assert.NotNull(session);
        session!.HiddenPolicy = HiddenWorldPolicy.NetworkOnly;
        session.KeepStale = true;
        session.Authority = WorldAuthority.Remote;
        session.LocalPlayerId = 7;

        var player = root.FindElement(world, e => e.Name == "Player");
        Assert.NotNull(player);
        Assert.True(NonPersistentComponent.IsTransient(player!), "the client rig must stay local");
        if (player!.Uid == Guid.Empty) player.Uid = Guid.NewGuid();

        session.Authorities.Assign(world, player, session.LocalPlayerId);
        Assert.True(session.IsSimulatedLocally(player),
            "the client must be the simulating user of its own rig");

        root.FixedUpdate(1f / 60f);
        root.FixedUpdate(1f / 60f);

        var camera = player.FindChildByNameRecursive("DesktopCamera");
        Assert.NotNull(camera);
        var start = player.LocalTransform.Position;
        var renderStart = ElementPlacement.RenderWorldMatrix(camera!).Translation;

        var input = root.Registry.Get<InputService>();
        Assert.NotNull(input);
        input!.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonDown,
            Name = "W",
            Key = InputKey.W,
            IsPressed = true,
            Value = 1f,
        });

        for (int i = 0; i < 30; i++)
            root.FixedUpdate(1f / 60f);

        Assert.True(
            player.LocalTransform.Position.Z < start.Z - 0.01f,
            $"the client's rig did not move, start={start.Z}, end={player.LocalTransform.Position.Z}");

        // The presented pose has to follow too: a remote world renders through
        // the replica pose capture, not the raw simulated transform.
        Assert.True(
            Vector3.Distance(renderStart, ElementPlacement.RenderWorldMatrix(camera!).Translation) > 0.01f,
            "the client's presented camera did not move");
    }

    [Fact]
    public void HostingWithKeyboard_MovesTheHostAvatar()
    {
        _ = typeof(PlayerRigComponent);

        int port = FreeUdpPort();
        var path = Path.Combine(RepoRoot(), "V12-Samples", "HelloMultiplayer", "Scenes", "Main.worldml");

        var root = new GameRoot();
        var contents = new WorldMLParser().ParseFile(path);
        var world = root.CreateWorld("HelloMultiplayer");
        world.AddElement(contents);
        root.SelectWorld(world);
        root.LaunchArguments = LaunchArguments.Parse(new[] { "--host", "--port", port.ToString() });

        var session = root.FindWorldSession(world);
        Assert.NotNull(session);

        try
        {
            root.Initialize();

            // The first steps start the host link and spawn the host avatar.
            for (int i = 0; i < 5; i++)
                root.FixedUpdate(1f / 60f);

            var avatar = root.FindElement(world, e => e.Name.StartsWith("Avatar_", StringComparison.Ordinal));
            Assert.NotNull(avatar);

            float startZ = avatar!.LocalTransform.Position.Z;

            var input = root.Registry.Get<InputService>();
            Assert.NotNull(input);
            input!.SendEvent(new InputEvent
            {
                Type = InputEventType.ButtonDown,
                Name = "W",
                Key = InputKey.W,
                IsPressed = true,
                Value = 1f,
            });

            for (int i = 0; i < 30; i++)
                root.FixedUpdate(1f / 60f);

            Assert.True(
                avatar.LocalTransform.Position.Z < startZ - 0.01f,
                $"expected W to move the host avatar forward, start={startZ}, end={avatar.LocalTransform.Position.Z}");
        }
        finally
        {
            if (session!.Link is IDisposable disposable)
                disposable.Dispose();
            root.Registry.Get<VoiceSystem>("VoiceSystem")?.Dispose();
        }
    }

    [Fact]
    public void AvatarSync_FollowsTheLocalRig()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("Sync");

        var player = new Element("Player")
        {
            LocalTransform = new TRS(new Vector3(0f, 0f, 4f)),
        };
        var sync = new HelloAvatarSyncComponent();
        player.AddComponent(sync);
        world.AddElement(player);

        var avatar = new Element("Avatar_1010")
        {
            LocalTransform = new TRS(new Vector3(0f, 0.65f, 0f)),
        };
        world.AddElement(avatar);

        sync.SetAvatar(avatar);
        root.FixedUpdate(1f / 60f);

        // SetAvatar hands the peer its spawn: the local rig moves to the avatar,
        // and the avatar follows the rig from there.
        Assert.Equal(0f, player.LocalTransform.Position.X, 4);
        Assert.Equal(0f, player.LocalTransform.Position.Z, 4);
        Assert.Equal(0f, avatar.LocalTransform.Position.X, 4);
        Assert.Equal(0f, avatar.LocalTransform.Position.Z, 4);
        Assert.Equal(0.65f, avatar.LocalTransform.Position.Y, 4);

        player.LocalTransform = new TRS(new Vector3(3f, 0f, -2f));
        root.FixedUpdate(1f / 60f);

        Assert.Equal(3f, avatar.LocalTransform.Position.X, 4);
        Assert.Equal(-2f, avatar.LocalTransform.Position.Z, 4);
    }

    [Fact]
    public void AvatarSync_RebindAfterSnapshotKeepsTheRigInPlace()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("Rebind");

        var player = new Element("Player")
        {
            LocalTransform = new TRS(new Vector3(0f, 0f, 4f)),
        };
        var sync = new HelloAvatarSyncComponent();
        player.AddComponent(sync);
        world.AddElement(player);

        var first = new Element("Avatar_first")
        {
            LocalTransform = new TRS(new Vector3(0f, 0.65f, 0f)),
        };
        world.AddElement(first);

        sync.SetAvatar(first);
        Assert.Equal(0f, player.LocalTransform.Position.Z, 4);

        // The player walks away, then a snapshot replaces the replicated avatar
        // with a fresh element at the spawn. The rebind must not teleport the rig
        // back to spawn.
        player.LocalTransform = new TRS(new Vector3(3f, 0f, -2f));
        var reborn = new Element("Avatar_reborn")
        {
            LocalTransform = new TRS(new Vector3(0f, 0.65f, 0f)),
        };
        world.AddElement(reborn);

        sync.SetAvatar(reborn, teleport: false);
        Assert.Equal(3f, player.LocalTransform.Position.X, 4);
        Assert.Equal(-2f, player.LocalTransform.Position.Z, 4);

        root.FixedUpdate(1f / 60f);
        Assert.Equal(3f, reborn.LocalTransform.Position.X, 4);
        Assert.Equal(-2f, reborn.LocalTransform.Position.Z, 4);
    }

    [Fact]
    public void VoiceIndicator_AppearsOnlyWhileTheSpeakerIsTalking()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("Voice");

        var speaker = new VoiceSpeakerComponent { PlayerId = 1010 };
        var avatar = new Element("Avatar");
        avatar.AddComponent(speaker);

        var dot = new Element("VoiceDot")
        {
            LocalTransform = new TRS(new Vector3(0f, 1.35f, 0f), null, Vector3.Zero),
        };
        dot.AddComponent(new HelloVoiceIndicatorComponent());
        avatar.AddChild(dot);
        world.AddElement(avatar);

        root.FixedUpdate(1f / 60f);
        Assert.Equal(0f, dot.LocalTransform.Scale.X, 4);

        speaker.IsSpeaking = true;
        root.FixedUpdate(1f / 60f);
        Assert.True(
            dot.LocalTransform.Scale.X > 0.1f,
            $"the marker should grow while talking, scale={dot.LocalTransform.Scale.X}");

        speaker.IsSpeaking = false;
        for (int i = 0; i < 5; i++)
            root.FixedUpdate(1f / 60f);

        Assert.Equal(0f, dot.LocalTransform.Scale.X, 4);
    }

    [Fact]
    public void InactiveElement_IsNotCaptured()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("Render");

        var body = new Element("Body");
        var mesh = new BoxMesh { Size = new Vector3(0.65f, 1.3f, 0.65f) };
        body.AddComponent(mesh);
        body.AddComponent(new MeshRendererComponent { Mesh = mesh });
        world.AddElement(body);

        Assert.NotEmpty(root.GetAllRenderablesWithViewports());

        // A client hides its own replicated avatar this way.
        body.Active = false;

        Assert.Empty(root.GetAllRenderablesWithViewports());
    }

    [Fact]
    public void LaunchArguments_AreAvailableToTheGamepack()
    {
        var root = new GameRoot();
        root.LaunchArguments = LaunchArguments.Parse(new[]
        {
            "--join", "10.0.0.5", "--port", "9000",
        });

        Assert.Equal("10.0.0.5", root.LaunchArguments.Get("join"));
        Assert.Equal(9000, root.LaunchArguments.GetInt("port"));

        // Gamepaks reach the same parsed object through GameRoot.Instance.
        Assert.Same(root.LaunchArguments, GameRoot.Instance!.LaunchArguments);
    }

    private static int FreeUdpPort()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "V12-Monorepo.slnx")))
            directory = directory.Parent;

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not find the V12-Monorepo root.");
    }
}
