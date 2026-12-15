using System;
using System.Collections.Generic;
using System.Numerics;

namespace V12.Voxel;

/// <summary>
/// One observer for LOD selection, in planet-local metres. A game with split
/// screen or several cameras can select once per view and union the results.
/// </summary>
public readonly record struct VoxelLodView(
    Vector3 Position,
    float DetailDistance,
    float ViewDistance,
    float Hysteresis = 1.25f,
    int MaxChunks = 6000);

/// <summary>
/// An extra point that must stay at the finest LOD even when the main viewpoint
/// is elsewhere: a vehicle, a remote player, a rolling prop. Positions are
/// planet-local metres; the radius is the level-0 ring it asks for.
/// </summary>
public readonly record struct VoxelLodFocus(Vector3 Position, float DetailDistance);

/// <summary>
/// Chooses which chunks to have loaded for one viewpoint, plus any extra focus
/// anchors (vehicles, remote players) that need their own level-0 ring.
///
/// This is a distance-driven octree over the existing chunk grid. A node is
/// subdivided while the viewpoint is inside
/// <c>DetailDistance * 2^level</c>, and left as a leaf otherwise, so the finest
/// ring is one voxel per metre and each ring outward doubles the sample spacing.
/// The coarsest level always covers the whole planet, which keeps the silhouette
/// whole from orbit and makes the working set depend on how much you can see
/// instead of on planet radius.
///
/// Selection is pure and deterministic: same settings, same view, same answer.
/// </summary>
public static class VoxelLodSelection
{
    private struct Context
    {
        public VoxelPlanetSettings Settings;
        public Vector3 Viewpoint;
        public float DetailDistance;
        public float ViewDistance;
        public float Hysteresis;
        public int MaxChunks;
        public float Inner;
        public float Outer;
        public Vector3 EditMin;
        public Vector3 EditMax;
        public bool HasEdits;
        public HashSet<VoxelChunkKey>? Previous;
        public IReadOnlyList<VoxelLodFocus>? Focuses;
        public List<VoxelChunkKey> Results;

        public void Visit(int x, int y, int z, int level)
        {
            float size = Settings.ChunkSizeFor(level);
            float ox = x * size;
            float oy = y * size;
            float oz = z * size;

            float distance = DistanceToBox(Viewpoint, ox, oy, oz, size);

            // A coarse node's surface can sit up to half a cell from the band,
            // so the prune margin has to grow with the level or a coarse chunk
            // that clips the crust gets dropped and leaves a hole.
            float margin = Settings.VoxelSize * 2f + size * 0.25f;
            float nearest = NearestDistanceToBox(ox, oy, oz, size);
            float farthest = FarthestDistanceToBox(ox, oy, oz, size);

            bool touchesCrust = farthest >= Inner - margin && nearest <= Outer + margin;
            bool containsViewpoint = distance <= 0.001f;
            bool touchesEdits = HasEdits && BoxesOverlap(
                ox, oy, oz, size, EditMin.X, EditMin.Y, EditMin.Z, EditMax.X, EditMax.Y, EditMax.Z);

            var key = new VoxelChunkKey(x, y, z, level);
            bool wasLeaf = Previous != null && Previous.Contains(key);
            bool containsFocus = false;
            bool focusWantsSplit = false;

            if (Focuses is { Count: > 0 } focuses)
            {
                // A focus splits the tree exactly like a second viewpoint: a
                // level-L node subdivides while the focus is inside
                // DetailDistance * 2^(level-1), which is the same rule that
                // gives the main view its level-0 ring at DetailDistance.
                float levelScale = level > 0 ? 1 << (level - 1) : 0;

                for (int i = 0; i < focuses.Count; i++)
                {
                    VoxelLodFocus focus = focuses[i];
                    float focusDistance = DistanceToBox(focus.Position, ox, oy, oz, size);

                    if (focusDistance <= 0.001f)
                        containsFocus = true;

                    if (levelScale <= 0)
                        continue;

                    float splitDistance = MathF.Max(Settings.ChunkSize, focus.DetailDistance) * levelScale;
                    if (wasLeaf)
                        splitDistance /= Hysteresis;

                    splitDistance = MathF.Min(splitDistance, ViewDistance);
                    if (focusDistance < splitDistance)
                        focusWantsSplit = true;
                }
            }

            if (!touchesCrust && !containsViewpoint && !containsFocus && !touchesEdits)
                return;

            if (level <= 0 || Results.Count >= MaxChunks)
            {
                Results.Add(key);
                return;
            }

            // Hysteresis: a node that was a leaf last frame has to come closer
            // before it splits, so a camera parked on a ring boundary does not
            // rebuild the same eight chunks every selection.
            //
            // Level 1's split radius is DetailDistance itself: its children are
            // level-0 leaves, so the finest ring really is DetailDistance wide.
            // Each level outward doubles it.
            float splitDistanceMain = DetailDistance * (1 << (level - 1));
            if (wasLeaf)
                splitDistanceMain /= Hysteresis;

            splitDistanceMain = MathF.Min(splitDistanceMain, ViewDistance);

            if (distance < splitDistanceMain || focusWantsSplit)
            {
                for (int i = 0; i < 8; i++)
                {
                    Visit(
                        (x << 1) + (i & 1),
                        (y << 1) + ((i >> 1) & 1),
                        (z << 1) + ((i >> 2) & 1),
                        level - 1);
                }

                return;
            }

            Results.Add(key);
        }
    }

