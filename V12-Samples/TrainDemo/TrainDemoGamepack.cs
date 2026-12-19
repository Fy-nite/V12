using V12;
using V12.Basic;
using V12.Core;
using V12.Vehicle;

namespace TrainDemo;

/// <summary>
/// Registers the standard gameplay services plus the vehicle surface catalog,
/// then lets the world bootstrap build the rail scene once the engine has a
/// root. The rail layer itself needs no extra registration.
/// </summary>
public sealed class TrainDemoGamepack : IV12Gamepack
{
    private GameRoot _root = null!;

    public string Name => "V12 Train Demo";

    public void Initialize()
    {
        _root = GameRoot.Instance
            ?? throw new InvalidOperationException("No active GameRoot when TrainDemo initialized.");

        BasicRegistry.RegisterAll(_root);
        VehicleRegistration.RegisterAll(_root);

        // The loop is an ordinary world with earth gravity.
        if (_root.PhysicsBackend is { } physics)
            physics.Gravity = new System.Numerics.Vector3(0f, -9.81f, 0f);
    }

    public void OnStart()
    {
        // The world file owns a TrainDemoBootstrap element, which builds the
        // C# scene after the world is unlocked.
        GameRoot.Log?.Information("[TrainDemo] Started");
    }
}
