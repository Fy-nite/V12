using System.Numerics;
using Material = Assimp.Material;
using V12.Basic;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using V12.Gravity.Components;
using V12.Voxel;
using V12.Voxel.Components;
using V12.Voxel.Physics;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The claim the collision package exists for: a physics character body can
/// stand on streamed, deformable voxel terrain under point gravity. These tests
/// use the real Bepu backend and the real component stack, with no renderer.
/// </summary>
public sealed class VoxelCollisionTests
{
    /// <summary>
    /// Bepu meshes are one-sided. The engine's mesh contract is CCW as seen from
    /// the front, so the backend must convert the winding or every terrain
    /// collider faces inward and nothing lands. This is the regression test for
    /// that conversion.
    /// </summary>
    [Fact]
    public void A_VoxelChunkMesh_IsRaycastableAsAStaticBody()
    {
        var settings = new VoxelPlanetSettings
        {
            Radius = 20f,
            VoxelSize = 1f,
            ChunkCells = 8,
            Seed = 1207,
            NoiseAmplitude = 0f,
            CrustThickness = 2f,
        };

        var terrain = new VoxelTerrain(settings);
        var key = new VoxelChunkKey(0, 2, 0);
        VoxelMeshData data = terrain.BuildChunkMesh(key);

        Assert.True(data.TriangleCount > 0, "chunk mesh is empty");

        Vector3 centroid = (
            Vec(data, data.Indices[0]) +
            Vec(data, data.Indices[1]) +
            Vec(data, data.Indices[2])) / 3f;

        using var physics = new V12.Physics.PhysicsService { AutoStep = false, Gravity = Vector3.Zero };
        physics.Initialize(new GameRoot());
        var backend = (IPhysicsBackend)physics;

        backend.CreateBody(new PhysicsBodyDesc(
            new Vector3(0f, 16f, 0f),
            Quaternion.Identity,
            MeshShape.Custom,
            Vector3.One,
            mass: 1f,
            type: PhysicsBodyType.Static)
        {
            Mesh = new ChunkMeshPayload(data),
        });

        Vector3 worldCentroid = centroid + new Vector3(0f, 16f, 0f);

        bool down = backend.Raycast(new Ray
        {
            Origin = worldCentroid + new Vector3(0f, 10f, 0f),
            Direction = new Vector3(0f, -1f, 0f),
            MaxDistance = 30f,
        }, out RaycastHit downHit);

        bool up = backend.Raycast(new Ray
        {
            Origin = worldCentroid - new Vector3(0f, 10f, 0f),
            Direction = new Vector3(0f, 1f, 0f),
            MaxDistance = 30f,
        }, out _);

        Assert.True(down, $"ray from above missed the chunk mesh (d={downHit.Distance:F2})");
        Assert.False(up, "ray from inside the planet hit the back face");
    }

