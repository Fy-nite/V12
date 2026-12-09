using V12.Basic.Grabbing;
using V12.Basic.Player;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Vehicle;

/// <summary>
/// Requests the chassis for the local player while they occupy the driver seat,
/// and gives it back on exit. This is the vehicle counterpart of a grabber's
/// claim: a client asks the host to become the simulating user, then the normal
/// component and physics gates make the car tick and replicate locally.
///
/// The component ticks on every peer because a replica's local seat is a local
/// UI/game action even when the car itself is remote.
/// </summary>
[ComponentEntry("PHYSICS", "Vehicle Authority", SortOrder = 12, Icon = "tower-broadcast")]
public sealed class VehicleAuthorityComponent : ComponentBase
{
    public override string Name => "Vehicle Authority";
    public override string Description => "Claims the car for the local driver and releases it on exit";

    public override ComponentSimulationScope SimulationScope => ComponentSimulationScope.Everywhere;

    private SeatComponent? _seat;
    private bool _claimRequested;

    public override void Update(float deltaTime)
    {
        if (Owner is not { } owner || GameRoot.Instance is not { } root)
            return;

        _seat ??= owner.GetComponent<VehicleComponent>()?.DriverSeat
                  ?? owner.FindChildByNameRecursive(
                         owner.GetComponent<VehicleComponent>()?.DriverSeatName ?? "DriverSeat")
                     ?.GetComponent<SeatComponent>();

        if (_seat is null)
            return;

        bool occupied = _seat.Occupant is not null;

        if (occupied)
        {
            // A denied claim is never answered; first claim wins. We only send
            // once per occupancy so a rejected driver cannot spam the host.
            if (!_claimRequested && SimulationAuthority.NeedsClaim(root, owner))
                _claimRequested = SimulationAuthority.Claim(root, owner);
        }
        else if (_claimRequested)
        {
            SimulationAuthority.Release(root, owner);
            _claimRequested = false;
        }
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_claimRequested && GameRoot.Instance is { } root)
            SimulationAuthority.Release(root, worldElement);

        _claimRequested = false;
        _seat = null;
        base.OnDetach(worldElement);
    }

    public override IWorldElement BuildUI() => new Element();
}
