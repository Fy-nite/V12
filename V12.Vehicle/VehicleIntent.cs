using System;
using System.Numerics;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Vehicle;

/// <summary>
/// What the driver asks the vehicle to do. Intent only: no transform and no
/// velocity, so a keyboard, a pad, a replay or an AI driver all feed the same
/// drivetrain and wheel model.
/// </summary>
public struct VehicleIntent
{
    /// <summary>Forward drive, 0..1.</summary>
    public float Throttle;

    /// <summary>Brake (and reverse when the car is nearly stopped), 0..1.</summary>
    public float Brake;

    /// <summary>Steering, -1 left to +1 right.</summary>
    public float Steer;

    public bool Handbrake;
}

/// <summary>The scene the vehicle reads without touching components directly.</summary>
public readonly struct VehicleContext
{
    public VehicleContext(GameRoot root, IWorldElement owner, float deltaTime)
    {
        Root = root;
        Owner = owner;
        DeltaTime = deltaTime;
    }

    public GameRoot Root { get; }
    public IWorldElement Owner { get; }
    public float DeltaTime { get; }
}

/// <summary>Produces <see cref="VehicleIntent"/>. A source never moves the car.</summary>
public interface IVehicleInputSource
{
    string Name { get; }

    void Sample(in VehicleContext context, ref VehicleIntent intent);
}

/// <summary>No input: parked, remote-driven or scripted.</summary>
public sealed class NullVehicleInputSource : IVehicleInputSource
{
    public static NullVehicleInputSource Instance { get; } = new();

    public string Name => "null";

    public void Sample(in VehicleContext context, ref VehicleIntent intent) { }
}

/// <summary>
/// Intent that arrives from somewhere else (a network peer, a replay, an AI).
/// The local vehicle still runs the same drivetrain, so behaviour is identical.
/// </summary>
public sealed class RemoteVehicleInputSource : IVehicleInputSource
{
    private readonly object _gate = new();
    private VehicleIntent _intent;

    public string Name => "remote";

    public void Write(in VehicleIntent intent)
    {
        lock (_gate) _intent = intent;
    }

    public void Sample(in VehicleContext context, ref VehicleIntent intent)
    {
        lock (_gate) intent = _intent;
    }
}

/// <summary>
/// The desktop source: W/S, A/D, Space and a pad on the same actions. Triggers
/// are analog throttle and brake; the right/left shoulders are handbrake.
/// </summary>
public sealed class DesktopVehicleInputSource : IVehicleInputSource
{
    private V12.Core.Input.InputActionMap? _actions;

    public string Name => "desktop";

    public float TriggerDeadzone { get; set; } = 0.08f;
    public float SteerDeadzone { get; set; } = 0.12f;

    public void Sample(in VehicleContext context, ref VehicleIntent intent)
    {
        if (_actions is null)
        {
            if (context.Root.Registry.Get<V12.Core.Input.InputService>() is not { } input)
                return;

            var actions = new V12.Core.Input.InputActionMap { Name = "VehicleInput" };

            // Keyboard throttle is digital; the pad trigger is analog and is
            // added on top so either device works at the same time.
            actions.BindAxis("Throttle", V12.Core.Input.InputKey.W);
            actions.AddAxis("Throttle", V12.Core.Input.GamepadAxis.TriggerRight);
            actions.BindAxis("Brake", V12.Core.Input.InputKey.S);
            actions.AddAxis("Brake", V12.Core.Input.GamepadAxis.TriggerLeft);
            actions.BindAxis("Steer", V12.Core.Input.InputKey.D, V12.Core.Input.InputKey.A);
            actions.AddAxis("Steer", V12.Core.Input.GamepadAxis.LeftX);
            actions.BindButton("Handbrake", V12.Core.Input.InputKey.Space);
            actions.AddButton("Handbrake", V12.Core.Input.GamepadButton.RightShoulder);
            actions.AddButton("Handbrake", V12.Core.Input.GamepadButton.A);

            actions.Attach(input);
            _actions = actions;
        }

        _actions.Update(context.DeltaTime);

        intent.Throttle = Math.Clamp(_actions.GetAxis("Throttle"), 0f, 1f);
        intent.Brake = Math.Clamp(_actions.GetAxis("Brake"), 0f, 1f);

        float steer = _actions.GetAxis("Steer");
        intent.Steer = MathF.Abs(steer) < SteerDeadzone ? 0f : steer;

        if (intent.Throttle < TriggerDeadzone)
            intent.Throttle = 0f;
        if (intent.Brake < TriggerDeadzone)
            intent.Brake = 0f;

        intent.Handbrake = _actions.GetButton("Handbrake");
    }

    /// <summary>Unregisters the action map when its vehicle is detached.</summary>
    public void Detach(V12.Core.Input.InputService input)
    {
        if (_actions is null)
            return;

        _actions.Detach(input);
        _actions = null;
    }
}
