using System;
using System.Numerics;
using V12.Basic.Components;
using V12.Components;
using V12.Components.UI;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using V12.Voxel;
using V12.Voxel.Components;

namespace VoxelPlanet;

/// <summary>
/// First-person player on a spherical voxel planet.
///
/// The stock player motor assumes world-up movement, which is wrong on a sphere:
/// gravity points at the planet centre and the horizon curves away. This
/// controller rebuilds the movement basis from the local surface normal every
/// tick, drives the physics character body's tangential velocity, and rotates the
/// rig so the camera's up follows the planet. Ground state comes from the
/// backend's ground probe, which already probes along local gravity.
///
/// It also drives the terrain tool, so walking and digging share one input map.
/// </summary>
[ComponentEntry("GAMEPLAY", "Voxel Planet Player", SingleInstance = true)]
public sealed class VoxelPlanetPlayerComponent : ComponentBase
{
    private const float LookSensitivity = 0.0024f;
    private const float PitchLimit = 1.45f;

    private GameRoot? _root;
    private InputService? _input;
    private InputActionMap? _actions;
    private IWorldElement? _owner;
    private IWorldElement? _cameraElement;
    private CameraComponent? _camera;
    private VoxelPlanetComponent? _planet;
    private PhysicsBodyComponent? _body;

    private float _pitch = -0.15f;
    private float _yawDelta;
    private Vector3 _forward = -Vector3.UnitZ;
    private float _radius = 2.4f;
    private float _brushCooldown;
    private float _hudCooldown;
    private float _fireCooldown;
    private bool _spawned;
    private bool _craterCarved;
    private bool _captured;

    private LabelComponent? _modeLabel;
    private LabelComponent? _statsLabel;

    public override string Description => "First-person player and voxel tool on a sphere";

    /// <summary>Metres per second on the ground.</summary>
    public float MoveSpeed { get; set; } = 6f;

    public float SprintMultiplier { get; set; } = 1.7f;
    public float JumpSpeed { get; set; } = 6.2f;
    public float GroundAcceleration { get; set; } = 18f;
    public float AirAcceleration { get; set; } = 3f;
    public float EyeHeight { get; set; } = 0.75f;

