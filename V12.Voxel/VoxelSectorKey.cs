using System;
using System.Numerics;

namespace V12.Voxel;

/// <summary>
/// Groups <c>chunksPerSector^3</c> chunks at the same LOD level into one draw
/// unit. Chunks at different levels never share a sector: their sample spacing
/// and world size differ, and the LOD selection already guarantees one leaf per
/// volume.
/// </summary>
public readonly record struct VoxelSectorKey(int Level, int X, int Y, int Z)
{
    /// <summary>
    /// Sector that owns <paramref name="chunk"/>. Negative chunk coordinates use
    /// floor division so the grouping is continuous across the planet origin.
    /// </summary>
    public static VoxelSectorKey For(VoxelChunkKey chunk, int chunksPerSector)
    {
        int group = Math.Max(1, chunksPerSector);
        return new VoxelSectorKey(
            chunk.Level,
            FloorDiv(chunk.X, group),
            FloorDiv(chunk.Y, group),
            FloorDiv(chunk.Z, group));
    }

    /// <summary>World origin of the merged mesh this sector owns.</summary>
    public Vector3 Origin(VoxelPlanetSettings settings, int chunksPerSector)
    {
        float size = settings.ChunkSizeFor(Level) * Math.Max(1, chunksPerSector);
        return new Vector3(X * size, Y * size, Z * size);
    }

    public override string ToString() =>
        Level == 0 ? $"sector({X},{Y},{Z})" : $"sector({X},{Y},{Z})L{Level}";

    private static int FloorDiv(int value, int divisor)
    {
        int quotient = value / divisor;
        if ((value % divisor != 0) && ((value < 0) != (divisor < 0)))
            quotient--;
        return quotient;
    }
}
