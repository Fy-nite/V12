using Godot;
using NovaV2.Rendering.Shaders;
using V12.Core.Diagnostics;
using System.Collections.Concurrent;
using System.Globalization;
using System.Threading.Tasks;
using V12.Core.Interfaces;
using V12.Rendering;
using RendererInfo = V12.Core.Interfaces.Renderer.RendererInfo;
using GodotEnvironment = Godot.Environment;
using EngineViewportInfo = V12.Core.Rendering.ViewportInfo;
using EngineViewportRegistry = V12.Core.Rendering.IViewportRegistry;

namespace NovaV2.Rendering;

/// <summary>
/// Godot 4 implementation of the backend-free <see cref="IRenderer"/> contract.
/// All members must be called on the Godot main thread: resource creation,
/// node mutation and presentation are Godot-side operations.
///
/// Scope: flat world transforms, built-in PBR materials plus GDShader custom
/// materials, cameras/lights/environment, GPU particle emitters, SubViewport
/// render targets, and a single surface per mesh. Skinning, instancing and
/// sprite/text nodes are not implemented yet.
/// </summary>
public sealed class NovaV2Renderer : IRenderer, IRendererLifecycle, IRendererStatus,
    EngineViewportRegistry, IRenderCapture, IRendererInspection, IUiPresentation, IPartialTextureUpload
{
    private sealed class MeshRecord
    {
        public ResourceHandle Handle;
        public ArrayMesh Mesh = null!;
    }

    private sealed class TextureRecord
    {
        public ResourceHandle Handle;
        public Texture2D Texture = null!;
        public TextureColorSpace ColorSpace;
        public RenderTargetHandle? Owner;

        /// <summary>CPU shadow for partial uploads (standalone textures only).</summary>
        public Image? CpuImage;
    }

    private sealed class ShaderRecord
    {
        public ResourceHandle Handle;
        public ShaderProgram Program;
        public Shader? GodotShader;
        public bool IsCustom;
    }

    private sealed class MaterialRecord
    {
        public ResourceHandle Handle;
        public ShaderHandle Shader;
        public MaterialDesc Desc;
        public Material Material = null!;
        public StandardMaterial3D? Standard;
        public ShaderMaterial? Custom;
        public MaterialValue[] Parameters = Array.Empty<MaterialValue>();
        public MaterialTextureBinding[] Textures = Array.Empty<MaterialTextureBinding>();
    }

    private sealed class RenderTargetRecord
    {
        public ResourceHandle Handle;
        public RenderTargetDesc Desc;
        public SubViewport Viewport = null!;
        public TextureHandle Texture;
    }

    private sealed class ItemNode
    {
        public MeshInstance3D Node = null!;
        public MeshHandle Mesh;
        /// <summary>The ArrayMesh instance the node was last pointed at. The
        /// handle stays the same when a mesh is updated in place, so the handle
        /// alone cannot tell us the node needs re-pointing.</summary>
        public ArrayMesh? AppliedMesh;
        public MaterialHandle Material;
        public Material? OverrideMaterial;
        public SkinNode? Skin;
        public NodePath SkeletonPath = new();
        public System.Numerics.Matrix4x4 World;
        public bool HasWorld;
        public bool Initialized;
        public uint Layers;
        public bool CastShadow;
    }

    private sealed class OverrideMaterialRecord
    {
        public Material Source = null!;
        public Material Material = null!;
        /// <summary>True once the shared material's descriptor has been applied
        /// to this duplicate. The descriptor is fixed for a given material
        /// record, so the reset only has to run again when it changes.</summary>
        public bool Primed;
        public MaterialDesc AppliedDesc;
    }

    private sealed class CaptureRequest
    {
        public bool WantsPng;
        public readonly TaskCompletionSource<PngCapture> Png =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<ReadbackResult> Frame =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class InspectionRequest
    {
        public long ElementId;
        public readonly TaskCompletionSource<RendererElementState?> Completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ParticleNode
    {
        public GpuParticles3D Node = null!;
        public ParticleProcessMaterial Process = null!;
        public QuadMesh Quad = null!;
        public float Size;
    }

    private sealed class SkinNode
    {
        public Node3D Root = null!;
        public Skeleton3D Skeleton = null!;
        public Godot.Skin Skin = null!;
        public int BoneCount;
    }

    private readonly object _lock = new();
    private readonly Dictionary<uint, MeshRecord> _meshes = new();
    private readonly Dictionary<uint, TextureRecord> _textures = new();
    private readonly Dictionary<uint, ShaderRecord> _shaders = new();
    private readonly Dictionary<uint, MaterialRecord> _materials = new();
    private readonly Dictionary<uint, RenderTargetRecord> _targets = new();
    private readonly Dictionary<long, ParticleNode> _particles = new();
    private readonly Dictionary<long, SkinNode> _skins = new();
    private readonly Dictionary<(long Id, int Index), ItemNode> _items = new();
    private readonly Dictionary<(long Id, StereoEye Eye), Camera3D> _cameras = new();
    private readonly Dictionary<long, Light3D> _lights = new();
    private IReadOnlyList<EngineViewportInfo> _viewports = Array.Empty<EngineViewportInfo>();
    private readonly List<EngineViewportInfo> _viewportScratch = new();
    /// <summary>Viewport lookup for one frame, reused so the frame path does not
    /// allocate a dictionary per frame.</summary>
    private readonly Dictionary<long, SubViewport> _frameViewportTargets = new();
    private EnvironmentData _currentEnvironment = EnvironmentData.Default;

    /// <summary>When true the renderer leaves the view to the XR headset camera
    /// and does not create snapshot cameras.</summary>
    public bool XREnabled { get; set; }
    private readonly Dictionary<(long Id, int Index), OverrideMaterialRecord> _overrideMaterials = new();
    private readonly HashSet<(long Id, int Index)> _activeItems = new();
    private readonly List<(long Id, int Index)> _removeItems = new();
    private readonly HashSet<long> _activeSkins = new();
    private readonly List<long> _removeSkins = new();
    private readonly HashSet<long> _activeLights = new();
    private readonly List<long> _removeLights = new();
    private readonly HashSet<long> _activeParticles = new();
    private readonly List<long> _removeParticles = new();
    private readonly HashSet<(long Id, StereoEye Eye)> _activeCameras = new();
    private readonly List<(long Id, StereoEye Eye)> _removeCameras = new();
    private EnvironmentData? _appliedEnvironment;
    private readonly Dictionary<Guid, uint> _worldBits = new();
    private readonly Dictionary<long, uint> _viewBits = new();
    private uint _nextWorldBit = 1u << 16;
    private uint _nextViewBit = 1u << 8;
    private const uint UserLayerMask = 0x000000FFu;
    private readonly CanvasLayer _presentLayer;
    private readonly Dictionary<uint, TextureRect> _presentedTargets = new();
    private RenderTargetHandle? _lastPresentTarget;
    private UiScaleMode _uiScaleMode = UiScaleMode.Stretch;
    private float _uiScale = 1f;
    private readonly ConcurrentQueue<CaptureRequest> _captureRequests = new();
    private readonly ConcurrentQueue<InspectionRequest> _inspectionRequests = new();
    private readonly List<string> _diagnostics = new();

    private readonly Node3D _root;
    private readonly WorldEnvironment _worldEnvironment;
    private readonly GodotEnvironment _environment;
    private PanoramaSkyMaterial? _panoramaSky;
    private Sky? _sky;
    private static Texture2D? _whiteTexture;

    private DeviceEpoch _epoch = DeviceEpoch.Initial;
    private bool _lost;
    private bool _disposed;
    private bool _loggedPresent;
    private uint _nextId;

    public NovaV2Renderer(Node parent)
    {
        ArgumentNullException.ThrowIfNull(parent);

        _root = new Node3D { Name = "NovaV2Renderer" };
        parent.AddChild(_root);

        _presentLayer = new CanvasLayer { Name = "NovaV2Present", Layer = 100 };
        _root.AddChild(_presentLayer);

        _environment = new GodotEnvironment();
        _worldEnvironment = new WorldEnvironment
        {
            Name = "NovaV2Environment",
            Environment = _environment,
        };
        _root.AddChild(_worldEnvironment);

        // Build marker: proves which renderer the device is actually running.
        GD.Print("[NovaV2] build: primed-emission v4 (cached item materials, reused viewport map, mesh re-point)");
    }

    /// <summary>Per-frame view snapshots for editor tools and picking.</summary>
    public IReadOnlyList<EngineViewportInfo> Viewports => _viewports;

    public RendererCapabilities Capabilities { get; } = new(
        RendererFeature.Shadows |
        RendererFeature.Fog |
        RendererFeature.VolumetricFog |
        RendererFeature.Sky |
        RendererFeature.RenderTargets |
        RendererFeature.Readback |
        RendererFeature.Tonemap |
        RendererFeature.Bloom |
        RendererFeature.Ssao |
        RendererFeature.Ssil |
        RendererFeature.Ssr |
        RendererFeature.Particles |
        RendererFeature.Skeletons);

    /// <summary>Backend counters for inspectors and dashboards.</summary>
    public int GetFPS() => _reportedFps > 0
        ? _reportedFps
        : Engine.MaxFps > 0 ? Engine.MaxFps : (int)Engine.GetFramesPerSecond();

    private int _reportedFps;

    /// <summary>
    /// Playback loop rate reported to tools. Godot's Engine FPS counts rendered
    /// frames, and a dirty-only host skips most of them, so the runtime measures
    /// its own tick rate and publishes it here instead.
    /// </summary>
    public void ReportFps(int fps) => _reportedFps = Math.Max(0, fps);

    public RendererInfo GetAllInfo()
    {
        lock (_lock)
        {
            return new RendererInfo(
                FPS: GetFPS(),
                CurrentObjectsCount: _items.Count,
                CurrentTextures: _textures.Count,
                CurrentMaterials: _materials.Count,
                CurrentLights: _lights.Count);
        }
    }

    public int GetScreenWidth() => DisplayServer.WindowGetSize().X;

    public int GetScreenHeight() => DisplayServer.WindowGetSize().Y;

    /// <summary>Host hint; the runtime owns pointer capture through the host service.</summary>
    public bool LockMouse { get; set; }

    public DeviceEpoch CurrentEpoch
    {
        get { lock (_lock) return _epoch; }
    }

    public IReadOnlyList<string> Diagnostics
    {
        get { lock (_lock) return _diagnostics.ToArray(); }
    }

    public event Action<RendererDeviceEvent>? DeviceEvent;

    // ── Frame submission ────────────────────────────────────────────────────

    public void Submit(RenderFrameLease frame)
    {
        using var _zone = V12Profiler.BeginZone("NovaV2Renderer.Submit", V12Profiler.Colors.Renderer);

        if (frame is null) throw new ArgumentNullException(nameof(frame));

        lock (_lock)
        {
            RequireAvailableLocked();
            if (frame.Epoch != _epoch)
                RejectLocked($"Frame {frame.Sequence} belongs to {frame.Epoch}, current epoch is {_epoch}.");

            var renderFrame = frame.Frame;
            ValidateFrameLocked(renderFrame);
            using (V12Profiler.BeginZone("NovaV2Renderer.ApplyFrame", V12Profiler.Colors.Renderer))
                ApplyFrameLocked(renderFrame);
            ArmSubmittedTargetsLocked(renderFrame);
        }

        frame.Release();
    }

    // ── Meshes ──────────────────────────────────────────────────────────────

    public MeshHandle CreateMesh(in MeshData data)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            ArrayMesh mesh = GodotInterop.ToArrayMesh(data);
            var handle = NewHandleLocked();
            _meshes[handle.Id] = new MeshRecord { Handle = handle, Mesh = mesh };
            return new MeshHandle(handle);
        }
    }

    public void UpdateMesh(MeshHandle mesh, in MeshData data)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            RequireLocked(mesh.Value, ResourceKind.Mesh);
            
            _meshes[mesh.Value.Id].Mesh = GodotInterop.ToArrayMesh(data);
        }
    }

    public void DestroyMesh(MeshHandle mesh)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            RequireLocked(mesh.Value, ResourceKind.Mesh);

            foreach (var item in _items.Values)
            {
                if (item.Mesh.Value.Id == mesh.Value.Id)
                    item.Node.Mesh = null;
            }

            _meshes.Remove(mesh.Value.Id);
        }
    }

    // ── Textures ────────────────────────────────────────────────────────────

    public TextureHandle CreateTexture(in TextureData data)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            var handle = NewHandleLocked();
            _textures[handle.Id] = new TextureRecord
            {
                Handle = handle,
                Texture = BuildTextureLocked(data),
                ColorSpace = data.ColorSpace,
            };
            return new TextureHandle(handle);
        }
    }

    public void UpdateTexture(TextureHandle texture, in TextureData data)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            RequireLocked(texture.Value, ResourceKind.Texture);

            var record = _textures[texture.Value.Id];
            if (record.Owner is not null)
                RejectLocked($"Texture {texture.Value} is owned by a render target; resize the target instead.");

            record.Texture = BuildTextureLocked(data);
            record.ColorSpace = data.ColorSpace;
            record.CpuImage = null;
            RefreshMaterialsUsingTextureLocked(texture.Value.Id);
        }
    }

    public void UpdateTextureRegion(TextureHandle texture, in TextureData data, int x, int y)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            RequireLocked(texture.Value, ResourceKind.Texture);

            var record = _textures[texture.Value.Id];
            var image = GodotInterop.ToImage(data);
            if (image is null)
                RejectLocked($"NovaV2 v1 cannot realize region {data.Width}x{data.Height} {data.Format}.");

            // Godot's C# bindings expose only full-texture updates, so keep a CPU
            // shadow image, blit the region into it, and re-upload the same RID
            // (no realloc; bound materials keep the same texture object).
            var full = record.Owner is null
                ? (record.CpuImage ??= record.Texture.GetImage())
                : record.Texture.GetImage();
            if (full is null)
                return;

            full.BlitRect(image, new Rect2I(0, 0, data.Width, data.Height), new Vector2I(x, y));
            RenderingServer.Texture2DUpdate(record.Texture.GetRid(), full, 0);
        }
    }

    public void DestroyTexture(TextureHandle texture)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            RequireLocked(texture.Value, ResourceKind.Texture);

            var record = _textures[texture.Value.Id];
            if (record.Owner is not null)
                RejectLocked($"Texture {texture.Value} is owned by render target {record.Owner.Value.Value}; destroy the target instead.");

            if (IsTextureReferencedLocked(texture.Value.Id))
                RejectLocked($"Texture {texture.Value} is still referenced by a material.");

            _textures.Remove(texture.Value.Id);
        }
    }

    // ── Shaders and materials ───────────────────────────────────────────────

    public ShaderHandle CreateShader(in ShaderProgram program)
    {
        lock (_lock)
        {
            RequireAvailableLocked();

            var record = new ShaderRecord { Handle = default, Program = program };
            bool custom = program.SourceLanguage is ShaderSourceLanguage.GodotSpatial
                or ShaderSourceLanguage.GodotCanvasItem
                or ShaderSourceLanguage.Glsl;
            if (custom)
            {
                if (string.IsNullOrWhiteSpace(program.Source))
                    RejectLocked($"Shader '{program.AssetUri ?? "<custom>"}' has no source for {program.SourceLanguage}.");

                string godotSource = program.Source!;
                if (program.SourceLanguage == ShaderSourceLanguage.Glsl)
                {
                    // Canonical authored shaders are V12 surface GLSL on every
                    // backend. NovaV2 is the backend that translates: GLSL
                    // arrives here, GDShader is what Godot consumes. Godot*
                    // programs are legacy pass-through.
                    try
                    {
                        godotSource = GlslToGodotTranspiler.Translate(program.Source!, program.Framing);
                    }
                    catch (GlslToGodotTranspiler.TranspileException ex)
                    {
                        RejectLocked($"Shader '{program.AssetUri ?? "<custom>"}' GLSL-to-Godot transpile failed: {ex.Message}");
                    }
                }

                record.IsCustom = true;
                record.GodotShader = new Shader { Code = godotSource };
            }
            else if (program.BuiltIn == BuiltInShader.None)
            {
                RejectLocked("Custom shader is missing a supported source language.");
            }

            var handle = NewHandleLocked();
            record.Handle = handle;
            _shaders[handle.Id] = record;
            return new ShaderHandle(handle);
        }
    }

    public void DestroyShader(ShaderHandle shader)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            RequireLocked(shader.Value, ResourceKind.Shader);

            foreach (var material in _materials.Values)
            {
                if (material.Shader.Value.Id == shader.Value.Id)
                    RejectLocked($"Shader {shader.Value} is still referenced by material {material.Handle}.");
            }

            _shaders.Remove(shader.Value.Id);
        }
    }

    public MaterialHandle CreateMaterial(ShaderHandle shader, in MaterialDesc desc)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            RequireLocked(shader.Value, ResourceKind.Shader);

            var parameters = desc.Parameters.ToArray();
            var textures = desc.Textures.ToArray();
            ValidateMaterialBindingsLocked(parameters, textures);

            var handle = NewHandleLocked();
            var shaderRecord = _shaders[shader.Value.Id];
            StandardMaterial3D? standard = null;
            ShaderMaterial? custom = null;
            Material material;

            if (shaderRecord.IsCustom)
            {
                custom = new ShaderMaterial { Shader = shaderRecord.GodotShader };
                material = custom;
            }
            else
            {
                standard = new StandardMaterial3D();
                material = standard;
            }

            ApplyMaterialLocked(material, shader, desc, parameters, textures);

            _materials[handle.Id] = new MaterialRecord
            {
                Handle = handle,
                Shader = shader,
                Desc = desc with { Parameters = parameters, Textures = textures },
                Material = material,
                Standard = standard,
                Custom = custom,
                Parameters = parameters,
                Textures = textures,
            };

            return new MaterialHandle(handle);
        }
    }

    public void UpdateMaterial(MaterialHandle material, in MaterialDesc desc)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            RequireLocked(material.Value, ResourceKind.Material);

            var parameters = desc.Parameters.ToArray();
            var textures = desc.Textures.ToArray();
            ValidateMaterialBindingsLocked(parameters, textures);

            var record = _materials[material.Value.Id];
            record.Desc = desc with { Parameters = parameters, Textures = textures };
            record.Parameters = parameters;
            record.Textures = textures;
            ApplyMaterialLocked(record.Material, record.Shader, record.Desc, parameters, textures);
        }
    }

    public void DestroyMaterial(MaterialHandle material)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            RequireLocked(material.Value, ResourceKind.Material);
            _materials.Remove(material.Value.Id);
        }
    }

    // ── Render targets ──────────────────────────────────────────────────────

    public RenderTargetHandle CreateRenderTarget(in RenderTargetDesc desc)
    {
        lock (_lock)
        {
            RequireAvailableLocked();

            int width = Math.Max(1, desc.Width);
            int height = Math.Max(1, desc.Height);

            var targetHandle = NewHandleLocked();
            var textureHandle = NewHandleLocked();
            var target = new RenderTargetHandle(targetHandle);

            var viewport = new SubViewport
            {
                Name = $"NovaV2Target_{targetHandle.Id}",
                Size = new Vector2I(width, height),
                TransparentBg = desc.Transparent,
                RenderTargetUpdateMode = desc.UpdatePolicy == RenderTargetUpdatePolicy.Continuous
                    ? SubViewport.UpdateMode.Always
                    : SubViewport.UpdateMode.Disabled,
                OwnWorld3D = desc.OwnWorld3D,
                HandleInputLocally = false,
            };

            // An opaque target owns its clear. The editor's UI target uses this
            // to carry the graphite surface instead of whatever the window
            // happened to be showing behind a transparent overlay.
            if (desc.ClearColor.W > 0f)
                viewport.RenderTargetClearMode = SubViewport.ClearMode.Always;

            _root.AddChild(viewport);

            if (desc.ClearColor.W > 0f && viewport.World3D is { } world3d)
            {
                world3d.Environment = new Godot.Environment
                {
                    BackgroundMode = Godot.Environment.BGMode.Color,
                    BackgroundColor = GodotInterop.ToGodotColor(desc.ClearColor),
                };
            }

            _textures[textureHandle.Id] = new TextureRecord
            {
                Handle = textureHandle,
                Texture = viewport.GetTexture(),
                ColorSpace = TextureColorSpace.Linear,
                Owner = target,
            };

            _targets[targetHandle.Id] = new RenderTargetRecord
            {
                Handle = targetHandle,
                Desc = desc with { Width = width, Height = height },
                Viewport = viewport,
                Texture = new TextureHandle(textureHandle),
            };

            return target;
        }
    }

    public void ResizeRenderTarget(RenderTargetHandle target, int width, int height)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            RequireLocked(target.Value, ResourceKind.RenderTarget);

            var record = _targets[target.Value.Id];
            int w = Math.Max(1, width);
            int h = Math.Max(1, height);
            record.Viewport.Size = new Vector2I(w, h);
            // A resized viewport keeps its old texture contents in the new
            // allocation until the next draw. Clear on the next submitted frame
            // so a resize during a splitter drag never shows the previous rect
            // stretched. OnSubmit targets are re-armed by Submit.
            record.Viewport.RenderTargetClearMode = SubViewport.ClearMode.Always;
            record.Viewport.RenderTargetUpdateMode =
                record.Desc.UpdatePolicy == RenderTargetUpdatePolicy.Continuous
                    ? SubViewport.UpdateMode.Always
                    : SubViewport.UpdateMode.Disabled;
            record.Desc = record.Desc with { Width = w, Height = h };
        }
    }

    public void DestroyRenderTarget(RenderTargetHandle target)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            RequireLocked(target.Value, ResourceKind.RenderTarget);

            var record = _targets[target.Value.Id];
            if (IsTextureReferencedLocked(record.Texture.Value.Id))
                RejectLocked($"Render target {target.Value} texture is still referenced by a material.");

            foreach (var key in _cameras.Keys.ToArray())
            {
                var camera = _cameras[key];
                if (camera.GetParent() == record.Viewport)
                {
                    camera.QueueFree();
                    _cameras.Remove(key);
                }
            }

            foreach (var key in _items.Keys.ToArray())
            {
                var item = _items[key];
                if (item.Node.GetParent() == record.Viewport)
                {
                    item.Node.QueueFree();
                    _items.Remove(key);
                    _overrideMaterials.Remove(key);
                }
            }

            if (_presentedTargets.TryGetValue(target.Value.Id, out var presented))
            {
                if (GodotObject.IsInstanceValid(presented))
                    presented.QueueFree();
                _presentedTargets.Remove(target.Value.Id);
            }

            record.Viewport.QueueFree();
            _targets.Remove(target.Value.Id);
            _textures.Remove(record.Texture.Value.Id);
        }
    }

    public TextureHandle GetRenderTargetTexture(RenderTargetHandle target)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            RequireLocked(target.Value, ResourceKind.RenderTarget);
            return _targets[target.Value.Id].Texture;
        }
    }

    /// <summary>
    /// How the UI design surface is mapped into the window. Changing this only
    /// changes the presentation rect; the UI is not re-laid-out.
    /// </summary>
    public UiScaleMode ScaleMode
    {
        get => _uiScaleMode;
        set
        {
            if (_uiScaleMode == value) return;
            _uiScaleMode = value;
            lock (_lock)
                ApplyPresentScaleModeLocked();
        }
    }

    /// <summary>
    /// Design-surface scale. The host divides its UI surface by this value and
    /// stretches the result to the window, so 1.25 makes every control larger.
    /// </summary>
    public float UiScale
    {
        get => _uiScale;
        set
        {
            float scale = Math.Clamp(value, 0.5f, 5f);
            if (MathF.Abs(scale - _uiScale) < 0.001f) return;
            _uiScale = scale;
            UiScaleChanged?.Invoke();
        }
    }

    /// <summary>Raised when the UI scale changes; the host resizes its surface.</summary>
    public event Action? UiScaleChanged;

    private void ApplyPresentScaleModeLocked()
    {
        var mode = _uiScaleMode switch
        {
            UiScaleMode.DesignSizeCentered => TextureRect.StretchModeEnum.KeepCentered,
            UiScaleMode.KeepAspect => TextureRect.StretchModeEnum.KeepAspect,
            UiScaleMode.KeepAspectCentered => TextureRect.StretchModeEnum.KeepAspectCentered,
            _ => TextureRect.StretchModeEnum.Scale,
        };

        foreach (var rect in _presentedTargets.Values)
        {
            if (GodotObject.IsInstanceValid(rect))
                rect.StretchMode = mode;
        }
    }

    /// <summary>
    /// Presents a render target as a full-screen overlay. This is Nova-specific
    /// presentation plumbing used for the screen-space UI viewport.
    /// </summary>
    public void PresentRenderTarget(RenderTargetHandle target)
    {
        lock (_lock)
        {
            RequireAvailableLocked();
            RequireLocked(target.Value, ResourceKind.RenderTarget);
            _lastPresentTarget = target;

            var record = _targets[target.Value.Id];
            if (!_presentedTargets.TryGetValue(target.Value.Id, out var rect) ||
                !GodotObject.IsInstanceValid(rect))
            {
                rect = new TextureRect
                {
                    Name = $"NovaV2Present_{target.Value.Id}",
                    MouseFilter = Control.MouseFilterEnum.Ignore,
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                };
                _presentLayer.AddChild(rect);
                _presentedTargets[target.Value.Id] = rect;
            }

            // Only the current target may be on screen. A stale quad left from a
            // previous target renders over the new frame and reads as the old
            // layout doubled at the old size.
            foreach (var other in _presentedTargets)
            {
                if (other.Key == target.Value.Id) continue;
                if (GodotObject.IsInstanceValid(other.Value))
                    other.Value.Visible = false;
            }

            rect.Texture = record.Viewport.GetTexture();
            rect.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            rect.Visible = true;
            ApplyPresentScaleModeLocked();

            if (!_loggedPresent)
            {
                _loggedPresent = true;
                GD.Print($"[NovaV2] Present UI target {record.Viewport.Size} " +
                         $"texture={(rect.Texture is not null)}");
            }
        }
    }

    public ValueTask<ReadbackResult> RequestReadbackAsync(
        RenderTargetHandle? target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            RequireAvailableLocked();

            if (target is null)
            {
                return new ValueTask<ReadbackResult>(
                    new ReadbackResult(false, 0, 0, TextureFormat.Rgba8Unorm, ReadOnlyMemory<byte>.Empty,
                        "NovaV2 readback requires an explicit render target."));
            }

            RequireLocked(target.Value.Value, ResourceKind.RenderTarget);
            var record = _targets[target.Value.Value.Id];

            Image? image = record.Viewport.GetTexture()?.GetImage();
            if (image is null)
            {
                return new ValueTask<ReadbackResult>(
                    new ReadbackResult(false, 0, 0, TextureFormat.Rgba8Unorm, ReadOnlyMemory<byte>.Empty,
                        "The render target has no readable image."));
            }

            if (image.IsCompressed())
                image.Decompress();

            if (image.GetFormat() != Image.Format.Rgba8)
                image.Convert(Image.Format.Rgba8);

            return new ValueTask<ReadbackResult>(
                new ReadbackResult(
                    true,
                    image.GetWidth(),
                    image.GetHeight(),
                    TextureFormat.Rgba8Unorm,
                    image.GetData()));
        }
    }

    // ── Screenshot and applied-state inspection ─────────────────────────────

    public ValueTask<ReadbackResult> CaptureFrameAsync(CancellationToken cancellationToken = default)
    {
        var request = new CaptureRequest { WantsPng = false };
        RegisterCancellation(request, cancellationToken);
        _captureRequests.Enqueue(request);
        return new ValueTask<ReadbackResult>(request.Frame.Task);
    }

    public ValueTask<PngCapture> CapturePngAsync(CancellationToken cancellationToken = default)
    {
        var request = new CaptureRequest { WantsPng = true };
        RegisterCancellation(request, cancellationToken);
        _captureRequests.Enqueue(request);
        return new ValueTask<PngCapture>(request.Png.Task);
    }

    /// <summary>
    /// Drain screenshot and applied-state requests. Called on the Godot main
    /// thread by the host; renderer APIs are not safe to touch from the probe's
    /// HTTP threads.
    /// </summary>
    public void ProcessDebugRequests()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                FailPendingRequestsLocked("The renderer has been disposed.");
                return;
            }

            ProcessCaptureRequestsLocked();
            ProcessInspectionRequestsLocked();
        }
    }

    private static void RegisterCancellation(CaptureRequest request, CancellationToken cancellationToken)
    {
        if (!cancellationToken.CanBeCanceled) return;
        cancellationToken.Register(() =>
        {
            request.Png.TrySetCanceled(cancellationToken);
            request.Frame.TrySetCanceled(cancellationToken);
        });
    }

    private void ProcessCaptureRequestsLocked()
    {
        while (_captureRequests.TryDequeue(out var request))
        {
            try
            {
                Image? image = ReadFrameImageLocked();
                if (image is null)
                {
                    request.Png.TrySetResult(new PngCapture(
                        false, null, 0, 0, false,
                        "There is no rendered frame to capture."));
                    request.Frame.TrySetResult(new ReadbackResult(
                        false, 0, 0, TextureFormat.Rgba8Unorm, ReadOnlyMemory<byte>.Empty,
                        "There is no rendered frame to capture."));
                    continue;
                }

                try
                {
                    int width = image.GetWidth();
                    int height = image.GetHeight();

                    if (request.WantsPng)
                    {
                        bool blank = IsBlankFrame(image);
                        request.Png.TrySetResult(new PngCapture(
                            true, image.SavePngToBuffer(), width, height, blank));
                        request.Frame.TrySetResult(new ReadbackResult(
                            true, width, height, TextureFormat.Rgba8Unorm,
                            ReadOnlyMemory<byte>.Empty));
                    }
                    else
                    {
                        request.Frame.TrySetResult(new ReadbackResult(
                            true, width, height, TextureFormat.Rgba8Unorm,
                            image.GetData()));
                        request.Png.TrySetResult(new PngCapture(
                            false, null, width, height, false, "Raw capture was requested."));
                    }
                }
                finally
                {
                    image.Dispose();
                }
            }
            catch (Exception ex)
            {
                request.Png.TrySetException(ex);
                request.Frame.TrySetException(ex);
            }
        }
    }

    private void ProcessInspectionRequestsLocked()
    {
        while (_inspectionRequests.TryDequeue(out var request))
        {
            try { request.Completion.TrySetResult(BuildElementStateLocked(request.ElementId)); }
            catch (Exception ex) { request.Completion.TrySetException(ex); }
        }
    }

    private void FailPendingRequestsLocked(string detail)
    {
        while (_captureRequests.TryDequeue(out var capture))
        {
            capture.Png.TrySetResult(new PngCapture(false, null, 0, 0, false, detail));
            capture.Frame.TrySetResult(new ReadbackResult(
                false, 0, 0, TextureFormat.Rgba8Unorm, ReadOnlyMemory<byte>.Empty, detail));
        }

        while (_inspectionRequests.TryDequeue(out var inspection))
            inspection.Completion.TrySetResult(null);
    }

    public ValueTask<RendererElementState?> InspectElementAsync(
        long elementId,
        CancellationToken cancellationToken = default)
    {
        var request = new InspectionRequest { ElementId = elementId };
        if (cancellationToken.CanBeCanceled)
            cancellationToken.Register(() => request.Completion.TrySetCanceled(cancellationToken));

        _inspectionRequests.Enqueue(request);
        return new ValueTask<RendererElementState?>(request.Completion.Task);
    }

    private RendererElementState? BuildElementStateLocked(long elementId)
    {
        if (_disposed || _lost) return null;

        ItemNode? found = null;
        foreach (var pair in _items)
        {
            if (pair.Key.Id != elementId) continue;
            found = pair.Value;
            break;
        }

        if (found is not null)
        {
            var node = found.Node;
            Material? material = found.OverrideMaterial;
            if (material is null
                && found.Material.Value.Id != 0
                && _materials.TryGetValue(found.Material.Value.Id, out var record))
            {
                material = record.Material;
            }

            return new RendererElementState(
                elementId,
                "NovaV2",
                node.Name,
                node.GetPath().ToString(),
                node.Visible,
                ToNumerics(node.GlobalTransform),
                string.IsNullOrEmpty(node.Mesh?.ResourceName) ? node.Mesh?.GetClass() : node.Mesh.ResourceName,
                MaterialName(material),
                ShaderName(material),
                DescribeMaterial(material));
        }

        if (_lights.TryGetValue(elementId, out var light))
        {
            return new RendererElementState(
                elementId, "NovaV2", light.Name, light.GetPath().ToString(),
                light.Visible, ToNumerics(light.GlobalTransform));
        }

        if (_particles.TryGetValue(elementId, out var particles))
        {
            return new RendererElementState(
                elementId, "NovaV2", particles.Node.Name, particles.Node.GetPath().ToString(),
                particles.Node.Visible, ToNumerics(particles.Node.GlobalTransform));
        }

        if (_skins.TryGetValue(elementId, out var skin))
        {
            return new RendererElementState(
                elementId, "NovaV2", skin.Root.Name, skin.Root.GetPath().ToString(),
                skin.Root.Visible, ToNumerics(skin.Root.GlobalTransform));
        }

        return null;
    }

    private Image? ReadFrameImageLocked()
    {
        if (_disposed || _lost) return null;

        // Capture the composed window, not the UI-only present target. The UI
        // target is an overlay SubViewport: reading it alone produces a mostly
        // transparent PNG even though the game is visible behind it.
        Image? image = _root.GetViewport()?.GetTexture()?.GetImage();

        if (image is null && _lastPresentTarget is { } target
            && _targets.TryGetValue(target.Value.Id, out var record))
        {
            image = record.Viewport.GetTexture()?.GetImage();
        }

        if (image is null) return null;

        if (image.IsCompressed())
            image.Decompress();
        if (image.GetFormat() != Image.Format.Rgba8)
            image.Convert(Image.Format.Rgba8);

        return image;
    }

    /// <summary>Cheap blank check on a sampled grid: uniform colour or fully
    /// transparent means the screenshot is not useful.</summary>
    private static bool IsBlankFrame(Image image)
    {
        byte[] pixels = image.GetData();
        int width = image.GetWidth();
        int height = image.GetHeight();
        if (width <= 0 || height <= 0 || pixels.Length < 4) return true;

        int totalPixels = width * height;
        int stepPixels = 1;
        byte firstR = 0, firstG = 0, firstB = 0, firstA = 0;
        bool first = true;
        bool allTransparent = true;

        for (int pixel = 0; pixel < totalPixels; pixel += stepPixels)
        {
            int index = pixel * 4;
            if (index + 3 >= pixels.Length) break;

            byte r = pixels[index];
            byte g = pixels[index + 1];
            byte b = pixels[index + 2];
            byte a = pixels[index + 3];

            if (a != 0) allTransparent = false;

            if (first)
            {
                firstR = r; firstG = g; firstB = b; firstA = a;
                first = false;
            }
            else if (r != firstR || g != firstG || b != firstB || a != firstA)
            {
                return false;
            }
        }

        return first || allTransparent;
    }

    private static System.Numerics.Matrix4x4 ToNumerics(Transform3D transform)
        => new(
            transform.Basis.X.X, transform.Basis.Y.X, transform.Basis.Z.X, transform.Origin.X,
            transform.Basis.X.Y, transform.Basis.Y.Y, transform.Basis.Z.Y, transform.Origin.Y,
            transform.Basis.X.Z, transform.Basis.Y.Z, transform.Basis.Z.Z, transform.Origin.Z,
            0f, 0f, 0f, 1f);

    private static string? MaterialName(Material? material)
    {
        if (material is null) return null;
        return string.IsNullOrEmpty(material.ResourceName) ? material.GetClass() : material.ResourceName;
    }

    private static string? ShaderName(Material? material)
    {
        if (material is not ShaderMaterial { Shader: { } shader }) return null;
        if (!string.IsNullOrEmpty(shader.ResourcePath)) return shader.ResourcePath;
        return string.IsNullOrEmpty(shader.ResourceName) ? shader.GetClass() : shader.ResourceName;
    }

    private static Dictionary<string, string> DescribeMaterial(Material? material)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (material is null) return values;

        values["Type"] = material.GetClass();

        if (material is StandardMaterial3D standard)
        {
            values["AlbedoColor"] = standard.AlbedoColor.ToHtml();
            values["Metallic"] = standard.Metallic.ToString("0.###", CultureInfo.InvariantCulture);
            values["Roughness"] = standard.Roughness.ToString("0.###", CultureInfo.InvariantCulture);
            values["Transparency"] = standard.Transparency.ToString();
            values["BlendMode"] = standard.BlendMode.ToString();
            values["ShadingMode"] = standard.ShadingMode.ToString();
            values["CullMode"] = standard.CullMode.ToString();

            // Emission details matter when a material looks wrong (a rainbow
            // crate is usually an emission texture combined with the wrong
            // operator). Textures report "<none>" so the field is always present.
            values["EmissionEnabled"] = standard.EmissionEnabled.ToString();
            values["Emission"] = standard.Emission.ToHtml();
            values["EmissionEnergy"] = standard.EmissionEnergyMultiplier
                .ToString("0.###", CultureInfo.InvariantCulture);
            values["EmissionOperator"] = standard.EmissionOperator.ToString();
            values["EmissionTexture"] = DescribeTexture(standard.EmissionTexture);

            AddTexture(values, "AlbedoTexture", standard.AlbedoTexture);
            AddTexture(values, "NormalTexture", standard.NormalTexture);
            AddTexture(values, "MetallicTexture", standard.MetallicTexture);
            AddTexture(values, "RoughnessTexture", standard.RoughnessTexture);
        }
        else if (material is ShaderMaterial shader)
        {
            values["Shader"] = ShaderName(shader) ?? "";
        }

        return values;
    }

    private static void AddTexture(Dictionary<string, string> values, string key, Texture2D? texture)
    {
        if (texture is null) return;
        values[key] = string.IsNullOrEmpty(texture.ResourcePath)
            ? texture.ResourceName
            : texture.ResourcePath;
    }

    private static string DescribeTexture(Texture2D? texture)
    {
        if (texture is null) return "<none>";
        string name = string.IsNullOrEmpty(texture.ResourcePath)
            ? texture.ResourceName
            : texture.ResourcePath;
        return string.IsNullOrEmpty(name) ? "<inline>" : name;
    }

    // ── Device lifecycle ────────────────────────────────────────────────────

    public void LoseDevice()
    {
        DeviceEpoch epoch;
        lock (_lock)
        {
            _lost = true;
            epoch = _epoch;
        }

        DeviceEvent?.Invoke(new RendererDeviceEvent(RendererDeviceEventKind.Lost, epoch));
    }

    public void RecoverDevice()
    {
        DeviceEpoch epoch;
        lock (_lock)
        {
            _epoch = new DeviceEpoch(_epoch.Value + 1);
            _lost = false;
            ClearResourcesLocked();
            epoch = _epoch;
        }

        DeviceEvent?.Invoke(new RendererDeviceEvent(RendererDeviceEventKind.Recovering, epoch));
        DeviceEvent?.Invoke(new RendererDeviceEvent(RendererDeviceEventKind.Ready, epoch));
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            FailPendingRequestsLocked("The renderer has been disposed.");
            ClearResourcesLocked();
            _root.QueueFree();
        }
    }

    // ── Frame application ───────────────────────────────────────────────────

    private void ApplyFrameLocked(in RenderFrame frame)
    {
        var viewportTargets = _frameViewportTargets;
        viewportTargets.Clear();
        _currentEnvironment = frame.Environment ?? EnvironmentData.Default;
        ApplyViewsLocked(frame, viewportTargets);
        ApplySkinsLocked(frame);
        ApplyItemsLocked(frame, viewportTargets);
        ApplyParticlesLocked(frame);
        ApplyLightsLocked(frame);
        ApplyEnvironmentLocked(_currentEnvironment);
    }

    /// <summary>
    /// Re-arms the targets used by this submission. OnSubmit targets render one
    /// frame and then stop, so an idle host does not keep hidden viewports or the
    /// UI alive. Continuous targets stay on Always and are skipped here.
    /// </summary>
    private void ArmSubmittedTargetsLocked(in RenderFrame frame)
    {
        foreach (var view in frame.Views.Span)
        {
            if (view.Target is { } target)
                ArmTargetLocked(target);
        }

        if (frame.PresentTarget is { } present)
            ArmTargetLocked(present);
    }

    private void ArmTargetLocked(RenderTargetHandle handle)
    {
        if (!_targets.TryGetValue(handle.Value.Id, out var record))
            return;

        record.Viewport.RenderTargetUpdateMode =
            record.Desc.UpdatePolicy == RenderTargetUpdatePolicy.Continuous
                ? SubViewport.UpdateMode.Always
                : SubViewport.UpdateMode.Once;
    }

    private uint WorldBit(Guid worldId)
    {
        if (worldId == Guid.Empty)
            return 1u << 16;

        if (_worldBits.TryGetValue(worldId, out var bit))
            return bit;

        bit = _nextWorldBit;
        _nextWorldBit <<= 1;
        if (_nextWorldBit == 0)
            _nextWorldBit = 1u << 16;

        _worldBits[worldId] = bit;
        return bit;
    }

    private uint ViewBit(long viewId)
    {
        if (viewId <= 0)
            return 0;

        if (_viewBits.TryGetValue(viewId, out var bit))
            return bit;

        bit = _nextViewBit;
        _nextViewBit <<= 1;
        if (_nextViewBit == 0 || _nextViewBit >= (1u << 16))
            _nextViewBit = 1u << 8;

        _viewBits[viewId] = bit;
        return bit;
    }

    private uint ViewLayers(in RenderView view)
        => WorldBit(view.WorldId) | (view.LayerMask & UserLayerMask) | ViewBit(view.Id);

    private uint ItemLayers(Guid worldId, uint layerMask, long viewId = 0)
        => viewId > 0
            ? ViewBit(viewId)
            : WorldBit(worldId) | (layerMask & UserLayerMask);

    private void ApplyViewsLocked(in RenderFrame frame, Dictionary<long, SubViewport> viewportTargets)
    {
        // In XR the headset camera owns the view; snapshot cameras would fight
        // it for Current and break stereo.
        if (XREnabled)
        {
            foreach (var camera in _cameras.Values)
                if (GodotObject.IsInstanceValid(camera))
                    camera.QueueFree();
            _cameras.Clear();
            _viewports = Array.Empty<EngineViewportInfo>();
            return;
        }

        _activeCameras.Clear();
        _viewportScratch.Clear();

        foreach (var view in frame.Views.Span)
        {
            var key = (view.Id, view.Eye);
            _activeCameras.Add(key);

            if (!_cameras.TryGetValue(key, out var camera) || !GodotObject.IsInstanceValid(camera))
            {
                camera = new Camera3D { Name = $"NovaV2View_{view.Id}_{view.Eye}" };
                _root.AddChild(camera);
                _cameras[key] = camera;
            }

            Node parent = _root;
            if (view.Target is { } targetHandle)
            {
                var target = _targets[targetHandle.Value.Id];
                parent = target.Viewport;
                viewportTargets[view.Id] = target.Viewport;
            }

            if (camera.GetParent() != parent)
                camera.Reparent(parent);

            camera.GlobalTransform = GodotInterop.ViewToCameraTransform(view.View);
            camera.Near = Math.Max(0.001f, view.ProjectionMetadata.Near);
            camera.Far = Math.Max(camera.Near, view.ProjectionMetadata.Far);
            camera.Fov = Math.Clamp(view.ProjectionMetadata.FovY, 1f, 179f);
            camera.Projection = view.ProjectionMetadata.Kind == ProjectionKind.Perspective
                ? Camera3D.ProjectionType.Perspective
                : Camera3D.ProjectionType.Orthogonal;
            if (view.ProjectionMetadata.Kind == ProjectionKind.Orthographic)
            {
                camera.KeepAspect = Camera3D.KeepAspectEnum.Height;
                camera.Size = view.ProjectionMetadata.OrthoSize;
            }
            camera.CullMask = view.WorldId == Guid.Empty && view.Target is null
                ? (view.LayerMask == 0 ? uint.MaxValue : view.LayerMask)
                : ViewLayers(view);
            camera.Current = view.Target is null ? view.IsCurrentCamera : true;

            if (view.Id > 0)
            {
                _viewportScratch.Add(new EngineViewportInfo(
                    view.Id,
                    view.Viewport.X,
                    view.Viewport.Y,
                    view.Viewport.Width,
                    view.Viewport.Height,
                    true,
                    view.View,
                    view.Projection,
                    view.WorldId,
                    view.LayerMask,
                    view.CameraElementId,
                    view.Id));
            }
        }

        _viewports = _viewportScratch;

        _removeCameras.Clear();
        foreach (var key in _cameras.Keys)
        {
            if (!_activeCameras.Contains(key))
                _removeCameras.Add(key);
        }

        foreach (var key in _removeCameras)
        {
            var camera = _cameras[key];
            if (GodotObject.IsInstanceValid(camera))
                camera.QueueFree();
            _cameras.Remove(key);
        }
    }

    private void ApplySkinsLocked(in RenderFrame frame)
    {
        _activeSkins.Clear();

        foreach (var skin in frame.Skins.Span)
        {
            if (!skin.Active || skin.BoneCount <= 0)
                continue;

            _activeSkins.Add(skin.ElementId);

            if (!_skins.TryGetValue(skin.ElementId, out var record) ||
                !GodotObject.IsInstanceValid(record.Root) ||
                record.BoneCount != skin.BoneCount)
            {
                if (record is not null && GodotObject.IsInstanceValid(record.Root))
                    record.Root.QueueFree();

                record = CreateSkinNode(skin);
                _skins[skin.ElementId] = record;
            }

            record.Root.GlobalTransform = GodotInterop.ToTransform(skin.World);

            var bones = frame.BoneTransforms.Span;
            for (int bone = 0; bone < skin.BoneCount; bone++)
            {
                int index = skin.BoneStart + bone;
                if (index >= bones.Length)
                    break;

                var local = GodotInterop.ToTransform(bones[index]);
                record.Skeleton.SetBonePosePosition(bone, local.Origin);
                record.Skeleton.SetBonePoseRotation(bone, local.Basis.GetRotationQuaternion());
                record.Skeleton.SetBonePoseScale(bone, local.Basis.Scale);
            }

            // Skinning reads global poses; make this frame's pose visible to the
            // skinning pass without waiting for the next idle update.
            record.Skeleton.ForceUpdateAllBoneTransforms();
        }

        _removeSkins.Clear();
        foreach (long id in _skins.Keys)
        {
            if (!_activeSkins.Contains(id))
                _removeSkins.Add(id);
        }

        foreach (long id in _removeSkins)
        {
            var record = _skins[id];
            if (GodotObject.IsInstanceValid(record.Root))
                record.Root.QueueFree();
            _skins.Remove(id);
        }
    }

    private SkinNode CreateSkinNode(in SkinItem skin)
    {
        var root = new Node3D { Name = $"NovaV2Skin_{skin.ElementId}" };
        _root.AddChild(root);

        var skeleton = new Skeleton3D { Name = "Skeleton3D" };
        root.AddChild(skeleton);

        for (int bone = 0; bone < skin.BoneCount; bone++)
            skeleton.AddBone($"bone_{bone}");

        for (int bone = 0; bone < skin.BoneCount; bone++)
        {
            int parent = bone < skin.BoneParents.Length
                ? skin.BoneParents.Span[bone]
                : -1;
            skeleton.SetBoneParent(bone, Math.Clamp(parent, -1, skin.BoneCount - 1));
        }

        var godotSkin = new Godot.Skin();
        for (int bone = 0; bone < skin.BoneCount; bone++)
        {
            System.Numerics.Matrix4x4 inverse = bone < skin.InverseBindPoses.Length
                ? skin.InverseBindPoses.Span[bone]
                : System.Numerics.Matrix4x4.Identity;
            godotSkin.AddBind(bone, GodotInterop.ToTransform(inverse));
        }

        return new SkinNode
        {
            Root = root,
            Skeleton = skeleton,
            Skin = godotSkin,
            BoneCount = skin.BoneCount,
        };
    }

    private void ApplyItemsLocked(in RenderFrame frame, IReadOnlyDictionary<long, SubViewport> viewportTargets)
    {
        _activeItems.Clear();

        for (int i = 0; i < frame.Items.Length; i++)
        {
            var item = frame.Items.Span[i];
            if (!item.Active)
                continue;

            var key = (item.ElementId, i);
            _activeItems.Add(key);

            if (!_items.TryGetValue(key, out var node) || !GodotObject.IsInstanceValid(node.Node))
            {
                var meshInstance = new MeshInstance3D { Name = $"NovaV2Item_{item.ElementId}_{i}" };
                _root.AddChild(meshInstance);
                node = new ItemNode { Node = meshInstance };
                _items[key] = node;
            }

            SkinNode? skinNode = null;
            if (item.SkinIndex >= 0 && item.SkinIndex < frame.Skins.Length)
            {
                SkinItem skinItem = frame.Skins.Span[item.SkinIndex];
                if (_skins.TryGetValue(skinItem.ElementId, out var foundSkin))
                    skinNode = foundSkin;
            }

            bool uiItem = item.ViewId != 0 && item.WorldId == Guid.Empty;

            Node parent = _root;
            if (skinNode is not null)
                parent = skinNode.Root;
            else if (uiItem && viewportTargets.TryGetValue(item.ViewId, out var viewport))
                parent = viewport;

            if (node.Node.GetParent() != parent)
                node.Node.Reparent(parent);

            var mesh = _meshes[item.Mesh.Value.Id];
            var material = _materials[item.Material.Value.Id];

            if (!node.Initialized || node.Mesh != item.Mesh || !ReferenceEquals(node.AppliedMesh, mesh.Mesh))
            {
                node.Mesh = item.Mesh;
                node.AppliedMesh = mesh.Mesh;
                node.Node.Mesh = mesh.Mesh;
            }

            node.Material = item.Material;

            uint layers = uiItem
                ? (item.LayerMask == 0 ? uint.MaxValue : item.LayerMask)
                : ItemLayers(item.WorldId, item.LayerMask, item.ViewId);
            if (!node.Initialized || node.Layers != layers)
            {
                node.Layers = layers;
                node.Node.Layers = layers;
            }

            bool castShadow = material.Desc.CastShadows;
            if (!node.Initialized || node.CastShadow != castShadow)
            {
                node.CastShadow = castShadow;
                node.Node.CastShadow = castShadow
                    ? GeometryInstance3D.ShadowCastingSetting.On
                    : GeometryInstance3D.ShadowCastingSetting.Off;
            }

            if (skinNode is not null)
            {
                // The skin root carries the element world; the mesh sits under it
                // at identity so Godot's bone matrices and mesh share one space.
                if (!ReferenceEquals(node.Skin, skinNode))
                {
                    node.Skin = skinNode;
                    node.SkeletonPath = node.Node.GetPathTo(skinNode.Skeleton);
                    node.Node.Transform = Transform3D.Identity;
                    node.Node.Skeleton = node.SkeletonPath;
                    node.Node.Skin = skinNode.Skin;
                }
            }
            else
            {
                if (node.Skin is not null)
                {
                    node.Skin = null;
                    node.Node.Skeleton = new NodePath();
                    node.Node.Skin = null;
                    node.HasWorld = false;
                }

                if (!node.HasWorld || !node.World.Equals(item.World))
                {
                    node.World = item.World;
                    node.HasWorld = true;
                    node.Node.GlobalTransform = GodotInterop.ToTransform(item.World);
                }
            }

            if (item.OverridesIndex >= 0)
            {
                var overrides = frame.DrawOverrides.Span[item.OverridesIndex];

                // Per-draw values (albedo, UV offset/scale, emission) change every
                // frame for moving lights and tinted props. Duplicating the
                // shared Godot material for each item every frame allocated a
                // new resource per object per frame; keep one duplicate per item
                // and only reapply its values.
                if (!_overrideMaterials.TryGetValue(key, out var overrideRecord) ||
                    !ReferenceEquals(overrideRecord.Source, material.Material))
                {
                    overrideRecord = new OverrideMaterialRecord
                    {
                        Source = material.Material,
                        Material = (Material)material.Material.Duplicate(),
                    };
                    PrimeEmission(overrideRecord.Material);
                    _overrideMaterials[key] = overrideRecord;
                }

                // The descriptor of a shared material never changes once it is
                // cached (the cache key covers every field in it), so the full
                // reset only has to run when the duplicate is created or the
                // source is swapped. This used to run for every item every
                // frame: ~30 material property writes per item per frame, which
                // on mobile is a large slice of the frame budget.
                if (!overrideRecord.Primed || overrideRecord.AppliedDesc != material.Desc)
                {
                    ApplyMaterialLocked(
                        overrideRecord.Material,
                        material.Shader,
                        material.Desc,
                        material.Parameters,
                        material.Textures);
                    overrideRecord.AppliedDesc = material.Desc;
                    overrideRecord.Primed = true;
                }

                ApplyOverridesLocked(
                    overrideRecord.Material,
                    _shaders[material.Shader.Value.Id],
                    overrides.Values.Span);

                // With the reset no longer running every frame, an override slot
                // that disappears this frame has to be put back to its neutral
                // value here, or the last value sticks (an aim highlight would
                // never switch off).
                if (overrideRecord.Material is StandardMaterial3D standardOverride)
                    NeutraliseAbsentOverrides(standardOverride, overrides.Values.Span);

                if (!ReferenceEquals(node.Node.MaterialOverride, overrideRecord.Material))
                    node.Node.MaterialOverride = overrideRecord.Material;
                node.OverrideMaterial = overrideRecord.Material;
            }
            else
            {
                _overrideMaterials.Remove(key);
                if (node.OverrideMaterial is not null ||
                    !ReferenceEquals(node.Node.MaterialOverride, material.Material))
                {
                    node.OverrideMaterial = null;
                    node.Node.MaterialOverride = material.Material;
                }
            }

            node.Initialized = true;
        }

        _removeItems.Clear();
        foreach (var key in _items.Keys)
        {
            if (!_activeItems.Contains(key))
                _removeItems.Add(key);
        }

        foreach (var key in _removeItems)
        {
            var item = _items[key];
            if (GodotObject.IsInstanceValid(item.Node))
                item.Node.QueueFree();
            _items.Remove(key);
            _overrideMaterials.Remove(key);
        }
    }

    private void ApplyParticlesLocked(in RenderFrame frame)
    {
        _activeParticles.Clear();

        foreach (var particle in frame.Particles.Span)
        {
            if (!particle.Active)
                continue;

            _activeParticles.Add(particle.ElementId);

            if (!_particles.TryGetValue(particle.ElementId, out var record) ||
                !GodotObject.IsInstanceValid(record.Node))
            {
                var process = new ParticleProcessMaterial
                {
                    EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
                    ParticleFlagAlignY = false,
                };

                var quadMaterial = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                    VertexColorUseAsAlbedo = true,
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                    // Particle billboards need the particle anim mode to pick up
                    // the per-particle rotation; one frame means "no animation".
                    BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
                    ParticlesAnimHFrames = 1,
                    ParticlesAnimVFrames = 1,
                };

                var quad = new QuadMesh
                {
                    Material = quadMaterial,
                    Size = new Vector2(particle.Size, particle.Size),
                };

                var node = new GpuParticles3D
                {
                    Name = $"NovaV2Particles_{particle.ElementId}",
                    ProcessMaterial = process,
                    DrawPass1 = quad,
                    // GPU particles simulate at a fixed rate by default (30 Hz);
                    // 0 makes them tick every rendered frame instead.
                    FixedFps = 0,
                    Interpolate = true,
                    Explosiveness = 0f,
                    Randomness = 0.5f,
                    // The default 4 m box culls emitters that emit further out.
                    VisibilityAabb = new Aabb(
                        new Vector3(-64f, -64f, -64f),
                        new Vector3(128f, 128f, 128f)),
                };

                _root.AddChild(node);
                record = new ParticleNode
                {
                    Node = node,
                    Process = process,
                    Quad = quad,
                    Size = particle.Size,
                };
                _particles[particle.ElementId] = record;
            }

            if (Math.Abs(record.Size - particle.Size) > 0.0001f)
            {
                record.Size = particle.Size;
                record.Quad.Size = new Vector2(particle.Size, particle.Size);
            }

            record.Node.GlobalTransform = GodotInterop.ToTransform(particle.World);
            record.Node.Layers = ItemLayers(particle.WorldId, particle.LayerMask);
            record.Node.Amount = Math.Max(1, particle.Amount);
            record.Node.Lifetime = Math.Max(0.01f, particle.Lifetime);
            record.Node.OneShot = particle.OneShot;
            record.Node.Emitting = particle.Emitting;

            var processMaterial = record.Process;
            processMaterial.EmissionShape = particle.EmissionRadius > 0f
                ? ParticleProcessMaterial.EmissionShapeEnum.Sphere
                : ParticleProcessMaterial.EmissionShapeEnum.Point;
            processMaterial.EmissionSphereRadius = Math.Max(0.0001f, particle.EmissionRadius);
            processMaterial.Direction = particle.Direction.LengthSquared() > 0.000001f
                ? new Vector3(
                    particle.Direction.X,
                    particle.Direction.Y,
                    particle.Direction.Z).Normalized()
                : Vector3.Up;
            processMaterial.Spread = Math.Clamp(particle.Spread, 0f, 180f);
            processMaterial.InitialVelocityMin = Math.Max(0f, particle.SpeedMin);
            processMaterial.InitialVelocityMax = Math.Max(particle.SpeedMin, particle.SpeedMax);
            processMaterial.Gravity = new Vector3(0f, -particle.Gravity, 0f);
            processMaterial.Color = GodotInterop.ToGodotColor(particle.Color);
        }

        _removeParticles.Clear();
        foreach (var id in _particles.Keys)
        {
            if (!_activeParticles.Contains(id))
                _removeParticles.Add(id);
        }

        foreach (var id in _removeParticles)
        {
            var record = _particles[id];
            if (GodotObject.IsInstanceValid(record.Node))
                record.Node.QueueFree();
            _particles.Remove(id);
        }
    }

    private void ApplyLightsLocked(in RenderFrame frame)
    {
        _activeLights.Clear();

        foreach (var light in frame.Lights.Span)
        {
            if (!light.Active)
                continue;

            _activeLights.Add(light.ElementId);

            _lights.TryGetValue(light.ElementId, out var node);
            if (node is not null && (!GodotObject.IsInstanceValid(node) || !MatchesLightKind(node, light.Kind)))
            {
                if (GodotObject.IsInstanceValid(node))
                    node.QueueFree();
                _lights.Remove(light.ElementId);
                node = null;
            }

            if (node is null)
            {
                node = light.Kind switch
                {
                    LightKind.Directional => new DirectionalLight3D(),
                    LightKind.Spot => new SpotLight3D(),
                    _ => new OmniLight3D(),
                };
                node.Name = $"NovaV2Light_{light.ElementId}";
                _root.AddChild(node);
                _lights[light.ElementId] = node;
            }

            node.GlobalTransform = GodotInterop.ToTransform(light.World);
            node.LightColor = GodotInterop.ToGodotColor(light.Color);
            node.LightEnergy = light.Intensity;

            var shadows = _currentEnvironment.Shadows;
            node.ShadowEnabled = light.CastShadows && shadows.Enabled;
            node.ShadowBias = shadows.Bias;
            node.ShadowNormalBias = shadows.NormalBias;
            node.ShadowOpacity = shadows.Opacity;
            node.LightCullMask = ItemLayers(light.WorldId, light.LayerMask);

            switch (node)
            {
                case OmniLight3D omni:
                    omni.OmniRange = light.Range;
                    break;
                case SpotLight3D spot:
                    spot.SpotRange = light.Range;
                    spot.SpotAngle = light.OuterCone;
                    spot.SpotAngleAttenuation = light.OuterCone > 0f
                        ? Math.Clamp(1f - (light.InnerCone / light.OuterCone), 0f, 1f)
                        : 0.5f;
                    break;
                case DirectionalLight3D directional:
                    // A single orthographic split keeps the depth comparison stable
                    // on scene-scale receivers; the default PSSM splits degenerate
                    // when the camera's far plane is large, which shows up as the
                    // whole floor reading shadowed. Distance comes from the
                    // environment so a game can trade range for sharpness.
                    directional.DirectionalShadowMode = DirectionalLight3D.ShadowMode.Orthogonal;
                    directional.DirectionalShadowMaxDistance = shadows.Distance;
                    break;
            }
        }

        _removeLights.Clear();
        foreach (var id in _lights.Keys)
        {
            if (!_activeLights.Contains(id))
                _removeLights.Add(id);
        }

        foreach (var id in _removeLights)
        {
            var node = _lights[id];
            if (GodotObject.IsInstanceValid(node))
                node.QueueFree();
            _lights.Remove(id);
        }
    }

    private void ApplyEnvironmentLocked(EnvironmentData data)
    {
        // A host may replace the viewport's World3D environment after this
        // renderer is constructed: NovaV2Runtime seeds the UI backdrop there.
        // This renderer owns the frame environment, so take the slot back.
        // Without this every field below is written to a resource the viewport
        // no longer renders, and a scene's EnvironmentComponent has no effect.
        if (_root.GetWorld3D() is { } world && !ReferenceEquals(world.Environment, _environment))
            world.Environment = _environment;

        // The environment is a value record and rarely changes. Setting every
        // Godot environment property every rendered frame was measurable on
        // mobile, especially in XR where a frame is submitted continuously.
        if (_appliedEnvironment is { } applied && applied.Equals(data))
            return;

        _appliedEnvironment = data;
        var sky = data.Sky;

        if (sky.SkyboxEnabled && sky.Skybox is { } skyboxHandle)
        {
            var texture = _textures[skyboxHandle.Value.Id].Texture;
            _panoramaSky ??= new PanoramaSkyMaterial();
            _panoramaSky.Panorama = texture;
            _panoramaSky.EnergyMultiplier = Math.Max(0f, sky.Energy);

            _sky ??= new Sky();
            _sky.SkyMaterial = _panoramaSky;
            _environment.BackgroundMode = GodotEnvironment.BGMode.Sky;
            _environment.Sky = _sky;
        }
        else
        {
            _environment.BackgroundMode = GodotEnvironment.BGMode.Color;
            _environment.BackgroundColor = GodotInterop.ToGodotColor(sky.Color);
            _environment.BackgroundEnergyMultiplier = Math.Max(0f, sky.Energy);
        }

        _environment.SkyRotation = new Basis(new Godot.Quaternion(
            sky.SkyboxRotation.X,
            sky.SkyboxRotation.Y,
            sky.SkyboxRotation.Z,
            sky.SkyboxRotation.W)).GetEuler();

        _environment.AmbientLightSource = GodotEnvironment.AmbientSource.Color;
        _environment.AmbientLightColor = GodotInterop.ToGodotColor(data.Ambient.Color);
        _environment.AmbientLightEnergy = Math.Max(0f, data.Ambient.Intensity);

        ApplyFogLocked(data.Fog);

        _environment.TonemapMode = data.Tonemap.Mode switch
        {
            TonemapMode.Linear => GodotEnvironment.ToneMapper.Linear,
            TonemapMode.Reinhard => GodotEnvironment.ToneMapper.Reinhardt,
            TonemapMode.Filmic => GodotEnvironment.ToneMapper.Filmic,
            TonemapMode.Aces => GodotEnvironment.ToneMapper.Aces,
            TonemapMode.Agx => GodotEnvironment.ToneMapper.Agx,
            _ => GodotEnvironment.ToneMapper.Filmic,
        };
        _environment.TonemapWhite = Math.Max(0.01f, data.Tonemap.White);
        _environment.TonemapExposure = data.Tonemap.Exposure;
        _environment.AdjustmentEnabled = true;
        _environment.AdjustmentBrightness = data.Tonemap.Brightness;
        _environment.AdjustmentContrast = data.Tonemap.Contrast;
        _environment.AdjustmentSaturation = data.Tonemap.Saturation;

        _environment.GlowEnabled = data.Bloom.Mode != BloomMode.Disabled;
        _environment.GlowIntensity = Math.Max(0f, data.Bloom.Intensity);
        _environment.GlowHdrThreshold = Math.Max(0f, data.Bloom.Threshold);
        _environment.GlowHdrScale = Math.Max(0f, data.Bloom.SoftThreshold);
        _environment.GlowBlendMode = data.Bloom.Mode switch
        {
            BloomMode.Additive => GodotEnvironment.GlowBlendModeEnum.Additive,
            BloomMode.Screen => GodotEnvironment.GlowBlendModeEnum.Screen,
            _ => GodotEnvironment.GlowBlendModeEnum.Mix,
        };

        _environment.SsaoEnabled = data.Ssao.Enabled;
        _environment.SsaoIntensity = data.Ssao.Intensity;
        _environment.SsaoRadius = data.Ssao.Radius;
        _environment.SsaoPower = data.Ssao.Power;

        _environment.SsilEnabled = data.Ssil.Enabled;
        _environment.SsilIntensity = data.Ssil.GiIntensity;
        _environment.SsilRadius = data.Ssil.Radius;
        _environment.SsrEnabled = data.Ssr.Enabled;
    }

    private void ApplyFogLocked(FogSettings fog)
    {
        _environment.FogEnabled = fog.Mode != FogMode.None;
        _environment.FogLightColor = GodotInterop.ToGodotColor(fog.Color);
        _environment.FogSkyAffect = Math.Clamp(fog.SkyAffect, 0f, 1f);

        switch (fog.Mode)
        {
            case FogMode.Linear:
                _environment.FogMode = GodotEnvironment.FogModeEnum.Depth;
                _environment.FogDepthBegin = Math.Max(0f, fog.Start);
                _environment.FogDepthEnd = Math.Max(_environment.FogDepthBegin, fog.End);
                _environment.FogDensity = Math.Max(0f, fog.Density);
                break;
            case FogMode.Exponential:
            case FogMode.ExponentialSquared:
                _environment.FogMode = GodotEnvironment.FogModeEnum.Exponential;
                _environment.FogDensity = Math.Max(0f, fog.Mode == FogMode.ExponentialSquared
                    ? fog.Density * fog.Density
                    : fog.Density);
                break;
            default:
                _environment.FogDensity = 0f;
                break;
        }

        _environment.VolumetricFogEnabled = fog.VolumetricEnabled;
        _environment.VolumetricFogAlbedo = GodotInterop.ToGodotColor(fog.Color);
        _environment.VolumetricFogDensity = Math.Max(0f, fog.VolumetricDensity);
        _environment.VolumetricFogAnisotropy = Math.Clamp(fog.VolumetricAnisotropy, -1f, 1f);
        _environment.VolumetricFogLength = Math.Max(0f, fog.VolumetricLength);
        _environment.VolumetricFogSkyAffect = Math.Clamp(fog.VolumetricSkyAffect, 0f, 1f);
    }

    // ── Materials ───────────────────────────────────────────────────────────

    private void ApplyMaterialLocked(
        Material material,
        ShaderHandle shader,
        in MaterialDesc desc,
        ReadOnlySpan<MaterialValue> parameters,
        ReadOnlySpan<MaterialTextureBinding> textures)
    {
        var shaderRecord = _shaders[shader.Value.Id];
        if (shaderRecord.IsCustom)
        {
            ApplyCustomMaterialLocked((ShaderMaterial)material, shaderRecord, desc, parameters, textures);
            return;
        }

        ApplyStandardMaterialLocked((StandardMaterial3D)material, shaderRecord, desc, parameters, textures);
    }

    private void ApplyStandardMaterialLocked(
        StandardMaterial3D material,
        ShaderRecord shaderRecord,
        in MaterialDesc desc,
        ReadOnlySpan<MaterialValue> parameters,
        ReadOnlySpan<MaterialTextureBinding> textures)
    {
        bool lit = desc.Lit && shaderRecord.Program.BuiltIn != BuiltInShader.Unlit;

        // Emission is sticky on a material once it has been bound. Turning
        // EmissionEnabled/EmissionTexture off and on again rebuilds the Godot
        // shader variant, and the PowerVR on the Pixel 10 then draws garbage
        // from the freshly bound emission sampler for a frame or two (the
        // rainbow crate). Keeping the variant alive and switching the tint off
        // by zeroing the energy renders the same without ever toggling.
        bool keepEmission = material.EmissionEnabled && material.EmissionTexture is not null;

        material.AlbedoColor = Colors.White;
        material.Metallic = 0f;
        material.Roughness = 1f;
        material.EmissionEnabled = keepEmission;
        material.Emission = Colors.Black;
        material.EmissionEnergyMultiplier = 0f;
        if (keepEmission)
            material.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply;
        material.AOEnabled = false;
        material.MetallicSpecular = 0.5f;
        material.NormalScale = 1f;
        material.AlphaScissorThreshold = 0.5f;
        material.Uv1Offset = Godot.Vector3.Zero;
        material.Uv1Scale = Godot.Vector3.One;
        material.Uv1Triplanar = false;
        material.Uv1WorldTriplanar = false;
        material.Uv1TriplanarSharpness = 1f;
        material.AlbedoTexture = null;
        material.AlbedoTextureForceSrgb = false;
        material.NormalTexture = null;
        material.MetallicTexture = null;
        material.RoughnessTexture = null;
        // glTF packs metallic/roughness into blue/green; reset with the textures
        // so a reused material record can never keep a stale channel.
        material.MetallicTextureChannel = BaseMaterial3D.TextureChannel.Blue;
        material.RoughnessTextureChannel = BaseMaterial3D.TextureChannel.Green;
        material.AOTexture = null;
        material.EmissionTexture = keepEmission ? WhiteTexture : null;

        material.ShadingMode = lit
            ? BaseMaterial3D.ShadingModeEnum.PerPixel
            : BaseMaterial3D.ShadingModeEnum.Unshaded;

        material.CullMode = desc.Cull switch
        {
            CullMode.Front => BaseMaterial3D.CullModeEnum.Front,
            CullMode.None => BaseMaterial3D.CullModeEnum.Disabled,
            _ => BaseMaterial3D.CullModeEnum.Back,
        };

        material.Transparency = desc.Blend switch
        {
            BlendMode.Opaque => BaseMaterial3D.TransparencyEnum.Disabled,
            BlendMode.Cutout => BaseMaterial3D.TransparencyEnum.AlphaScissor,
            _ => BaseMaterial3D.TransparencyEnum.Alpha,
        };
        material.BlendMode = desc.Blend switch
        {
            BlendMode.Additive => BaseMaterial3D.BlendModeEnum.Add,
            BlendMode.Multiply => BaseMaterial3D.BlendModeEnum.Mul,
            _ => BaseMaterial3D.BlendModeEnum.Mix,
        };

        material.NoDepthTest = !desc.DepthTest;
        material.DepthDrawMode = desc.DepthWrite
            ? BaseMaterial3D.DepthDrawModeEnum.OpaqueOnly
            : BaseMaterial3D.DepthDrawModeEnum.Disabled;
        material.DisableReceiveShadows = !desc.ReceiveShadows;
        material.VertexColorUseAsAlbedo = desc.VertexColors;
        material.BillboardMode = desc.Billboard switch
        {
            BillboardMode.Enabled => BaseMaterial3D.BillboardModeEnum.Enabled,
            BillboardMode.YAxis => BaseMaterial3D.BillboardModeEnum.FixedY,
            _ => BaseMaterial3D.BillboardModeEnum.Disabled,
        };
        material.BillboardKeepScale = false;

        for (int index = 0; index < parameters.Length; index++)
            ApplyMaterialValueLocked(material, index, parameters[index]);

        foreach (var binding in textures)
            ApplyTextureSlotLocked(material, binding.Slot, binding.Texture);
    }

    private void ApplyCustomMaterialLocked(
        ShaderMaterial material,
        ShaderRecord shaderRecord,
        in MaterialDesc desc,
        ReadOnlySpan<MaterialValue> parameters,
        ReadOnlySpan<MaterialTextureBinding> textures)
    {
        var reflection = shaderRecord.Program.Reflection;
        if (reflection is null)
            return;

        for (int index = 0; index < parameters.Length; index++)
        {
            var value = parameters[index];
            if (value.Kind == MaterialValueKind.None)
                continue;

            var parameter = FindParameter(reflection, index);
            if (parameter is null)
                continue;

            if (value.Kind == MaterialValueKind.Texture)
            {
                ApplyCustomTextureLocked(material, reflection, index, value.TextureValue);
                continue;
            }

            if (TryToVariant(value, out var variant))
                material.SetShaderParameter(parameter.Value.Name, variant);
        }

        foreach (var binding in textures)
            ApplyCustomTextureSlotLocked(material, reflection, binding.Slot, binding.Texture);
    }

    private void ApplyCustomOverridesLocked(
        ShaderMaterial material,
        ShaderRecord shaderRecord,
        ReadOnlySpan<DrawOverride> overrides)
    {
        var reflection = shaderRecord.Program.Reflection;
        if (reflection is null)
            return;

        foreach (var item in overrides)
        {
            var parameter = FindParameter(reflection, item.ParameterIndex);
            if (parameter is null)
                continue;

            if (item.Value.Kind == MaterialValueKind.Texture)
            {
                ApplyCustomTextureLocked(material, reflection, item.ParameterIndex, item.Value.TextureValue);
                continue;
            }

            if (TryToVariant(item.Value, out var variant))
                material.SetShaderParameter(parameter.Value.Name, variant);
        }
    }

    private void ApplyCustomTextureSlotLocked(
        ShaderMaterial material,
        ShaderReflection reflection,
        int slot,
        TextureHandle texture)
    {
        if (!texture.IsValid)
            return;

        var binding = FindTextureSlot(reflection, slot);
        if (binding is null)
            return;

        material.SetShaderParameter(binding.Value.Name, _textures[texture.Value.Id].Texture);
    }

    private void ApplyCustomTextureLocked(
        ShaderMaterial material,
        ShaderReflection reflection,
        int index,
        TextureHandle texture)
    {
        if (!texture.IsValid)
            return;

        var parameter = FindParameter(reflection, index);
        if (parameter is null)
            return;

        material.SetShaderParameter(parameter.Value.Name, _textures[texture.Value.Id].Texture);
    }

    private static ShaderParameter? FindParameter(ShaderReflection reflection, int index)
    {
        foreach (var parameter in reflection.Parameters)
        {
            if (parameter.Index == index)
                return parameter;
        }
        return null;
    }

    private static ShaderTextureSlot? FindTextureSlot(ShaderReflection reflection, int slot)
    {
        foreach (var texture in reflection.Textures)
        {
            if (texture.Slot == slot)
                return texture;
        }
        return null;
    }

    private static bool TryToVariant(in MaterialValue value, out Variant variant)
    {
        switch (value.Kind)
        {
            case MaterialValueKind.Float:
                variant = value.FloatValue;
                return true;
            case MaterialValueKind.Int:
                variant = value.IntValue;
                return true;
            case MaterialValueKind.Bool:
                variant = value.BoolValue;
                return true;
            case MaterialValueKind.Vector2:
                variant = new Godot.Vector2(value.Vector2Value.X, value.Vector2Value.Y);
                return true;
            case MaterialValueKind.Vector3:
                variant = new Godot.Vector3(value.Vector3Value.X, value.Vector3Value.Y, value.Vector3Value.Z);
                return true;
            case MaterialValueKind.Vector4:
                variant = new Godot.Vector4(
                    value.Vector4Value.X,
                    value.Vector4Value.Y,
                    value.Vector4Value.Z,
                    value.Vector4Value.W);
                return true;
            case MaterialValueKind.Matrix4x4:
                variant = new Projection(
                    value.MatrixValue.M11, value.MatrixValue.M12, value.MatrixValue.M13, value.MatrixValue.M14,
                    value.MatrixValue.M21, value.MatrixValue.M22, value.MatrixValue.M23, value.MatrixValue.M24,
                    value.MatrixValue.M31, value.MatrixValue.M32, value.MatrixValue.M33, value.MatrixValue.M34,
                    value.MatrixValue.M41, value.MatrixValue.M42, value.MatrixValue.M43, value.MatrixValue.M44);
                return true;
            default:
                variant = default;
                return false;
        }
    }

    /// <summary>
    /// A 1x1 white texture used when emission is enabled without an emission
    /// map. Some mobile drivers sample an unbound emission sampler and return
    /// garbage (the rainbow face); binding white keeps the emission uniform.
    /// </summary>
    private static Texture2D WhiteTexture
    {
        get
        {
            if (_whiteTexture is null || !GodotObject.IsInstanceValid(_whiteTexture))
            {
                var image = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8);
                image.Fill(Colors.White);

                _whiteTexture = ImageTexture.CreateFromImage(image);
            }

            return _whiteTexture;
        }
    }

    /// <summary>
    /// Give a fresh per-item override material its emission state up front:
    /// white sampler bound, Multiply, energy 0 (off). The first highlight of a
    /// session then only changes colour and energy instead of building the
    /// emission variant for the first time, which is what the Pixel 10's
    /// PowerVR draws as the rainbow face. Grabbable props cannot be told apart
    /// at material creation - MaterialDesc carries no gameplay role - so this
    /// covers the one kind of material that can ever take an emission override.
    /// </summary>
    private static void PrimeEmission(Material material)
    {
        if (material is not StandardMaterial3D standard)
            return;

        standard.EmissionEnabled = true;
        standard.EmissionTexture = WhiteTexture;
        standard.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply;
        standard.Emission = Colors.Black;
        standard.EmissionEnergyMultiplier = 0f;
    }

    /// <summary>
    /// Puts every per-draw slot this frame did not carry back to the value the
    /// material descriptor would give it. The full material reset used to do
    /// this every frame; now it only runs when a duplicate is created, so a
    /// slot that disappears has to be neutralised here or its last value sticks
    /// (an aim highlight would never switch off after looking away).
    /// </summary>
    private static void NeutraliseAbsentOverrides(StandardMaterial3D material, ReadOnlySpan<DrawOverride> overrides)
    {
        bool albedo = false, uvOffset = false, uvScale = false;
        bool emissive = false, emissiveEnergy = false;
        bool occlusion = false, specular = false, normalScale = false, alphaCutoff = false;
        bool triplanar = false, triplanarWorld = false, triplanarSharpness = false;

        foreach (var item in overrides)
        {
            switch (item.ParameterIndex)
            {
                case BuiltInMaterialParameters.Albedo: albedo = true; break;
                case BuiltInMaterialParameters.UvOffset: uvOffset = true; break;
                case BuiltInMaterialParameters.UvScale: uvScale = true; break;
                case BuiltInMaterialParameters.Emissive: emissive = true; break;
                case BuiltInMaterialParameters.EmissiveEnergy: emissiveEnergy = true; break;
                case BuiltInMaterialParameters.AmbientOcclusion: occlusion = true; break;
                case BuiltInMaterialParameters.Specular: specular = true; break;
                case BuiltInMaterialParameters.NormalScale: normalScale = true; break;
                case BuiltInMaterialParameters.AlphaCutoff: alphaCutoff = true; break;
                case BuiltInMaterialParameters.Triplanar: triplanar = true; break;
                case BuiltInMaterialParameters.TriplanarWorld: triplanarWorld = true; break;
                case BuiltInMaterialParameters.TriplanarSharpness: triplanarSharpness = true; break;
            }
        }

        if (!albedo)
            material.AlbedoColor = Colors.White;
        if (!uvOffset)
            material.Uv1Offset = Godot.Vector3.Zero;
        if (!uvScale)
            material.Uv1Scale = Godot.Vector3.One;
        // Emission stays enabled on purpose (sticky variant); zero is "off".
        if (!emissive || !emissiveEnergy)
            material.EmissionEnergyMultiplier = 0f;
        if (!occlusion)
            material.AOEnabled = false;
        if (!specular)
            material.MetallicSpecular = 0.5f;
        if (!normalScale)
            material.NormalScale = 1f;
        if (!alphaCutoff)
            material.AlphaScissorThreshold = 0.5f;
        if (!triplanar)
            material.Uv1Triplanar = false;
        if (!triplanarWorld)
            material.Uv1WorldTriplanar = false;
        if (!triplanarSharpness)
            material.Uv1TriplanarSharpness = 1f;
    }

    private void ApplyMaterialValueLocked(StandardMaterial3D material, int index, in MaterialValue value)
    {
        if (value.Kind == MaterialValueKind.None)
            return;

        if (value.Kind == MaterialValueKind.Texture)
        {
            ApplyTextureSlotLocked(material, index, value.TextureValue);
            return;
        }

        switch (index)
        {
            case BuiltInMaterialParameters.Albedo:
                if (value.Kind == MaterialValueKind.Vector4)
                    material.AlbedoColor = GodotInterop.ToGodotColor(value.Vector4Value);
                else if (value.Kind == MaterialValueKind.Vector3)
                    material.AlbedoColor = GodotInterop.ToGodotColor(value.Vector3Value);
                break;
            case BuiltInMaterialParameters.Metallic:
                if (value.Kind == MaterialValueKind.Float)
                    material.Metallic = Math.Clamp(value.FloatValue, 0f, 1f);
                break;
            case BuiltInMaterialParameters.Roughness:
                if (value.Kind == MaterialValueKind.Float)
                    material.Roughness = Math.Clamp(value.FloatValue, 0f, 1f);
                break;
            case BuiltInMaterialParameters.Emissive:
                if (value.Kind is MaterialValueKind.Vector3 or MaterialValueKind.Vector4)
                {
                    material.EmissionEnabled = true;
                    // Always keep a sampler bound: an unbound emission sampler is
                    // what the Pixel 10's PowerVR turns into garbage.
                    material.EmissionTexture ??= WhiteTexture;
                    // Multiply, not Add: Add is only correct when the tint is the
                    // highlight itself; Multiply keeps the surface's own albedo
                    // in the result and is the operator this experiment pins.
                    material.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply;
                    material.Emission = value.Kind == MaterialValueKind.Vector4
                        ? GodotInterop.ToGodotColor(value.Vector4Value)
                        : GodotInterop.ToGodotColor(value.Vector3Value);
                }
                break;
            case BuiltInMaterialParameters.EmissiveEnergy:
                if (value.Kind == MaterialValueKind.Float)
                    material.EmissionEnergyMultiplier = Math.Max(0f, value.FloatValue);
                break;
            case BuiltInMaterialParameters.AmbientOcclusion:
                if (value.Kind == MaterialValueKind.Float)
                    material.AOEnabled = value.FloatValue > 0f;
                break;
            case BuiltInMaterialParameters.Specular:
                if (value.Kind == MaterialValueKind.Float)
                    material.MetallicSpecular = Math.Clamp(value.FloatValue, 0f, 1f);
                break;
            case BuiltInMaterialParameters.NormalScale:
                if (value.Kind == MaterialValueKind.Float)
                    material.NormalScale = Math.Max(0f, value.FloatValue);
                break;
            case BuiltInMaterialParameters.AlphaCutoff:
                if (value.Kind == MaterialValueKind.Float)
                    material.AlphaScissorThreshold = Math.Clamp(value.FloatValue, 0f, 1f);
                break;
            case BuiltInMaterialParameters.UvOffset:
                if (value.Kind == MaterialValueKind.Vector2)
                    material.Uv1Offset = new Godot.Vector3(value.Vector2Value.X, value.Vector2Value.Y, 0f);
                break;
            case BuiltInMaterialParameters.UvScale:
                if (value.Kind == MaterialValueKind.Vector2)
                    material.Uv1Scale = new Godot.Vector3(value.Vector2Value.X, value.Vector2Value.Y, 1f);
                break;
            case BuiltInMaterialParameters.Triplanar:
                if (value.Kind == MaterialValueKind.Float)
                    material.Uv1Triplanar = value.FloatValue > 0f;
                break;
            case BuiltInMaterialParameters.TriplanarWorld:
                if (value.Kind == MaterialValueKind.Float)
                    material.Uv1WorldTriplanar = value.FloatValue > 0f;
                break;
            case BuiltInMaterialParameters.TriplanarSharpness:
                if (value.Kind == MaterialValueKind.Float)
                    material.Uv1TriplanarSharpness = Math.Clamp(value.FloatValue, 0f, 150f);
                break;
        }
    }

    private void ApplyTextureSlotLocked(StandardMaterial3D material, int slot, TextureHandle texture)
    {
        if (!texture.IsValid)
            return;

        var record = _textures[texture.Value.Id];
        switch (slot)
        {
            case BuiltInTextureSlots.Albedo:
                material.AlbedoTexture = record.Texture;
                material.AlbedoTextureForceSrgb = record.ColorSpace == TextureColorSpace.Srgb;
                break;
            case BuiltInTextureSlots.Normal:
                material.NormalTexture = record.Texture;
                break;
            case BuiltInTextureSlots.Metallic:
                material.MetallicTexture = record.Texture;
                // glTF packs metallic into the blue channel; Godot defaults to red.
                material.MetallicTextureChannel = BaseMaterial3D.TextureChannel.Blue;
                break;
            case BuiltInTextureSlots.Roughness:
                material.RoughnessTexture = record.Texture;
                // glTF packs roughness into the green channel; Godot defaults to red.
                material.RoughnessTextureChannel = BaseMaterial3D.TextureChannel.Green;
                break;
            case BuiltInTextureSlots.Occlusion:
                material.AOEnabled = true;
                material.AOTexture = record.Texture;
                break;
            case BuiltInTextureSlots.Emission:
                material.EmissionEnabled = true;
                material.EmissionTexture = record.Texture;
                break;
        }
    }

    private void ApplyOverridesLocked(
        Material material,
        ShaderRecord shaderRecord,
        ReadOnlySpan<DrawOverride> overrides)
    {
        if (shaderRecord.IsCustom)
        {
            ApplyCustomOverridesLocked((ShaderMaterial)material, shaderRecord, overrides);
            return;
        }

        foreach (var item in overrides)
            ApplyMaterialValueLocked((StandardMaterial3D)material, item.ParameterIndex, item.Value);
    }

    // ── Texture helpers ─────────────────────────────────────────────────────

    private Texture2D BuildTextureLocked(in TextureData data)
    {
        Image? image = GodotInterop.ToImage(data);
        if (image is null)
        {
            RejectLocked(
                $"NovaV2 v1 cannot realize texture {data.Dimension}/{data.Format} " +
                $"({data.Width}x{data.Height}).");
        }

        return ImageTexture.CreateFromImage(image);
    }

    private void RefreshMaterialsUsingTextureLocked(uint textureId)
    {
        foreach (var material in _materials.Values)
        {
            if (!MaterialUsesTexture(material, textureId))
                continue;

            ApplyMaterialLocked(
                material.Material,
                material.Shader,
                material.Desc,
                material.Parameters,
                material.Textures);

            // Per-item duplicates copy the shared material once. If the shared
            // material's texture contents changed in place, the duplicates have
            // to be re-applied on their next frame, otherwise the reset guard
            // keeps them on the old binding.
            foreach (var record in _overrideMaterials.Values)
                record.Primed = false;
        }
    }

    private static bool MaterialUsesTexture(MaterialRecord material, uint textureId)
    {
        foreach (var binding in material.Textures)
        {
            if (binding.Texture.Value.Id == textureId)
                return true;
        }

        foreach (var parameter in material.Parameters)
        {
            if (parameter.Kind == MaterialValueKind.Texture &&
                parameter.TextureValue.Value.Id == textureId)
                return true;
        }

        return false;
    }

    // ── Validation helpers ──────────────────────────────────────────────────

    private static bool MatchesLightKind(Light3D node, LightKind kind) => kind switch
    {
        LightKind.Directional => node is DirectionalLight3D,
        LightKind.Spot => node is SpotLight3D,
        _ => node is OmniLight3D,
    };

    private void ValidateFrameLocked(in RenderFrame frame)
    {
        foreach (var view in frame.Views.Span)
        {
            if (view.Target is { } target)
                RequireLocked(target.Value, ResourceKind.RenderTarget);
        }

        if (frame.PresentTarget is { } present)
            RequireLocked(present.Value, ResourceKind.RenderTarget);

        foreach (var item in frame.Items.Span)
        {
            RequireLocked(item.Mesh.Value, ResourceKind.Mesh);
            RequireLocked(item.Material.Value, ResourceKind.Material);

            if (item.OverridesIndex < -1 || item.OverridesIndex >= frame.DrawOverrides.Length)
            {
                RejectLocked(
                    $"Draw item for element {item.ElementId} has overrides index " +
                    $"{item.OverridesIndex} outside the frame's {frame.DrawOverrides.Length} override tables.");
            }

            if (item.OverridesIndex >= 0)
            {
                foreach (var value in frame.DrawOverrides.Span[item.OverridesIndex].Values.Span)
                {
                    if (value.Value.Kind == MaterialValueKind.Texture)
                        RequireLocked(value.Value.TextureValue.Value, ResourceKind.Texture);
                }
            }
        }

        if ((frame.Environment ?? EnvironmentData.Default).Sky.Skybox is { } skybox)
            RequireLocked(skybox.Value, ResourceKind.Texture);
    }

    private ResourceHandle NewHandleLocked() => new(++_nextId, 1, _epoch);

    private void RequireAvailableLocked()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(NovaV2Renderer));
        if (_lost) throw new RendererContractException("The renderer device is lost; no new work is accepted.");
    }

    private void RequireLocked(ResourceHandle handle, ResourceKind kind)
    {
        if (TryValidateLocked(handle, kind, out var error)) return;
        RejectLocked(error);
    }

    private bool TryValidateLocked(ResourceHandle handle, ResourceKind kind, out string error)
    {
        if (handle.Id == 0)
        {
            error = $"{kind} handle is empty.";
            return false;
        }

        if (handle.Epoch != _epoch)
        {
            error = $"{kind} {handle} belongs to {handle.Epoch}, current epoch is {_epoch}.";
            return false;
        }

        bool exists = kind switch
        {
            ResourceKind.Mesh => _meshes.TryGetValue(handle.Id, out var mesh) && mesh.Handle.Generation == handle.Generation,
            ResourceKind.Texture => _textures.TryGetValue(handle.Id, out var texture) && texture.Handle.Generation == handle.Generation,
            ResourceKind.Shader => _shaders.TryGetValue(handle.Id, out var shader) && shader.Handle.Generation == handle.Generation,
            ResourceKind.Material => _materials.TryGetValue(handle.Id, out var material) && material.Handle.Generation == handle.Generation,
            ResourceKind.RenderTarget => _targets.TryGetValue(handle.Id, out var target) && target.Handle.Generation == handle.Generation,
            _ => false,
        };

        if (!exists)
        {
            error = $"{kind} {handle} is stale or unknown.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private void ValidateMaterialBindingsLocked(
        MaterialValue[] parameters,
        MaterialTextureBinding[] textures)
    {
        foreach (var binding in textures)
            RequireLocked(binding.Texture.Value, ResourceKind.Texture);

        foreach (var parameter in parameters)
        {
            if (parameter.Kind == MaterialValueKind.Texture)
                RequireLocked(parameter.TextureValue.Value, ResourceKind.Texture);
        }
    }

    private bool IsTextureReferencedLocked(uint textureId)
    {
        foreach (var material in _materials.Values)
        {
            if (MaterialUsesTexture(material, textureId))
                return true;
        }

        return false;
    }

    private void RejectLocked(string message)
    {
        _diagnostics.Add(message);
        throw new RendererContractException(message);
    }

    private void ClearResourcesLocked()
    {
        foreach (var item in _items.Values)
        {
            if (GodotObject.IsInstanceValid(item.Node))
                item.Node.QueueFree();
        }
        _items.Clear();
        _overrideMaterials.Clear();
        _appliedEnvironment = null;

        foreach (var camera in _cameras.Values)
        {
            if (GodotObject.IsInstanceValid(camera))
                camera.QueueFree();
        }
        _cameras.Clear();

        foreach (var light in _lights.Values)
        {
            if (GodotObject.IsInstanceValid(light))
                light.QueueFree();
        }
        _lights.Clear();

        foreach (var record in _particles.Values)
        {
            if (GodotObject.IsInstanceValid(record.Node))
                record.Node.QueueFree();
        }
        _particles.Clear();

        foreach (var record in _skins.Values)
        {
            if (GodotObject.IsInstanceValid(record.Root))
                record.Root.QueueFree();
        }
        _skins.Clear();

        foreach (var target in _targets.Values)
        {
            if (GodotObject.IsInstanceValid(target.Viewport))
                target.Viewport.QueueFree();
        }

        foreach (var presented in _presentedTargets.Values)
        {
            if (GodotObject.IsInstanceValid(presented))
                presented.QueueFree();
        }
        _presentedTargets.Clear();

        _environment.Sky = null;
        _panoramaSky = null;
        _sky = null;

        _meshes.Clear();
        _textures.Clear();
        _shaders.Clear();
        _materials.Clear();
        _targets.Clear();
    }
}
