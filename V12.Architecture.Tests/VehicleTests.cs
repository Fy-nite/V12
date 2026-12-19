using System;
using System.Linq;
using System.Numerics;
using V12.Basic.Building;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Basic.Scene;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using V12.Physics;
using V12.Vehicle;
using V12.Vehicle.Drivetrains;
using V12.Vehicle.Building;
using V12.Vehicle.Presets;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Covers the vehicle model in isolation from a renderer: suspension holds the
/// chassis up, throttle accelerates toward -Z, steering right turns right, and
/// brakes stop the car. The same tests catch a sign error in the tire frame,
/// which is otherwise only visible by driving the sample.
/// </summary>
public sealed class VehicleTests
{
    private static readonly Vector3 ChassisSize = new(1.9f, 1.2f, 4.4f);

    [Fact]
    public void TireAndSurfacePresets_ResolveByAuthoringName()
    {
        Assert.Equal("slick", TirePresets.Get("SLICK").Name);
        Assert.True(TirePresets.Get("slick").PeakFriction > TirePresets.Get("street").PeakFriction);
        Assert.True(SurfacePresets.Get("rubber").Friction > SurfacePresets.Get("asphalt").Friction);
        Assert.True(SurfacePresets.Get("ice").Friction < SurfacePresets.Get("asphalt").Friction);
        Assert.Equal("asphalt", SurfacePresets.Get("not-a-surface").Name);
    }

    [Fact]
    public void SuspensionHoldsTheChassisAboveTheGround()
    {
        using var service = CreateService();
        var backend = (IPhysicsBackend)service;
        CreateGround(backend);

        var body = CreateChassis(backend);
        var dynamics = CreateSedanDynamics();

        for (int i = 0; i < 180; i++)
        {
            dynamics.Step(backend, body, null, default, 1f / 60f);
            service.Step(1f / 60f);
        }

        Assert.True(dynamics.AnyGrounded);
        Assert.True(body.Position.Y > 0.6f, $"chassis sank to y={body.Position.Y:F2}");
        Assert.InRange(body.Position.Z, -1f, 1f);
        Assert.All(dynamics.Wheels, wheel => Assert.True(wheel.Grounded));
    }

    [Fact]
    public void ThrottleAcceleratesTowardNegativeZ()
    {
        using var service = CreateService();
        var backend = (IPhysicsBackend)service;
        CreateGround(backend);

        var body = CreateChassis(backend);
        var dynamics = CreateSedanDynamics();
        var intent = new VehicleIntent { Throttle = 1f };

        for (int i = 0; i < 180; i++)
        {
            dynamics.Step(backend, body, null, intent, 1f / 60f);
            service.Step(1f / 60f);
        }

        Assert.True(dynamics.ForwardSpeed > 5f,
            $"forward speed was {dynamics.ForwardSpeed:F2} m/s, z={body.Position.Z:F2}");
        Assert.True(body.Position.Z < -2f,
            $"forward should move toward -Z, got z={body.Position.Z:F2}");
    }

    [Fact]
    public void SteeringRightTurnsRight()
    {
        using var service = CreateService();
        var backend = (IPhysicsBackend)service;
        CreateGround(backend);

        var body = CreateChassis(backend);
        var dynamics = CreateSedanDynamics();

        // Get rolling first so the tires have a slip angle to work with.
        for (int i = 0; i < 120; i++)
        {
            dynamics.Step(backend, body, null, new VehicleIntent { Throttle = 1f }, 1f / 60f);
            service.Step(1f / 60f);
        }

        var straightForward = Vector3.Transform(-Vector3.UnitZ, body.Rotation);

        for (int i = 0; i < 90; i++)
        {
            dynamics.Step(backend, body,
                null,
                new VehicleIntent { Throttle = 0.55f, Steer = 1f },
                1f / 60f);
            service.Step(1f / 60f);
        }

        var forward = Vector3.Transform(-Vector3.UnitZ, body.Rotation);
        Assert.True(forward.X > straightForward.X + 0.1f,
            $"steering right should turn toward +X: before={straightForward}, after={forward}");
        Assert.True(body.Position.X > 0.5f,
            $"the car should have moved right, x={body.Position.X:F2}");
    }

