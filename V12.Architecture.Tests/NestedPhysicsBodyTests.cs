using System;
using System.Numerics;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using V12.Core.Systems;
using V12.Physics;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Physics bodies are not root-only. A body nested under a transformed group
/// is created at its world pose with world-scaled colliders, dynamic bodies
/// ride authored motion of a non-dynamic parent group, continuous-kinematic
/// movers publish velocity while nested, and the legacy character mapping
/// works under a rotated parent. The backend itself is hierarchy-free (world
/// space); the element tree conversion lives in the locomotion system.
/// </summary>
public sealed class NestedPhysicsBodyTests
{
    private const float Dt = 1f / 60f;

    [Fact]
    public void NestedDynamicBody_SpawnsAtWorldPoseAndRendersWhereItSimulates()
    {
        var (root, system, backend) = CreateHarness();
        CreateGround(backend);
        _ = root;

        var world = OpenWorld(root);

        var parent = new Element("Group");
        parent.LocalTransform = new TRS(
            new Vector3(10f, 0f, 4f),
            Quaternion.CreateFromYawPitchRoll(MathF.PI / 2f, 0f, 0f),
            Vector3.One);

        var child = new Element("Crate");
        child.LocalTransform = new TRS(new Vector3(2f, 3f, 0f), Quaternion.Identity, Vector3.One);
        child.AddComponent(new RigidBodyComponent { Mass = 10f, CanSleep = false });
        child.AddComponent(new ColliderComponent(MeshShape.Box, 1f, 1f, 1f));
        child.AddComponent(new PhysicsBodyComponent { BodyType = PhysicsBodyType.Dynamic });
        parent.AddChild(child);
        world.AddElement(parent);

        system.Update(Dt);

        var body = child.GetComponent<PhysicsBodyComponent>()!.Body!;
        Assert.NotNull(body);

        Vector3 expectedSpawn = child.WorldTransform.Translation;
        Assert.True(Vector3.Distance(body.Position, expectedSpawn) < 0.05f,
            $"body spawned at {body.Position}, element world pose is {expectedSpawn}");

        for (int i = 0; i < 240; i++)
            system.Update(Dt);

        Assert.True(MathF.Abs(body.Position.Y - 0.5f) < 0.1f,
            $"crate should rest on the ground at y=0.5, got {body.Position.Y:F2}");
        Assert.True(Vector3.Distance(child.WorldTransform.Translation, body.Position) < 0.01f,
            $"rendered pose {child.WorldTransform.Translation} diverged from simulated pose {body.Position}");
    }

    [Fact]
    public void NestedScaledParent_BodyUsesWorldScaledCollider()
    {
        var (root, system, backend) = CreateHarness();
        CreateGround(backend);

        var world = OpenWorld(root);

        var parent = new Element("ScaledGroup");
        parent.LocalTransform = new TRS(new Vector3(0f, 10f, 0f), Quaternion.Identity, new Vector3(2f, 2f, 2f));

        var child = new Element("Crate");
        child.LocalTransform = new TRS(new Vector3(0f, 0f, 0f), Quaternion.Identity, Vector3.One);
        child.AddComponent(new RigidBodyComponent { Mass = 10f, CanSleep = false });
        child.AddComponent(new ColliderComponent(MeshShape.Box, 1f, 1f, 1f));
        child.AddComponent(new PhysicsBodyComponent { BodyType = PhysicsBodyType.Dynamic });
        parent.AddChild(child);
        world.AddElement(parent);

        for (int i = 0; i < 240; i++)
            system.Update(Dt);

        var body = child.GetComponent<PhysicsBodyComponent>()!.Body!;
        Assert.NotNull(body);
        Assert.True(MathF.Abs(body.Position.Y - 1f) < 0.15f,
            $"a 1 m box under a 2x parent should rest with its centre at y=1, got {body.Position.Y:F2} " +
            "(the body was created with the unscaled collider size)");
    }

    [Fact]
    public void NestedDynamicBody_FollowsMovingParentGroup()
    {
        var (root, system, backend) = CreateHarness();
        CreateGround(backend);

        var world = OpenWorld(root);

        var parent = new Element("Group");
        parent.LocalTransform = new TRS(new Vector3(0f, 2f, 0f), Quaternion.Identity, Vector3.One);

        var child = new Element("Crate");
        child.LocalTransform = new TRS(new Vector3(0f, 0f, 0f), Quaternion.Identity, Vector3.One);
        child.AddComponent(new RigidBodyComponent { Mass = 10f, CanSleep = false, LinearDamping = 0f });
        child.AddComponent(new ColliderComponent(MeshShape.Box, 1f, 1f, 1f));
        child.AddComponent(new PhysicsBodyComponent { BodyType = PhysicsBodyType.Dynamic });
        parent.AddChild(child);
        world.AddElement(parent);

        for (int i = 0; i < 120; i++)
            system.Update(Dt);

        var body = child.GetComponent<PhysicsBodyComponent>()!.Body!;
        Assert.NotNull(body);
        Assert.True(MathF.Abs(body.Position.X) < 0.2f, $"crate drifted before the move: x={body.Position.X:F2}");

        // Move the group 5 m in +X over 60 ticks, one authored step per tick.
        for (int i = 0; i < 60; i++)
        {
            TRS transform = parent.LocalTransform;
            transform.Position += new Vector3(5f / 60f, 0f, 0f);
            parent.LocalTransform = transform;
            system.Update(Dt);
        }

        for (int i = 0; i < 60; i++)
            system.Update(Dt);

        Assert.True(MathF.Abs(body.Position.X - 5f) < 0.35f,
            $"nested crate did not ride its moving parent: body x={body.Position.X:F2}, expected ~5");
        Assert.True(MathF.Abs(child.LocalTransform.Position.X) < 0.2f,
            $"crate local pose should stay authored, got x={child.LocalTransform.Position.X:F2}");
        Assert.True(MathF.Abs(body.LinearVelocity.Length()) < 0.5f,
            $"crate should be at rest after the parent stops, velocity={body.LinearVelocity.Length():F2}");
    }

