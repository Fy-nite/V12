using System.Numerics;

namespace V12.Voxel;

/// <summary>
/// The radial surface of a voxel planet: how far the ground sits from the centre
/// along a direction. The procedural noise field and a baked cube-face map are
/// both just implementations, so everything downstream (density, gradient,
/// brushes, LOD bounds, raycast) stays the same code.
///
/// Implementations are read from mesher threads, so they must be immutable once
/// constructed.
/// </summary>
public interface IPlanetSurface
{
    /// <summary>Surface radius in planet-local metres along a unit direction.</summary>
    float SampleRadius(Vector3 unitDirection);

    /// <summary>
    /// Surface radius for a lattice whose spacing is <paramref name="sampleSpacing"/>
    /// metres. A baked source uses it to pick a coarse mip level, so a distant
    /// LOD reads as a smoothed version of the surface instead of aliasing into
    /// spikes. The default ignores it, which is what procedural noise does today.
    /// </summary>
    float SampleRadius(Vector3 unitDirection, float sampleSpacing)
        => SampleRadius(unitDirection);

    /// <summary>Lowest surface radius anywhere on the planet, in metres.</summary>
    float MinRadius { get; }

    /// <summary>Highest surface radius anywhere on the planet, in metres.</summary>
    float MaxRadius { get; }

    /// <summary>Representative radius: the nominal surface, in metres.</summary>
    float MeanRadius { get; }
}
