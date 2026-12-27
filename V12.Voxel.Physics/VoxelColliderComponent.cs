using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.UI;
using V12.Voxel.Components;

namespace V12.Voxel.Physics;

/// <summary>
/// Gives the near terrain of a <see cref="VoxelPlanetComponent"/> static physics
/// bodies, so a character controller or a vehicle can stand on it.
///
/// Only level-0 chunks inside <see cref="CollisionRadius"/> of the viewpoint or
/// of a planet focus anchor get a body. That is the same neighbourhood LOD keeps
/// at full detail, so collision costs a few dozen static meshes instead of one
/// per chunk on the planet. Anchors are how a car keeps colliders under itself
/// when the camera is elsewhere. A brush remesh destroys and rebuilds exactly the
/// bodies it touched, because the backend has no in-place mesh-shape swap.
///
/// Attach it to the same element as the planet. It resolves the backend through
/// <c>GameRoot.PhysicsBackend</c>, so this package needs no reference to
/// <c>V12.Physics</c> or Bepu.
/// </summary>
[ComponentEntry("PHYSICS", "Voxel Collider", SortOrder = 2, Icon = "mountain")]
public sealed class VoxelColliderComponent : ComponentBase
{
    private const float RemoveHysteresis = 1.25f;

    private GameRoot? _root;
    private IWorldElement? _owner;
    private VoxelPlanetComponent? _planet;
    private IPhysicsBackend? _backend;

    private readonly Dictionary<VoxelChunkKey, IPhysicsBody> _bodies = new();
    private readonly HashSet<VoxelChunkKey> _tracked = new();
    private readonly List<VoxelChunkKey> _pending = new();
    private readonly List<VoxelChunkKey> _remove = new();
    private readonly HashSet<VoxelChunkKey> _queued = new();

    // Collision follows the main viewpoint plus the planet's focus anchors
    // (vehicles), so a car keeps a collidable patch under it even when the
    // camera is elsewhere.
    private readonly List<VoxelLodFocus> _anchorScratch = new();
    private readonly List<CollisionFocus> _focuses = new();

    private readonly record struct CollisionFocus(Vector3 Position, float Radius);

    private bool _warnedBackend;
    private bool _warnedScale;

    public VoxelColliderComponent()
    {
        // Collision bodies are per-peer local physics state: every peer must
        // build its own for the terrain it stands on, including clients where
        // the planet element is a host-owned replica (default Simulator scope
        // would never tick there, leaving clients with no ground at all).
        // This component writes no replicated state, so running everywhere
        // cannot fight a simulating user.
        SimulationScope = ComponentSimulationScope.Everywhere;
    }

    public override string Name => "Voxel Collider";
    public override string Description => "Static chunk colliders for a voxel planet";

    /// <summary>Planet-local radius of chunks kept collidable.</summary>
    public float CollisionRadius { get; set; } = 40f;

    /// <summary>Body builds allowed per component tick.</summary>
    public int BodiesPerTick { get; set; } = 3;

    /// <summary>Follow the planet's LOD viewpoint (normally the camera).</summary>
    public bool AutoFocus { get; set; } = true;

    /// <summary>Planet-local focus when <see cref="AutoFocus"/> is false.</summary>
    public Vector3 Focus { get; set; }

    /// <summary>Live static bodies. Diagnostics and gameplay queries.</summary>
    public int BodyCount => _bodies.Count;

    public int PendingBodyCount => _pending.Count;

