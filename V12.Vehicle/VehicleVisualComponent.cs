using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Vehicle;

/// <summary>
/// Wheel presentation on a peer that is not simulating the car. The simulating
/// peer publishes a compact pose in <see cref="VehicleComponent"/>'s synced
/// visual fields; this component applies it to the child wheel elements.
///
/// The simulation root keeps <c>SimulationScope = Simulator</c>. This companion
/// is <c>Replica</c>, so exactly one of the two writes the wheels on any peer.
/// </summary>
[ComponentEntry("PHYSICS", "Vehicle Visual", SortOrder = 11, Icon = "eye")]
public sealed class VehicleVisualComponent : ComponentBase
{
    public override string Name => "Vehicle Visual";
    public override string Description => "Applies replicated wheel steering, suspension and spin";

    public override ComponentSimulationScope SimulationScope => ComponentSimulationScope.Replica;

    private VehicleComponent? _vehicle;
    private bool _resolved;

    public override void Update(float deltaTime)
    {
        if (Owner is not { } owner)
            return;

        _vehicle ??= owner.GetComponent<VehicleComponent>();
        if (_vehicle is null)
            return;

        if (!_resolved)
        {
            // A replica does not tick VehicleComponent, so the wheels have not
            // been discovered on this peer yet.
            _resolved = true;
            _vehicle.RebuildWheels();
        }

        var wheels = _vehicle.Wheels;
        for (int i = 0; i < wheels.Count; i++)
        {
            var reference = wheels[i];
            var wheel = reference.Wheel;

            float compression = i switch
            {
                0 => _vehicle.VisualCompression0,
                1 => _vehicle.VisualCompression1,
                2 => _vehicle.VisualCompression2,
                3 => _vehicle.VisualCompression3,
                _ => 0f,
            };

            float steer = wheel.SteerVisual ? _vehicle.VisualSteerAngle : 0f;
            float spin = wheel.SpinVisual ? _vehicle.VisualSpin : 0f;
            VehicleWheelVisuals.Apply(reference.Element, wheel, compression, steer, spin);
        }
    }

    public override IWorldElement BuildUI() => new Element();
}
