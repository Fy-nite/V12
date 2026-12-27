using System;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using V12.Core.Networking;
using V12.Core.Systems;
using V12.Physics;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Doorway milestone: two clients and one static room. The main world is
/// replicated (host link), each peer loads the static room locally with its own
/// physics mask. Walking through the doorway swaps the avatar's physics mask
/// (falls through the main floor and lands on the room floor) and suppresses the
/// local avatar's replication, so peers stop seeing it fall; the replicated door
/// frame keeps syncing the whole time.
/// </summary>
public sealed class DoorwayMilestoneTests
{
    private const float MainFloorTop = 0f;
    private const float RoomFloorTop = -2f;
    private const float AvatarHalfHeight = 0.9f;
    private const float ExpectedMainRest = MainFloorTop + AvatarHalfHeight;
    private const float ExpectedRoomRest = RoomFloorTop + AvatarHalfHeight;

    [Fact]
    public void DoorwaySwapsMaskAndStopsAvatarReplication_WhileDoorFrameKeepsSyncing()
    {
        BsonConfig.Initialize();

        using var harness = new HeadlessNetworkHarness("MainWorld");
        var host = harness.Host;
        var main = harness.World;

        // ── Main world content (host authority, replicated) ──────────────────
        var floor = new Element("Floor") { Uid = Guid.NewGuid() };
        floor.LocalTransform = new TRS(new Vector3(0f, MainFloorTop - 0.5f, 0f), Quaternion.Identity, Vector3.One);
        floor.AddComponent(new PhysicsBodyComponent { BodyType = PhysicsBodyType.Static });
        floor.AddComponent(new ColliderComponent(MeshShape.Box, 40f, 1f, 40f));
        main.AddElement(floor);

        var doorFrame = new Element("DoorFrame") { Uid = Guid.NewGuid() };
        var doorProbe = new DoorProbeComponent();
        doorFrame.AddComponent(doorProbe);
        main.AddElement(doorFrame);

        var hostAvatar = new Element("Avatar") { Uid = Guid.NewGuid() };
        hostAvatar.LocalTransform = new TRS(new Vector3(0f, 2f, 0f), Quaternion.Identity, Vector3.One);
        hostAvatar.AddComponent(new PhysicsBodyComponent { BodyType = PhysicsBodyType.Dynamic, LockRotation = true });
        hostAvatar.AddComponent(new ColliderComponent(MeshShape.Box, 0.6f, 1.8f, 0.6f));
        main.AddElement(hostAvatar);

        // ── Two clients ──────────────────────────────────────────────────────
        var clientA = harness.Connect("ClientA");
        var clientB = harness.Connect("ClientB");

        // Simulated on A: physics for its replica of the main world.
        var physicsA = new PhysicsService { AutoStep = false, Gravity = new Vector3(0f, -10f, 0f) };
        physicsA.Initialize(clientA.Root);
        clientA.Root.Registry.Register("Physics", physicsA);
        var physicsSystemA = new PhysicsLocomotionSystem(clientA.Root);
        physicsSystemA.Initialize(clientA.Root);

        // One static room, loaded locally on A with its own mask, pinned visible
        // and simulated; focus never leaves the main world.
        var room = new World("Room");
        var roomSession = clientA.Root.WorldManager.OpenWorld(
            room, focus: false, authority: WorldAuthority.Local, hiddenPolicy: HiddenWorldPolicy.Paused);
        roomSession.Pinned = true;
        var roomFloor = new Element("RoomFloor") { Uid = Guid.NewGuid() };
        roomFloor.LocalTransform = new TRS(new Vector3(0f, RoomFloorTop - 0.5f, 0f), Quaternion.Identity, Vector3.One);
        roomFloor.AddComponent(new PhysicsBodyComponent { BodyType = PhysicsBodyType.Static });
        roomFloor.AddComponent(new ColliderComponent(MeshShape.Box, 40f, 1f, 40f));
        room.AddElement(roomFloor);

        var mainSessionA = clientA.Session;
        var mainMask = mainSessionA.PhysicsMask;
        var roomMask = roomSession.PhysicsMask;
        Assert.NotEqual(mainMask, roomMask);

        void Pump()
        {
            harness.Pump();
            // ClientB keeps its own main-world session; only A runs physics.
            physicsSystemA.Update(1f / 60f);
        }

        void PumpUntil(Func<bool> condition, string what, Func<string>? details = null)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(10) && !condition())
                Pump();
            Assert.True(condition(),
                $"timed out waiting for: {what}{(details != null ? " — " + details() : "")}");
        }

        // The host delegates the avatar to client A: A simulates it and reports
        // its pose back; the host relays it to B.
        Assert.True(harness.Link.AssignSimulatingUser(hostAvatar, clientA.PlayerId));

        var avatarA = clientA.World.Root.First(e => e.Name == "Avatar");
        var avatarB = clientB.World.Root.First(e => e.Name == "Avatar");
        var doorOnA = clientA.World.Root.First(e => e.Name == "DoorFrame").GetComponent<DoorProbeComponent>();
        var doorOnB = clientB.World.Root.First(e => e.Name == "DoorFrame").GetComponent<DoorProbeComponent>();

        PumpUntil(() =>
        {
            var body = avatarA.GetComponent<PhysicsBodyComponent>()?.Body;
            return body is { IsDynamic: true } &&
                   avatarA.GetComponent<PhysicsBodyComponent>()!.IsReplicated == false &&
                   body.Position.Y > ExpectedMainRest - 0.15f &&
                   body.Position.Y < ExpectedMainRest + 0.15f;
        }, "client A's avatar to settle on the main floor");

        var avatarBodyA = avatarA.GetComponent<PhysicsBodyComponent>()!.Body!;
        Assert.Equal(mainMask, avatarBodyA.CollisionMask);

        // Being simulated by A, the avatar's pose replicated to B (outside).
        PumpUntil(() => MathF.Abs(avatarB.LocalTransform.Position.Y - avatarA.LocalTransform.Position.Y) < 0.2f &&
                        avatarB.LocalTransform.Position.Y > ExpectedMainRest - 0.2f,
            "avatar pose to replicate to client B");

        // The door frame keeps syncing on the replicated main world.
        doorProbe.Angle = 42f;
        PumpUntil(() => MathF.Abs(doorOnA!.Angle - 42f) < 0.01f && MathF.Abs(doorOnB!.Angle - 42f) < 0.01f,
            "door frame angle to replicate to both clients");

        // ── Walk in: swap the avatar's physics mask to the room and stop
        //    replicating the local avatar ─────────────────────────────────────
        var bodyCompA = avatarA.GetComponent<PhysicsBodyComponent>()!;
        var bodyBeforeEnter = avatarBodyA;
        bodyCompA.CollisionMask = roomMask;
        mainSessionA.SuppressReplication(avatarA);

        PumpUntil(() => bodyCompA.Body != null &&
                        MathF.Abs(bodyCompA.Body.Position.Y - ExpectedRoomRest) < 0.15f,
            "avatar to fall through the main floor and land on the room floor");

        // Mask swap is metadata-only: the same backend body survived.
        Assert.Same(bodyBeforeEnter, bodyCompA.Body);
        Assert.Equal(roomMask, bodyCompA.Body!.CollisionMask);
        Assert.False(avatarA.GetComponent<PhysicsBodyComponent>()!.IsReplicated);

        // Focus never moved; the room was reached by the mask swap alone.
        Assert.Same(clientA.World, clientA.Root.SelectedWorld);

        // Peers no longer see the avatar: B still shows the pre-doorway pose even
        // though A's avatar is now two metres lower.
        var seenByB = avatarB.LocalTransform.Position;
        for (int i = 0; i < 30; i++) Pump();
        Assert.Equal(seenByB.Y, avatarB.LocalTransform.Position.Y, 2);
        Assert.True(avatarB.LocalTransform.Position.Y > ExpectedMainRest - 0.2f,
            $"client B should not see the avatar fall into the room, y={avatarB.LocalTransform.Position.Y}");

        // The door frame still syncs while the avatar is private.
        doorProbe.Angle = 120f;
        PumpUntil(() => MathF.Abs(doorOnA!.Angle - 120f) < 0.01f && MathF.Abs(doorOnB!.Angle - 120f) < 0.01f,
            "door frame to keep syncing while the avatar is suppressed");

        // ── Walk out: back to the main mask, resume replication ───────────────
        bodyCompA.CollisionMask = mainMask;
        mainSessionA.ClearReplicationSuppression(avatarA);
        bodyCompA.Body.Position = new Vector3(2f, 1.5f, 0f);
        bodyCompA.Body.LinearVelocity = Vector3.Zero;

        PumpUntil(() => bodyCompA.Body != null &&
                        MathF.Abs(bodyCompA.Body.Position.Y - ExpectedMainRest) < 0.15f &&
                        bodyCompA.Body.Position.X > 1.5f,
            "avatar to land back on the main floor",
            () =>
            {
                string awake = "?";
                if (bodyCompA.Body != null && physicsA.Simulation != null)
                {
                    var h = (BepuPhysics.BodyHandle)bodyCompA.Body.GetType().GetProperty("Handle")!.GetValue(bodyCompA.Body)!;
                    awake = physicsA.Simulation.Bodies[h].Awake.ToString();
                }
                return $"body={(bodyCompA.Body != null ? bodyCompA.Body.Position.ToString() : "null")} " +
                       $"vel={bodyCompA.Body?.LinearVelocity} dyn={bodyCompA.Body?.IsDynamic} awake={awake} " +
                       $"bodyMask={bodyCompA.Body?.CollisionMask} compMask={bodyCompA.CollisionMask} " +
                       $"replicated={bodyCompA.IsReplicated} element={avatarA.LocalTransform.Position} " +
                       $"mainMask={mainMask} roomMask={roomMask}";
            });

        PumpUntil(() =>
        {
            var pos = avatarB.LocalTransform.Position;
            return pos.X > 1.5f && MathF.Abs(pos.Y - ExpectedMainRest) < 0.25f;
        }, "resumed avatar replication to reach client B");
    }

    private sealed class DoorProbeComponent : ComponentBase
    {
        private float _angle;

        [Sync]
        public float Angle
        {
            get => _angle;
            set
            {
                if (_angle == value) return;
                _angle = value;
                MarkDirty();
            }
        }
    }
}
