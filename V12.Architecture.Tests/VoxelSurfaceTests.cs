using System;
using System.IO;
using System.Numerics;
using System.Text;
using V12.Core.Interfaces;
using V12.Voxel;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Baked cube-face surfaces for voxel planets: the six <c>face*.r32</c> maps,
/// their axis conventions, the radius bounds they report, and the field/terrain
/// path that consumes them. The point of these tests is that a baked planet is
/// the same voxel code with a different height function, so everything above the
/// surface (brushes, LOD bounds, raycast) must keep working.
/// </summary>
public sealed class VoxelSurfaceTests
{
    // ── the sampler ─────────────────────────────────────────────────────────

    /// <summary>
    /// The maps are baked Z-up in Blender and sampled with a Y-up direction, so
    /// the axis swap is the thing most likely to be silently wrong. One constant
    /// value per face makes the mapping observable.
    /// </summary>
    [Fact]
    public void PlanetSdf_MapsYUpDirectionsOntoTheBakedFaces()
    {
        var sdf = PlanetSdf.FromBytes(ConstantFaces(4, 1f, 2f, 3f, 4f, 5f, 6f), scale: 10f);

        Assert.Equal(10f, sdf.SampleRadius(Vector3.UnitX), 3);    // face 0: +X
        Assert.Equal(50f, sdf.SampleRadius(Vector3.UnitY), 3);    // face 4: +Z baked
        Assert.Equal(60f, sdf.SampleRadius(-Vector3.UnitY), 3);   // face 5: -Z baked
        Assert.Equal(40f, sdf.SampleRadius(Vector3.UnitZ), 3);    // face 3: -Y baked
        Assert.Equal(30f, sdf.SampleRadius(-Vector3.UnitZ), 3);   // face 2: +Y baked
    }

    [Fact]
    public void PlanetSdf_ReportsTheRadiusRangeAndMean()
    {
        var sdf = PlanetSdf.FromBytes(ConstantFaces(8, 2f, 3f, 4f, 5f, 6f, 7f));

        Assert.Equal(2f, sdf.MinRadius, 3);
        Assert.Equal(7f, sdf.MaxRadius, 3);
        Assert.Equal(4.5f, sdf.MeanRadius, 3);
        Assert.Equal(8, sdf.Size);
    }

    /// <summary>
    /// A bake is in the modelling tool's units, so the component rescales the
    /// loaded maps to the authored planet radius instead of asking for a ratio.
    /// </summary>
    [Fact]
    public void PlanetSdf_WithScaleRetargetsEveryRadius()
    {
        var raw = PlanetSdf.FromBytes(ConstantFaces(4, 2f, 3f, 4f, 5f, 6f, 7f));

        var scaled = raw.WithScale(10f);

        Assert.Equal(20f, scaled.MinRadius, 3);
        Assert.Equal(70f, scaled.MaxRadius, 3);
        Assert.Equal(45f, scaled.MeanRadius, 3);
        Assert.Equal(20f, scaled.SampleRadius(Vector3.UnitX), 3);   // face 0 value 2 x 10
        // The original is untouched: the scale is per instance.
        Assert.Equal(2f, raw.MinRadius, 3);
    }

    [Fact]
    public void PlanetSdf_SignedDistanceIsRadiusMinusSurface()
    {
        var sdf = PlanetSdf.FromBytes(ConstantFaces(4, 5f));

        Assert.Equal(1.5f, sdf.Sample(new Vector3(6.5f, 0f, 0f)), 3);
        Assert.Equal(-1.5f, sdf.Sample(new Vector3(3.5f, 0f, 0f)), 3);
        Assert.Equal(0f, sdf.Sample(new Vector3(0f, 5f, 0f)), 3);
    }

