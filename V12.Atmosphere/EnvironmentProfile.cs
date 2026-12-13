using System;

namespace V12.Atmosphere
{
    /// <summary>
    /// A planet or level atmosphere described by an exponential pressure curve
    /// plus a temperature lapse rate. This is the cheap 95%: enough for hypoxia,
    /// flight feel, cabins and space suits without simulating a fluid.
    /// </summary>
    public readonly struct EnvironmentProfile
    {
        public readonly string Name;

        /// <summary>Body radius in metres. Altitude is measured from this surface.</summary>
        public readonly double Radius;

        /// <summary>Pressure at the surface, kPa.</summary>
        public readonly double SeaLevelPressureKPa;

        /// <summary>Air density at the surface, kg/m^3.</summary>
        public readonly double SeaLevelDensity;

        /// <summary>Surface temperature, degrees Celsius.</summary>
        public readonly double SeaLevelTemperatureC;

        /// <summary>Scale height: altitude over which pressure falls by 1/e, metres.</summary>
        public readonly double ScaleHeight;

        /// <summary>Temperature lapse, degrees Celsius per kilometre of altitude.</summary>
        public readonly double LapseRatePerKm;

        /// <summary>Oxygen fraction of the gas, 0..1.</summary>
        public readonly double OxygenFraction;

        /// <summary>Pressure below which the sample is treated as vacuum, kPa.</summary>
        public readonly double VacuumThresholdKPa;

        public EnvironmentProfile(
            string name, double radius,
            double seaLevelPressureKPa = 101.325, double seaLevelDensity = 1.225,
            double seaLevelTemperatureC = 15, double scaleHeight = 8500,
            double lapseRatePerKm = 6.5, double oxygenFraction = 0.2095,
            double vacuumThresholdKPa = 0.1)
        {
            if (radius <= 0) throw new ArgumentOutOfRangeException(nameof(radius));
            Name = name;
            Radius = radius;
            SeaLevelPressureKPa = Math.Max(0, seaLevelPressureKPa);
            SeaLevelDensity = Math.Max(0, seaLevelDensity);
            SeaLevelTemperatureC = seaLevelTemperatureC;
            ScaleHeight = Math.Max(1, scaleHeight);
            LapseRatePerKm = lapseRatePerKm;
            OxygenFraction = Math.Clamp(oxygenFraction, 0, 1);
            VacuumThresholdKPa = Math.Max(0, vacuumThresholdKPa);
        }

        /// <summary>
        /// Sample this atmosphere at an altitude above the surface, in metres.
        /// Above the atmosphere the result is vacuum (no pressure, no density).
        /// The temperature eases from the tropopause value to the deep-space
        /// baseline over a few scale heights instead of snapping to -270 C at
        /// the vacuum threshold. Vacuum has no gas temperature, but a planet's
        /// upper atmosphere does not jump to deep space in one metre.
        /// </summary>
        public EnvironmentSample SampleAtAltitude(double altitudeMetres)
        {
            double h = Math.Max(0, altitudeMetres);
            double pressure = SeaLevelPressureKPa * Math.Exp(-h / ScaleHeight);
            double density = SeaLevelDensity * Math.Exp(-h / ScaleHeight);

            // Lapse only near the surface; clamp so high altitude does not go
            // absurdly cold (a real atmosphere has a tropopause).
            double temperature = SeaLevelTemperatureC - LapseRatePerKm * (h / 1000.0);
            temperature = Math.Max(-90.0, temperature);

            if (pressure < VacuumThresholdKPa)
            {
                // The altitude where the profile crosses its vacuum threshold.
                // Negative or infinite profiles (no gas, no threshold) start the
                // blend at sea level so they still reach the baseline smoothly.
                double thresholdAltitude = VacuumThresholdKPa > 0 && SeaLevelPressureKPa > VacuumThresholdKPa
                    ? ScaleHeight * Math.Log(SeaLevelPressureKPa / VacuumThresholdKPa)
                    : 0;

                const double transitionScaleHeights = 4.0;
                double span = Math.Max(1.0, ScaleHeight * transitionScaleHeights);
                double t = Math.Clamp((h - thresholdAltitude) / span, 0.0, 1.0);
                double vacuumTemperature = temperature
                    + (EnvironmentSample.Vacuum.TemperatureC - temperature) * t;

                return new EnvironmentSample(
                    FluidType.Vacuum, 0f, 0f, (float)vacuumTemperature, 0f,
                    System.Numerics.Vector3.Zero);
            }

            return new EnvironmentSample(
                FluidType.Air,
                (float)pressure,
                (float)OxygenFraction,
                (float)temperature,
                (float)density,
                System.Numerics.Vector3.Zero);
        }

        /// <summary>Earth, for reference and sensible defaults.</summary>
        public static EnvironmentProfile Earth => new(
            "Earth", 6_371_000);

        /// <summary>The EcoVR working planet: 2,400 km radius, 1g, Earth-like air.</summary>
        public static EnvironmentProfile EcoVRWorking => new(
            "EcoVR working planet", 2_400_000);

        /// <summary>A thin, unbreathable atmosphere (Mars-ish): useful for suit gameplay.</summary>
        public static EnvironmentProfile Thin => new(
            "Thin atmosphere", 2_400_000,
            seaLevelPressureKPa: 0.6, seaLevelDensity: 0.02,
            seaLevelTemperatureC: -60, oxygenFraction: 0.001);

        public override string ToString()
            => $"{Name}(R:{Radius / 1000:F0} km, P0:{SeaLevelPressureKPa:F1} kPa)";
    }
}
