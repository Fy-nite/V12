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
    /// The single environment query for a world. It composes the containing
    /// regions as a priority stack: a sealed compartment or volume with a full
    /// edge weight replaces the layer below it, and a partial edge weight blends
    /// into that lower layer instead of always blending into the bare planet.
    /// Beneath the regions is the nearest planet atmosphere profile, then
    /// sea-level air.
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

        public void Initialize(GameRoot gameRoot)
        {
            // Worlds usually load after GameRoot.Initialize (gamepaks are loaded
            // afterwards), so building here would cache an empty world set. The
            // first Sample or Update builds the real cache.
            _cacheBuilt = false;
            _rescanPending = true;
        }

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
        /// Regions compose by priority; a region's edge weight blends into the
        /// next lower layer (another region when one contains the point).
        /// </summary>
        public EnvironmentSample Sample(Vector3 worldPoint)
            => SampleCore(worldPoint, excluded: null);

        /// <summary>
        /// The sample at a world point with one region ignored. Use this for a
        /// compartment equalising with whatever surrounds it: unlike
        /// <see cref="SampleOutside"/>, volumes and other compartments still
        /// count, so a submarine equalises with the water it sits in and a room
        /// inside a room equalises with the outer room.
        /// </summary>
        public EnvironmentSample SampleExcept(Vector3 worldPoint, IEnvironmentRegion? excluded)
            => SampleCore(worldPoint, excluded);

        private EnvironmentSample SampleCore(Vector3 worldPoint, IEnvironmentRegion? excluded)
        {
            EnsureCache();
            var outside = SampleOutside(worldPoint);
            return Compose(worldPoint, maxExclusivePriority: null, excluded, outside);
        }

        /// <summary>
        /// Compose one layer of the region stack. The highest-priority containing
        /// region wins, then blends with the next lower layer using its own edge
        /// weight. Recursing down means a pool inside a room blends into the room
        /// at its edge, not into the planet atmosphere.
        /// </summary>
        private EnvironmentSample Compose(
            Vector3 worldPoint,
            int? maxExclusivePriority,
            IEnvironmentRegion? excluded,
            EnvironmentSample outside)
        {
            IEnvironmentRegion? best = null;
            float bestWeight = 0f;
            EnvironmentSample bestSample = default;

            foreach (var region in _regions)
            {
                if (ReferenceEquals(region, excluded)) continue;
                if (!region.IsActive) continue;
                if (maxExclusivePriority is int max && region.Priority >= max) continue;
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

            // Fully inside: nothing below can influence the result.
            if (bestWeight >= 1f)
                return bestSample;

            var lower = Compose(worldPoint, best.Priority, excluded, outside);
            return EnvironmentSample.Lerp(lower, bestSample, bestWeight);
        }

        /// <summary>
        /// The sample with every region ignored: planet atmosphere or the default.
        /// Useful for weather that should ignore a cabin, or when a caller really
        /// wants the bare planet layer. For a compartment equalising with what is
        /// around it, use <see cref="SampleExcept"/> instead so water and other
        /// regions still count.
        /// </summary>
        public EnvironmentSample SampleOutside(Vector3 worldPoint)
        {
            EnsureCache();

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

        private void EnsureCache()
        {
            // _rescanPending catches element add/remove in a world we already
            // observe. The world set can also change without an element event:
            // a probe attached while a world is still being parsed can build the
            // cache before the world is opened. Compare the loaded set as well
            // so the next sample sees the newly opened world.
            if (_cacheBuilt && !_rescanPending && LoadedWorldSetMatches())
                return;

            RebuildCache();
            _rescanPending = false;
        }

        private bool LoadedWorldSetMatches()
        {
            int count = 0;
            foreach (var world in _root.WorldManager.LoadedWorlds)
            {
                count++;
                if (!_observedWorlds.Contains(world))
                    return false;
            }

            return count == _observedWorlds.Count;
        }

        private void RebuildCache()
        {
            _cacheBuilt = true;
            _profiles.Clear();
            _regions.Clear();

            // Loaded, not Active (simulated): a client's game world is a remote
            // replica with Simulated = false, and a paused/preview world is not
            // simulated either. Both still have an atmosphere and both must be
            // queryable. This is what lets a client sample the world it renders.
            var loaded = new HashSet<World>(_root.WorldManager.LoadedWorlds);

            // Stop listening to worlds that have been closed or unloaded. The
            // set is small, but an editor session cycles many worlds and the
            // handlers would otherwise keep every old world alive.
            var stale = new List<World>();
            foreach (var world in _observedWorlds)
            {
                if (!loaded.Contains(world))
                    stale.Add(world);
            }

            foreach (var world in stale)
            {
                world.ElementAdded -= OnWorldStructureChanged;
                world.ElementRemoved -= OnWorldStructureChanged;
                _observedWorlds.Remove(world);
            }

            foreach (var world in loaded)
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
