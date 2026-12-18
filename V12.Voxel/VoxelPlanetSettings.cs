using System;
using System.Numerics;
using MongoDB.Bson.Serialization.Attributes;

namespace V12.Voxel;

/// <summary>
/// Authoring settings for one <see cref="Components.VoxelPlanetComponent"/>.
/// Everything here is in planet-local metres. The defaults describe a small,
/// walkable moon: 56 m across, one-metre voxels, eight-cell chunks.
/// </summary>
public sealed class VoxelPlanetSettings
{
    /// <summary>Nominal surface radius in metres.</summary>
    public float Radius { get; set; } = 28f;

    /// <summary>Edge length of one density sample cell, in metres.</summary>
    public float VoxelSize { get; set; } = 1f;

    /// <summary>Cells per chunk edge. Chunk world size is VoxelSize * ChunkCells.</summary>
    public int ChunkCells { get; set; } = 8;

    /// <summary>Deterministic noise seed. Same seed, same planet.</summary>
    public int Seed { get; set; } = 1207;

    /// <summary>Peak radial displacement of the base surface, in metres.</summary>
    public float NoiseAmplitude { get; set; } = 2.9f;

    /// <summary>Base noise frequency in cycles per metre (larger = smaller landforms).</summary>
    public float NoiseFrequency { get; set; } = 0.075f;

    /// <summary>Value-noise octaves used for the base surface.</summary>
    public int NoiseOctaves { get; set; } = 2;

    /// <summary>
    /// Extra metres below the deepest possible surface that are part of the
    /// eagerly built crust band. Chunks outside this band are created lazily
    /// when a brush reaches them, so this only affects the initial build and the
    /// first dig.
    /// </summary>
    public float CrustThickness { get; set; } = 4f;

    /// <summary>
    /// Radius around the viewpoint kept at the finest voxel size, in metres.
    /// Beyond it each LOD ring doubles the sample spacing. This is the single
    /// knob that trades near detail against chunk count: the finest ring costs
    /// roughly <c>3*pi*(DetailDistance/ChunkSize)^2</c> chunks per ring.
    /// </summary>
    public float DetailDistance { get; set; } = 96f;

    /// <summary>
    /// How far terrain streams around the viewpoint, in metres. Beyond this the
    /// planet is drawn at its coarsest level so the silhouette stays whole.
    /// </summary>
    public float ViewDistance { get; set; } = 4000f;

    /// <summary>
    /// Extra distance a chunk must cross before an LOD ring flips, as a
    /// multiplier. Stops a camera hovering on a ring boundary from rebuilding
    /// the same chunks every frame.
    /// </summary>
    public float LodHysteresis { get; set; } = 1.25f;

    /// <summary>
    /// Hard cap on simultaneously loaded chunk elements. Selection stops
    /// subdividing once it is reached, so a pathological viewpoint degrades to a
    /// coarser planet instead of exhausting memory.
    /// </summary>
    public int MaxLoadedChunks { get; set; } = 6000;

    /// <summary>Depth bands and colours painted onto every vertex.</summary>
    public VoxelPalette Palette { get; set; } = VoxelPalette.Default;

    /// <summary>
    /// Optional baked surface (six cube-face height maps, see
    /// <see cref="PlanetSdf"/>). When set, the noise settings below are ignored:
    /// the field samples this instead, and <see cref="Radius"/> adopts its mean
    /// so LOD and raycast bounds follow the real shape. Not serialized; the
    /// component loads it from an asset path.
    /// </summary>
    [BsonIgnore]
    public IPlanetSurface? Surface { get; set; }

    /// <summary>World size of one chunk edge at level 0, in metres.</summary>
    public float ChunkSize => VoxelSize * ChunkCells;

    /// <summary>World size of one chunk edge at an LOD level.</summary>
    public float ChunkSizeFor(int level) => ChunkSize * (1 << Math.Clamp(level, 0, 30));

    /// <summary>
    /// Ratio between the finest ring radius and the level-1 chunk size (two
    /// level-0 chunks). A level-L node is subdivided while the viewpoint is
    /// inside <see cref="DetailDistance"/> * 2^(L-1) of it, so a level-0 leaf
    /// covers <see cref="DetailDistance"/>.
    /// </summary>
    public float LodRatio => MathF.Max(1f, DetailDistance / MathF.Max(0.001f, ChunkSize * 2f));

