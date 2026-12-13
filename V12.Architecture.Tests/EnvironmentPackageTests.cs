using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Atmosphere;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Covers the V12.Atmosphere package: the altitude curve, how oxygen partial
/// pressure decides breathability, and the service precedence of compartments
/// over volumes over the planet profile.
/// </summary>
public sealed class EnvironmentPackageTests
{
    [Fact]
    public void Profile_SeaLevelPressure_IsOneAtmosphere()
    {
        var sample = EnvironmentProfile.Earth.SampleAtAltitude(0);

        Assert.Equal(FluidType.Air, sample.Fluid);
        Assert.InRange(sample.PressureKPa, 101f, 102f);
        Assert.InRange(sample.OxygenFraction, 0.2f, 0.22f);
        Assert.True(sample.IsBreathable());
    }

    [Fact]
    public void Profile_PressureFallsWithAltitude_AndOxygenWithIt()
    {
        var sea = EnvironmentProfile.Earth.SampleAtAltitude(0);
        var high = EnvironmentProfile.Earth.SampleAtAltitude(8500); // one scale height

        // e^-1 of sea level pressure.
        Assert.InRange(high.PressureKPa, sea.PressureKPa * 0.34f, sea.PressureKPa * 0.40f);
        Assert.True(high.OxygenPartialPressureKPa < sea.OxygenPartialPressureKPa);
        Assert.False(high.IsBreathable());
    }

    [Fact]
    public void Profile_IsVacuumAboveTheAtmosphere()
    {
        var sample = EnvironmentProfile.Earth.SampleAtAltitude(200_000);

        Assert.True(sample.IsVacuum);
        Assert.Equal(0f, sample.SoundSpeed);
    }

    [Fact]
    public void Profile_VacuumTemperature_EasesFromTheTropopause()
    {
        // Earth crosses 0.1 kPa near 58.8 km, where the lapse curve is already
        // clamped at -90 C. The first vacuum sample must stay near that value,
        // not snap to the -270 C deep-space baseline.
        var edge = EnvironmentProfile.Earth.SampleAtAltitude(59_000);
        var deep = EnvironmentProfile.Earth.SampleAtAltitude(200_000);

        Assert.True(edge.IsVacuum);
        Assert.InRange(edge.TemperatureC, -100f, -80f);
        Assert.InRange(deep.TemperatureC, -271f, -269f);
    }

    [Fact]
    public void Breathability_NeedsPartialPressure_NotJustFraction()
    {
        // 21% oxygen at a third of an atmosphere is thin air, not sea level.
        var thin = new EnvironmentSample(FluidType.Air, 33f, 0.21f, 10f, 0.4f, Vector3.Zero);

        Assert.True(thin.OxygenFraction > 0.2f);
        Assert.False(thin.IsBreathable());
    }

    [Fact]
    public void Sample_WithoutAnyAuthoredWorld_IsSeaLevelAir()
    {
        var root = new GameRoot();
        var service = EnvironmentService.Ensure(root);

        var sample = service.Sample(new Vector3(0, 1, 0));

        Assert.Equal(FluidType.Air, sample.Fluid);
        Assert.InRange(sample.PressureKPa, 101f, 102f);
    }

    [Fact]
    public void Volume_OverridesTheProfile_AndBlendsAtTheEdge()
    {
        var root = new GameRoot();
        var world = new World("EnvironmentVolume");
        root.WorldManager.OpenWorld(world, focus: true);

        var water = new Element("Pool");
        water.LocalTransform = new V12.Core.Interfaces.Renderer.TRS(Vector3.Zero);
        var volume = new EnvironmentVolumeComponent
        {
            Shape = EnvironmentVolumeShape.Box,
            Width = 10f, Height = 4f, Depth = 10f,
            BlendDistance = 1f,
            Fluid = FluidType.Water,
            Density = 1000f,
            PressureKPa = 130f,
            TemperatureC = 12f,
        };
        water.AddComponent(volume);
        world.AddElement(water);

        var service = EnvironmentService.Ensure(root);

        var inside = service.Sample(new Vector3(0f, 0f, 0f));
        Assert.Equal(FluidType.Water, inside.Fluid);
        Assert.InRange(inside.Density, 990f, 1010f);

        // Outside the box entirely: back to air.
        var outside = service.Sample(new Vector3(20f, 0f, 0f));
        Assert.Equal(FluidType.Air, outside.Fluid);

        // Just inside the surface: blended between air and water.
        var edge = service.Sample(new Vector3(4.6f, 0f, 0f));
        Assert.True(edge.Density > 1f && edge.Density < 1000f);
    }

