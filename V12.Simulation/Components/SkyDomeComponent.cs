using System;
using System.IO;
using System.Numerics;
using System.Threading;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Core.Rendering;
using V12.Core.UI;

namespace V12.Simulation.Components
{
    /// <summary>
    /// Draws the procedural sky (day gradient, sunset band, sun disc, stars and
    /// galaxy band) on a camera-following sphere, driven by the world's
    /// <see cref="WorldClockComponent"/>.
    ///
    /// <para>
    /// Reusable: the shader is embedded in V12.Simulation and registered as
    /// <c>shader://v12/sky</c> on first attach; attach this component to any
    /// element in a world that has a <see cref="WorldClockComponent"/>. The dome
    /// element it creates is runtime presentation only
    /// (LocalOnly + NonPersistent), so it never saves or replicates.
    /// </para>
    /// </summary>
    [ComponentEntry("RENDERING", "Sky Dome", SingleInstance = true, SortOrder = 3, Icon = "cloud-moon")]
    public sealed class SkyDomeComponent : ComponentBase
    {
        public const string DefaultShaderUri = "shader://v12/sky";
        private const string EmbeddedSkyShader = "V12.Simulation.Shaders.sky.glsl";

        private static int _shaderRegistered;

        private string _clockName = "WorldClock";
        private string _domeElementName = "SkyDome";
        private string _shaderUri = DefaultShaderUri;
        private float _radius = 900000f;
        private int _stacks = 64;
        private int _slices = 128;

        private float _horizonR = 0.55f;
        private float _horizonG = 0.72f;
        private float _horizonB = 0.92f;
        private float _dayExposure = 1.0f;
        private float _nightExposure = 0.85f;
        private float _sunDayR = 1.0f, _sunDayG = 0.97f, _sunDayB = 0.92f;
        private float _sunSetR = 1.0f, _sunSetG = 0.52f, _sunSetB = 0.26f;

        private IWorldElement? _owner;
        private GameRoot? _root;
        private World? _world;
        private Element? _dome;
        private SkyDomeMesh? _mesh;
        private MaterialComponent? _material;
        private WorldClockComponent? _clock;
        private bool _buildQueued;

        public override string Name => "Sky Dome";
        public override string Description => "Procedural animated sky (stars, galaxy, day/night) driven by the world clock";

        public override ComponentSimulationScope SimulationScope => ComponentSimulationScope.Everywhere;

        /// <summary>Root element name of the world clock. Empty finds the first clock in the world.</summary>
        public string ClockName
        {
            get => _clockName;
            set => _clockName = value ?? string.Empty;
        }

        /// <summary>Name given to the runtime dome element created in the world.</summary>
        public string DomeElementName
        {
            get => _domeElementName;
            set => _domeElementName = string.IsNullOrWhiteSpace(value) ? "SkyDome" : value;
        }

        /// <summary>Shader URI of the sky shader. Defaults to the V12 Simulation built-in.</summary>
        public string ShaderUri
        {
            get => _shaderUri;
            set => _shaderUri = string.IsNullOrWhiteSpace(value) ? DefaultShaderUri : value;
        }

        /// <summary>Dome radius in metres; keep it beyond scene objects and below the camera far clip.</summary>
        public float Radius
        {
            get => _radius;
            set => _radius = MathF.Max(100f, value);
        }

        public int Stacks { get => _stacks; set => _stacks = Math.Clamp(value, 8, 128); }
        public int Slices { get => _slices; set => _slices = Math.Clamp(value, 8, 256); }

        public float HorizonR { get => _horizonR; set => _horizonR = Math.Clamp(value, 0f, 1f); }
        public float HorizonG { get => _horizonG; set => _horizonG = Math.Clamp(value, 0f, 1f); }
        public float HorizonB { get => _horizonB; set => _horizonB = Math.Clamp(value, 0f, 1f); }

        public float DayExposure { get => _dayExposure; set => _dayExposure = MathF.Max(0f, value); }
        public float NightExposure { get => _nightExposure; set => _nightExposure = MathF.Max(0f, value); }