    /// <summary>
    /// Fills <paramref name="results"/> with the chunk keys that should be
    /// loaded for <paramref name="view"/>. <paramref name="previous"/> is last
    /// frame's leaf set and only feeds hysteresis; pass null to disable it.
    /// </summary>
    public static void Select(
        VoxelPlanetSettings settings,
        in VoxelLodView view,
        Vector3 editMin,
        Vector3 editMax,
        bool hasEdits,
        HashSet<VoxelChunkKey>? previous,
        List<VoxelChunkKey> results)
    {
        Select(settings, view, focuses: null, editMin, editMax, hasEdits, previous, results);
    }

    /// <summary>
    /// Same selection with extra detail points (vehicles, remote players). Each
    /// focus refines the tree around itself independently of the main viewpoint,
    /// so a camera far from a car still gets level-0 chunks under the car. The
    /// result stays a mutually exclusive octree: a node is either a leaf or
    /// subdivided, so a focus cannot stack an L0 chunk on top of a parent the
    /// main view already selected.
    /// </summary>
    public static void Select(
        VoxelPlanetSettings settings,
        in VoxelLodView view,
        IReadOnlyList<VoxelLodFocus>? focuses,
        Vector3 editMin,
        Vector3 editMax,
        bool hasEdits,
        HashSet<VoxelChunkKey>? previous,
        List<VoxelChunkKey> results)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(results);

        results.Clear();

        int rootLevel = RootLevel(settings);
        float rootSize = settings.ChunkSizeFor(rootLevel);
        float outer = settings.MaxRadius + settings.VoxelSize;

        int min = (int)MathF.Floor(-outer / rootSize);
        int max = (int)MathF.Ceiling(outer / rootSize);

        var context = new Context
        {
            Settings = settings,
            Viewpoint = view.Position,
            DetailDistance = MathF.Max(settings.ChunkSize, view.DetailDistance),
            ViewDistance = MathF.Max(0f, view.ViewDistance),
            Hysteresis = MathF.Max(1f, view.Hysteresis),
            MaxChunks = Math.Max(1, view.MaxChunks),
            Inner = settings.MinCrustRadius - settings.VoxelSize,
            Outer = outer,
            EditMin = editMin,
            EditMax = editMax,
            HasEdits = hasEdits,
            Previous = previous,
            Focuses = focuses,
            Results = results,
        };

        for (int z = min; z <= max; z++)
        for (int y = min; y <= max; y++)
        for (int x = min; x <= max; x++)
            context.Visit(x, y, z, rootLevel);
    }

    /// <summary>
    /// Coarsest level worth using: the first level whose chunk is at least as
    /// wide as the planet radius. That keeps the root ring at a handful of
    /// nodes regardless of planet size.
    /// </summary>
    public static int RootLevel(VoxelPlanetSettings settings)
    {
        int level = 0;
        float size = settings.ChunkSize;
        while (size < settings.Radius && level < 30)
        {
            size *= 2f;
            level++;
        }

        return level;
    }

    /// <summary>
    /// True when this chunk must hang a skirt: one of its six same-level
    /// neighbours is not loaded, so its border may meet a different LOD.
    /// </summary>
    public static bool NeedsSkirt(VoxelChunkKey key, HashSet<VoxelChunkKey> selected)
    {
        ArgumentNullException.ThrowIfNull(selected);

        int level = key.Level;
        return !selected.Contains(new VoxelChunkKey(key.X + 1, key.Y, key.Z, level))
            || !selected.Contains(new VoxelChunkKey(key.X - 1, key.Y, key.Z, level))
            || !selected.Contains(new VoxelChunkKey(key.X, key.Y + 1, key.Z, level))
            || !selected.Contains(new VoxelChunkKey(key.X, key.Y - 1, key.Z, level))
            || !selected.Contains(new VoxelChunkKey(key.X, key.Y, key.Z + 1, level))
            || !selected.Contains(new VoxelChunkKey(key.X, key.Y, key.Z - 1, level));
    }

    private static float DistanceToBox(Vector3 p, float x, float y, float z, float size)
    {
        float dx = p.X < x ? x - p.X : (p.X > x + size ? p.X - (x + size) : 0f);
        float dy = p.Y < y ? y - p.Y : (p.Y > y + size ? p.Y - (y + size) : 0f);
        float dz = p.Z < z ? z - p.Z : (p.Z > z + size ? p.Z - (z + size) : 0f);
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static float NearestDistanceToBox(float x, float y, float z, float size)
    {
        float dx = x > 0f ? x : (x + size < 0f ? -(x + size) : 0f);
        float dy = y > 0f ? y : (y + size < 0f ? -(y + size) : 0f);
        float dz = z > 0f ? z : (z + size < 0f ? -(z + size) : 0f);
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static float FarthestDistanceToBox(float x, float y, float z, float size)
    {
        float dx = MathF.Max(MathF.Abs(x), MathF.Abs(x + size));
        float dy = MathF.Max(MathF.Abs(y), MathF.Abs(y + size));
        float dz = MathF.Max(MathF.Abs(z), MathF.Abs(z + size));
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static bool BoxesOverlap(
        float x, float y, float z, float size,
        float minX, float minY, float minZ,
        float maxX, float maxY, float maxZ) =>
        x <= maxX && x + size >= minX &&
        y <= maxY && y + size >= minY &&
        z <= maxZ && z + size >= minZ;
}
