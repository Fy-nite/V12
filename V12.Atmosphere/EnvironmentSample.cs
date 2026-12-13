using System;
using System.Numerics;

namespace V12.Atmosphere
{
    /// <summary>What the sample point is sitting in.</summary>
    public enum FluidType
    {
        /// <summary>Hard vacuum. Sound does not travel; suits and cabins matter.</summary>
        Vacuum = 0,
        /// <summary>Breathable or thin gas.</summary>
        Air = 1,
        /// <summary>Liquid water (or a defined liquid).</summary>
        Water = 2,
        /// <summary>Anything else: exotic gas, brine, coolant.</summary>
        Custom = 3,
    }

    /// <summary>
    /// The single answer to "what is the environment at this point?".
    /// Health, suits, cabins, diving, flight, sound and weather all read this
    /// instead of each simulating their own atmosphere.
    /// </summary>
    public readonly struct EnvironmentSample
    {
        /// <summary>Kind of fluid at the point.</summary>
        public readonly FluidType Fluid;

        /// <summary>Absolute pressure in kilopascals. Sea level air is 101.325.</summary>
        public readonly float PressureKPa;

        /// <summary>Oxygen fraction of the gas, 0..1. Earth air is 0.2095.</summary>
        public readonly float OxygenFraction;

        /// <summary>Temperature in degrees Celsius.</summary>
        public readonly float TemperatureC;

        /// <summary>Fluid density in kg/m^3. Air at sea level is ~1.225, water ~1000.</summary>
        public readonly float Density;

        /// <summary>
        /// Wind velocity in m/s. Profiles, compartments and vacuum samples are
        /// zero; a volume may author a current even in liquid, and a blend across
        /// a volume edge can leave a small residual, so do not assume it is zero.
        /// </summary>
        public readonly Vector3 Wind;

        /// <summary>Magnitude of <see cref="Wind"/> in m/s.</summary>
        public float WindSpeed => Wind.Length();

        public EnvironmentSample(
            FluidType fluid, float pressureKPa, float oxygenFraction,
            float temperatureC, float density, Vector3 wind)
        {
            Fluid = fluid;
            PressureKPa = MathF.Max(0f, pressureKPa);
            OxygenFraction = Math.Clamp(oxygenFraction, 0f, 1f);
            TemperatureC = temperatureC;
            Density = MathF.Max(0f, density);
            Wind = wind;
        }

        /// <summary>
        /// Oxygen partial pressure in kPa. Breathing depends on this, not on the
        /// raw fraction: 21% at a third of an atmosphere is thin air.
        /// </summary>
        public float OxygenPartialPressureKPa => PressureKPa * OxygenFraction;

        /// <summary>
        /// Can an unprotected person breathe this? Needs enough oxygen partial
        /// pressure and enough total pressure to keep lungs inflated.
        /// </summary>
        public bool IsBreathable(float minOxygenPartialKPa = 16f, float minTotalKPa = 50f)
            => Fluid == FluidType.Air
               && PressureKPa >= minTotalKPa
               && OxygenPartialPressureKPa >= minOxygenPartialKPa;

        /// <summary>True when there is effectively no gas (space, hard vacuum).</summary>
        public bool IsVacuum => Fluid == FluidType.Vacuum || PressureKPa < 0.1f;

        /// <summary>
        /// Speed of sound in the medium, m/s. Air and custom fluids use the
        /// ideal-gas relation at the sample temperature; water uses 1480 m/s.
        /// Vacuum is silent (0).
        /// </summary>
        public float SoundSpeed
        {
            get
            {
                if (IsVacuum) return 0f;
                if (Fluid == FluidType.Water) return 1480f;
                float kelvin = MathF.Max(1f, TemperatureC + 273.15f);
                return MathF.Sqrt(1.4f * 287.05f * kelvin);
            }
        }

        /// <summary>Sea-level Earth air: the fallback when no module contributes.</summary>
        public static EnvironmentSample DefaultAir => new(
            FluidType.Air, 101.325f, 0.2095f, 15f, 1.225f, Vector3.Zero);

        public static EnvironmentSample Vacuum => new(
            FluidType.Vacuum, 0f, 0f, -270f, 0f, Vector3.Zero);

        /// <summary>Blend two samples (volume edges, surfacing, doorways).</summary>
        public static EnvironmentSample Lerp(in EnvironmentSample a, in EnvironmentSample b, float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            var fluid = t < 0.5f ? a.Fluid : b.Fluid;
            return new EnvironmentSample(
                fluid,
                a.PressureKPa + (b.PressureKPa - a.PressureKPa) * t,
                a.OxygenFraction + (b.OxygenFraction - a.OxygenFraction) * t,
                a.TemperatureC + (b.TemperatureC - a.TemperatureC) * t,
                a.Density + (b.Density - a.Density) * t,
                a.Wind + (b.Wind - a.Wind) * t);
        }

        public override string ToString()
            => $"{Fluid} {PressureKPa:F1} kPa, O2 {OxygenFraction * 100f:F1}% " +
               $"({OxygenPartialPressureKPa:F1} kPa), {TemperatureC:F1} C, " +
               $"{Density:F3} kg/m3, wind {Wind.Length():F1} m/s";

        /// <summary>Short tag for HUDs and logs: "vacuum", "thin air", "water"...</summary>
        public string Describe()
        {
            if (IsVacuum) return "vacuum";
            if (Fluid == FluidType.Water) return "water";
            if (IsBreathable()) return "breathable air";
            if (Fluid == FluidType.Air) return "thin air";
            return Fluid.ToString().ToLowerInvariant();
        }
    }
}