    /// <summary>
    /// A coarse LOD must read an averaged level, not a bilinear sample of the
    /// full-resolution face: a 1024^2 map sampled every 16 m without filtering
    /// aliases into noise.
    /// </summary>
    [Fact]
    public void PlanetSdf_CoarseSpacingSamplesACoarserMip()
    {
        // 4x4 checkerboard of 0 / 10: the mean is 5, individual texels are not.
        var faces = new byte[6][];
        for (int face = 0; face < 6; face++)
        {
            var values = new float[16];
            for (int i = 0; i < values.Length; i++)
                values[i] = ((i / 4) + (i % 4)) % 2 == 0 ? 10f : 0f;
            faces[face] = ToBytes(values);
        }

        var sdf = PlanetSdf.FromBytes(faces);
        Assert.Equal(3, sdf.LevelCount);

        // Sample a ring of directions: the full-resolution reads swing with the
        // checkerboard, the coarse level is the averaged map.
        float fineMin = float.MaxValue, fineMax = float.MinValue;
        float coarseMin = float.MaxValue, coarseMax = float.MinValue;
        for (int i = 0; i < 64; i++)
        {
            float angle = i * MathF.Tau / 64f;
            var direction = new Vector3(1f, 0.3f * MathF.Cos(angle), 0.3f * MathF.Sin(angle));
            direction = Vector3.Normalize(direction);

            float fine = sdf.SampleRadius(direction);
            float coarse = sdf.SampleRadius(direction, sampleSpacing: 1000f);

            fineMin = MathF.Min(fineMin, fine);
            fineMax = MathF.Max(fineMax, fine);
            coarseMin = MathF.Min(coarseMin, coarse);
            coarseMax = MathF.Max(coarseMax, coarse);
        }

        Assert.True(fineMax - fineMin > 2f,
            $"the full-resolution band should see the checkerboard, spread {fineMax - fineMin:F2}");
        Assert.True(coarseMax - coarseMin < 0.01f,
            $"the coarse level should be the averaged 5.0, spread {coarseMax - coarseMin:F2}");
        Assert.Equal(5f, coarseMax, 2);
    }

    // ── loading ─────────────────────────────────────────────────────────────

