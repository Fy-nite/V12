using System;
using System.Numerics;
using V12.Basic;
using V12.Basic.Building;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using V12.Gravity;
using V12.Gravity.Components;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The gravity-aligned player addon: <see cref="SphericalWalkMotionMode"/> +
/// <see cref="GravityAlignedBodyStep"/> selected by
/// <see cref="PlayerRigComponent.GravityAligned"/>. The player stack is world-up
/// by default, so these cover the parts that have to change on a planet:
/// heading stays tangent, jump leaves the surface instead of going +Y, radial
/// velocity is not mistaken for horizontal, and the body stays on the sphere
/// while walking.
/// </summary>
public sealed class SphericalPlayerTests
{
    // ── up from the field ───────────────────────────────────────────────────

    [Fact]
    public void GravityUp_PointsAwayFromTheSource()
    {
        var root = RootWithField(out _);

        var northPole = GravityUp.At(root, new Vector3(0f, 10f, 0f));
        var equator = GravityUp.At(root, new Vector3(10f, 0f, 0f));
        var southPole = GravityUp.At(root, new Vector3(0f, -10f, 0f));

        Assert.Equal(1f, northPole.Y, 3);
        Assert.Equal(1f, equator.X, 3);
        Assert.Equal(-1f, southPole.Y, 3);
    }

    [Fact]
    public void GravityUp_FallsBackToWorldUpWhenThereIsNoGravity()
    {
        var root = new GameRoot();

        Assert.Equal(Vector3.UnitY, GravityUp.At(root, new Vector3(5f, 5f, 5f)));
    }

    // ── motion mode ─────────────────────────────────────────────────────────

    /// <summary>
    /// Walking north from the pole to the equator must keep the heading on the
    /// tangent plane and the body upright relative to the surface. A world-XZ
    /// basis (the planar mode) would drift off the tangent and tilt the view.
    /// </summary>
    [Fact]
    public void SphericalMode_WalksFromPoleToEquatorWithALevelBasis()
    {
        var root = RootWithField(out _);
        var world = root.CreateWorld("SphericalWalk");
        var element = new Element("Body");
        world.AddElement(element);

        var mode = new SphericalWalkMotionMode { MoveSpeed = 5f, GroundAcceleration = 1000f };
        var remote = new RemoteInputSource();
        remote.Write(new PlayerIntent { Move = new Vector2(0f, 1f) });

        var body = new PlayerBody
        {
            Position = new Vector3(0f, Surface, 0f),
            Grounded = true,
            Yaw = 0f,
        };

        var context = new PlayerContext(root, element, 1f / 60f);
        mode.Enter(context, ref body);

        // Integrate a point on the sphere: the mode only shapes velocity, so the
        // test walks the tangent and re-projects to the surface each tick, the
        // way the physics backend keeps the body there.
        Vector3 start = body.Position;
        for (int i = 0; i < 1200; i++)
        {
            var intent = default(PlayerIntent);
            remote.Sample(context, ref intent);

            var command = default(PlayerCommand);
            mode.Tick(context, intent, ref body, ref command);

            body.Position += command.DesiredVelocity * context.DeltaTime;
            body.Position = Vector3.Normalize(body.Position) * Surface;
            body.Velocity = command.DesiredVelocity;
            body.Grounded = true;
        }

        var up = Vector3.Normalize(body.Position);
        var bodyUp = Vector3.Transform(Vector3.UnitY, body.Orientation);
        var heading = Vector3.Transform(-Vector3.UnitZ, body.Orientation);

        Assert.True(body.HasOrientation, "the mode must publish the surface orientation");
        Assert.True(Vector3.Dot(bodyUp, up) > 0.999f,
            $"body up should match the surface normal, dot={Vector3.Dot(bodyUp, up):F4}");
        // 0.005 rad is 0.3 degrees: after 1200 re-projections the quaternion
        // round-trip carries this much float noise, which is not a basis error.
        Assert.True(MathF.Abs(Vector3.Dot(heading, up)) < 5e-3f,
            $"heading must stay tangent, dot={Vector3.Dot(heading, up):F4}");
        Assert.True(Vector3.Distance(start, body.Position) > 60f,
            $"player should have walked a long way, moved {Vector3.Distance(start, body.Position):F1} m");
    }

