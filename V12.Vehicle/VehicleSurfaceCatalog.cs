using System.Collections.Generic;
using V12.Core;
using V12.Core.Interfaces.Physics;
using V12.Vehicle.Presets;

namespace V12.Vehicle;

/// <summary>
/// Maps a ground physics body to the surface a wheel is riding on. Physics
/// raycasts report a body, and the body has no idea it is ice; a
/// <see cref="SurfaceZoneComponent"/> on the ground element registers it here.
///
/// The catalog is a registry service so every vehicle in every world shares one
/// lookup, and a scene without zones still resolves to the fallback asphalt.
/// </summary>
public sealed class VehicleSurfaceCatalog
{
    private readonly Dictionary<IPhysicsBody, SurfaceProfile> _surfaces =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>Used when neither the wheel nor the hit body declares a surface.</summary>
    public SurfaceProfile Default { get; set; } = SurfacePresets.Get("asphalt");

    public int Count => _surfaces.Count;

    public void Register(IPhysicsBody body, SurfaceProfile surface)
        => _surfaces[body] = surface;

    public bool Unregister(IPhysicsBody body) => _surfaces.Remove(body);

    public bool TryGet(IPhysicsBody? body, out SurfaceProfile surface)
    {
        if (body is not null && _surfaces.TryGetValue(body, out surface))
            return true;

        surface = Default;
        return false;
    }

    public void Clear() => _surfaces.Clear();

    /// <summary>Returns the shared catalog, creating one when a host forgot to register it.</summary>
    public static VehicleSurfaceCatalog For(GameRoot root)
    {
        var existing = root.Registry.Get<VehicleSurfaceCatalog>();
        if (existing is not null)
            return existing;

        var created = new VehicleSurfaceCatalog();
        // A same-named service from an older load is stale; replace it so every
        // zone and vehicle in this run shares one catalog.
        root.Registry.RegisterOrReplace(VehicleRegistration.CatalogServiceName, created);
        return created;
    }
}

/// <summary>
/// Tells vehicles what the element under them is made of. Put it on any ground
/// element that has a physics body (a track slab, an ice patch, a rubber mat).
/// </summary>
[V12.Components.ComponentEntry("PHYSICS", "Surface Zone", SortOrder = 12, Icon = "layers")]
public sealed class SurfaceZoneComponent : V12.Components.ComponentBase
{
    public override string Name => "Surface Zone";
    public override string Description => "Declares the tire surface of this ground element";

    /// <summary>A name from <see cref="SurfacePresets"/>: asphalt, ice, rubber, grass...</summary>
    public string SurfacePreset { get; set; } = "asphalt";

    private IPhysicsBody? _registered;
    private SurfaceProfile _registeredSurface;
    private VehicleSurfaceCatalog? _catalog;

    public SurfaceProfile Surface => SurfacePresets.Get(SurfacePreset);

    // A client's ground bodies are kinematic followers, but wheels on that
    // client still need the surface map. Register on every peer.
    public override V12.Core.Core.Interfaces.ComponentSimulationScope SimulationScope
        => V12.Core.Core.Interfaces.ComponentSimulationScope.Everywhere;

    public override void OnAttach(V12.Core.Core.Interfaces.IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _catalog = GameRoot.Instance is { } root ? VehicleSurfaceCatalog.For(root) : null;
    }

    public override void Update(float deltaTime)
    {
        _catalog ??= GameRoot.Instance is { } root ? VehicleSurfaceCatalog.For(root) : null;

        var body = Owner?.GetComponent<V12.Basic.Components.PhysicsBodyComponent>()?.Body;
        var surface = Surface;
        if (ReferenceEquals(body, _registered) && surface == _registeredSurface)
            return;

        if (_catalog is not null && _registered is not null)
            _catalog.Unregister(_registered);

        _registered = body;
        _registeredSurface = surface;
        if (_catalog is not null && body is not null)
            _catalog.Register(body, surface);
    }

    public override void OnDetach(V12.Core.Core.Interfaces.IWorldElement worldElement)
    {
        if (_catalog is not null && _registered is not null)
            _catalog.Unregister(_registered);
        _registered = null;
        _catalog = null;
        base.OnDetach(worldElement);
    }
}
