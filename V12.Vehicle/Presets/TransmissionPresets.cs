using System;
using System.Collections.Generic;

namespace V12.Vehicle.Presets;

/// <summary>
/// Engine and gearbox data for <see cref="Drivetrains.AutomaticDrivetrain"/>.
/// Ratios are forward gears; <see cref="ReverseRatio"/> is negative.
/// </summary>
public sealed record TransmissionProfile(
    string Name,
    float[] GearRatios,
    float ReverseRatio,
    float FinalDrive,
    float Efficiency,
    float MaxEngineTorque,
    float IdleRpm,
    float MaxRpm,
    float ShiftUpRpm,
    float ShiftDownRpm,
    float ShiftTime,
    float EngineBrakeTorque,
    float BrakeTorque,
    float MaxSpeed,
    float ReverseSpeed,
    float TorquePeakRpm)
{
    public int ForwardGears => GearRatios.Length;
}

/// <summary>Built-in engine and gearbox catalog.</summary>
public static class TransmissionPresets
{
    private static readonly Dictionary<string, TransmissionProfile> Catalog =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // A calm five-speed road car.
            ["street5"] = new(
                "street5",
                new[] { 3.45f, 2.05f, 1.42f, 1.03f, 0.82f },
                ReverseRatio: -3.2f,
                FinalDrive: 3.9f,
                Efficiency: 0.9f,
                MaxEngineTorque: 330f,
                IdleRpm: 780f,
                MaxRpm: 6400f,
                ShiftUpRpm: 5600f,
                ShiftDownRpm: 2300f,
                ShiftTime: 0.22f,
                EngineBrakeTorque: 70f,
                BrakeTorque: 3400f,
                MaxSpeed: 52f,
                ReverseSpeed: 9f,
                TorquePeakRpm: 3900f),

            // Close ratios and a high redline; the track preset.
            ["race6"] = new(
                "race6",
                new[] { 3.1f, 2.2f, 1.7f, 1.35f, 1.1f, 0.92f },
                ReverseRatio: -2.9f,
                FinalDrive: 3.6f,
                Efficiency: 0.92f,
                MaxEngineTorque: 520f,
                IdleRpm: 1100f,
                MaxRpm: 8800f,
                ShiftUpRpm: 8100f,
                ShiftDownRpm: 3200f,
                ShiftTime: 0.12f,
                EngineBrakeTorque: 110f,
                BrakeTorque: 5200f,
                MaxSpeed: 78f,
                ReverseSpeed: 10f,
                TorquePeakRpm: 6100f),

            // Low-speed torque for rocks and steep grass.
            ["buggy4"] = new(
                "buggy4",
                new[] { 4.1f, 2.4f, 1.55f, 1.0f },
                ReverseRatio: -4.0f,
                FinalDrive: 4.4f,
                Efficiency: 0.86f,
                MaxEngineTorque: 420f,
                IdleRpm: 700f,
                MaxRpm: 5600f,
                ShiftUpRpm: 4800f,
                ShiftDownRpm: 1900f,
                ShiftTime: 0.3f,
                EngineBrakeTorque: 95f,
                BrakeTorque: 3800f,
                MaxSpeed: 34f,
                ReverseSpeed: 8f,
                TorquePeakRpm: 2600f),

            // Single-speed electric: instant pull, no shifts.
            ["electric"] = new(
                "electric",
                new[] { 7.8f },
                ReverseRatio: -7.8f,
                FinalDrive: 1f,
                Efficiency: 0.94f,
                MaxEngineTorque: 360f,
                IdleRpm: 0f,
                MaxRpm: 12000f,
                ShiftUpRpm: 12000f,
                ShiftDownRpm: 0f,
                ShiftTime: 0f,
                EngineBrakeTorque: 40f,
                BrakeTorque: 3600f,
                MaxSpeed: 44f,
                ReverseSpeed: 8f,
                TorquePeakRpm: 0f),

            // A small kart engine, still four gears for the noise.
            ["kart"] = new(
                "kart",
                new[] { 3.2f, 2.1f, 1.5f, 1.15f },
                ReverseRatio: -2.4f,
                FinalDrive: 4.8f,
                Efficiency: 0.84f,
                MaxEngineTorque: 48f,
                IdleRpm: 1800f,
                MaxRpm: 7600f,
                ShiftUpRpm: 6900f,
                ShiftDownRpm: 3000f,
                ShiftTime: 0.08f,
                EngineBrakeTorque: 14f,
                BrakeTorque: 420f,
                MaxSpeed: 24f,
                ReverseSpeed: 5f,
                TorquePeakRpm: 5600f),
        };

    public static IReadOnlyDictionary<string, TransmissionProfile> All => Catalog;

    public static TransmissionProfile Get(string? name)
        => name is not null && Catalog.TryGetValue(name, out var profile)
            ? profile
            : Catalog["street5"];

    public static bool TryGet(string? name, out TransmissionProfile profile)
    {
        if (name is not null && Catalog.TryGetValue(name, out var found))
        {
            profile = found;
            return true;
        }

        profile = Catalog["street5"];
        return false;
    }
}
