using System.Runtime.CompilerServices;
using V12.Components;
using V12.Core.Diagnostics;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Skeletal.Components;

namespace V12.Skeletal;

/// <summary>
/// Builds the skinned half of an imported model tree: one manager on the root,
/// then one <see cref="SkinnedMeshComponent"/> + renderer + material per part.
/// Registered with the engine's <see cref="ModelSkeletalBuilders"/> seam so the
/// engine never references this assembly.
/// </summary>
internal sealed class SkeletalModelBuilder : IModelSkeletalBuilder
{
    public static readonly SkeletalModelBuilder Instance = new();

    public bool CanBuild(ModelDocument document) =>
        document.Skeleton is { Parts.Count: > 0 };

    public void Build(
        IWorldElement root,
        ModelDocument document,
        string assetPath,
        ModelImportOptions options)
    {
        var asset = document.Skeleton;
        if (asset is null)
            return;

        using var _zone = V12Profiler.BeginZone("Skeletal.Model.Build", V12Profiler.Colors.World);

        var manager = root.GetComponent<SkeletalManagerComponent>();
        if (manager is null)
        {
            manager = new SkeletalManagerComponent
            {
                SampleRate = options.AnimationSampleRate,
                AutoPlay = options.AutoPlayFirstClip,
                LoopOnLoad = true,
            };
            root.AddComponent(manager);
            manager.AssetPath = assetPath;
        }
        else if (string.IsNullOrWhiteSpace(manager.AssetPath))
        {
            manager.AssetPath = assetPath;
        }

        if (options.AddSkeletalPlayer && root.GetComponent<SkeletalPlayerComponent>() is null)
        {
            root.AddComponent(new SkeletalPlayerComponent
            {
                Manager = manager,
                LoopOnLoad = true,
            });
        }

        for (int index = 0; index < asset.Parts.Count; index++)
        {
            var part = asset.Parts[index];
            var element = new Element(string.IsNullOrWhiteSpace(part.Name) ? $"Part{index}" : part.Name);

            var mesh = new SkinnedMeshComponent
            {
                Manager = manager,
                PartIndex = index,
            };
            element.AddComponent(mesh);
            element.AddComponent(new SkinnedMeshRendererComponent { Mesh = mesh });

            bool triplanar = options.TriplanarFallback && part.Uvs is null;
            var material = MaterialComponent.FromModelMaterial(part.Material, triplanar);
            material.MaterialName = part.Material.Name;
            element.AddComponent(material);

            root.AddChild(element);
        }
    }
}

internal static class SkeletalModelRegistration
{
    [ModuleInitializer]
    internal static void Register() =>
        ModelSkeletalBuilders.Register(SkeletalModelBuilder.Instance);
}
