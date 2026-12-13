using System.Numerics;
using V12;
using V12.Basic;
using V12.Core;

namespace VoxelPlanet;

/// <summary>
/// Pins the voxel packages into the process before WorldML parses the scene.
/// The parser resolves component types by scanning assemblies that are already
/// loaded, and a referenced package loads lazily, so it pins the assemblies by
/// name and then touches the component types.
/// <para>
/// This has to happen in the static constructor, not <see cref="Initialize"/>:
/// the pak loader instantiates gamepaks while loading their DLLs, then parses
/// the pak's worlds, and only afterwards calls <c>Initialize</c>. Waiting for
/// <c>Initialize</c> is one step too late and the scene silently loses its
/// planet with "Unknown component type 'VoxelPlanetComponent'".
/// </para>
/// </summary>
public sealed class VoxelPlanetGamepack : IV12Gamepack
{
    static VoxelPlanetGamepack()
    {
        System.Reflection.Assembly.Load("V12.Voxel");
        System.Reflection.Assembly.Load("V12.Voxel.Physics");
        System.Reflection.Assembly.Load("V12.Gravity");
        System.Reflection.Assembly.Load("V12.Basic");
        System.Reflection.Assembly.Load("V12.Physics");

        _ = typeof(V12.Voxel.Components.VoxelPlanetComponent);
        _ = typeof(V12.Voxel.Components.VoxelChunkMesh);
        _ = typeof(V12.Voxel.Physics.VoxelColliderComponent);
        _ = typeof(V12.Gravity.Components.GravitySourceComponent);
        _ = typeof(V12.Basic.Components.PhysicsBodyComponent);
    }

    public string Name => "Voxel Planet";

    public void Initialize()
    {
        var root = GameRoot.Instance
            ?? throw new InvalidOperationException("No active GameRoot when VoxelPlanet initialized.");

        // Physics, the character body, the gravity field and the locomotion
        // systems. Other samples register these themselves; a gamepak does not
        // inherit them from the host.
        BasicRegistry.RegisterAll(root);

        // A spherical planet replaces uniform gravity with a point mass. The
        // backend default is world-down, which would drag the player off the
        // side of the sphere.
        if (root.PhysicsBackend is { } physics)
            physics.Gravity = Vector3.Zero;

        GameRoot.Log?.Information("[VoxelPlanet] Finite.V12.Voxel + physics loaded");
    }

    public void OnStart()
    {
        GameRoot.Log?.Information("[VoxelPlanet] Started");
    }
}