    [Fact]
    public void BrakesReduceSpeed()
    {
        using var service = CreateService();
        var backend = (IPhysicsBackend)service;
        CreateGround(backend);

        var body = CreateChassis(backend);
        var dynamics = CreateSedanDynamics();

        for (int i = 0; i < 150; i++)
        {
            dynamics.Step(backend, body, null, new VehicleIntent { Throttle = 1f }, 1f / 60f);
            service.Step(1f / 60f);
        }

        float speedBefore = dynamics.ForwardSpeed;

        for (int i = 0; i < 150; i++)
        {
            dynamics.Step(backend, body, null, new VehicleIntent { Brake = 1f }, 1f / 60f);
            service.Step(1f / 60f);
        }

        Assert.True(speedBefore > 5f, $"the car never got moving: {speedBefore:F2}");
        Assert.True(dynamics.ForwardSpeed < speedBefore * 0.35f,
            $"brakes did not slow the car: before={speedBefore:F2}, after={dynamics.ForwardSpeed:F2}");
    }

    [Fact]
    public void IceMakesLessGripThanRubber()
    {
        using var service = CreateService();
        var backend = (IPhysicsBackend)service;
        CreateGround(backend);

        var body = CreateChassis(backend);
        var dynamics = CreateSedanDynamics();

        // Give every wheel an explicit ice surface override: this is the same
        // path a SurfaceZoneComponent uses, without needing a zone body.
        var ice = SurfacePresets.Get("ice");
        var setups = System.Linq.Enumerable.ToArray(dynamics.Setups);
        dynamics.Clear();
        foreach (var setup in setups)
        {
            var copy = setup;
            copy.Surface = ice;
            dynamics.AddWheel(copy);
        }

        dynamics.Step(backend, body, null, new VehicleIntent { Throttle = 1f }, 1f / 60f);
        service.Step(1f / 60f);

        for (int i = 0; i < 120; i++)
        {
            dynamics.Step(backend, body, null, new VehicleIntent { Throttle = 1f, Steer = 1f }, 1f / 60f);
            service.Step(1f / 60f);
        }

        Assert.True(dynamics.Wheels[0].Surface.Name == "ice");
        Assert.True(SurfacePresets.Get("ice").Friction < SurfacePresets.Get("rubber").Friction);
    }

    [Fact]
    public void SeatAnchorsThePlayerAndReleasesIt()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("SeatWorld");

        var chassis = new Element("Car");
        world.AddElement(chassis);

        var seatElement = new Element("DriverSeat");
        seatElement.LocalTransform = new TRS(new Vector3(0f, 1f, 0f));
        var seat = new SeatComponent { RiderHeight = 0.9f };
        seatElement.AddComponent(seat);
        chassis.AddChild(seatElement);

        var player = new Element("PlayerBody");
        player.LocalTransform = new TRS(new Vector3(5f, 0.9f, 0f));
        world.AddElement(player);

        var rig = new PlayerRigComponent { Walk = true };
        player.AddComponent(rig);

        var remote = new RemoteInputSource();
        rig.SetInputSource(remote);
        remote.Write(new PlayerIntent { Move = new Vector2(0f, 1f) });
        rig.Update(0.1f);

        Assert.True(seat.TryEnter(rig));
        Assert.True(seat.IsOccupied);
        Assert.IsType<SeatMotionMode>(rig.MotionMode);

        rig.Update(0.05f);

        Assert.Equal(1.9f, rig.Body.Position.Y, 2);
        Assert.Equal(0f, rig.Body.Position.Z, 2);
        Assert.True(rig.Body.HasOrientation);

        seat.Exit();

