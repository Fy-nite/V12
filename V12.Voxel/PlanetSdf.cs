using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using V12.Core.Interfaces;

namespace V12.Voxel;

/// <summary>
/// A surface baked as six cube-face height maps (the <c>face0.r32</c> ..
/// <c>face5.r32</c> files written by <c>bake_planet.py</c>): 32-bit little-endian
/// floats, one per texel, interpreted as a radius along the texel's direction.
///
/// This replaces the procedural noise in <see cref="VoxelField"/> when a planet
/// authors one, so a voxel planet can wear a sculpted or photogrammetry-derived
/// shape instead of something generated. Negative density is still "solid", so
/// <see cref="Sample"/> is the usual signed distance: negative inside, positive
/// outside.
///
/// The maps are baked in Blender's Z-up axes; <see cref="Sample"/> and
/// <see cref="SampleRadius"/> take the engine's Y-up direction and convert. A
/// mip chain is built at load so a coarse LOD samples an averaged level rather
/// than aliasing the 1024^2 face into noise.
///
/// Instances are immutable after construction and safe to sample from several
/// mesher threads at once.
/// </summary>
public sealed class PlanetSdf : IPlanetSurface
{
    // Same table as the Python script (Blender axes, Z-up).
    private static readonly (Vector3 N, Vector3 U, Vector3 V)[] Faces =
    {
        (new( 1, 0, 0), new( 0, 1, 0), new(0, 0, 1)),
        (new(-1, 0, 0), new( 0,-1, 0), new(0, 0, 1)),
        (new( 0, 1, 0), new(-1, 0, 0), new(0, 0, 1)),
        (new( 0,-1, 0), new( 1, 0, 0), new(0, 0, 1)),
        (new( 0, 0, 1), new( 1, 0, 0), new(0, 1, 0)),
        (new( 0, 0,-1), new( 1, 0, 0), new(0,-1, 0)),
    };

    /// <summary>Face maps per mip level: <c>_levels[level][face]</c>.</summary>
    private readonly float[][][] _levels;

    /// <summary>Texels per edge at each mip level.</summary>
    private readonly int[] _sizes;

    private readonly float _scale;

    /// <summary>Raw (map-unit) bounds, kept so a rescale does not re-read data.</summary>
    private readonly float _rawMin;
    private readonly float _rawMax;
    private readonly float _rawMean;

    private PlanetSdf(float[][][] levels, int[] sizes, float scale,
        float rawMin, float rawMax, float rawMean)
    {
        _levels = levels;
        _sizes = sizes;
        _scale = scale;
        _rawMin = rawMin;
        _rawMax = rawMax;
        _rawMean = rawMean;
    }

    /// <summary>Texels per face edge at full resolution.</summary>
    public int Size => _sizes[0];

    /// <summary>Mip levels built from <see cref="Size"/>.</summary>
    public int LevelCount => _levels.Length;

    /// <summary>World units per map unit (1 = same size as the GLB, 1000 = metres).</summary>
    public float Scale => _scale;

    public float MinRadius => _rawMin * _scale;
    public float MaxRadius => _rawMax * _scale;
    public float MeanRadius => _rawMean * _scale;

    /// <summary>
    /// The same maps at a different metres-per-map-unit. Shares the loaded
    /// levels, so matching a planet's authored radius costs nothing.
    /// </summary>
    public PlanetSdf WithScale(float scale)
    {
        if (scale <= 0f || !float.IsFinite(scale))
            throw new ArgumentOutOfRangeException(nameof(scale), scale,
                "The map scale must be positive and finite.");

        return new PlanetSdf(_levels, _sizes, scale, _rawMin, _rawMax, _rawMean);
    }