    [Fact]
    public void NestedContinuousKinematic_PublishesVelocityWhileMoving()
    {
        var (root, system, backend) = CreateHarness();
        _ = backend;

        var world = OpenWorld(root);

        var parent = new Element("Group");
        parent.LocalTransform = new TRS(Vector3.Zero, Quaternion.Identity, Vector3.One);

        var platform = new Element("Platform");
        platform.LocalTransform = new TRS(new Vector3(-20f, 1f, 0f), Quaternion.Identity, Vector3.One);
        platform.AddComponent(new ColliderComponent(MeshShape.Box, 4f, 0.5f, 4f));
        platform.AddComponent(new PhysicsBodyComponent
        {
            BodyType = PhysicsBodyType.Kinematic,
            ContinuousKinematicMotion = true,
            GravityScale = 0f,
        });
        parent.AddChild(platform);
        world.AddElement(parent);

        var bodyComponent = platform.GetComponent<PhysicsBodyComponent>()!;

        for (int i = 0; i < 30; i++)
            system.Update(Dt);
        Assert.NotNull(bodyComponent.Body);

        for (int i = 0; i < 120; i++)
        {
            TRS transform = platform.LocalTransform;
            transform.Position += new Vector3(2f * Dt, 0f, 0f);
            platform.LocalTransform = transform;
            system.Update(Dt);
        }

        var body = bodyComponent.Body!;
        Assert.True(MathF.Abs(body.LinearVelocity.X - 2f) < 0.4f,
            $"nested continuous mover should publish its step velocity, got vx={body.LinearVelocity.X:F2} " +
            "(nested movers were teleported instead)");
        Assert.InRange(body.Position.X, -16.6f, -15.6f);
    }

    [Fact]
    public void NestedLegacyCharacter_BecomesCharacterControllerWithWorldRotation()
    {
        var (root, system, backend) = CreateHarness();
        CreateGround(backend);

        var world = OpenWorld(root);

        var parent = new Element("Group");
        parent.LocalTransform = new TRS(
            new Vector3(5f, 0f, 0f),
            Quaternion.CreateFromYawPitchRoll(MathF.PI / 2f, 0f, 0f),
            Vector3.One);

        var child = new Element("Avatar");
        child.LocalTransform = new TRS(
            new Vector3(0f, 1f, 0f),
            Quaternion.CreateFromYawPitchRoll(30f * MathF.PI / 180f, 0f, 0f),
            Vector3.One);
        child.AddComponent(new LocomotionComponent());
        child.AddComponent(new ColliderComponent(MeshShape.Capsule, 0.7f, 1.8f, 0.7f));
        child.AddComponent(new PhysicsBodyComponent
        {
            BodyType = PhysicsBodyType.Kinematic,
            GroundProbeDistance = 1f,
        });
        parent.AddChild(child);
        world.AddElement(parent);

        for (int i = 0; i < 30; i++)
            system.Update(Dt);

        var body = child.GetComponent<PhysicsBodyComponent>()!.Body!;
        Assert.NotNull(body);
        Assert.True(body.IsCharacterController,
            "a nested locomotion element should still resolve to a character controller");

        Vector3 bodyForward = Vector3.Transform(-Vector3.UnitZ, body.Rotation);
        Matrix4x4 worldMatrix = child.WorldTransform;
        var elementForward = new Vector3(-worldMatrix.M31, -worldMatrix.M32, -worldMatrix.M33);
        if (elementForward.LengthSquared() > 1e-8f)
            elementForward = Vector3.Normalize(elementForward);

        Assert.True(Vector3.Dot(bodyForward, elementForward) > 0.99f,
            $"character body rotation should be the element's world rotation: body fwd={bodyForward}, element fwd={elementForward}");
    }

    private static (GameRoot Root, PhysicsLocomotionSystem System, PhysicsService Backend) CreateHarness()
    {
        var root = new GameRoot();
        var backend = new PhysicsService
        {
            AutoStep = false,
            Gravity = new Vector3(0f, -9.81f, 0f),
            MaxSubStep = Dt,
            MaxSubStepsPerCall = 8,
        };
        backend.Initialize(root);
        root.Registry.Register("Physics", backend);

        var system = new PhysicsLocomotionSystem(root);
        system.Initialize(root);
        return (root, system, backend);
    }

    private static World OpenWorld(GameRoot root)
        => root.WorldManager.OpenWorld(new World("Nested"), focus: true).World;

    private static void CreateGround(IPhysicsBackend backend)
    {
        backend.CreateBody(new PhysicsBodyDesc(
            new Vector3(0f, -0.5f, 0f),
            Quaternion.Identity,
            MeshShape.Box,
            new Vector3(200f, 1f, 200f),
            mass: 1f,
            type: PhysicsBodyType.Kinematic,
            gravityScale: 0f,
            canSleep: false));
    }
}
