using System;
using System.IO;
using System.Numerics;
using AtmospherePlanets;
using V12.Atmosphere;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.WorldML;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Guards the AtmospherePlanets sample scene: both bodies must resolve their
/// profile components, the player must get the fly controller/camera, and the
/// homeworld's start point must sample as breathable air.
/// </summary>
public sealed class AtmospherePlanetsSampleTests
{
    [Fact]
    public void Scene_ParsesTwoPlanetsAndSamplesTheHomeAtmosphere()
    {
        var root = new GameRoot();
        string path = Path.Combine(
            RepoRoot(), "V12-Samples", "AtmospherePlanets", "Scenes", "Main.worldml");
        var contents = new WorldMLParser().ParseFile(path);
        var world = new World("AtmospherePlanetsDemo");
        world.AddElement(contents);
        root.WorldManager.OpenWorld(world, focus: true);

        var terra = contents.FindChildByName("Terra");
        Assert.NotNull(terra);
        var terraProfile = terra!.GetComponent<EnvironmentProfileComponent>();
        Assert.NotNull(terraProfile);
        Assert.Equal(1_909_859f, terraProfile!.Radius);
        var terraMesh = terra.GetComponent<PlanetSphereMesh>();
        Assert.NotNull(terraMesh);
        Assert.Equal(PlanetSurfaceStyle.Earth, terraMesh!.Style);
        Assert.False(terraMesh.UseVertexColors);
        var terraMaterial = terra.GetComponent<MaterialComponent>();
        Assert.NotNull(terraMaterial);
        Assert.Equal("v12://Assets/2k_earth_daymap.jpg", terraMaterial!.AlbedoTexture);

        var cinder = contents.FindChildByName("Cinder");
        Assert.NotNull(cinder);
        var cinderProfile = cinder!.GetComponent<EnvironmentProfileComponent>();
        Assert.NotNull(cinderProfile);
        Assert.Equal(600_000f, cinderProfile!.Radius);
        Assert.True(cinderProfile.SeaLevelPressureKPa < 1f);
        Assert.Equal(PlanetSurfaceStyle.Mars, cinder.GetComponent<PlanetSphereMesh>()!.Style);
        Assert.False(cinder.GetComponent<PlanetSphereMesh>()!.UseVertexColors);
        Assert.Equal(
            "v12://Assets/2k_mars.jpg",
            cinder.GetComponent<MaterialComponent>()!.AlbedoTexture);

        var player = contents.FindChildByName("Player");
        Assert.NotNull(player);
        Assert.NotNull(player!.GetComponent<PlayerComponent>());
        Assert.NotNull(player.GetComponent<EnvironmentProbeComponent>());
        Assert.NotNull(player.GetComponent<AtmosphereFlyController>());
        var cameraElement = player.FindChildByName("PlayerCamera3D");
        Assert.NotNull(cameraElement);

        // Godot builds the projection in float32. A far/near ratio at or above
        // roughly 2^24 makes far-near round back to far, the far plane's normal
        // collapses to zero and the light culler logs create_frustum_points
        // errors every frame. Keep the sample at or below 2^23.
        var camera = cameraElement!.GetComponent<CameraComponent>();
        Assert.NotNull(camera);
        float clipRatio = camera!.FarClip / camera.NearClip;
        Assert.True(
            clipRatio <= 8_388_608f,
            $"Camera far/near ratio {clipRatio:0} is outside Godot's float32 projection range.");

        // The controller configures the stock player for flight at attach.
        Assert.True(player.GetComponent<PlayerComponent>()!.IsFlying);

        var environment = contents.FindChildByName("Environment")
            ?.GetComponent<EnvironmentComponent>();
        Assert.NotNull(environment);
        Assert.False(environment!.VolumetricFogEnabled);

        var service = EnvironmentService.Ensure(root);
        var sample = service.Sample(new Vector3(0f, 0f, 1_911_859f));

        Assert.Equal(FluidType.Air, sample.Fluid);
        Assert.True(sample.IsBreathable());
        Assert.InRange(sample.PressureKPa, 75f, 85f);
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null &&
               !File.Exists(Path.Combine(directory.FullName, "V12-Monorepo.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not find the V12-Monorepo root.");
    }
}
