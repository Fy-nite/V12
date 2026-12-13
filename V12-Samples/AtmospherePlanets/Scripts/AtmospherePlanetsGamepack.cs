using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using V12;
using V12.Core;

namespace AtmospherePlanets;

/// <summary>
/// NovaV2 gamepak entry point.
///
/// The static constructor pins the optional Atmosphere module before WorldML
/// parses the scene. The parser resolves component types by scanning loaded
/// assemblies, and a package reference loads lazily, so without this the
/// EnvironmentProfile/Probe components would be silently dropped.
/// </summary>
public sealed class AtmospherePlanetsGamepack : IV12Gamepack
{
    static AtmospherePlanetsGamepack()
    {
        Pin("V12.Basic");
        Pin("V12.Atmosphere");

        _ = typeof(V12.Basic.Components.PlayerComponent);
        _ = typeof(V12.Atmosphere.EnvironmentService);
        _ = typeof(V12.Atmosphere.EnvironmentProfileComponent);
        _ = typeof(V12.Atmosphere.EnvironmentProbeComponent);
        _ = typeof(V12.Atmosphere.EnvironmentVolumeComponent);
    }

    /// <summary>
    /// Load a dependent assembly into the same load context as this gamepak.
    /// In `--game` mode the sample's optional package sits in its own bin
    /// folder, not the renderer output, so a bare Assembly.Load(name) misses it.
    /// </summary>
    private static void Pin(string assemblyName)
    {
        Assembly self = typeof(AtmospherePlanetsGamepack).Assembly;
        AssemblyLoadContext? context = AssemblyLoadContext.GetLoadContext(self);

        try
        {
            context?.LoadFromAssemblyName(new AssemblyName(assemblyName));
            if (context != null) return;
        }
        catch
        {
            // Fall through to the gamepak's own output folder.
        }

        string? directory = Path.GetDirectoryName(self.Location);
        string candidate = Path.Combine(directory ?? "", assemblyName + ".dll");
        if (File.Exists(candidate))
        {
            if (context != null)
                context.LoadFromAssemblyPath(candidate);
            else
                Assembly.LoadFrom(candidate);
            return;
        }

        Assembly.Load(assemblyName);
    }

    public string Name => "Atmosphere Planets";

    public void Initialize()
    {
        GameRoot root = GameRoot.Instance
            ?? throw new InvalidOperationException(
                "No active GameRoot when AtmospherePlanets initialized.");

        // The fly camera is not a physics character. Keeping the backend at
        // zero avoids a stray -9.81 under a scene that does not opt into gravity.
        root.PhysicsBackend?.Gravity = System.Numerics.Vector3.Zero;
    }

    public void OnStart()
    {
        GameRoot.Log?.Information("[AtmospherePlanets] Two worlds, one atmosphere query.");
    }
}
