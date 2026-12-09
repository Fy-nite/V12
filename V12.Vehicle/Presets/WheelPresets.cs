using System;
using System.Collections.Generic;

namespace V12.Vehicle.Presets;

/// <summary>
/// How much grip a tire can make, and how it behaves once it lets go. A tire is
/// multiplied by the surface under it, so the same tire is not magic on ice.
/// </summary>
// PeakFriction is against a neutral surface; PeakSlipSpeed is the m/s of lateral
// slip at which force peaks. HandbrakeGripScale is the fraction of lateral grip
// a locked rear wheel keeps.
public readonly record struct TireProfile(
    string Name,
    float PeakFriction,
    float PeakSlipSpeed,
    float RollingResistance,
    float HandbrakeGripScale)
{
    public static TireProfile Default { get; } = TirePresets.Get("street");
}

/// <summary>
/// What the ground is made of. Surfaces scale tire grip and add their own rolling
/// resistance, so a track can mix asphalt, rubber, grass and ice without special
/// cases in the wheel code.
/// </summary>
// Friction multiplies the tire's peak friction; RollingResistance is added to
// the tire's own coefficient.
public readonly record struct SurfaceProfile(
    string Name,
    float Friction,
    float RollingResistance)
{
    public static SurfaceProfile Default { get; } = SurfacePresets.Get("asphalt");
}

/// <summary>Built-in tire catalog. Names are the values authored on wheels.</summary>
public static class TirePresets
{
    private static readonly Dictionary<string, TireProfile> Catalog =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // The all-round road tire: predictable, a little understeery.
            ["street"] = new("street", 1.00f, 1.10f, 0.014f, 0.45f),
            // More grip and a sharper breakaway, for fast road cars.
            ["sport"] = new("sport", 1.18f, 1.25f, 0.016f, 0.40f),
            // Maximum dry grip; marginal in the wet and quick to snap.
            ["slick"] = new("slick", 1.35f, 1.35f, 0.018f, 0.35f),
            // Low grip at the limit, so the car slides instead of snapping.
            ["drift"] = new("drift", 1.02f, 0.90f, 0.020f, 0.24f),
            // Soft, tall tread for grass, dirt and gravel.
            ["offroad"] = new("offroad", 1.05f, 1.50f, 0.034f, 0.50f),
            ["allterrain"] = new("allterrain", 0.98f, 1.42f, 0.030f, 0.50f),
            // High-slip friction: sideways it is loose, straight it still bites.
            ["ice"] = new("ice", 0.48f, 1.80f, 0.009f, 0.62f),
            // Soft compound that keeps bite under launch torque.
            ["drag"] = new("drag", 1.55f, 1.00f, 0.020f, 0.30f),
            // Low rolling loss; a little less peak grip.
            ["eco"] = new("eco", 0.86f, 1.20f, 0.008f, 0.52f),
        };

    public static IReadOnlyDictionary<string, TireProfile> All => Catalog;

    public static TireProfile Get(string? name)
        => name is not null && Catalog.TryGetValue(name, out var profile)
            ? profile
            : TireProfile.Default;

    public static bool TryGet(string? name, out TireProfile profile)
    {
        if (name is not null && Catalog.TryGetValue(name, out var found))
        {
            profile = found;
            return true;
        }

        profile = TireProfile.Default;
        return false;
    }
}

/// <summary>Built-in ground surface catalog.</summary>
public static class SurfacePresets
{
    private static readonly Dictionary<string, SurfaceProfile> Catalog =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["asphalt"] = new("asphalt", 1.00f, 0.012f),
            ["concrete"] = new("concrete", 0.96f, 0.013f),
            // A rubber mat or a prepped launch pad: more grip than dry asphalt.
            ["rubber"] = new("rubber", 1.28f, 0.018f),
            ["grass"] = new("grass", 0.62f, 0.045f),
            ["dirt"] = new("dirt", 0.56f, 0.050f),
            ["gravel"] = new("gravel", 0.50f, 0.055f),
            ["sand"] = new("sand", 0.42f, 0.070f),
            ["snow"] = new("snow", 0.34f, 0.020f),
            // Deliberately barely drivable.
            ["ice"] = new("ice", 0.12f, 0.004f),
            // "Slippery" is the game-feel option: oil or wet steel.
            ["slippery"] = new("slippery", 0.08f, 0.006f),
            ["metal"] = new("metal", 0.44f, 0.016f),
            ["wood"] = new("wood", 0.80f, 0.020f),
        };

    public static IReadOnlyDictionary<string, SurfaceProfile> All => Catalog;

    public static SurfaceProfile Get(string? name)
        => name is not null && Catalog.TryGetValue(name, out var profile)
            ? profile
            : SurfaceProfile.Default;

    public static bool TryGet(string? name, out SurfaceProfile profile)
    {
        if (name is not null && Catalog.TryGetValue(name, out var found))
        {
            profile = found;
            return true;
        }

        profile = SurfaceProfile.Default;
        return false;
    }

    /// <summary>Grip order for a HUD, low to high.</summary>
    public static IReadOnlyList<string> Names { get; } = new[]
    {
        "slippery", "ice", "snow", "sand", "metal", "gravel", "dirt", "grass",
        "wood", "concrete", "asphalt", "rubber",
    };
}
