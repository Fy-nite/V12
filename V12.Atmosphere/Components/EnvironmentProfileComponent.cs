using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Atmosphere
{
    /// <summary>
    /// A planet or level atmosphere. Put one on the planet element; the element's
    /// world position is the body centre and <see cref="Radius"/> is its surface.
    /// The nearest enabled profile answers any point outside a volume.
    /// </summary>
    [ComponentEntry("SIMULATION", "Environment Profile", SingleInstance = true, SortOrder = 4, Icon = "globe")]
    public class EnvironmentProfileComponent : ComponentBase
    {
        private float _radius = 2_400_000f;
        private float _seaLevelPressureKPa = 101.325f;
        private float _seaLevelDensity = 1.225f;
        private float _seaLevelTemperatureC = 15f;
        private float _scaleHeight = 8500f;
        private float _lapseRatePerKm = 6.5f;
        private float _oxygenFraction = 0.2095f;
        private float _vacuumThresholdKPa = 0.1f;
        private bool _enabled = true;

        public override string Name => "Environment Profile";
        public override string Description => "Planet atmosphere: pressure, oxygen and temperature by altitude";

        /// <summary>Body radius in metres; altitude is distance from the centre minus this.</summary>
        public float Radius { get => _radius; set => SetSync(ref _radius, MathF.Max(1f, value)); }
        public float SeaLevelPressureKPa { get => _seaLevelPressureKPa; set => SetSync(ref _seaLevelPressureKPa, MathF.Max(0f, value)); }
        public float SeaLevelDensity { get => _seaLevelDensity; set => SetSync(ref _seaLevelDensity, MathF.Max(0f, value)); }
        public float SeaLevelTemperatureC { get => _seaLevelTemperatureC; set => SetSync(ref _seaLevelTemperatureC, value); }
        public float ScaleHeight { get => _scaleHeight; set => SetSync(ref _scaleHeight, MathF.Max(1f, value)); }
        public float LapseRatePerKm { get => _lapseRatePerKm; set => SetSync(ref _lapseRatePerKm, value); }
        public float OxygenFraction { get => _oxygenFraction; set => SetSync(ref _oxygenFraction, Math.Clamp(value, 0f, 1f)); }
        public float VacuumThresholdKPa { get => _vacuumThresholdKPa; set => SetSync(ref _vacuumThresholdKPa, MathF.Max(0f, value)); }
        public bool Enabled { get => _enabled; set => SetSync(ref _enabled, value); }

        public EnvironmentProfileComponent() { }

        public override void OnAttach(IWorldElement worldElement)
        {
            base.OnAttach(worldElement);
            EnvironmentService.Ensure();
        }

        public Vector3 WorldPosition
        {
            get
            {
                if (Owner == null) return Vector3.Zero;
                var m = Owner.WorldTransform;
                return new Vector3(m.M41, m.M42, m.M43);
            }
        }

        public EnvironmentProfile ToProfile() => new(
            Owner?.Name ?? "environment",
            Math.Max(1f, _radius),
            _seaLevelPressureKPa,
            _seaLevelDensity,
            _seaLevelTemperatureC,
            _scaleHeight,
            _lapseRatePerKm,
            _oxygenFraction,
            _vacuumThresholdKPa);

        /// <summary>The sample at this element's own position (useful for debugging).</summary>
        public EnvironmentSample SampleHere()
            => ToProfile().SampleAtAltitude(Vector3.Distance(WorldPosition, WorldPosition));

        public override void BuildInspector(IInspector inspector)
        {
            inspector.Section("Environment Profile");
            inspector.Float("Radius (m)", () => Radius, v => Radius = v);
            inspector.Float("Sea Level Pressure (kPa)", () => SeaLevelPressureKPa, v => SeaLevelPressureKPa = v);
            inspector.Float("Sea Level Density (kg/m3)", () => SeaLevelDensity, v => SeaLevelDensity = v);
            inspector.Float("Sea Level Temp (C)", () => SeaLevelTemperatureC, v => SeaLevelTemperatureC = v);
            inspector.Float("Scale Height (m)", () => ScaleHeight, v => ScaleHeight = v);
            inspector.Float("Lapse (C/km)", () => LapseRatePerKm, v => LapseRatePerKm = v);
            inspector.Float("Oxygen Fraction", () => OxygenFraction, v => OxygenFraction = v);
            inspector.Float("Vacuum Threshold (kPa)", () => VacuumThresholdKPa, v => VacuumThresholdKPa = v);
            inspector.Bool("Enabled", () => Enabled, v => Enabled = v);
        }

        public override IWorldElement BuildUI() => new Element();
    }
}
