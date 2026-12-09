using System.Collections.Generic;
using System.Numerics;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Atmosphere
{
    /// <summary>
    /// Anything that can contribute a sample at a world point: a water volume, a
    /// gas pocket, a sealed cabin. Regions are layered over the planet profile
    /// and blended by weight, so crossing a boundary is smooth.
    /// </summary>
    public interface IEnvironmentRegion
    {
        /// <summary>Higher priority wins when several regions overlap.</summary>
        int Priority { get; }

        /// <summary>False disables the region without removing the component.</summary>
        bool IsActive { get; }

        /// <summary>
        /// Sample this region at <paramref name="worldPoint"/>. Returns false when
        /// the point is outside. <paramref name="weight"/> is 0..1 for edge
        /// blending; 1 means fully inside.
        /// </summary>
        bool TrySample(Vector3 worldPoint, out EnvironmentSample sample, out float weight);
    }

    /// <summary>
    /// The single environment query for a world. It composes, in order:
    /// sealed compartments, explicit volumes (water, gas pockets), the nearest
    /// planet atmosphere profile, and finally sea-level air.
    ///
    /// Everything else in a game asks this service and stays a module:
    /// health, suits, diving, flight, sound and weather do not talk to each other.
    /// </summary>
    public sealed class EnvironmentService : IGameService
    {
        private const float RescanInterval = 0.25f;

        private readonly GameRoot _root;
        private readonly List<EnvironmentProfileComponent> _profiles = new();
        private readonly List<IEnvironmentRegion> _regions = new();
        private readonly HashSet<World> _observedWorlds = new();
        private float _rescanTimer;
        private bool _rescanPending;
        private bool _cacheBuilt;

        public int RegionCount => _regions.Count;
        public int ProfileCount => _profiles.Count;

        public EnvironmentService(GameRoot root)
        {
            _root = root;
        }

        /// <summary>Gets the service, creating it on first use. Safe to call from components.</summary>
        public static EnvironmentService Ensure(GameRoot? root = null)
        {
            root ??= GameRoot.Instance;
            if (root == null)
                throw new System.InvalidOperationException("No active GameRoot for the environment service.");

            if (root.Registry.Get<EnvironmentService>() is { } existing)
                return existing;

            var service = new EnvironmentService(root);
            root.Registry.Register(EnvironmentRegistry.ServiceName, service);
            return service;
        }

        public void Initialize(GameRoot gameRoot) => RebuildCache();

        public void Update(GameRoot gameRoot) { }

        public void Update(float deltaTime)
        {
            _rescanTimer -= deltaTime;
            if (_rescanPending || _rescanTimer <= 0f)
            {
                RebuildCache();
                _rescanPending = false;
                _rescanTimer = RescanInterval;
            }
        }

        /// <summary>
        /// The environment at a world point. Never returns null: with no profiles
        /// and no regions it is sea-level air, which is the documented fallback.
        /// </summary>
        public EnvironmentSample Sample(Vector3 worldPoint)
        {
            if (!_cacheBuilt)
                RebuildCache();

            var outside = SampleOutside(worldPoint);

            IEnvironmentRegion? best = null;
            float bestWeight = 0f;
            EnvironmentSample bestSample = default;

            foreach (var region in _regions)
            {
                if (!region.IsActive) continue;
                if (!region.TrySample(worldPoint, out var sample, out float weight)) continue;
                if (weight <= 0f) continue;

                if (best == null || region.Priority > best.Priority)
                {
                    best = region;
                    bestWeight = weight;
                    bestSample = sample;
                }
                else if (region.Priority == best.Priority && weight > bestWeight)
                {
                    best = region;
                    bestWeight = weight;
                    bestSample = sample;
                }
            }

            if (best == null)
                return outside;

            return EnvironmentSample.Lerp(outside, bestSample, bestWeight);
        }

        /// <summary>
        /// The sample with regions ignored: planet atmosphere or the default. Useful
        /// for a sealed compartment equalising toward the outside, or for weather.
        /// </summary>
        public EnvironmentSample SampleOutside(Vector3 worldPoint)
        {
            if (!_cacheBuilt)
                RebuildCache();

            EnvironmentProfileComponent? nearest = null;
            float bestDistance = float.MaxValue;

            foreach (var profile in _profiles)
            {
                if (profile.Owner == null || !profile.Enabled) continue;
                float d = Vector3.Distance(profile.WorldPosition, worldPoint);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    nearest = profile;
                }
            }

            if (nearest == null)
                return EnvironmentSample.DefaultAir;

            float altitude = bestDistance - nearest.Radius;
            return nearest.ToProfile().SampleAtAltitude(altitude);
        }

        private void RebuildCache()
        {
            _cacheBuilt = true;
            _profiles.Clear();
            _regions.Clear();

            foreach (var world in _root.WorldManager.ActiveWorlds)
            {
                // No TickingEnabled filter: the environment is a query, not a
                // simulation. A paused or preview world still has an atmosphere,
                // and gameplay that samples it should not depend on the tick.
                Observe(world);
                foreach (var root in world.Root)
                    Collect(root);
            }
        }

        private void Observe(World world)
        {
            if (!_observedWorlds.Add(world)) return;
            world.ElementAdded += OnWorldStructureChanged;
            world.ElementRemoved += OnWorldStructureChanged;
        }

        private void OnWorldStructureChanged(IWorldElement _) => _rescanPending = true;

        private void Collect(IWorldElement element)
        {
            if (element.GetComponent<EnvironmentProfileComponent>() is { } profile)
                _profiles.Add(profile);

            foreach (var component in element.Components)
            {
                if (component is IEnvironmentRegion region)
                    _regions.Add(region);
            }

            foreach (var child in element.Children)
                Collect(child);
        }
    }

    /// <summary>Registers the environment service with a V12 game root.</summary>
    public static class EnvironmentRegistry
    {
        public const string ServiceName = "EnvironmentService";

        /// <summary>
        /// Registers the service if it is not there yet. Components also call this
        /// lazily, so a game only needs to add a component to get the service.
        /// </summary>
        public static void RegisterAll(GameRoot gameRoot)
        {
            if (gameRoot.Registry.Get<EnvironmentService>() != null)
                return;

            gameRoot.Registry.Register(ServiceName, new EnvironmentService(gameRoot));
        }
    }
}
