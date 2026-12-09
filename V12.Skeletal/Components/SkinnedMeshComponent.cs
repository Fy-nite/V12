using System;
using System.Numerics;
using Assimp;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace V12.Skeletal.Components;

/// <summary>
/// One skinned submesh: a reference to a part of the manager's
/// <see cref="SkeletalManagerComponent.Asset"/>. The geometry and bone streams
/// are not saved; <see cref="PartIndex"/> is, so a reloaded world re-fetches the
/// part from the model asset.
///
/// <see cref="SkinnedMeshRendererComponent"/> on the same element draws it.
/// </summary>
[ComponentEntry("RENDER", "Skinned Mesh", SingleInstance = true, SortOrder = 5, Icon = "mesh")]
public class SkinnedMeshComponent : ComponentBase
{
    private SkeletalManagerComponent? _manager;
    private int _partIndex;
    private SkeletalMeshPart? _part;

    /// <summary>The rig this part belongs to. Resolved from the element/parent
    /// when not set explicitly.</summary>
    public SkeletalManagerComponent? Manager
    {
        get => _manager;
        set
        {
            if (ReferenceEquals(_manager, value))
                return;
            _manager = value;
            _part = null;
        }
    }

    /// <summary>Index into <see cref="SkeletalManagerComponent.Asset"/>'s part list.</summary>
    public int PartIndex
    {
        get => _partIndex;
        set
        {
            if (_partIndex == value)
                return;
            _partIndex = value;
            _part = null;
            MarkDirty();
        }
    }

    public SkeletalMeshPart? Part
    {
        get
        {
            EnsurePart();
            return _part;
        }
    }

    public double[] MeshPoints => Part?.Points ?? Array.Empty<double>();
    public double[]? MeshUvs => Part?.Uvs;
    public double[]? MeshNormals => Part?.Normals;
    public double[]? MeshTangents => Part?.Tangents;
    public uint[] Indices => Part?.Indices ?? Array.Empty<uint>();
    public float[] BoneWeights => Part?.BoneWeights ?? Array.Empty<float>();
    public int[] BoneIndices => Part?.BoneIndices ?? Array.Empty<int>();
    public ModelMaterial? Material => Part?.Material;

    public bool IsWorldLocked => true;

    public TRS LocalTransform => default;

    public Matrix4x4 WorldTransform => Owner?.WorldTransform ?? Matrix4x4.Identity;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        EnsurePart();
    }

    public void EnsurePart()
    {
        if (_part is not null)
            return;

        var manager = ResolveManager();
        if (manager is null)
            return;

        _manager = manager;
        var parts = manager.Asset?.Parts;
        if (parts is null || _partIndex < 0 || _partIndex >= parts.Count)
            return;

        _part = parts[_partIndex];
    }

    private SkeletalManagerComponent? ResolveManager()
    {
        if (_manager is not null)
            return _manager;

        for (var current = Owner; current is not null; current = current.Parent)
        {
            if (current.GetComponent<SkeletalManagerComponent>() is { } manager)
                return manager;
        }

        return null;
    }

    public override IWorldElement BuildUI() => new Element();
}
