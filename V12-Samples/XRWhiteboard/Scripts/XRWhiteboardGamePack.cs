using System;
using V12;
using V12.Basic;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;

namespace XRWhiteboard;

/// <summary>Registers the player stack and the whiteboard's engine input types.</summary>
public sealed class XRWhiteboardGamePack : IV12Gamepack
{
    public string Name => "XR Whiteboard";

    public void Initialize()
    {
        var root = GameRoot.Instance
            ?? throw new InvalidOperationException("No active GameRoot when the gamepak initialized.");

        // Touch the engine types the scene uses so they are loaded before the
        // WorldML parser resolves component names.
        _ = typeof(PenInputComponent);
        _ = typeof(RenderTextureComponent);
        _ = typeof(V12.Basic.Player.PlayerRigComponent);
        _ = typeof(V12.Basic.Player.PlayerViewRigComponent);
        _ = typeof(WhiteboardBoardComponent);
        _ = typeof(WhiteboardStrokeComponent);
        _ = typeof(WhiteboardControllerComponent);

        BasicRegistry.RegisterAll(root);
    }

    public void OnStart()
    {
        GameRoot.Log.Information(
            "[XRWhiteboard] Started. Draw with the mouse or a pen tablet; XR uses the right hand.");
    }
}