    // ── Loading ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Builds a sampler from the six face files' bytes, in face order.
    /// <paramref name="scale"/> converts map units to planet-local metres.
    /// </summary>
    public static PlanetSdf FromBytes(byte[][] faceFiles, float scale = 1f)
    {
        ArgumentNullException.ThrowIfNull(faceFiles);
        if (faceFiles.Length != 6)
            throw new ArgumentException(
                $"A cube-face surface needs 6 maps, got {faceFiles.Length}.", nameof(faceFiles));

        int count = -1;
        for (int i = 0; i < 6; i++)
        {
            var bytes = faceFiles[i];
            if (bytes is null || bytes.Length == 0)
                throw new ArgumentException($"Face {i} is empty.", nameof(faceFiles));
            if (bytes.Length % sizeof(float) != 0)
                throw new ArgumentException(
                    $"Face {i} is {bytes.Length} bytes, not a whole number of float32 texels.",
                    nameof(faceFiles));
            if (count < 0) count = bytes.Length / sizeof(float);
            else if (bytes.Length / sizeof(float) != count)
                throw new ArgumentException(
                    $"Face {i} has {bytes.Length / sizeof(float)} texels but face 0 has {count}; " +
                    "all six faces must share a size.", nameof(faceFiles));
        }

        int size = (int)MathF.Round(MathF.Sqrt(count));
        if (size <= 0 || size * size != count)
            throw new ArgumentException(
                $"A face has {count} texels, which is not a square map " +
                $"({size}x{size} would need {size * size}).", nameof(faceFiles));

        var levels = new float[Log2(size) + 1][][];
        var sizes = new int[levels.Length];

        levels[0] = new float[6][];
        for (int i = 0; i < 6; i++)
            levels[0][i] = MemoryMarshal.Cast<byte, float>(faceFiles[i].AsSpan()).ToArray();
        sizes[0] = size;

        for (int level = 1; level < levels.Length; level++)
        {
            int previous = sizes[level - 1];
            int next = Math.Max(1, previous / 2);
            levels[level] = new float[6][];
            for (int i = 0; i < 6; i++)
                levels[level][i] = Downsample(levels[level - 1][i], previous, next);
            sizes[level] = next;
        }

        // Bounds come from the real texels, so the crust band and the LOD root
        // cover what the map actually sculpted instead of the authored radius.
        float min = float.MaxValue;
        float max = float.MinValue;
        double sum = 0;
        for (int i = 0; i < 6; i++)
        {
            foreach (float value in levels[0][i])
            {
                if (value < min) min = value;
                if (value > max) max = value;
                sum += value;
            }
        }

        double mean = sum / (count * 6);
        return new PlanetSdf(levels, sizes, scale, min, max, (float)mean);
    }

    /// <summary>
    /// Loads the six faces through an asset resolver.
    ///
    /// <paramref name="pathOrPattern"/> is either a pattern containing
    /// <c>{0}</c> (for example <c>v12://Assets/planet_faces/face{0}.r32</c>) or a
    /// folder, in which case <c>face0.r32</c> .. <c>face5.r32</c> are read from it.
    /// </summary>
    public static PlanetSdf Load(IAssetResolver resolver, string pathOrPattern, float scale = 1f)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        if (string.IsNullOrWhiteSpace(pathOrPattern))
            throw new ArgumentException("A face-map path or folder is required.", nameof(pathOrPattern));

        var files = new byte[6][];
        for (int i = 0; i < 6; i++)
            files[i] = ReadAllBytes(resolver, FacePath(pathOrPattern, i));

