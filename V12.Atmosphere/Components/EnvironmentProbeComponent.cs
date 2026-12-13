using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Atmosphere
{
    /// <summary>
    /// Samples the environment at this element every tick and exposes the result
    /// as read-only properties. Put it on the player, a HUD anchor or a debug
    /// prop; game scripts and Contract read the properties instead of touching
    /// the atmosphere maths.
    /// </summary>
    [ComponentEntry("SIMULATION", "Environment Probe", SingleInstance = false, SortOrder = 7, Icon = "thermometer")]
    public class EnvironmentProbeComponent : ComponentBase
    {
        private float _logEverySeconds;
        private float _logTimer;
        private bool _enabled = true;

        public override string Name => "Environment Probe";
        public override string Description => "Reads the environment sample at this element";

        /// <summary>
        /// The probe is a read-only sensor: a HUD on a client must sample the
        /// world the client renders, even though the client does not simulate the
        /// player body. Every peer ticks it.
        /// </summary>
        public override ComponentSimulationScope SimulationScope
            => ComponentSimulationScope.Everywhere;

        public bool Enabled { get => _enabled; set => SetSync(ref _enabled, value); }

        /// <summary>Log the sample at this interval; 0 disables logging.</summary>
        public float LogEverySeconds { get => _logEverySeconds; set => SetSync(ref _logEverySeconds, MathF.Max(0f, value)); }

        public EnvironmentSample Sample { get; private set; } = EnvironmentSample.DefaultAir;

        public float PressureKPa => Sample.PressureKPa;
        public float OxygenFraction => Sample.OxygenFraction;
        public float OxygenPartialKPa => Sample.OxygenPartialPressureKPa;
        public float TemperatureC => Sample.TemperatureC;
        public float Density => Sample.Density;
        public Vector3 Wind => Sample.Wind;
        public string Fluid => Sample.Fluid.ToString();
        public string DescriptionText => Sample.Describe();
        public bool Breathable => Sample.IsBreathable();
        public bool InVacuum => Sample.IsVacuum;

        public EnvironmentProbeComponent() { }

        public override void OnAttach(IWorldElement worldElement)
        {
            base.OnAttach(worldElement);

            // A world can be parsed before a GameRoot exists (tooling, a unit
            // test). Keep the default sample instead of throwing from attach.
            if (GameRoot.Instance != null)
                Sample = Read();
        }

        public override void Update(float deltaTime)
        {
            if (Owner == null || !_enabled) return;

            Sample = Read();

            if (_logEverySeconds <= 0f) return;
            _logTimer += deltaTime;
            if (_logTimer < _logEverySeconds) return;
            _logTimer = 0f;
            GameRoot.Log?.Information("[Environment] {Where}: {Sample}",
                Owner.Name, Sample.ToString());
        }

        private EnvironmentSample Read()
        {
            if (Owner == null || GameRoot.Instance == null)
                return EnvironmentSample.DefaultAir;

            var m = Owner.WorldTransform;
            var point = new Vector3(m.M41, m.M42, m.M43);
            return EnvironmentService.Ensure().Sample(point);
        }

        public override void BuildInspector(IInspector inspector)
        {
            inspector.Section("Environment Probe");
            inspector.Bool("Enabled", () => Enabled, v => Enabled = v);
            inspector.Float("Log Every (s)", () => LogEverySeconds, v => LogEverySeconds = v);
            inspector.String("Fluid", () => Fluid, _ => { });
            inspector.String("Pressure (kPa)", () => $"{PressureKPa:F2}", _ => { });
            inspector.String("Oxygen", () => $"{OxygenFraction * 100f:F1}% ({OxygenPartialKPa:F1} kPa)", _ => { });
            inspector.String("Temperature (C)", () => $"{TemperatureC:F1}", _ => { });
            inspector.String("Density (kg/m3)", () => $"{Density:F3}", _ => { });
            inspector.String("Wind (m/s)", () => $"{Wind.Length():F1}", _ => { });
            inspector.String("Breathable", () => Breathable ? "yes" : "no", _ => { });
            inspector.String("Summary", () => DescriptionText, _ => { });
        }

        public override IWorldElement BuildUI() => new Element();
    }
}
