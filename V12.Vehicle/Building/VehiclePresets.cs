using System;
using System.Collections.Generic;
using System.Numerics;

namespace V12.Vehicle.Building;

/// <summary>Which corners the drivetrain sends force to.</summary>
public enum DriveLayout
{
    RearWheelDrive,
    FrontWheelDrive,
    AllWheelDrive,
}

/// <summary>
/// A complete car starting point: chassis, wheel geometry, suspension, tires,
/// drivetrain and paint. <see cref="VehicleBuilder"/> turns it into a working
/// vehicle, and each field remains editable after spawn.
/// </summary>
public sealed class VehiclePreset
{
    public string Id { get; init; } = "sedan";
    public string DisplayName { get; init; } = "Sedan";

    public Vector3 ChassisSize { get; init; } = new(4.4f, 1.2f, 1.9f);
    public float Mass { get; init; } = 1350f;

    public float Wheelbase { get; init; } = 2.65f;
    public float Track { get; init; } = 1.56f;
    public float WheelRadius { get; init; } = 0.34f;
    public float WheelWidth { get; init; } = 0.24f;

    public float SuspensionLength { get; init; } = 0.38f;
    public float SuspensionTravel { get; init; } = 0.22f;
    public float SpringRate { get; init; } = 38_000f;
    public float DamperRate { get; init; } = 4_200f;

    /// <summary>
    /// Suspension mount height in chassis space, or null for the default at the
    /// bottom of the chassis box (<c>-height/2 + 0.03</c>).
    /// <para>
    /// This is the centre-of-gravity knob. The backend puts a body's inertia at
    /// the collider centre, so the mounts also decide how high the mass sits:
    /// raising them shortens the distance from the ground to the centre of mass
    /// and raises the speed at which a corner tips the car over. Ride height,
    /// wheel hub positions and the driver seat all derive from it, so a preset
    /// stays geometrically consistent.
    /// </para>
    /// </summary>
    public float? MountY { get; init; }

    public string TirePreset { get; init; } = "street";
    public string SurfacePreset { get; init; } = "asphalt";
    public string TransmissionPreset { get; init; } = "street5";
    public DriveLayout Layout { get; init; } = DriveLayout.RearWheelDrive;

    public float MaxSteerDegrees { get; init; } = 34f;
    public float HighSpeedSteerDegrees { get; init; } = 12f;
    public float SteerRateDegrees { get; init; } = 240f;
    public float SteerSpeedReference { get; init; } = 30f;

    public float Downforce { get; init; }
    public float Drag { get; init; } = 0.32f;
    public float AntiRollStiffness { get; init; } = 9_000f;

    public float BrakeBiasFront { get; init; } = 0.6f;
    public float SeatOffsetZ { get; init; } = 0.12f;
    public Vector3 BodyColor { get; init; } = new(0.27f, 0.30f, 0.27f);

    public static VehiclePreset Sedan { get; } = new()
    {
        Id = "sedan",
        DisplayName = "Sedan",
        ChassisSize = new Vector3(1.90f, 1.20f, 4.40f),
        Mass = 1350f,
        Wheelbase = 2.65f,
        // Wide stance and high mounts: a road car has to slide before it trips.
        // The old values (track 1.56, mounts at the box floor) put the centre of
        // mass 1.2 m up and tipped the car at a 0.65 g corner.
        Track = 1.68f,
        MountY = -0.30f,
        WheelRadius = 0.34f,
        WheelWidth = 0.24f,
        SuspensionLength = 0.38f,
        SuspensionTravel = 0.22f,
        SpringRate = 38_000f,
        DamperRate = 5_800f,
        TirePreset = "street",
        TransmissionPreset = "street5",
        Layout = DriveLayout.RearWheelDrive,
        MaxSteerDegrees = 34f,
        HighSpeedSteerDegrees = 12f,
        SteerRateDegrees = 240f,
        Downforce = 0f,
        Drag = 0.32f,
        AntiRollStiffness = 16_000f,
        BodyColor = new Vector3(0.30f, 0.40f, 0.30f),
    };

    public static VehiclePreset Sport { get; } = new()
    {
        Id = "sport",
        DisplayName = "Sport",
        ChassisSize = new Vector3(1.96f, 0.98f, 4.24f),
        Mass = 1050f,
        Wheelbase = 2.50f,
        Track = 1.62f,
        WheelRadius = 0.33f,
        WheelWidth = 0.28f,
        SuspensionLength = 0.30f,
        SuspensionTravel = 0.16f,
        SpringRate = 55_000f,
        DamperRate = 5_200f,
        TirePreset = "sport",
        TransmissionPreset = "race6",
        Layout = DriveLayout.RearWheelDrive,
        MaxSteerDegrees = 28f,
        HighSpeedSteerDegrees = 9f,
        SteerRateDegrees = 270f,
        Downforce = 3.4f,
        Drag = 0.30f,
        AntiRollStiffness = 16_000f,
        SeatOffsetZ = 0.18f,
        BodyColor = new Vector3(0.50f, 0.13f, 0.11f),
    };

