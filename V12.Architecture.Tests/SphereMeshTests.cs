using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Core.UI;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class SphereMeshTests
{
    [Fact]
    public void SphereMesh_BuildsOutwardFacingSubdividedUVSphere()
    {
        var mesh = new SphereMesh { Radius = 2f, Stacks = 8, Slices = 12 };

        int vertexCount = (8 + 1) * (12 + 1);
        int triangleCount = (8 - 1) * 12 * 2;
        Assert.Equal(vertexCount * 3, mesh.MeshPoints.Length);
        Assert.Equal(vertexCount * 2, mesh.MeshUvs!.Length);
        Assert.Equal(vertexCount * 3, mesh.MeshNormals!.Length);
        Assert.Equal(triangleCount * 3, mesh.Indices.Length);

        var points = mesh.MeshPoints;
        var normals = mesh.MeshNormals!;
        for (int i = 0; i < vertexCount; i++)
        {
            var p = new Vector3((float)points[i * 3], (float)points[i * 3 + 1], (float)points[i * 3 + 2]);
            Assert.InRange(p.Length(), 1.999f, 2.001f);
            var n = new Vector3((float)normals[i * 3], (float)normals[i * 3 + 1], (float)normals[i * 3 + 2]);
            Assert.InRange(n.Length(), 0.999f, 1.001f);
            Assert.True(Vector3.Dot(Vector3.Normalize(p), n) > 0.999f);
        }

        for (int t = 0; t < triangleCount; t++)
        {
            var a = Point(points, mesh.Indices[t * 3]);
            var b = Point(points, mesh.Indices[t * 3 + 1]);
            var c = Point(points, mesh.Indices[t * 3 + 2]);
            var faceNormal = Vector3.Cross(b - a, c - a);
            Assert.True(faceNormal.LengthSquared() > 1e-8f, $"triangle {t} is degenerate");
            Assert.True(Vector3.Dot(faceNormal, (a + b + c) / 3f) > 0f,
                $"triangle {t} is wound inward");
        }
    }

    [Fact]
    public void SphereMesh_SubdivisionAndRadiusChanges_RebuildGeometry()
    {
        var mesh = new SphereMesh { Radius = 1f, Stacks = 6, Slices = 8 };
        var points = mesh.MeshPoints;
        var indices = mesh.Indices;
        Assert.Equal((6 - 1) * 8 * 6, indices.Length);

        mesh.Stacks = 10;
        mesh.Slices = 14;
        mesh.Radius = 3f;

        Assert.NotSame(points, mesh.MeshPoints);
        Assert.NotSame(indices, mesh.Indices);
        Assert.Equal((10 + 1) * (14 + 1) * 3, mesh.MeshPoints.Length);
        Assert.Equal((10 - 1) * 14 * 6, mesh.Indices.Length);
        Assert.Equal(3f, (float)mesh.MeshPoints[1], 4);
    }

    [Fact]
    public void SphereMesh_ClampsUnsafeParameters()
    {
        var mesh = new SphereMesh { Radius = -5f, Stacks = 0, Slices = 0 };

        Assert.True(mesh.Radius > 0f);
        Assert.Equal(2, mesh.Stacks);
        Assert.Equal(3, mesh.Slices);
        // Two stacks degenerate to a bipyramid; it must still produce a
        // valid non-empty closed surface.
        Assert.Equal(6 * 3, mesh.Indices.Length);
    }

    public static IEnumerable<object[]> MeshComponents()
    {
        yield return new object[] { new BoxMesh() };
        yield return new object[] { new CylinderMesh() };
        yield return new object[] { new ConeMesh() };
        yield return new object[] { new QuadMesh() };
        yield return new object[] { new TorusSegmentMesh() };
        yield return new object[] { new SphereMesh() };
        yield return new object[] { new StaticMesh(new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, new uint[] { 0, 1, 2 }) };
        yield return new object[] { new MeshComponent() };
    }

    [Theory]
    [MemberData(nameof(MeshComponents))]
    public void EveryMeshComponent_InspectorHasWorkingSetupButton(ComponentBase mesh)
    {
        var element = new Element("MeshHost");
        element.AddComponent(mesh);

        var inspector = new RecordingInspector();
        mesh.BuildInspector(inspector);

        var button = Assert.Single(inspector.Buttons, b => b.Label == MeshRendererSetup.ButtonLabel);

        // Clicking twice must stay idempotent: one renderer, one material and
        // the renderer targeting this mesh component.
        button.Action();
        button.Action();

        var renderer = Assert.Single(element.GetComponents<MeshRendererComponent>());
        Assert.Single(element.GetComponents<MaterialComponent>());
        Assert.Same(mesh, renderer.Mesh);
        Assert.False(string.IsNullOrWhiteSpace(mesh.Name));
        Assert.Equal(mesh.Name, renderer.MeshTargetName);

        var renderables = new List<IMeshRenderable>();
        foreach (var component in element.Components)
            if (component is IMeshRenderable m) renderables.Add(m);
        Assert.Contains(renderer, renderables);
    }

    [Fact]
    public void SetupMeshRenderer_ReusesMaterialAndTargetsClickedMesh()
    {
        var element = new Element("TwoMeshes");
        var material = new MaterialComponent { R = 0.25f, G = 0.5f, B = 0.75f };
        var first = new BoxMesh { Size = new Vector3(2f, 1f, 1f) };
        var second = new SphereMesh { Radius = 1f };
        element.AddComponent(material);
        element.AddComponent(first);
        element.AddComponent(second);

        MeshRendererSetup.Setup(first);
        var renderer = MeshRendererSetup.Setup(second);

        Assert.Same(material, Assert.Single(element.GetComponents<MaterialComponent>()));
        Assert.Same(renderer, Assert.Single(element.GetComponents<MeshRendererComponent>()));
        Assert.Same(second, renderer.Mesh);
        Assert.Equal(second.Name, renderer.MeshTargetName);
        Assert.NotEqual(first.Name, second.Name);
    }

    [Fact]
    public void SetupMeshRenderer_DoesNotDoubleSubmitMesh()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("Setup");
        var element = new Element("Ball");
        var mesh = new SphereMesh { Radius = 1f, Stacks = 6, Slices = 10 };
        element.AddComponent(mesh);
        world.AddElement(element);
        root.Initialize();

        // Before setup the raw mesh is drawable on its own.
        Assert.Single(root.BuildRenderPacket().Meshes, m => m.ElementId == element.Id);

        MeshRendererSetup.Setup(mesh);

        // After setup the renderer is the single draw entry, not renderer + mesh.
        Assert.Single(root.BuildRenderPacket().Meshes, m => m.ElementId == element.Id);
        Assert.Single(root.GetAllRenderablesWithViewports(), r => r.Element.Id == element.Id);
    }

    private static Vector3 Point(double[] points, uint index)
    {
        int i = (int)index * 3;
        return new Vector3((float)points[i], (float)points[i + 1], (float)points[i + 2]);
    }

    private sealed class RecordingInspector : IInspector
    {
        public readonly List<(string Label, Action Action)> Buttons = new();

        public void Button(string label, Action action) => Buttons.Add((label, action));
        public void Action(string label, Action action) => Button(label, action);

        public void Bool(string label, Func<bool> getter, Action<bool> setter) { }
        public void Int(string label, Func<int> getter, Action<int> setter) { }
        public void Float(string label, Func<float> getter, Action<float> setter) { }
        public void String(string label, Func<string> getter, Action<string> setter) { }
        public void Vector2(string label, Func<object> getter, Action<object> setter) { }
        public void Vector3(string label, Func<object> getter, Action<object> setter) { }
        public void Color(string label, Func<object> getter, Action<object> setter) { }
        public void Enum<T>(string label, Func<T> getter, Action<T> setter) where T : struct, Enum { }
        public void Asset<T>(string label, Func<T> getter, Action<T> setter) where T : class { }
        public void Entity(string label, Func<object> getter, Action<object> setter) { }
        public void Section(string title) { }
        public void Separator() { }
        public void Indent() { }
        public void Unindent() { }
        public void SameLine() { }
        public void Spacing() { }
        public void Foldout(string label, Func<bool> getter, Action<bool> setter) { }
        public void TreeNode(string label) { }
        public void TabBar(string label) { }
        public void CollapsingHeader(string label) { }
        public void HelpBox(string message) { }
        public void Warning(string message) { }
        public void Error(string message) { }
        public void Tooltip(string text) { }
        public void ReadOnly(string label, object value) { }
        public void Disabled(string label, bool disabled) { }
        public void Command(string label, string command) { }
        public void ContextMenu(string label) { }
        public void List<T>(string label, Func<List<T>> getter, Action<List<T>> setter) { }
        public void Array<T>(string label, Func<T[]> getter, Action<T[]> setter) { }
        public void Dictionary<K, V>(string label, Func<Dictionary<K, V>> getter, Action<Dictionary<K, V>> setter) { }
        public void ComponentReference(string label, Func<object> getter, Action<object> setter) { }
        public void WorldReference(string label, Func<object> getter, Action<object> setter) { }
        public void ObjectIRField(string label, Func<object> getter, Action<object> setter) { }
        public void NetworkState(string label, Func<object> getter, Action<object> setter) { }
        public void ReplicationFlags(string label, Func<object> getter, Action<object> setter) { }
    }
}
