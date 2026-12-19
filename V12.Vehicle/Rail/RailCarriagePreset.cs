using System;
using System.Collections.Generic;
using System.Numerics;

namespace V12.Vehicle.Rail;

/// <summary>
/// A starting recipe for one rail carriage: body box, mass, bogie spacing,
/// optional motor and paint. <see cref="RailBuilder"/> turns it into a working
/// dynamic carriage; every value can be edited afterwards.
/// </summary>
public sealed class RailCarriagePreset
{
    public string Id { get; init; } = "coach";
    public string DisplayName { get; init; } = "Coach";

    /// <summary>Box dimensions in metres: X width, Y height, Z length.</summary>
    public Vector3 Size { get; init; } = new(2.8f, 3.0f, 14f);

    public float Mass { get; init; } = 30_000f;

    /// <summary>Distance from the carriage centre to each bogie guide point along Z, metres.</summary>
    public float BogieOffset { get; init; } = 4.6f;

    /// <summary>Wheel/rail adhesion used for traction and braking.</summary>
    public float Adhesion { get; init; } = 0.22f;

    /// <summary>Flange-climb threshold: lateral guide force cap as a multiple of wheelset load.</summary>
    public float DerailRatio { get; init; } = 1.0f;

    // ── Motor (only used when HasMotor is true) ───────────────────────────────

    public bool HasMotor { get; init; }
    public float MaxTractiveForce { get; init; } = 60_000f;
    public float MaxPower { get; init; } = 600_000f;
    public float MaxSpeed { get; init; } = 33f;
    public float MaxBrakeForce { get; init; } = 60_000f;
    public float ReverseSpeed { get; init; } = 6f;

    /// <summary>Add a driver seat child so a player can sit in the cab.</summary>
    public bool HasDriverSeat { get; init; }

    public Vector3 BodyColor { get; init; } = new(0.30f, 0.34f, 0.36f);

    public static RailCarriagePreset Loco { get; } = new()
    {
        Id = "loco",
        DisplayName = "Locomotive",
        Size = new Vector3(2.9f, 3.3f, 16f),
        Mass = 80_000f,
        BogieOffset = 5.0f,
        Adhesion = 0.22f,
        DerailRatio = 1.0f,
        HasMotor = true,
        HasDriverSeat = true,
        MaxTractiveForce = 200_000f,
        MaxPower = 1_600_000f,
        MaxSpeed = 33f,
        MaxBrakeForce = 120_000f,
        ReverseSpeed = 6f,
        BodyColor = new Vector3(0.36f, 0.15f, 0.12f),
    };

    public static RailCarriagePreset Coach { get; } = new()
    {
        Id = "coach",
        DisplayName = "Coach",
        Size = new Vector3(2.8f, 3.0f, 14f),
        Mass = 30_000f,
        BogieOffset = 4.6f,
        Adhesion = 0.22f,
        DerailRatio = 1.0f,
        HasMotor = false,
        HasDriverSeat = false,
        BodyColor = new Vector3(0.76f, 0.74f, 0.68f),
    };

    public static RailCarriagePreset Tram { get; } = new()
    {
        Id = "tram",
        DisplayName = "Tram",
        Size = new Vector3(2.4f, 3.0f, 18f),
        Mass = 35_000f,
        BogieOffset = 5.6f,
        Adhesion = 0.22f,
        DerailRatio = 1.0f,
        HasMotor = true,
        HasDriverSeat = true,
        MaxTractiveForce = 80_000f,
        MaxPower = 500_000f,
        MaxSpeed = 16f,
        MaxBrakeForce = 80_000f,
        ReverseSpeed = 5f,
        BodyColor = new Vector3(0.72f, 0.52f, 0.16f),
    };

    private static readonly Dictionary<string, RailCarriagePreset> Catalog =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["loco"] = Loco,
            ["coach"] = Coach,
            ["tram"] = Tram,
        };

    public static IReadOnlyDictionary<string, RailCarriagePreset> All => Catalog;

    public static RailCarriagePreset Get(string? id)
        => id is not null && Catalog.TryGetValue(id, out var preset) ? preset : Loco;

    public static RailCarriagePreset? TryGet(string? id)
        => id is not null && Catalog.TryGetValue(id, out var preset) ? preset : null;
}
