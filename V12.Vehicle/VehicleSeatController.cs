using System;
using System.Numerics;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Basic.Tools;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using V12.Core.Interfaces.Physics;

namespace V12.Vehicle;

/// <summary>
/// Seat entry for a player rig. Put it on the player element (or on the element
/// that carries <see cref="PlayerRigComponent"/>): the seat key sits the rig in
/// the closest unoccupied <see cref="SeatComponent"/> and the same key stands it
/// back up.
/// <para>
/// With <see cref="RequireAim"/> the press only takes a seat on the carrier under
/// the player's aim, which is the "look at the car, press use" interaction, and
/// <see cref="ActionName"/> binds the same toggle to a named action so a game or
/// host owns the binding instead of the component owning a private key.
/// </para>
/// This is the reusable half of a vehicle demo's controller: no HUD, no palette
/// and no element names. <see cref="SeatComponent.TryEnter"/> still owns the
/// anchoring, body suspension and exit placement, so a bench or a boat seat works
/// exactly like a car seat.
/// </summary>
[ComponentEntry("GAMEPLAY", "Vehicle Seat Controller", SingleInstance = true, SortOrder = 11, Icon = "chair")]
public sealed class VehicleSeatController : ComponentBase
{
    // ── Tuning ─────────────────────────────────────────────────────────────────

    /// <summary>How close the rig must be to a seat, world units.</summary>
    public float Reach { get; set; } = 4.6f;

    /// <summary>Keyboard key that enters and leaves a seat. Set before attach.</summary>
    public InputKey SeatKey { get; set; } = InputKey.F;

    /// <summary>
    /// Optional logical action name (for example <c>"interact"</c>) bound next
    /// to <see cref="SeatKey"/>. A host or the game's own action system can
    /// publish the name, so the seat follows one game-wide binding instead of a
    /// private key. Empty disables the named source.
    /// </summary>
    public string ActionName { get; set; } = string.Empty;

    /// <summary>
    /// Only enter a seat whose carrier the player is aiming at. Turn it on for
    /// "look at the car, press the key" interaction; leave it off to enter the
    /// nearest seat in <see cref="Reach"/>. Leaving a seat never needs aim.
    /// </summary>
    public bool RequireAim { get; set; }

    /// <summary>Length of the aim ray when <see cref="RequireAim"/> is on, world units.</summary>
    public float AimRange { get; set; } = 20f;

    /// <summary>Gamepad button that enters and leaves a seat. Set before attach.</summary>
    public GamepadButton SeatButton { get; set; } = GamepadButton.Y;

    /// <summary>Bind <see cref="SeatButton"/> next to <see cref="SeatKey"/>.</summary>
    public bool UseGamepad { get; set; } = true;

    /// <summary>Only seats on a chassis carrying <see cref="VehicleComponent"/> count.</summary>
    public bool RequireVehicle { get; set; }

    /// <summary>Leave the seat when this component detaches (hot reload, world close).</summary>
    public bool AutoExitOnDetach { get; set; } = true;

    // ── Runtime ───────────────────────────────────────────────────────────────

    /// <summary>The seat this rig occupies, or null.</summary>
    public SeatComponent? Current { get; private set; }

    /// <summary>The vehicle whose chassis carries <see cref="Current"/>, when it has one.</summary>
    public VehicleComponent? CurrentVehicle { get; private set; }

    /// <summary>True while the rig is anchored to a seat.</summary>
    public bool IsSeated => Current is { IsOccupied: true };

    /// <summary>Raised after the rig is anchored to a seat.</summary>
    public event Action<VehicleSeatController, SeatComponent>? SeatEntered;

    /// <summary>Raised after the rig leaves a seat, including an outside exit.</summary>
    public event Action<VehicleSeatController, SeatComponent>? SeatExited;

    public override string Name => "Vehicle Seat Controller";
    public override string Description => "Enter and leave the nearest seat with one key";

    private InputActionMap? _actions;
    private InputService? _input;
    private PlayerRigComponent? _rig;
    private bool _rigWarned;

    // ── Lifecycle ─────────────────────────────────────────────────────────────

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        BindInput();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (AutoExitOnDetach && Current is not null)
            ExitCurrent();

