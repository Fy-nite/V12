using System;
using System.Numerics;
using V12.Atmosphere;
using V12.Basic.Components;
using V12.Components;
using V12.Components.UI;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using V12.Rendering;

namespace AtmospherePlanets;

/// <summary>
/// Demo controller for the two-planet atmosphere scene.
///
/// It deliberately uses the stock <see cref="PlayerComponent"/> rather than a
/// separate camera rig: the player already owns the desktop camera, mouse look,
/// WASD movement and flying mode. This component adds the sample-specific bits:
/// mouse capture, scroll-wheel flight speed, a speed clamp, and the optional
/// volumetric fog driven by the local <see cref="EnvironmentProbeComponent"/>.
/// </summary>
[ComponentEntry("GAMEPLAY", "Atmosphere Fly Controller", SingleInstance = true, SortOrder = 8, Icon = "plane")]
public sealed class AtmosphereFlyController : ComponentBase
{
    private GameRoot? _root;
    private InputService? _input;
    private InputActionMap? _actions;
    private PlayerComponent? _player;
    private EnvironmentProbeComponent? _probe;
    private EnvironmentComponent? _environment;

    private LabelComponent? _modeLabel;
    private LabelComponent? _statsLabel;
    private LabelComponent? _speedLabel;
    private LabelComponent? _fogLabel;

    private float _hudTimer;
    private bool _volumetricOn;
    private bool _playerConfigured;

    /// <summary>Slowest flight speed the wheel can select, m/s.</summary>
    public float MinSpeed { get; set; } = 20f;

    /// <summary>Fastest flight speed the wheel can select, m/s.</summary>
    public float MaxSpeed { get; set; } = 2_000_000f;

    /// <summary>Multiplier per wheel notch.</summary>
    public float WheelStep { get; set; } = 2.0f;

    /// <summary>Enables the screen-space volumetric fog path while in atmosphere.</summary>
    public bool EnableVolumetricFog { get; set; } = true;

    /// <summary>Volumetric scattering density at sea-level air.</summary>
    public float VolumetricDensity { get; set; } = 0.006f;

    /// <summary>Depth-fog density at sea-level air.</summary>
    public float DepthFogDensity { get; set; } = 0.000015f;

    /// <summary>World-space distance the volumetric fog raymarches.</summary>
    public float FogLength { get; set; } = 30_000f;