        Assert.False(seat.IsOccupied);
        Assert.False(rig.Body.HasOrientation);
        Assert.IsNotType<SeatMotionMode>(rig.MotionMode);
        Assert.True(rig.Body.Position.X > 1f,
            $"the player should exit beside the car, x={rig.Body.Position.X:F2}");
    }

    [Fact]
    public void SeatController_EntersAndLeavesTheNearestSeat()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("SeatControllerWorld");
        root.Initialize();
        root.SelectWorld(world);

        var car = world.SpawnVehicle(VehiclePreset.Sedan, Vector3.Zero);

        var player = new Element("PlayerBody");
        player.LocalTransform = new TRS(car.Seat.SeatPosition + new Vector3(0f, 0f, 1.5f));
        world.AddElement(player);

        var rig = new PlayerRigComponent { Walk = true };
        player.AddComponent(rig);

        var controller = new VehicleSeatController { Reach = 6f };
        player.AddComponent(controller);

        Assert.True(controller.TryEnterNearest());
        Assert.Same(car.Seat, controller.Current);
        Assert.True(controller.IsSeated);
        Assert.True(car.Seat.IsOccupied);
        Assert.True(car.Vehicle.HasDriver);
        Assert.Same(car.Vehicle, controller.CurrentVehicle);

        controller.ExitCurrent();

        Assert.False(controller.IsSeated);
        Assert.Null(controller.Current);
        Assert.Null(controller.CurrentVehicle);
        Assert.False(car.Seat.IsOccupied);
    }

    [Fact]
    public void SeatController_RefusesSeatOccupiedByAnotherPlayer()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("SeatOccupancyWorld");
        root.Initialize();
        root.SelectWorld(world);
        root.FindWorldSession(world)!.LocalPlayerId = 42;

        var car = world.SpawnVehicle(VehiclePreset.Sedan, Vector3.Zero);

        var player = new Element("PlayerBody");
        player.LocalTransform = new TRS(car.Seat.SeatPosition + new Vector3(0f, 0f, 1.5f));
        world.AddElement(player);

        var rig = new PlayerRigComponent { Walk = true };
        player.AddComponent(rig);

        var controller = new VehicleSeatController { Reach = 6f };
        player.AddComponent(controller);

        // Another player's replicated occupancy blocks both entry paths.
        car.Seat.OccupantPlayerId = 999;
        Assert.False(controller.TryEnter(car.Seat));
        Assert.False(controller.TryEnterNearest());
        Assert.False(car.Seat.IsOccupied);

        // Free again: entry stamps our id, exit clears it.
        car.Seat.OccupantPlayerId = 0;
        Assert.True(controller.TryEnterNearest());
        Assert.True(car.Seat.IsOccupied);
        Assert.Equal(42, car.Seat.OccupantPlayerId);

        Assert.True(controller.ExitCurrent());
        Assert.Equal(0, car.Seat.OccupantPlayerId);
    }

    [Fact]
    public void SeatController_RequireAim_OnlyEntersTheCarUnderTheCrosshair()
    {
        var root = new GameRoot();
        // The aim gate raycasts, so the test needs the physics backend the
        // basic registry owns (the seat-only test does not).
        V12.Basic.BasicRegistry.RegisterAll(root);
        var world = root.CreateWorld("AimSeatWorld");
        root.Initialize();
        root.SelectWorld(world);

        // The player stands at the origin facing -Z. No camera, so the aim ray
        // falls back to the element's own transform, which keeps the test free
        // of a renderer.
        var player = new Element("Player");
        // Eye height: the chassis rides on its suspension at about y=1.2, so a
        // ray from ground level would pass under the car.
        player.LocalTransform = new TRS(new Vector3(0f, 1.2f, 0f), Quaternion.Identity, Vector3.One);
        world.AddElement(player);

        var rig = new PlayerRigComponent { Walk = true };
        player.AddComponent(rig);

        var controller = new VehicleSeatController { Reach = 8f, RequireAim = true };
        player.AddComponent(controller);

        // Bodies are created by the physics tick, so pump a few frames before
        // the aim ray can hit anything.
        void Pump()
        {
            for (int i = 0; i < 3; i++)
                root.Update(1f / 60f);
        }

        // A car behind the player is in reach but not under the crosshair.
        var behind = world.SpawnVehicle(VehiclePreset.Sedan, new Vector3(0f, 0f, 6f));
        Pump();
        Assert.False(controller.TryGetNearestSeat(out _));
        Assert.False(controller.TryEnterNearest());
        Assert.False(behind.Seat.IsOccupied);

        // A car in front enters on the same press.
        var front = world.SpawnVehicle(VehiclePreset.Sedan, new Vector3(0f, 0f, -6f));
        Pump();
        Assert.True(controller.TryEnterNearest());
        Assert.Same(front.Seat, controller.Current);
        Assert.True(front.Seat.IsOccupied);
        Assert.False(behind.Seat.IsOccupied);

        // Leaving never needs aim.
        Assert.True(controller.ExitCurrent());
        Assert.False(front.Seat.IsOccupied);
    }

    [Fact]
    public void BuilderCreatesFourWheelsAndADriverSeat()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("BuildWorld");

        var car = world.SpawnVehicle(VehiclePreset.Sedan, Vector3.Zero, yawDegrees: 90f);

        Assert.Equal(4, car.Wheels.Count);
        Assert.NotNull(car.Seat);
        Assert.Same(car.Seat, car.Vehicle.DriverSeat);
        Assert.NotNull(car.Chassis.GetComponent<PhysicsBodyComponent>());
        Assert.NotNull(car.Chassis.GetComponent<ColliderComponent>());
        Assert.Equal(1350f, car.Chassis.GetComponent<V12.Basic.Components.RigidBodyComponent>()!.Mass, 1);

        // Front wheels steer, rear wheels drive on the sedan.
        Assert.True(car.Wheels[0].Wheel.Steerable);
        Assert.False(car.Wheels[2].Wheel.Steerable);
        Assert.Equal(0f, car.Wheels[0].Wheel.DriveShare);
        Assert.Equal(0.5f, car.Wheels[2].Wheel.DriveShare);
    }

    /// <summary>
    /// A car is a terrain LOD focus out of the box: the voxel planet refines
    /// level-0 chunks and colliders under it even when the camera is elsewhere.
    /// </summary>
    [Fact]
    public void Vehicle_IsALodFocusAnchorOnItsChassis()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("FocusWorld");
        var car = world.SpawnVehicle(VehiclePreset.Sedan, Vector3.Zero);

        Assert.IsAssignableFrom<ILodFocusAnchor>(car.Vehicle);

        var anchor = (ILodFocusAnchor)car.Vehicle;
        Assert.True(anchor.IsLodFocusActive);
        Assert.Equal(0f, anchor.LodFocusRadius);
        Assert.Equal(car.Chassis.WorldTransform.Translation, anchor.LodFocusPosition);
    }

    [Fact]
    public void SimulationAuthority_UsesTheSessionAssignment()
    {
        var root = new GameRoot();
        var session = root.WorldManager.OpenWorld(
            new World("AuthorityWorld"), focus: true, authority: WorldAuthority.Remote);
        session.LocalPlayerId = 9;

        var element = new Element("Car") { Uid = Guid.NewGuid() };
        session.World.AddElement(element);

        Assert.True(V12.Basic.Grabbing.SimulationAuthority.NeedsClaim(root, element));
        Assert.False(V12.Basic.Grabbing.SimulationAuthority.IsLocalSimulator(root, element));

        session.Authorities.Assign(session.World, element, 9);

        Assert.False(V12.Basic.Grabbing.SimulationAuthority.NeedsClaim(root, element));
        Assert.True(V12.Basic.Grabbing.SimulationAuthority.IsLocalSimulator(root, element));
    }


    /// <summary>
    /// A road car has to slide before it trips. The sedan used to put its centre
    /// of mass 1.2 m up on a 1.56 m track and rolled onto its roof at any speed
    /// above walking pace; this pins the geometry that fixes it and drives the
    /// corner so a future preset edit cannot quietly bring the flips back.
    /// </summary>
    [Theory]
    [InlineData(30f)]
    [InlineData(50f)]
    [InlineData(80f)]
    public void Sedan_FullLockAndFlicks_DoNotRollItOver(float kph)
    {
        var root = new GameRoot();
        V12.Basic.BasicRegistry.RegisterAll(root);
        VehicleRegistration.RegisterAll(root);

        var world = root.CreateWorld($"Roll{kph}");
        var ground = new Element("Ground");
        ground.LocalTransform = new TRS(new Vector3(0f, -0.5f, 0f), Quaternion.Identity, Vector3.One);
        ground.AddCollider(MeshShape.Box, 400f, 1f, 400f);
        ground.AddPhysics(PhysicsBodyType.Static);
        world.AddElement(ground);

        var car = world.SpawnVehicle(VehiclePreset.Sedan, Vector3.Zero);
        root.Initialize();
        world.TickingEnabled = true;
        root.SelectWorld(world);

        for (int i = 0; i < 90; i++)
            root.FixedUpdate(1f / 60f);

        car.Vehicle.RequiresDriver = false;
        var remote = new RemoteVehicleInputSource();
        car.Vehicle.SetInputSource(remote);

        float target = kph / 3.6f;
        for (int i = 0; i < 900 && car.Vehicle.ForwardSpeed < target; i++)
        {
            remote.Write(new VehicleIntent { Throttle = 1f });
            root.FixedUpdate(1f / 60f);
        }

        Assert.True(car.Vehicle.ForwardSpeed > target * 0.95f,
            $"the car never reached {kph:F0} km/h: {car.Vehicle.ForwardSpeed * 3.6f:F1}");

        // Hold full lock through the corner.
        float maxRoll = 0f;
        for (int i = 0; i < 240; i++)
        {
            remote.Write(new VehicleIntent { Throttle = 0.4f, Steer = 1f });
            root.FixedUpdate(1f / 60f);
            maxRoll = MathF.Max(maxRoll, RollDegrees(car));
        }

        Assert.True(maxRoll < 25f,
            $"full lock at {kph:F0} km/h leaned {maxRoll:F1} degrees");

        // Then yank it side to side, which is what tips a softly sprung car.
        for (int i = 0; i < 120; i++)
        {
            float steer = (i / 9) % 2 == 0 ? 1f : -1f;
            remote.Write(new VehicleIntent { Throttle = 0.5f, Steer = steer });
            root.FixedUpdate(1f / 60f);
            maxRoll = MathF.Max(maxRoll, RollDegrees(car));
        }

        Assert.True(maxRoll < 25f,
            $"flicking the wheel at {kph:F0} km/h leaned {maxRoll:F1} degrees");
    }

    private static float RollDegrees(VehicleInstance car)
    {
        var up = Vector3.Transform(Vector3.UnitY, car.Vehicle.Body!.Rotation);
        return MathF.Acos(Math.Clamp(up.Y, -1f, 1f)) * 180f / MathF.PI;
    }

    [Fact]
    public void SedanPreset_KeepsTheCentreOfMassLowEnoughToSlipBeforeItTips()
    {
        var preset = VehiclePreset.Sedan;

        Assert.Equal(1.68f, preset.Track, 2);
        Assert.Equal(-0.30f, preset.MountY!.Value, 2);
        Assert.Equal(16_000f, preset.AntiRollStiffness, 0);

        // Centre of mass sits at the collider centre; ground clearance below it
        // is the wheel radius plus the sagged suspension. The ratio of half
        // track to that height is the cornering level that tips a car over.
        float sag = preset.Mass * 9.81f / (4f * preset.SpringRate);
        float comHeight = -(preset.MountY!.Value - preset.SuspensionLength - preset.WheelRadius + sag);
        float tipAcceleration = preset.Track * 0.5f / comHeight;

        Assert.True(tipAcceleration > 0.8f,
            $"the sedan tips over at {tipAcceleration:F2} g, before the tyres let go");

        // Spawning still puts the wheels on the ground rather than in it.
        var root = new GameRoot();
        var world = root.CreateWorld("RideHeightWorld");
        var car = world.SpawnVehicle(preset, Vector3.Zero);
        float tyreBottom = car.Chassis.WorldTransform.Translation.Y
            + car.Wheels[0].Wheel.Mount.Y
            - car.Wheels[0].Wheel.SuspensionLength
            + sag
            - car.Wheels[0].Wheel.Radius;
        Assert.Equal(0f, tyreBottom, 2);
    }

    [Fact]
    public void VehicleSimulationScopes_SplitSimulatorReplicaAndEverywhere()
    {
        Assert.Equal(ComponentSimulationScope.Simulator, new VehicleComponent().SimulationScope);
        Assert.Equal(ComponentSimulationScope.Replica, new VehicleVisualComponent().SimulationScope);
        Assert.Equal(ComponentSimulationScope.Everywhere, new VehicleAuthorityComponent().SimulationScope);
        Assert.Equal(ComponentSimulationScope.Everywhere, new SurfaceZoneComponent().SimulationScope);
    }

    [Fact]
    public void ReplicaVisual_AppliesSyncedWheelPose()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("ReplicaWorld");
        var car = world.SpawnVehicle(VehiclePreset.Sedan, Vector3.Zero);

        var vehicle = car.Vehicle;
        var visual = car.Chassis.GetComponent<VehicleVisualComponent>();
        Assert.NotNull(visual);
        Assert.NotNull(car.Chassis.GetComponent<VehicleAuthorityComponent>());
        Assert.False(car.Chassis.Uid == Guid.Empty);

        vehicle.VisualSteerAngle = 0.35f;
        vehicle.VisualCompression0 = 0.12f;
        vehicle.VisualCompression1 = 0.02f;
        vehicle.VisualCompression2 = 0.05f;
        vehicle.VisualCompression3 = 0.08f;
        vehicle.VisualSpin = 1.4f;

        visual!.Update(1f / 60f);

        Assert.Equal(4, vehicle.Wheels.Count);

        var front = vehicle.Wheels[0];
        float expectedY = front.Wheel.Mount.Y + 0.12f - front.Wheel.SuspensionLength;
        Assert.Equal(expectedY, front.Element.LocalTransform.Position.Y, 3);
        Assert.NotEqual(Quaternion.Identity, front.Element.LocalTransform.Rotation);

        var rear = vehicle.Wheels[3];
        float expectedRearY = rear.Wheel.Mount.Y + 0.08f - rear.Wheel.SuspensionLength;
        Assert.Equal(expectedRearY, rear.Element.LocalTransform.Position.Y, 3);
    }

    [Fact]
    public void CylinderMesh_GeneratesRoundGeometry()
    {
        var mesh = new MeshComponent(MeshShape.Cylinder, 0.68f, 0.24f, 0.68f);

        // 24 side quads (4 verts each) plus a centre and a rim per cap.
        Assert.Equal(24 * 4 + (24 + 1) * 2, mesh.MeshPoints.Length / 3);
        Assert.Equal(24 * 12, mesh.Indices.Length);
        Assert.Null(mesh.MeshUvs);
    }

    [Fact]
    public void DemoScene_BuildsCarsAndDrivesOnTheTrack()
    {
        var root = new GameRoot();
        V12.Basic.BasicRegistry.RegisterAll(root);
        VehicleRegistration.RegisterAll(root);

        VehicleDemo.VehicleDemoScene.Build(root);
        root.Initialize();

        var world = root.Worlds.Single(w => w.WorldName == "VehicleDemo");
        world.TickingEnabled = true;
        root.SelectWorld(world);

        for (int i = 0; i < 30; i++)
            root.FixedUpdate(1f / 60f);

        var sedanElement = world.Enumerate().Single(e => e.Name == "Sedan");
        var sedan = sedanElement.GetComponent<VehicleComponent>()!;
        Assert.NotNull(sedan.Body);
        Assert.Equal(4, sedan.WheelCount);

        var catalog = root.Registry.Get<VehicleSurfaceCatalog>();
        Assert.NotNull(catalog);
        Assert.True(catalog!.Count >= 4,
            $"surface zones never registered their bodies: {catalog.Count}");

        float startZ = sedan.Body!.Position.Z;

        // The demo gates an empty car. Release the gate and drive it directly.
        sedan.RequiresDriver = false;
        var remote = new RemoteVehicleInputSource();
        sedan.SetInputSource(remote);
        remote.Write(new VehicleIntent { Throttle = 1f });

        for (int i = 0; i < 180; i++)
            root.FixedUpdate(1f / 60f);

        Assert.True(sedan.ForwardSpeed > 3f,
            $"the demo car never moved: speed={sedan.ForwardSpeed:F2}, z={sedan.Body.Position.Z:F2}");
        Assert.True(sedan.Body.Position.Z < startZ - 1f);
    }

    [Fact]
    public void DemoScene_SeatSuspendsThePlayersPhysicsBody()
    {
        var root = new GameRoot();
        V12.Basic.BasicRegistry.RegisterAll(root);
        VehicleRegistration.RegisterAll(root);

        VehicleDemo.VehicleDemoScene.Build(root);
        root.Initialize();

        var world = root.Worlds.Single(w => w.WorldName == "VehicleDemo");
        world.TickingEnabled = true;
        root.SelectWorld(world);

        for (int i = 0; i < 20; i++)
            root.FixedUpdate(1f / 60f);

        var playerBody = world.Enumerate().Single(e => e.Name == "PlayerBody");
        var rig = playerBody.GetComponent<PlayerRigComponent>()!;
        var physics = playerBody.GetComponent<PhysicsBodyComponent>()!;
        var seat = world.Enumerate()
            .Single(e => e.Name == "DriverSeat" && e.Parent?.Name == "Sedan")
            .GetComponent<SeatComponent>()!;

        Assert.NotNull(physics.Body);
        Assert.True(seat.TryEnter(rig));

        for (int i = 0; i < 10; i++)
            root.FixedUpdate(1f / 60f);

        Assert.True(physics.SimulationSuspended);
        Assert.Null(physics.Body);
        Assert.True(seat.IsOccupied);
        Assert.InRange(rig.Body.Position.Y, 0.8f, 2.0f);

        seat.Exit();

        for (int i = 0; i < 10; i++)
            root.FixedUpdate(1f / 60f);

        Assert.False(physics.SimulationSuspended);
        Assert.NotNull(physics.Body);
        Assert.False(seat.IsOccupied);
    }

    [Fact]
    public void ParkedCar_WithBrakesOn_HoldsOnASlope()
    {
        using var service = CreateService();
        var backend = (IPhysicsBackend)service;

        var slope = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 15f * MathF.PI / 180f);
        Vector3 normal = Vector3.Transform(Vector3.UnitY, slope);

        // A 240 m slab tilted 15 degrees with its top face through the origin.
        backend.CreateBody(new PhysicsBodyDesc(
            -normal * 0.5f,
            slope,
            MeshShape.Box,
            new Vector3(240f, 1f, 240f),
            mass: 1f,
            type: PhysicsBodyType.Kinematic,
            gravityScale: 0f,
            canSleep: false));

        IPhysicsBody body = backend.CreateBody(new PhysicsBodyDesc(
            normal * 2.2f,
            slope,
            MeshShape.Box,
            ChassisSize,
            mass: 1350f,
            type: PhysicsBodyType.Dynamic,
            gravityScale: 1f,
            canSleep: false));
        var dynamics = CreateSedanDynamics();

        var parked = new VehicleIntent { Brake = 1f, Handbrake = true };
        for (int i = 0; i < 300; i++)
        {
            dynamics.Step(backend, body, null, parked, 1f / 60f);
            service.Step(1f / 60f);
        }

        int grounded = dynamics.Wheels.Count(wheel => wheel.Grounded);
        Assert.True(grounded == 4, $"car never settled on the slope: {grounded}/4 wheels down");
        Vector3 settled = body.Position;
        float speedAtRest = dynamics.ForwardSpeed;

        for (int i = 0; i < 240; i++)
        {
            dynamics.Step(backend, body, null, parked, 1f / 60f);
            service.Step(1f / 60f);
        }

        float moved = Vector3.Distance(settled, body.Position);
        Assert.True(moved < 0.3f,
            $"parked car slid down the slope by {moved:F2} m (speed {speedAtRest:F2} -> {dynamics.ForwardSpeed:F2} m/s)");
        Assert.True(MathF.Abs(dynamics.ForwardSpeed) < 0.2f,
            $"parked car kept rolling: {dynamics.ForwardSpeed:F2} m/s");
    }

    private static PhysicsService CreateService()
    {
        var service = new PhysicsService
        {
            AutoStep = false,
            Gravity = new Vector3(0f, -9.81f, 0f),
            MaxSubStep = 1f / 60f,
            MaxSubStepsPerCall = 8,
        };
        service.Initialize(new GameRoot());
        return service;
    }

    private static void CreateGround(IPhysicsBackend backend)
    {
        backend.CreateBody(new PhysicsBodyDesc(
            new Vector3(0f, -0.5f, 0f),
            Quaternion.Identity,
            MeshShape.Box,
            new Vector3(240f, 1f, 240f),
            mass: 1f,
            type: PhysicsBodyType.Kinematic,
            gravityScale: 0f,
            canSleep: false));
    }

    private static IPhysicsBody CreateChassis(IPhysicsBackend backend)
        => backend.CreateBody(new PhysicsBodyDesc(
            new Vector3(0f, 1.2f, 0f),
            Quaternion.Identity,
            MeshShape.Box,
            ChassisSize,
            mass: 1350f,
            type: PhysicsBodyType.Dynamic,
            gravityScale: 1f,
            canSleep: false));

    private static VehicleDynamics CreateSedanDynamics()
    {
        var dynamics = new VehicleDynamics
        {
            Settings = new VehicleSettings
            {
                MaxSteerAngle = 34f * MathF.PI / 180f,
                HighSpeedSteerAngle = 12f * MathF.PI / 180f,
                SteerSpeedReference = 30f,
                SteerRate = 240f * MathF.PI / 180f,
                Downforce = 0f,
                Drag = 0.30f,
                AntiRollStiffness = 9000f,
            },
            Drivetrain = new V12.Vehicle.Drivetrains.AutomaticDrivetrain("street5"),
        };

        float halfTrack = 0.78f;
        float frontZ = -1.325f;
        float rearZ = 1.325f;
        const float mountY = -0.57f;
        const float radius = 0.34f;

        AddWheel(dynamics, new Vector3(-halfTrack, mountY, frontZ), radius, steerable: true, drive: 0f, brake: 0.3f);
        AddWheel(dynamics, new Vector3(halfTrack, mountY, frontZ), radius, steerable: true, drive: 0f, brake: 0.3f);
        AddWheel(dynamics, new Vector3(-halfTrack, mountY, rearZ), radius, steerable: false, drive: 0.5f, brake: 0.2f);
        AddWheel(dynamics, new Vector3(halfTrack, mountY, rearZ), radius, steerable: false, drive: 0.5f, brake: 0.2f);

        return dynamics;
    }

    private static void AddWheel(
        VehicleDynamics dynamics,
        Vector3 mount,
        float radius,
        bool steerable,
        float drive,
        float brake)
    {
        dynamics.AddWheel(new WheelSetup
        {
            Mount = mount,
            Radius = radius,
            Width = 0.24f,
            SuspensionLength = 0.38f,
            SuspensionTravel = 0.22f,
            SpringRate = 38_000f,
            DamperRate = 4_200f,
            Steerable = steerable,
            Axle = steerable ? 0 : 1,
            DriveShare = drive,
            BrakeShare = brake,
            Handbrake = !steerable,
            GripScale = 1f,
            Tire = TirePresets.Get("street"),
        });
    }
}
