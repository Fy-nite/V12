using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Material = Assimp.Material;
using V12.Basic;
using V12.Basic.Building;
using V12.Basic.Components;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Mesh colliders (<see cref="MeshShape.Custom"/> bodies built from an
/// element's own triangles) on model geometry. The backend triangle-mesh
/// path is covered by <see cref="PhysicsPackageTests"/>; these tests cover
/// the part the locomotion system owns: finding the mesh on an imported
/// model part, and posing/scaling the body in world space so a nested,
/// scaled part collides where it renders.
/// </summary>
public sealed class MeshColliderTests
{
    /// <summary>
    /// A quad floor built the way <see cref="ModelImporter"/> builds a part
    /// (StaticMesh + MeshRenderer on a child element, under a transformed
    /// root) gets a static mesh collider via one tree call, and a dynamic
    /// ball dropped over the part's far edge — beyond where the unscaled,
    /// local-space quad would reach — lands on it instead of falling
    /// through or landing at the origin.
    /// </summary>
    [Fact]
    public void Ball_LandsOnScaledNestedModelPart()
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);
        root.PhysicsBackend!.Gravity = new Vector3(0f, -10f, 0f);
        root.Initialize();

        var world = new World("MeshCollider") { TickingEnabled = true };

        // Model root at x=10, scaled 2x. The part quad spans local ±2, so in
        // world space it spans x ∈ [6, 14] at y=0.
        var modelRoot = new Element("Model");
        modelRoot.LocalTransform = new TRS(new Vector3(10f, 0f, 0f), Quaternion.Identity, new Vector3(2f));

        var part = new Element("FloorPart");
        part.AddComponent(new StaticMesh(QuadPoints(), QuadIndices()));
        part.AddComponent(new MeshRendererComponent());
        modelRoot.AddChild(part);
        world.AddElement(modelRoot);

        int colliders = modelRoot.AddMeshColliders(PhysicsBodyType.Static);

        Assert.Equal(1, colliders);
        var partCollider = part.GetComponent<ColliderComponent>();
        Assert.NotNull(partCollider);
        Assert.Equal(MeshShape.Custom, partCollider!.Shape);
        // Fallback size came from the part bounds (4x0x4 local).
        Assert.Equal(4f, partCollider.Width, tolerance: 0.001f);
        Assert.Equal(4f, partCollider.Depth, tolerance: 0.001f);
        Assert.NotNull(part.GetComponent<PhysicsBodyComponent>());

        // Dropped at x=13: on the world-scaled quad, off the unscaled one
        // ([8, 12]) and far from the local-space quad at the origin ([-4, 4]
        // scaled, [-2, 2] not).
        var ball = new Element("Ball");
        ball.LocalTransform = new TRS(new Vector3(13f, 4f, 0f));
        ball.AddComponent(new RigidBodyComponent { Mass = 1f, CanSleep = false });
        ball.AddCollider(MeshShape.Sphere, 1f, 1f, 1f);
        var ballBody = new PhysicsBodyComponent
        {
            BodyType = PhysicsBodyType.Dynamic,
            GravityScale = 1f,
        };
        ball.AddComponent(ballBody);
        world.AddElement(ball);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            for (int i = 0; i < 360; i++)
                root.FixedUpdate(1f / 60f);

            Assert.NotNull(ballBody.Body);
            Vector3 pos = ballBody.Body!.Position;
            Assert.True(pos.X is >= 11f and <= 15f,
                $"ball should rest over the scaled part at x≈13, got x={pos.X:F2}");
            Assert.True(pos.Y is >= 0.3f and <= 1.2f,
                $"ball should rest on the quad at y≈0.5, got y={pos.Y:F2}");
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    /// <summary>
    /// A <see cref="MeshColliderComponent"/> on a model root (which has no
    /// mesh itself) grabs the first mesh below it and collides with it at
    /// its rendered place: the part sits under a node offset by (3,0,0) from
    /// a root at x=10, so the quad spans world x ∈ [11, 15]. A ball dropped
    /// at x=14 only lands if the relative transform was baked and the body
    /// posed in world space.
    /// </summary>
    [Fact]
    public void MeshColliderComponent_OnModelRoot_UsesFirstDescendantMesh()
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);
        root.PhysicsBackend!.Gravity = new Vector3(0f, -10f, 0f);
        root.Initialize();

        var world = new World("MeshColliderComponent") { TickingEnabled = true };

        var modelRoot = new Element("Model");
        modelRoot.LocalTransform = new TRS(new Vector3(10f, 0f, 0f));

        var node = new Element("Node");
        node.LocalTransform = new TRS(new Vector3(3f, 0f, 0f));
        modelRoot.AddChild(node);

        var part = new Element("FloorPart");
        var staticMesh = new StaticMesh(QuadPoints(), QuadIndices());
        part.AddComponent(staticMesh);
        node.AddChild(part);
        world.AddElement(modelRoot);

        var meshCollider = modelRoot.AddMeshColliderComponent();
        modelRoot.AddPhysics(PhysicsBodyType.Static);

        Assert.True(meshCollider.TryResolveMesh(out var resolved, out var source));
        Assert.Same(part, source);
        Assert.Same(staticMesh, resolved);
        // No ColliderComponent needed: the mesh collider component alone
        // drives the Custom body.
        Assert.Null(modelRoot.GetComponent<ColliderComponent>());

        var ball = new Element("Ball");
        ball.LocalTransform = new TRS(new Vector3(14f, 4f, 0f));
        ball.AddComponent(new RigidBodyComponent { Mass = 1f, CanSleep = false });
        ball.AddCollider(MeshShape.Sphere, 1f, 1f, 1f);
        var ballBody = new PhysicsBodyComponent { BodyType = PhysicsBodyType.Dynamic, GravityScale = 1f };
        ball.AddComponent(ballBody);
        world.AddElement(ball);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            for (int i = 0; i < 360; i++)
                root.FixedUpdate(1f / 60f);

            Assert.NotNull(ballBody.Body);
            Vector3 pos = ballBody.Body!.Position;
            Assert.True(pos.X is >= 12f and <= 16f,
                $"ball should rest over the descendant part at x≈14, got x={pos.X:F2}");
            Assert.True(pos.Y is >= 0.3f and <= 1.2f,
                $"ball should rest on the quad at y≈0.5, got y={pos.Y:F2}");
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    /// <summary>
    /// Resolution order is literally first-seen: components on the element in
    /// attachment order, then descendants depth-first when enabled.
    /// </summary>
    [Fact]
    public void MeshColliderComponent_ResolvesFirstMeshItSees()
    {
        var element = new Element("E");
        var primitive = new MeshComponent(MeshShape.Box, 1f, 1f, 1f);
        var staticMesh = new StaticMesh(QuadPoints(), QuadIndices());
        element.AddComponent(primitive);
        element.AddComponent(staticMesh);
        var meshCollider = new MeshColliderComponent();
        element.AddComponent(meshCollider);

        Assert.True(meshCollider.TryResolveMesh(out var resolved, out var source));
        Assert.Same(element, source);
        Assert.Same(primitive, resolved);

        // Own mesh wins over descendants even when descendants are included.
        var child = new Element("Child");
        child.AddComponent(new StaticMesh(QuadPoints(), QuadIndices()));
        element.AddChild(child);
        Assert.True(meshCollider.TryResolveMesh(out resolved, out source));
        Assert.Same(primitive, resolved);

        // Without descendants, a meshless element resolves nothing.
        var bare = new Element("Bare");
        bare.AddChild(child);
        var localOnly = new MeshColliderComponent(includeDescendants: false);
        bare.AddComponent(localOnly);
        Assert.False(localOnly.TryResolveMesh(out resolved, out source));
        Assert.Null(resolved);
        Assert.Null(source);
    }

    [Fact]
    public void MeshColliderComponent_RoundTripsThroughWorldML()
    {
        var element = new Element("E");
        // A primitive MeshComponent: its geometry regenerates from the
        // persisted shape/dimensions, unlike raw StaticMesh arrays which
        // deliberately do not serialize (only SourcePath does).
        element.AddComponent(new MeshComponent(MeshShape.Box, 2f, 1f, 2f));
        element.AddComponent(new MeshColliderComponent(isTrigger: true, includeDescendants: false));

        string xml = V12.WorldML.WorldMLSerializer.Serialize(new[] { element }, "Test");
        Assert.Contains("MeshColliderComponent", xml);
        Assert.Contains("IsTrigger=\"True\"", xml);

        var parsed = (Element)new V12.WorldML.WorldMLParser().Parse(xml);
        var roundTrippedElement = Descendants(parsed)
            .First(e => e.GetComponent<MeshColliderComponent>() != null);
        var roundTripped = roundTrippedElement.GetComponent<MeshColliderComponent>();
        Assert.NotNull(roundTripped);
        Assert.True(roundTripped!.IsTrigger);
        Assert.False(roundTripped.IncludeDescendants);
        Assert.True(roundTripped.TryResolveMesh(out _, out var source));
        Assert.Same(roundTrippedElement, source);
    }

    [Fact]
    public void Importer_WithMeshColliderOption_AddsCustomColliderToEveryStaticPart()
    {
        string path = Path.Combine(RepoRoot(), "V12-Samples", "Desk.glb");
        var parent = new Element("Parent");

        var modelRoot = ModelImporter.Import(parent, path,
            new ModelImportOptions { AddMeshColliders = true });

        var parts = Descendants(modelRoot)
            .Where(e => e.GetComponent<StaticMesh>() != null)
            .ToList();
        Assert.NotEmpty(parts);
        Assert.All(parts, part =>
        {
            var collider = part.GetComponent<ColliderComponent>();
            Assert.NotNull(collider);
            Assert.Equal(MeshShape.Custom, collider!.Shape);
            Assert.True(collider.Width > 0f || collider.Depth > 0f,
                "importer should size the fallback from the part bounds");
        });
    }

    [Fact]
    public void Importer_WithoutMeshColliderOption_AddsNoColliders()
    {
        string path = Path.Combine(RepoRoot(), "V12-Samples", "Desk.glb");
        var parent = new Element("Parent");

        var modelRoot = ModelImporter.Import(parent, path);

        Assert.NotEmpty(Descendants(modelRoot)
            .Where(e => e.GetComponent<StaticMesh>() != null));
        Assert.Empty(Descendants(modelRoot)
            .SelectMany(e => e.Components.OfType<ColliderComponent>()));
    }

    /// <summary>
    /// Backend contract: <see cref="PhysicsBodyDesc.MeshScale"/> bakes into
    /// the triangle mesh, so a scaled mesh collider is hit at its scaled
    /// extent, not its authored one.
    /// </summary>
    [Fact]
    public void Backend_MeshScale_BakesIntoCustomShape()
    {
        using var service = new V12.Physics.PhysicsService
        {
            AutoStep = false,
            Gravity = Vector3.Zero,
            MaxSubStep = 1f / 60f,
            MaxSubStepsPerCall = 256,
        };
        service.Initialize(new GameRoot());
        var backend = (IPhysicsBackend)service;

        // Quad spans local x ∈ [-2, 2]; scaled 3x and posed at the origin it
        // spans x ∈ [-6, 6]. A ray at x=5 only hits with the scale applied.
        backend.CreateBody(new PhysicsBodyDesc(
            Vector3.Zero,
            Quaternion.Identity,
            MeshShape.Custom,
            Vector3.One,
            mass: 1f,
            type: PhysicsBodyType.Static)
        {
            Mesh = new QuadMesh(),
            MeshScale = new Vector3(3f, 1f, 3f),
        });

        bool hit = backend.Raycast(new Ray
        {
            Origin = new Vector3(5f, 5f, 0f),
            Direction = new Vector3(0f, -1f, 0f),
            MaxDistance = 20f,
        }, out RaycastHit rayHit);

        Assert.True(hit, "ray at x=5 missed the 3x-scaled quad (unscaled extent is x ∈ [-2, 2])");
        Assert.True(rayHit.Distance is >= 4.9f and <= 5.1f,
            $"expected hit on the y=0 quad, got d={rayHit.Distance:F3}");

        bool miss = backend.Raycast(new Ray
        {
            Origin = new Vector3(7f, 5f, 0f),
            Direction = new Vector3(0f, -1f, 0f),
            MaxDistance = 20f,
        }, out _);
        Assert.False(miss, "ray at x=7 hit past the scaled quad's edge at x=6");
    }

    // Quad in the XZ plane, wound so the front face points +Y (the engine's
    // CCW-from-the-front contract): (0,1,2) has cross((v1-v0),(v2-v0)) = +Y.
    private static double[] QuadPoints() => new double[]
    {
        -2, 0, -2,
        -2, 0,  2,
         2, 0,  2,
         2, 0, -2,
    };

    private static uint[] QuadIndices() => new uint[] { 0, 1, 2, 0, 2, 3 };

    private sealed class QuadMesh : ComponentBase, IMeshRenderable
    {
        public RenderType RenderType => RenderType.Mesh;
        public double[] MeshPoints => QuadPoints();
        public uint[] Indices => QuadIndices();
        public Material Material => null!;
        public bool IsWorldLocked => true;
        public Matrix4x4 WorldTransform => Matrix4x4.Identity;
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
