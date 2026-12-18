using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using V12.Core;
using V12.Core.Interfaces;
using V12.Core.Networking;
using V12.Voxel;
using V12.Voxel.Components;

namespace V12.Voxel.Tests;

/// <summary>
/// Headless proof for the voxel package. These are geometry invariants, not
/// screenshots: a mesher that cracks at chunk seams or winds half its triangles
/// inward still looks plausible in a still frame and fails immediately here.
/// Run with `dotnet run --project V12.Voxel.Tests`.
/// </summary>
internal static class Program
{
    private static int _failures;
    private static int _checks;

    private static int Main()
    {
        Console.WriteLine("V12.Voxel geometry checks");

        CheckMesherBuildsGeometry();
        CheckOutwardWinding();
        CheckChunkSeamsAreWatertight(0);
        CheckChunkSeamsAreWatertight(2);
        CheckBrushCarvesAndRemeshes();
        CheckMeshIsDeterministic();
        CheckLodSelectionIsBounded();
        CheckLodSelectionCoversTheCrust();
        CheckLodSelectionFollowsFocus();
        CheckSkirtAddsGeometry();
        CheckRaycastSkipsTheCore();
        CheckBrushUpdatesCoarseCachedChunk();
        CheckSectorMerge();
        CheckComponentStreamsChunks();
        CheckComponentSurvivesReplicationRoundTrip();
        CheckSampleScaleSelection();

        Console.WriteLine(_failures == 0
            ? $"PASS {_checks}/{_checks}"
            : $"FAIL {_failures}/{_checks}");

        return _failures == 0 ? 0 : 1;
    }

    // ── Checks ──────────────────────────────────────────────────────────────

    private static void CheckMesherBuildsGeometry()
    {
        VoxelTerrain terrain = BuildTerrain();
        int totalTriangles = 0;
        int totalVertices = 0;

        foreach (VoxelChunkKey key in terrain.EnumerateSurfaceChunks())
        {
            VoxelMeshData mesh = terrain.BuildChunkMesh(key);
            totalTriangles += mesh.TriangleCount;
            totalVertices += mesh.VertexCount;

            if (mesh.Indices.Length % 3 != 0)
                Fail($"{key} index count is not a triangle list");

            for (int i = 0; i < mesh.Indices.Length; i++)
            {
                if (mesh.Indices[i] >= mesh.VertexCount)
                {
                    Fail($"{key} index {mesh.Indices[i]} is outside {mesh.VertexCount} vertices");
                    break;
                }
            }
        }

        Check(totalTriangles > 100, $"surface produced {totalTriangles} triangles");
        Check(totalVertices > 50, $"surface produced {totalVertices} vertices");
    }

    private static void CheckOutwardWinding()
    {
        VoxelTerrain terrain = BuildTerrain();
        int triangles = 0;
        int inward = 0;

        foreach (VoxelChunkKey key in terrain.EnumerateSurfaceChunks())
        {
            VoxelMeshData mesh = terrain.BuildChunkMesh(key);
            Vector3 origin = key.Origin(terrain.Settings);

            for (int t = 0; t + 2 < mesh.Indices.Length; t += 3)
            {
                Vector3 a = Read(mesh.Positions, mesh.Indices[t]) + origin;
                Vector3 b = Read(mesh.Positions, mesh.Indices[t + 1]) + origin;
                Vector3 c = Read(mesh.Positions, mesh.Indices[t + 2]) + origin;

                Vector3 normal = Vector3.Cross(b - a, c - a);
                if (normal.LengthSquared() < 1e-10f)
                    continue; // degenerate quad diagonal, not a winding failure

                if (Vector3.Dot(Vector3.Normalize(normal), Vector3.Normalize((a + b + c) / 3f)) < 0f)
                    inward++;

                triangles++;
            }
        }

        Check(triangles > 0, "winding check found triangles");
        Check(inward == 0, $"all {triangles} triangles face outward (inward={inward})");
    }

