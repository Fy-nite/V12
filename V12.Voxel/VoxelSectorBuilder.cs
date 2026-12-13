using System;
using System.Collections.Generic;
using System.Numerics;

namespace V12.Voxel;

/// <summary>
/// Concatenates the chunk meshes of one <see cref="VoxelSectorKey"/> into a
/// single <see cref="VoxelMeshData"/>, so the whole sector is one draw item.
///
/// Every chunk is already in chunk-local metres; the caller supplies the offset
/// from the sector origin so the merged vertices land in sector-local space.
/// The source arrays are treated as immutable (a remesh replaces the reference
/// rather than editing it), which makes a merge safe to run on a worker.
/// </summary>
public static class VoxelSectorBuilder
{
    public static VoxelMeshData Build(
        IReadOnlyList<(VoxelMeshData Data, Vector3 Offset)> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);

        int vertexCount = 0;
        int indexCount = 0;

        for (int i = 0; i < parts.Count; i++)
        {
            VoxelMeshData data = parts[i].Data;
            vertexCount += data.VertexCount;
            indexCount += data.Indices.Length;
        }

        if (vertexCount == 0 || indexCount == 0)
            return VoxelMeshData.Empty;

        var positions = new double[vertexCount * 3];
        var normals = new double[vertexCount * 3];
        var colors = new double[vertexCount * 4];
        var indices = new uint[indexCount];

        int vertex = 0;
        int index = 0;

        for (int part = 0; part < parts.Count; part++)
        {
            (VoxelMeshData data, Vector3 offset) = parts[part];
            int baseVertex = vertex;

            for (int v = 0; v < data.VertexCount; v++)
            {
                positions[vertex * 3] = data.Positions[v * 3] + offset.X;
                positions[vertex * 3 + 1] = data.Positions[v * 3 + 1] + offset.Y;
                positions[vertex * 3 + 2] = data.Positions[v * 3 + 2] + offset.Z;

                normals[vertex * 3] = data.Normals[v * 3];
                normals[vertex * 3 + 1] = data.Normals[v * 3 + 1];
                normals[vertex * 3 + 2] = data.Normals[v * 3 + 2];

                colors[vertex * 4] = data.Colors[v * 4];
                colors[vertex * 4 + 1] = data.Colors[v * 4 + 1];
                colors[vertex * 4 + 2] = data.Colors[v * 4 + 2];
                colors[vertex * 4 + 3] = data.Colors[v * 4 + 3];

                vertex++;
            }

            for (int i = 0; i < data.Indices.Length; i++)
                indices[index++] = data.Indices[i] + (uint)baseVertex;
        }

        return new VoxelMeshData(positions, indices, normals, colors);
    }
}
