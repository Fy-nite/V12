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
    private float _claimTimer;
    private bool _grantLogged;

    /// <summary>How long a remote occupant waits for the host's grant before
    /// giving the seat back. A denied claim is never answered (first claim
    /// wins), so silence past this means somebody else is driving.</summary>
    private const float ClaimTimeoutSeconds = 1f;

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

        // Host-arbitrated occupancy mirror: whoever the host granted the
        // chassis to is the occupant on every peer. Local seat anchoring is
        // peer-local state, so without this stamp two players could sit in
        // the same seat on their own replicas at once.
        var session = SimulationAuthority.SessionFor(root, owner);
        if (session is not null)
        {
            long authorityOwner = session.Authorities.GetSimulatingPlayer(session.World, owner);
            if (authorityOwner != 0)
            {
                _seat.OccupantPlayerId = authorityOwner;
            }
            else if (_seat.Occupant is null && _seat.OccupantPlayerId != 0
                     && _seat.OccupantPlayerId != session.LocalPlayerId)
            {
                _seat.OccupantPlayerId = 0;
            }
        }

        bool occupied = _seat.Occupant is not null;

        if (occupied)
        {
            if (!SimulationAuthority.NeedsClaim(root, owner))
            {
                // Granted (or already local): the claim landed.
                if (_claimRequested && !_grantLogged)
                {
                    _grantLogged = true;
                    GameRoot.Log?.Information(
                        "[VehicleAuthority] Claim granted for '{Owner}'; this peer now simulates it",
                        owner.Name);
                }
                _claimTimer = 0f;
                return;
            }

            // A denied claim is never answered; first claim wins. We only send
            // once per occupancy so a rejected driver cannot spam the host.
            if (!_claimRequested)
                _claimRequested = SimulationAuthority.Claim(root, owner);

            _claimTimer += deltaTime;
            if (_claimTimer >= ClaimTimeoutSeconds)
            {
                // Nobody granted us the car: do not stay anchored in a
                // replica someone else is simulating. The arbiter never waits
                // on itself, so this only applies to a claiming client.
                if (session is { Authority: WorldAuthority.Remote })
                {
                    GameRoot.Log?.Warning(
                        "[VehicleAuthority] Claim for '{Owner}' timed out; leaving the seat",
                        owner.Name);
                    _seat.Exit();
                    _claimRequested = false;
                    _claimTimer = 0f;
                    _grantLogged = false;
                }
                else
                {
                    _claimTimer = 0f;
                }
            }
        }
        else if (_claimRequested)
        {
            SimulationAuthority.Release(root, owner);
            _claimRequested = false;
            _claimTimer = 0f;
            _grantLogged = false;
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