    private static void CheckChunkSeamsAreWatertight(int level)
    {
        VoxelTerrain terrain = BuildTerrain();
        var welded = new Dictionary<(long, long, long), int>();
        var positions = new List<Vector3>();
        var edgeCounts = new Dictionary<(int, int), int>();

        foreach (VoxelChunkKey key in terrain.EnumerateSurfaceChunks(level))
        {
            VoxelMeshData mesh = terrain.BuildChunkMesh(key);
            Vector3 origin = key.Origin(terrain.Settings);
            var local = new int[mesh.VertexCount];

            for (int i = 0; i < mesh.VertexCount; i++)
            {
                Vector3 global = Read(mesh.Positions, (uint)i) + origin;
                (long, long, long) cell = (
                    (long)MathF.Round(global.X * 1000f),
                    (long)MathF.Round(global.Y * 1000f),
                    (long)MathF.Round(global.Z * 1000f));

                if (!welded.TryGetValue(cell, out int index))
                {
                    index = positions.Count;
                    welded[cell] = index;
                    positions.Add(global);
                }

                local[i] = index;
            }

            for (int t = 0; t + 2 < mesh.Indices.Length; t += 3)
            {
                int a = local[mesh.Indices[t]];
                int b = local[mesh.Indices[t + 1]];
                int c = local[mesh.Indices[t + 2]];
                AddEdge(edgeCounts, a, b);
                AddEdge(edgeCounts, b, c);
                AddEdge(edgeCounts, c, a);
            }
        }

        int boundary = 0;
        int overused = 0;
        foreach (var (edge, count) in edgeCounts)
        {
            _ = edge;
            if (count == 1) boundary++;
            else if (count > 2) overused++;
        }

        Check(boundary == 0, $"no crack edges across level-{level} chunk seams (boundary={boundary})");
        Check(overused == 0, $"no duplicated level-{level} seam triangles (overused={overused})");
    }

    /// <summary>
    /// The point of LOD: a view that sees a couple of hundred metres must not
    /// select geometry for the whole planet. The bound is generous; the failure
    /// this catches is a selector that quietly reverts to full resolution.
    /// </summary>
    private static void CheckLodSelectionIsBounded()
    {
        VoxelPlanetSettings settings = BuildLargeSettings();
        var view = new VoxelLodView(new Vector3(settings.Radius, 0f, 0f), 32f, 200f);
        var selected = new List<VoxelChunkKey>();

        VoxelLodSelection.Select(
            settings, view, Vector3.Zero, Vector3.Zero, hasEdits: false, previous: null, selected);

        Check(selected.Count > 0, $"LOD selected {selected.Count} chunks");
        Check(selected.Count < 2500, $"LOD working set stays bounded ({selected.Count} chunks)");

        var sectorKeys = new HashSet<VoxelSectorKey>();
        foreach (VoxelChunkKey key in selected)
            sectorKeys.Add(VoxelSectorKey.For(key, 4));

        Check(sectorKeys.Count < selected.Count,
            $"LOD selection merges into {sectorKeys.Count} sectors");

        bool fine = false;
        bool coarse = false;
        var histogram = new Dictionary<int, int>();
        foreach (VoxelChunkKey key in selected)
        {
            histogram[key.Level] = histogram.GetValueOrDefault(key.Level) + 1;
            if (key.Level == 0) fine = true;
            if (key.Level > 0) coarse = true;
        }

        Console.WriteLine("       levels: " + string.Join(", ",
            System.Linq.Enumerable.Select(histogram, pair => $"L{pair.Key}={pair.Value}")));

        Check(fine, "LOD keeps full detail near the view");
        Check(coarse, "LOD coarsens with distance");

        // Leaves must be disjoint: no selected chunk may sit inside another.
        var set = new HashSet<VoxelChunkKey>(selected);
        int overlaps = 0;
        foreach (VoxelChunkKey key in selected)
        {
            VoxelChunkKey ancestor = key;
            for (int i = 0; i < 24 && ancestor.Level < 20; i++)
            {
                ancestor = ancestor.Parent;
                if (set.Contains(ancestor))
                {
                    overlaps++;
                    break;
                }
            }
        }

        Check(overlaps == 0, $"LOD leaves are disjoint (overlaps={overlaps})");
    }

