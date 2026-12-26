using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Core.UI;

namespace V12.Simulation.Components
{
    /// <summary>
    /// Drives a directional light element from the world's
    /// <see cref="WorldClockComponent"/>: orientation (local +Z toward the sun),
    /// energy and colour (white at noon, warm and dim at the horizon), plus the
    /// scene <see cref="EnvironmentComponent"/>'s ambient light.
    ///
    /// Put it on the same element as the <see cref="GenericLightComponent"/>.
    /// Runs on every peer (<see cref="ComponentSimulationScope.Everywhere"/>)
    /// and writes presentation only; the underlying clock value is synced.
    /// </summary>
    [ComponentEntry("LIGHTING", "Sun Light", SingleInstance = true, SortOrder = 2, Icon = "sun")]
    public sealed class SunLightComponent : ComponentBase
    {
        private string _clockName = "WorldClock";
        private string _environmentName = "Environment";
        private float _maxEnergy = 1.35f;
        private float _dayColorR = 1.0f, _dayColorG = 0.97f, _dayColorB = 0.92f;
        private float _sunsetColorR = 1.0f, _sunsetColorG = 0.55f, _sunsetColorB = 0.28f;
        private float _dayAmbientEnergy = 0.55f;
        private float _nightAmbientEnergy = 0.05f;
        private float _dayAmbientR = 0.42f, _dayAmbientG = 0.48f, _dayAmbientB = 0.58f;
        private float _nightAmbientR = 0.05f, _nightAmbientG = 0.07f, _nightAmbientB = 0.14f;

        private IWorldElement? _owner;
        private World? _world;
        private GenericLightComponent? _light;
        private EnvironmentComponent? _environment;
        private WorldClockComponent? _clock;

        public override string Name => "Sun Light";
        public override string Description => "Orients and colours the sun light from the world clock";

        public override ComponentSimulationScope SimulationScope => ComponentSimulationScope.Everywhere;

        /// <summary>Root element name of the world clock to read. Empty finds the first clock in the world.</summary>
        public string ClockName
        {
            get => _clockName;
            set => _clockName = value ?? string.Empty;
        }

        /// <summary>Root element name of the Environment element whose ambient light follows the sun.</summary>
        public string EnvironmentName
        {
            get => _environmentName;
            set => _environmentName = value ?? string.Empty;
        }

        /// <summary>Directional light energy at full daylight.</summary>
        public float MaxEnergy
        {
            get => _maxEnergy;
            set => _maxEnergy = MathF.Max(0f, value);
        }

        public float DayColorR { get => _dayColorR; set => _dayColorR = Math.Clamp(value, 0f, 1f); }
        public float DayColorG { get => _dayColorG; set => _dayColorG = Math.Clamp(value, 0f, 1f); }
        public float DayColorB { get => _dayColorB; set => _dayColorB = Math.Clamp(value, 0f, 1f); }
        public float SunsetColorR { get => _sunsetColorR; set => _sunsetColorR = Math.Clamp(value, 0f, 1f); }
        public float SunsetColorG { get => _sunsetColorG; set => _sunsetColorG = Math.Clamp(value, 0f, 1f); }
        public float SunsetColorB { get => _sunsetColorB; set => _sunsetColorB = Math.Clamp(value, 0f, 1f); }

        public float DayAmbientEnergy { get => _dayAmbientEnergy; set => _dayAmbientEnergy = MathF.Max(0f, value); }
        public float NightAmbientEnergy { get => _nightAmbientEnergy; set => _nightAmbientEnergy = MathF.Max(0f, value); }
        public float DayAmbientR { get => _dayAmbientR; set => _dayAmbientR = Math.Clamp(value, 0f, 1f); }
        public float DayAmbientG { get => _dayAmbientG; set => _dayAmbientG = Math.Clamp(value, 0f, 1f); }
        public float DayAmbientB { get => _dayAmbientB; set => _dayAmbientB = Math.Clamp(value, 0f, 1f); }
        public float NightAmbientR { get => _nightAmbientR; set => _nightAmbientR = Math.Clamp(value, 0f, 1f); }
        public float NightAmbientG { get => _nightAmbientG; set => _nightAmbientG = Math.Clamp(value, 0f, 1f); }
        public float NightAmbientB { get => _nightAmbientB; set => _nightAmbientB = Math.Clamp(value, 0f, 1f); }

        public override void OnAttach(IWorldElement worldElement)
        {
            base.OnAttach(worldElement);
            _owner = worldElement;
            _light = worldElement.GetComponent<GenericLightComponent>();
        }

        public override void OnDetach(IWorldElement worldElement)
        {
            _owner = null;
            _world = null;
            _light = null;
            _environment = null;
            _clock = null;
            base.OnDetach(worldElement);
        }

