using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Networking;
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
        // A sealed cabin is insulated by default: it holds its authored
        // temperature. A hull that should follow the outside sets this above 0,
        // and OpenLeak derives a slower temperature rate from the gas leak.
        private float _temperatureLeakRate = 0f;
        private int _priority = 100;
        private bool _enabled = true;

        public override string Name => "Sealed Compartment";
        public override string Description => "Pressurised interior that equalises with the outside";

        /// <summary>Radius of the interior test sphere, metres.</summary>
        public float Radius { get => _radius; set => SetSync(ref _radius, MathF.Max(0.1f, value)); }
        /// <summary>
        /// Interior volume, m^3. The gas leak uses a 30 m³ reference, so a 300 m³
        /// cabin equalises ten times more slowly for the same LeakRate.
        /// </summary>
        public float VolumeM3 { get => _volumeM3; set => SetSync(ref _volumeM3, MathF.Max(0.01f, value)); }
        [Sync] public float PressureKPa { get => _pressureKPa; set => SetSync(ref _pressureKPa, MathF.Max(0f, value)); }
        [Sync] public float OxygenFraction { get => _oxygenFraction; set => SetSync(ref _oxygenFraction, Math.Clamp(value, 0f, 1f)); }
        [Sync] public float TemperatureC { get => _temperatureC; set => SetSync(ref _temperatureC, value); }

        /// <summary>
        /// Gas equalisation rate toward the outside, 1/s. 0 stops gas exchange;
        /// 0.1 is a pinhole; 2 is a blown door. Use <see cref="Seal"/> to close
        /// both gas and temperature exchange.
        /// </summary>
        [Sync] public float LeakRate { get => _leakRate; set => SetSync(ref _leakRate, MathF.Max(0f, value)); }

        /// <summary>
        /// Temperature equalisation rate, 1/s. 0 means the compartment holds its
        /// authored temperature even when the gas leaks. OpenLeak sets a slower
        /// rate derived from the gas leak when this is 0.
        /// </summary>
        [Sync] public float TemperatureLeakRate { get => _temperatureLeakRate; set => SetSync(ref _temperatureLeakRate, MathF.Max(0f, value)); }
        [Sync] public int Priority { get => _priority; set => SetSync(ref _priority, value); }
        [Sync] public bool Enabled { get => _enabled; set => SetSync(ref _enabled, value); }

        public bool IsActive => _enabled && Owner != null;

        public SealedCompartmentComponent() { }

        public override void OnAttach(IWorldElement worldElement)
        {
            // The service is only needed once the compartment starts ticking.
            base.OnAttach(worldElement);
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

            // Use SampleExcept, not SampleOutside: a compartment inside a water
            // volume should equalise with the water, and a room inside a room
            // with the outer room. SampleOutside deliberately returns the bare
            // planet layer and is for weather, not for a hull breach.
            var outside = service.SampleExcept(WorldPosition, this);

            if (_leakRate > 0f)
            {
                // A larger interior takes longer to drain for the same leak rate.
                const float referenceVolumeM3 = 30f;
                float volumeFactor = Math.Clamp(
                    referenceVolumeM3 / MathF.Max(0.01f, _volumeM3), 0.01f, 100f);
                float t = Math.Clamp(_leakRate * volumeFactor * deltaTime, 0f, 1f);

                PressureKPa += (outside.PressureKPa - PressureKPa) * t;
                OxygenFraction += (outside.OxygenFraction - OxygenFraction) * t;
            }

            if (_temperatureLeakRate > 0f)
            {
                float t = Math.Clamp(_temperatureLeakRate * deltaTime, 0f, 1f);
                TemperatureC += (outside.TemperatureC - TemperatureC) * t;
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

        /// <summary>
        /// Open the compartment to the outside at a given gas rate (1/s). A hole
        /// also exchanges heat; when <paramref name="temperatureRate"/> is omitted
        /// and the compartment had no temperature leak, a slower rate is derived
        /// from the gas leak. Pass 0 to keep the interior temperature insulated.
        /// </summary>
        public void OpenLeak(float rate, float temperatureRate = -1f)
        {
            LeakRate = rate;

            if (temperatureRate >= 0f)
            {
                TemperatureLeakRate = temperatureRate;
            }
            else if (rate > 0f && _temperatureLeakRate <= 0f)
            {
                TemperatureLeakRate = MathF.Max(0.01f, rate * 0.05f);
            }
        }

        /// <summary>Seal the gas and the temperature exchange completely.</summary>
        public void Seal()
        {
            LeakRate = 0f;
            TemperatureLeakRate = 0f;
        }

        /// <summary>Restore pressure and oxygen immediately (a refill).</summary>
        public void Repressurise(float pressureKPa = 101.325f, float oxygenFraction = 0.2095f)
        {
            PressureKPa = pressureKPa;
            OxygenFraction = oxygenFraction;
        }

        /// <summary>
        /// Add heat in degrees Celsius. A heater or life-support script calls this
        /// with <c>rate * deltaTime</c>; the compartment holds temperature when its
        /// TemperatureLeakRate is 0.
        /// </summary>
        public void Heat(float deltaC) => TemperatureC += MathF.Max(0f, deltaC);

        /// <summary>Remove heat in degrees Celsius, clamped at absolute zero.</summary>
        public void Cool(float deltaC)
            => TemperatureC = MathF.Max(-270f, TemperatureC - MathF.Max(0f, deltaC));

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
