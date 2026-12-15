using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Basic.Building;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;

namespace V12.Vehicle.Building;

/// <summary>One spawned car and the pieces a game wants to reset, colour or inspect.</summary>
public sealed class VehicleInstance
{
    public required Element Chassis { get; init; }
    public required VehicleComponent Vehicle { get; init; }
    public required SeatComponent Seat { get; init; }
    public required IReadOnlyList<VehicleWheel> Wheels { get; init; }
    public required VehiclePreset Preset { get; init; }

    public Vector3 HomePosition { get; init; }
    public Quaternion HomeRotation { get; init; } = Quaternion.Identity;

    public string Name => Chassis.Name ?? Preset.DisplayName;
}

public sealed record VehicleWheel(Element Element, WheelComponent Wheel);

/// <summary>
/// One-call car building, in the same spirit as
/// <c>PlayerSetupExtensions.SpawnPlayer3D</c>: pick a preset, give it a ground
/// position, and get a chassis, four suspended wheels and a driver seat. Every
/// part is ordinary authoring, so a game can edit or add wheels afterwards.
/// </summary>
public static class VehicleBuilder
{
    public static VehicleInstance SpawnVehicle(
        this World world,
        VehiclePreset preset,
        Vector3 groundPosition,
        float yawDegrees = 0f,
        string? name = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(preset);

        var size = preset.ChassisSize;
        float halfHeight = size.Y * 0.5f;

        // Mounts set the ride height and, because the backend puts inertia at
        // the collider centre, the centre of mass. Default: the bottom of the
        // chassis box, which keeps a tall road car; a preset can raise them.
        float mountY = preset.MountY ?? (-halfHeight + 0.03f);
        float staticSag = preset.Mass * 9.81f / MathF.Max(1f, 4f * preset.SpringRate);
        float rideHeight = preset.WheelRadius + preset.SuspensionLength - staticSag - mountY;

        var yaw = Quaternion.CreateFromYawPitchRoll(yawDegrees * MathF.PI / 180f, 0f, 0f);
        var spawn = groundPosition + Vector3.UnitY * rideHeight;

        var chassis = new Element(name ?? preset.DisplayName);
        chassis.SetTransform(spawn, new Vector3(0f, yawDegrees, 0f));

        chassis.AddCollider(MeshShape.Box, size.X, size.Y, size.Z);
        chassis.AddPhysics(PhysicsBodyType.Dynamic);
        chassis.AddComponent(new RigidBodyComponent
        {
            Mass = preset.Mass,
            GravityScale = 1f,
            CanSleep = false,
            AngularDamping = 0.06f,
            LinearDamping = 0.004f,
        });

        var paint = preset.BodyColor;

        // The simulated chassis is one box collider, but the visible car is an
        // open shell inside it: floor, hood, trunk and side sills. That keeps
        // the first-person camera in an open cockpit instead of inside a solid
        // box, while physics still gets one stable contact shape.
        AddVisualBox(
            chassis,
            "Floor",
            new Vector3(size.X * 0.92f, 0.12f, size.Z * 0.92f),
            new Vector3(0f, -size.Y * 0.38f, 0f),
            paint * 0.78f,
            metallic: 0.10f,
            roughness: 0.72f);

        AddVisualBox(
            chassis,
            "Hood",
            new Vector3(size.X * 0.94f, size.Y * 0.20f, size.Z * 0.34f),
            new Vector3(0f, size.Y * 0.16f, -size.Z * 0.32f),
            paint,
            metallic: 0.18f,
            roughness: 0.52f);

        AddVisualBox(
            chassis,
            "Trunk",
            new Vector3(size.X * 0.94f, size.Y * 0.18f, size.Z * 0.22f),
            new Vector3(0f, size.Y * 0.14f, size.Z * 0.37f),
            paint * 0.92f,
            metallic: 0.18f,
            roughness: 0.52f);

        AddVisualBox(
            chassis,
            "SideL",
            new Vector3(0.10f, size.Y * 0.30f, size.Z * 0.72f),
            new Vector3(-size.X * 0.5f, -size.Y * 0.10f, size.Z * 0.02f),
            paint * 0.72f,
            metallic: 0.15f,
            roughness: 0.58f);

        AddVisualBox(
            chassis,
            "SideR",
            new Vector3(0.10f, size.Y * 0.30f, size.Z * 0.72f),
            new Vector3(size.X * 0.5f, -size.Y * 0.10f, size.Z * 0.02f),
            paint * 0.72f,
            metallic: 0.15f,
            roughness: 0.58f);

        AddVisualBox(
            chassis,
            "Dashboard",
            new Vector3(size.X * 0.82f, size.Y * 0.14f, 0.10f),
            new Vector3(0f, -size.Y * 0.02f, -size.Z * 0.12f),
            paint * 0.48f,
            metallic: 0.05f,
            roughness: 0.82f);

        AddVisualBox(
            chassis,
            "DriverSeatBack",
            new Vector3(size.X * 0.30f, size.Y * 0.36f, 0.14f),
            new Vector3(0f, -size.Y * 0.08f, preset.SeatOffsetZ + 0.24f),
            new Vector3(0.10f, 0.095f, 0.085f),
            metallic: 0f,
            roughness: 0.88f);

        AddLightBar(
            chassis,
            "Headlights",
            new Vector3(size.X * 0.58f, 0.075f, 0.055f),
            new Vector3(0f, -size.Y * 0.10f, -size.Z * 0.5f - 0.03f),
            new Vector3(1f, 0.86f, 0.54f),
            energy: 1.4f);

        AddLightBar(
            chassis,
            "TailLights",
            new Vector3(size.X * 0.58f, 0.07f, 0.05f),
            new Vector3(0f, -size.Y * 0.10f, size.Z * 0.5f + 0.03f),
            new Vector3(0.86f, 0.12f, 0.08f),
            energy: 0.9f);

        var vehicle = new VehicleComponent
        {
            TirePreset = preset.TirePreset,
            SurfacePreset = preset.SurfacePreset,
            TransmissionPreset = preset.TransmissionPreset,
            MaxSteerAngle = preset.MaxSteerDegrees,
            HighSpeedSteerAngle = preset.HighSpeedSteerDegrees,
            SteerRate = preset.SteerRateDegrees,
            SteerSpeedReference = preset.SteerSpeedReference,
            Downforce = preset.Downforce,
            Drag = preset.Drag,
            AntiRollStiffness = preset.AntiRollStiffness,
            RequiresDriver = true,
            BrakeWhenEmpty = true,
            DriverSeatName = "DriverSeat",
        };
        chassis.AddComponent(vehicle);

        float halfTrack = preset.Track * 0.5f;
        float frontZ = -preset.Wheelbase * 0.5f;
        float rearZ = preset.Wheelbase * 0.5f;

        (float x, float z, bool front, string suffix)[] corners =
        {
            (-halfTrack, frontZ, true, "FL"),
            (halfTrack, frontZ, true, "FR"),
            (-halfTrack, rearZ, false, "RL"),
            (halfTrack, rearZ, false, "RR"),
        };

        var wheels = new List<VehicleWheel>(4);
        foreach (var corner in corners)
        {
            var mount = new Vector3(corner.x, mountY, corner.z);
            float drive = DriveShare(preset.Layout, corner.front);
            float brake = corner.front
                ? preset.BrakeBiasFront * 0.5f
                : (1f - preset.BrakeBiasFront) * 0.5f;

            var wheel = AddWheel(
                chassis,
                $"Wheel{corner.suffix}",
                mount,
                preset.WheelRadius,
                preset.WheelWidth,
                preset.TirePreset,
                corner.front ? 0 : 1,
                corner.front,
                drive,
                brake,
                handbrake: !corner.front,
                springRate: preset.SpringRate,
                damperRate: preset.DamperRate,
                suspensionLength: preset.SuspensionLength,
                travel: preset.SuspensionTravel);
            wheels.Add(wheel);
        }

        // The seat origin is the cushion: 0.45 m above the ground, so a 0.45 m
        // rider height puts the body centre at the same 0.9 m as a standing
        // capsule and the desktop camera at the usual eye line.
        var seat = AddDriverSeat(
            chassis,
            new Vector3(0f, -rideHeight + 0.45f, preset.SeatOffsetZ));
        vehicle.SetDriverSeat(seat);

        // Authority is keyed by a stable Uid. A host-built world sends this id
        // in the snapshot; a car without one cannot be delegated to a driver.
        if (chassis.Uid == Guid.Empty)
            chassis.Uid = Guid.NewGuid();

        world.AddElement(chassis);

        return new VehicleInstance
        {
            Chassis = chassis,
            Vehicle = vehicle,
            Seat = seat,
            Wheels = wheels,
            Preset = preset,
            HomePosition = spawn,
            HomeRotation = yaw,
        };
    }

