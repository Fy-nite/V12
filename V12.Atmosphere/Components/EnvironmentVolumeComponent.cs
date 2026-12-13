using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Networking;
using V12.Core.UI;

namespace V12.Atmosphere
{
    public enum EnvironmentVolumeShape
    {
        Box,
        Sphere,
    }

    /// <summary>
    /// A region of a specific fluid: a pool, a gas pocket, a smoke cloud, an
    /// artificial atmosphere. Box or sphere in the element's local space, with an
    /// optional edge blend so crossing the surface is smooth.
    /// </summary>
    [ComponentEntry("SIMULATION", "Environment Volume", SingleInstance = false, SortOrder = 5, Icon = "cube")]
    public class EnvironmentVolumeComponent : ComponentBase, IEnvironmentRegion
    {
        private EnvironmentVolumeShape _shape = EnvironmentVolumeShape.Box;
        private float _width = 4f, _height = 3f, _depth = 4f;
        private float _radius = 2f;
        private float _blendDistance = 0.5f;
        private FluidType _fluid = FluidType.Water;
        private float _pressureKPa = 101.325f;
        private float _oxygenFraction = 0.2095f;
        private float _temperatureC = 15f;
        private float _density = 1000f;
        private Vector3 _wind;
        private int _priority = 10;
        private bool _enabled = true;

        public override string Name => "Environment Volume";
        public override string Description => "A box or sphere of water, gas or custom fluid";

        public EnvironmentVolumeShape Shape { get => _shape; set => SetSync(ref _shape, value); }
        public float Width { get => _width; set => SetSync(ref _width, MathF.Max(0.01f, value)); }
        public float Height { get => _height; set => SetSync(ref _height, MathF.Max(0.01f, value)); }
        public float Depth { get => _depth; set => SetSync(ref _depth, MathF.Max(0.01f, value)); }
        public float Radius { get => _radius; set => SetSync(ref _radius, MathF.Max(0.01f, value)); }
        public float BlendDistance { get => _blendDistance; set => SetSync(ref _blendDistance, MathF.Max(0f, value)); }

        // Runtime-driven fields replicate. A script that changes a volume (a
        // depth curve on PressureKPa, a closed door changing the fluid) is seen
        // by clients instead of only the simulating peer. The shape and size are
        // authored geometry, so they stay local; Wind is a Vector3 and is left
        // to the game to replicate if it drives currents.
        [Sync] public FluidType Fluid { get => _fluid; set => SetSync(ref _fluid, value); }
        [Sync] public float PressureKPa { get => _pressureKPa; set => SetSync(ref _pressureKPa, MathF.Max(0f, value)); }
        [Sync] public float OxygenFraction { get => _oxygenFraction; set => SetSync(ref _oxygenFraction, Math.Clamp(value, 0f, 1f)); }
        [Sync] public float TemperatureC { get => _temperatureC; set => SetSync(ref _temperatureC, value); }
        [Sync] public float Density { get => _density; set => SetSync(ref _density, MathF.Max(0f, value)); }
        public Vector3 Wind { get => _wind; set => SetSync(ref _wind, value); }
        [Sync] public int Priority { get => _priority; set => SetSync(ref _priority, value); }
        [Sync] public bool Enabled { get => _enabled; set => SetSync(ref _enabled, value); }

        public bool IsActive => _enabled && Owner != null;

        public EnvironmentVolumeComponent() { }

        public override void OnAttach(IWorldElement worldElement)
        {
            // The service is only needed when something samples the world.
            base.OnAttach(worldElement);
        }

        public EnvironmentSample ToSample() => new(
            _fluid, _pressureKPa, _oxygenFraction, _temperatureC, _density, _wind);

        public bool TrySample(Vector3 worldPoint, out EnvironmentSample sample, out float weight)
        {
            sample = default;
            weight = 0f;
            if (Owner == null) return false;

            // Work in the element's local space so the volume follows rotation.
            var inverse = Owner.WorldTransform;
            if (!Matrix4x4.Invert(inverse, out var toLocal)) return false;
            var local = Vector3.Transform(worldPoint, toLocal);

            float inside; // metres inside the surface, negative when outside
            if (_shape == EnvironmentVolumeShape.Sphere)
            {
                inside = _radius - local.Length();
            }
            else
            {
                var half = new Vector3(_width, _height, _depth) * 0.5f;
                var d = new Vector3(
                    half.X - MathF.Abs(local.X),
                    half.Y - MathF.Abs(local.Y),
                    half.Z - MathF.Abs(local.Z));
                inside = MathF.Min(d.X, MathF.Min(d.Y, d.Z));
            }

            if (inside < 0f) return false;

            // A soft edge only exists inside the surface. Clamp it to the
            // volume's half-thickness so a large BlendDistance cannot leave the
            // centre permanently part-blended (a 1 m-thick box with a 2 m blend
            // used to be only 50% volume at its centre).
            float blend = _blendDistance;
            if (blend > 0f)
            {
                float halfThickness = _shape == EnvironmentVolumeShape.Sphere
                    ? _radius
                    : MathF.Min(_width, MathF.Min(_height, _depth)) * 0.5f;
                blend = MathF.Min(blend, halfThickness);
            }

            weight = blend <= 0f
                ? 1f
                : Math.Clamp(inside / blend, 0f, 1f);

            sample = ToSample();
            return true;
        }

        public override void BuildInspector(IInspector inspector)
        {
            inspector.Section("Environment Volume");
            inspector.Enum("Shape", () => Shape, v => Shape = v);
            inspector.Float("Width", () => Width, v => Width = v);
            inspector.Float("Height", () => Height, v => Height = v);
            inspector.Float("Depth", () => Depth, v => Depth = v);
            inspector.Float("Radius", () => Radius, v => Radius = v);
            inspector.Float("Blend Distance", () => BlendDistance, v => BlendDistance = v);
            inspector.Enum("Fluid", () => Fluid, v => Fluid = v);
            inspector.Float("Pressure (kPa)", () => PressureKPa, v => PressureKPa = v);
            inspector.Float("Oxygen Fraction", () => OxygenFraction, v => OxygenFraction = v);
            inspector.Float("Temperature (C)", () => TemperatureC, v => TemperatureC = v);
            inspector.Float("Density (kg/m3)", () => Density, v => Density = v);
            inspector.Vector3("Wind (m/s)", () => Wind, v => Wind = (Vector3)v);
            inspector.Int("Priority", () => Priority, v => Priority = v);
            inspector.Bool("Enabled", () => Enabled, v => Enabled = v);
        }

        public override IWorldElement BuildUI() => new Element();
    }
}