    [Fact]
    public void Compartment_OverridesEverything_AndLeaksTowardOutside()
    {
        var root = new GameRoot();
        var world = new World("EnvironmentCompartment");
        root.WorldManager.OpenWorld(world, focus: true);

        var cabin = new Element("Cabin");
        cabin.LocalTransform = new V12.Core.Interfaces.Renderer.TRS(Vector3.Zero);
        var compartment = new SealedCompartmentComponent
        {
            Radius = 3f,
            PressureKPa = 50f,
            OxygenFraction = 0.4f,
            TemperatureC = 20f,
            LeakRate = 0f,
        };
        cabin.AddComponent(compartment);
        world.AddElement(cabin);

        var service = EnvironmentService.Ensure(root);

        var inside = service.Sample(new Vector3(0f, 0f, 0f));
        Assert.InRange(inside.PressureKPa, 49f, 51f);
        Assert.InRange(inside.OxygenFraction, 0.39f, 0.41f);

        // Sealed: pressure and temperature both hold. A sealed cabin is
        // insulated by default, so it does not freeze on its own.
        compartment.Update(1f);
        Assert.InRange(compartment.PressureKPa, 49f, 51f);
        Assert.InRange(compartment.TemperatureC, 19.99f, 20.01f);

        // Open the door and it equalises toward the outside pressure.
        compartment.OpenLeak(2f);
        compartment.Update(1f);
        Assert.True(compartment.PressureKPa > 51f);

        compartment.Seal();
        float held = compartment.PressureKPa;
        float heldTemperature = compartment.TemperatureC;
        compartment.Update(1f);
        Assert.Equal(held, compartment.PressureKPa, 3);
        Assert.Equal(heldTemperature, compartment.TemperatureC, 3);
    }

    [Fact]
    public void RemoteWorld_IsStillSampled()
    {
        // A client renders a remote world (Simulated = false). The environment
        // service must include it, not just the local/persistent world.
        var root = new GameRoot();
        var world = new World("RemoteEnvironment");
        var pool = new Element("Pool");
        pool.LocalTransform = new V12.Core.Interfaces.Renderer.TRS(Vector3.Zero);

        var volume = new EnvironmentVolumeComponent
        {
            Shape = EnvironmentVolumeShape.Box,
            Width = 10f,
            Height = 4f,
            Depth = 10f,
            BlendDistance = 0f,
            Fluid = FluidType.Water,
            Density = 1000f,
            Priority = 10,
        };
        pool.AddComponent(volume);
        world.AddElement(pool);

        root.WorldManager.OpenWorld(
            world,
            focus: true,
            authority: WorldAuthority.Remote,
            hiddenPolicy: HiddenWorldPolicy.NetworkOnly);

        var service = EnvironmentService.Ensure(root);
        var sample = service.Sample(Vector3.Zero);

        Assert.Equal(FluidType.Water, sample.Fluid);
        Assert.InRange(sample.Density, 990f, 1010f);
    }

    [Fact]
    public void Probe_RunsOnEveryPeer()
    {
        // The HUD probe must sample on a client even though the player body is
        // host-simulated.
        Assert.Equal(
            ComponentSimulationScope.Everywhere,
            new EnvironmentProbeComponent().SimulationScope);
    }

    [Fact]
    public void Compartment_VolumeScalesTheLeakRate()
    {
        var root = new GameRoot();
        var world = new World("VolumeRate");
        root.WorldManager.OpenWorld(world, focus: true);

        var smallElement = new Element("SmallCabin");
        smallElement.LocalTransform = new V12.Core.Interfaces.Renderer.TRS(Vector3.Zero);
        var small = new SealedCompartmentComponent
        {
            Radius = 3f,
            VolumeM3 = 30f,
            PressureKPa = 50f,
            LeakRate = 0f,
        };
        smallElement.AddComponent(small);
        world.AddElement(smallElement);

        var bigElement = new Element("BigCabin");
        bigElement.LocalTransform = new V12.Core.Interfaces.Renderer.TRS(new Vector3(100f, 0f, 0f));
        var big = new SealedCompartmentComponent
        {
            Radius = 3f,
            VolumeM3 = 300f,
            PressureKPa = 50f,
            LeakRate = 0f,
        };
        bigElement.AddComponent(big);
        world.AddElement(bigElement);

        EnvironmentService.Ensure(root);

        small.OpenLeak(0.1f, temperatureRate: 0f);
        big.OpenLeak(0.1f, temperatureRate: 0f);
        small.Update(1f);
        big.Update(1f);

        Assert.True(small.PressureKPa > big.PressureKPa,
            "the 30 m3 cabin should drain faster than the 300 m3 cabin");
    }