    /// <summary>
    /// Adds one visual wheel element under a chassis. A wheel is a child element
    /// with a <see cref="WheelComponent"/> and a cylinder mesh; it has no collider
    /// and no physics body.
    /// </summary>
    public static VehicleWheel AddWheel(
        this IWorldElement chassis,
        string name,
        Vector3 mount,
        float radius,
        float width,
        string tirePreset,
        int axle,
        bool steerable,
        float driveShare,
        float brakeShare,
        bool handbrake,
        float springRate = 32_000f,
        float damperRate = 3_600f,
        float suspensionLength = 0.38f,
        float travel = 0.22f,
        float gripScale = 1f)
    {
        var element = new Element(name);

        var wheel = new WheelComponent
        {
            Mount = mount,
            Radius = radius,
            Width = width,
            SuspensionLength = suspensionLength,
            SuspensionTravel = travel,
            SpringRate = springRate,
            DamperRate = damperRate,
            Steerable = steerable,
            Axle = axle,
            DriveShare = driveShare,
            BrakeShare = brakeShare,
            Handbrake = handbrake,
            TirePreset = tirePreset,
            GripScale = gripScale,
        };
        element.AddComponent(wheel);

        // MeshComponent has no cylinder branch (it falls back to a box), so a
        // real tire uses CylinderMesh directly. The cylinder axis is Y; the
        // wheel element's base rotation lays it along X.
        var tire = new V12.Components.Renderables.CylinderMesh(name + "Tire")
        {
            Radius = radius,
            Height = width,
            Slices = 24,
        };
        element.AddComponent(tire);
        element.AddComponent(new V12.Components.Renderables.MeshRendererComponent { Mesh = tire });
        element.AddMaterial(0.095f, 0.095f, 0.10f, 1f, metallic: 0f, roughness: 0.92f);

        var hub = mount + new Vector3(0f, -suspensionLength, 0f);
        var baseRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);
        element.LocalTransform = new TRS(hub, baseRotation, Vector3.One);

