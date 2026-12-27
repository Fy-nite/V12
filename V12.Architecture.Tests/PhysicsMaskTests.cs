using System.Collections.Generic;
using System.Numerics;
using V12.Basic.Building;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using V12.Core.Systems;
using V12.Physics;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Physics collision masks: bodies interact only when their masks overlap. The
/// mask is enforced on contacts, triggers, raycasts, ground probes and through
/// world sessions, and changing it is metadata-only (no body rebuild).
/// </summary>
public sealed class PhysicsMaskTests
{
    private static (GameRoot Root, PhysicsService Service, IPhysicsBackend Backend) NewPhysics(Vector3? gravity = null)
    {
        var root = new GameRoot();
        var physics = new PhysicsService { AutoStep = false, Gravity = gravity ?? Vector3.Zero };
        physics.Initialize(root);
        return (root, physics, physics);
    }

    private static PhysicsBodyDesc BoxBody(Vector3 position, PhysicsBodyType type, uint mask,
        MeshShape shape = MeshShape.Box, Vector3? size = null, bool isTrigger = false,
        float groundProbe = 0f, bool canSleep = true)
        => new(position, Quaternion.Identity, shape, size ?? Vector3.One, 1f, type,
            isTrigger: isTrigger, gravityScale: 1f, canSleep: canSleep, groundProbeDistance: groundProbe)
        {
            CollisionMask = mask,
        };

    [Fact]
    public void DisjointMasks_NeverCollide_SameMaskLandsOnFloor()
    {
        var (_, physics, backend) = NewPhysics(new Vector3(0, -10, 0));
        using var owned = physics;

        backend.CreateBody(BoxBody(new Vector3(0, -0.5f, 0), PhysicsBodyType.Static, 1u, size: new Vector3(10, 1, 10)));

        var blocked = backend.CreateBody(BoxBody(new Vector3(0, 1f, 0), PhysicsBodyType.Dynamic, 2u, canSleep: false));
        for (int i = 0; i < 60; i++) physics.Step(1f / 60f);
        Assert.True(blocked.Position.Y < -1f,
            $"a body with a disjoint mask should pass through the floor, y={blocked.Position.Y}");

        var colliding = backend.CreateBody(BoxBody(new Vector3(3f, 1f, 0), PhysicsBodyType.Dynamic, 1u, canSleep: false));
        for (int i = 0; i < 60; i++) physics.Step(1f / 60f);
        Assert.InRange(colliding.Position.Y, 0.4f, 0.6f);
    }

    [Fact]
    public void SetCollisionMask_ChangesInteractionWithoutRebuildingBody()
    {
        var (_, physics, backend) = NewPhysics(new Vector3(0, -10, 0));
        using var owned = physics;

        backend.CreateBody(BoxBody(new Vector3(0, -0.5f, 0), PhysicsBodyType.Static, 1u, size: new Vector3(10, 1, 10)));
        var box = backend.CreateBody(BoxBody(new Vector3(0, 1f, 0), PhysicsBodyType.Dynamic, 2u, canSleep: false));

        for (int i = 0; i < 10; i++) physics.Step(1f / 60f);
        Assert.True(box.Position.Y > 0.5f);

        backend.SetCollisionMask(box, 1u);
        Assert.Equal(1u, box.CollisionMask);

        for (int i = 0; i < 60; i++) physics.Step(1f / 60f);
        Assert.InRange(box.Position.Y, 0.4f, 0.6f);
    }

    [Fact]
    public void TriggerPairs_RespectMasks()
    {
        var (_, physics, backend) = NewPhysics();
        using var owned = physics;

        var trigger = backend.CreateBody(BoxBody(
            new Vector3(0, 0, 0), PhysicsBodyType.Kinematic, 1u,
            size: new Vector3(2, 2, 2), isTrigger: true, canSleep: false));
        var other = backend.CreateBody(BoxBody(
            new Vector3(0, 0, 0), PhysicsBodyType.Dynamic, 2u, canSleep: false));

        var enters = new List<(IPhysicsBody Trigger, IPhysicsBody Other)>();
        physics.TriggerEnter += (t, o) => enters.Add((t, o));

        physics.Step(1f / 60f);
        Assert.Empty(enters);

        backend.SetCollisionMask(other, 1u);
        physics.Step(1f / 60f);
        Assert.Contains(enters, e => ReferenceEquals(e.Trigger, trigger) && ReferenceEquals(e.Other, other));
    }

