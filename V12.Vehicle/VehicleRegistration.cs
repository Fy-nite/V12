using V12.Core;

namespace V12.Vehicle;

/// <summary>
/// Registers the shared vehicle services. A host calls this once, next to
/// <c>BasicRegistry.RegisterAll</c>. Vehicles and surface zones still work
/// without it (they create the catalog lazily), but registering keeps one
/// catalog for every world and makes the service discoverable from tools.
/// </summary>
public static class VehicleRegistration
{
    public const string CatalogServiceName = "VehicleSurfaceCatalog";

    public static void RegisterAll(GameRoot root)
    {
        if (root.Registry.Get<VehicleSurfaceCatalog>() is null)
            root.Registry.Register(CatalogServiceName, new VehicleSurfaceCatalog());
    }
}
