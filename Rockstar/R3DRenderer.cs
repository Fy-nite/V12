using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using V12.Core.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using R3D_cs;
using Raylib_cs;
using V12.Core.Interfaces;
using V12.Rendering;
using EngineViewportInfo = V12.Core.Rendering.ViewportInfo;
using EngineViewportRegistry = V12.Core.Rendering.IViewportRegistry;
using RendererInfo = V12.Core.Interfaces.Renderer.RendererInfo;
using R3DCamera = R3D_cs.Camera;
using R3DLight = R3D_cs.Light;
using R3DLightType = R3D_cs.LightType;
using R3DMaterial = R3D_cs.Material;
using R3DMesh = R3D_cs.Mesh;
using RlBlendMode = Raylib_cs.BlendMode;
using RlColor = Raylib_cs.Color;
using RlProjection = Raylib_cs.CameraProjection;
using RlRenderTexture = Raylib_cs.RenderTexture2D;
using RlTexture = Raylib_cs.Texture2D;
using V12MeshData = V12.Rendering.MeshData;

namespace Rockstar
{
    /// <summary>
    /// Raylib + R3D implementation of the backend-free <see cref="IRenderer"/>
    /// contract. The host builds a frame with <c>RenderFrameProducer</c> and
    /// submits it; this class owns resource uploads, frame realization and
    /// presentation. It never reads the world, a component or a Paper frame.
    ///
    /// It also publishes the engine <see cref="EngineViewportRegistry"/>
    /// snapshot (viewport rects + camera matrices) from each submitted frame,
    /// mirroring NovaV2, so editor hosts can drive their scene-view cameras,
    /// picking and gizmos against the views this renderer draws.
    /// </summary>
    public sealed class R3DRenderer : IRenderer, IRendererLifecycle, IRendererStatus, EngineViewportRegistry, IDisposable, IPartialTextureUpload
    {
        private sealed class MeshRecord
        {
            public ResourceHandle Handle;
            public R3DMesh Mesh;
            public MeshGeometry Geometry = new();
        }

        private sealed class TextureRecord
        {
            public ResourceHandle Handle;
            public RlTexture Texture;
            public RenderTargetHandle? Owner;
        }

        private sealed class ShaderRecord
        {
            public ResourceHandle Handle;
            public ShaderProgram Program;
            public SurfaceShader Custom;
            public bool HasCustom;
        }

        private sealed class MaterialRecord
        {
            public ResourceHandle Handle;
            public ShaderHandle Shader;
            public MaterialDesc Desc;
            public MaterialValue[] Parameters = Array.Empty<MaterialValue>();
            public MaterialTextureBinding[] Textures = Array.Empty<MaterialTextureBinding>();

            // Per-material surface-shader alias: aliases carry independent
            // uniform/sampler state, which is what makes two materials on one
            // custom shader with different values correct in a single frame.
            public SurfaceShader CustomAlias;
            public bool HasCustomAlias;
            public readonly Dictionary<int, SurfaceShader> CustomOverrideAliases = new();
        }

        private sealed class RenderTargetRecord
        {
            public ResourceHandle Handle;
            public RenderTargetDesc Desc;
            public RlRenderTexture Target;
            public TextureHandle Texture;
        }

        private sealed class LightRecord
        {
            public R3DLight Handle;
            public R3DLightType Type;
        }

        private readonly object _lock = new();
        private readonly Dictionary<uint, MeshRecord> _meshes = new();
        private readonly Dictionary<uint, TextureRecord> _textures = new();
        private readonly Dictionary<uint, ShaderRecord> _shaders = new();
        private readonly Dictionary<uint, MaterialRecord> _materials = new();
        private readonly Dictionary<uint, RenderTargetRecord> _targets = new();
        private readonly Dictionary<long, LightRecord> _lights = new();
        private readonly List<string> _diagnostics = new();
        private readonly RaylibUiItemRenderer _uiRenderer;
        private readonly Dictionary<string, byte> _warned = new(StringComparer.Ordinal);

        private RenderFrameLease? _frame;
        private IReadOnlyList<EngineViewportInfo> _viewports = Array.Empty<EngineViewportInfo>();
        private R3DLight? _defaultLight;
        private DeviceEpoch _epoch = DeviceEpoch.Initial;
        private bool _lost;
        private bool _disposed;
        private uint _nextId;

        public R3DRenderer()
        {
            _uiRenderer = new RaylibUiItemRenderer();
        }

        public RendererCapabilities Capabilities { get; } = new(
            RendererFeature.Fog |
            RendererFeature.VolumetricFog |
            RendererFeature.RenderTargets |
            RendererFeature.Tonemap |
            RendererFeature.Bloom |
            RendererFeature.AutoExposure |
            RendererFeature.Ssao |
            RendererFeature.Ssil |
            RendererFeature.Ssgi |
            RendererFeature.Ssr |
            RendererFeature.Dof);

        public DeviceEpoch CurrentEpoch
        {
            get { lock (_lock) return _epoch; }
        }

        /// <summary>
        /// Latest submitted frame's camera views (rects + matrices), one entry
        /// per view with a positive id, in frame order. Reserved views with
        /// non-positive ids (the screen-space UI view) are excluded, matching
        /// NovaV2. Values are
        /// copied out of the frame lease, so the snapshot stays valid after
        /// the lease is released.
        /// </summary>
        public IReadOnlyList<EngineViewportInfo> Viewports
        {
            get { lock (_lock) return _viewports; }
        }

        public IReadOnlyList<string> Diagnostics
        {
            get { lock (_lock) return _diagnostics.ToArray(); }
        }

        public event Action<RendererDeviceEvent>? DeviceEvent;

        public bool LockMouse { get; set; }

        public int GetFPS() => Raylib.GetFPS();

        public int GetScreenWidth() => Raylib.GetScreenWidth();

        public int GetScreenHeight() => Raylib.GetScreenHeight();

        public RendererInfo GetAllInfo()
        {
            lock (_lock)
            {
                return new RendererInfo(
                    FPS: GetFPS(),
                    CurrentObjectsCount: _meshes.Count,
                    CurrentTextures: _textures.Count,
                    CurrentAudioSources: 0,
                    CurrentMaterials: _materials.Count,
                    CurrentLights: _lights.Count + (_defaultLight is not null ? 1 : 0),
                    TotalMemoryUsage: 0);
            }
        }

        // ── Frame submission ────────────────────────────────────────────────────

