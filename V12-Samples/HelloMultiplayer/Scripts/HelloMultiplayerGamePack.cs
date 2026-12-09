using V12;
using V12.Basic;
using V12.Basic.Player;
using V12.Components;
using V12.Core;

namespace HelloMultiplayer;

/// <summary>
/// Registers the basic gameplay systems. Networking is started by the local
/// <c>HelloMultiplayerBootstrap</c> component so the same pak works in host, client,
/// and offline modes.
/// </summary>
public sealed class HelloMultiplayerGamePack : IV12Gamepack
{
    public string Name => "Hello Multiplayer";

    public void Initialize()
    {
        var root = GameRoot.Instance
            ?? throw new InvalidOperationException("No active GameRoot when the gamepak initialized.");

        // WorldML resolves component types by scanning loaded assemblies, and the
        // world is parsed after the gamepak starts. Touch the engine types this
        // scene uses so they are loaded before the parser looks for them.
        _ = typeof(VoiceMicrophoneComponent);
        _ = typeof(VoiceSpeakerComponent);
        _ = typeof(AudioListenerComponent);
        _ = typeof(AudioMixerComponent);
        _ = typeof(V12.Basic.Player.PlayerRigComponent);
        _ = typeof(V12.Basic.Player.PlayerViewRigComponent);
        _ = typeof(HelloVoiceInputComponent);
        _ = typeof(HelloAvatarSyncComponent);

        BasicRegistry.RegisterAll(root);
    }

    public void OnStart()
    {
        // The world is selected after this runs, so the bootstrap logs it on its
        // first tick instead of printing "(none)" here.
        // Look the spawn overload up by signature: GetMethod("Teleport") is
        // ambiguous once the yaw overload exists, and an exception here fails the
        // whole gamepak start.
        bool hasTeleport = typeof(PlayerRigComponent)
            .GetMethod("Teleport", new[] { typeof(System.Numerics.Vector3) }) is not null;
        GameRoot.Log.Information(
            "[HelloMultiplayer] Engine {Version} at {Location}; PlayerRig.Teleport={Teleport}.",
            typeof(GameRoot).Assembly.GetName().Version,
            typeof(GameRoot).Assembly.Location,
            hasTeleport);

        if (!hasTeleport)
        {
            GameRoot.Log.Error(
                "[HelloMultiplayer] The renderer is stale: PlayerRigComponent.Teleport is missing. " +
                "Rebuild the renderer (V12.dll and V12.Basic.dll), not just the sample.");
        }

        GameRoot.Log.Information("[HelloMultiplayer] Gamepak started; waiting for the world.");
    }
}
