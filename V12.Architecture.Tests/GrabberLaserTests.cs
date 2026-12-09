using System.Numerics;
using V12.Basic.Components;
using V12.Basic.Grabbing;
using V12.Basic.Tools;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The grabber must use the shared LaserComponent hit when one is available,
/// and must not cast its own ray. The fake backend counts raycasts so the test
/// can prove the shared path was taken.
/// </summary>
public sealed class GrabberLaserTests
{
    private sealed class FakeBody : IPhysicsBody
    {
        public Vector3 Position { get; set; }
        public Quaternion Rotation { get; set; } = Quaternion.Identity;
        public Vector3 LinearVelocity { get; set; }
        public Vector3 AngularVelocity { get; set; }
        public bool IsDynamic { get; set; } = true;
        public bool IsCharacterController => false;
        public bool IsOnFloor => false;
        public bool LockRotation { get; set; }
        public float Mass { get; set; } = 1f;
        public float GravityScale { get; set; } = 1f;

        public void AddForce(Vector3 force) { }
        public void AddTorque(Vector3 torque) { }
        public void SetKinematic(bool kinematic) => IsDynamic = !kinematic;
    }

    private sealed class FakePhysics : IPhysicsBackend
    {
        public int Priority => 1000;
        public bool AutoStep { get; set; }
        public Vector3 Gravity { get; set; }
        public int Raycasts { get; private set; }
        public IPhysicsBody? Target { get; set; }

        public IPhysicsBody CreateBody(in PhysicsBodyDesc desc) => new FakeBody();
        public void DestroyBody(IPhysicsBody body) { }

        public bool Raycast(in Ray ray, out RaycastHit hit)
        {
            Raycasts++;

            if (Target == null)
            {
                hit = default;
                return false;
            }

            hit = new RaycastHit
            {
                Body = Target,
                Point = ray.Origin + ray.Direction * 2f,
                Normal = -ray.Direction,
                Distance = 2f,
            };
            return true;
        }

        public void Step(float deltaTime) { }
        public Vector3 MoveKinematic(IPhysicsBody body, Vector3 delta) => delta;
    }

    [Fact]
    public void GrabberUsesTheSharedLaserHit()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("LaserGrabWorld");

        var player = new Element("Player");
        world.AddElement(player);

        var camera = new Element("DesktopCamera");
        camera.LocalTransform = new TRS(new Vector3(0f, 1.6f, 0f), Quaternion.Identity, Vector3.One);
        camera.AddComponent(new CameraComponent
        {
            Fov = 70f,
            NearClip = 0.05f,
            FarClip = 100f,
            IsCurrent = true,
        });
        player.AddChild(camera);

        var target = new Element("Target");
        target.LocalTransform = new TRS(new Vector3(0f, 1.6f, -2f), Quaternion.Identity, Vector3.One);
        var grabbable = new GrabbableComponent();
        var body = new FakeBody { Position = new Vector3(0f, 1.6f, -2f) };
        target.AddComponent(grabbable);
        target.AddComponent(new PhysicsBodyComponent
        {
            BodyType = PhysicsBodyType.Dynamic,
            Body = body,
        });
        world.AddElement(target);

        var physics = new FakePhysics { Target = body };
        root.Registry.Register("FakePhysics", physics);

        var laser = new LaserComponent { Length = 6f };
        player.AddComponent(laser);

        var grabber = new GrabberComponent { RequireGrabbable = true };
        player.AddComponent(grabber);

        laser.Update(0.1f);

        Assert.True(laser.HasHit);
        Assert.Same(target, laser.Hit.Element);
        Assert.Equal(1, physics.Raycasts);

        Assert.True(grabber.TryGetAimedGrabbable(out var aimed));
        Assert.Same(grabbable, aimed);
        Assert.Equal(1, physics.Raycasts);

        var input = root.Registry.Get<InputService>();
        Assert.NotNull(input);
        input!.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonDown,
            Name = "mouse_left",
            Button = PointerButton.Left,
            IsPressed = true,
        });

        grabber.Update(0.1f);

        Assert.True(grabber.IsHolding);
        Assert.Same(target, grabber.HeldElement);
        Assert.True(grabbable.IsHeld);

        // The laser's one cast is the only cast. If the grabber had fallen
        // back to its own ray, the fake backend would report two.
        Assert.Equal(1, physics.Raycasts);
    }
}