    /// <summary>Clamp values into a range the mesher and brush can trust.</summary>
    public void Validate()
    {
        // A baked surface defines the planet, so its mean radius replaces the
        // authored one. Everything scaled off Radius (LOD detail, root level,
        // focus fallback) then matches the maps instead of the noise defaults.
        if (Surface is { } surface)
            Radius = surface.MeanRadius;

        Radius = MathF.Max(2f, Radius);
        VoxelSize = Math.Clamp(VoxelSize, 0.1f, 8f);
        ChunkCells = Math.Clamp(ChunkCells, 4, 24);
        NoiseAmplitude = Math.Clamp(NoiseAmplitude, 0f, Radius * 0.4f);
        NoiseFrequency = MathF.Max(0.001f, NoiseFrequency);
        NoiseOctaves = Math.Clamp(NoiseOctaves, 1, 5);
        CrustThickness = Math.Clamp(CrustThickness, 0f, Radius);
        DetailDistance = MathF.Max(ChunkSize, DetailDistance);
        ViewDistance = MathF.Max(DetailDistance, ViewDistance);
        LodHysteresis = Math.Clamp(LodHysteresis, 1f, 2f);
        MaxLoadedChunks = Math.Clamp(MaxLoadedChunks, 64, 1_000_000);
    }

    /// <summary>
    /// How much relief the coarsest neighbouring level may fail to resolve, which
    /// is what the LOD skirt has to cover. Noise planets use
    /// <see cref="NoiseAmplitude"/>; a baked surface reports half its actual
    /// radius span, so imported relief gets skirts deep enough for it instead of
    /// the leftover noise value.
    /// </summary>
    public float ReliefAmplitude
        => Surface is { } surface
            ? MathF.Max(0f, (surface.MaxRadius - surface.MinRadius) * 0.5f)
            : NoiseAmplitude;

    /// <summary>Outer radius the base field can reach: baked peak, or radius plus noise.</summary>
    public float MaxRadius => Surface?.MaxRadius ?? Radius + NoiseAmplitude;

    /// <summary>Inner radius the eagerly built crust reaches.</summary>
    public float MinCrustRadius
        => MathF.Max(0f, (Surface?.MinRadius ?? Radius - NoiseAmplitude) - CrustThickness);

    public VoxelPlanetSettings Clone() => new()
    {
        Radius = Radius,
        VoxelSize = VoxelSize,
        ChunkCells = ChunkCells,
        Seed = Seed,
        NoiseAmplitude = NoiseAmplitude,
        NoiseFrequency = NoiseFrequency,
        NoiseOctaves = NoiseOctaves,
        CrustThickness = CrustThickness,
        DetailDistance = DetailDistance,
        ViewDistance = ViewDistance,
        LodHysteresis = LodHysteresis,
        MaxLoadedChunks = MaxLoadedChunks,
        Palette = Palette,
        Surface = Surface,
    };
}

/// <summary>One colour band, measured in metres below the nominal surface.</summary>
public readonly record struct VoxelLayer(float Depth, Vector3 Color);

/// <summary>
/// Depth-ordered strata used for per-vertex terrain colour. Digging exposes
/// lower bands automatically because colour is chosen from the vertex's depth,
/// which is what gives a hole its layered walls.
/// </summary>
public sealed class VoxelPalette
{
    private readonly VoxelLayer[] _layers;

    public VoxelPalette(params VoxelLayer[] layers)
    {
        if (layers is null || layers.Length == 0)
            throw new ArgumentException("A palette needs at least one layer.", nameof(layers));

        _layers = (VoxelLayer[])layers.Clone();
        Array.Sort(_layers, static (a, b) => a.Depth.CompareTo(b.Depth));
    }

    public IReadOnlyList<VoxelLayer> Layers => _layers;

    /// <summary>Colour at a depth below the nominal surface, in metres.</summary>
    public Vector3 ColorAt(float depth)
    {
        Vector3 color = _layers[0].Color;
        for (int i = 0; i < _layers.Length; i++)
        {
            if (_layers[i].Depth > depth)
                break;
            color = _layers[i].Color;
        }
        return color;
    }

    /// <summary>
    /// Moss, soil, ochre clay, grey rock, dark basalt. Deliberately desaturated
    /// and tonal, so the planet reads as one material rather than a paint set.
    /// </summary>
    public static VoxelPalette Default { get; } = new(
        new VoxelLayer(0f, new Vector3(0.110f, 0.170f, 0.075f)),
        new VoxelLayer(0.7f, new Vector3(0.170f, 0.110f, 0.065f)),
        new VoxelLayer(2.2f, new Vector3(0.300f, 0.150f, 0.070f)),
        new VoxelLayer(6.0f, new Vector3(0.140f, 0.130f, 0.125f)),
        new VoxelLayer(12.0f, new Vector3(0.065f, 0.070f, 0.080f)));
}