        public void Submit(RenderFrameLease frame)
        {
            using var _zone = V12Profiler.BeginZone("RockstarRenderer.Submit", V12Profiler.Colors.Renderer);

            if (frame is null) throw new ArgumentNullException(nameof(frame));

            RenderFrameLease? previous;
            lock (_lock)
            {
                RequireAvailableLocked();
                if (frame.Epoch != _epoch)
                    RejectLocked($"Frame {frame.Sequence} belongs to {frame.Epoch}, current epoch is {_epoch}.");

                var renderFrame = frame.Frame;
                ValidateFrameLocked(renderFrame);
                using (V12Profiler.BeginZone("RockstarRenderer.ApplySceneState", V12Profiler.Colors.Renderer))
                    ApplySceneStateLocked(renderFrame);
                PublishViewportsLocked(renderFrame);
                previous = _frame;
                _frame = frame;
            }

            previous?.Release();
        }

        /// <summary>
        /// Rebuilds the <see cref="EngineViewportRegistry"/> snapshot from a
        /// submitted frame. The producer only emits views it could resolve a
        /// camera, target and surface rect for, so every published entry has
        /// a camera. Mirrors NovaV2's ApplyViewsLocked mapping.
        /// </summary>
        private void PublishViewportsLocked(in RenderFrame frame)
        {
            var viewports = new List<EngineViewportInfo>();

            foreach (var view in frame.Views.Span)
            {
                if (view.Id <= 0)
                    continue;

                viewports.Add(new EngineViewportInfo(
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

            _viewports = viewports;
        }

        /// <summary>
        /// Draws the accepted frame. The host calls this from its Raylib frame
        /// pump, after the simulation has submitted the frame.
        /// </summary>
        public void DrawFrame()
        {
            RenderFrameLease? lease;
            lock (_lock)
            {
                if (_disposed) return;
                lease = _frame;
            }

            if (lease is null)
                return;

            RenderFrame frame;
            try
            {
                frame = lease.Frame;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            var views = frame.Views.Span.ToArray();
            Array.Sort(views, (a, b) =>
            {
                int byPriority = a.Priority.CompareTo(b.Priority);
                return byPriority != 0 ? byPriority : a.Id.CompareTo(b.Id);
            });

            // Target views render into their engine-owned surfaces first.
            foreach (var view in views)
            {
                if (view.Target is not { } target)
                    continue;

                if (!_targets.TryGetValue(target.Value.Id, out var record) ||
                    !Raylib.IsRenderTextureValid(record.Target))
                    continue;

                if (view.Id == RenderViewIds.ScreenUi)
                    DrawUiToTarget(frame, view, record);
                else
                    DrawSceneViewToTarget(frame, view, record);
            }

            bool hasScreenView = views.Any(v => v.Target is null && v.Id != RenderViewIds.ScreenUi);
            bool hasScreenUi = views.Any(v => v.Target is null && v.Id == RenderViewIds.ScreenUi);
            bool hasPresent = frame.PresentTarget is { } present && _targets.ContainsKey(present.Value.Id);

            if (!hasScreenView && !hasScreenUi && !hasPresent)
                return;

            Raylib.BeginDrawing();

            bool cleared = false;
            if (!hasScreenView && hasScreenUi)
            {
                Raylib.ClearBackground(ToRl(frame.Environment.Sky.Color, frame.Environment.Sky.Energy));
                cleared = true;
            }

            foreach (var view in views)
            {
                if (view.Target is not null)
                    continue;

                if (view.Id == RenderViewIds.ScreenUi)
                {
                    _uiRenderer.Draw(frame, view, this);
                    continue;
                }

                if (!cleared)
                {
                    Raylib.ClearBackground(ClearColor(view.Clear, frame.Environment));
                    cleared = true;
                }

                DrawSceneViewToScreen(frame, view);
            }

            if (frame.PresentTarget is { } presentTarget)
                DrawPresentedTarget(presentTarget);

            Raylib.EndDrawing();
        }

        private void DrawSceneViewToScreen(in RenderFrame frame, in RenderView view)
        {
            R3D.SetResolution(Math.Max(1, Raylib.GetScreenWidth()), Math.Max(1, Raylib.GetScreenHeight()));
            var camera = BuildCamera(view);
            R3D.BeginEx(camera);
            DrawItems(frame, view);
            R3D.End();
        }

        private void DrawSceneViewToTarget(in RenderFrame frame, in RenderView view, RenderTargetRecord record)
        {
            var camera = BuildCamera(view);
            int width = Math.Max(1, record.Target.Texture.Width);
            int height = Math.Max(1, record.Target.Texture.Height);

            R3D.BeginPro(new R3D_cs.View
            {
                Camera = camera,
                Target = record.Target,
                Viewport = new Rectangle(0, 0, width, height),
            });
            DrawItems(frame, view);
            R3D.End();
        }

        private void DrawUiToTarget(in RenderFrame frame, in RenderView view, RenderTargetRecord record)
        {
            Raylib.BeginTextureMode(record.Target);
            Raylib.ClearBackground(new RlColor(0, 0, 0, 0));
            _uiRenderer.Draw(frame, view, this);
            Raylib.EndTextureMode();
        }

        private void DrawPresentedTarget(RenderTargetHandle target)
        {
            if (!_targets.TryGetValue(target.Value.Id, out var record))
                return;

            var texture = record.Target.Texture;
            if (texture.Id == 0)
                return;

            float width = Math.Max(1, Raylib.GetScreenWidth());
            float height = Math.Max(1, Raylib.GetScreenHeight());

            // Raylib render textures are stored bottom-up.
            Raylib.DrawTexturePro(
                texture,
                new Rectangle(0f, 0f, texture.Width, -texture.Height),
                new Rectangle(0f, 0f, width, height),
                Vector2.Zero,
                0f,
                RlColor.White);
        }

        private void DrawItems(in RenderFrame frame, in RenderView view)
        {
            var draws = new List<(DrawItem Item, int Order)>();
            int order = 0;
            foreach (var item in frame.Items.Span)
            {
                if (!IsVisible(item, view))
                    continue;

                draws.Add((item, order++));
            }

            if (draws.Count == 0)
                return;

            draws.Sort((a, b) =>
            {
                int byKey = a.Item.SortKey.CompareTo(b.Item.SortKey);
                return byKey != 0 ? byKey : a.Order.CompareTo(b.Order);
            });

            foreach (var (item, _) in draws)
            {
                if (!_meshes.TryGetValue(item.Mesh.Value.Id, out var mesh) ||
                    !R3D.IsMeshValid(mesh.Mesh))
                    continue;

                if (!_materials.TryGetValue(item.Material.Value.Id, out var material))
                    continue;

                var drawMaterial = BuildMaterial(material);
                ApplyOverrides(ref drawMaterial, frame, item.OverridesIndex);

                if (material.HasCustomAlias &&
                    item.OverridesIndex >= 0 &&
                    item.OverridesIndex < frame.DrawOverrides.Length)
                {
                    var overrides = frame.DrawOverrides.Span[item.OverridesIndex].Values.Span;
                    if (!overrides.IsEmpty)
                    {
                        drawMaterial.Shader = GetOrCreateCustomOverrideShaderLocked(
                            material, item.OverridesIndex, overrides);
                    }
                }

                var drawMesh = mesh.Mesh;
                drawMesh.ShadowCastMode = material.Desc.CastShadows
                    ? ShadowCastMode.OnAuto
                    : ShadowCastMode.Disabled;

                R3D.DrawMeshPro(drawMesh, drawMaterial, Matrix4x4.Transpose(item.World));
            }
        }

        private static bool IsVisible(in DrawItem item, in RenderView view)
        {
            if (!item.Active)
                return false;

            if (view.Id == RenderViewIds.ScreenUi)
                return item.ViewId == view.Id;

            if (item.ViewId != 0 && item.ViewId != view.Id)
                return false;

            if (item.WorldId != view.WorldId)
                return false;

            return (item.LayerMask & view.LayerMask) != 0;
        }

        // ── Resource lookup for the UI item path ────────────────────────────────

        internal bool TryGetGeometry(MeshHandle handle, out MeshGeometry geometry)
        {
            lock (_lock)
            {
                if (_meshes.TryGetValue(handle.Value.Id, out var record))
                {
                    geometry = record.Geometry;
                    return true;
                }
            }

            geometry = new MeshGeometry();
            return false;
        }

        internal bool TryGetMaterialDesc(MaterialHandle handle, out MaterialDesc desc)
        {
            lock (_lock)
            {
                if (_materials.TryGetValue(handle.Value.Id, out var record))
                {
                    desc = record.Desc;
                    return true;
                }
            }

            desc = default;
            return false;
        }

        internal RlTexture? GetTextureForMaterial(in MaterialDesc desc, int slot)
        {
            lock (_lock)
            {
                foreach (var binding in desc.Textures.Span)
                {
                    if (binding.Slot != slot)
                        continue;

                    if (_textures.TryGetValue(binding.Texture.Value.Id, out var record))
                        return record.Texture;
                }
            }

            return null;
        }

        // ── Meshes ──────────────────────────────────────────────────────────────

        public MeshHandle CreateMesh(in V12MeshData data)
        {
            lock (_lock)
            {
                RequireAvailableLocked();
                var handle = NewHandleLocked();
                var geometry = MeshDataReader.Read(data);
                _meshes[handle.Id] = new MeshRecord
                {
                    Handle = handle,
                    Geometry = geometry,
                    Mesh = BuildR3DMesh(geometry),
                };
                return new MeshHandle(handle);
            }
        }

        public void UpdateMesh(MeshHandle mesh, in V12MeshData data)
        {
            lock (_lock)
            {
                RequireAvailableLocked();
                RequireLocked(mesh.Value, ResourceKind.Mesh);

                var record = _meshes[mesh.Value.Id];
                if (R3D.IsMeshValid(record.Mesh))
                    R3D.UnloadMesh(record.Mesh);

                record.Geometry = MeshDataReader.Read(data);
                record.Mesh = BuildR3DMesh(record.Geometry);
            }
        }

        public void DestroyMesh(MeshHandle mesh)
        {
            lock (_lock)
            {
                RequireAvailableLocked();
                RequireLocked(mesh.Value, ResourceKind.Mesh);

                if (_meshes.TryGetValue(mesh.Value.Id, out var record) &&
                    R3D.IsMeshValid(record.Mesh))
                {
                    R3D.UnloadMesh(record.Mesh);
                }

                _meshes.Remove(mesh.Value.Id);
            }
        }

        private static R3DMesh BuildR3DMesh(in MeshGeometry geometry)
        {
            if (!geometry.IsDrawable)
                return default;

            try
            {
                var data = R3D.CreateMeshData(geometry.VertexCount, geometry.Indices.Length);
                var vertices = data.Vertices;
                var indices = data.Indices;

                for (int i = 0; i < geometry.VertexCount; i++)
                {
                    vertices[i] = R3D.MakeVertex(
                        geometry.Positions[i],
                        i < geometry.Uvs.Length ? geometry.Uvs[i] : Vector2.Zero,
                        geometry.Normals[i],
                        i < geometry.Tangents.Length ? geometry.Tangents[i] : new Vector4(1f, 0f, 0f, 1f),
                        ToRl(i < geometry.Colors.Length ? geometry.Colors[i] : Vector4.One));
                }

                for (int i = 0; i < geometry.Indices.Length; i++)
                    indices[i] = geometry.Indices[i];

                var mesh = R3D.LoadMesh(PrimitiveType.Triangles, data);
                R3D.UnloadMeshData(data);
                return mesh;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[Rockstar] Mesh upload failed: {ex.Message}");
                return default;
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

                if (Raylib.IsTextureValid(record.Texture))
                    Raylib.UnloadTexture(record.Texture);

                record.Texture = BuildTextureLocked(data);
            }
        }

        public void UpdateTextureRegion(TextureHandle texture, in TextureData data, int x, int y)
        {
            lock (_lock)
            {
                RequireAvailableLocked();
                RequireLocked(texture.Value, ResourceKind.Texture);

                var record = _textures[texture.Value.Id];
                if (!Raylib.IsTextureValid(record.Texture))
                    return;

                var pixels = RaylibTextureLoader.PackRgba8(data);
                if (pixels.Length == data.Width * data.Height * 4)
                {
                    Raylib.UpdateTextureRec(
                        record.Texture,
                        new Rectangle(x, y, data.Width, data.Height),
                        pixels);
                }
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

                if (Raylib.IsTextureValid(record.Texture))
                    Raylib.UnloadTexture(record.Texture);

                _textures.Remove(texture.Value.Id);
            }
        }

        private static RlTexture BuildTextureLocked(in TextureData data)
        {
            if (data.Dimension != TextureDimension.Texture2D || data.Width <= 0 || data.Height <= 0)
                return default;

            var pixels = RaylibTextureLoader.PackRgba8(data);
            var image = Raylib.GenImageColor(data.Width, data.Height, RlColor.White);
            var texture = Raylib.LoadTextureFromImage(image);
            Raylib.UnloadImage(image);

            if (!Raylib.IsTextureValid(texture))
                return default;

            if (pixels.Length == data.Width * data.Height * 4)
            {
                Raylib.UpdateTextureRec(
                    texture,
                    new Rectangle(0, 0, data.Width, data.Height),
                    pixels);
            }

            Raylib.SetTextureFilter(texture, TextureFilter.Bilinear);
            Raylib.SetTextureWrap(texture, TextureWrap.Repeat);
            return texture;
        }

        // ── Shaders and materials ───────────────────────────────────────────────

        public ShaderHandle CreateShader(in ShaderProgram program)
        {
            lock (_lock)
            {
                RequireAvailableLocked();
                var handle = NewHandleLocked();
                var record = new ShaderRecord { Handle = handle, Program = program };

                if (program.BuiltIn == BuiltInShader.None)
                {
                    if (program.SourceLanguage != ShaderSourceLanguage.Glsl)
                    {
                        RejectLocked(
                            $"[Rockstar] Shader '{program.AssetUri ?? "<inline>"}' uses {program.SourceLanguage} source, " +
                            "which Rockstar cannot consume; canonical V12 GLSL is required.");
                    }
                    if (string.IsNullOrWhiteSpace(program.Source))
                    {
                        RejectLocked(
                            $"[Rockstar] Shader '{program.AssetUri ?? "<inline>"}' has no GLSL source.");
                    }

                    try
                    {
                        record.Custom = R3D.LoadSurfaceShaderFromMemory(program.Source);
                    }
                    catch (Exception ex)
                    {
                        RejectLocked(
                            $"[Rockstar] Custom shader '{program.AssetUri ?? "<inline>"}' could not be loaded: {ex.Message}");
                    }
                    if (record.Custom.Equals(default(SurfaceShader)))
                    {
                        RejectLocked(
                            $"[Rockstar] Custom shader '{program.AssetUri ?? "<inline>"}' failed to load in R3D.");
                    }
                    record.HasCustom = true;
                }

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

                if (_shaders.TryGetValue(shader.Value.Id, out var record) && record.HasCustom)
                    R3D.UnloadSurfaceShader(record.Custom);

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
                var record = new MaterialRecord
                {
                    Handle = handle,
                    Shader = shader,
                    Desc = desc with { Parameters = parameters, Textures = textures },
                    Parameters = parameters,
                    Textures = textures,
                };
                _materials[handle.Id] = record;

                var shaderRecord = _shaders[shader.Value.Id];
                if (shaderRecord.HasCustom)
                {
                    record.CustomAlias = CreateCustomAliasLocked(shaderRecord.Custom, record, $"material {handle}");
                    record.HasCustomAlias = true;
                }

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

                if (record.HasCustomAlias)
                {
                    var reflection = _shaders[record.Shader.Value.Id].Program.Reflection;
                    ApplyCustomShaderStateLocked(record.CustomAlias, reflection, parameters, textures);
                }
            }
        }

        public void DestroyMaterial(MaterialHandle material)
        {
            lock (_lock)
            {
                RequireAvailableLocked();
                RequireLocked(material.Value, ResourceKind.Material);

                if (_materials.TryGetValue(material.Value.Id, out var record))
                    UnloadCustomAliasesLocked(record);

                _materials.Remove(material.Value.Id);
            }
        }

        // ── Custom surface-shader state ─────────────────────────────────────────
        // NovaV2 gives every material its own ShaderMaterial uniforms; the R3D
        // equivalent is one surface-shader alias per material (independent
        // uniform/sampler state over the shared compiled program), plus one
        // alias per draw-override set. Reflection names are the binding API on
        // both backends.

        private SurfaceShader CreateCustomAliasLocked(SurfaceShader original, MaterialRecord record, string owner)
        {
            var alias = R3D.LoadSurfaceShaderAlias(original);
            if (alias.Equals(default(SurfaceShader)))
                RejectLocked($"[Rockstar] Could not create a surface-shader alias for {owner}.");

            var reflection = _shaders[record.Shader.Value.Id].Program.Reflection;
            ApplyCustomShaderStateLocked(alias, reflection, record.Parameters, record.Textures);
            return alias;
        }

        private SurfaceShader GetOrCreateCustomOverrideShaderLocked(
            MaterialRecord record,
            int overridesIndex,
            ReadOnlySpan<DrawOverride> overrides)
        {
            if (!record.CustomOverrideAliases.TryGetValue(overridesIndex, out var alias))
            {
                alias = R3D.LoadSurfaceShaderAlias(record.CustomAlias);
                if (alias.Equals(default(SurfaceShader)))
                    RejectLocked($"[Rockstar] Could not create a surface-shader alias for material {record.Handle} overrides {overridesIndex}.");
                record.CustomOverrideAliases[overridesIndex] = alias;
            }

            var reflection = _shaders[record.Shader.Value.Id].Program.Reflection;
            ApplyCustomShaderStateLocked(alias, reflection, record.Parameters, record.Textures);
            foreach (var item in overrides)
                ApplyCustomShaderValueLocked(alias, reflection, item.ParameterIndex, item.Value);
            return alias;
        }

        private void ApplyCustomShaderStateLocked(
            SurfaceShader shader,
            ShaderReflection? reflection,
            MaterialValue[] parameters,
            MaterialTextureBinding[] textures)
        {
            if (reflection is null)
                return;

            for (int index = 0; index < parameters.Length; index++)
                ApplyCustomShaderValueLocked(shader, reflection, index, parameters[index]);

            foreach (var binding in textures)
            {
                var slot = FindTextureSlot(reflection, binding.Slot);
                if (slot is null)
                    continue;
                SetCustomSamplerLocked(shader, slot.Value.Name, binding.Texture);
            }
        }

        private void ApplyCustomShaderValueLocked(
            SurfaceShader shader,
            ShaderReflection? reflection,
            int parameterIndex,
            in MaterialValue value)
        {
            if (reflection is null || value.Kind == MaterialValueKind.None)
                return;

            var parameter = FindParameter(reflection, parameterIndex);
            if (parameter is null)
                return;

            switch (value.Kind)
            {
                case MaterialValueKind.Float:
                {
                    float v = value.FloatValue;
                    R3D.SetSurfaceShaderUniform<float>(shader, parameter.Value.Name, ref v);
                    break;
                }
                case MaterialValueKind.Int:
                {
                    int v = value.IntValue;
                    R3D.SetSurfaceShaderUniform<int>(shader, parameter.Value.Name, ref v);
                    break;
                }
                case MaterialValueKind.Bool:
                {
                    // R3D reads booleans as 4 bytes; a managed bool is 1 byte.
                    int v = value.BoolValue ? 1 : 0;
                    R3D.SetSurfaceShaderUniform<int>(shader, parameter.Value.Name, ref v);
                    break;
                }
                case MaterialValueKind.Vector2:
                {
                    Vector2 v = value.Vector2Value;
                    R3D.SetSurfaceShaderUniform<Vector2>(shader, parameter.Value.Name, ref v);
                    break;
                }
                case MaterialValueKind.Vector3:
                {
                    Vector3 v = value.Vector3Value;
                    R3D.SetSurfaceShaderUniform<Vector3>(shader, parameter.Value.Name, ref v);
                    break;
                }
                case MaterialValueKind.Vector4:
                {
                    Vector4 v = value.Vector4Value;
                    R3D.SetSurfaceShaderUniform<Vector4>(shader, parameter.Value.Name, ref v);
                    break;
                }
                case MaterialValueKind.Matrix4x4:
                {
                    Matrix4x4 v = value.MatrixValue;
                    R3D.SetSurfaceShaderUniform<Matrix4x4>(shader, parameter.Value.Name, ref v);
                    break;
                }
                case MaterialValueKind.Texture:
                    SetCustomSamplerLocked(shader, parameter.Value.Name, value.TextureValue);
                    break;
            }
        }

        private void SetCustomSamplerLocked(SurfaceShader shader, string name, TextureHandle texture)
        {
            if (!texture.IsValid)
                return;
            if (_textures.TryGetValue(texture.Value.Id, out var record))
                R3D.SetSurfaceShaderSampler(shader, name, record.Texture);
        }

        private void UnloadCustomAliasesLocked(MaterialRecord record)
        {
            foreach (var alias in record.CustomOverrideAliases.Values)
                R3D.UnloadSurfaceShader(alias);
            record.CustomOverrideAliases.Clear();

            if (record.HasCustomAlias)
            {
                R3D.UnloadSurfaceShader(record.CustomAlias);
                record.HasCustomAlias = false;
            }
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

        private R3DMaterial BuildMaterial(MaterialRecord record)
        {
            var material = R3D.GetDefaultMaterial();
            var parameters = record.Parameters;

            material.Albedo.Color = GetColor(parameters, BuiltInMaterialParameters.Albedo, RlColor.White);
            material.Orm.Metalness = GetFloat(parameters, BuiltInMaterialParameters.Metallic, material.Orm.Metalness);
            material.Orm.Roughness = GetFloat(parameters, BuiltInMaterialParameters.Roughness, material.Orm.Roughness);
            material.Orm.Occlusion = GetFloat(parameters, BuiltInMaterialParameters.AmbientOcclusion, material.Orm.Occlusion);
            material.Orm.Specular = GetFloat(parameters, BuiltInMaterialParameters.Specular, material.Orm.Specular);
            material.Normal.Scale = GetFloat(parameters, BuiltInMaterialParameters.NormalScale, material.Normal.Scale);
            material.AlphaCutoff = GetFloat(parameters, BuiltInMaterialParameters.AlphaCutoff, material.AlphaCutoff);
            material.UvOffset = GetVector2(parameters, BuiltInMaterialParameters.UvOffset, material.UvOffset);
            material.UvScale = GetVector2(parameters, BuiltInMaterialParameters.UvScale, material.UvScale);
            if (material.UvScale.X == 0f && material.UvScale.Y == 0f)
                material.UvScale = Vector2.One;

            material.Emission.Color = GetColor(parameters, BuiltInMaterialParameters.Emissive, material.Emission.Color);
            material.Emission.Energy = GetFloat(parameters, BuiltInMaterialParameters.EmissiveEnergy, material.Emission.Energy);

            if (record.Textures.Length > 0)
                BindMaterialTextures(ref material, record.Textures);

            var desc = record.Desc;
            material.BlendMode = desc.Blend switch
            {
                V12.Rendering.BlendMode.Additive => R3D_cs.BlendMode.Additive,
                V12.Rendering.BlendMode.Multiply => R3D_cs.BlendMode.Multiply,
                V12.Rendering.BlendMode.PremultipliedAlpha => R3D_cs.BlendMode.PremultipliedAlpha,
                _ => R3D_cs.BlendMode.Mix,
            };
            material.TransparencyMode = desc.Blend == V12.Rendering.BlendMode.Opaque
                ? R3D_cs.TransparencyMode.Disabled
                : R3D_cs.TransparencyMode.Alpha;
            material.CullMode = desc.Cull switch
            {
                V12.Rendering.CullMode.None => R3D_cs.CullMode.None,
                V12.Rendering.CullMode.Front => R3D_cs.CullMode.Front,
                _ => R3D_cs.CullMode.Back,
            };
            material.Depth.Mode = desc.DepthTest ? CompareMode.Lequal : CompareMode.Always;
            material.Unlit = !desc.Lit;
            material.BillboardMode = desc.Billboard switch
            {
                V12.Rendering.BillboardMode.Enabled => R3D_cs.BillboardMode.Front,
                V12.Rendering.BillboardMode.YAxis => R3D_cs.BillboardMode.YAxis,
                _ => R3D_cs.BillboardMode.Disabled,
            };

            if (record.Shader.Value.Id != 0 &&
                _shaders.TryGetValue(record.Shader.Value.Id, out var shader) &&
                shader.HasCustom)
            {
                material.Shader = record.HasCustomAlias ? record.CustomAlias : shader.Custom;
            }

            return material;
        }

        private void BindMaterialTextures(ref R3DMaterial material, MaterialTextureBinding[] bindings)
        {
            RlTexture? albedo = null;
            RlTexture? normal = null;
            RlTexture? orm = null;
            RlTexture? emission = null;

            foreach (var binding in bindings)
            {
                if (!_textures.TryGetValue(binding.Texture.Value.Id, out var record))
                    continue;

                switch (binding.Slot)
                {
                    case BuiltInTextureSlots.Albedo:
                        albedo = record.Texture;
                        break;
                    case BuiltInTextureSlots.Normal:
                        normal = record.Texture;
                        break;
                    case BuiltInTextureSlots.Metallic:
                    case BuiltInTextureSlots.Roughness:
                    case BuiltInTextureSlots.Occlusion:
                        orm ??= record.Texture;
                        break;
                    case BuiltInTextureSlots.Emission:
                        emission = record.Texture;
                        break;
                }
            }

            if (albedo is { } albedoTexture)
                material.Albedo = new AlbedoMap { Texture = albedoTexture, Color = material.Albedo.Color };
            if (normal is { } normalTexture)
                material.Normal = new NormalMap { Texture = normalTexture, Scale = material.Normal.Scale };
            if (orm is { } ormTexture)
            {
                material.Orm = new OrmMap
                {
                    Texture = ormTexture,
                    Occlusion = material.Orm.Occlusion,
                    Roughness = material.Orm.Roughness,
                    Metalness = material.Orm.Metalness,
                    Specular = material.Orm.Specular,
                };
            }
            if (emission is { } emissionTexture)
            {
                material.Emission = new EmissionMap
                {
                    Texture = emissionTexture,
                    Color = material.Emission.Color,
                    Energy = material.Emission.Energy,
                };
            }
        }

        private static void ApplyOverrides(ref R3DMaterial material, in RenderFrame frame, int index)
        {
            if (index < 0 || index >= frame.DrawOverrides.Length)
                return;

            foreach (var over in frame.DrawOverrides.Span[index].Values.Span)
                ApplyParameter(ref material, over.ParameterIndex, over.Value);
        }

        private static void ApplyParameter(ref R3DMaterial material, int index, in MaterialValue value)
        {
            switch (index)
            {
                case BuiltInMaterialParameters.Albedo when value.Kind == MaterialValueKind.Vector4:
                    material.Albedo.Color = ToRl(value.Vector4Value);
                    break;
                case BuiltInMaterialParameters.Metallic when value.Kind == MaterialValueKind.Float:
                    material.Orm.Metalness = value.FloatValue;
                    break;
                case BuiltInMaterialParameters.Roughness when value.Kind == MaterialValueKind.Float:
                    material.Orm.Roughness = value.FloatValue;
                    break;
                case BuiltInMaterialParameters.Emissive when value.Kind == MaterialValueKind.Vector3:
                    material.Emission.Color = ToRl(value.Vector3Value);
                    break;
                case BuiltInMaterialParameters.EmissiveEnergy when value.Kind == MaterialValueKind.Float:
                    material.Emission.Energy = value.FloatValue;
                    break;
                case BuiltInMaterialParameters.AmbientOcclusion when value.Kind == MaterialValueKind.Float:
                    material.Orm.Occlusion = value.FloatValue;
                    break;
                case BuiltInMaterialParameters.Specular when value.Kind == MaterialValueKind.Float:
                    material.Orm.Specular = value.FloatValue;
                    break;
                case BuiltInMaterialParameters.NormalScale when value.Kind == MaterialValueKind.Float:
                    material.Normal.Scale = value.FloatValue;
                    break;
                case BuiltInMaterialParameters.AlphaCutoff when value.Kind == MaterialValueKind.Float:
                    material.AlphaCutoff = value.FloatValue;
                    break;
                case BuiltInMaterialParameters.UvOffset when value.Kind == MaterialValueKind.Vector2:
                    material.UvOffset = value.Vector2Value;
                    break;
                case BuiltInMaterialParameters.UvScale when value.Kind == MaterialValueKind.Vector2:
                    material.UvScale = value.Vector2Value;
                    break;
            }
        }

        private static float GetFloat(MaterialValue[] parameters, int index, float fallback)
        {
            if (index < 0 || index >= parameters.Length)
                return fallback;
            return parameters[index].Kind == MaterialValueKind.Float
                ? parameters[index].FloatValue
                : fallback;
        }

        private static Vector2 GetVector2(MaterialValue[] parameters, int index, Vector2 fallback)
        {
            if (index < 0 || index >= parameters.Length)
                return fallback;
            return parameters[index].Kind == MaterialValueKind.Vector2
                ? parameters[index].Vector2Value
                : fallback;
        }

        private static RlColor GetColor(MaterialValue[] parameters, int index, RlColor fallback)
        {
            if (index < 0 || index >= parameters.Length)
                return fallback;

            return parameters[index].Kind switch
            {
                MaterialValueKind.Vector4 => ToRl(parameters[index].Vector4Value),
                MaterialValueKind.Vector3 => ToRl(parameters[index].Vector3Value),
                _ => fallback,
            };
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
                var renderTexture = Raylib.LoadRenderTexture(width, height);

                _textures[textureHandle.Id] = new TextureRecord
                {
                    Handle = textureHandle,
                    Texture = renderTexture.Texture,
                    Owner = target,
                };

                _targets[targetHandle.Id] = new RenderTargetRecord
                {
                    Handle = targetHandle,
                    Desc = desc with { Width = width, Height = height },
                    Target = renderTexture,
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
                if (record.Target.Texture.Width == w && record.Target.Texture.Height == h)
                    return;

                if (Raylib.IsRenderTextureValid(record.Target))
                    Raylib.UnloadRenderTexture(record.Target);

                record.Target = Raylib.LoadRenderTexture(w, h);
                record.Desc = record.Desc with { Width = w, Height = h };

                if (_textures.TryGetValue(record.Texture.Value.Id, out var textureRecord))
                    textureRecord.Texture = record.Target.Texture;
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

                if (Raylib.IsRenderTextureValid(record.Target))
                    Raylib.UnloadRenderTexture(record.Target);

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

        public ValueTask<ReadbackResult> RequestReadbackAsync(
            RenderTargetHandle? target,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new ValueTask<ReadbackResult>(
                new ReadbackResult(
                    false,
                    0,
                    0,
                    TextureFormat.Rgba8Unorm,
                    ReadOnlyMemory<byte>.Empty,
                    "Rockstar does not implement GPU readback."));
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
            RenderFrameLease? last;
            lock (_lock)
            {
                _epoch = new DeviceEpoch(_epoch.Value + 1);
                _lost = false;
                last = _frame;
                _frame = null;
                ClearResourcesLocked();
                epoch = _epoch;
            }

            last?.Release();
            DeviceEvent?.Invoke(new RendererDeviceEvent(RendererDeviceEventKind.Recovering, epoch));
            DeviceEvent?.Invoke(new RendererDeviceEvent(RendererDeviceEventKind.Ready, epoch));
        }

        public void Dispose()
        {
            RenderFrameLease? last;
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                last = _frame;
                _frame = null;
                ClearResourcesLocked();
                DestroyLightsLocked();
                _uiRenderer.Dispose();
            }

            last?.Release();
        }

        // ── Scene state ─────────────────────────────────────────────────────────

        private void ApplySceneStateLocked(in RenderFrame frame)
        {
            ApplyEnvironmentLocked(frame.Environment);
            SyncLightsLocked(frame);
        }

        private void SyncLightsLocked(in RenderFrame frame)
        {
            var alive = new HashSet<long>();

            foreach (var data in frame.Lights.Span)
            {
                if (!data.Active)
                    continue;

                var type = ToR3DType(data.Kind);
                if (type is null)
                    continue;

                alive.Add(data.ElementId);

                if (!_lights.TryGetValue(data.ElementId, out var record) || record.Type != type.Value)
                {
                    if (record is not null)
                    {
                        R3D.DisableLight(record.Handle);
                        R3D.DestroyLight(record.Handle);
                    }

                    record = new LightRecord
                    {
                        Handle = R3D.CreateLight(type.Value),
                        Type = type.Value,
                    };
                    _lights[data.ElementId] = record;
                }

                var light = record.Handle;
                var position = new Vector3(data.World.M41, data.World.M42, data.World.M43);
                var direction = new Vector3(-data.World.M31, -data.World.M32, -data.World.M33);
                if (direction.LengthSquared() < 1e-8f)
                    direction = -Vector3.UnitZ;
                direction = Vector3.Normalize(direction);

                if (type.Value == R3DLightType.Dir)
                {
                    R3D.SetLightDirection(light, direction);
                }
                else
                {
                    R3D.SetLightPosition(light, position);
                    if (type.Value == R3DLightType.Spot)
                        R3D.SetLightDirection(light, direction);
                }

                R3D.SetLightColor(light, ToRl(data.Color));
                R3D.SetLightEnergy(light, MathF.Max(0f, data.Intensity));
                R3D.SetLightRange(light, MathF.Max(0.01f, data.Range));

                if (type.Value == R3DLightType.Spot)
                {
                    float outer = MathF.Max(0.01f, data.OuterCone <= 0f ? 45f : data.OuterCone);
                    float inner = Math.Clamp(data.InnerCone, 0f, outer - 0.01f);
                    R3D.SetLightAngle(light, inner, outer);
                }

                R3D.EnableLight(light);
            }

            foreach (var id in _lights.Keys.ToArray())
            {
                if (alive.Contains(id))
                    continue;

                var record = _lights[id];
                R3D.DisableLight(record.Handle);
                R3D.DestroyLight(record.Handle);
                _lights.Remove(id);
            }

            if (alive.Count == 0 && _defaultLight is null)
            {
                var sun = R3D.CreateLight(R3DLightType.Dir);
                R3D.SetLightDirection(sun, Vector3.Normalize(new Vector3(0.45f, -1f, 0.35f)));
                R3D.SetLightColor(sun, new RlColor(255, 242, 217, 255));
                R3D.SetLightEnergy(sun, 1f);
                R3D.SetLightRange(sun, 100f);
                R3D.EnableLight(sun);
                _defaultLight = sun;
            }
            else if (alive.Count > 0 && _defaultLight is { } fallback)
            {
                R3D.DisableLight(fallback);
                R3D.DestroyLight(fallback);
                _defaultLight = null;
            }
        }

        private static R3DLightType? ToR3DType(LightKind kind) => kind switch
        {
            LightKind.Point => R3DLightType.Omni,
            LightKind.Directional => R3DLightType.Dir,
            LightKind.Spot => R3DLightType.Spot,
            _ => null,
        };

        private static void ApplyEnvironmentLocked(EnvironmentData data)
        {
            var env = R3D.GetEnvironmentEx();

            env.Background.Color = ToRl(data.Sky.Color, data.Sky.Energy);
            env.Background.Energy = MathF.Max(0f, data.Sky.Energy);
            env.Ambient.Color = ToRl(data.Ambient.Color);
            env.Ambient.Energy = MathF.Max(0f, data.Ambient.Intensity);
            env.Background.Sky = default;
            env.Ambient.Map = default;

            env.Fog.Mode = MapFog(data.Fog.Mode);
            env.Fog.Color = ToRl(data.Fog.Color);
            env.Fog.Start = MathF.Max(0f, data.Fog.Start);
            env.Fog.End = MathF.Max(env.Fog.Start, data.Fog.End);
            env.Fog.Density = MathF.Max(0f, data.Fog.Density);
            env.Fog.SkyAffect = Math.Clamp(data.Fog.SkyAffect, 0f, 1f);

            env.VolumetricFog.Enabled = data.Fog.VolumetricEnabled;
            env.VolumetricFog.ScatteringColor = ToRl(data.Fog.Color);
            env.VolumetricFog.ScatteringDensity = MathF.Max(0f, data.Fog.VolumetricDensity);
            // The contract carries one density; R3D splits it into scattering and
            // absorption. A little absorption keeps dense fog from washing out.
            env.VolumetricFog.AbsortionDensity = MathF.Max(0f, data.Fog.VolumetricDensity * 0.25f);
            env.VolumetricFog.Anisotropy = Math.Clamp(data.Fog.VolumetricAnisotropy, -1f, 1f);
            env.VolumetricFog.Length = MathF.Max(0f, data.Fog.VolumetricLength);
            env.VolumetricFog.SkyAffect = Math.Clamp(data.Fog.VolumetricSkyAffect, 0f, 1f);
            env.VolumetricFog.StepSize = 0.35f;

            env.Tonemap.Mode = MapTonemap(data.Tonemap.Mode);
            env.Tonemap.Exposure = MathF.Max(0f, data.Tonemap.Exposure);
            env.Tonemap.White = MathF.Max(0.0001f, data.Tonemap.White);

            env.Color.Brightness = MathF.Max(0f, data.Tonemap.Brightness);
            env.Color.Contrast = MathF.Max(0f, data.Tonemap.Contrast);
            env.Color.Saturation = MathF.Max(0f, data.Tonemap.Saturation);

            env.Bloom.Mode = MapBloom(data.Bloom.Mode);
            env.Bloom.Intensity = MathF.Max(0f, data.Bloom.Intensity);
            env.Bloom.Threshold = MathF.Max(0f, data.Bloom.Threshold);
            env.Bloom.SoftThreshold = MathF.Max(0f, data.Bloom.SoftThreshold);

            env.AutoExposure.Enabled = data.AutoExposure.Enabled;
            env.AutoExposure.MinEV = data.AutoExposure.MinEV;
            env.AutoExposure.MaxEV = data.AutoExposure.MaxEV;
            env.AutoExposure.ExposureCompensation = data.AutoExposure.Compensation;

            env.Ssao.Enabled = data.Ssao.Enabled;
            env.Ssao.Intensity = MathF.Max(0f, data.Ssao.Intensity);
            env.Ssao.Radius = MathF.Max(0f, data.Ssao.Radius);
            env.Ssao.Power = MathF.Max(0f, data.Ssao.Power);

            env.Ssil.Enabled = data.Ssil.Enabled;
            env.Ssil.GiIntensity = MathF.Max(0f, data.Ssil.GiIntensity);
            env.Ssil.AoIntensity = MathF.Max(0f, data.Ssil.AoIntensity);
            env.Ssil.Radius = MathF.Max(0f, data.Ssil.Radius);

            env.Ssgi.Enabled = data.Ssgi.Enabled;
            env.Ssgi.Intensity = MathF.Max(0f, data.Ssgi.Intensity);

            env.Ssr.Enabled = data.Ssr.Enabled;

            env.Dof.Mode = data.Dof.Enabled ? R3D_cs.DoF.Enabled : R3D_cs.DoF.Disabled;
            env.Dof.FocusPoint = MathF.Max(0f, data.Dof.FocusDistance);
            env.Dof.MaxBlurSize = MathF.Max(0f, data.Dof.MaxBlurSize);

            R3D.SetEnvironmentEx(env);
        }

        private static R3D_cs.Fog MapFog(FogMode mode) => mode switch
        {
            FogMode.Linear => R3D_cs.Fog.Linear,
            FogMode.ExponentialSquared => R3D_cs.Fog.EXP2,
            FogMode.Exponential => R3D_cs.Fog.Exp,
            _ => R3D_cs.Fog.Disabled,
        };

        private static R3D_cs.Tonemap MapTonemap(TonemapMode mode) => mode switch
        {
            TonemapMode.Linear => R3D_cs.Tonemap.Linear,
            TonemapMode.Reinhard => R3D_cs.Tonemap.Reinhard,
            TonemapMode.Filmic => R3D_cs.Tonemap.Filmic,
            TonemapMode.Aces => R3D_cs.Tonemap.Aces,
            TonemapMode.Agx => R3D_cs.Tonemap.Agx,
            _ => R3D_cs.Tonemap.Filmic,
        };

        private static R3D_cs.Bloom MapBloom(BloomMode mode) => mode switch
        {
            BloomMode.Mix => R3D_cs.Bloom.Mix,
            BloomMode.Additive => R3D_cs.Bloom.Additive,
            BloomMode.Screen => R3D_cs.Bloom.Screen,
            _ => R3D_cs.Bloom.Disabled,
        };

        private static R3DCamera BuildCamera(in RenderView view)
        {
            Matrix4x4 world;
            if (!Matrix4x4.Invert(view.View, out world))
                world = Matrix4x4.Identity;

            var position = world.Translation;
            var forward = new Vector3(-world.M31, -world.M32, -world.M33);
            if (forward.LengthSquared() < 1e-8f)
                forward = -Vector3.UnitZ;
            forward = Vector3.Normalize(forward);

            var up = new Vector3(world.M21, world.M22, world.M23);
            if (up.LengthSquared() < 1e-8f || MathF.Abs(Vector3.Dot(up, forward)) > 0.99f)
                up = MathF.Abs(forward.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
            up = Vector3.Normalize(up - forward * Vector3.Dot(up, forward));

            bool orthographic = view.ProjectionMetadata.Kind == ProjectionKind.Orthographic;
            float fov = orthographic
                ? MathF.Max(0.01f, view.ProjectionMetadata.OrthoSize * 2f)
                : view.ProjectionMetadata.FovY > 0f
                    ? view.ProjectionMetadata.FovY
                    : DeriveFov(view.Projection);

            var rl = new Camera3D
            {
                Position = position,
                Target = position + forward,
                Up = up,
                FovY = fov,
                Projection = orthographic ? RlProjection.Orthographic : RlProjection.Perspective,
            };

            var camera = R3D.CameraFromRL(rl);
            camera.NearPlane = Math.Max(0.001f, view.ProjectionMetadata.Near);
            camera.FarPlane = Math.Max(camera.NearPlane, view.ProjectionMetadata.Far);

            if (!orthographic && view.ProjectionMetadata.FovY <= 0f)
                camera.Fovy = fov;

            return camera;
        }

        private static float DeriveFov(in Matrix4x4 projection)
        {
            float m22 = MathF.Abs(projection.M22);
            if (m22 <= 1e-6f)
                return 75f;

            float radians = 2f * MathF.Atan(1f / m22);
            return Math.Clamp(radians * (180f / MathF.PI), 1f, 179f);
        }

        private static RlColor ClearColor(in ClearSettings clear, EnvironmentData environment) => clear.Mode switch
        {
            ClearMode.Color => ToRl(clear.Color),
            ClearMode.Sky => ToRl(environment.Sky.Color, environment.Sky.Energy),
            _ => new RlColor((byte)0, (byte)0, (byte)0, (byte)255),
        };

        // ── Validation and cleanup ─────────────────────────────────────────────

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
                    RejectLocked($"Draw item for element {item.ElementId} has overrides index {item.OverridesIndex} outside the frame's {frame.DrawOverrides.Length} override tables.");
            }

            if (frame.Environment.Sky.Skybox is { } skybox)
                RequireLocked(skybox.Value, ResourceKind.Texture);
        }

        private ResourceHandle NewHandleLocked() => new(++_nextId, 1, _epoch);

        private void RequireAvailableLocked()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(R3DRenderer));
            if (_lost) throw new RendererContractException("The renderer device is lost; no new work is accepted.");
        }

        private void RequireLocked(ResourceHandle handle, ResourceKind kind)
        {
            if (TryValidateLocked(handle, kind, out var error))
                return;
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
                foreach (var binding in material.Textures)
                {
                    if (binding.Texture.Value.Id == textureId) return true;
                }

                foreach (var parameter in material.Parameters)
                {
                    if (parameter.Kind == MaterialValueKind.Texture && parameter.TextureValue.Value.Id == textureId)
                        return true;
                }
            }

            return false;
        }

        private void RejectLocked(string message)
        {
            _diagnostics.Add(message);
            throw new RendererContractException(message);
        }

        private void WarnOnceLocked(string key, string message)
        {
            if (_warned.TryAdd(key, 0))
                Console.Error.WriteLine(message);
        }

        private void ClearResourcesLocked()
        {
            foreach (var record in _meshes.Values)
            {
                if (R3D.IsMeshValid(record.Mesh))
                    R3D.UnloadMesh(record.Mesh);
            }
            _meshes.Clear();

            // Aliases share the compiled program and must go before their owners.
            foreach (var material in _materials.Values)
                UnloadCustomAliasesLocked(material);

            foreach (var shader in _shaders.Values)
            {
                if (shader.HasCustom)
                    R3D.UnloadSurfaceShader(shader.Custom);
            }
            _shaders.Clear();

            _materials.Clear();

            foreach (var target in _targets.Values)
            {
                if (Raylib.IsRenderTextureValid(target.Target))
                    Raylib.UnloadRenderTexture(target.Target);
            }
            _targets.Clear();

            foreach (var texture in _textures.Values)
            {
                if (texture.Owner is null && Raylib.IsTextureValid(texture.Texture))
                    Raylib.UnloadTexture(texture.Texture);
            }
            _textures.Clear();
        }

        private void DestroyLightsLocked()
        {
            foreach (var record in _lights.Values)
            {
                R3D.DisableLight(record.Handle);
                R3D.DestroyLight(record.Handle);
            }
            _lights.Clear();

            if (_defaultLight is { } fallback)
            {
                R3D.DisableLight(fallback);
                R3D.DestroyLight(fallback);
                _defaultLight = null;
            }
        }

        private static RlColor ToRl(Vector4 color) => new(
            ToByte(color.X),
            ToByte(color.Y),
            ToByte(color.Z),
            ToByte(color.W));

        private static RlColor ToRl(Vector3 color, float energy = 1f) => new(
            ToByte(color.X * energy),
            ToByte(color.Y * energy),
            ToByte(color.Z * energy),
            (byte)255);

        private static byte ToByte(float value) =>
            (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
    }
}
