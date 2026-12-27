using System.Numerics;
using V12.Basic;
using V12.Basic.Building;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using V12.Gravity;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The authored player tree: the rig sits on the element that owns the physics
/// body, and camera / XR origin / capsule visuals are its children. These cover
/// the two things that used to forbid it: a body nested under a transformed
/// parent, and presentation that has to follow the body's surface orientation.
/// </summary>
public sealed class PlayerTreeTests
{
    // ── nesting ─────────────────────────────────────────────────────────────

    /// <summary>
    /// A player under a moved and rotated group must simulate at the world pose
    /// the tree draws it at, not at its parent-local numbers.
    /// </summary>
    [Fact]
    public void NestedPlayer_SimulatesAtItsAuthoredWorldPose()
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);
        root.PhysicsBackend!.Gravity = Vector3.Zero;
        root.Initialize();

        var world = new World("PlayerTree") { TickingEnabled = true };

        // Group at x=10, turned 90 degrees about Z.
        var group = new Element("Planets");
        group.LocalTransform = new TRS(
            new Vector3(10f, 0f, 0f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
            Vector3.One);
        world.AddElement(group);

        var player = new Element("Player");
        player.LocalTransform = new TRS(new Vector3(0f, 5f, 0f), Quaternion.Identity, Vector3.One);
        player.AddComponent(new RigidBodyComponent { Mass = 1f, CanSleep = false });
        player.AddCollider(MeshShape.Capsule, 0.7f, 1.8f, 0.7f);
        var bodyComp = new PhysicsBodyComponent
        {
            BodyType = PhysicsBodyType.Dynamic,
            GravityScale = 1f,
            LockRotation = true,
        };
        player.AddComponent(bodyComp);
        var rig = new PlayerRigComponent
        {
            PhysicsBody = true,
            Walk = true,
            NullInput = true,
        };
        player.AddComponent(rig);
        group.AddChild(player);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            for (int i = 0; i < 4; i++)
                root.FixedUpdate(1f / 60f);

            Assert.NotNull(bodyComp.Body);

            // Local (0,5,0) under a Z-90 group at x=10 is world (5,0,0).
            Assert.Equal(5f, bodyComp.Body!.Position.X, 2);
            Assert.Equal(0f, bodyComp.Body.Position.Y, 2);
            Assert.Equal(0f, bodyComp.Body.Position.Z, 2);

            // The element stays parent-local; only the body is world space.
            Assert.Equal(0f, player.LocalTransform.Position.X, 2);
            Assert.Equal(5f, player.LocalTransform.Position.Y, 2);

            // A world teleport lands back as the right local pose.
            rig.Teleport(new Vector3(5f, 0f, 3f), 0f);
            root.FixedUpdate(1f / 60f);

            Assert.Equal(0f, player.LocalTransform.Position.X, 2);
            Assert.Equal(5f, player.LocalTransform.Position.Y, 2);
            Assert.Equal(3f, player.LocalTransform.Position.Z, 2);
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    /// <summary>
    /// Gravity pulls the body in world space; the nested element must follow, or
    /// the tree renders where the player used to be.
    /// </summary>
    [Fact]
    public void NestedPlayer_FallsWhereItRenders()
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);
        root.PhysicsBackend!.Gravity = new Vector3(0f, -10f, 0f);
        root.Initialize();

        var world = new World("NestedFall") { TickingEnabled = true };
        var group = new Element("Group");
        group.LocalTransform = new TRS(new Vector3(0f, 100f, 0f), Quaternion.Identity, Vector3.One);
        world.AddElement(group);

        var player = new Element("Player");
        player.LocalTransform = new TRS(new Vector3(0f, 5f, 0f), Quaternion.Identity, Vector3.One);
        player.AddComponent(new RigidBodyComponent { Mass = 1f, CanSleep = false });
        player.AddCollider(MeshShape.Capsule, 0.7f, 1.8f, 0.7f);
        var bodyComp = new PhysicsBodyComponent
        {
            BodyType = PhysicsBodyType.Dynamic,
            GravityScale = 1f,
            LockRotation = true,
        };
        player.AddComponent(bodyComp);
        player.AddComponent(new PlayerRigComponent { PhysicsBody = true, Walk = true, NullInput = true });
        group.AddChild(player);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            for (int i = 0; i < 60; i++)
                root.FixedUpdate(1f / 60f);

            Assert.NotNull(bodyComp.Body);
            Assert.True(bodyComp.Body!.Position.Y < 104f,
                $"the body should have fallen, y={bodyComp.Body.Position.Y:F2}");
            // The element is local to the group at y=100, so it fell the same amount.
            Assert.True(player.LocalTransform.Position.Y < 4.5f,
                $"the nested element should follow the fall, local y={player.LocalTransform.Position.Y:F2}");
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    /// <summary>
    /// A floating-origin rebase moves roots and notifies every component in the
    /// tree, so one player tree stays consistent in a single step.
    /// </summary>
    [Fact]
    public void Rebase_MovesThePlayerTreeOnce()
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);
        root.PhysicsBackend!.Gravity = Vector3.Zero;
        root.Initialize();

        var world = new World("Rebase") { TickingEnabled = true };
        var group = new Element("Group");
        group.LocalTransform = new TRS(new Vector3(1000f, 0f, 0f), Quaternion.Identity, Vector3.One);
        world.AddElement(group);

        var player = new Element("Player");
        player.LocalTransform = new TRS(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One);
        player.AddComponent(new RigidBodyComponent { Mass = 1f, CanSleep = false });
        player.AddCollider(MeshShape.Capsule, 0.7f, 1.8f, 0.7f);
        var bodyComp = new PhysicsBodyComponent { BodyType = PhysicsBodyType.Dynamic, LockRotation = true };
        player.AddComponent(bodyComp);
        player.AddComponent(new PlayerRigComponent { PhysicsBody = true, Walk = true, NullInput = true });
        group.AddChild(player);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            root.FixedUpdate(1f / 60f);
            Assert.NotNull(bodyComp.Body);
            float before = bodyComp.Body!.Position.X;

            world.RebaseOrigin(new Vector3(1000f, 0f, 0f));

            Assert.Equal(0f, group.LocalTransform.Position.X, 2);
            Assert.Equal(0f, player.LocalTransform.Position.X, 2);   // child untouched
            Assert.Equal(before - 1000f, bodyComp.Body.Position.X, 1);
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    // ── the tree's presentation ─────────────────────────────────────────────

    [Fact]
    public void ViewRig_ChildrenMode_PlacesCameraAndXrOriginUnderTheBody()
    {
        var root = new GameRoot();
        var physics = new V12.Physics.PhysicsService { Gravity = Vector3.Zero };
        root.Registry.Register("PhysicsService", physics);
        root.Initialize();

        var world = root.CreateWorld("ChildrenView");
        var player = new Element("Player");
        player.LocalTransform = new TRS(new Vector3(0f, 5f, 0f), Quaternion.Identity, Vector3.One);

        var fake = new FakePhysicsBody { Position = new Vector3(0f, 5f, 0f), IsOnFloor = true };
        player.AddComponent(new PhysicsBodyComponent { Body = fake });
        var rig = new PlayerRigComponent { PhysicsBody = true, Walk = true, NullInput = true };
        player.AddComponent(rig);
        var view = new PlayerViewRigComponent
        {
            ChildrenFollow = true,
            EyeHeight = 1.6f,
            FloorOffset = 0.9f,
        };
        player.AddComponent(view);
        world.AddElement(player);

        var camera = new Element("DesktopCamera");
        camera.AddComponent(new CameraComponent { IsCurrent = true });
        camera.LocalTransform = new TRS(new Vector3(0f, 99f, 0f), Quaternion.Identity, Vector3.One);
        player.AddChild(camera);

        var xrRoot = new Element("XRRig");
        player.AddChild(xrRoot);

        rig.Update(1f / 60f);
        view.Update(1f / 60f);

        // The body element is the player; the rig must not move it.
        Assert.Equal(new Vector3(0f, 5f, 0f), player.LocalTransform.Position);

        // Eye height is measured from the floor, so the camera sits above centre.
        Assert.Equal(0.7f, camera.LocalTransform.Position.Y, 2);
        Assert.Equal(-0.9f, xrRoot.LocalTransform.Position.Y, 2);
    }

    [Fact]
    public void ViewRig_ChildrenMode_RecentersXrOriginOverTheBodyHeadAndMovesTheBodyOnce()
    {
        var root = new GameRoot();
        var physics = new V12.Physics.PhysicsService { Gravity = Vector3.Zero };
        root.Registry.Register("PhysicsService", physics);
        root.Initialize();
        root.Registry.RegisterOrReplace("XRTrackingService", new object());

        var world = root.CreateWorld("ChildrenXrView");
        var player = new Element("Player");
        player.LocalTransform = new TRS(new Vector3(0f, 5f, 0f), Quaternion.Identity, Vector3.One);

        var fake = new FakePhysicsBody { Position = new Vector3(0f, 5f, 0f), IsOnFloor = true };
        player.AddComponent(new PhysicsBodyComponent { Body = fake });
        var rig = new PlayerRigComponent { PhysicsBody = true, Walk = true, NullInput = true };
        player.AddComponent(rig);
        var view = new PlayerViewRigComponent
        {
            ChildrenFollow = true,
            EyeHeight = 1.6f,
            FloorOffset = 0.9f,
        };
        player.AddComponent(view);

        var xrRoot = new Element("XRRig");
        player.AddChild(xrRoot);
        var head = new Element("Head");
        head.AddComponent(new XRHeadComponent());
        xrRoot.AddChild(head);
        head.LocalTransform = new TRS(new Vector3(0.4f, 1.7f, -0.3f), Quaternion.Identity, Vector3.One);
        world.AddElement(player);

        rig.Update(1f / 60f);
        view.Update(1f / 60f);
        view.Update(1f / 60f); // second pass discovers hands once XR is known active

        // The XR play-space origin is recentred under the tracked head so the
        // room offset is never applied twice (origin + body tracked offset).
        string state = $"hasXr={view.HasXr} isXr={view.IsXr} head={view.Head?.Name ?? "null"} rig={view.Rig?.Body.Position}";
        Assert.True(MathF.Abs(xrRoot.LocalTransform.Position.X - -0.4f) < 0.001f,
            $"XR root not recentered: {xrRoot.LocalTransform.Position}; {state}");
        Assert.Equal(-0.9f, xrRoot.LocalTransform.Position.Y, 3);
        Assert.Equal(0.3f, xrRoot.LocalTransform.Position.Z, 3);

        // Room-scale travel moves the body once on the next tick and the head
        // stays directly over it.
        head.LocalTransform = new TRS(new Vector3(0.5f, 1.7f, -0.5f), Quaternion.Identity, Vector3.One);
        view.Update(1f / 60f);
        rig.Update(1f / 60f);
        view.Update(1f / 60f);

        Assert.Equal(0.1f, fake.Position.X, 3);
        Assert.Equal(-0.2f, fake.Position.Z, 3);
        Assert.Equal(-0.5f, xrRoot.LocalTransform.Position.X, 3);
        Assert.Equal(-0.9f, xrRoot.LocalTransform.Position.Y, 3);
        Assert.Equal(0.5f, xrRoot.LocalTransform.Position.Z, 3);
    }

    /// <summary>
    /// Children only tilt with the surface if the element carries the mode's
    /// orientation. A locked body gets it written by the rig, because physics
    /// never writes rotation for a locked body.
    /// </summary>
    [Fact]
    public void Rig_PublishesSurfaceOrientationToTheElement()
    {
        var root = RootWithField(out _);
        var world = root.CreateWorld("Orientation");
        var player = new Element("Player");
        player.LocalTransform = new TRS(new Vector3(50f, 0f, 0f), Quaternion.Identity, Vector3.One);

        var fake = new FakePhysicsBody
        {
            Position = new Vector3(50f, 0f, 0f),
            IsOnFloor = true,
            LockRotation = true,
        };
        player.AddComponent(new PhysicsBodyComponent { Body = fake });
        var rig = new PlayerRigComponent
        {
            PhysicsBody = true,
            Walk = true,
            NullInput = true,
            GravityAligned = true,
        };
        player.AddComponent(rig);
        world.AddElement(player);

        rig.Update(1f / 60f);

        Assert.True(rig.Body.HasOrientation);
        var up = Vector3.Transform(Vector3.UnitY, player.LocalTransform.Rotation);
        Assert.True(Vector3.Dot(up, Vector3.UnitX) > 0.99f,
            $"the element's local up should point away from the planet centre, got {up}");
    }

    /// <summary>
    /// Mouse look in the tree: yaw must reach the element. The camera only holds
    /// pitch locally, so if nothing writes yaw to the body element the camera
    /// pitches but never turns (it still moves, because position comes from
    /// physics).
    /// </summary>
    [Fact]
    public void TreeWalk_TurnsTheElementAndCameraYaw()
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);
        root.PhysicsBackend!.Gravity = Vector3.Zero;
        root.Initialize();

        var world = new World("TreeTurn") { TickingEnabled = true };
        var player = new Element("Player");
        player.LocalTransform = new TRS(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One);
        player.AddComponent(new RigidBodyComponent { Mass = 1f, CanSleep = false });
        player.AddCollider(MeshShape.Capsule, 0.7f, 1.8f, 0.7f);
        player.AddComponent(new PhysicsBodyComponent
        {
            BodyType = PhysicsBodyType.Dynamic,
            LockRotation = true,
        });

        var rig = new PlayerRigComponent { PhysicsBody = true, Walk = true };
        player.AddComponent(rig);

        var camera = new Element("DesktopCamera");
        camera.AddComponent(new CameraComponent());
        camera.LocalTransform = new TRS(Vector3.Zero, Quaternion.Identity, Vector3.One);
        player.AddChild(camera);

        world.AddElement(player);

        var remote = new RemoteInputSource();
        rig.SetInputSource(remote);
        remote.Write(new PlayerIntent { LookDelta = new Vector2(0.5f, 0f) });

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            root.FixedUpdate(1f / 60f);
            root.FixedUpdate(1f / 60f);

            var forward = Vector3.Transform(-Vector3.UnitZ, player.LocalTransform.Rotation);
            Assert.True(forward.X > 0.3f,
                $"yaw should turn the element, forward={forward}");

            var cameraForward = Vector3.Transform(
                -Vector3.UnitZ, Quaternion.CreateFromRotationMatrix(camera.WorldTransform));
            Assert.True(Vector3.Dot(cameraForward, forward) > 0.99f,
                $"the camera should inherit the element yaw, camera={cameraForward} element={forward}");
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    // ── harness ─────────────────────────────────────────────────────────────

    private static GameRoot RootWithField(out GameRoot root)
    {
        root = new GameRoot();
        var physics = new V12.Physics.PhysicsService { Gravity = Vector3.Zero };
        root.Registry.Register("PhysicsService", physics);
        root.Initialize();

        var field = new GravityField();
        field.Add(Vector3.Zero, 9.81f * 50f * 50f, 50f);
        physics.GravityField = field;

        return root;
    }

    private sealed class FakePhysicsBody : IPhysicsBody
    {
        public Vector3 Position { get; set; }
        public Quaternion Rotation { get; set; } = Quaternion.Identity;
        public Vector3 LinearVelocity { get; set; }
        public Vector3 AngularVelocity { get; set; }
        public bool IsDynamic => true;
        public bool IsCharacterController { get; set; }
        public bool IsOnFloor { get; set; }
        public bool LockRotation { get; set; }
        public float Mass { get; set; } = 1f;

        public void AddForce(Vector3 force) { }
        public void AddTorque(Vector3 torque) { }
        public void AddImpulse(Vector3 impulse) { }
        public void SetKinematic(bool kinematic) { }
    }
}