        public override void Update(float deltaTime)
        {
            if (_owner == null) return;

            var root = GameRoot.Instance;
            if (root == null) return;

            var world = root.FindOwningWorld(_owner);
            if (world == null || !world.TickingEnabled) return;

            if (!ReferenceEquals(_world, world))
            {
                _world = world;
                _clock = null;
                _environment = null;
            }

            _light ??= _owner.GetComponent<GenericLightComponent>();
            if (_light == null) return;

            _clock ??= WorldClockComponent.Find(world, ClockName);
            if (_clock == null) return;

            SolarSample now = _clock.Sample();
            Vector3 sunDirection = now.SunDirection;

            OrientToward(_owner, sunDirection);

            // Energy follows the sun above the horizon; colour warms as it sets.
            float elevation = sunDirection.Y;
            float brightness = SimulationWorldLookup.SmoothStep(-0.02f, 0.22f, elevation);
            float warmth = 1f - SimulationWorldLookup.SmoothStep(0.02f, 0.38f, elevation);

            float energy = MaxEnergy * brightness;
            float colorR = SimulationWorldLookup.Lerp(DayColorR, SunsetColorR, warmth);
            float colorG = SimulationWorldLookup.Lerp(DayColorG, SunsetColorG, warmth);
            float colorB = SimulationWorldLookup.Lerp(DayColorB, SunsetColorB, warmth);

            SetFloat(energy, _light.Energy, v => _light.Energy = v, 0.002f);
            SetFloat(colorR, _light.ColorR, v => _light.ColorR = v, 0.002f);
            SetFloat(colorG, _light.ColorG, v => _light.ColorG = v, 0.002f);
            SetFloat(colorB, _light.ColorB, v => _light.ColorB = v, 0.002f);

            _environment ??= SimulationWorldLookup.FindRoot(world, EnvironmentName)?.GetComponent<EnvironmentComponent>();
            if (_environment != null)
            {
                float day = now.Daylight;
                float ambientEnergy = SimulationWorldLookup.Lerp(NightAmbientEnergy, DayAmbientEnergy, day);
                float ambientR = SimulationWorldLookup.Lerp(NightAmbientR, DayAmbientR, day);
                float ambientG = SimulationWorldLookup.Lerp(NightAmbientG, DayAmbientG, day);
                float ambientB = SimulationWorldLookup.Lerp(NightAmbientB, DayAmbientB, day);

                SetFloat(ambientEnergy, _environment.AmbientEnergy, v => _environment.AmbientEnergy = v, 0.002f);
                SetFloat(ambientR, _environment.AmbientR, v => _environment.AmbientR = v, 0.002f);
                SetFloat(ambientG, _environment.AmbientG, v => _environment.AmbientG = v, 0.002f);
                SetFloat(ambientB, _environment.AmbientB, v => _environment.AmbientB = v, 0.002f);
            }
        }

        private static void SetFloat(float value, float current, Action<float> apply, float epsilon)
        {
            if (MathF.Abs(value - current) > epsilon)
                apply(value);
        }

        /// <summary>
        /// Writes the owner's rotation so this directional light illuminates
        /// the scene from <paramref name="direction"/> (the vector toward the
        /// sun): local +Z points at the sun, and the light shines along local -Z.
        /// </summary>
        private static void OrientToward(IWorldElement element, Vector3 direction)
        {
            if (direction.LengthSquared() < 1e-8f) return;
            Vector3 z = Vector3.Normalize(direction);
            Vector3 helper = MathF.Abs(z.Y) > 0.99f ? Vector3.UnitX : Vector3.UnitY;
            Vector3 x = Vector3.Normalize(Vector3.Cross(helper, z));
            Vector3 y = Vector3.Cross(z, x);

            // Row-vector convention: the rows are the images of local X/Y/Z.
            var basis = new Matrix4x4(
                x.X, x.Y, x.Z, 0f,
                y.X, y.Y, y.Z, 0f,
                z.X, z.Y, z.Z, 0f,
                0f, 0f, 0f, 1f);
            Quaternion rotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis));

            TRS local = element.LocalTransform;
            if (MathF.Abs(Quaternion.Dot(local.Rotation, rotation)) > 0.999999f)
                return;

            local.Rotation = rotation;
            element.LocalTransform = local;
        }

        public override void BuildInspector(IInspector inspector)
        {
            inspector.Section("Sun Light");
            inspector.String("Clock Element", () => ClockName, v => ClockName = v);
            inspector.String("Environment Element", () => EnvironmentName, v => EnvironmentName = v);
            inspector.Float("Max Energy", () => MaxEnergy, v => MaxEnergy = v);
            inspector.Section("Day Colour");
            inspector.Float("Day R", () => DayColorR, v => DayColorR = v);
            inspector.Float("Day G", () => DayColorG, v => DayColorG = v);
            inspector.Float("Day B", () => DayColorB, v => DayColorB = v);
            inspector.Section("Sunset Colour");
            inspector.Float("Sunset R", () => SunsetColorR, v => SunsetColorR = v);
            inspector.Float("Sunset G", () => SunsetColorG, v => SunsetColorG = v);
            inspector.Float("Sunset B", () => SunsetColorB, v => SunsetColorB = v);
            inspector.Section("Ambient");
            inspector.Float("Day Ambient Energy", () => DayAmbientEnergy, v => DayAmbientEnergy = v);
            inspector.Float("Night Ambient Energy", () => NightAmbientEnergy, v => NightAmbientEnergy = v);
            inspector.Float("Day Ambient R", () => DayAmbientR, v => DayAmbientR = v);
            inspector.Float("Day Ambient G", () => DayAmbientG, v => DayAmbientG = v);
            inspector.Float("Day Ambient B", () => DayAmbientB, v => DayAmbientB = v);
            inspector.Float("Night Ambient R", () => NightAmbientR, v => NightAmbientR = v);
            inspector.Float("Night Ambient G", () => NightAmbientG, v => NightAmbientG = v);
            inspector.Float("Night Ambient B", () => NightAmbientB, v => NightAmbientB = v);
        }

        public override IWorldElement BuildUI() => new Element();
    }
}
