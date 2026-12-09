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

        // Sealed: no change after a tick.
        compartment.Update(1f);
        Assert.InRange(compartment.PressureKPa, 49f, 51f);

        // Open the door and it equalises toward the outside pressure.
        compartment.OpenLeak(2f);
        compartment.Update(1f);
        Assert.True(compartment.PressureKPa > 51f);

        compartment.Seal();
        float held = compartment.PressureKPa;
        compartment.Update(1f);
        Assert.Equal(held, compartment.PressureKPa, 3);
    }
}