    [Fact]
    public void Raycast_RespectsMask_AndUnrestrictedDefault()
    {
        var (_, physics, backend) = NewPhysics();
        using var owned = physics;

        var box = backend.CreateBody(BoxBody(new Vector3(0, 0, 0), PhysicsBodyType.Static, 2u));
        var ray = new Ray
        {
            Origin = new Vector3(0, 5, 0),
            Direction = new Vector3(0, -1, 0),
            MaxDistance = 20f,
        };

        Assert.True(backend.Raycast(ray, null, 2u, out var hit));
        Assert.Same(box, hit.Body);
        Assert.False(backend.Raycast(ray, null, 1u, out _));
        Assert.True(backend.Raycast(ray, out _));
        Assert.True(backend.Raycast(ray, null, 0u, out var unrestricted));
        Assert.Same(box, unrestricted.Body);
    }

    [Fact]
    public void GroundProbe_RespectsMask()
    {
        var (_, physics, backend) = NewPhysics();
        using var owned = physics;

        backend.CreateBody(BoxBody(new Vector3(0, -0.5f, 0), PhysicsBodyType.Static, 1u, size: new Vector3(10, 1, 10)));
        var body = backend.CreateBody(BoxBody(
            new Vector3(0, 0.7f, 0), PhysicsBodyType.Dynamic, 2u, canSleep: false, groundProbe: 1f));

        physics.Step(1f / 60f);
        Assert.False(body.IsOnFloor);

        backend.SetCollisionMask(body, 1u);
        physics.Step(1f / 60f);
        Assert.True(body.IsOnFloor);
    }

    [Fact]
    public void Sessions_GetDistinctMasks_AndDoNotCollideAcrossWorlds()
    {
        var root = new GameRoot();
        using var physics = new PhysicsService { AutoStep = false, Gravity = new Vector3(0, -10, 0) };
        physics.Initialize(root);
        root.Registry.Register("Physics", physics);
        var system = new PhysicsLocomotionSystem(root);
        system.Initialize(root);

        var worldA = root.WorldManager.OpenWorld(new World("A"), focus: true).World;
        var worldB = root.WorldManager.OpenWorld(new World("B"), focus: false).World;
        var sessionA = root.FindWorldSession(worldA)!;
        var sessionB = root.FindWorldSession(worldB)!;
        sessionB.HiddenPolicy = HiddenWorldPolicy.Simulate;
        Assert.NotEqual(sessionA.PhysicsMask, sessionB.PhysicsMask);

        // Floor in B, box in A at the same spot: the shared backend must not let
        // A's box land on B's floor.
        var floorB = new Element("FloorB") { LocalTransform = new TRS(new Vector3(0, -0.5f, 0), Quaternion.Identity, Vector3.One) };
        floorB.AddComponent(new PhysicsBodyComponent { BodyType = PhysicsBodyType.Static });
        floorB.AddComponent(new ColliderComponent(MeshShape.Box, 10f, 1f, 10f));
        worldB.AddElement(floorB);

        var boxA = new Element("BoxA") { LocalTransform = new TRS(new Vector3(0, 1f, 0), Quaternion.Identity, Vector3.One) };
        boxA.AddComponent(new PhysicsBodyComponent { BodyType = PhysicsBodyType.Dynamic });
        boxA.AddComponent(new ColliderComponent(MeshShape.Box, 1f, 1f, 1f));
        worldA.AddElement(boxA);

        for (int i = 0; i < 60; i++) system.Update(1f / 60f);

        var boxBody = boxA.GetComponent<PhysicsBodyComponent>()!.Body;
        Assert.NotNull(boxBody);
        Assert.True(boxBody!.Position.Y < -1f,
            $"box in world A fell through world B's floor, y={boxBody.Position.Y}");
        Assert.Equal(sessionA.PhysicsMask, boxBody.CollisionMask);
        Assert.Equal(sessionB.PhysicsMask, floorB.GetComponent<PhysicsBodyComponent>()!.Body!.CollisionMask);
    }