        return FromBytes(files, scale);
    }

    /// <summary>
    /// Non-throwing <see cref="Load"/>. A missing or malformed map set reports
    /// why in <paramref name="error"/> so a scene can fall back to the procedural
    /// planet instead of losing its ground.
    /// </summary>
    public static bool TryLoad(IAssetResolver? resolver, string pathOrPattern, float scale,
        out PlanetSdf? surface, out string? error)
    {
        surface = null;
        error = null;

        if (resolver is null)
        {
            error = "no asset resolver is registered (looked for 'AssetResolver' on the game root)";
            return false;
        }

        try
        {
            surface = Load(resolver, pathOrPattern, scale);
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
    }

    private static string FacePath(string pathOrPattern, int face)
        => pathOrPattern.Contains("{0}", StringComparison.Ordinal)
            ? string.Format(pathOrPattern, face)
            : $"{pathOrPattern.TrimEnd('/', '\\')}/face{face}.r32";

    private static byte[] ReadAllBytes(IAssetResolver resolver, string uri)
    {
        using var stream = resolver.Open(uri)
            ?? throw new FileNotFoundException($"Asset '{uri}' could not be opened.", uri);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    // ── Sampling ────────────────────────────────────────────────────────────

    /// <summary>
    /// Signed distance at <paramref name="p"/>, relative to the planet centre in
    /// Y-up planet-local metres. Negative is solid, positive is air.
    /// </summary>
    public float Sample(Vector3 p)
    {
        float r = p.Length();
        if (r < 1e-6f) return -(float)MeanRadius;
        return r - Height(p / r);
    }

    /// <summary>Surface radius along a unit Y-up direction, at full resolution.</summary>
    public float SampleRadius(Vector3 unitDirection) => Height(unitDirection, 0f);

    /// <summary>
    /// Surface radius along a unit Y-up direction, picking the mip level whose
    /// texels are about as wide as <paramref name="sampleSpacing"/> metres.
    /// </summary>
    public float SampleRadius(Vector3 unitDirection, float sampleSpacing)
        => Height(unitDirection, sampleSpacing);

    /// <summary>Surface radius along a unit Y-up direction, in metres.</summary>
    public float Height(Vector3 dir) => Height(dir, 0f);

    /// <summary>Surface radius along a unit Y-up direction, at a chosen detail.</summary>
    public float Height(Vector3 dir, float sampleSpacing)
    {
        // Y-up back to Blender's Z-up.
        var d = new Vector3(dir.X, -dir.Z, dir.Y);

        int face = 0;
        float best = float.MinValue;
        for (int i = 0; i < 6; i++)
        {
            float dot = Vector3.Dot(d, Faces[i].N);
            if (dot > best) { best = dot; face = i; }
        }

        if (best <= 1e-6f)
            return MeanRadius;

        var (_, u, v) = Faces[face];
        // Texel coordinates on the full-resolution face.
        float x = (Vector3.Dot(d, u) / best * 0.5f + 0.5f) * (_sizes[0] - 1);
        float y = (Vector3.Dot(d, v) / best * 0.5f + 0.5f) * (_sizes[0] - 1);

        int level = MipLevelFor(sampleSpacing);
        int size = _sizes[level];
        int shift = level;

        return SampleBilinear(_levels[level][face], size,
            x / (1 << shift), y / (1 << shift)) * _scale;
    }

    /// <summary>
    /// Coarsest level whose texel is no wider than the sample spacing: finer than
    /// that would alias, coarser would melt away landforms the lattice can carry.
    /// </summary>
    private int MipLevelFor(float sampleSpacing)
    {
        if (sampleSpacing <= 0f || _levels.Length == 1)
            return 0;

        // A cube face spans about two planet radii; that is close enough to pick
        // a mip, and it keeps the choice independent of where on the face we are.
        float texelWorld = 2f * MathF.Max(1e-3f, MeanRadius) / _sizes[0];
        int level = 0;
        while (level < _levels.Length - 1 && texelWorld * (1 << level) < sampleSpacing)
            level++;

        return level;
    }

    private static float SampleBilinear(float[] map, int size, float x, float y)
    {
        if (size <= 1)
            return map.Length > 0 ? map[0] : 0f;

        float last = size - 1;
        x = Math.Clamp(x, 0f, last);
        y = Math.Clamp(y, 0f, last);

        int x0 = Math.Min((int)x, size - 2);
        int y0 = Math.Min((int)y, size - 2);
        float tx = x - x0;
        float ty = y - y0;

        int k = y0 * size + x0;
        float bottom = Lerp(map[k], map[k + 1], tx);
        float top = Lerp(map[k + size], map[k + size + 1], tx);
        return Lerp(bottom, top, ty);
    }

    /// <summary>Box-filter 2x2 average into the next mip level.</summary>
    private static float[] Downsample(float[] source, int size, int next)
    {
        var target = new float[next * next];
        for (int y = 0; y < next; y++)
        {
            int y0 = Math.Min(y * 2, size - 1);
            int y1 = Math.Min(y * 2 + 1, size - 1);
            for (int x = 0; x < next; x++)
            {
                int x0 = Math.Min(x * 2, size - 1);
                int x1 = Math.Min(x * 2 + 1, size - 1);

                target[y * next + x] = 0.25f * (
                    source[y0 * size + x0] + source[y0 * size + x1] +
                    source[y1 * size + x0] + source[y1 * size + x1]);
            }
        }

        return target;
    }

    private static int Log2(int value)
    {
        int levels = 0;
        while (value > 1) { value /= 2; levels++; }
        return levels;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    public override string ToString()
        => $"PlanetSdf({Size}^2, {LevelCount} levels, r {MinRadius:F1}-{MaxRadius:F1} m)";
}