    /// <summary>Carve a shallow crater at spawn so the strata show immediately.</summary>
    public bool CarveStartupCrater { get; set; } = true;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _owner = worldElement;
        _root = GameRoot.Instance;
        _input = _root?.Registry.Get<InputService>();
        BindInput();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_actions != null && _input != null)
            _actions.Detach(_input);

        _actions = null;
        _input = null;
        _owner = null;
        _cameraElement = null;
        _camera = null;
        _planet = null;
        _body = null;
        base.OnDetach(worldElement);
    }

    private void BindInput()
    {
        if (_input == null)
        {
            GameRoot.Log?.Warning("[VoxelPlanet] No InputService; player input disabled.");
            return;
        }

        var actions = new InputActionMap { Name = "VoxelPlanetPlayer" };

        actions.BindAxis("MoveX", InputKey.D, InputKey.A);
        actions.BindAxis("MoveZ", InputKey.W, InputKey.S);
        actions.BindDeltaAxis("MouseX", "mouse_dx", "");
        actions.BindDeltaAxis("MouseY", "mouse_dy", "");

        actions.BindButton("Jump", InputKey.Space);
        actions.BindButton("Sprint", InputKey.LeftShift);
        actions.BindButton("Capture", "mouse_right");
        actions.BindButton("Dig", "mouse_left");
        actions.BindButton("Fill", InputKey.E);
        actions.BindButton("Smooth", InputKey.Q);
        actions.BindButton("Reset", InputKey.Back);
        actions.BindAxis("BrushRadius", "ui_wheel", "");

        actions.Attach(_input);
        _actions = actions;
    }

    public override void Update(float deltaTime)
    {
        if (_actions == null)
            return;

        _actions.Update(deltaTime);

        Resolve();
        if (_planet?.Terrain == null || _body?.Body == null || _owner == null)
            return;

        if (!_spawned)
            Spawn();

        if (_actions.GetButtonDown("Capture") && _root?.MouseCapture is { } capture)
            capture.SetCaptured(!capture.IsCaptured);

        if (_actions.GetButtonDown("Reset"))
            ResetPlayer();

        bool captured = _root?.MouseCapture?.IsCaptured ?? false;
        _captured = captured;

        if (captured)
            UpdateLook();

        UpdateBody(deltaTime);
        UpdateRig();

        if (!_craterCarved && CarveStartupCrater)
        {
            CarveStartupCraterNow();
            _craterCarved = true;
        }

        if (captured)
            UpdateTool(deltaTime);

        UpdateHud(deltaTime);
    }

    private void Resolve()
    {
        _planet ??= _root?
            .FindElementWithComponent<VoxelPlanetComponent>()?
            .GetComponent<VoxelPlanetComponent>();

        _body ??= _owner?.GetComponent<PhysicsBodyComponent>();

        if (_cameraElement == null && _owner != null)
        {
            _cameraElement = _owner.FindChildByNameRecursive("DesktopCamera");
            _camera = _cameraElement?.GetComponent<CameraComponent>();
        }
    }

    // ── Spawn ───────────────────────────────────────────────────────────────

    private void Spawn()
    {
        if (_planet == null || _body?.Body == null || _owner == null)
            return;

        Vector3 up = Vector3.UnitY;
        Vector3 center = PlanetCenterWorld();
        float radius = _planet.Radius + _planet.NoiseAmplitude + 3f;

        var position = center + up * radius;

        _forward = BaseForward(up);
        _yawDelta = 0f;
        _pitch = -0.15f;

        _body.Body.Position = position;
        _body.Body.LinearVelocity = Vector3.Zero;
        _owner.LocalTransform = new TRS(position, Quaternion.Identity, Vector3.One);

        _spawned = true;
    }

    private void ResetPlayer()
    {
        _spawned = false;
        _craterCarved = false;
        _yawDelta = 0f;
        _pitch = -0.15f;
        if (_body?.Body != null)
        {
            _body.Body.LinearVelocity = Vector3.Zero;
            _body.Body.AngularVelocity = Vector3.Zero;
        }
    }

    private Vector3 PlanetCenterWorld()
    {
        if (_planet?.Owner is { } planetElement)
        {
            Matrix4x4 world = planetElement.WorldTransform;
            return new Vector3(world.M41, world.M42, world.M43);
        }

        return Vector3.Zero;
    }

    // ── Look and movement ───────────────────────────────────────────────────

    private void UpdateLook()
    {
        _yawDelta -= _actions!.GetAxis("MouseX") * LookSensitivity;
        _pitch -= _actions.GetAxis("MouseY") * LookSensitivity;
        _pitch = Math.Clamp(_pitch, -PitchLimit, PitchLimit);
    }

    private void UpdateBody(float deltaTime)
    {
        if (_body?.Body == null || _planet == null || _owner == null)
            return;

        Vector3 position = _body.Body.Position;
        Vector3 up = position - PlanetCenterWorld();
        up = up.LengthSquared() > 1e-6f ? Vector3.Normalize(up) : Vector3.UnitY;

        // Turn around the local up, then re-project the carried forward vector
        // onto the new tangent plane. Deriving the basis from a fixed world axis
        // instead would snap 90 degrees when walking over a pole.
        if (MathF.Abs(_yawDelta) > 1e-6f)
        {
            _forward = Vector3.Transform(_forward, Quaternion.CreateFromAxisAngle(up, _yawDelta));
            _yawDelta = 0f;
        }

        Vector3 forward = _forward - up * Vector3.Dot(_forward, up);
        forward = forward.LengthSquared() > 1e-6f
            ? Vector3.Normalize(forward)
            : BaseForward(up);
        _forward = forward;

        Vector3 right = Vector3.Cross(forward, up);
        right = right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : BaseRight(up);

        float moveX = Math.Clamp(_actions!.GetAxis("MoveX"), -1f, 1f);
        float moveZ = Math.Clamp(_actions.GetAxis("MoveZ"), -1f, 1f);

        Vector3 move = forward * moveZ + right * moveX;
        if (move.LengthSquared() > 1f)
            move = Vector3.Normalize(move);

        bool sprint = _actions.GetButton("Sprint");
        float speed = MoveSpeed * (sprint ? SprintMultiplier : 1f);

        Vector3 velocity = _body.Body.LinearVelocity;
        float vertical = Vector3.Dot(velocity, up);
        Vector3 tangent = velocity - up * vertical;

        bool grounded = _body.Body.IsOnFloor;
        float acceleration = grounded ? GroundAcceleration : AirAcceleration;
        float blend = 1f - MathF.Exp(-acceleration * deltaTime);

        tangent = Vector3.Lerp(tangent, move * speed, blend);

        if (grounded && _actions.GetButtonDown("Jump"))
            vertical = JumpSpeed;

        _body.Body.LinearVelocity = tangent + up * vertical;

        Quaternion orientation = RotationFromBasis(right, up, forward);
        _body.Body.Rotation = orientation;

        var local = _owner.LocalTransform;
        _owner.LocalTransform = new TRS(position, orientation, local.Scale);
    }

    private void UpdateRig()
    {
        if (_cameraElement == null || _camera == null)
            return;

        _cameraElement.LocalTransform = new TRS(
            new Vector3(0f, EyeHeight, 0f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, _pitch),
            Vector3.One);

        _camera.IsCurrent = true;
    }

    /// <summary>Engine convention: forward is -Z, so the local frame is
    /// (right, up, back) with back = -forward.</summary>
    private static Quaternion RotationFromBasis(Vector3 right, Vector3 up, Vector3 forward)
    {
        var matrix = new Matrix4x4(
            right.X, right.Y, right.Z, 0f,
            up.X, up.Y, up.Z, 0f,
            -forward.X, -forward.Y, -forward.Z, 0f,
            0f, 0f, 0f, 1f);

        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(matrix));
    }

    private static Vector3 BaseForward(Vector3 up)
    {
        Vector3 right = BaseRight(up);
        return Vector3.Normalize(Vector3.Cross(up, right));
    }

    private static Vector3 BaseRight(Vector3 up)
    {
        Vector3 reference = MathF.Abs(Vector3.Dot(up, Vector3.UnitZ)) < 0.9f
            ? Vector3.UnitZ
            : Vector3.UnitX;

        Vector3 right = Vector3.Cross(up, reference);
        return right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : Vector3.UnitX;
    }

    // ── Tool ────────────────────────────────────────────────────────────────

    private void UpdateTool(float deltaTime)
    {
        if (_planet == null || _cameraElement == null)
            return;

        _radius = Math.Clamp(_radius + _actions!.GetAxis("BrushRadius") * 0.6f, 1f, 10f);

        _fireCooldown -= deltaTime;
        if (_fireCooldown > 0f)
            return;

        VoxelBrushMode mode = CurrentMode;
        bool wantsEdit = _actions.GetButton("Dig") || mode != VoxelBrushMode.Dig;
        if (!wantsEdit)
            return;

        _fireCooldown = 0.05f;

        Matrix4x4 world = _cameraElement.WorldTransform;
        var origin = new Vector3(world.M41, world.M42, world.M43);
        var direction = new Vector3(-world.M31, -world.M32, -world.M33);

        float strength = _planet.Terrain!.Settings.VoxelSize * 0.5f;
        _planet.TryUseTool(origin, direction, _radius, mode, strength, out _);
    }

    private VoxelBrushMode CurrentMode
    {
        get
        {
            if (_actions?.GetButton("Fill") == true)
                return VoxelBrushMode.Fill;

            if (_actions?.GetButton("Smooth") == true)
                return VoxelBrushMode.Smooth;

            return VoxelBrushMode.Dig;
        }
    }

    private void CarveStartupCraterNow()
    {
        if (_planet == null)
            return;

        Vector3 up = Vector3.UnitY;
        Vector3 center = PlanetCenterWorld();
        Vector3 from = center + up * (_planet.Radius + _planet.NoiseAmplitude + 20f);

        if (!_planet.TryRaycast(from, -up, out VoxelHit hit, 80f))
            return;

        Vector3 inward = -up;

        _planet.ApplyWorldBrush(hit.Point + inward * 1.8f, 5.4f, 3.6f, VoxelBrushMode.Dig);
        _planet.ApplyWorldBrush(hit.Point + inward * 0.9f + BaseRight(up) * 4.4f, 2.9f, 2.6f, VoxelBrushMode.Dig);
        _planet.ApplyWorldBrush(hit.Point + inward * 1.4f - BaseRight(up) * 3.8f, 2.2f, 2.2f, VoxelBrushMode.Dig);
    }

    // ── HUD ─────────────────────────────────────────────────────────────────

    private void UpdateHud(float deltaTime)
    {
        _hudCooldown -= deltaTime;
        if (_hudCooldown > 0f)
            return;

        _hudCooldown = 0.2f;

        _modeLabel ??= FindLabel("HudMode");
        _statsLabel ??= FindLabel("HudStats");

        if (_modeLabel != null)
        {
            _modeLabel.Text = _captured
                ? $"{CurrentMode.ToString().ToUpperInvariant()}  {_radius:0.0} m"
                : "RIGHT CLICK TO CAPTURE";
        }

        if (_statsLabel != null && _planet != null)
        {
            _statsLabel.Text =
                $"chunks {_planet.ChunkCount}/{_planet.SelectedChunkCount}   " +
                $"draws {_planet.SectorCount}   edits {_planet.EditedVoxelCount}   " +
                $"stream {_planet.LastStreamMilliseconds:0.0} ms";
        }
    }

    private LabelComponent? FindLabel(string name) =>
        _owner?.GetRoot().FindChildByNameRecursive(name)?.GetComponent<LabelComponent>();
}