        chassis.AddChild(element);
        return new VehicleWheel(element, wheel);
    }

    /// <summary>Adds a driver seat child and returns its component.</summary>
    public static SeatComponent AddDriverSeat(
        this IWorldElement chassis,
        Vector3 localPosition,
        string name = "DriverSeat",
        float riderHeight = 0.45f)
    {
        var seatElement = new Element(name);
        seatElement.LocalTransform = new TRS(localPosition, Quaternion.Identity, Vector3.One);

        var seat = new SeatComponent
        {
            RiderHeight = riderHeight,
            RiderForward = 0f,
            RiderLateral = 0f,
            ExitSideOffset = 1.9f,
            ExitBackOffset = -0.25f,
            ViewYawLimit = 2.3f,
        };
        seatElement.AddComponent(seat);

        chassis.AddChild(seatElement);
        return seat;
    }

    private static Element AddVisualBox(
        IWorldElement parent,
        string name,
        Vector3 size,
        Vector3 localPosition,
        Vector3 color,
        float metallic,
        float roughness)
    {
        var element = new Element(name);
        element.LocalTransform = new TRS(localPosition, Quaternion.Identity, Vector3.One);
        element.AddMesh(MeshShape.Box, size.X, size.Y, size.Z);
        element.AddMaterial(color.X, color.Y, color.Z, 1f, metallic, roughness);
        parent.AddChild(element);
        return element;
    }

    private static Element AddLightBar(
        IWorldElement parent,
        string name,
        Vector3 size,
        Vector3 localPosition,
        Vector3 color,
        float energy)
    {
        var element = new Element(name);
        element.LocalTransform = new TRS(localPosition, Quaternion.Identity, Vector3.One);
        element.AddMesh(MeshShape.Box, size.X, size.Y, size.Z);
        element.AddComponent(new MaterialComponent
        {
            R = color.X,
            G = color.Y,
            B = color.Z,
            A = 1f,
            Roughness = 1f,
            Unlit = true,
            EmissionR = color.X,
            EmissionG = color.Y,
            EmissionB = color.Z,
            EmissionEnergy = energy,
        });
        parent.AddChild(element);
        return element;
    }

    private static float DriveShare(DriveLayout layout, bool front) => layout switch
    {
        DriveLayout.FrontWheelDrive => front ? 0.5f : 0f,
        DriveLayout.AllWheelDrive => 0.25f,
        _ => front ? 0f : 0.5f,
    };
}