    /// <summary>
    /// Every point on the surface has to be inside exactly one selected chunk,
    /// or the planet has a hole that no seam test would see.
    /// </summary>
    private static void CheckLodSelectionCoversTheCrust()
    {
        VoxelPlanetSettings settings = BuildLargeSettings();
        var view = new VoxelLodView(new Vector3(settings.Radius, 0f, 0f), 32f, 200f);
        var selected = new List<VoxelChunkKey>();

        VoxelLodSelection.Select(
            settings, view, Vector3.Zero, Vector3.Zero, hasEdits: false, previous: null, selected);

        var boxes = new List<(Vector3 Min, Vector3 Max)>(selected.Count);
        foreach (VoxelChunkKey key in selected)
        {
            Vector3 min = key.Origin(settings);
            boxes.Add((min, min + new Vector3(key.Size(settings))));
        }

        int uncovered = 0;
        const int Directions = 96;
        for (int i = 0; i < Directions; i++)
        {
            float y = 1f - 2f * (i + 0.5f) / Directions;
            float radius = MathF.Sqrt(MathF.Max(0f, 1f - y * y));
            float angle = i * 2.39996323f;
            var direction = new Vector3(radius * MathF.Cos(angle), y, radius * MathF.Sin(angle));
            Vector3 point = direction * settings.Radius;

            bool covered = false;
            foreach (var (min, max) in boxes)
            {
                if (point.X >= min.X && point.X <= max.X &&
                    point.Y >= min.Y && point.Y <= max.Y &&
                    point.Z >= min.Z && point.Z <= max.Z)
                {
                    covered = true;
                    break;
                }
            }

            if (!covered)
                uncovered++;
        }

        Check(uncovered == 0, $"LOD selection covers the surface ({uncovered}/{Directions} points uncovered)");
    }

    /// <summary>
    /// A focus anchor (a vehicle) has to get its own level-0 ring while the main
    /// viewpoint keeps its detail, and the union must stay a single octree: no
    /// level-0 chunk may sit inside a coarser selected chunk.
    /// </summary>
    private static void CheckLodSelectionFollowsFocus()
    {
        VoxelPlanetSettings settings = BuildLargeSettings();
        var view = new VoxelLodView(new Vector3(settings.Radius, 0f, 0f), 32f, 200f);
        var focusPosition = new Vector3(-settings.Radius, 0f, 0f);
        var focuses = new List<VoxelLodFocus> { new(focusPosition, 32f) };
        var selected = new List<VoxelChunkKey>();

        VoxelLodSelection.Select(
            settings, view, focuses, Vector3.Zero, Vector3.Zero, hasEdits: false, previous: null, selected);

        float chunkSize = settings.ChunkSize;
        bool focusHasLevel0 = false;
        bool viewHasLevel0 = false;

        var boxes = new List<(Vector3 Min, Vector3 Max)>(selected.Count);
        foreach (VoxelChunkKey key in selected)
        {
            Vector3 min = key.Origin(settings);
            boxes.Add((min, min + new Vector3(key.Size(settings))));

            if (key.Level != 0)
                continue;

            Vector3 center = min + new Vector3(key.Size(settings) * 0.5f);
            if (Vector3.Distance(center, focusPosition) <= chunkSize * 1.5f)
                focusHasLevel0 = true;
            if (Vector3.Distance(center, view.Position) <= view.DetailDistance * 1.25f)
                viewHasLevel0 = true;
        }

        Check(focusHasLevel0, "LOD selection gives an extra focus a level-0 ring");
        Check(viewHasLevel0, "LOD selection keeps the main viewpoint detail with a focus");

        int overlaps = 0;
        for (int i = 0; i < boxes.Count; i++)
        for (int j = i + 1; j < boxes.Count; j++)
            if (BoxesOverlap(boxes[i], boxes[j]))
                overlaps++;

        Check(overlaps == 0, $"focused LOD leaves stay disjoint (overlaps={overlaps})");
        Check(selected.Count < 2500, $"focused LOD selection stays bounded ({selected.Count} chunks)");
    }

    private static bool BoxesOverlap((Vector3 Min, Vector3 Max) a, (Vector3 Min, Vector3 Max) b) =>
        a.Min.X < b.Max.X && a.Max.X > b.Min.X &&
        a.Min.Y < b.Max.Y && a.Max.Y > b.Min.Y &&
        a.Min.Z < b.Max.Z && a.Max.Z > b.Min.Z;

