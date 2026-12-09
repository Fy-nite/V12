using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Atmosphere
{
    /// <summary>
    /// A sealed interior: a cabin, cockpit, cargo hold, submarine or suit volume.
    /// Inside, it reports its own atmosphere instead of the planet's, and it
    /// equalises toward the outside at a leak rate (0 = perfectly sealed).
    ///
    /// This is the simple node model. The full idea (a graph of nodes and links,
    /// flood-fill volumes and panel failure) builds on the same component.
    /// </summary>
    [ComponentEntry("SIMULATION", "Sealed Compartment", SingleInstance = false, SortOrder = 6, Icon = "door-closed")]
    public class SealedCompartmentComponent : ComponentBase, IEnvironmentRegion
    {
        private float _radius = 3f;
        private float _volumeM3 = 30f;
        private float _pressureKPa = 101.325f;
        private float _oxygenFraction = 0.2095f;
        private float _temperatureC = 21f;
        private float _leakRate = 0f;
        private float _temperatureLeakRate = 0.02f;
        private int _priority = 100;
        private bool _enabled = true;

        public override string Name => "Sealed Compartment";
        public override string Description => "Pressurised interior that equalises with the outside";

        /// <summary>Radius of the interior test sphere, metres.</summary>
        public float Radius { get => _radius; set => SetSync(ref _radius, MathF.Max(0.1f, value)); }
        /// <summary>Interior volume, m^3. Drives how fast pressure changes for a given leak.</summary>
        public float VolumeM3 { get => _volumeM3; set => SetSync(ref _volumeM3, MathF.Max(0.01f, value)); }
        public float PressureKPa { get => _pressureKPa; set => SetSync(ref _pressureKPa, MathF.Max(0f, value)); }
        public float OxygenFraction { get => _oxygenFraction; set => SetSync(ref _oxygenFraction, Math.Clamp(value, 0f, 1f)); }
        public float TemperatureC { get => _temperatureC; set => SetSync(ref _temperatureC, value); }

        /// <summary>
        /// Equalisation rate toward the outside, 1/s. 0 is perfectly sealed; 0.1 is
        /// a pinhole; 2 is a blown door. A script or a damaged panel sets this.
        /// </summary>
        public float LeakRate { get => _leakRate; set => SetSync(ref _leakRate, MathF.Max(0f, value)); }
        public float TemperatureLeakRate { get => _temperatureLeakRate; set => SetSync(ref _temperatureLeakRate, MathF.Max(0f, value)); }
        public int Priority { get => _priority; set => SetSync(ref _priority, value); }
        public bool Enabled { get => _enabled; set => SetSync(ref _enabled, value); }

        public bool IsActive => _enabled && Owner != null;

        public SealedCompartmentComponent() { }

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

        public EnvironmentSample ToSample() => new(
            FluidType.Air, _pressureKPa, _oxygenFraction, _temperatureC,
            _pressureKPa > 0.1f ? 1.225f * (_pressureKPa / 101.325f) : 0f,
            Vector3.Zero);

        public override void Update(float deltaTime)
        {
            if (Owner == null || !_enabled) return;
            if (_leakRate <= 0f && _temperatureLeakRate <= 0f) return;

            var service = EnvironmentService.Ensure();
            var outside = service.SampleOutside(WorldPosition);

            if (_leakRate > 0f)
            {
                float t = Math.Clamp(_leakRate * deltaTime, 0f, 1f);
                _pressureKPa += (outside.PressureKPa - _pressureKPa) * t;
                _oxygenFraction += (outside.OxygenFraction - _oxygenFraction) * t;
            }

            if (_temperatureLeakRate > 0f)
            {
                float t = Math.Clamp(_temperatureLeakRate * deltaTime, 0f, 1f);
                _temperatureC += (outside.TemperatureC - _temperatureC) * t;
            }
        }

        public bool TrySample(Vector3 worldPoint, out EnvironmentSample sample, out float weight)
        {
            sample = default;
            weight = 0f;
            if (Owner == null) return false;

            if (Vector3.Distance(WorldPosition, worldPoint) > _radius)
                return false;

            sample = ToSample();
            weight = 1f;
            return true;
        }

        /// <summary>Open the compartment to the outside at a given rate (1/s).</summary>
        public void OpenLeak(float rate) => LeakRate = rate;

        /// <summary>Seal it again.</summary>
        public void Seal() => LeakRate = 0f;

        /// <summary>Restore pressure and oxygen immediately (a refill).</summary>
        public void Repressurise(float pressureKPa = 101.325f, float oxygenFraction = 0.2095f)
        {
            PressureKPa = pressureKPa;
            OxygenFraction = oxygenFraction;
        }

        public override void BuildInspector(IInspector inspector)
        {
            inspector.Section("Sealed Compartment");
            inspector.Float("Radius (m)", () => Radius, v => Radius = v);
            inspector.Float("Volume (m3)", () => VolumeM3, v => VolumeM3 = v);
            inspector.Float("Pressure (kPa)", () => PressureKPa, v => PressureKPa = v);
            inspector.Float("Oxygen Fraction", () => OxygenFraction, v => OxygenFraction = v);
            inspector.Float("Temperature (C)", () => TemperatureC, v => TemperatureC = v);
            inspector.Float("Leak Rate (1/s)", () => LeakRate, v => LeakRate = v);
            inspector.Float("Temp Leak (1/s)", () => TemperatureLeakRate, v => TemperatureLeakRate = v);
            inspector.Int("Priority", () => Priority, v => Priority = v);
            inspector.Bool("Enabled", () => Enabled, v => Enabled = v);
        }

        public override IWorldElement BuildUI() => new Element();
    }
}
