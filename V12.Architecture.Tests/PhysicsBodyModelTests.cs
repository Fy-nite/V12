using System.Numerics;
using V12.Basic.Building;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Interfaces.Physics;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Covers the generic physics body model: <see cref="PhysicsBodyType"/> mapping,
/// the legacy <see cref="PhysicsBodyDesc"/> constructor, and the
/// <see cref="PhysicsBodyComponent"/> velocity pass-through.
/// </summary>
public sealed class PhysicsBodyModelTests
{
    [Fact]
    public void LegacyDesc_MapsFlagsToBodyType()
    {
        var pos = Vector3.Zero;
        var rot = Quaternion.Identity;
        var size = Vector3.One;

        var dynamicBody = new PhysicsBodyDesc(pos, rot, MeshShape.Box, size,
            mass: 2f, isKinematic: false);
        Assert.Equal(PhysicsBodyType.Dynamic, dynamicBody.Type);
        Assert.False(dynamicBody.IsKinematic);
        Assert.False(dynamicBody.IsCharacterController);

        var kinematicBody = new PhysicsBodyDesc(pos, rot, MeshShape.Box, size,
            isKinematic: true);
        Assert.Equal(PhysicsBodyType.Kinematic, kinematicBody.Type);
        Assert.True(kinematicBody.IsKinematic);
        Assert.False(kinematicBody.IsCharacterController);

        var characterBody = new PhysicsBodyDesc(pos, rot, MeshShape.Capsule, size,
            isKinematic: true, isCharacterController: true);
        Assert.Equal(PhysicsBodyType.Character, characterBody.Type);
        Assert.True(characterBody.IsKinematic);
        Assert.True(characterBody.IsCharacterController);
    }

    [Fact]
    public void Desc_NewConstructorCarriesSettings()
    {
        var desc = new PhysicsBodyDesc(Vector3.Zero, Quaternion.Identity, MeshShape.Box, Vector3.One,
            mass: 5f, type: PhysicsBodyType.Dynamic, gravityScale: 0.5f,
            linearDamping: 0.2f, angularDamping: 0.3f, canSleep: false);

        Assert.Equal(5f, desc.Mass);
        Assert.Equal(PhysicsBodyType.Dynamic, desc.Type);
        Assert.Equal(0.5f, desc.GravityScale);
        Assert.Equal(0.2f, desc.LinearDamping);
        Assert.Equal(0.3f, desc.AngularDamping);
        Assert.False(desc.CanSleep);
    }

    [Fact]
    public void Component_BodyTypeDrivesLegacyIsKinematic()
    {
        var body = new PhysicsBodyComponent();

        Assert.Equal(PhysicsBodyType.Dynamic, body.BodyType);
        Assert.False(body.IsKinematic);

        body.IsKinematic = true;
        Assert.Equal(PhysicsBodyType.Kinematic, body.BodyType);

        body.BodyType = PhysicsBodyType.Character;
        Assert.True(body.IsKinematic);

        body.BodyType = PhysicsBodyType.Dynamic;
        Assert.False(body.IsKinematic);
    }

    [Fact]
    public void Component_VelocityAndForceForwardToBody()
    {
        var body = new PhysicsBodyComponent();
        Assert.Equal(Vector3.Zero, body.LinearVelocity);
        Assert.False(body.IsOnFloor);

        // Written before the backend body exists: queued and readable back.
        body.LinearVelocity = new Vector3(1f, 2f, 3f);
        Assert.Equal(new Vector3(1f, 2f, 3f), body.LinearVelocity);

        var fake = new FakeBody { IsOnFloor = true };
        body.Body = fake;

        body.LinearVelocity = new Vector3(4f, 5f, 6f);
        Assert.Equal(new Vector3(4f, 5f, 6f), fake.LinearVelocity);
        Assert.True(body.IsOnFloor);

        body.AddForce(new Vector3(0f, 10f, 0f));
        Assert.Equal(new Vector3(0f, 10f, 0f), fake.LastForce);

        body.AddImpulse(new Vector3(0f, 2f, 0f));
        Assert.Equal(new Vector3(0f, 2f, 0f), fake.LastImpulse);

        body.AddAngularImpulse(new Vector3(1f, 0f, 0f));
        Assert.Equal(new Vector3(1f, 0f, 0f), fake.LastAngularImpulse);

        body.BodyMass = 5f;
        Assert.Equal(5f, fake.Mass);
    }

    [Fact]
    public void AddPhysics_WithType_SetsBodyType()
    {
        var element = new Element("Player");
        var body = element.AddPhysics(PhysicsBodyType.Character, gravityScale: 0.25f);

        Assert.Equal(PhysicsBodyType.Character, body.BodyType);
        Assert.Equal(0.25f, body.GravityScale);
        Assert.True(body.IsKinematic);
    }

    [Fact]
    public void PhysicsBodySubclass_IsFoundByEveryPhysicsLookup()
    {
        var element = new Element("Hover");
        var hover = new HoverBody { HoverHeight = 2.5f };
        element.AddComponent(hover);

        Assert.Same(hover, element.GetComponent<PhysicsBodyComponent>());
        Assert.Contains(hover, element.GetComponents<PhysicsBodyComponent>());
        Assert.Equal(2.5f, hover.HoverHeight);
    }

    [Fact]
    public void PhysicsBodySubclass_UpdateDrivesTheBackendBody()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("CustomPhysics");
        var element = new Element("Hover");
        var hover = new HoverBody { HoverHeight = 4f };
        var fake = new FakeBody { IsDynamic = true };
        hover.Body = fake;
        element.AddComponent(hover);
        world.AddElement(element);

        world.Update(0.016f);

        Assert.Equal(1, hover.Updates);
        Assert.Equal(new Vector3(0f, 4f, 0f), fake.LastForce);
    }

    [Fact]
    public void PhysicsBodySubclass_SerializesItsOwnSettings()
    {
        var element = new Element("Hover");
        element.AddComponent(new HoverBody { HoverHeight = 3.5f });

        string xml = V12.WorldML.WorldMLSerializer.Serialize(new[] { element }, "CustomPhysics");

        Assert.Contains("HoverBody", xml);
        Assert.Contains("HoverHeight", xml);
    }

    private sealed class HoverBody : PhysicsBodyComponent
    {
        public float HoverHeight { get; set; } = 1f;
        public int Updates { get; private set; }

        public override void Update(float deltaTime)
        {
            Updates++;
            Body?.AddForce(Vector3.UnitY * HoverHeight);
        }
    }

    private sealed class FakeBody : IPhysicsBody
    {
        public Vector3 Position { get; set; }
        public Quaternion Rotation { get; set; }
        public Vector3 LinearVelocity { get; set; }
        public Vector3 AngularVelocity { get; set; }
        public bool IsDynamic { get; set; }
        public bool IsCharacterController { get; set; }
        public bool IsOnFloor { get; set; }
        public bool LockRotation { get; set; }
        public float Mass { get; set; } = 1f;
        public float GravityScale { get; set; } = 1f;
        public Vector3 LastForce { get; private set; }
        public Vector3 LastTorque { get; private set; }
        public Vector3 LastImpulse { get; private set; }
        public Vector3 LastAngularImpulse { get; private set; }

        public void AddForce(Vector3 force) => LastForce = force;
        public void AddTorque(Vector3 torque) => LastTorque = torque;
        public void AddImpulse(Vector3 impulse) => LastImpulse = impulse;
        public void AddAngularImpulse(Vector3 impulse) => LastAngularImpulse = impulse;
        public void SetKinematic(bool kinematic) => IsDynamic = !kinematic;
    }
}