    private static void CheckSkirtAddsGeometry()
    {
        VoxelTerrain terrain = BuildTerrain();
        if (!terrain.EnumerateSurfaceChunks(2).Any(out VoxelChunkKey key))
        {
            Fail("no level-2 chunk to skirt");
            return;
        }

        VoxelMeshData plain = terrain.BuildChunkMesh(key);
        VoxelMeshData skirted = terrain.BuildChunkMesh(key, skirt: true);

        Check(plain.TriangleCount > 0, $"{key} meshes at level 2");
        Check(skirted.TriangleCount > plain.TriangleCount,
            $"skirt adds {skirted.TriangleCount - plain.TriangleCount} triangles");

        // Every open border edge of the plain mesh must be backed by skirt
        // geometry, or the apron has a hole exactly where it is needed.
        var plainEdges = EdgeCounts(plain);
        var skirtedEdges = EdgeCounts(skirted);

        int openEdges = 0;
        int uncovered = 0;
        foreach (var (edge, count) in plainEdges)
        {
            if (count != 1)
                continue;

            openEdges++;
            if (!skirtedEdges.TryGetValue(edge, out int after) || after < 3)
                uncovered++;
        }

        Check(openEdges > 0, $"{key} has {openEdges} open border edge(s) to skirt");
        Check(uncovered == 0, $"skirt covers every open border edge (missed={uncovered})");
    }

    private static Dictionary<(uint, uint), int> EdgeCounts(VoxelMeshData mesh)
    {
        var counts = new Dictionary<(uint, uint), int>();

        for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
        {
            Add(mesh.Indices[i], mesh.Indices[i + 1]);
            Add(mesh.Indices[i + 1], mesh.Indices[i + 2]);
            Add(mesh.Indices[i + 2], mesh.Indices[i]);
        }

        return counts;

        void Add(uint a, uint b)
        {
            (uint, uint) key = a < b ? (a, b) : (b, a);
            counts[key] = counts.TryGetValue(key, out int count) ? count + 1 : 1;
        }
    }

    private static void CheckRaycastSkipsTheCore()
    {
        VoxelPlanetSettings settings = BuildLargeSettings();
        var terrain = new VoxelTerrain(settings);

        var outside = new Vector3(settings.Radius + 500f, 0f, 0f);
        bool hit = terrain.Raycast(outside, -Vector3.UnitX, 2000f, out VoxelHit nearHit);
        Check(hit, "ray from outside hits the planet");
        if (hit)
        {
            Check(MathF.Abs(nearHit.Distance - 500f) < 1.5f,
                $"near hit at the shell ({nearHit.Distance:F2} m from a 500 m stand-off)");
        }

        // From the centre the ray starts inside solid. The tool semantics skip
        // to the first air and look for the NEXT surface, so a ray that only
        // ever leaves the planet has nothing to report.
        bool fromCore = terrain.Raycast(Vector3.Zero, Vector3.UnitX, 2000f, out _);
        Check(!fromCore, "ray from the core does not hit the skin it starts inside");

        // A tunnel is the case the shell skip must not break: the ray starts in
        // air inside the crust and has to find the far wall of the hole.
        var cave = new Vector3(settings.Radius - 2f, 0f, 0f);
        terrain.Apply(VoxelBrush.Dig(cave, 6f, 4f));
        bool wall = terrain.Raycast(
            new Vector3(settings.Radius - 1f, 0f, 0f),
            -Vector3.UnitX,
            100f,
            out VoxelHit wallHit);

        Check(wall, $"ray inside a dug tunnel finds the wall ({wallHit.Distance:F2} m)");

        bool miss = terrain.Raycast(new Vector3(settings.Radius + 10f, 0f, 0f), Vector3.UnitX, 100f, out _);
        Check(!miss, "ray pointing away misses");
    }

