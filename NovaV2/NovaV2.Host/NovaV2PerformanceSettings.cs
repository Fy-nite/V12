using System;
using Godot;
using V12.Core.Interfaces;

namespace NovaV2.Hosting;

/// <summary>
/// Godot implementation of the renderer-neutral performance controls. The frame
/// cap maps to <see cref="Engine.MaxFps"/>; vsync maps to the window's current
/// mode. The XR service saves and restores the cap while the headset owns frame
/// pacing, so a game can still read its requested desktop cap here.
/// </summary>
public sealed class NovaV2PerformanceSettings : IPerformanceSettings
{
    private int _targetFps;
    private bool _xrActive;

    public int TargetFps
    {
        get => _targetFps;
        set
        {
            _targetFps = Math.Max(0, value);
            if (!_xrActive)
                Engine.MaxFps = _targetFps;
        }
    }

    /// <summary>
    /// The headset owns frame pacing while XR is active. Keep the game's
    /// requested desktop cap intact and restore it when XR stops.
    /// </summary>
    public void SetXrActive(bool active)
    {
        if (_xrActive == active) return;
        _xrActive = active;
        Engine.MaxFps = active ? 0 : _targetFps;
    }

    public bool VSyncEnabled
    {
        get => DisplayServer.WindowGetVsyncMode() != DisplayServer.VSyncMode.Disabled;
        set => DisplayServer.WindowSetVsyncMode(value
            ? DisplayServer.VSyncMode.Enabled
            : DisplayServer.VSyncMode.Disabled);
    }
}
