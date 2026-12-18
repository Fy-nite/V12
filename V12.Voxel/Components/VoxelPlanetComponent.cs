using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Core.UI;
using MongoDB.Bson.Serialization.Attributes;
namespace V12.Voxel.Components;

/// <summary>
/// A deformable voxel planet. Attach it to an element; the component streams a
/// sparse, distance-lodded set of chunk elements around a viewpoint, meshes each
/// one, and exposes raycast plus brush operations in world space.
///
/// Everything is planet-local under the owning element, so the planet can be
/// moved or rotated as one object and the voxel data never needs to know. Brush
/// edits are stored as voxel overrides, and only the chunks a brush touched are
/// remeshed.
///
/// The working set is driven by <see cref="VoxelLodSelection"/>: the finest ring
/// keeps one voxel per metre around the view and each ring outward doubles the
/// sample spacing, so planet radius no longer decides memory or draw calls.
/// The coarsest ring always covers the whole planet so the silhouette stays
/// whole from orbit.
///
/// Rendering is merged into sectors by default. Chunks stay as inactive data
/// holders (the collision adapter reads their meshes) while one
/// <see cref="VoxelSectorMesh"/> per group of chunks carries the draw item. The
/// sector mesh and the chunk meshes are built on the thread pool; the game
/// thread only snapshots inputs and installs finished arrays.
///
/// The component is deliberately not persistent yet: terrain is rebuilt from
/// its settings on load and edits live for the session. Replication should send
/// brush operations, not vertices, which is a game-level decision rather than a
/// property of the field.
/// </summary>
[ComponentEntry("VOXEL", "Voxel Planet", SortOrder = 10, Icon = "globe")]
public sealed class VoxelPlanetComponent : ComponentBase
{
    private static readonly string? DebugSelectionValue =
        Environment.GetEnvironmentVariable("V12_VOXEL_DEBUG");

    private static bool DebugSelection => DebugSelectionValue is "1" or "2";

    /// <summary><c>V12_VOXEL_DEBUG=2</c> logs every selection pass instead of every ~2 s.</summary>
    private static bool DebugSelectionVerbose => DebugSelectionValue == "2";

    private float _debugSelectionTimer;

    private const double RemeshBudgetMilliseconds = 4.0;
    private const double StreamBudgetMilliseconds = 3.0;
    private const int MaxAncestorWalk = 24;

    private GameRoot? _root;
    private VoxelTerrain? _terrain;
    private bool _built;
    private bool _buildFailed;

    private readonly Dictionary<VoxelChunkKey, IWorldElement> _elements = new();
    private readonly Dictionary<VoxelChunkKey, VoxelChunkMesh> _meshes = new();
    private readonly HashSet<VoxelChunkKey> _selected = new();
    private readonly HashSet<VoxelChunkKey> _previousSelection = new();
    private readonly HashSet<VoxelChunkKey> _dirty = new();
    private readonly PriorityQueue<VoxelChunkKey, float> _dirtyQueue = new();
    private readonly List<VoxelChunkKey> _selection = new();
    private readonly PriorityQueue<VoxelChunkKey, float> _createQueue = new();
    private readonly List<VoxelChunkKey> _destroyQueue = new();
    private readonly HashSet<VoxelChunkKey> _createQueued = new();
    private readonly HashSet<VoxelChunkKey> _destroyQueued = new();

    // Asynchronous meshing.
    private VoxelAsyncMesher? _mesher;
    private readonly HashSet<VoxelChunkKey> _chunkInFlight = new();
    private readonly HashSet<VoxelChunkKey> _deferredRemesh = new();
    private readonly Dictionary<VoxelChunkKey, int> _chunkVersion = new();
    private readonly List<VoxelAsyncMesher.Result> _completed = new();

    // Sector merging: one draw item per group of chunks at the same LOD level.
    private readonly Dictionary<VoxelSectorKey, VoxelSectorMesh> _sectors = new();
    private readonly Dictionary<VoxelSectorKey, IWorldElement> _sectorElements = new();
    private readonly Dictionary<VoxelSectorKey, HashSet<VoxelChunkKey>> _sectorChunks = new();
    private readonly HashSet<VoxelSectorKey> _dirtySectors = new();
    private readonly HashSet<VoxelSectorKey> _sectorInFlight = new();
    private readonly List<(VoxelMeshData Data, Vector3 Offset)> _sectorParts = new();

    private Vector3 _viewpoint;
    private bool _hasViewpoint;
    private IWorldElement? _viewCamera;
    private IWorldElement? _viewAnchor;
    private float _cameraRescan;
    private float _selectionTimer;
    private float _anchorScanTimer;
    private readonly List<FocusAnchor> _anchors = new();
    private readonly List<VoxelLodFocus> _focusScratch = new();

    private readonly record struct FocusAnchor(IWorldElement Element, ILodFocusAnchor Anchor);

    private Vector3 _lastBrushLocal;
    private int _remeshBatches;
    private int _sectorBatches;
    private double _lastRemeshMilliseconds;
    private double _lastStreamMilliseconds;
    private double _lastSectorMilliseconds;

    /// <summary>Nominal surface radius in planet-local metres.</summary>
    public float Radius { get; set; } = 28f;

    /// <summary>Voxel sample spacing in metres at LOD level 0.</summary>
    public float VoxelSize { get; set; } = 1f;

    /// <summary>Cells per chunk edge. Chunk world size is VoxelSize * ChunkCells.</summary>
    public int ChunkCells { get; set; } = 8;

    /// <summary>Deterministic base-terrain seed.</summary>
    public int Seed { get; set; } = 1207;

    /// <summary>Peak radial displacement of the base surface, in metres.</summary>
    public float NoiseAmplitude { get; set; } = 2.9f;

    /// <summary>Base noise frequency in cycles per metre.</summary>
    public float NoiseFrequency { get; set; } = 0.075f;

    /// <summary>Value-noise octaves used for the base surface (1..5).</summary>
    public int NoiseOctaves { get; set; } = 2;

    /// <summary>
    /// Baked surface maps, as an asset path to the six <c>face*.r32</c> files.
    /// Either a pattern containing <c>{0}</c>
    /// (<c>v12://Assets/planet_faces/face{0}.r32</c>) or the folder that holds
    /// <c>face0.r32</c> .. <c>face5.r32</c>. Empty keeps the procedural noise.
    ///
    /// When this loads, the maps define the planet: the noise settings are
    /// ignored and <see cref="Radius"/> adopts the maps' mean radius. Edits,
    /// brushes, LOD and collision all keep working; only the base height source
    /// changes.
    /// </summary>
    public string SurfaceMapPath { get; set; } = "";

    /// <summary>
    /// Planet-local metres per map unit. A map baked in Blender units needs the
    /// target radius here (60 gives a 60 m world planet); a map already baked in
    /// metres uses 1. The loaded range is logged at build time. Ignored when
    /// <see cref="SurfaceMatchRadius"/> is set.
    /// </summary>
    public float SurfaceScale { get; set; } = 1f;