    [Fact]
    public void SphericalMode_TurnsAroundTheLocalUp()
    {
        var root = RootWithField(out _);
        var world = root.CreateWorld("SphericalLook");
        var element = new Element("Body");
        world.AddElement(element);

        var mode = new SphericalWalkMotionMode { LookSpeed = 1f };
        var body = new PlayerBody
        {
            // +X equator: up is +X and the -Z heading is tangent, so the turn is
            // observable (the -Z equator would face straight into the planet).
            Position = new Vector3(Surface, 0f, 0f),
            Grounded = true,
            Yaw = 0f,
        };

        var context = new PlayerContext(root, element, 0.5f);
        mode.Enter(context, ref body);

        var up = GravityUp.At(root, body.Position);
        var before = mode.Forward;

        var command = default(PlayerCommand);
        mode.Tick(context, new PlayerIntent { Look = new Vector2(1f, 0f) }, ref body, ref command);

        var after = Vector3.Transform(-Vector3.UnitZ, body.Orientation);

        // Look speed 1 rad/s for 0.5 s turns the heading 0.5 rad, about the local
        // up rather than world Y.
        Assert.True(MathF.Abs(Vector3.Dot(after, up)) < 1e-3f,
            $"heading must stay tangent, dot={Vector3.Dot(after, up):F4}");
        Assert.Equal(MathF.Cos(0.5f), Vector3.Dot(before, after), 2);

        var axis = Vector3.Normalize(Vector3.Cross(before, after));
        Assert.True(MathF.Abs(Vector3.Dot(axis, up)) > 0.999f,
            $"the turn axis should be the local up, got {axis}");
    }

    // ── body step ───────────────────────────────────────────────────────────

    [Fact]
    public void GravityAlignedStep_JumpsAwayFromTheSurface()
    {
        var root = RootWithField(out _);
        var physics = new FakePhysicsBody
        {
            IsCharacterController = false,
            IsOnFloor = true,
            Position = new Vector3(Surface, 0f, 0f),   // equator, up is +X
            Mass = 2f,
        };

        var step = new GravityAlignedBodyStep(physics, character: false) { JumpSpeed = 5f };
        var body = new PlayerBody { Grounded = true };
        var context = new PlayerContext(root, new Element("Body"), 0.02f);

        step.Read(context, ref body);
        step.Apply(context, new PlayerCommand { Jump = true }, ref body);

        // Tolerances replace the exact-equal used for the planar step because
        // up here is normalized from the field rather than exactly 1.
        Assert.Equal(10f, physics.LastImpulse.X, 2);
        Assert.Equal(0f, physics.LastImpulse.Y, 2);
        Assert.Equal(0f, physics.LastImpulse.Z, 2);
    }

    [Fact]
    public void GravityAlignedStep_LeavesRadialVelocityAlone()
    {
        var root = RootWithField(out _);
        var physics = new FakePhysicsBody
        {
            IsCharacterController = false,
            IsOnFloor = true,
            Position = new Vector3(Surface, 0f, 0f),   // up is +X
            Mass = 1f,
            LinearVelocity = new Vector3(-3f, 0f, 0f), // falling toward the centre
        };

        var step = new GravityAlignedBodyStep(physics, character: false)
        {
            GroundAcceleration = 10f,
            AirAcceleration = 10f,
        };
        var body = new PlayerBody { Grounded = true };
        var context = new PlayerContext(root, new Element("Body"), 0.05f);

        step.Read(context, ref body);
        step.Apply(context,
            new PlayerCommand { DesiredVelocity = new Vector3(0f, 0f, 5f) }, ref body);

        // The tangent request must not become a radial push: on a sphere "Y" is
        // not vertical, so the planar step's XZ-only shaping would be wrong.
        Assert.Equal(0f, physics.LastImpulse.X, 3);
        Assert.True(physics.LastImpulse.Z > 0f,
            $"the tangent request should push along +Z, got {physics.LastImpulse}");
    }

    [Fact]
    public void CharacterStep_PreservesRadialSpeedAndJumpsAlongUp()
    {
        var root = RootWithField(out _);
        var physics = new FakePhysicsBody
        {
            IsCharacterController = true,
            IsOnFloor = true,
            Position = new Vector3(Surface, 0f, 0f),
            LinearVelocity = new Vector3(-4f, 0f, 0f),
        };

        var step = new GravityAlignedBodyStep(physics, character: true) { JumpSpeed = 6f };
        var body = new PlayerBody { Grounded = true };
        var context = new PlayerContext(root, new Element("Body"), 0.02f);

        step.Read(context, ref body);
        step.Apply(context,
            new PlayerCommand { DesiredVelocity = new Vector3(0f, 0f, 3f), Jump = true }, ref body);

        Assert.Equal(6f, physics.LinearVelocity.X, 2);
        Assert.Equal(3f, physics.LinearVelocity.Z, 2);
    }