    // ── Lifecycle ───────────────────────────────────────────────────────────

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _owner = worldElement;
        _root = GameRoot.Instance;
        ResolvePlanet();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        Unsubscribe();
        DestroyAll();
        _owner = null;
        _root = null;
        _planet = null;
        _backend = null;
        base.OnDetach(worldElement);
    }

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Voxel Collider");
        inspector.Float("Collision Radius", () => CollisionRadius, v => CollisionRadius = v);
        inspector.Int("Bodies Per Tick", () => BodiesPerTick, v => BodiesPerTick = v);
        inspector.Bool("Auto Focus", () => AutoFocus, v => AutoFocus = v);

        inspector.Separator();
        inspector.ReadOnly("Bodies", BodyCount);
        inspector.ReadOnly("Pending", PendingBodyCount);
        inspector.ReadOnly("Focus Points", _focuses.Count);
    }

    public override IWorldElement BuildUI() => new Element();

    // ── Tick ────────────────────────────────────────────────────────────────

    public override void Update(float deltaTime)
    {
        ResolvePlanet();
        if (_planet == null)
            return;

        if (_backend == null)
        {
            // A gamepak registers physics from Initialize, after the pak's
            // worlds are parsed. Only warn once the planet is actually running
            // and the backend is still missing.
            if (_planet.IsBuilt && !_warnedBackend)
            {
                _warnedBackend = true;
                GameRoot.Log?.Warning(
                    "[VoxelCollider] No physics backend registered; terrain will not collide.");
            }

            return;
        }

        BuildFocuses();
        QueueNearChunks();
        DestroyQueued();
        RebuildQueued();
        SyncPoses();
    }

    /// <summary>
    /// Builds the planet-local collision focuses for this tick: the main
    /// viewpoint plus every focus anchor. A focus's radius is the collider's
    /// <see cref="CollisionRadius"/> clamped to that point's level-0 ring, kept
    /// one chunk inside the ring so a body never sits on a skirt.
    /// </summary>
    private void BuildFocuses()
    {
        _focuses.Clear();
        if (_planet == null)
            return;

        float chunkSize = MathF.Max(0.001f, _planet.Terrain?.Settings.ChunkSize ?? _planet.ChunkCells * _planet.VoxelSize);

        if (!AutoFocus || _planet.HasViewpoint)
        {
            Vector3 main = AutoFocus ? _planet.Viewpoint : Focus;
            _focuses.Add(new CollisionFocus(main, RangeFor(_planet.DetailDistance, chunkSize)));
        }

        _anchorScratch.Clear();
        _planet.GetFocusAnchors(_anchorScratch);
        foreach (VoxelLodFocus anchor in _anchorScratch)
            _focuses.Add(new CollisionFocus(anchor.Position, RangeFor(anchor.DetailDistance, chunkSize)));
    }

    private float RangeFor(float detailDistance, float chunkSize)
    {
        // Keep at least the chunk containing the focus: a one-chunk detail ring
        // would otherwise clamp to zero and leave a car with no ground body.
        float radius = MathF.Max(chunkSize, detailDistance - chunkSize);
        return MathF.Min(CollisionRadius, radius);
    }

    private void ResolvePlanet()
    {
        if (_planet == null && _owner != null)
        {
            _planet = _owner.GetComponent<VoxelPlanetComponent>();
            if (_planet != null)
                Subscribe();
        }

        _backend ??= _root?.PhysicsBackend;
    }

    private void Subscribe()
    {
        if (_planet == null)
            return;

        _planet.ChunkLoaded += OnChunkLoaded;
        _planet.ChunkRebuilt += OnChunkRebuilt;
        _planet.ChunkUnloaded += OnChunkUnloaded;

        // The planet may already have streamed its first chunks before this
        // component resolved (both are created during WorldML parsing).
        foreach (VoxelChunkKey key in _planet.GetLoadedChunkKeys())
            Track(key);
    }

    private void Unsubscribe()
    {
        if (_planet == null)
            return;

        _planet.ChunkLoaded -= OnChunkLoaded;
        _planet.ChunkRebuilt -= OnChunkRebuilt;
        _planet.ChunkUnloaded -= OnChunkUnloaded;
    }

    private void OnChunkLoaded(VoxelChunkKey key, VoxelChunkMesh mesh)
    {
        Track(key);
    }

    private void OnChunkRebuilt(VoxelChunkKey key, VoxelChunkMesh mesh)
    {
        // A body holds the old triangle soup; there is no shape swap, so the
        // next tick has to replace it. Queue the key even when it has no body:
        // an edit can turn a previously empty chunk into collidable ground.
        if (_tracked.Contains(key))
            Queue(key);
    }

    private void OnChunkUnloaded(VoxelChunkKey key)
    {
        _tracked.Remove(key);
        _queued.Remove(key);
        DestroyBody(key);
    }

    private void Track(VoxelChunkKey key)
    {
        if (key.Level != 0)
            return;

        _tracked.Add(key);
    }

    // ── Body scheduling ─────────────────────────────────────────────────────

    private void QueueNearChunks()
    {
        if (_planet?.Terrain is not { } terrain || _focuses.Count == 0)
            return;

        foreach (VoxelChunkKey key in _tracked)
        {
            bool inRange = false;
            bool keepRange = false;

            foreach (CollisionFocus focus in _focuses)
            {
                float distance = DistanceToChunk(key, focus.Position, terrain);

                if (distance <= focus.Radius)
                    inRange = true;

                if (distance <= focus.Radius * RemoveHysteresis)
                    keepRange = true;

                if (inRange && keepRange)
                    break;
            }

            if (inRange && !_bodies.ContainsKey(key) &&
                _planet.TryGetChunk(key, out VoxelChunkMesh chunk) &&
                chunk.Data.TriangleCount > 0)
            {
                Queue(key);
            }
            else if (!keepRange && _bodies.ContainsKey(key))
            {
                _remove.Add(key);
            }
        }
    }

    private void Queue(VoxelChunkKey key)
    {
        if (_queued.Add(key))
            _pending.Add(key);
    }

    private void DestroyQueued()
    {
        foreach (VoxelChunkKey key in _remove)
            DestroyBody(key);

        _remove.Clear();
    }

    private void RebuildQueued()
    {
        if (_pending.Count == 0)
            return;

        int budget = Math.Max(1, BodiesPerTick);

        // Nearest first: the chunk under the player or a vehicle is the one that
        // has to exist before something lands. The list is small enough to sort.
        _pending.Sort((a, b) => FocusDistance(a).CompareTo(FocusDistance(b)));

        for (int i = 0; i < _pending.Count && budget > 0;)
        {
            VoxelChunkKey key = _pending[i];
            _pending.RemoveAt(i);
            _queued.Remove(key);

            if (!_tracked.Contains(key) || !_planet!.TryGetChunk(key, out _))
                continue;

            if (!InFocusRange(key))
                continue;

            DestroyBody(key);
            if (CreateBody(key))
                budget--;
        }
    }

    /// <summary>Distance from a chunk centre to the closest collision focus.</summary>
    private float FocusDistance(VoxelChunkKey key)
    {
        if (_planet?.Terrain is not { } terrain)
            return float.MaxValue;

        float best = float.MaxValue;
        foreach (CollisionFocus focus in _focuses)
        {
            float distance = DistanceToChunk(key, focus.Position, terrain);
            if (distance < best)
                best = distance;
        }

        return best;
    }

    /// <summary>True when any focus still wants a body for this chunk.</summary>
    private bool InFocusRange(VoxelChunkKey key)
    {
        if (_planet?.Terrain is not { } terrain)
            return false;

        foreach (CollisionFocus focus in _focuses)
        {
            if (DistanceToChunk(key, focus.Position, terrain) <= focus.Radius)
                return true;
        }

        return false;
    }

    private bool CreateBody(VoxelChunkKey key)
    {
        if (_planet == null || _backend == null || _planet.Terrain == null)
            return false;

        if (!_planet.TryGetChunk(key, out VoxelChunkMesh chunk))
            return false;

        // An empty chunk happens near the band edge where the surface misses
        // the box entirely. The backend would fall back to a 1 m box collider,
        // which would put invisible floor in the air.
        if (chunk.Data.TriangleCount == 0)
            return false;

        if (chunk.Owner is not { } element)
            return false;

        Matrix4x4 world = element.WorldTransform;
        if (!Matrix4x4.Decompose(world, out Vector3 scale, out Quaternion rotation, out Vector3 position))
            return false;

        if (MathF.Abs(scale.X - 1f) > 1e-3f ||
            MathF.Abs(scale.Y - 1f) > 1e-3f ||
            MathF.Abs(scale.Z - 1f) > 1e-3f)
        {
            if (!_warnedScale)
            {
                _warnedScale = true;
                GameRoot.Log?.Warning(
                    "[VoxelCollider] Planet is scaled; chunk collision needs unit scale. " +
                    "Collision is skipped for this planet.");
            }

            return false;
        }

        if (rotation == default)
            rotation = Quaternion.Identity;

        // Chunk colliders belong to whichever world owns the planet element, and
        // inherit that world's physics mask; a planet in an isolated world must
        // not collide with geometry in another world at the same coordinates.
        uint sessionMask = 0u;
        var root = GameRoot.Instance;
        if (root?.FindOwningWorld(element) is { } owningWorld)
            sessionMask = root.FindWorldSession(owningWorld)?.PhysicsMask ?? 0u;

        var desc = new PhysicsBodyDesc(
            position,
            rotation,
            MeshShape.Custom,
            Vector3.One,
            mass: 1f,
            type: PhysicsBodyType.Static)
        {
            Mesh = chunk,
            CanSleep = false,
            CollisionMask = sessionMask,
        };

        try
        {
            _bodies[key] = _backend.CreateBody(desc);
            return true;
        }
        catch (Exception exception)
        {
            GameRoot.Log?.Error("[VoxelCollider] Chunk body failed: {Message}", exception.Message);
            return false;
        }
    }

    private void SyncPoses()
    {
        if (_planet == null)
            return;

        foreach (var pair in _bodies)
        {
            if (!_planet.TryGetChunk(pair.Key, out VoxelChunkMesh chunk) ||
                chunk.Owner is not { } element)
            {
                continue;
            }

            if (!Matrix4x4.Decompose(element.WorldTransform,
                    out _, out Quaternion rotation, out Vector3 position))
            {
                continue;
            }

            pair.Value.Position = position;
            pair.Value.Rotation = rotation == default ? Quaternion.Identity : rotation;
        }
    }

    private void DestroyBody(VoxelChunkKey key)
    {
        if (!_bodies.Remove(key, out IPhysicsBody? body))
            return;

        try
        {
            _backend?.DestroyBody(body);
        }
        catch (Exception exception)
        {
            GameRoot.Log?.Warning("[VoxelCollider] Body destroy failed: {Message}", exception.Message);
        }
    }

    private void DestroyAll()
    {
        foreach (IPhysicsBody body in _bodies.Values)
        {
            try
            {
                _backend?.DestroyBody(body);
            }
            catch
            {
                // Teardown must not throw; the backend may already be gone.
            }
        }

        _bodies.Clear();
        _tracked.Clear();
        _pending.Clear();
        _remove.Clear();
        _queued.Clear();
        _focuses.Clear();
        _anchorScratch.Clear();
    }

    private static float DistanceToChunk(VoxelChunkKey key, Vector3 point, VoxelTerrain terrain)
    {
        float size = key.Size(terrain.Settings);
        Vector3 center = key.Origin(terrain.Settings) + new Vector3(size * 0.5f);
        return Vector3.Distance(center, point);
    }
}