    [Fact]
    public void Compartment_LeaksTowardTheWaterItSitsIn()
    {
        var root = new GameRoot();
        var world = new World("Submerged");
        root.WorldManager.OpenWorld(world, focus: true);

        var poolElement = new Element("Pool");
        poolElement.LocalTransform = new V12.Core.Interfaces.Renderer.TRS(Vector3.Zero);
        var pool = new EnvironmentVolumeComponent
        {
            Shape = EnvironmentVolumeShape.Box,
            Width = 20f,
            Height = 20f,
            Depth = 20f,
            BlendDistance = 0f,
            Fluid = FluidType.Water,
            PressureKPa = 300f,
            Density = 1000f,
            Priority = 10,
        };
        poolElement.AddComponent(pool);
        world.AddElement(poolElement);

        var subElement = new Element("Submarine");
        subElement.LocalTransform = new V12.Core.Interfaces.Renderer.TRS(Vector3.Zero);
        var compartment = new SealedCompartmentComponent
        {
            Radius = 3f,
            PressureKPa = 101f,
            Priority = 100,
        };
        subElement.AddComponent(compartment);
        world.AddElement(subElement);

        var service = EnvironmentService.Ensure(root);

        var around = service.SampleExcept(Vector3.Zero, compartment);
        Assert.Equal(FluidType.Water, around.Fluid);
        Assert.InRange(around.PressureKPa, 299f, 301f);

        compartment.OpenLeak(2f, temperatureRate: 0f);
        compartment.Update(1f);

        // Equalises toward the water pressure, not the planet's air.
        Assert.True(compartment.PressureKPa > 250f);
    }

    [Fact]
    public void WorldML_QuickStart_ParsesTheAtmosphereComponents()
    {
        const string xml = """
            <World name="EnvironmentDemo">
              <Element name="Root">
                <Component type="EnvironmentProfileComponent" Radius="2400000" />
                <Component type="EnvironmentVolumeComponent" Shape="Box"
                           Width="8" Height="3" Depth="8" BlendDistance="0.4"
                           Fluid="Water" Density="1000" PressureKPa="120" TemperatureC="18" />
                <Component type="SealedCompartmentComponent" Radius="3" VolumeM3="30" LeakRate="0" />
                <Component type="EnvironmentProbeComponent" LogEverySeconds="2" />
              </Element>
            </World>
            """;

        var world = new V12.WorldML.WorldMLParser().Parse(xml);
        var element = world.FindChildByName("Root");
        Assert.NotNull(element);

        var profile = element!.GetComponent<EnvironmentProfileComponent>();
        Assert.NotNull(profile);
        Assert.Equal(2_400_000f, profile!.Radius);

        var volume = element.GetComponent<EnvironmentVolumeComponent>();
        Assert.NotNull(volume);
        Assert.Equal(EnvironmentVolumeShape.Box, volume!.Shape);
        Assert.Equal(FluidType.Water, volume.Fluid);
        Assert.Equal(120f, volume.PressureKPa);
        Assert.Equal(0.4f, volume.BlendDistance);

        var compartment = element.GetComponent<SealedCompartmentComponent>();
        Assert.NotNull(compartment);
        Assert.Equal(30f, compartment!.VolumeM3);

        var probe = element.GetComponent<EnvironmentProbeComponent>();
        Assert.NotNull(probe);
        Assert.Equal(2f, probe!.LogEverySeconds);
    }

    [Fact]
    public void VolumeEdge_BlendsIntoTheLowerVolume()
    {
        var root = new GameRoot();
        var world = new World("LayeredVolumes");
        root.WorldManager.OpenWorld(world, focus: true);

        var roomElement = new Element("Room");
        roomElement.LocalTransform = new V12.Core.Interfaces.Renderer.TRS(Vector3.Zero);
        var room = new EnvironmentVolumeComponent
        {
            Shape = EnvironmentVolumeShape.Box,
            Width = 20f,
            Height = 10f,
            Depth = 20f,
            BlendDistance = 0f,
            Fluid = FluidType.Air,
            PressureKPa = 50f,
            Density = 1.225f,
            Priority = 5,
        };
        roomElement.AddComponent(room);
        world.AddElement(roomElement);

        var poolElement = new Element("Pool");
        poolElement.LocalTransform = new V12.Core.Interfaces.Renderer.TRS(Vector3.Zero);
        var pool = new EnvironmentVolumeComponent
        {
            Shape = EnvironmentVolumeShape.Box,
            Width = 10f,
            Height = 4f,
            Depth = 10f,
            BlendDistance = 1f,
            Fluid = FluidType.Water,
            PressureKPa = 150f,
            Density = 1000f,
            Priority = 10,
        };
        poolElement.AddComponent(pool);
        world.AddElement(poolElement);

        var service = EnvironmentService.Ensure(root);
        var edge = service.Sample(new Vector3(4.6f, 0f, 0f));

        // The pool is 0.4 weight at this point. It must blend into the room
        // (50 kPa) rather than the bare planet/default air (101.325 kPa).
        Assert.InRange(edge.PressureKPa, 89f, 91f);
        Assert.InRange(edge.Density, 400f, 401f);
    }
}