        public float SunDayR { get => _sunDayR; set => _sunDayR = Math.Clamp(value, 0f, 1f); }
        public float SunDayG { get => _sunDayG; set => _sunDayG = Math.Clamp(value, 0f, 1f); }
        public float SunDayB { get => _sunDayB; set => _sunDayB = Math.Clamp(value, 0f, 1f); }
        public float SunSetR { get => _sunSetR; set => _sunSetR = Math.Clamp(value, 0f, 1f); }
        public float SunSetG { get => _sunSetG; set => _sunSetG = Math.Clamp(value, 0f, 1f); }
        public float SunSetB { get => _sunSetB; set => _sunSetB = Math.Clamp(value, 0f, 1f); }

        public override void OnAttach(IWorldElement worldElement)
        {
            base.OnAttach(worldElement);
            EnsureShaderRegistered();
            _owner = worldElement;
            _root = GameRoot.Instance;
        }

        public override void OnDetach(IWorldElement worldElement)
        {
            var dome = _dome;
            _dome = null;
            _mesh = null;
            _material = null;
            _clock = null;
            _world = null;
            _owner = null;
            _buildQueued = false;

            if (dome != null)
            {
                dome.Active = false;
                var owning = GameRoot.Instance?.FindOwningWorld(worldElement);
                if (owning != null && owning.ContainsElement(dome))
                    owning.RemoveElement(dome);
            }

            base.OnDetach(worldElement);
        }

        public override void Update(float deltaTime)
        {
            if (_owner == null) return;
            _root ??= GameRoot.Instance;
            if (_root == null) return;

            var world = _root.FindOwningWorld(_owner);
            if (world == null || !world.TickingEnabled) return;

            if (!ReferenceEquals(world, _world))
            {
                _world = world;
                _clock = null;
                _dome = null;
                _mesh = null;
                _material = null;
            }

            if (_dome == null || !world.ContainsElement(_dome))
            {
                _dome = null;
                _material = null;
                _mesh = null;
                RequestBuild(world);
                return;
            }

            _clock ??= WorldClockComponent.Find(world, ClockName);
            if (_clock == null) return;

            var camera = SimulationWorldLookup.FindCurrentCamera(world);
            if (camera == null) return;

            Matrix4x4 cameraWorld = camera.WorldTransform;
            var cameraPosition = new Vector3(cameraWorld.M41, cameraWorld.M42, cameraWorld.M43);
            _dome.LocalTransform = new TRS(cameraPosition, Quaternion.Identity, Vector3.One);

            ApplyClock(_clock);
        }

        private void RequestBuild(World world)
        {
            if (_buildQueued) return;
            _buildQueued = true;
            world.EnqueueAfterUpdate(() => BuildDome(world));
        }

        private void BuildDome(World world)
        {
            _buildQueued = false;
            if (_owner == null || _world == null) return;
            if (!ReferenceEquals(_root?.FindOwningWorld(_owner), world)) return;
            if (!world.TickingEnabled) return;
            if (_dome != null && world.ContainsElement(_dome)) return;

            EnsureShaderRegistered();

            var dome = new Element(DomeElementName) { Uid = Guid.NewGuid() };
            dome.AddComponent(new LocalOnlyComponent());
            dome.AddComponent(new NonPersistentComponent());

            var mesh = new SkyDomeMesh { Radius = Radius, Stacks = Stacks, Slices = Slices };
            dome.AddComponent(mesh);
            dome.AddComponent(new MeshRendererComponent { Mesh = mesh });
            var material = new MaterialComponent
            {
                ShaderUri = ShaderUri,
                DoubleSided = true,
                Unlit = true,
            };
            dome.AddComponent(material);

            world.AddElement(dome);
            _dome = dome;
            _mesh = mesh;
            _material = material;
            _clock = null;

            GameRoot.Log?.Information(
                "[V12.Simulation] Sky dome built for world '{World}' ({Shader})", world.WorldName, ShaderUri);
        }

