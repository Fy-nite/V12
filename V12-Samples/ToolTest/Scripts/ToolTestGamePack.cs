using System;
using V12;
using V12.Basic;
using V12.Basic.Player;
using V12.Basic.Tools;
using V12.Components;
using V12.Core;

namespace ToolTest;

/// <summary>
/// Registers the player stack and pins the engine types the scene names, so the
/// WorldML parser resolves them before the world loads.
/// </summary>
public sealed class ToolTestGamePack : IV12Gamepack
{
    public string Name => "Tool Test";

    public void Initialize()
    {
        var root = GameRoot.Instance
            ?? throw new InvalidOperationException("No active GameRoot when the tool test initialized.");

        _ = typeof(PlayerRigComponent);
        _ = typeof(PlayerViewRigComponent);
        _ = typeof(LaserComponent);
        _ = typeof(ToolComponent);
        _ = typeof(ToolbeltComponent);
        _ = typeof(V12.Components.ButtonComponent);
        _ = typeof(ToolTestController);

        BasicRegistry.RegisterAll(root);
    }

    public void OnStart()
    {
        GameRoot.Log.Information(
            "[ToolTest] Started. Right-click to capture the mouse, left-click to use the tool, " +
            "E is undo, R presses buttons, 1-8 switch the world editor mode.");
    }
}
