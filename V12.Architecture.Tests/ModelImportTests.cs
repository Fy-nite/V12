using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Skeletal.Components;
using V12.WorldML;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Model import is a tree build, not a live component: the generated parts are
/// ordinary persistent elements with a source reference, and ModelInstance is
/// only provenance. These tests cover the static and skinned shapes plus the
/// WorldML round-trip.
/// </summary>
public sealed class ModelImportTests
{
    [Fact]
    public void MeshRendererAlias_AttributeIsVisible()
    {
        var aliases = typeof(MeshRendererComponent)
            .GetCustomAttributes(typeof(ComponentAliasAttribute), inherit: false);

        Assert.Contains(aliases, a => a is ComponentAliasAttribute alias && alias.Name == "MeshRenderer");
    }

    [Fact]
    public void LegacyMeshRendererName_ResolvesToMeshRendererComponent()
    {
        const string xml = """
            <World name="T">
              <Element name="E">
                <Component type="MeshComponent" Shape="Box" />
                <Component type="MeshRenderer" MeshTargetName="Mesh" />
              </Element>
            </World>
            """;

        var world = (Element)new WorldMLParser().Parse(xml);
        var element = world.FindChildByName("E");
        Assert.NotNull(element);
        Assert.NotNull(element!.GetComponent<MeshRendererComponent>());
    }

    [Fact]
    public void DeskImport_BuildsStaticPartsWithSourceRefs()
    {
        string path = Path.Combine(RepoRoot(), "V12-Samples", "Desk.glb");
        var parent = new Element("Parent");

        ModelImporter.Import(parent, path);

        var root = Assert.Single(parent.Children);
        Assert.NotNull(root.GetComponent<ModelInstance>());

        var meshes = Descendants(root).SelectMany(e => e.Components.OfType<StaticMesh>()).ToList();
        Assert.NotEmpty(meshes);

        foreach (var mesh in meshes)
        {
            Assert.Equal(path, mesh.SourcePath);
            Assert.True(mesh.PartIndex >= 0);
            Assert.NotEmpty(mesh.MeshPoints);
            Assert.NotNull(root.GetComponent<ModelInstance>());
            Assert.NotNull(mesh.Owner?.GetComponent<MeshRendererComponent>());
            Assert.NotNull(mesh.Owner?.GetComponent<MaterialComponent>());
        }

        Assert.Empty(Descendants(root).SelectMany(e => e.Components.OfType<NonPersistentComponent>()));

        // The metadata descriptor owns nothing: deleting it leaves the tree.
        root.RemoveComponent(root.GetComponent<ModelInstance>()!);
        Assert.NotEmpty(Descendants(root).SelectMany(e => e.Components.OfType<StaticMesh>()));
    }

    [Fact]
    public void DeskImport_RendersThroughTheRendererComponent()
    {
        string path = Path.Combine(RepoRoot(), "V12-Samples", "Desk.glb");
        var root = new GameRoot();
        var world = new World("Import") { TickingEnabled = false };
        root.Worlds.Add(world);
        root.SelectWorld(world);

        var parent = new Element("Parent");
        world.AddElement(parent);
        ModelImporter.Import(parent, path);

        root.Initialize();

        var draws = root.BuildRenderPacket().Meshes
            .Where(draw => draw.Mesh is not null && draw.ElementId != parent.Id)
            .ToList();

        Assert.NotEmpty(draws);
        Assert.All(draws, draw => Assert.NotEmpty(draw.Mesh!.MeshPoints));
    }

    [Fact]
    public void DeskImport_RoundTripsThroughWorldML_AndReloadsGeometry()
    {
        string path = Path.Combine(RepoRoot(), "V12-Samples", "Desk.glb");
        var parent = new Element("Parent");
        ModelImporter.Import(parent, path);

        string xml = WorldMLSerializer.Serialize(new[] { parent }, "Test");
        Assert.Contains("type=\"StaticMesh\"", xml);
        Assert.Contains("SourcePath=", xml);
        Assert.Contains("type=\"MeshRendererComponent\"", xml);

        var parsed = (Element)new WorldMLParser().Parse(xml);
        var mesh = Descendants(parsed).SelectMany(e => e.Components.OfType<StaticMesh>()).First();
        Assert.Equal(path, mesh.SourcePath);
        Assert.True(mesh.PartIndex >= 0);
        Assert.NotEmpty(mesh.MeshPoints);

        // The generated tree is real scene content, not a transient import.
        Assert.Empty(Descendants(parsed).SelectMany(e => e.Components.OfType<NonPersistentComponent>()));
    }

    [Fact]
    public void CesiumManImport_BuildsSkinnedTree()
    {
        string path = Path.Combine(RepoRoot(), "V12-Samples", "SkinnedCharacter", "Assets", "CesiumMan.glb");
        var parent = new Element("Parent");

        ModelImporter.Import(parent, path);

        var root = Assert.Single(parent.Children);
        var manager = Assert.IsType<SkeletalManagerComponent>(root.GetComponent<SkeletalManagerComponent>());
        Assert.NotNull(manager.Asset);
        Assert.True(manager.Asset!.BoneCount > 0);
        Assert.NotEmpty(manager.Asset.Parts);

        var parts = Descendants(root)
            .SelectMany(e => e.Components.OfType<SkinnedMeshComponent>())
            .ToList();

        Assert.NotEmpty(parts);
        foreach (var part in parts)
        {
            Assert.NotNull(part.Part);
            Assert.NotEmpty(part.BoneWeights);
            Assert.NotEmpty(part.BoneIndices);
            Assert.NotNull(part.Owner?.GetComponent<SkinnedMeshRendererComponent>());
            Assert.NotNull(part.Owner?.GetComponent<MaterialComponent>());
        }

        var renderer = parts[0].Owner!.GetComponent<SkinnedMeshRendererComponent>()!;
        Assert.Equal(manager.Owner!.Id, renderer.SkeletonId);
        Assert.Equal(manager.BoneParents.Length, renderer.BoneParents.Length);
    }

    [Fact]
    public void CesiumManImport_TreeSurvivesSerialization()
    {
        string path = Path.Combine(RepoRoot(), "V12-Samples", "SkinnedCharacter", "Assets", "CesiumMan.glb");
        var parent = new Element("Parent");
        ModelImporter.Import(parent, path);

        string xml = WorldMLSerializer.Serialize(new[] { parent }, "Test");
        Assert.Contains("type=\"SkeletalManagerComponent\"", xml);
        Assert.Contains("type=\"SkinnedMeshComponent\"", xml);
        Assert.Contains("type=\"SkinnedMeshRendererComponent\"", xml);
        Assert.DoesNotContain("MeshPoints=", xml);

        var parsed = (Element)new WorldMLParser().Parse(xml);
        var manager = Descendants(parsed)
            .SelectMany(e => e.Components.OfType<SkeletalManagerComponent>())
            .First();
        Assert.NotNull(manager.Asset);

        var part = Descendants(parsed)
            .SelectMany(e => e.Components.OfType<SkinnedMeshComponent>())
            .First();
        Assert.NotNull(part.Part);
        Assert.NotEmpty(part.MeshPoints);
    }

    private static IEnumerable<IWorldElement> Descendants(IWorldElement element)
    {
        yield return element;
        foreach (var child in element.Children)
            foreach (var descendant in Descendants(child))
                yield return descendant;
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "V12-Monorepo.slnx")))
            directory = directory.Parent;

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not find the V12-Monorepo root.");
    }
}