    [Fact]
    public void CharacterBody_LandsAndStands_OnVoxelTerrain()
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);

        // The sample replaces world-down gravity with the planet's point mass.
        root.PhysicsBackend!.Gravity = Vector3.Zero;
        root.Initialize();

        var world = new World("Voxel") { TickingEnabled = true };

        var planetElement = new Element("Planet");
        var planet = new VoxelPlanetComponent
        {
            Radius = 20f,
            VoxelSize = 1f,
            ChunkCells = 8,
            NoiseAmplitude = 0f,
            CrustThickness = 2f,
            DetailDistance = 16f,
            ViewDistance = 48f,
            MaxLoadedChunks = 512,
            ChunksPerTick = 64,
            SelectionInterval = 0.05f,
            AutoViewpoint = false,
            Focus = new Vector3(0f, 20f, 0f),
        };

        planetElement.AddComponent(planet);
        var collider = new VoxelColliderComponent
        {
            CollisionRadius = 12f,
            BodiesPerTick = 16,
        };
        planetElement.AddComponent(collider);
        planetElement.AddComponent(new GravitySourceComponent
        {
            Mu = 9.81f * 20f * 20f,
            SurfaceRadius = 20f,
        });
        world.AddElement(planetElement);

        var playerElement = new Element("Player");
        playerElement.LocalTransform = new TRS(new Vector3(0f, 25f, 0f));
        playerElement.AddComponent(new RigidBodyComponent
        {
            Mass = 75f,
            GravityScale = 1f,
            CanSleep = false,
        });
        playerElement.AddComponent(new ColliderComponent(MeshShape.Capsule, 0.7f, 1.8f, 0.7f));
        var bodyComponent = new PhysicsBodyComponent
        {
            BodyType = PhysicsBodyType.Character,
            GravityScale = 1f,
            LockRotation = true,
            GroundProbeDistance = 1.2f,
        };
        playerElement.AddComponent(bodyComponent);
        world.AddElement(playerElement);

        var session = root.WorldManager.OpenWorld(world, focus: true);

        for (int i = 0; i < 900; i++)
            root.FixedUpdate(1f / 60f);

        Assert.NotNull(bodyComponent.Body);

        float y = bodyComponent.Body!.Position.Y;

        Assert.True(planet.ChunkCount > 0, "planet streamed chunks");
        Assert.True(planet.SectorCount > 0, "planet merged sectors");
        Assert.True(collider.BodyCount > 0, "near chunks produced static collision bodies");
        Assert.True(y < 23f, $"player fell to the surface (y={y:F2})");
        Assert.True(y > 19f, $"player did not fall through the planet (y={y:F2})");
        Assert.True(bodyComponent.Body.IsOnFloor, $"player is standing on terrain (y={y:F2})");

        root.CloseWorld(session);
    }

    /// <summary>
    /// XR has no current world camera: the renderer's headset camera is a host
    /// node, and <c>PlayerViewRigComponent</c> clears <c>IsCurrent</c> on the
    /// desktop camera while a headset owns the view. The planet used to keep its
    /// startup shell in that case, so LOD and colliders stayed hundreds of
    /// metres away from the player and the player fell through the terrain.
    /// The viewpoint must follow the player itself.
    /// </summary>
    [Fact]
    public void Planet_FollowsThePlayer_WhenNoCameraIsCurrent()
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);
        root.PhysicsBackend!.Gravity = Vector3.Zero;
        root.Initialize();

        var world = new World("XrVoxel") { TickingEnabled = true };

        var planetElement = new Element("Planet");
        var planet = new VoxelPlanetComponent
        {
            Radius = 20f,
            VoxelSize = 1f,
            ChunkCells = 8,
            NoiseAmplitude = 0f,
            CrustThickness = 2f,
            DetailDistance = 16f,
            ViewDistance = 48f,
            MaxLoadedChunks = 512,
            ChunksPerTick = 64,
            SelectionInterval = 0.05f,
            AutoViewpoint = true,
        };
        planetElement.AddComponent(planet);
        var collider = new VoxelColliderComponent
        {
            CollisionRadius = 12f,
            BodiesPerTick = 16,
        };
        planetElement.AddComponent(collider);
        planetElement.AddComponent(new GravitySourceComponent
        {
            Mu = 9.81f * 20f * 20f,
            SurfaceRadius = 20f,
        });
        world.AddElement(planetElement);

        // XR player tree: no CameraComponent anywhere, the rig root and the
        // tracked head are the only things that know where the player is.
        var playerElement = new Element("Player");
        playerElement.LocalTransform = new TRS(new Vector3(0f, 25f, 0f));
        playerElement.AddComponent(new RigidBodyComponent
        {
            Mass = 75f,
            GravityScale = 1f,
            CanSleep = false,
        });
        playerElement.AddComponent(new ColliderComponent(MeshShape.Capsule, 0.7f, 1.8f, 0.7f));
        playerElement.AddComponent(new PhysicsBodyComponent
        {
            BodyType = PhysicsBodyType.Character,
            GravityScale = 1f,
            LockRotation = true,
            GroundProbeDistance = 1.2f,
        });

        var xrRoot = new Element("XRRig");
        xrRoot.AddComponent(new XRRootComponent());
        var head = new Element("Head");
        head.AddComponent(new XRHeadComponent());
        head.LocalTransform = new TRS(new Vector3(0f, 1.6f, 0f));
        xrRoot.AddChild(head);
        playerElement.AddChild(xrRoot);
        world.AddElement(playerElement);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            for (int i = 0; i < 400; i++)
                root.FixedUpdate(1f / 60f);

            Assert.Null(world.FindElementWithComponentRecursive<CameraComponent>());

            // The planet sits at the origin, so planet-local and world space
            // agree for this scene.
            Vector3 playerLocal = playerElement.LocalTransform.Position;
            float distance = Vector3.Distance(planet.Viewpoint, playerLocal);

            Assert.True(distance < 5f,
                $"viewpoint should follow the player, d={distance:F2}, " +
                $"view={planet.Viewpoint}, player={playerLocal}");
            Assert.True(planet.ChunkCount > 0, "planet streamed chunks around the player");
            Assert.True(collider.BodyCount > 0,
                "near chunks produced colliders without a current camera");
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    /// <summary>
    /// The camera still wins when there is one: the player fallback is only for
    /// worlds where nothing marks a current camera (XR).
    /// </summary>
    [Fact]
    public void Planet_FollowsTheCurrentCamera_BeforeThePlayer()
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);
        root.PhysicsBackend!.Gravity = Vector3.Zero;
        root.Initialize();

        var world = new World("CameraVoxel") { TickingEnabled = true };

        var planetElement = new Element("Planet");
        var planet = new VoxelPlanetComponent
        {
            Radius = 20f,
            VoxelSize = 1f,
            ChunkCells = 8,
            NoiseAmplitude = 0f,
            CrustThickness = 2f,
            DetailDistance = 16f,
            ViewDistance = 48f,
            MaxLoadedChunks = 512,
            ChunksPerTick = 64,
            SelectionInterval = 0.05f,
        };
        planetElement.AddComponent(planet);
        world.AddElement(planetElement);

        var player = new Element("Player");
        player.LocalTransform = new TRS(new Vector3(0f, 25f, 0f));
        world.AddElement(player);

        var camera = new Element("Spectator");
        camera.LocalTransform = new TRS(new Vector3(12f, 20f, 0f));
        camera.AddComponent(new CameraComponent { IsCurrent = true });
        world.AddElement(camera);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            for (int i = 0; i < 30; i++)
                root.FixedUpdate(1f / 60f);

            float distance = Vector3.Distance(planet.Viewpoint, camera.LocalTransform.Position);
            Assert.True(distance < 2f,
                $"viewpoint should follow the current camera, d={distance:F2}, view={planet.Viewpoint}");
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    private static Vector3 Vec(VoxelMeshData data, uint index) => new(
        (float)data.Positions[index * 3],
        (float)data.Positions[index * 3 + 1],
        (float)data.Positions[index * 3 + 2]);

    private sealed class ChunkMeshPayload : ComponentBase, IMeshRenderable
    {
        private readonly VoxelMeshData _data;

        public ChunkMeshPayload(VoxelMeshData data) => _data = data;

        public RenderType RenderType => RenderType.Mesh;
        public double[] MeshPoints => _data.Positions;
        public uint[] Indices => _data.Indices;
        public Material Material => null!;
        public bool IsWorldLocked => true;
        public Matrix4x4 WorldTransform => Matrix4x4.Identity;
    }
}
