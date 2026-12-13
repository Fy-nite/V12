using System.Numerics;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Vehicle;
using V12.Vehicle.Building;
using V12.WorldML;

namespace V12.Prefabs.Baking;

/// <summary>
/// Turns a code-built game object into a prefab document: a WorldML element
/// subtree the editor can save, list, drag and instance.
///
/// Baking is the bridge between a library builder and a pack. <c>SpawnVehicle</c>
/// computes ride height, wheel mounts and drive shares, so the prefab is written
/// with those values already resolved and can be edited like any authored scene.
/// </summary>
public static class PrefabBaker
{
    /// <summary>Bake one vehicle preset into a prefab document.</summary>
    public static string BakeVehicle(VehiclePreset preset, string templateName)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentException.ThrowIfNullOrWhiteSpace(templateName);

        var world = new World("PrefabBake");
        var car = world.SpawnVehicle(preset, Vector3.Zero);

        // VehicleComponent.OnAttach adds these two runtime companions. They are
        // re-added on load, so baking them would only pin implementation detail.
        RemoveIfPresent<VehicleAuthorityComponent>(car.Chassis);
        RemoveIfPresent<VehicleVisualComponent>(car.Chassis);

        // The builder spawns at ride height so the wheels touch y=0. A prefab is
        // placed by its bounds, so keep the root at the origin and let the child
        // mounts carry the ride height.
        car.Chassis.LocalTransform = new TRS(Vector3.Zero);

        // Template expansion strips uids anyway. A baked file has no business
        // pinning a chassis identity that would then be shared by every copy.
        ClearUids(car.Chassis);

        return WorldMLSerializer.Serialize(new[] { car.Chassis }, templateName);
    }

    /// <summary>Bake a vehicle and write it to <paramref name="path"/>, creating folders.</summary>
    public static void BakeVehicleToFile(VehiclePreset preset, string templateName, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string xml = BakeVehicle(preset, templateName);
        string full = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        File.WriteAllText(full, xml);
    }

    private static void RemoveIfPresent<T>(IWorldElement element) where T : class, IComponent
    {
        if (element.GetComponent<T>() is { } component)
            element.RemoveComponent(component);
    }

    private static void ClearUids(IWorldElement element)
    {
        element.Uid = Guid.Empty;
        foreach (var child in element.Children)
            ClearUids(child);
    }
}