        if (_actions is not null && _input is not null)
            _actions.Detach(_input);

        _actions = null;
        _input = null;
        _rig = null;
        _rigWarned = false;
        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        if (_actions is null)
            return;

        _actions.Update(deltaTime);

        // A seat can be vacated from outside (another controller, a detach, a
        // world close). Drop the stale handle before reading the key so the HUD
        // and IsSeated never report a seat that is already empty.
        ClearVacatedSeat();

        if (_actions.GetButtonDown("Seat"))
            ToggleSeat();
    }

    // ── Public actions ────────────────────────────────────────────────────────

    /// <summary>Leave the current seat, or enter the nearest one.</summary>
    public void ToggleSeat()
    {
        if (Current is not null)
            ExitCurrent();
        else
            TryEnterNearest();
    }

    /// <summary>Enter the closest unoccupied seat within <see cref="Reach"/>.</summary>
    public bool TryEnterNearest()
    {
        if (Current is not null)
            return false;

        if (!TryGetNearestSeat(out var seat) || seat is null)
            return false;

        return TryEnter(seat);
    }

    /// <summary>Enter a specific seat.</summary>
    public bool TryEnter(SeatComponent seat)
    {
        ArgumentNullException.ThrowIfNull(seat);

        if (Current is not null)
            return false;

        if (ResolveRig() is not { } rig)
            return false;

        // Another player's replicated occupancy wins over the local anchor:
        // without this every peer could sit in the same seat at once.
        long localId = SeatComponent.LocalPlayerIdFor(rig);
        if (seat.OccupantPlayerId != 0 && seat.OccupantPlayerId != localId)
        {
            GameRoot.Log?.Warning(
                "[VehicleSeat] Refused seat '{Seat}': occupied by player {Occupant}",
                seat.Owner?.Name, seat.OccupantPlayerId);
            return false;
        }

        if (!seat.TryEnter(rig))
            return false;

        GameRoot.Log?.Information(
            "[VehicleSeat] Player {Player} entered seat '{Seat}'",
            localId, seat.Owner?.Name);

        Current = seat;
        CurrentVehicle = FindVehicle(seat);
        SeatEntered?.Invoke(this, seat);
        return true;
    }

    /// <summary>Leave the current seat. Returns false when no seat is held.</summary>
    public bool ExitCurrent()
    {
        if (Current is not { } seat)
            return false;

        Current = null;
        CurrentVehicle = null;
        seat.Exit();
        SeatExited?.Invoke(this, seat);
        return true;
    }

    /// <summary>
    /// The closest unoccupied seat in reach, for a prompt or an external UI.
    /// Returns false when the rig is not resolved or nothing is close enough.
    /// </summary>
    public bool TryGetNearestSeat(out SeatComponent? seat)
    {
        seat = null;

        if (ResolveRig() is not { } rig || Owner is not { } owner)
            return false;

        // An aim-gated controller only considers seats on the carrier the player
        // is pointing at, so a bench behind the player never wins over the car
        // under the crosshair.
        IWorldElement? aimed = null;
        if (RequireAim && !TryGetAimedElement(rig, out aimed))
            return false;

        float bestDistance = Reach * Reach;
        long localId = SeatComponent.LocalPlayerIdFor(rig);
        var world = GameRoot.Instance?.GetWorldForElement(owner);
        if (world is not null)
        {
            foreach (var element in world.Root)
                VisitForSeat(element, rig.Body.Position, aimed, localId, ref seat, ref bestDistance);
        }
        else
        {
            VisitForSeat(owner.GetRoot(), rig.Body.Position, aimed, localId, ref seat, ref bestDistance);
        }

        return seat is not null;
    }

    /// <summary>The element under the player's aim ray, if anything is in range.</summary>
    private bool TryGetAimedElement(PlayerRigComponent rig, out IWorldElement? aimed)
    {
        aimed = null;

        var root = GameRoot.Instance;
        var physics = root?.Registry.Get<IPhysicsBackend>();
        if (root is null || physics is null || rig.Owner is not { } player)
            return false;

        bool xr = player.GetComponent<PlayerViewRigComponent>()?.IsXr == true;
        var aim = ToolAim.PlayerAim(player, xr);
        var ray = new Ray { Origin = aim.Origin, Direction = aim.Direction, MaxDistance = AimRange };

        // The camera sits inside the player's own capsule, so exclude its body
        // or the first hit is always the player.
        var ignoreBody = player.GetComponent<PhysicsBodyComponent>()?.Body;

        if (!physics.Raycast(ray, ignoreBody, out var hit) || hit.Body is null)
            return false;

        // Scope the search to the player's world: the global overload only
        // searches simulated worlds, so on a remote client (whose world is a
        // replica) the aimed carrier was never found and seats never opened.
        var world = root.GetWorldForElement(player);
        aimed = world is not null
            ? root.FindElement(world, e =>
                ReferenceEquals(e.GetComponent<PhysicsBodyComponent>()?.Body, hit.Body))
            : root.FindElement(e =>
                ReferenceEquals(e.GetComponent<PhysicsBodyComponent>()?.Body, hit.Body));
        return aimed is not null;
    }

    // ── Wiring ────────────────────────────────────────────────────────────────

    private void BindInput()
    {
        _input = GameRoot.Instance?.Registry.Get<InputService>();
        if (_input is null)
        {
            GameRoot.Log?.Warning("[VehicleSeatController] No InputService; seat input disabled.");
            return;
        }

        var actions = new InputActionMap { Name = "VehicleSeatController" };
        actions.BindButton("Seat", SeatKey);
        if (!string.IsNullOrWhiteSpace(ActionName))
            actions.AddButton("Seat", ActionName);
        if (UseGamepad)
            actions.AddButton("Seat", SeatButton);

        actions.Attach(_input);
        _actions = actions;
    }

    private PlayerRigComponent? ResolveRig()
    {
        if (_rig is { Owner: not null })
            return _rig;

        if (Owner is not { } owner)
            return null;

        _rig = owner.GetComponent<PlayerRigComponent>()
            ?? owner.GetComponent<PlayerViewRigComponent>()?.Rig
            ?? owner.FindChildByNameRecursive("PlayerBody")?.GetComponent<PlayerRigComponent>();

        if (_rig is null && !_rigWarned)
        {
            _rigWarned = true;
            GameRoot.Log?.Warning(
                "[VehicleSeatController] No PlayerRigComponent on or below '{Owner}'; seat input disabled.",
                owner.Name);
        }

        return _rig;
    }

    private void ClearVacatedSeat()
    {
        if (Current is not { IsOccupied: false } seat)
            return;

        Current = null;
        CurrentVehicle = null;
        SeatExited?.Invoke(this, seat);
    }

    private void VisitForSeat(
        IWorldElement element,
        Vector3 position,
        IWorldElement? aimed,
        long localPlayerId,
        ref SeatComponent? best,
        ref float bestDistance)
    {
        if (element.GetComponent<SeatComponent>() is { } seat && !seat.IsOccupied
            && (seat.OccupantPlayerId == 0 || seat.OccupantPlayerId == localPlayerId)
            && (!RequireAim || SharesCarrier(aimed, seat.Owner)))
        {
            if (!RequireVehicle || FindVehicle(seat) is not null)
            {
                float distance = Vector3.DistanceSquared(seat.SeatPosition, position);
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    best = seat;
                }
            }
        }

        foreach (var child in element.Children)
            VisitForSeat(child, position, aimed, localPlayerId, ref best, ref bestDistance);
    }

    /// <summary>
    /// True when the aimed element and the seat belong to the same carrier: the
    /// aim ray can land on the chassis body or on any child under it.
    /// </summary>
    private static bool SharesCarrier(IWorldElement? aimed, IWorldElement? seatElement)
    {
        if (aimed is null || seatElement?.Parent is not { } carrier)
            return false;

        return IsSelfOrDescendant(aimed, carrier) || IsSelfOrDescendant(carrier, aimed);
    }

    private static bool IsSelfOrDescendant(IWorldElement? candidate, IWorldElement ancestor)
    {
        for (var current = candidate; current is not null; current = current.Parent)
            if (ReferenceEquals(current, ancestor))
                return true;

        return false;
    }

    private static VehicleComponent? FindVehicle(SeatComponent seat)
        => seat.Owner?.Parent?.GetComponent<VehicleComponent>();
}