    /// <summary>
    /// The out-of-bounds reset is optional. Off, physics owns the body wherever
    /// it ends up; on, the rig returns it to spawn as before. Both use the same
    /// authored threshold so toggling does not need a retune.
    /// </summary>
    [Fact]
    public void FallResetSwitch_ControlsWhetherTheRigReturnsToSpawn()
    {
        var farBelow = new Vector3(2f, -100f, 0f);
        var spawn = new Vector3(2f, 0f, 0f);

        var without = RunFallingRig(farBelow, fallReset: false);
        Assert.Equal(farBelow, without.Position);

        var with = RunFallingRig(farBelow, fallReset: true);
        Assert.Equal(spawn, with.Position);
    }

    private static FakePhysicsBody RunFallingRig(Vector3 position, bool fallReset)
    {
        var root = new GameRoot();
        var world = root.CreateWorld("FallReset");
        var element = new Element("PlayerBody");
        element.LocalTransform = new TRS(new Vector3(2f, 0f, 0f), Quaternion.Identity, Vector3.One);

        var fake = new FakePhysicsBody
        {
            IsCharacterController = false,
            IsOnFloor = false,
            Position = position,
            Mass = 1f,
        };
        element.AddComponent(new PhysicsBodyComponent { Body = fake });
        var rig = new PlayerRigComponent
        {
            PhysicsBody = true,
            Walk = true,
            NullInput = true,
            FallReset = fallReset,
            FallResetHeight = -8f,
        };
        element.AddComponent(rig);
        world.AddElement(element);

        // Attach seeds the spawn pose onto the body, so move it out of bounds
        // afterwards; the tick under test is the one that decides.
        fake.Position = position;

        rig.Update(1f / 60f);
        return fake;
    }

    // ── end to end ──────────────────────────────────────────────────────────