    /// <summary>
    /// Scale the maps so their mean radius equals <see cref="Radius"/>, instead of
    /// using <see cref="SurfaceScale"/>. This is the normal case for a baked map:
    /// the bake is in Blender units and nobody wants to work out the ratio by
    /// hand. Leave it off when the maps are already in metres and the scale means
    /// something.
    /// </summary>
    public bool SurfaceMatchRadius { get; set; }

    /// <summary>The loaded baked surface, or null while the planet is procedural.</summary>
    /// <remarks>Runtime state rebuilt from <see cref="SurfaceMapPath"/> on every
    /// peer. Never serialized: without this, replication BSON-writes the baked
    /// <see cref="PlanetSdf"/> (all six face maps) under an interface
    /// discriminator no client can resolve, the component fails to deserialize
    /// there, and the planet never appears on clients.</remarks>
    [BsonIgnore]
    public IPlanetSurface? Surface { get; private set; }

    /// <summary>Metres of crust included in the surface band.</summary>
    public float CrustThickness { get; set; } = 4f;

    /// <summary>Radius kept at the finest voxel size, in metres.</summary>
    public float DetailDistance { get; set; } = 96f;

    /// <summary>How far terrain streams around the viewpoint, in metres.</summary>
    public float ViewDistance { get; set; } = 4000f;

    /// <summary>Extra distance before an LOD ring flips, as a multiplier.</summary>
    public float LodHysteresis { get; set; } = 1.25f;

    /// <summary>Hard cap on simultaneously loaded chunks.</summary>
    public int MaxLoadedChunks { get; set; } = 6000;

    /// <summary>Chunk creates per fixed tick. Each create samples one chunk.</summary>
    public int ChunksPerTick { get; set; } = 8;

    /// <summary>Seconds between LOD selection passes.</summary>
    public float SelectionInterval { get; set; } = 0.15f;

    /// <summary>
    /// True (default) follows the world's current camera. Turn it off for a
    /// headless server or a scripted scene and drive <see cref="Focus"/> or
    /// <see cref="SetViewpoint"/> instead.
    /// </summary>
    public bool AutoViewpoint { get; set; } = true;

    /// <summary>Planet-local viewpoint used when <see cref="AutoViewpoint"/> is off.</summary>
    public Vector3 Focus { get; set; }

    /// <summary>
    /// Keep full detail around every <see cref="ILodFocusAnchor"/> in the same
    /// world, not just the main viewpoint. Vehicles implement the anchor, so a
    /// car keeps level-0 chunks under it even when the camera is elsewhere.
    /// </summary>
    public bool AutoFocusAnchors { get; set; } = true;

    /// <summary>
    /// Level-0 radius around an anchor that does not set its own
    /// (<see cref="ILodFocusAnchor.LodFocusRadius"/>), in metres. Zero means two
    /// chunk sizes, which is a tight, collidable ring around the element.
    /// </summary>
    public float AnchorDetailDistance { get; set; }

    /// <summary>Upper bound on focus anchors followed at once. Nearest to the viewpoint wins.</summary>
    public int MaxFocusAnchors { get; set; } = 8;

    /// <summary>Seconds between rescans for focus anchors in the world.</summary>
    public float AnchorScanInterval { get; set; } = 0.25f;

    /// <summary>
    /// Scans for focus anchors on the next fixed step. Call it after spawning a
    /// vehicle (or any anchored element) far from the viewer instead of waiting
    /// for the scan interval.
    /// </summary>
    public void RefreshFocusAnchors() => _anchorScanTimer = 0f;

    /// <summary>Live focus anchors being followed. Diagnostics only.</summary>
    public int FocusAnchorCount => _anchors.Count;

    /// <summary>Hang skirts from chunk borders that meet a coarser LOD.</summary>
    public bool Skirts { get; set; } = true;

    /// <summary>
    /// Merge chunks into one mesh per sector before rendering. This is the
    /// draw-call fix: chunks are unique meshes, so instancing cannot help, but a
    /// merged sector is one draw item. Turn it off to render per chunk.
    /// </summary>
    public bool SectorMerging { get; set; } = true;

    /// <summary>Chunks per sector edge. 4 means up to 64 chunks per draw item.</summary>
    public int SectorChunks { get; set; } = 4;

    /// <summary>Sector merges dispatched per fixed tick.</summary>
    public int SectorsPerTick { get; set; } = 4;

    /// <summary>Build chunk and sector meshes on the thread pool.</summary>
    public bool ThreadedMeshing { get; set; } = true;

    /// <summary>Worker threads. 0 picks one per logical core, minus one.</summary>
    public int MesherThreads { get; set; }

    /// <summary>Live planet data. Null until the first fixed step after attach.</summary>
    /// <remarks>Runtime state rebuilt from this component's settings on every
    /// peer; not serialized (see <see cref="Surface"/>).</remarks>
    [BsonIgnore]
    public VoxelTerrain? Terrain => _terrain;

    public bool IsBuilt => _built;
    public int ChunkCount => _meshes.Count;

    /// <summary>Chunks the current selection wants loaded.</summary>
    public int SelectedChunkCount => _selected.Count;

    /// <summary>Merged draw items.</summary>
    public int SectorCount => _sectors.Count;

    /// <summary>Chunks waiting to stream in or out.</summary>
    public int PendingChunkCount => _createQueue.Count + _destroyQueue.Count;

    /// <summary>Chunk mesh jobs still running or queued on the pool.</summary>
    public int ChunksInFlight => _chunkInFlight.Count;

    /// <summary>Planet-local point LOD and collision follow.</summary>
    public Vector3 Viewpoint => _viewpoint;

    public bool HasViewpoint => _hasViewpoint;

    /// <summary>Looks up a loaded chunk mesh.</summary>
    public bool TryGetChunk(VoxelChunkKey key, out VoxelChunkMesh mesh)
    {
        if (_meshes.TryGetValue(key, out VoxelChunkMesh? found))
        {
            mesh = found;
            return true;
        }

        mesh = null!;
        return false;
    }

    /// <summary>
    /// Snapshot of the loaded chunk keys. Adapters that attach after the planet
    /// has started use this instead of holding the live dictionary.
    /// </summary>
    public VoxelChunkKey[] GetLoadedChunkKeys()
    {
        var keys = new VoxelChunkKey[_meshes.Count];
        _meshes.Keys.CopyTo(keys, 0);
        return keys;
    }

    public int EditedVoxelCount => _terrain?.EditedVoxelCount ?? 0;

    /// <summary>Chunks waiting for their budgeted remesh.</summary>
    public int PendingRemeshCount => _dirty.Count;

    /// <summary>Wall time of the most recent remesh batch. Diagnostics only.</summary>
    public double LastRemeshMilliseconds => _lastRemeshMilliseconds;

    /// <summary>Wall time of the most recent streaming batch. Diagnostics only.</summary>
    public double LastStreamMilliseconds => _lastStreamMilliseconds;

    /// <summary>Wall time of the most recent sector merge batch. Diagnostics only.</summary>
    public double LastSectorMilliseconds => _lastSectorMilliseconds;

    /// <summary>Raised after a brush changed the field. Chunks are already dirty.</summary>
    public event Action<VoxelBrushResult>? BrushApplied;

    /// <summary>Raised after a chunk element exists and its mesh is built.</summary>
    public event Action<VoxelChunkKey, VoxelChunkMesh>? ChunkLoaded;