    /// <summary>
    /// A brush has to reach every cached LOD that samples the edited voxels.
    /// Missing this is how a crater vanishes the moment you step back.
    /// </summary>
    private static void CheckBrushUpdatesCoarseCachedChunk()
    {
        VoxelPlanetSettings settings = BuildLargeSettings();
        var terrain = new VoxelTerrain(settings);
        var brush = VoxelBrush.Dig(new Vector3(settings.Radius, 0f, 0f), 8f, 2f);

        var key = new VoxelChunkKey(
            (int)MathF.Floor(settings.Radius / settings.ChunkSizeFor(2)),
            0, 0, 2);

        float[] before = (float[])terrain.GetChunkSamples(key).Clone();
        terrain.Apply(brush);
        float[] after = terrain.GetChunkSamples(key);

        bool changed = false;
        for (int i = 0; i < before.Length && !changed; i++)
            changed = MathF.Abs(before[i] - after[i]) > 1e-4f;

        Check(changed, "brush reaches a cached level-2 chunk");
    }

    /// <summary>
    /// The exact settings the VoxelPlanet sample ships, so the documented
    /// chunk counts are measured rather than guessed.
    /// </summary>
    private static void CheckSampleScaleSelection()
    {
        VoxelPlanetSettings settings = new()
        {
            Radius = 500f,
            VoxelSize = 1f,
            ChunkCells = 16,
            NoiseAmplitude = 12f,
            NoiseFrequency = 0.03f,
            NoiseOctaves = 3,
            CrustThickness = 8f,
            DetailDistance = 64f,
            ViewDistance = 600f,
            MaxLoadedChunks = 4000,
        };

        int fullResolution = 0;
        foreach (VoxelChunkKey _ in new VoxelTerrain(settings).EnumerateSurfaceChunks(0))
            fullResolution++;

        var view = new VoxelLodView(new Vector3(settings.Radius, 0f, 0f), 64f, 600f, 1.25f, 4000);
        var selected = new List<VoxelChunkKey>();
        VoxelLodSelection.Select(
            settings, view, Vector3.Zero, Vector3.Zero, hasEdits: false, previous: null, selected);

        var sectors = new HashSet<VoxelSectorKey>();
        foreach (VoxelChunkKey key in selected)
            sectors.Add(VoxelSectorKey.For(key, 4));

        Console.WriteLine(
            $"       sample scale: full-res={fullResolution}, selected={selected.Count}, " +
            $"sectors={sectors.Count}");

        Check(selected.Count > 0, "sample scale selection is non-empty");
        Check(selected.Count < fullResolution,
            $"sample scale selects less than full resolution ({selected.Count} < {fullResolution})");
        Check(sectors.Count < selected.Count / 2,
            $"sector merging cuts draw items to {sectors.Count}");
    }

    /// <summary>
    /// Sector merging has to keep every vertex and every triangle, offset into
    /// sector space, because a lost triangle is a hole in the only draw item.
    /// </summary>
    private static void CheckSectorMerge()
    {
        var a = new VoxelMeshData(
            new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 },
            new uint[] { 0, 1, 2 },
            new double[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 },
            new double[] { 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1 });