    /// <summary>
    /// The whole rig on a real sphere: a dynamic player with
    /// <see cref="PlayerRigComponent.GravityAligned"/> walks for ten seconds and
    /// must stay on the surface, with the published orientation tracking the
    /// local normal. This is the case the stock rig fails: it keeps world up, so
    /// the radial component is treated as horizontal and the body slides off.
    /// </summary>
    [Fact]
    public void PlayerWalksOnASphereWithoutLeavingTheSurface()
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);
        root.PhysicsBackend!.Gravity = Vector3.Zero;
        root.Initialize();

        var world = new World("SphericalPlayer") { TickingEnabled = true };

        var planet = new Element("planet");
        planet.LocalTransform = new TRS(Vector3.Zero, Quaternion.Identity, new Vector3(1f));
        planet.AddComponent(new GravitySourceComponent
        {
            Mu = 9.81f * Surface * Surface,
            SurfaceRadius = Surface,
        });
        world.AddElement(planet);

        var shell = new Element("shell");
        var (points, indices) = UvSphere(32, 48, Surface);
        shell.AddComponent(new StaticMesh(points, indices));
        shell.AddComponent(new MeshRendererComponent());
        shell.AddComponent(new PhysicsBodyComponent { BodyType = PhysicsBodyType.Static });
        shell.AddComponent(new MeshColliderComponent());
        planet.AddChild(shell);

        var player = new Element("PlayerBody");
        player.LocalTransform = new TRS(new Vector3(0f, Surface + 2f, 0f), Quaternion.Identity, Vector3.One);
        player.AddComponent(new RigidBodyComponent { Mass = 75f, CanSleep = false });
        player.AddCollider(MeshShape.Capsule, 0.7f, 1.8f, 0.7f);
        var bodyComponent = new PhysicsBodyComponent
        {
            BodyType = PhysicsBodyType.Dynamic,
            GravityScale = 1f,
            GroundProbeDistance = 1.2f,
            LockRotation = true,
        };
        player.AddComponent(bodyComponent);
        var rig = new PlayerRigComponent
        {
            PhysicsBody = true,
            Walk = true,
            GravityAligned = true,
            MoveSpeed = 4f,
        };
        player.AddComponent(rig);
        rig.SetInputSource(new RemoteInputSource());
        ((RemoteInputSource)rig.InputSource!).Write(new PlayerIntent { Move = new Vector2(0f, 1f) });
        world.AddElement(player);

        var session = root.WorldManager.OpenWorld(world, focus: true);
        try
        {
            for (int i = 0; i < 600; i++)
                root.FixedUpdate(1f / 60f);

            Assert.NotNull(bodyComponent.Body);
            Vector3 position = bodyComponent.Body!.Position;
            float radius = position.Length();

            Assert.True(radius is > Surface - 1.5f and < Surface + 2.5f,
                $"player should stay on the surface, r={radius:F2}");
            Assert.True(Vector3.Distance(position, new Vector3(0f, Surface, 0f)) > 5f,
                "player should have walked along the surface");

            var up = Vector3.Normalize(position);
            var bodyUp = Vector3.Transform(Vector3.UnitY, rig.Body.Orientation);
            Assert.True(rig.Body.HasOrientation);
            Assert.True(Vector3.Dot(bodyUp, up) > 0.95f,
                $"body up should follow the surface normal, dot={Vector3.Dot(bodyUp, up):F3}");
        }
        finally
        {
            root.CloseWorld(session);
        }
    }

    /// <summary>
    /// The view rig puts the floor under the body along the body's own down. A
    /// world-Y offset (the old behaviour) would park the camera beside the player
    /// on the equator instead of under them.
    /// </summary>
    [Fact]
    public void ViewRig_PlacesTheFloorAlongLocalDown()
    {
        var root = RootWithField(out _);
        var world = root.CreateWorld("SphericalView");

        var bodyElement = new Element("PlayerBody");
        bodyElement.LocalTransform = new TRS(
            new Vector3(Surface, 0f, 0f), Quaternion.Identity, Vector3.One);
        var fake = new FakePhysicsBody
        {
            IsCharacterController = false,
            IsOnFloor = true,
            Position = new Vector3(Surface, 0f, 0f),
            Mass = 1f,
        };
        bodyElement.AddComponent(new PhysicsBodyComponent { Body = fake });
        var rig = new PlayerRigComponent
        {
            PhysicsBody = true,
            Walk = true,
            GravityAligned = true,
        };
        bodyElement.AddComponent(rig);
        world.AddElement(bodyElement);

        var player = new Element("Player");
        player.LocalTransform = new TRS(
            new Vector3(Surface, 0f, 0f), Quaternion.Identity, Vector3.One);
        var viewRig = new PlayerViewRigComponent { FloorOffset = 0.9f };
        player.AddComponent(viewRig);
        world.AddElement(player);

        rig.Update(0.02f);
        viewRig.Update(0.02f);

        var expected = new Vector3(Surface - 0.9f, 0f, 0f); // 0.9 m toward the centre
        var actual = player.LocalTransform.Position;

        Assert.True(Vector3.Distance(expected, actual) < 0.05f,
            $"floor rig should sit along local down, expected {expected}, got {actual}");
    }

    // ── harness ─────────────────────────────────────────────────────────────

    private const float Surface = 50f;

    /// <summary>
    /// A root whose backend already has one point-mass field, without the
    /// gravity system (it would rebuild the field from components each tick and
    /// wipe a field added by hand).
    /// </summary>
    private static GameRoot RootWithField(out GameRoot root)
    {
        root = new GameRoot();
        var physics = new V12.Physics.PhysicsService { Gravity = Vector3.Zero };
        root.Registry.Register("PhysicsService", physics);
        root.Initialize();

        var field = new GravityField();
        field.Add(Vector3.Zero, 9.81f * Surface * Surface, Surface);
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

        public Vector3 LastImpulse { get; private set; }

        public void AddForce(Vector3 force) { }
        public void AddTorque(Vector3 torque) { }
        public void AddImpulse(Vector3 impulse) => LastImpulse = impulse;
        public void SetKinematic(bool kinematic) { }
    }

    private static (double[] Points, uint[] Indices) UvSphere(
        int stacks, int slices, double radius)
    {
        var points = new double[(stacks + 1) * (slices + 1) * 3];
        int v = 0;
        for (int i = 0; i <= stacks; i++)
        {
            double phi = Math.PI * i / stacks;
            double y = Math.Cos(phi) * radius;
            double r = Math.Sin(phi) * radius;
            for (int j = 0; j <= slices; j++)
            {
                double theta = 2.0 * Math.PI * j / slices;
                points[v++] = r * Math.Cos(theta);
                points[v++] = y;
                points[v++] = r * Math.Sin(theta);
            }
        }

        var indices = new uint[stacks * slices * 6];
        int t = 0;
        for (int i = 0; i < stacks; i++)
        {
            for (int j = 0; j < slices; j++)
            {
                uint a = (uint)(i * (slices + 1) + j);
                uint b = a + 1;
                uint c = (uint)((i + 1) * (slices + 1) + j);
                uint d = c + 1;
                indices[t++] = a; indices[t++] = b; indices[t++] = c;
                indices[t++] = b; indices[t++] = d; indices[t++] = c;
            }
        }

        return (points, indices);
    }
}
