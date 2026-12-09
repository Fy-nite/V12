using V12;
using V12.Basic;
using V12.Core;
using V12.Vehicle;

namespace VehicleDemo;

/// <summary>
/// Registers the standard gameplay services plus the vehicle surface catalog,
/// then builds the test yard once the engine has a root.
/// </summary>
public sealed class VehicleDemoGamepack : IV12Gamepack
{
    private GameRoot _root = null!;

    public string Name => "V12 Vehicle Demo";

    public void Initialize()
    {
        _root = GameRoot.Instance
            ?? throw new InvalidOperationException("No active GameRoot when VehicleDemo initialized.");

        BasicRegistry.RegisterAll(_root);
        VehicleRegistration.RegisterAll(_root);

        // A flat test yard wants ordinary earth gravity.
        if (_root.PhysicsBackend is { } physics)
            physics.Gravity = new System.Numerics.Vector3(0f, -9.81f, 0f);
    }

    public void OnStart()
    {
        // The world file owns a VehicleDemoBootstrap element, which builds the
        // C# scene after the world is unlocked. Building here would run before
        // the host has loaded that world.
        GameRoot.Log?.Information("[VehicleDemo] Started");
    }
}