    public static VehiclePreset Drift { get; } = new()
    {
        Id = "drift",
        DisplayName = "Drift",
        ChassisSize = new Vector3(1.88f, 1.10f, 4.30f),
        Mass = 1180f,
        Wheelbase = 2.60f,
        Track = 1.60f,
        WheelRadius = 0.34f,
        WheelWidth = 0.26f,
        SuspensionLength = 0.34f,
        SuspensionTravel = 0.20f,
        SpringRate = 42_000f,
        DamperRate = 4_000f,
        TirePreset = "drift",
        TransmissionPreset = "street5",
        Layout = DriveLayout.RearWheelDrive,
        MaxSteerDegrees = 42f,
        HighSpeedSteerDegrees = 18f,
        SteerRateDegrees = 320f,
        Downforce = 0.4f,
        Drag = 0.34f,
        AntiRollStiffness = 6_000f,
        SeatOffsetZ = 0.28f,
        BodyColor = new Vector3(0.58f, 0.46f, 0.16f),
    };

    public static VehiclePreset Buggy { get; } = new()
    {
        Id = "buggy",
        DisplayName = "Buggy",
        ChassisSize = new Vector3(2.00f, 1.45f, 3.70f),
        Mass = 950f,
        Wheelbase = 2.40f,
        Track = 1.70f,
        WheelRadius = 0.48f,
        WheelWidth = 0.34f,
        SuspensionLength = 0.42f,
        SuspensionTravel = 0.30f,
        SpringRate = 30_000f,
        DamperRate = 3_400f,
        TirePreset = "offroad",
        TransmissionPreset = "buggy4",
        Layout = DriveLayout.AllWheelDrive,
        MaxSteerDegrees = 34f,
        HighSpeedSteerDegrees = 15f,
        SteerRateDegrees = 260f,
        Downforce = 0f,
        Drag = 0.44f,
        AntiRollStiffness = 4_000f,
        BrakeBiasFront = 0.55f,
        SeatOffsetZ = 0.2f,
        BodyColor = new Vector3(0.62f, 0.52f, 0.30f),
    };

    public static VehiclePreset Kart { get; } = new()
    {
        Id = "kart",
        DisplayName = "Kart",
        ChassisSize = new Vector3(1.45f, 0.55f, 2.35f),
        Mass = 190f,
        Wheelbase = 1.55f,
        Track = 1.15f,
        WheelRadius = 0.22f,
        WheelWidth = 0.18f,
        SuspensionLength = 0.18f,
        SuspensionTravel = 0.08f,
        SpringRate = 12_000f,
        DamperRate = 1_000f,
        TirePreset = "slick",
        TransmissionPreset = "kart",
        Layout = DriveLayout.RearWheelDrive,
        MaxSteerDegrees = 38f,
        HighSpeedSteerDegrees = 16f,
        SteerRateDegrees = 420f,
        Downforce = 0.5f,
        Drag = 0.22f,
        AntiRollStiffness = 2_500f,
        BrakeBiasFront = 0.55f,
        SeatOffsetZ = 0.0f,
        BodyColor = new Vector3(0.55f, 0.47f, 0.12f),
    };

    public static VehiclePreset Van { get; } = new()
    {
        Id = "van",
        DisplayName = "Van",
        ChassisSize = new Vector3(2.05f, 1.70f, 5.20f),
        Mass = 1900f,
        Wheelbase = 3.10f,
        Track = 1.72f,
        WheelRadius = 0.38f,
        WheelWidth = 0.27f,
        SuspensionLength = 0.45f,
        SuspensionTravel = 0.25f,
        SpringRate = 45_000f,
        DamperRate = 5_000f,
        TirePreset = "allterrain",
        TransmissionPreset = "electric",
        Layout = DriveLayout.AllWheelDrive,
        MaxSteerDegrees = 32f,
        HighSpeedSteerDegrees = 12f,
        SteerRateDegrees = 200f,
        Downforce = 0f,
        Drag = 0.42f,
        AntiRollStiffness = 12_000f,
        BrakeBiasFront = 0.62f,
        SeatOffsetZ = 0.45f,
        BodyColor = new Vector3(0.20f, 0.31f, 0.38f),
    };

    private static readonly Dictionary<string, VehiclePreset> Catalog =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["sedan"] = Sedan,
            ["sport"] = Sport,
            ["drift"] = Drift,
            ["buggy"] = Buggy,
            ["kart"] = Kart,
            ["van"] = Van,
        };

    public static IReadOnlyDictionary<string, VehiclePreset> All => Catalog;

    public static VehiclePreset Get(string? id)
        => id is not null && Catalog.TryGetValue(id, out var preset)
            ? preset
            : Sedan;
}