        var b = new VoxelMeshData(
            new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 },
            new uint[] { 0, 1, 2 },
            new double[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 },
            new double[] { 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1 });

        var merged = VoxelSectorBuilder.Build(new List<(VoxelMeshData, Vector3)>
        {
            (a, Vector3.Zero),
            (b, new Vector3(10f, 0f, 0f)),
        });

        Check(merged.VertexCount == 6, $"sector keeps all vertices ({merged.VertexCount})");
        Check(merged.TriangleCount == 2, $"sector keeps all triangles ({merged.TriangleCount})");
        Check(merged.Positions[9] == 10, "sector offsets the second chunk into sector space");
        Check(merged.Indices[3] == 3, "sector rebases the second chunk's indices");
        Check(merged.Colors[12] == 0 && merged.Colors[13] == 1,
            "sector keeps the second chunk's colour");

        Check(
            VoxelSectorKey.For(new VoxelChunkKey(-1, -1, -1), 4) ==
            new VoxelSectorKey(0, -1, -1, -1),
            "sector grouping floors negative chunk coordinates");
    }

    /// <summary>
    /// The package has to boot, select, stream and stream-out with no renderer
    /// and no camera. This is the path the package's own tests never touched:
    /// the selection and the ECS glue together.
    /// </summary>
    private static void CheckComponentStreamsChunks()
    {
        var root = new GameRoot();
        var world = new World("Voxel") { TickingEnabled = true };
        root.Worlds.Add(world);
        root.SelectWorld(world);

        var element = new Element("Planet");
        var planet = new VoxelPlanetComponent
        {
            Radius = 12f,
            VoxelSize = 1f,
            ChunkCells = 8,
            NoiseAmplitude = 0f,
            CrustThickness = 1f,
            DetailDistance = 16f,
            ViewDistance = 32f,
            MaxLoadedChunks = 512,
            ChunksPerTick = 64,
            SelectionInterval = 0.01f,
            AutoViewpoint = true,
            ThreadedMeshing = true,
            SectorMerging = true,
            SectorChunks = 2,
            SectorsPerTick = 8,
        };

        element.AddComponent(planet);
        world.AddElement(element);
        root.Initialize();

        for (int i = 0; i < 600 && (planet.ChunkCount == 0 || planet.SectorCount == 0); i++)
            root.FixedUpdate(1f / 60f);

        Check(planet.IsBuilt, "planet component builds headless");
        Check(planet.ChunkCount > 0, $"component streams {planet.ChunkCount} chunk(s)");
        Check(planet.SectorCount > 0, $"component merges {planet.SectorCount} sector(s)");
        Check(planet.SectorCount < planet.ChunkCount,
            $"sector merging reduces draw items ({planet.SectorCount} < {planet.ChunkCount})");
        Check(planet.ChunkCount <= planet.SelectedChunkCount,
            $"loaded {planet.ChunkCount} never exceeds selected {planet.SelectedChunkCount}");
        Check(planet.SelectedChunkCount <= 512,
            $"selection respects the cap ({planet.SelectedChunkCount})");
        Check(planet.Terrain?.CachedChunkCount > 0,
            $"cached grids exist while chunks are loaded ({planet.Terrain?.CachedChunkCount})");

        world.DetachAll();
    }

    /// <summary>
    /// Regression: replication BSON-writes the component as-is. The loaded
    /// baked surface (<see cref="PlanetSdf"/> behind <c>IPlanetSurface</c>)
    /// has no BSON discriminator mapping, so a client used to fail the whole
    /// deserialize and drop the planet. Surface/Terrain are runtime state
    /// ([BsonIgnore]) rebuilt per peer from <c>SurfaceMapPath</c> instead.
    /// </summary>
    private static void CheckComponentSurvivesReplicationRoundTrip()
    {
        var root = new GameRoot();
        root.Registry.RegisterOrReplace("AssetResolver", new StubAssetResolver());
        var world = new World("Voxel") { TickingEnabled = true };
        root.Worlds.Add(world);
        root.SelectWorld(world);

        var element = new Element("Planet");
        var planet = new VoxelPlanetComponent
        {
            Radius = 12f,
            VoxelSize = 1f,
            ChunkCells = 8,
            SurfaceMapPath = "planet_faces",
            SurfaceScale = 1f,
            CrustThickness = 1f,
            DetailDistance = 16f,
            ViewDistance = 32f,
            MaxLoadedChunks = 512,
        };
        element.AddComponent(planet);
        world.AddElement(element);
        root.Initialize();

        for (int i = 0; i < 600 && planet.Surface is null; i++)
            root.FixedUpdate(1f / 60f);

        Check(planet.Surface is PlanetSdf, "baked surface loads from the asset path");

        var dto = AncientCompressor.CompressComponent(planet);
        Check(dto is not null, "planet component serializes for replication");

        var clone = dto is null ? null : AncientCompressor.DecompressComponent(dto) as VoxelPlanetComponent;
        Check(clone is not null, "planet component survives a replication BSON round-trip");
        if (clone is not null)
        {
            Check(clone.SurfaceMapPath == "planet_faces", "surface map path replicates");
            Check(clone.Surface is null, "baked surface is not serialized (rebuilt per peer)");
            Check(clone.Radius > 0f, "planet settings replicate");
        }

        world.DetachAll();
    }

    /// <summary>Serves six tiny constant-radius faces (2x2 texels at 12 m) in memory.</summary>
    private sealed class StubAssetResolver : IAssetResolver
    {
        public string Resolve(string uri) => uri;

        public Stream Open(string uri)
        {
            var bytes = new byte[4 * sizeof(float)];
            for (int i = 0; i < 4; i++)
                BitConverter.GetBytes(12f).CopyTo(bytes, i * sizeof(float));
            return new MemoryStream(bytes);
        }

        public void Mount(string mountPoint, string physicalPath) { }
        public void Unmount(string mountPoint) { }
    }

    private static void CheckBrushCarvesAndRemeshes()
    {
        VoxelTerrain terrain = BuildTerrain();

        // A point on the +X surface, and a brush just inside it.
        var surface = new Vector3(terrain.Settings.Radius, 0f, 0f);
        Check(terrain.SampleDensity(surface) > -0.6f, "sample point is near the surface");

        VoxelBrushResult result = terrain.Apply(VoxelBrush.Dig(surface - Vector3.UnitX * 0.5f, 2.2f, 1.0f));
        Check(!result.IsEmpty, $"dig changed {result.ChangedVoxels} voxels");
        Check(terrain.SampleDensity(surface - Vector3.UnitX * 0.8f) > 0f, "dug centre is now air");

        if (terrain.EnumerateSurfaceChunks().Any(out VoxelChunkKey key))
        {
            VoxelMeshData mesh = terrain.BuildChunkMesh(key);
            Check(mesh.TriangleCount >= 0, "remesh after dig completed");
        }

        Check(terrain.EditedVoxelCount > 0, $"{terrain.EditedVoxelCount} voxel overrides stored");
    }

    private static void CheckMeshIsDeterministic()
    {
        VoxelTerrain a = BuildTerrain();
        VoxelTerrain b = BuildTerrain();

        if (!a.EnumerateSurfaceChunks().Any(out VoxelChunkKey key))
        {
            Fail("no chunk to test determinism");
            return;
        }

        VoxelMeshData first = a.BuildChunkMesh(key);
        VoxelMeshData second = b.BuildChunkMesh(key);

        bool same = first.Positions.Length == second.Positions.Length &&
                    first.Indices.Length == second.Indices.Length;

        for (int i = 0; same && i < first.Positions.Length; i++)
            same = MathF.Abs((float)first.Positions[i] - (float)second.Positions[i]) < 1e-4f;

        Check(same, $"{key} meshes identically on a second terrain with the same seed");
    }

    // ── Harness ────────────────────────────────────────────────────────────

    private static VoxelTerrain BuildTerrain() => new(new VoxelPlanetSettings
    {
        Radius = 12f,
        VoxelSize = 1f,
        ChunkCells = 8,
        Seed = 1207,
        NoiseAmplitude = 0f,
        NoiseFrequency = 0.055f,
        CrustThickness = 1f,
    });

    /// <summary>A planet big enough that full-resolution chunks would be a
    /// problem, with a flat surface so coverage checks have exact answers.</summary>
    private static VoxelPlanetSettings BuildLargeSettings() => new()
    {
        Radius = 500f,
        VoxelSize = 1f,
        ChunkCells = 8,
        Seed = 1207,
        NoiseAmplitude = 0f,
        NoiseFrequency = 0.055f,
        CrustThickness = 4f,
        DetailDistance = 32f,
        ViewDistance = 200f,
    };

    private static Vector3 Read(double[] positions, uint index) => new(
        (float)positions[index * 3],
        (float)positions[index * 3 + 1],
        (float)positions[index * 3 + 2]);

    private static void AddEdge(Dictionary<(int, int), int> counts, int a, int b)
    {
        (int, int) key = a < b ? (a, b) : (b, a);
        counts[key] = counts.TryGetValue(key, out int count) ? count + 1 : 1;
    }

    private static void Check(bool condition, string message)
    {
        _checks++;
        if (condition)
        {
            Console.WriteLine($"  ok   {message}");
            return;
        }

        _failures++;
        Console.WriteLine($"  FAIL {message}");
    }

    private static void Fail(string message)
    {
        _checks++;
        _failures++;
        Console.WriteLine($"  FAIL {message}");
    }
}

file static class EnumerableExtensions
{
    public static bool Any<T>(this IEnumerable<T> source, out T value)
    {
        foreach (T item in source)
        {
            value = item;
            return true;
        }

        value = default!;
        return false;
    }
}