    public override string Description => "Fly camera, wheel speed and atmosphere-driven fog";

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);

        _root = GameRoot.Instance;
        _input = _root?.Registry.Get<InputService>();
        BindInput();

        _player = worldElement.GetComponent<PlayerComponent>();
        ConfigurePlayer();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_actions != null && _input != null)
            _actions.Detach(_input);

        _actions = null;
        _input = null;
        _root = null;
        _player = null;
        _playerConfigured = false;
        _probe = null;
        _environment = null;
        _modeLabel = null;
        _statsLabel = null;
        _speedLabel = null;
        _fogLabel = null;

        base.OnDetach(worldElement);
    }

    private void BindInput()
    {
        if (_input == null)
        {
            GameRoot.Log?.Warning("[AtmospherePlanets] No InputService; fly controls disabled.");
            return;
        }

        var actions = new InputActionMap { Name = "AtmospherePlanets" };
        actions.BindButton("Capture", "mouse_right");
        actions.BindAxis("SpeedWheel", "ui_wheel", "");
        // R is the host's existing "interact" action.
        actions.BindButton("FogToggle", "interact");
        actions.Attach(_input);
        _actions = actions;
    }

    private void ConfigurePlayer()
    {
        if (_player == null || _playerConfigured)
            return;

        _playerConfigured = true;
        _player.IsFlying = true;
        _player.FlySpeed = Math.Clamp(
            _player.FlySpeed > MinSpeed ? _player.FlySpeed : 2_000f,
            MinSpeed,
            MaxSpeed);
        _player.SprintMultiplier = 8f;
    }

    public override void Update(float deltaTime)
    {
        _actions?.Update(deltaTime);

        _player ??= Owner?.GetComponent<PlayerComponent>();
        _probe ??= Owner?.GetComponent<EnvironmentProbeComponent>();
        ConfigurePlayer();

        if (_player != null)
        {
            _player.IsFlying = true;

            float wheel = _actions?.GetAxis("SpeedWheel") ?? 0f;
            if (MathF.Abs(wheel) > 0.001f)
            {
                _player.FlySpeed = Math.Clamp(
                    _player.FlySpeed * MathF.Pow(WheelStep, wheel),
                    MinSpeed,
                    MaxSpeed);
            }
        }

        if (_actions?.GetButtonDown("Capture") == true &&
            _root?.MouseCapture is { } capture)
        {
            capture.SetCaptured(!capture.IsCaptured);
        }

        if (_actions?.GetButtonDown("FogToggle") == true)
            _volumetricOn = !_volumetricOn;

        UpdateFog();
        UpdateHud(deltaTime);
    }

    private void UpdateFog()
    {
        _environment ??= _root?
            .FindElementWithComponent<EnvironmentComponent>()?
            .GetComponent<EnvironmentComponent>();

        if (_environment == null)
            return;

        EnvironmentSample sample = _probe?.Sample ?? EnvironmentSample.DefaultAir;
        bool inAtmosphere = sample.Fluid != FluidType.Vacuum
            && sample.PressureKPa > 0.2f
            && sample.Density > 0.0005f;

        // Thin Mars air gets a faint haze; sea-level air gets the full effect.
        float density = Math.Clamp(sample.Density / 1.225f, 0f, 1.5f);
        float strength = inAtmosphere ? 0.25f + MathF.Min(density, 1f) * 0.75f : 0f;
        Vector3 fog = FogColour(sample);

        _environment.FogMode = FogMode.Exponential;
        _environment.FogR = fog.X;
        _environment.FogG = fog.Y;
        _environment.FogB = fog.Z;
        _environment.FogDensity = inAtmosphere ? DepthFogDensity * strength : 0f;
        _environment.FogSkyAffect = inAtmosphere ? 0.35f : 0f;

        _environment.VolumetricFogEnabled =
            EnableVolumetricFog && _volumetricOn && inAtmosphere;
        _environment.VolumetricFogDensity =
            inAtmosphere ? VolumetricDensity * strength : 0f;
        _environment.VolumetricFogAnisotropy = 0.45f;
        _environment.VolumetricFogLength = FogLength;
        _environment.VolumetricFogSkyAffect = 0.25f;
    }

    private void UpdateHud(float deltaTime)
    {
        _hudTimer -= deltaTime;
        if (_hudTimer > 0f)
            return;

        _hudTimer = 0.2f;

        _modeLabel ??= FindLabel("HudMode");
        _statsLabel ??= FindLabel("HudStats");
        _speedLabel ??= FindLabel("HudSpeed");
        _fogLabel ??= FindLabel("HudFog");

        bool captured = _root?.MouseCapture?.IsCaptured ?? false;
        EnvironmentSample sample = _probe?.Sample ?? EnvironmentSample.DefaultAir;

        if (_modeLabel != null)
        {
            _modeLabel.Text = captured
                ? "CAPTURED  ·  WASD FLY  ·  WHEEL SPEED"
                : "RIGHT CLICK TO CAPTURE";
        }

        if (_statsLabel != null)
        {
            _statsLabel.Text =
                $"{sample.Describe().ToUpperInvariant()}   " +
                $"{sample.PressureKPa:0.0} kPa   " +
                $"O2 {sample.OxygenFraction * 100f:0.0}%   " +
                $"{sample.TemperatureC:0} C";
        }

        if (_speedLabel != null && _player != null)
            _speedLabel.Text = $"fly {_player.FlySpeed:0} m/s   ·   shift boost";

        if (_fogLabel != null)
        {
            bool inAtmosphere = sample.Fluid != FluidType.Vacuum
                && sample.PressureKPa > 0.2f
                && sample.Density > 0.0005f;
            string state = !_volumetricOn
                ? "OFF"
                : inAtmosphere ? "ON" : "ON (vacuum hides it)";
            _fogLabel.Text = $"R  volumetric fog  {state}";
        }
    }

    private LabelComponent? FindLabel(string name) =>
        Owner?.GetRoot().FindChildByNameRecursive(name)?.GetComponent<LabelComponent>();

    private static Vector3 FogColour(in EnvironmentSample sample)
    {
        if (sample.Fluid == FluidType.Water)
            return new Vector3(0.14f, 0.37f, 0.39f);

        if (sample.OxygenFraction > 0.05f)
            return new Vector3(0.52f, 0.68f, 0.82f);

        return new Vector3(0.55f, 0.36f, 0.25f);
    }
}