    [Fact]
    public void PausedWorld_ReleasesItsBodies_AndRecreatesThemOnResume()
    {
        var root = new GameRoot();
        using var physics = new PhysicsService { AutoStep = false, Gravity = Vector3.Zero };
        physics.Initialize(root);
        root.Registry.Register("Physics", physics);
        var system = new PhysicsLocomotionSystem(root);
        system.Initialize(root);

        var world = root.WorldManager.OpenWorld(new World("Pausing"), focus: true).World;
        var element = new Element("Box");
        element.AddComponent(new PhysicsBodyComponent());
        element.AddComponent(new ColliderComponent(MeshShape.Box, 1f, 1f, 1f));
        world.AddElement(element);
        var session = root.FindWorldSession(world)!;

        system.Update(1f / 60f);
        Assert.NotNull(element.GetComponent<PhysicsBodyComponent>()!.Body);
        Assert.Equal(1, physics.BodyCount);

        root.FocusSession(null);
        Assert.False(session.Applied.Simulated);
        system.Update(1f / 60f);

        Assert.Null(element.GetComponent<PhysicsBodyComponent>()!.Body);
        Assert.Equal(0, physics.BodyCount);

        root.FocusWorld(world);
        Assert.True(session.Applied.Simulated);
        system.Update(1f / 60f);
        Assert.NotNull(element.GetComponent<PhysicsBodyComponent>()!.Body);
        Assert.Equal(1, physics.BodyCount);
    }

    [Fact]
    public void PlayerPhysicsMask_IsIndependentOfFocus_AndSwapsInPlace()
    {
        var root = new GameRoot();
        using var physics = new PhysicsService { AutoStep = false, Gravity = new Vector3(0, -10, 0) };
        physics.Initialize(root);
        root.Registry.Register("Physics", physics);
        var system = new PhysicsLocomotionSystem(root);
        system.Initialize(root);

        var main = root.CreateWorld("Main");
        var mainSession = root.FindWorldSession(main)!;
        var room = new World("Room");
        var roomSession = root.WorldManager.OpenWorld(room, focus: false);
        roomSession.Pinned = true;
        Assert.NotEqual(mainSession.PhysicsMask, roomSession.PhysicsMask);

        var player = root.PersistentWorld.SpawnPlayer3D(new Vector3(0, 5, 0));
        var bodyComp = player.GetComponent<PhysicsBodyComponent>()!;

        // Stamped once at spawn from the focused world.
        Assert.Equal(mainSession.PhysicsMask, bodyComp.CollisionMask);

        // Focus changes never rewrite the player mask.
        root.FocusWorld(room);
        Assert.Equal(mainSession.PhysicsMask, bodyComp.CollisionMask);
        root.FocusWorld(main);
        Assert.Equal(mainSession.PhysicsMask, bodyComp.CollisionMask);

        system.Update(1f / 60f);
        var body = bodyComp.Body;
        Assert.NotNull(body);
        Assert.Equal(mainSession.PhysicsMask, body!.CollisionMask);

        // Runtime swap: metadata only, the same backend body is kept.
        Assert.True(root.SetPlayerPhysicsMask(roomSession.PhysicsMask));
        Assert.Equal(roomSession.PhysicsMask, bodyComp.CollisionMask);
        system.Update(1f / 60f);
        Assert.Same(body, bodyComp.Body);
        Assert.Equal(roomSession.PhysicsMask, bodyComp.Body!.CollisionMask);
        Assert.Equal(roomSession.PhysicsMask, root.GetPlayerPhysicsMask());
    }
}