    [Fact]
    public void PlanetSdf_LoadsAPatternOrAFolder()
    {
        var folder = Directory.CreateTempSubdirectory("v12-planet-faces-").FullName;
        try
        {
            for (int face = 0; face < 6; face++)
                File.WriteAllBytes(Path.Combine(folder, $"face{face}.r32"), ToBytes(Fill(4, 7f)));

            var resolver = new FolderResolver(folder);

            var byPattern = PlanetSdf.Load(resolver, "mem://faces/face{0}.r32");
            var byFolder = PlanetSdf.Load(resolver, "mem://faces");

            Assert.Equal(7f, byPattern.MeanRadius, 3);
            Assert.Equal(7f, byFolder.MeanRadius, 3);
            Assert.Equal(4, byFolder.Size);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void PlanetSdf_TryLoadReportsWhyItFailed()
    {
        Assert.False(PlanetSdf.TryLoad(null, "mem://faces", 1f, out _, out var noResolver));
        Assert.Contains("asset resolver", noResolver);

        var empty = Directory.CreateTempSubdirectory("v12-planet-empty-").FullName;
        try
        {
            Assert.False(PlanetSdf.TryLoad(new FolderResolver(empty), "mem://faces", 1f,
                out _, out var missing));
            Assert.False(string.IsNullOrWhiteSpace(missing));
        }
        finally
        {
            Directory.Delete(empty, recursive: true);
        }
    }

    [Fact]
    public void PlanetSdf_RejectsAMalformedMapSet()
    {
        var notSquare = new byte[6][];
        for (int i = 0; i < 6; i++)
            notSquare[i] = ToBytes(new float[12]);   // 12 texels is not a square

        var error = Assert.Throws<ArgumentException>(() => PlanetSdf.FromBytes(notSquare));
        Assert.Contains("not a square", error.Message);
    }

    // ── the voxel field ─────────────────────────────────────────────────────

    [Fact]
    public void VoxelField_SamplesTheBakedSurfaceInsteadOfNoise()
    {
        var settings = SettingsWithSurface(PlanetSdf.FromBytes(ConstantFaces(4, 5f)));
        var field = new VoxelField(settings);

        Assert.True(field.HasBakedSurface);
        Assert.Equal(5f, field.Radius, 3);
        Assert.Equal(1.5f, field.SampleBase(new Vector3(6.5f, 0f, 0f)), 2);
        Assert.Equal(-1.5f, field.SampleBase(new Vector3(3.5f, 0f, 0f)), 2);
    }

    [Fact]
    public void Settings_AdoptTheBakedRadiusAndKeepTheCrustBand()
    {
        var settings = new VoxelPlanetSettings
        {
            Radius = 28f,
            NoiseAmplitude = 2.9f,
            CrustThickness = 4f,
            Surface = PlanetSdf.FromBytes(ConstantFaces(4, 5f, 6f, 7f, 8f, 9f, 10f)),
        };
        settings.Validate();

        // Mean of 5..10, not the authored 28: LOD, root level and the viewpoint
        // fallback all scale off this.
        Assert.Equal(7.5f, settings.Radius, 3);
        Assert.Equal(10f, settings.MaxRadius, 3);
        Assert.Equal(5f - 4f, settings.MinCrustRadius, 3);
        // LOD skirts must cover the imported relief, not the leftover noise value.
        Assert.Equal((10f - 5f) * 0.5f, settings.ReliefAmplitude, 3);
    }

    // ── the terrain ─────────────────────────────────────────────────────────

    /// <summary>
    /// A baked planet still raycasts and still tastes solid inside, which is what
    /// the brush, the voxel collider and the player's ground probe all rely on.
    /// </summary>
    [Fact]
    public void Terrain_RaycastsOntoTheBakedSurface()
    {
        var settings = SettingsWithSurface(PlanetSdf.FromBytes(ConstantFaces(16, 20f)));
        var terrain = new VoxelTerrain(settings);

        Assert.True(terrain.IsSolidAt(Vector3.Zero), "the centre of a planet is solid");
        Assert.False(terrain.IsSolidAt(new Vector3(0f, 30f, 0f)), "air above the surface");

        bool hit = terrain.Raycast(
            new Vector3(0f, 30f, 0f), -Vector3.UnitY, 60f, out var voxelHit);

        Assert.True(hit, "a downward ray should find the baked surface");
        Assert.Equal(20f, voxelHit.Point.Y, 0.5f);
        Assert.True(Vector3.Dot(voxelHit.Normal, Vector3.UnitY) > 0.9f,
            $"surface normal should point up, got {voxelHit.Normal}");
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private static VoxelPlanetSettings SettingsWithSurface(IPlanetSurface surface)
        => new()
        {
            Radius = 28f,
            VoxelSize = 1f,
            ChunkCells = 8,
            CrustThickness = 4f,
            Surface = surface,
        };

    private static byte[][] ConstantFaces(int size, params float[] values)
    {
        if (values.Length == 0)
            throw new ArgumentException("At least one face value is required.", nameof(values));

        var faces = new byte[6][];
        for (int i = 0; i < 6; i++)
            faces[i] = ToBytes(Fill(size, values.Length == 1 ? values[0] : values[i]));
        return faces;
    }

    private static float[] Fill(int size, float value)
    {
        var values = new float[size * size];
        Array.Fill(values, value);
        return values;
    }

    private static byte[] ToBytes(float[] values)
    {
        var bytes = new byte[values.Length * sizeof(float)];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    /// <summary>Maps any <c>mem://</c> URI to a file name in one folder.</summary>
    private sealed class FolderResolver : IAssetResolver
    {
        private readonly string _root;

        public FolderResolver(string root) => _root = root;

        public string Resolve(string uri)
            => Path.Combine(_root, Path.GetFileName(uri));

        public Stream Open(string uri) => File.OpenRead(Resolve(uri));

        public void Mount(string mountPoint, string physicalPath) { }

        public void Unmount(string mountPoint) { }
    }
}
