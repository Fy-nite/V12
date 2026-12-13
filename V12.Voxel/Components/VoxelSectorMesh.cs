using System;
using System.Numerics;
using Assimp;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace V12.Voxel.Components;

/// <summary>
/// One merged sector of terrain: every selected chunk that belongs to the same
/// <see cref="VoxelSectorKey"/> concatenated into a single mesh, so the sector is
/// one draw item instead of one per chunk.
///
/// Vertices are sector-local metres and the sector element carries the sector
/// origin. A chunk remesh marks the sector dirty; the planet rebuilds the merged
/// arrays from the current chunk data and swaps them here.
/// </summary>
public sealed class VoxelSectorMesh : ComponentBase, IMeshRenderable
{
    private VoxelSectorKey _key;
    private VoxelMeshData _data = VoxelMeshData.Empty;

    /// <summary>WorldML/Activator-friendly constructor. Bind before attaching.</summary>
    public VoxelSectorMesh() { }

    internal VoxelSectorMesh(VoxelSectorKey key)
    {
        _key = key;
        Name = key.Level == 0
            ? $"VoxelSector {key.X}_{key.Y}_{key.Z}"
            : $"VoxelSector {key.X}_{key.Y}_{key.Z}_L{key.Level}";
    }

    public override string Description => "Merged voxel terrain sector";

    public VoxelSectorKey Key => _key;

    /// <summary>Merged geometry, or empty before the first build.</summary>
    public VoxelMeshData Data => _data;

    /// <summary>Swaps in a freshly merged mesh and refreshes capture.</summary>
    public void SetData(VoxelMeshData data)
    {
        _data = data;
        MarkDirty();
    }

    // ── IMeshRenderable ─────────────────────────────────────────────────────

    public RenderType RenderType => RenderType.Mesh;

    public double[] MeshPoints => _data.Positions;
    public uint[] Indices => _data.Indices;
    public double[]? MeshNormals => _data.Normals;
    public double[]? MeshColors => _data.Colors;

    /// <summary>The surface comes from the sibling MaterialComponent.</summary>
    public Material Material => null!;

    public bool IsWorldLocked => true;

    public TRS LocalTransform => default;

    public Matrix4x4 WorldTransform => Owner?.WorldTransform ?? Matrix4x4.Identity;

    public override IWorldElement BuildUI() => new Element();

    public override string ToString() =>
        $"VoxelSector {_key} ({_data.VertexCount} verts, {_data.TriangleCount} tris)";
}
