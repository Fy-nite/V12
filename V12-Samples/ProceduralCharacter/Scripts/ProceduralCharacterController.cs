using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using V12.Core.Interfaces.Renderer;

namespace ProceduralCharacter.Components;

/// <summary>
/// Third-person movement for the procedural walk sample. WASD moves, Shift
/// runs, and the chase camera follows the body. The character has no animation
/// clip; <see cref="V12.Skeletal.Components.SkeletalProceduralLocomotionComponent"/>
/// reads the movement speed off the world transform and generates the gait.
/// </summary>
public sealed class ProceduralCharacterController : ComponentBase
{
    public override string Name => "Procedural Character Controller";
    public override string Description => "WASD movement and chase camera for the procedural walk sample";

    public float WalkSpeed { get; set; } = 0.8f;
    public float RunSpeed { get; set; } = 2.0f;
    public float TurnSmoothing { get; set; } = 12f;

    public float CameraDistance { get; set; } = 3.2f;
    public float CameraHeight { get; set; } = 0.75f;
    public float CameraPitch { get; set; } = 0.18f;

    private InputActionMap? _actions;
    private IWorldElement? _camera;
    private Vector3 _position;
    private float _yaw;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _position = worldElement.LocalTransform.Position;
        BindInput();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_actions is not null && Input() is { } input)
            _actions.Detach(input);
        _actions = null;

        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        if (_actions is null || Owner is null || deltaTime <= 0f)
            return;

        _actions.Update(deltaTime);
        ResolveCamera();
        Move(deltaTime);
        UpdateCamera();
    }

    private static InputService? Input() =>
        GameRoot.Instance?.Registry.Get<InputService>();

    private void BindInput()
    {
        if (Input() is not { } input)
        {
            GameRoot.Log?.Warning("[ProceduralCharacter] No InputService; movement disabled.");
            return;
        }

        var actions = new InputActionMap { Name = "ProceduralCharacter" };
        actions.BindAxis("MoveX", InputKey.D, InputKey.A);
        actions.BindAxis("MoveY", InputKey.W, InputKey.S);
        actions.BindButton("Sprint", InputKey.LeftShift);
        actions.Attach(input);
        _actions = actions;
    }

    private void ResolveCamera()
    {
        _camera ??= GameRoot.Instance?.SelectedWorld?
            .FindElementWithComponentRecursive<CameraComponent>();
    }

    private void Move(float deltaTime)
    {
        float x = _actions!.GetAxis("MoveX");
        float y = _actions.GetAxis("MoveY");

        var input = new Vector3(x, 0f, y);
        if (input.LengthSquared() > 1f)
            input = Vector3.Normalize(input);

        if (input.LengthSquared() > 0.0001f)
        {
            float speed = _actions.GetButton("Sprint") ? RunSpeed : WalkSpeed;
            _position += input * speed * deltaTime;

            float targetYaw = MathF.Atan2(input.X, input.Z);
            _yaw = SmoothAngle(_yaw, targetYaw, TurnSmoothing, deltaTime);
        }

        TRS local = Owner!.LocalTransform;
        Owner.LocalTransform = new TRS(_position, Quaternion.CreateFromYawPitchRoll(_yaw, 0f, 0f), local.Scale);
    }

    private void UpdateCamera()
    {
        if (_camera is null)
            return;

        // The model faces +Z once the importer's root rotation is applied, so
        // "behind" is the reverse of the body's yaw.
        float orbitYaw = _yaw + MathF.PI;
        float pitch = CameraPitch;

        var direction = new Vector3(
            MathF.Sin(orbitYaw) * MathF.Cos(pitch),
            MathF.Sin(pitch),
            MathF.Cos(orbitYaw) * MathF.Cos(pitch));

        Vector3 target = _position + Vector3.UnitY * CameraHeight;
        Vector3 position = target + direction * CameraDistance;

        var rotation = Quaternion.CreateFromYawPitchRoll(
            MathF.Atan2(direction.X, direction.Z),
            MathF.Asin(-direction.Y),
            0f);

        _camera.LocalTransform = new TRS(position, rotation);
    }

    private static float SmoothAngle(float current, float target, float smoothing, float deltaTime)
    {
        float delta = target - current;
        while (delta > MathF.PI) delta -= MathF.Tau;
        while (delta < -MathF.PI) delta += MathF.Tau;

        return current + delta * (1f - MathF.Exp(-MathF.Max(0f, smoothing) * deltaTime));
    }

    public override IWorldElement BuildUI() => new Element();
}