    /// <summary>Raised after a chunk remeshes in place.</summary>
    public event Action<VoxelChunkKey, VoxelChunkMesh>? ChunkRebuilt;

    /// <summary>Raised after a chunk element left the world.</summary>
    public event Action<VoxelChunkKey>? ChunkUnloaded;

    public override string Description => "Deformable signed-distance voxel planet";

    // ── Lifecycle ───────────────────────────────────────────────────────────

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);

        _root = GameRoot.Instance;
        if (_root != null)
            _root.OnFixedUpdate += Pump;
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_root != null)
            _root.OnFixedUpdate -= Pump;

        // Tell listeners (collision adapters) that every chunk is going away
        // before the dictionaries are dropped.
        if (_built && _meshes.Count > 0)
        {
            foreach (VoxelChunkKey key in _meshes.Keys)
                ChunkUnloaded?.Invoke(key);
        }

        _root = null;
        _elements.Clear();
        _meshes.Clear();
        _selected.Clear();
        _previousSelection.Clear();
        _dirty.Clear();
        _dirtyQueue.Clear();
        _createQueue.Clear();
        _destroyQueue.Clear();
        _createQueued.Clear();
        _destroyQueued.Clear();
        _chunkInFlight.Clear();
        _deferredRemesh.Clear();
        _chunkVersion.Clear();
        _completed.Clear();
        _mesher = null;
        _anchors.Clear();
        _focusScratch.Clear();

        _sectors.Clear();
        _sectorElements.Clear();
        _sectorChunks.Clear();
        _dirtySectors.Clear();
        _sectorInFlight.Clear();
        _sectorParts.Clear();

        _terrain = null;
        _viewCamera = null;
        _built = false;
        _hasViewpoint = false;
        base.OnDetach(worldElement);
    }

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Voxel Planet");
        inspector.Float("Radius", () => Radius, v => Radius = v);
        inspector.Float("Voxel Size", () => VoxelSize, v => VoxelSize = v);
        inspector.Int("Chunk Cells", () => ChunkCells, v => ChunkCells = v);
        inspector.Int("Seed", () => Seed, v => Seed = v);
        inspector.Float("Noise Amplitude", () => NoiseAmplitude, v => NoiseAmplitude = v);
        inspector.Float("Noise Frequency", () => NoiseFrequency, v => NoiseFrequency = v);
        inspector.Int("Noise Octaves", () => NoiseOctaves, v => NoiseOctaves = v);
        inspector.Float("Crust Thickness", () => CrustThickness, v => CrustThickness = v);

        inspector.Separator();
        inspector.Section("Surface");
        inspector.String("Baked Maps", () => SurfaceMapPath, v => SurfaceMapPath = v);
        inspector.Float("Map Scale", () => SurfaceScale, v => SurfaceScale = v);
        inspector.Bool("Match Radius", () => SurfaceMatchRadius, v => SurfaceMatchRadius = v);
        if (Surface is { } surface)
        {
            inspector.ReadOnly("Radius Range", $"{surface.MinRadius:F1} - {surface.MaxRadius:F1} m");
            inspector.ReadOnly("Mean Radius", surface.MeanRadius);
        }
        else
        {
            inspector.ReadOnly("Radius Range", "procedural noise");
        }

        inspector.Separator();
        inspector.Section("LOD and Streaming");
        inspector.Float("Detail Distance", () => DetailDistance, v => DetailDistance = v);
        inspector.Float("View Distance", () => ViewDistance, v => ViewDistance = v);
        inspector.Float("LOD Hysteresis", () => LodHysteresis, v => LodHysteresis = v);
        inspector.Int("Max Loaded Chunks", () => MaxLoadedChunks, v => MaxLoadedChunks = v);
        inspector.Int("Chunks Per Tick", () => ChunksPerTick, v => ChunksPerTick = v);
        inspector.Bool("Auto Viewpoint", () => AutoViewpoint, v => AutoViewpoint = v);
        inspector.Bool("Auto Focus Anchors", () => AutoFocusAnchors, v => AutoFocusAnchors = v);
        inspector.Float("Anchor Detail Distance", () => AnchorDetailDistance, v => AnchorDetailDistance = v);
        inspector.Int("Max Focus Anchors", () => MaxFocusAnchors, v => MaxFocusAnchors = v);
        inspector.Float("Anchor Scan Interval", () => AnchorScanInterval, v => AnchorScanInterval = v);

        inspector.Separator();
        inspector.Section("Rendering");
        inspector.Bool("Sector Merging", () => SectorMerging, v => SectorMerging = v);
        inspector.Int("Sector Chunks", () => SectorChunks, v => SectorChunks = v);
        inspector.Bool("Threaded Meshing", () => ThreadedMeshing, v => ThreadedMeshing = v);
        inspector.Int("Mesher Threads", () => MesherThreads, v => MesherThreads = v);

        inspector.Separator();
        inspector.ReadOnly("Chunks", ChunkCount);
        inspector.ReadOnly("Sectors", SectorCount);
        inspector.ReadOnly("Selected", SelectedChunkCount);
        inspector.ReadOnly("Pending Stream", PendingChunkCount);
        inspector.ReadOnly("In Flight", ChunksInFlight);
        inspector.ReadOnly("Edited Voxels", EditedVoxelCount);
        inspector.ReadOnly("Pending Remesh", PendingRemeshCount);
        inspector.ReadOnly("Focus Anchors", FocusAnchorCount);
        inspector.ReadOnly("Last Remesh (ms)", _lastRemeshMilliseconds);
        inspector.ReadOnly("Last Stream (ms)", _lastStreamMilliseconds);
        inspector.ReadOnly("Last Sector (ms)", _lastSectorMilliseconds);
        inspector.ReadOnly("Built", _built);
    }

    public override IWorldElement BuildUI() => new Element();

    // ── Build and upkeep ────────────────────────────────────────────────────

    private void Pump(float deltaTime)
    {
        if (!_built)
        {
            Build();
            return;
        }

        UpdateViewpoint(deltaTime);
        RefreshAnchors(deltaTime);

        _selectionTimer -= deltaTime;
        if (_selectionTimer <= 0f)
        {
            _selectionTimer = SelectionInterval;
            RefreshSelection();
        }

        DrainCompleted();

        StreamChunks();
        RebuildDirty();
        DispatchSectors();
    }

    /// <summary>
    /// Rebuilds the focus-anchor list from the world. A vehicle anchors itself
    /// through <see cref="ILodFocusAnchor"/>; the planet does not reference the
    /// vehicle package, so this is the only coupling.
    /// </summary>
    private void RefreshAnchors(float deltaTime)
    {
        if (!AutoFocusAnchors)
        {
            if (_anchors.Count > 0)
                _anchors.Clear();
            return;
        }

        _anchorScanTimer -= deltaTime;
        if (_anchorScanTimer > 0f)
            return;

        _anchorScanTimer = MathF.Max(0.05f, AnchorScanInterval);
        _anchors.Clear();

        if (Owner is null || _root?.GetWorldForElement(Owner) is not { } world)
            return;

        int limit = Math.Max(0, MaxFocusAnchors);
        if (limit == 0)
            return;

        foreach (var root in world.Root)
            Scan(root);

        // Keep the anchors closest to the viewer when there are more than the
        // cap, so a busy multiplayer scene degrades by distance, not by order.
        if (_anchors.Count > limit)
        {
            _anchors.Sort((a, b) => AnchorDistance(a).CompareTo(AnchorDistance(b)));
            _anchors.RemoveRange(limit, _anchors.Count - limit);
        }

        void Scan(IWorldElement element)
        {
            // The planet's own chunk elements are an inactive data forest; never
            // walk into them.
            if (!element.Active || ReferenceEquals(element, Owner))
                return;

            if (element.GetComponent<ILodFocusAnchor>() is { IsLodFocusActive: true } anchor)
            {
                _anchors.Add(new FocusAnchor(element, anchor));
                return;
            }

            foreach (var child in element.Children)
                Scan(child);
        }

        float AnchorDistance(FocusAnchor entry)
        {
            if (!entry.Anchor.IsLodFocusActive ||
                !TryWorldToLocal(entry.Anchor.LodFocusPosition, out Vector3 local))
            {
                return float.MaxValue;
            }

            return Vector3.Distance(local, _viewpoint);
        }
    }

    /// <summary>
    /// Copies the active focus anchors in planet-local metres. The main
    /// viewpoint is not included; callers already have it. VoxelColliderComponent
    /// uses this to build static bodies around vehicles as well as the camera.
    /// </summary>
    public int GetFocusAnchors(List<VoxelLodFocus> into)
    {
        ArgumentNullException.ThrowIfNull(into);
        into.Clear();

        if (_anchors.Count == 0 || _terrain == null)
            return 0;

        float chunkSize = _terrain.Settings.ChunkSize;
        float fallback = AnchorDetailDistance > 0f ? AnchorDetailDistance : chunkSize * 2f;

        foreach (var entry in _anchors)
        {
            if (!entry.Element.Active || !entry.Anchor.IsLodFocusActive)
                continue;

            if (!TryWorldToLocal(entry.Anchor.LodFocusPosition, out Vector3 local))
                continue;

            float detail = entry.Anchor.LodFocusRadius > 0f
                ? entry.Anchor.LodFocusRadius
                : fallback;

            into.Add(new VoxelLodFocus(local, MathF.Max(chunkSize, detail)));
        }

        return into.Count;
    }

    private void Build()
    {
        if (_buildFailed || Owner == null)
            return;

        try
        {
            long started = Stopwatch.GetTimestamp();

            _terrain = new VoxelTerrain(BuildSettings());

            if (ThreadedMeshing)
            {
                int threads = MesherThreads > 0
                    ? MesherThreads
                    : Math.Max(1, Environment.ProcessorCount - 1);
                _mesher = new VoxelAsyncMesher(threads);
            }

            UpdateViewpoint(force: true);
            RefreshSelection();

            // Nearest-first fill: the chunk under the viewer streams before the
            // far shell, so the ground (and its collider) exists immediately and
            // the coarse silhouette fills in behind it.
            StreamChunks(initial: true);

            _built = true;

            double milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            GameRoot.Log?.Information(
                "[Voxel] Planet built: {Selected} selected, {InFlight} mesh job(s) dispatched, {Ms:F1} ms",
                _selected.Count, _chunkInFlight.Count, milliseconds);
        }
        catch (Exception exception)
        {
            _buildFailed = true;
            GameRoot.Log?.Error("[Voxel] Planet build failed: {Message}", exception.Message);
        }
    }

    private VoxelPlanetSettings BuildSettings()
    {
        var settings = new VoxelPlanetSettings
        {
            Radius = Radius,
            VoxelSize = VoxelSize,
            ChunkCells = ChunkCells,
            Seed = Seed,
            NoiseAmplitude = NoiseAmplitude,
            NoiseFrequency = NoiseFrequency,
            NoiseOctaves = NoiseOctaves,
            CrustThickness = CrustThickness,
            DetailDistance = DetailDistance,
            ViewDistance = ViewDistance,
            LodHysteresis = LodHysteresis,
            MaxLoadedChunks = MaxLoadedChunks,
            Palette = VoxelPalette.Default,
        };

        LoadBakedSurface(settings);
        return settings;
    }

    /// <summary>
    /// Loads the optional baked surface and hands it to the settings. A missing
    /// or malformed map set logs once and leaves the procedural planet in place,
    /// so a bad path costs the sculpt, not the ground.
    /// </summary>
    private void LoadBakedSurface(VoxelPlanetSettings settings)
    {
        Surface = null;
        if (string.IsNullOrWhiteSpace(SurfaceMapPath))
            return;

        var resolver = GameRoot.Instance?.Registry.Get<IAssetResolver>("AssetResolver");
        if (!PlanetSdf.TryLoad(resolver, SurfaceMapPath, SurfaceScale, out var surface, out var error))
        {
            GameRoot.Log?.Error("[Voxel] Baked surface '{Path}' not loaded: {Error}. Using noise.",
                SurfaceMapPath, error);
            return;
        }

        settings.Surface = surface;
        settings.Validate();

        if (SurfaceMatchRadius && surface!.MeanRadius > 0f)
        {
            surface = surface.WithScale(Radius / surface.MeanRadius);
            settings.Surface = surface;
            settings.Radius = Radius;
        }

        Surface = surface;

        GameRoot.Log?.Information(
            "[Voxel] Baked surface '{Path}': {Size}^2 per face, radius {Min:F1}-{Max:F1} m " +
            "(mean {Mean:F1}, nominal radius now {Radius:F1})",
            SurfaceMapPath, surface!.Size, surface.MinRadius, surface.MaxRadius,
            surface.MeanRadius, settings.Radius);
    }

    /// <summary>
    /// Points LOD selection at a planet-local position. Use it from a server, a
    /// cutscene or a game that wants the planet to follow a non-camera target.
    /// </summary>
    public void SetViewpoint(Vector3 planetLocal)
    {
        _viewpoint = planetLocal;
        _hasViewpoint = true;
    }

    private void UpdateViewpoint(float deltaTime) => UpdateViewpoint(deltaTime, force: false);

    private void UpdateViewpoint(bool force) => UpdateViewpoint(0f, force);

    private void UpdateViewpoint(float deltaTime, bool force)
    {
        if (!AutoViewpoint)
        {
            _viewpoint = Focus;
            _hasViewpoint = true;
            return;
        }

        _cameraRescan -= deltaTime;
        if (force || _cameraRescan <= 0f || (_viewCamera == null && _viewAnchor == null))
        {
            _cameraRescan = 0.5f;
            _viewCamera = FindCurrentCamera();

            // XR has no current world camera to find: the renderer's headset
            // camera is a host node, not a CameraComponent, and the view rig
            // clears IsCurrent on the desktop camera while a headset owns the
            // view. Follow the player itself in that case, otherwise LOD and
            // collision stay pinned on the startup shell while the player walks
            // (and falls through) unchunked terrain.
            if (_viewCamera == null)
                _viewAnchor = FindPlayerAnchor();
        }

        IWorldElement? view = _viewCamera ?? _viewAnchor;
        if (view is { Active: false })
        {
            _viewAnchor = null;
            view = _viewCamera;
        }

        if (view != null)
        {
            Matrix4x4 world = view.WorldTransform;
            var position = new Vector3(world.M41, world.M42, world.M43);
            if (TryWorldToLocal(position, out Vector3 local))
            {
                _viewpoint = local;
                _hasViewpoint = true;
                return;
            }
        }

        if (!_hasViewpoint)
        {
            // No camera and no player (headless, editor before play): stream a
            // useful shell so brushes and diagnostics still work.
            _viewpoint = new Vector3(Radius * 1.5f, Radius * 0.5f, Radius * 1.5f);
            _hasViewpoint = true;
        }
    }

    /// <summary>
    /// The element LOD follows when no current camera exists. XR is the normal
    /// case, and the fallback also covers a desktop scene whose camera is added
    /// or marked current after the planet's first update.
    ///
    /// Priority: the tracked head (the actual eyes), the XR rig root, a locally
    /// controlled player component, then the element the host itself treats as
    /// the local player by name (see <c>NovaV2XRService</c>). The planet subtree
    /// is skipped: it owns thousands of chunk elements.
    /// </summary>
    private IWorldElement? FindPlayerAnchor()
    {
        if (Owner is null || _root?.GetWorldForElement(Owner) is not { } world)
            return null;

        IWorldElement? head = null, xrRoot = null, localPlayer = null, namedPlayer = null;

        foreach (var root in world.Root)
            Scan(root);

        return head ?? xrRoot ?? localPlayer ?? namedPlayer;

        void Scan(IWorldElement element)
        {
            if (head != null || !element.Active || ReferenceEquals(element, Owner))
                return;

            if (element.GetComponent<XRHeadComponent>() != null)
            {
                head = element;
                return;
            }

            xrRoot ??= element.GetComponent<XRRootComponent>() != null ? element : null;
            localPlayer ??= element.GetComponent<IPlayerControlComponent>() is { IsLocalControlled: true }
                ? element
                : null;
            namedPlayer ??= string.Equals(element.Name, "Player", StringComparison.Ordinal)
                ? element
                : null;

            foreach (var child in element.Children)
                Scan(child);
        }
    }

    private IWorldElement? FindCurrentCamera()
    {
        if (Owner is null)
            return null;

        // Walk the world's root elements instead of Element.GetRoot():
        // World.AddElement does not link Parent, so GetRoot() on a code-built
        // scene returns the planet itself and every camera was invisible. A
        // parsed WorldML scene has one root (the world element) whose subtree is
        // fully linked, so this covers both layouts.
        if (_root?.GetWorldForElement(Owner) is not { } world)
            return null;

        foreach (var root in world.Root)
        {
            if (ReferenceEquals(root, Owner))
                continue;

            if (FindCamera(root, Owner) is { } camera)
                return camera;
        }

        return null;
    }

    private static IWorldElement? FindCamera(IWorldElement element, IWorldElement skip)
    {
        if (!element.Active)
            return null;

        if (!ReferenceEquals(element, skip) &&
            element.GetComponent<CameraComponent>() is { IsCurrent: true })
        {
            return element;
        }

        foreach (var child in element.Children)
        {
            if (ReferenceEquals(child, skip))
                continue;

            if (FindCamera(child, skip) is { } found)
                return found;
        }

        return null;
    }

    private bool TryWorldToLocal(Vector3 world, out Vector3 local)
    {
        local = default;
        if (Owner == null)
            return false;

        if (!Matrix4x4.Invert(Owner.WorldTransform, out Matrix4x4 inverse))
            return false;

        local = Vector3.Transform(world, inverse);
        return true;
    }

    // ── LOD selection ───────────────────────────────────────────────────────

    private void RefreshSelection()
    {
        if (_terrain == null || !_hasViewpoint)
            return;

        var view = new VoxelLodView(
            _viewpoint,
            DetailDistance,
            ViewDistance,
            LodHysteresis,
            MaxLoadedChunks);

        GetFocusAnchors(_focusScratch);

        VoxelLodSelection.Select(
            _terrain.Settings,
            view,
            _focusScratch,
            _terrain.EditMin,
            _terrain.EditMax,
            _terrain.HasEdits,
            _previousSelection,
            _selection);

        _selected.Clear();
        foreach (VoxelChunkKey key in _selection)
            _selected.Add(key);

        if (DebugSelection)
            LogSelectionDebug();

        EnqueueCreates();
        EnqueueDestroys();

        _previousSelection.Clear();
        foreach (VoxelChunkKey key in _selected)
            _previousSelection.Add(key);
    }

    /// <summary>Periodic per-level selection dump (<c>V12_VOXEL_DEBUG=1</c>):
    /// proves where the viewpoint resolved and whether level 0 was selected.</summary>
    private void LogSelectionDebug()
    {
        if (!DebugSelectionVerbose && ++_debugSelectionTimer < 13)
            return;
        _debugSelectionTimer = 0;

        var counts = new int[8];
        foreach (VoxelChunkKey key in _selection)
        {
            if (key.Level is >= 0 and < 8)
                counts[key.Level]++;
        }

        string source = _viewCamera is not null ? $"camera:{_viewCamera.Name}"
            : _viewAnchor is not null ? $"anchor:{_viewAnchor.Name}"
            : "fallback";

        GameRoot.Log?.Information(
            "[Voxel] selection src={Source} viewpoint=({X:F1},{Y:F1},{Z:F1}) detail={Detail:F1} " +
            "L0={L0} L1={L1} L2={L2} L3={L3} L4={L4} L5+={L5} total={Total} loaded={Loaded}",
            source, _viewpoint.X, _viewpoint.Y, _viewpoint.Z, DetailDistance,
            counts[0], counts[1], counts[2], counts[3], counts[4],
            counts[5] + counts[6] + counts[7], _selection.Count, _meshes.Count);
    }

    private void EnqueueCreates()
    {
        if (_terrain == null)
            return;

        foreach (VoxelChunkKey key in _selection)
        {
            if (_meshes.ContainsKey(key) || _chunkInFlight.Contains(key) || !_createQueued.Add(key))
                continue;

            // Nearest-first even for the initial fill. Coarse-first put the
            // whole coarse shell ahead of the level-0 chunks under the viewer,
            // so collision (and the ground the player is standing over) could
            // arrive seconds late and the player fell through the planet. The
            // small level term only breaks ties: at equal distance a coarser
            // chunk covers more crust.
            float priority = FocusDistance(key) - key.Level * 0.25f;

            _createQueue.Enqueue(key, priority);
        }
    }

    private void EnqueueDestroys()
    {
        foreach (VoxelChunkKey key in _meshes.Keys)
        {
            if (_selected.Contains(key) || !_destroyQueued.Add(key))
                continue;

            _destroyQueue.Add(key);
        }
    }

    /// <summary>
    /// Distance to the closest point that needs detail: the main viewpoint or
    /// an active focus anchor. Vehicles queue at their own distance, so a car
    /// away from the camera still streams before the far coarse shell.
    /// </summary>
    private float FocusDistance(VoxelChunkKey key)
    {
        float best = DistanceToChunk(key, _viewpoint);
        foreach (VoxelLodFocus focus in _focusScratch)
        {
            float distance = DistanceToChunk(key, focus.Position);
            if (distance < best)
                best = distance;
        }

        return best;
    }

    private float DistanceToChunk(VoxelChunkKey key, Vector3 point)
    {
        if (_terrain == null)
            return 0f;

        float size = key.Size(_terrain.Settings);
        Vector3 center = key.Origin(_terrain.Settings) + new Vector3(size * 0.5f);
        return Vector3.Distance(center, point);
    }

    // ── Streaming ───────────────────────────────────────────────────────────

    private void StreamChunks(bool initial = false)
    {
        if (_terrain == null || Owner == null)
            return;

        long started = Stopwatch.GetTimestamp();
        double budget = initial ? 16.0 : StreamBudgetMilliseconds;
        int cap = initial ? Math.Max(64, ChunksPerTick) : ChunksPerTick;

        for (int i = _destroyQueue.Count - 1; i >= 0; i--)
        {
            VoxelChunkKey key = _destroyQueue[i];
            _destroyQueue.RemoveAt(i);
            _destroyQueued.Remove(key);

            if (!_selected.Contains(key))
                DestroyChunk(key);

            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= budget)
                break;
        }

        int created = 0;
        while (created < cap && _createQueue.TryDequeue(out VoxelChunkKey key, out _))
        {
            _createQueued.Remove(key);

            if (!_selected.Contains(key) || _meshes.ContainsKey(key) || _chunkInFlight.Contains(key))
                continue;

            if (!TryDispatchCreate(key))
            {
                _createQueued.Add(key);
                _createQueue.Enqueue(key, FocusDistance(key));
                break;
            }

            created++;

            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= budget)
                break;
        }

        _lastStreamMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private bool TryDispatchCreate(VoxelChunkKey key)
    {
        if (_terrain == null)
            return false;

        bool skirt = Skirts && VoxelLodSelection.NeedsSkirt(key, _selected);

        if (ThreadedMeshing && _mesher != null)
        {
            int version = _chunkVersion.GetValueOrDefault(key);
            if (!_mesher.TryBuildChunk(_terrain, key, version, skirt, create: true))
                return false;

            _chunkInFlight.Add(key);
            return true;
        }

        VoxelMeshData data = _terrain.BuildChunkMesh(key, skirt);
        InstallChunk(key, skirt, data);
        return true;
    }

    /// <summary>
    /// Installs a finished chunk mesh. Runs on the game thread; the element is
    /// created already populated so the chunk never appears empty.
    /// </summary>
    private void InstallChunk(VoxelChunkKey key, bool skirt, VoxelMeshData data)
    {
        if (Owner == null || _terrain == null ||
            _elements.ContainsKey(key) || !_selected.Contains(key))
        {
            return;
        }

        string name = key.Level == 0
            ? $"VoxelChunk_{key.X}_{key.Y}_{key.Z}"
            : $"VoxelChunk_{key.X}_{key.Y}_{key.Z}_L{key.Level}";

        var element = new Element(name);
        element.LocalTransform = new TRS(key.Origin(_terrain.Settings));

        // Loaded chunks are runtime output, not authored content: the marker
        // keeps a scene save from serializing hundreds of them into the file
        // (they are rebuilt from the terrain settings on load instead).
        element.AddComponent(new V12.Components.NonPersistentComponent());

        // With sector merging the chunk is a data holder only: capture skips an
        // inactive element, so its mesh never becomes a draw item, but the
        // collision adapter can still read its arrays.
        element.Active = !SectorMerging;

        var mesh = new VoxelChunkMesh(this, key, skirt);
        mesh.SetData(data);
        element.AddComponent(mesh);

        if (!SectorMerging)
        {
            element.AddComponent(new MaterialComponent
            {
                Metallic = 0f,
                Roughness = 0.96f,
                DoubleSided = false,
            });
        }

        Owner.AddChild(element);

        _elements[key] = element;
        _meshes[key] = mesh;
        _dirty.Remove(key);

        ChunkLoaded?.Invoke(key, mesh);

        if (SectorMerging)
            AddChunkToSector(key);
    }

    private void DestroyChunk(VoxelChunkKey key)
    {
        if (_elements.Remove(key, out IWorldElement? element))
        {
            Owner?.RemoveChild(element);
            // RemoveChild detaches the subtree without running component
            // teardown; the voxel chunk mesh and material hold no subscriptions,
            // so dropping the references is the whole cleanup.
        }

        _meshes.Remove(key);
        _dirty.Remove(key);
        _terrain?.ReleaseChunk(key);

        if (SectorMerging)
            RemoveChunkFromSector(key);

        ChunkUnloaded?.Invoke(key);
    }

    // ── Remesh ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Rebuilds dirty chunk meshes nearest the last brush first, under a time
    /// budget, so editing keeps the surface under the cursor current without
    /// turning a brush pass into a frame-long stall.
    /// </summary>
    private void RebuildDirty()
    {
        if (_dirty.Count == 0)
            return;

        long started = Stopwatch.GetTimestamp();
        int rebuilt = 0;

        while (_dirtyQueue.TryDequeue(out VoxelChunkKey key, out _))
        {
            if (!_dirty.Remove(key))
                continue;

            if (!_meshes.ContainsKey(key))
                continue;

            if (_chunkInFlight.Contains(key))
            {
                _deferredRemesh.Add(key);
                continue;
            }

            if (!TryDispatchRemesh(key))
            {
                _dirty.Add(key);
                _dirtyQueue.Enqueue(key, DistanceToChunk(key, _lastBrushLocal));
                break;
            }

            rebuilt++;

            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= RemeshBudgetMilliseconds)
                break;
        }

        if (rebuilt == 0)
            return;

        _lastRemeshMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _remeshBatches++;

        if (_remeshBatches == 1 || _remeshBatches % 20 == 0)
        {
            GameRoot.Log?.Information(
                "[Voxel] remesh {Chunks} chunk(s) in {Ms:F2} ms, {Pending} still queued",
                rebuilt, _lastRemeshMilliseconds, _dirty.Count);
        }
    }

    private bool TryDispatchRemesh(VoxelChunkKey key)
    {
        if (_terrain == null)
            return false;

        if (ThreadedMeshing && _mesher != null)
        {
            bool skirt = Skirts && VoxelLodSelection.NeedsSkirt(key, _selected);
            int version = _chunkVersion.GetValueOrDefault(key);
            if (!_mesher.TryBuildChunk(_terrain, key, version, skirt, create: false))
                return false;

            _chunkInFlight.Add(key);
            return true;
        }

        if (!_meshes.TryGetValue(key, out VoxelChunkMesh? mesh))
            return false;

        mesh.Rebuild();
        ChunkRebuilt?.Invoke(key, mesh);

        if (SectorMerging)
            MarkSectorDirty(VoxelSectorKey.For(key, SectorChunks));

        return true;
    }

    private void InstallRemesh(VoxelChunkKey key, VoxelMeshData data)
    {
        if (!_meshes.TryGetValue(key, out VoxelChunkMesh? mesh))
            return;

        mesh.SetData(data);
        ChunkRebuilt?.Invoke(key, mesh);

        if (SectorMerging)
            MarkSectorDirty(VoxelSectorKey.For(key, SectorChunks));

        if (_deferredRemesh.Remove(key) && _dirty.Add(key))
            _dirtyQueue.Enqueue(key, DistanceToChunk(key, _lastBrushLocal));
    }

    /// <summary>
    /// Marks every representation of the edited volume dirty. The version bump
    /// happens even for a chunk whose create job is still in flight, so a mesh
    /// sampled before the brush is never installed as current.
    /// </summary>
    private void MarkChunkDirty(VoxelChunkKey key)
    {
        _chunkVersion[key] = _chunkVersion.GetValueOrDefault(key) + 1;

        if (!_meshes.TryGetValue(key, out VoxelChunkMesh? mesh))
            return;

        mesh.RequestRebuild();
        if (_dirty.Add(key))
            _dirtyQueue.Enqueue(key, DistanceToChunk(key, _lastBrushLocal));
    }

    // ── Asynchronous completion ─────────────────────────────────────────────

    private void DrainCompleted()
    {
        if (_mesher == null)
            return;

        _completed.Clear();
        _mesher.Drain(_completed);

        for (int i = 0; i < _completed.Count; i++)
        {
            VoxelAsyncMesher.Result result = _completed[i];

            switch (result.Kind)
            {
                case VoxelAsyncMesher.JobKind.CreateChunk:
                    _chunkInFlight.Remove(result.Chunk);
                    HandleCreateCompleted(result);
                    break;

                case VoxelAsyncMesher.JobKind.RemeshChunk:
                    _chunkInFlight.Remove(result.Chunk);
                    HandleRemeshCompleted(result);
                    break;

                case VoxelAsyncMesher.JobKind.Sector:
                    _sectorInFlight.Remove(result.Sector);
                    if (result.Ok && _sectors.ContainsKey(result.Sector))
                        InstallSector(result.Sector, result.Data);
                    break;
            }
        }
    }

    private void HandleCreateCompleted(VoxelAsyncMesher.Result result)
    {
        bool stale = result.ChunkVersion != _chunkVersion.GetValueOrDefault(result.Chunk);

        if (!result.Ok || stale)
        {
            RequeueCreate(result.Chunk);
            return;
        }

        InstallChunk(result.Chunk, result.Skirt, result.Data);
    }

    private void HandleRemeshCompleted(VoxelAsyncMesher.Result result)
    {
        bool stale = result.ChunkVersion != _chunkVersion.GetValueOrDefault(result.Chunk);

        if (!result.Ok || stale)
        {
            RequeueRemesh(result.Chunk);
            return;
        }

        InstallRemesh(result.Chunk, result.Data);
    }

    private void RequeueCreate(VoxelChunkKey key)
    {
        if (!_selected.Contains(key) || _meshes.ContainsKey(key) || _chunkInFlight.Contains(key))
            return;

        if (_createQueued.Add(key))
            _createQueue.Enqueue(key, FocusDistance(key));
    }

    private void RequeueRemesh(VoxelChunkKey key)
    {
        if (!_meshes.ContainsKey(key) || _chunkInFlight.Contains(key))
            return;

        if (_dirty.Add(key))
            _dirtyQueue.Enqueue(key, DistanceToChunk(key, _lastBrushLocal));
    }

    // ── Sector merging ──────────────────────────────────────────────────────

    private void AddChunkToSector(VoxelChunkKey chunk)
    {
        VoxelSectorKey sector = VoxelSectorKey.For(chunk, SectorChunks);

        if (!_sectorChunks.TryGetValue(sector, out HashSet<VoxelChunkKey>? chunks))
        {
            chunks = new HashSet<VoxelChunkKey>();
            _sectorChunks[sector] = chunks;
        }

        chunks.Add(chunk);
        EnsureSector(sector);
        MarkSectorDirty(sector);
    }

    private void RemoveChunkFromSector(VoxelChunkKey chunk)
    {
        VoxelSectorKey sector = VoxelSectorKey.For(chunk, SectorChunks);

        if (_sectorChunks.TryGetValue(sector, out HashSet<VoxelChunkKey>? chunks))
        {
            chunks.Remove(chunk);
            if (chunks.Count == 0)
            {
                _sectorChunks.Remove(sector);
                DestroySector(sector);
                return;
            }
        }

        MarkSectorDirty(sector);
    }

    private void EnsureSector(VoxelSectorKey sector)
    {
        if (!SectorMerging || _terrain == null || Owner == null ||
            _sectorElements.ContainsKey(sector))
        {
            return;
        }

        string name = sector.Level == 0
            ? $"VoxelSector_{sector.X}_{sector.Y}_{sector.Z}"
            : $"VoxelSector_{sector.X}_{sector.Y}_{sector.Z}_L{sector.Level}";

        var element = new Element(name);
        element.LocalTransform = new TRS(sector.Origin(_terrain.Settings, SectorChunks));

        // Same as chunks: merged sector meshes are rebuilt runtime output and
        // must never be serialized into the scene file.
        element.AddComponent(new V12.Components.NonPersistentComponent());

        var mesh = new VoxelSectorMesh(sector);
        element.AddComponent(mesh);
        element.AddComponent(new MaterialComponent
        {
            Metallic = 0f,
            Roughness = 0.96f,
            DoubleSided = false,
        });

        Owner.AddChild(element);

        _sectorElements[sector] = element;
        _sectors[sector] = mesh;
        MarkSectorDirty(sector);
    }

    private void DestroySector(VoxelSectorKey sector)
    {
        if (_sectorElements.Remove(sector, out IWorldElement? element))
            Owner?.RemoveChild(element);

        _sectors.Remove(sector);
        _dirtySectors.Remove(sector);
        _sectorInFlight.Remove(sector);
    }

    private void MarkSectorDirty(VoxelSectorKey sector)
    {
        if (!SectorMerging || !_sectors.ContainsKey(sector))
            return;

        _dirtySectors.Add(sector);
    }

    private void DispatchSectors()
    {
        if (!SectorMerging || _terrain == null || _dirtySectors.Count == 0)
            return;

        long started = Stopwatch.GetTimestamp();
        int dispatched = 0;

        foreach (VoxelSectorKey sector in new List<VoxelSectorKey>(_dirtySectors))
        {
            if (dispatched >= Math.Max(1, SectorsPerTick))
                break;

            if (_sectorInFlight.Contains(sector))
                continue;

            if (ThreadedMeshing && _mesher != null && !_mesher.CanDispatchSector)
                break;

            _dirtySectors.Remove(sector);

            _sectorParts.Clear();
            Vector3 origin = sector.Origin(_terrain.Settings, SectorChunks);

            if (_sectorChunks.TryGetValue(sector, out HashSet<VoxelChunkKey>? chunks))
            {
                foreach (VoxelChunkKey key in chunks)
                {
                    if (_meshes.TryGetValue(key, out VoxelChunkMesh? mesh) &&
                        mesh.Data.TriangleCount > 0)
                    {
                        _sectorParts.Add((
                            mesh.Data,
                            key.Origin(_terrain.Settings) - origin));
                    }
                }
            }

            if (_sectorParts.Count == 0)
            {
                if (_sectors.TryGetValue(sector, out VoxelSectorMesh? empty))
                    empty.SetData(VoxelMeshData.Empty);

                continue;
            }

            if (ThreadedMeshing && _mesher != null)
            {
                var parts = new List<(VoxelMeshData Data, Vector3 Offset)>(_sectorParts);
                if (!_mesher.TryBuildSector(sector, parts))
                {
                    _dirtySectors.Add(sector);
                    break;
                }

                _sectorInFlight.Add(sector);
            }
            else
            {
                VoxelMeshData data = VoxelSectorBuilder.Build(_sectorParts);
                InstallSector(sector, data);
            }

            dispatched++;
        }

        _lastSectorMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _sectorBatches++;

        if (_sectorBatches == 1 || _sectorBatches % 20 == 0)
        {
            GameRoot.Log?.Information(
                "[Voxel] sector merge {Sectors} in {Ms:F2} ms, {Pending} dirty",
                dispatched, _lastSectorMilliseconds, _dirtySectors.Count);
        }
    }

    private void InstallSector(VoxelSectorKey sector, VoxelMeshData data)
    {
        if (_sectors.TryGetValue(sector, out VoxelSectorMesh? mesh))
            mesh.SetData(data);
    }

    // ── Queries ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Casts a world ray against the edited field. Returns false before the
    /// planet has built or when the ray misses every surface.
    /// </summary>
    public bool TryRaycast(
        Vector3 worldOrigin,
        Vector3 worldDirection,
        out VoxelHit hit,
        float maxDistance = 300f)
    {
        hit = default;

        if (!TryToLocalRay(worldOrigin, worldDirection, maxDistance,
                out Vector3 localOrigin, out Vector3 localDirection, out float localDistance,
                out Matrix4x4 world, out float inverseScale))
        {
            return false;
        }

        if (!_terrain!.Raycast(localOrigin, localDirection, localDistance, out VoxelHit localHit))
            return false;

        Vector3 worldPoint = Vector3.Transform(localHit.Point, world);
        Vector3 worldNormal = Vector3.TransformNormal(localHit.Normal, world);

        hit = new VoxelHit(
            worldPoint,
            worldNormal.LengthSquared() > 1e-8f ? Vector3.Normalize(worldNormal) : Vector3.UnitY,
            Vector3.Distance(worldOrigin, worldPoint));

        _ = inverseScale;
        return true;
    }

    /// <summary>
    /// Rays from a world position and applies one brush where the ray hits.
    /// The brush is nudged into the surface for Dig and just outside it for Fill,
    /// which is what makes a held tool carve instead of shaving the skin.
    /// </summary>
    public bool TryUseTool(
        Vector3 worldOrigin,
        Vector3 worldDirection,
        float worldRadius,
        VoxelBrushMode mode,
        float worldStrength,
        out VoxelHit hit)
    {
        hit = default;

        if (!TryToLocalRay(worldOrigin, worldDirection, 300f,
                out Vector3 localOrigin, out Vector3 localDirection, out float localDistance,
                out Matrix4x4 world, out float inverseScale))
        {
            return false;
        }

        if (!_terrain!.Raycast(localOrigin, localDirection, localDistance, out VoxelHit localHit))
            return false;

        float radius = MathF.Max(_terrain.Settings.VoxelSize * 0.5f, worldRadius * inverseScale);
        float strength = worldStrength * inverseScale;

        float nudge = mode switch
        {
            VoxelBrushMode.Fill => radius * 0.45f,
            VoxelBrushMode.Dig => -radius * 0.35f,
            _ => 0f,
        };

        Vector3 center = localHit.Point + localHit.Normal * nudge;
        ApplyLocalBrush(new VoxelBrush(center, radius, strength, mode));

        Vector3 worldPoint = Vector3.Transform(localHit.Point, world);
        Vector3 worldNormal = Vector3.TransformNormal(localHit.Normal, world);

        hit = new VoxelHit(
            worldPoint,
            worldNormal.LengthSquared() > 1e-8f ? Vector3.Normalize(worldNormal) : Vector3.UnitY,
            Vector3.Distance(worldOrigin, worldPoint));

        return true;
    }

    /// <summary>
    /// Applies a brush at a world position. Use this for explosions, scripted
    /// cratering, or replaying a replicated edit log; no raycast is involved.
    /// </summary>
    public VoxelBrushResult ApplyWorldBrush(
        Vector3 worldCenter,
        float worldRadius,
        float worldStrength,
        VoxelBrushMode mode)
    {
        if (_terrain == null || Owner == null)
            return default;

        Matrix4x4 world = Owner.WorldTransform;
        if (!Matrix4x4.Invert(world, out Matrix4x4 inverse))
            return default;

        float scale = Vector3.TransformNormal(Vector3.UnitX, world).Length();
        scale = MathF.Max(scale, 1e-4f);

        Vector3 localCenter = Vector3.Transform(worldCenter, inverse);
        float radius = MathF.Max(_terrain.Settings.VoxelSize * 0.5f, worldRadius / scale);
        float strength = worldStrength / scale;

        return ApplyLocalBrush(new VoxelBrush(localCenter, radius, strength, mode));
    }

    /// <summary>Applies a planet-local brush. Public for server-side simulation.</summary>
    public VoxelBrushResult ApplyLocalBrush(VoxelBrush brush)
    {
        if (_terrain == null)
            return default;

        VoxelBrushResult result = _terrain.Apply(brush);
        if (result.IsEmpty)
            return result;

        _lastBrushLocal = brush.Center;

        result.ForEachChunk(key =>
        {
            // The brush reports level-0 chunks. The loaded (or in-flight)
            // representation of the same volume may be coarser, so walk up until
            // something is found. Unloaded chunks need nothing: they sample fresh
            // on stream-in, and their version bump makes a pre-edit job stale.
            MarkChunkDirty(key);

            VoxelChunkKey ancestor = key;
            for (int level = 1; level <= MaxAncestorWalk; level++)
            {
                ancestor = ancestor.Parent;
                if (_meshes.ContainsKey(ancestor) || _chunkInFlight.Contains(ancestor))
                {
                    MarkChunkDirty(ancestor);
                    break;
                }
            }
        });

        BrushApplied?.Invoke(result);
        return result;
    }

    private bool TryToLocalRay(
        Vector3 worldOrigin,
        Vector3 worldDirection,
        float maxDistance,
        out Vector3 localOrigin,
        out Vector3 localDirection,
        out float localDistance,
        out Matrix4x4 world,
        out float inverseScale)
    {
        localOrigin = default;
        localDirection = default;
        localDistance = 0f;
        world = Owner?.WorldTransform ?? Matrix4x4.Identity;
        inverseScale = 1f;

        if (_terrain is null || Owner is null)
            return false;

        if (!Matrix4x4.Invert(world, out Matrix4x4 inverse))
            return false;

        float scale = Vector3.TransformNormal(Vector3.UnitX, world).Length();
        scale = MathF.Max(scale, 1e-4f);
        inverseScale = 1f / scale;

        localOrigin = Vector3.Transform(worldOrigin, inverse);
        localDirection = Vector3.TransformNormal(worldDirection, inverse);
        float directionLength = localDirection.Length();
        if (directionLength < 1e-6f)
            return false;

        localDirection /= directionLength;
        localDistance = maxDistance * inverseScale;
        return true;
    }
}