        private void ApplyClock(WorldClockComponent clock)
        {
            if (_material == null) return;

            SolarSample now = clock.Sample();
            Vector3 sun = now.SunDirection;

            float azimuth = MathF.Atan2(sun.X, -sun.Z);
            float elevation = MathF.Asin(Math.Clamp(sun.Y, -1f, 1f));

            float warmth = 1f - SimulationWorldLookup.SmoothStep(0.02f, 0.38f, sun.Y);
            float sunR = SimulationWorldLookup.Lerp(SunDayR, SunSetR, warmth);
            float sunG = SimulationWorldLookup.Lerp(SunDayG, SunSetG, warmth);
            float sunB = SimulationWorldLookup.Lerp(SunDayB, SunSetB, warmth);

            float starVisibility = 1f - now.Daylight;
            float exposure = SimulationWorldLookup.Lerp(NightExposure, DayExposure, now.Daylight);
            float latitudeRadians = clock.LatitudeDegrees * (MathF.PI / 180f);

            MaterialComponent m = _material;
            m.R = HorizonR;
            m.G = HorizonG;
            m.B = HorizonB;
            m.A = 1f;
            m.EmissionR = sunR;
            m.EmissionG = sunG;
            m.EmissionB = sunB;
            m.EmissionEnergy = exposure;
            m.Roughness = now.Twilight;
            m.Metallic = starVisibility;
            m.Uv1OffsetX = azimuth;
            m.Uv1OffsetY = elevation;
            m.Uv1ScaleX = now.StarAngleRadians;
            m.Uv1ScaleY = latitudeRadians;
        }

        /// <summary>Registers the embedded V12 Simulation sky shader as <c>shader://v12/sky</c>.</summary>
        public static void EnsureShaderRegistered()
        {
            if (Interlocked.CompareExchange(ref _shaderRegistered, 1, 0) != 0)
                return;

            try
            {
                using Stream? stream = typeof(SkyDomeComponent).Assembly.GetManifestResourceStream(EmbeddedSkyShader);
                if (stream == null)
                {
                    GameRoot.Log?.Warning("[V12.Simulation] Embedded sky shader '{Name}' is missing.", EmbeddedSkyShader);
                    return;
                }

                using var reader = new StreamReader(stream);
                string source = reader.ReadToEnd();
                const string manifest =
                    "{\"name\":\"v12/sky\",\"glsl\":\"sky.glsl\",\"framing\":{\"blend\":\"Opaque\",\"cull\":\"None\",\"depthTest\":true,\"depthWrite\":false,\"lit\":false}}";
                ShaderAssetRegistry.Instance.RegisterJson(DefaultShaderUri, manifest, source);
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _shaderRegistered, 0);
                GameRoot.Log?.Warning(ex, "[V12.Simulation] Could not register the sky shader.");
            }
        }

        public override void BuildInspector(IInspector inspector)
        {
            inspector.Section("Sky Dome");
            inspector.String("Clock Element", () => ClockName, v => ClockName = v);
            inspector.String("Shader URI", () => ShaderUri, v => ShaderUri = v);
            inspector.Float("Radius (m)", () => Radius, v => Radius = v);
            inspector.Int("Stacks", () => Stacks, v => Stacks = v);
            inspector.Int("Slices", () => Slices, v => Slices = v);
            inspector.Section("Colour");
            inspector.Float("Horizon R", () => HorizonR, v => HorizonR = v);
            inspector.Float("Horizon G", () => HorizonG, v => HorizonG = v);
            inspector.Float("Horizon B", () => HorizonB, v => HorizonB = v);
            inspector.Float("Day Exposure", () => DayExposure, v => DayExposure = v);
            inspector.Float("Night Exposure", () => NightExposure, v => NightExposure = v);
            inspector.Float("Sun Day R", () => SunDayR, v => SunDayR = v);
            inspector.Float("Sun Day G", () => SunDayG, v => SunDayG = v);
            inspector.Float("Sun Day B", () => SunDayB, v => SunDayB = v);
            inspector.Float("Sun Set R", () => SunSetR, v => SunSetR = v);
            inspector.Float("Sun Set G", () => SunSetG, v => SunSetG = v);
            inspector.Float("Sun Set B", () => SunSetB, v => SunSetB = v);
        }

        public override IWorldElement BuildUI() => new Element();
    }
}
