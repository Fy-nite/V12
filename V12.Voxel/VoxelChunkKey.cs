using System;
using System.Numerics;

namespace V12.Voxel;

/// <summary>
/// Integer address of one chunk. <see cref="Level"/> 0 is the base voxel
/// lattice; every level doubles the sample spacing and the chunk size, so one
/// level-2 chunk covers the same volume as 4x4x4 level-0 chunks and samples it
/// with stride 4.
///
/// Origins stay on the base voxel lattice at every level, which is what keeps
/// two chunks at the same level crack-free: both derive their shared vertices
/// from the same global voxel coordinates.
/// </summary>
public readonly record struct VoxelChunkKey(int X, int Y, int Z, int Level = 0)
{
    /// <summary>Sampling stride in base voxels (1, 2, 4, ...).</summary>
    public int Stride => 1 << Math.Clamp(Level, 0, 30);

    /// <summary>World size of this chunk's edge, in metres.</summary>
    public float Size(VoxelPlanetSettings settings) => settings.ChunkSize * Stride;

    public Vector3 Origin(VoxelPlanetSettings settings)
    {
        float size = Size(settings);
        return new Vector3(X * size, Y * size, Z * size);
    }

    /// <summary>First owned sample coordinate on each axis, in base voxels.</summary>
    public int BaseVoxelX(VoxelPlanetSettings settings) => X * settings.ChunkCells * Stride;
    public int BaseVoxelY(VoxelPlanetSettings settings) => Y * settings.ChunkCells * Stride;
    public int BaseVoxelZ(VoxelPlanetSettings settings) => Z * settings.ChunkCells * Stride;

    /// <summary>Same volume one level coarser. Arithmetic shifts floor, so
    /// negative coordinates stay on the lattice.</summary>
    public VoxelChunkKey Parent => new(X >> 1, Y >> 1, Z >> 1, Level + 1);

    /// <summary>One of the eight children, one level finer. Bit 0 is +X, bit 1
    /// +Y, bit 2 +Z.</summary>
    public VoxelChunkKey Child(int index) => new(
        (X << 1) + (index & 1),
        (Y << 1) + ((index >> 1) & 1),
        (Z << 1) + ((index >> 2) & 1),
        Level - 1);

    public override string ToString() =>
        Level == 0 ? $"chunk({X},{Y},{Z})" : $"chunk({X},{Y},{Z})L{Level}";
}

/// <summary>
/// Packs a voxel coordinate into one long. Coordinates are biased so negative
/// space packs too, and each axis gets 21 bits (+-1,048,576 voxels), which is
/// far past any planet this package is meant for.
/// </summary>
internal static class VoxelKeyPacker
{
    private const int Bias = 1 << 20;
    private const int Mask = (1 << 21) - 1;

    public static long Pack(int x, int y, int z)
    {
        long bx = (uint)(x + Bias) & Mask;
        long by = (uint)(y + Bias) & Mask;
        long bz = (uint)(z + Bias) & Mask;
        return (bx << 42) | (by << 21) | bz;
    }

    public static (int X, int Y, int Z) Unpack(long key)
    {
        int x = (int)((key >> 42) & Mask) - Bias;
        int y = (int)((key >> 21) & Mask) - Bias;
        int z = (int)(key & Mask) - Bias;
        return (x, y, z);
    }
}
