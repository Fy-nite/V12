using System;
using System.Numerics;
using Assimp;
using MongoDB.Bson.Serialization.Attributes;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace V12.Skeletal.Components;

/// <summary>
/// Draws the <see cref="SkinnedMeshComponent"/> on the same element using the
/// pose published by its <see cref="SkeletalManagerComponent"/>. Geometry and
/// bone data live on the mesh component; this is the render contract link.
/// </summary>
[ComponentEntry("RENDER", "Skinned Mesh Renderer", SingleInstance = true, SortOrder = 2, Icon = "layer-group")]
public class SkinnedMeshRendererComponent : ComponentBase, ISkinnedMeshRenderable
{
    private SkinnedMeshComponent? _mesh;

    /// <summary>Name of the mesh component to draw. Set automatically when
    /// <see cref="Mesh"/> is assigned.</summary>
    public string? MeshTargetName { get; set; }

    [BsonIgnore]
    public SkinnedMeshComponent? Mesh
    {
        get => _mesh ?? ResolveMesh();
        set
        {
            _mesh = value;
            if (value is IComponent comp && !string.IsNullOrEmpty(comp.Name))
                MeshTargetName = comp.Name;
        }
    }

    private SkinnedMeshComponent? ResolveMesh()
    {
        if (_mesh is not null)
            return _mesh;

        var owner = Owner;
        if (owner is null)
            return null;

        SkinnedMeshComponent? fallback = null;
        foreach (var comp in owner.Components)
        {
            if (comp is not SkinnedMeshComponent mesh)
                continue;

            if (!string.IsNullOrEmpty(MeshTargetName)
                && string.Equals(comp.Name, MeshTargetName, StringComparison.OrdinalIgnoreCase))
            {
                _mesh = mesh;
                mesh.EnsurePart();
                return mesh;
            }

            fallback ??= mesh;
        }

        _mesh = fallback;
        _mesh?.EnsurePart();
        return _mesh;
    }

    public override void OnAttach(IWorldElement element)
    {
        base.OnAttach(element);
        _ = Mesh;
    }

    public double[] MeshPoints => Mesh?.MeshPoints ?? Array.Empty<double>();
    public uint[] Indices => Mesh?.Indices ?? Array.Empty<uint>();
    public double[]? MeshUvs => Mesh?.MeshUvs;
    public double[]? MeshNormals => Mesh?.MeshNormals;
    public double[]? MeshTangents => Mesh?.MeshTangents;
    public Material Material { get; set; } = new();
    public RenderType RenderType => RenderType.Mesh;
    public bool IsWorldLocked => true;
    public TRS LocalTransform => default;
    public Matrix4x4 WorldTransform => Owner?.WorldTransform ?? Matrix4x4.Identity;

    public long SkeletonId => Mesh?.Manager?.Owner?.Id ?? 0;
    public Matrix4x4 SkeletonWorld => Mesh?.Manager?.Owner?.WorldTransform ?? Matrix4x4.Identity;
    public int[] BoneParents => Mesh?.Manager?.BoneParents ?? Array.Empty<int>();
    public Matrix4x4[] BoneLocals => Mesh?.Manager?.BoneLocals ?? Array.Empty<Matrix4x4>();
    public Matrix4x4[] InverseBindPoses => Mesh?.Manager?.InverseBindPoses ?? Array.Empty<Matrix4x4>();
    public float[] BoneWeights => Mesh?.BoneWeights ?? Array.Empty<float>();
    public int[] BoneIndices => Mesh?.BoneIndices ?? Array.Empty<int>();

    public override IWorldElement BuildUI() => new Element();
}
