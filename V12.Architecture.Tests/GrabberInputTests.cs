using System.Numerics;
using V12.Basic.Components;
using V12.Basic.Grabbing;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// A grab press is latched: a click that goes down and back up between two
/// fixed steps must still grab. The aim also survives a single missed cast, so
/// the hover highlight does not blink.
/// </summary>
public sealed class GrabberInputTests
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

        /// <summary>Integrates the angular velocity the grabber writes, so a test
        /// can observe the orientation the grab is driving toward.</summary>
        public void Integrate(float dt)
        {
            float speed = AngularVelocity.Length();
            if (speed <= 1e-5f)
                return;

            var axis = AngularVelocity / speed;
            Rotation = Quaternion.Normalize(
                Quaternion.CreateFromAxisAngle(axis, speed * dt) * Rotation);
        }
    }

    private sealed class FakePhysics : IPhysicsBackend
    {
        public int Priority => 1000;
        public bool AutoStep { get; set; }
        public Vector3 Gravity { get; set; }
        public IPhysicsBody? Target { get; set; }

        public IPhysicsBody CreateBody(in PhysicsBodyDesc desc) => new FakeBody();
        public void DestroyBody(IPhysicsBody body) { }

        public bool Raycast(in Ray ray, out RaycastHit hit)
        {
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

    private static (GameRoot Root, GrabberComponent Grabber, FakePhysics Physics) CreateGrabber()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("GrabInputWorld");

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

        var grabber = new GrabberComponent { RequireGrabbable = true };
        player.AddComponent(grabber);

        return (root, grabber, physics);
    }

    [Fact]
    public void DesktopTapBetweenFixedStepsStillGrabs()
    {
        var (root, grabber, _) = CreateGrabber();
        var input = root.Registry.Get<InputService>();
        Assert.NotNull(input);

        input!.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonDown,
            Name = "mouse_left",
            Button = PointerButton.Left,
            IsPressed = true,
        });
        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonUp,
            Name = "mouse_left",
            Button = PointerButton.Left,
            IsPressed = false,
        });

        grabber.Update(1f / 60f);

        Assert.True(grabber.IsHolding);
        Assert.Same("Target", grabber.HeldElement?.Name);
    }

    [Fact]
    public void HeldRotationTracksOnlyTheAimDeltaFromTheGrabFacing()
    {
        var (root, grabber, physics) = CreateGrabber();

        // The object is already rotated 90 deg about Y when grabbed, and the
        // grabber is aiming straight down -Z.
        var body = (FakeBody)physics.Target!;
        var objectRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f);
        body.Rotation = objectRotation;

        var input = root.Registry.Get<InputService>()!;
        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonDown,
            Name = "mouse_left",
            Button = PointerButton.Left,
            IsPressed = true,
        });
        grabber.Update(1f / 60f);
        Assert.True(grabber.IsHolding);

        // Same aim for a tick: a grab must not impart the grab-time aim
        // rotation, so the held body keeps its authored orientation.
        grabber.Update(1f / 60f);
        Assert.True(
            Quaternion.Dot(Quaternion.Normalize(body.Rotation), objectRotation) > 0.9999f,
            $"grabbing must not rotate the object; dot={Quaternion.Dot(body.Rotation, objectRotation):F4}");

        // Turn the aim 90 deg: the body turns by that delta on top of its own
        // orientation, not by (aim * body * aim^-1).
        var aimTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f);
        setAim(grabber, aimTurn);

        for (int i = 0; i < 120; i++)
        {
            grabber.Update(1f / 60f);
            body.Integrate(1f / 60f);
        }

        var expected = aimTurn * objectRotation;
        Assert.True(
            Quaternion.Dot(Quaternion.Normalize(body.Rotation), expected) > 0.999f,
            $"body should be aimDelta * original; dot={Quaternion.Dot(Quaternion.Normalize(body.Rotation), expected):F4}");
    }

    /// <summary>Rotates the player the grabber aims from (the camera is a child,
    /// so its world rotation follows once).</summary>
    private static void setAim(GrabberComponent grabber, Quaternion turn)
    {
        var owner = grabber.Owner!;
        owner.LocalTransform = new TRS(owner.LocalTransform.Position, turn, Vector3.One);
    }

    [Fact]
    public void AimSurvivesASingleMissedCast()
    {
        var (_, grabber, physics) = CreateGrabber();

        grabber.Update(1f / 60f);
        Assert.NotNull(grabber.Aimed);

        physics.Target = null;
        grabber.Update(1f / 60f);

        // One missed tick must not blink the highlight off.
        Assert.NotNull(grabber.Aimed);

        // A real look-away clears after the grace window.
        for (int i = 0; i < 8; i++)
            grabber.Update(1f / 60f);

        Assert.Null(grabber.Aimed);
    }
}
