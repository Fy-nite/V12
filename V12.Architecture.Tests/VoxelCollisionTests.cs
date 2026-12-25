using System.Numerics;
using Material = Assimp.Material;
using V12.Basic;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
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

    /// <summary>
    /// A dropped host frame must not starve the chunks under the player. The
    /// initial fill used to dispatch the whole coarse LOD shell before any
    /// level-0 chunk, so the ground under the spawn point streamed in seconds
    /// late and the character fell through the planet. A low frame rate made the
    /// window much longer, which is how it showed up in game. The fill is
    /// nearest-first now, so the ground arrives in the first frames even at
    /// 0.5 s and 1 s host frames.
    /// </summary>
    [Theory]
    [InlineData(0.5f, 30)]
    [InlineData(1.0f, 60)]
    public void Player_Lands_WhenTheHostDropsFrames(float frameDelta, int frameCount)
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);
        root.PhysicsBackend!.Gravity = Vector3.Zero;
        root.Initialize();

        var world = new World("VoxelLowFps") { TickingEnabled = true };

        // The shipped sample's scale and streaming budgets.
        var planetElement = new Element("Planet");
        var planet = new VoxelPlanetComponent
        {
            Radius = 500f,
            VoxelSize = 1f,
            ChunkCells = 16,
            Seed = 1207,
            NoiseAmplitude = 12f,
            NoiseFrequency = 0.03f,
            NoiseOctaves = 3,
            CrustThickness = 8f,
            DetailDistance = 64f,
            ViewDistance = 600f,
            MaxLoadedChunks = 4000,
            ChunksPerTick = 12,
            SelectionInterval = 0.15f,
            SectorMerging = true,
            SectorChunks = 4,
            SectorsPerTick = 4,
            ThreadedMeshing = true,
        };
        planetElement.AddComponent(planet);
        var collider = new VoxelColliderComponent
        {
            CollisionRadius = 48f,
            BodiesPerTick = 3,
        };
        planetElement.AddComponent(collider);
        planetElement.AddComponent(new GravitySourceComponent
        {
            Mu = 2452500f,
            SurfaceRadius = 500f,
            SphereOfInfluence = 5000f,
        });
        world.AddElement(planetElement);

        var playerElement = new Element("Player");
        playerElement.LocalTransform = new TRS(new Vector3(0f, 515f, 0f));
        playerElement.AddComponent(new RigidBodyComponent
        {
            Mass = 75f,
            GravityScale = 1f,
            LinearDamping = 0.05f,
            AngularDamping = 0.05f,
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
        var camera = new Element("DesktopCamera");
        camera.AddComponent(new CameraComponent { IsCurrent = true });
        playerElement.AddChild(camera);
        world.AddElement(playerElement);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            // 0.5 s and 1 s host frames: real time is clamped to eight fixed
            // steps per frame, so streaming gets one burst per frame and the
            // player keeps falling in simulated time.
            for (int i = 0; i < frameCount; i++)
                root.Update(frameDelta);

            Assert.NotNull(bodyComponent.Body);
            float y = bodyComponent.Body!.Position.Y;

            Assert.True(collider.BodyCount > 0, "near chunks produced static bodies");
            Assert.True(y > 500f, $"player fell through the planet (y={y:F2})");
            Assert.True(bodyComponent.Body.IsOnFloor, $"player is standing on terrain (y={y:F2})");
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    /// <summary>
    /// A focus anchor (a vehicle) keeps level-0 chunks and static colliders under
    /// itself while the main viewpoint is far away. Without it the car sits on a
    /// coarse ring with no collider and falls through the planet.
    /// </summary>
    [Fact]
    public void Planet_KeepsDetailAndColliders_UnderAFocusAnchor()
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);
        root.PhysicsBackend!.Gravity = Vector3.Zero;
        root.Initialize();

        var world = new World("VoxelAnchor") { TickingEnabled = true };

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
            // The camera/spectator is far from the vehicle, so the main view
            // alone would leave only coarse chunks over the vehicle.
            AutoViewpoint = false,
            Focus = new Vector3(150f, 0f, 0f),
            AnchorScanInterval = 0.1f,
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

        var vehicleElement = new Element("Vehicle");
        vehicleElement.LocalTransform = new TRS(new Vector3(0f, 25f, 0f));
        vehicleElement.AddComponent(new RigidBodyComponent
        {
            Mass = 75f,
            GravityScale = 1f,
            CanSleep = false,
        });
        vehicleElement.AddComponent(new ColliderComponent(MeshShape.Capsule, 0.7f, 1.8f, 0.7f));
        var bodyComponent = new PhysicsBodyComponent
        {
            BodyType = PhysicsBodyType.Character,
            GravityScale = 1f,
            LockRotation = true,
            GroundProbeDistance = 1.2f,
        };
        vehicleElement.AddComponent(bodyComponent);
        vehicleElement.AddComponent(new VoxelFocusAnchorComponent { Radius = 12f });
        world.AddElement(vehicleElement);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            for (int i = 0; i < 400; i++)
                root.FixedUpdate(1f / 60f);

            Assert.NotNull(bodyComponent.Body);
            Vector3 anchor = vehicleElement.WorldTransform.Translation;

            int level0NearAnchor = 0;
            foreach (VoxelChunkKey key in planet.GetLoadedChunkKeys())
            {
                if (key.Level != 0)
                    continue;

                float size = key.Size(planet.Terrain!.Settings);
                Vector3 center = key.Origin(planet.Terrain.Settings) + new Vector3(size * 0.5f);
                if (Vector3.Distance(center, anchor) <= 16f)
                    level0NearAnchor++;
            }

            Assert.True(level0NearAnchor > 0,
                "focus anchor streamed level-0 chunks around the vehicle");
            Assert.True(collider.BodyCount > 0,
                "focus anchor produced static colliders around the vehicle");
            Assert.True(bodyComponent.Body!.Position.Y > 18f,
                $"vehicle fell through the planet (y={bodyComponent.Body.Position.Y:F2})");
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    /// <summary>
    /// The no-code path: an author puts the anchor on an element in WorldML and
    /// the planet finds it. This also guards the component metadata (type
    /// discovery and attribute names) that the guide promises.
    /// </summary>
    [Fact]
    public void FocusAnchorComponent_IsAuthorableInWorldML()
    {
        const string xml = """
            <World name="Focus">
              <Element name="AICar">
                <Component type="VoxelFocusAnchorComponent" Radius="24" Enabled="True" />
              </Element>
            </World>
            """;

        var world = new V12.WorldML.WorldMLParser().Parse(xml);
        var anchor = world.FindChildByNameRecursive("AICar")
            ?.GetComponent<VoxelFocusAnchorComponent>();

        Assert.NotNull(anchor);
        Assert.Equal(24f, anchor!.Radius);
        Assert.True(anchor.Enabled);
        Assert.True(anchor.IsLodFocusActive);
    }

    /// <summary>
    /// The EcoVR player is a dynamic capsule, not a character controller, and
    /// the voxel shell is a one-sided triangle mesh. A dynamic body falling from
    /// the scene's spawn height must still be caught by the terrain; a
    /// character controller's own sweep does not prove that.
    /// </summary>
    [Theory]
    [InlineData(25f)]
    [InlineData(45f)]
    [InlineData(120f)]
    public void DynamicCapsule_Lands_OnVoxelTerrain(float spawnY)
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);
        root.PhysicsBackend!.Gravity = Vector3.Zero;
        root.Initialize();

        var world = new World("VoxelDynamic") { TickingEnabled = true };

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
        playerElement.LocalTransform = new TRS(new Vector3(0f, spawnY, 0f));
        playerElement.AddComponent(new RigidBodyComponent
        {
            Mass = 75f,
            GravityScale = 1f,
            CanSleep = false,
        });
        playerElement.AddComponent(new ColliderComponent(MeshShape.Capsule, 0.7f, 1.8f, 0.7f));
        var bodyComponent = new PhysicsBodyComponent
        {
            BodyType = PhysicsBodyType.Dynamic,
            GravityScale = 1f,
            LockRotation = true,
            GroundProbeDistance = 1.2f,
        };
        playerElement.AddComponent(bodyComponent);
        world.AddElement(playerElement);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            for (int i = 0; i < 900; i++)
                root.FixedUpdate(1f / 60f);

            Assert.NotNull(bodyComponent.Body);
            float y = bodyComponent.Body!.Position.Y;
            Assert.True(y > 19f, $"dynamic capsule fell through the planet (y={y:F2}, spawn={spawnY})");
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    /// <summary>
    /// A joined client simulates only the elements delegated to it, but its
    /// terrain must still stream under its own rig. The planet pumps from
    /// <c>GameRoot.OnFixedUpdate</c> rather than the per-element tick gate, so a
    /// host-owned replica planet keeps following the client's viewpoint after
    /// the session turns Remote. Without that, the player walks (or falls) off
    /// the shell it warmed up with and drops through the planet.
    /// </summary>
    [Fact]
    public void Client_KeepsStreamingTerrainUnderItsRig_AfterJoining()
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);
        root.PhysicsBackend!.Gravity = Vector3.Zero;
        root.Initialize();

        var world = new World("ClientVoxel") { TickingEnabled = true };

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

        var playerElement = new Element("Player") { Uid = Guid.NewGuid() };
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
            BodyType = PhysicsBodyType.Dynamic,
            GravityScale = 1f,
            LockRotation = true,
            GroundProbeDistance = 1.2f,
        };
        playerElement.AddComponent(bodyComponent);
        world.AddElement(playerElement);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            // Local warm-up before connecting: the window a real client has
            // between loading the scene and joining.
            for (int i = 0; i < 120; i++)
                root.FixedUpdate(1f / 60f);

            Assert.NotEmpty(planet.GetLoadedChunkKeys());

            // The client joins: the world becomes a replica and the only
            // element it simulates is its own rig (assigned after the welcome).
            session.HiddenPolicy = HiddenWorldPolicy.NetworkOnly;
            session.KeepStale = true;
            session.Authority = WorldAuthority.Remote;
            session.LocalPlayerId = 7;
            session.Authorities.Assign(world, playerElement, session.LocalPlayerId);
            Assert.True(session.IsSimulatedLocally(playerElement),
                "the client simulates its own rig");

            // The welcome drops the rig on the far side of the planet, away
            // from the shell the client warmed up with.
            Assert.NotNull(bodyComponent.Body);
            bodyComponent.Body!.Position = new Vector3(0f, -25f, 0f);
            bodyComponent.Body.LinearVelocity = Vector3.Zero;

            for (int i = 0; i < 600; i++)
                root.FixedUpdate(1f / 60f);

            Vector3 playerPosition = bodyComponent.Body.Position;

            Assert.True(
                Vector3.Distance(planet.Viewpoint, playerPosition) < 8f,
                $"the planet should keep following the client rig, view={planet.Viewpoint}, player={playerPosition}");

            int level0NearPlayer = 0;
            foreach (VoxelChunkKey key in planet.GetLoadedChunkKeys())
            {
                if (key.Level != 0)
                    continue;

                float size = key.Size(planet.Terrain!.Settings);
                Vector3 center = key.Origin(planet.Terrain.Settings) + new Vector3(size * 0.5f);
                if (Vector3.Distance(center, playerPosition) <= 24f)
                    level0NearPlayer++;
            }

            Assert.True(level0NearPlayer > 0,
                $"the client should stream level-0 chunks under its rig, view={planet.Viewpoint}, player={playerPosition}");
            Assert.True(collider.BodyCount > 0, "near chunks produced static bodies");

            Assert.True(playerPosition.Length() > 19f,
                $"the client player fell through the planet (pos={playerPosition})");
            Assert.True(bodyComponent.Body.IsOnFloor,
                $"the client player is standing on terrain (pos={playerPosition})");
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
