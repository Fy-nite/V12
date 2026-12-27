using System.Collections.Generic;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace V12.Physics;

/// <summary>
/// Shared collision flags for the narrow-phase callback. Bepu copies the
/// callback struct into the simulation, so mutable per-body flags live here.
/// Trigger handles and collision masks are written on the game thread between
/// steps and only read by worker threads during a step.
/// </summary>
internal sealed class CollisionContext
{
    /// <summary>Mask for a collider that interacts with everything.</summary>
    public const uint Unrestricted = ~0u;

    private readonly HashSet<BodyHandle> _triggerBodies = new();
    private readonly HashSet<StaticHandle> _triggerStatics = new();
    private readonly Dictionary<BodyHandle, uint> _bodyMasks = new();
    private readonly Dictionary<StaticHandle, uint> _staticMasks = new();

    /// <summary>0 means unrestricted, matching <c>PhysicsBodyDesc.CollisionMask</c>.</summary>
    public static uint Normalize(uint mask) => mask == 0u ? Unrestricted : mask;

    public bool IsTrigger(CollidableReference collidable)
        => collidable.Mobility == CollidableMobility.Static
            ? _triggerStatics.Contains(collidable.StaticHandle)
            : _triggerBodies.Contains(collidable.BodyHandle);

    public void SetBody(BodyHandle handle, bool isTrigger)
    {
        if (isTrigger)
            _triggerBodies.Add(handle);
        else
            _triggerBodies.Remove(handle);
    }

    public void SetStatic(StaticHandle handle, bool isTrigger)
    {
        if (isTrigger)
            _triggerStatics.Add(handle);
        else
            _triggerStatics.Remove(handle);
    }

    public void SetBodyMask(BodyHandle handle, uint mask) => _bodyMasks[handle] = Normalize(mask);
    public void SetStaticMask(StaticHandle handle, uint mask) => _staticMasks[handle] = Normalize(mask);

    public uint BodyMask(BodyHandle handle)
        => _bodyMasks.TryGetValue(handle, out uint mask) ? mask : Unrestricted;

    public uint StaticMask(StaticHandle handle)
        => _staticMasks.TryGetValue(handle, out uint mask) ? mask : Unrestricted;

    /// <summary>Effective collision mask of a collidable reference.</summary>
    public uint MaskOf(CollidableReference collidable)
        => collidable.Mobility == CollidableMobility.Static
            ? StaticMask(collidable.StaticHandle)
            : BodyMask(collidable.BodyHandle);

    /// <summary>True when two colliders' masks overlap and their contact response is allowed.</summary>
    public bool CanInteract(CollidableReference a, CollidableReference b)
        => (MaskOf(a) & MaskOf(b)) != 0u;

    /// <summary>True when a collider's mask overlaps a query mask (a ray, a probe).</summary>
    public bool InteractsWith(CollidableReference collidable, uint queryMask)
        => (MaskOf(collidable) & Normalize(queryMask)) != 0u;

    public void RemoveBody(BodyHandle handle)
    {
        _triggerBodies.Remove(handle);
        _bodyMasks.Remove(handle);
    }

    public void RemoveStatic(StaticHandle handle)
    {
        _triggerStatics.Remove(handle);
        _staticMasks.Remove(handle);
    }

    public void Clear()
    {
        _triggerBodies.Clear();
        _triggerStatics.Clear();
        _bodyMasks.Clear();
        _staticMasks.Clear();
    }
}
