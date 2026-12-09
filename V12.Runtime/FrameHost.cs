using System;
using System.Numerics;
using V12.Core;
using V12.Core.Diagnostics;
using V12.Core.Input;
using V12.Core.Interfaces.Renderer;
using V12.Core.Rendering;
using V12.Core.UI.Paper;
using V12.Rendering;
using RenderEnvironmentData = V12.Rendering.EnvironmentData;

namespace V12.Runtime;

/// <summary>
/// Composition options for <see cref="FrameHost"/>. The host supplies the
/// renderer-specific pieces (texture decoding, SVG rasterization, skybox upload
/// and environment capture); the frame host supplies the dirty/capture/submit
/// loop that every backend used to duplicate.
/// </summary>
public sealed class FrameHostOptions
{
    /// <summary>Initial drawable width in pixels. Shells call <see cref="FrameHost.Resize"/> after creation.</summary>
    public int Width { get; set; } = 1280;

    /// <summary>Initial drawable height in pixels.</summary>
    public int Height { get; set; } = 720;

    /// <summary>Where the screen-space UI view renders. Backends that present the UI themselves use <see cref="UiTargetPolicy.OwnTarget"/>.</summary>
    public UiTargetPolicy ScreenUiTargetPolicy { get; set; } = UiTargetPolicy.PresentSurface;

    /// <summary>Host-side texture decoder. Null leaves textures unresolved.</summary>
    public Func<string, TextureData?>? TextureLoader { get; set; }

    /// <summary>Optional inline SVG rasterizer for <c>SpriteComponent</c>/<c>SvgComponent</c>.</summary>
    public Func<string, int, int, TextureData?>? SvgRasterizer { get; set; }

    /// <summary>Optional skybox upload hook. The frame host passes it to the environment capture.</summary>
    public Func<string, TextureHandle?>? SkyboxResolver { get; set; }

    /// <summary>
    /// Environment source. The host closes over its own <see cref="GameRoot"/>
    /// and calls <see cref="RenderEnvironmentCapture.Capture"/>; the frame host
    /// never needs the root.
    /// </summary>
    public Func<RenderEnvironmentData>? EnvironmentProvider { get; set; }

    /// <summary>Input service used for world-canvas UI picking. Host-supplied.</summary>
    public InputService? Input { get; set; }

    /// <summary>When false the host does not lay out or capture Paper UI.</summary>
    public bool CaptureUi { get; set; } = true;

    /// <summary>
    /// Minimum seconds between UI re-layouts. Zero (the default) re-lays out
    /// Paper on every frame the UI model is dirty, so a large or constantly
    /// changing UI pays its layout cost inside that frame's tick - on the
    /// same thread the renderer presents from, which reads as a freeze.
    /// With an interval set, a dirty UI is captured at most this often;
    /// between captures the frame host reuses the last layout (the producer
    /// memoizes the unchanged PaperFrame, so re-appending it is cheap) and
    /// the pending dirty flag is kept, not consumed. Simulation and scene
    /// rendering stay at full rate; UI updates simply land at this cadence.
    /// <see cref="FrameHost.ForceFrame"/> always bypasses the interval.
    /// </summary>
    public float UiRebuildMinIntervalSeconds { get; set; }
}

/// <summary>
/// Renderer-agnostic frame loop shared by every host. It owns the dirty checks,
/// UI capture cache, environment diff, producer build, submit and lease release.
/// It never holds a <see cref="GameRoot"/>: the host passes an
/// <see cref="IRenderFrameSource"/> and its own <see cref="HostRuntime"/>.
/// </summary>
public sealed class FrameHost : IRenderFramePipeline, IDisposable
{
    private readonly IRenderFrameSource _source;
    private readonly HostRuntime _host;
    private readonly IRenderer _renderer;
    private readonly FrameHostOptions _options;
    private readonly RenderFrameProducer _producer;

    private RenderEnvironmentData? _lastEnvironment;
    private RenderTargetHandle? _lastPresentedTarget;
    private bool _presentedOnce;
    private bool _forceRender = true;
    private bool _forceUi = true;
    private float _time;
    private float _uiClock;
    private float _lastUiCaptureClock;
    private bool _hasCapturedUi;
    private bool _uiReady;
    private bool _disposed;

    public FrameHost(
        IRenderFrameSource source,
        HostRuntime host,
        IRenderer renderer,
        FrameHostOptions? options = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _options = options ?? new FrameHostOptions();

        _producer = new RenderFrameProducer(
            renderer,
            Math.Max(1, _options.Width),
            Math.Max(1, _options.Height),
            textureLoader: _options.TextureLoader,
            input: _options.Input,
            uiSource: _host.UiSource,
            svgRasterizer: _options.SvgRasterizer,
            renderTextures: (source as V12.Core.GameRoot)?.RenderTextures)
        {
            ScreenUiTargetPolicy = _options.ScreenUiTargetPolicy,
        };
    }

    /// <summary>The producer, exposed for resize, debug requests and tooling.</summary>
    public RenderFrameProducer Producer => _producer;

    /// <summary>
    /// True once a frame carrying non-empty screen UI has been submitted.
    /// Hosts can keep a loading screen up until this flips (the first layout
    /// of a large UI is a one-off cost the simulation should not stall on).
    /// Stays false when <see cref="FrameHostOptions.CaptureUi"/> is off or
    /// the game has no UI yet.
    /// </summary>
    public bool IsUiReady => _uiReady;

    public IRenderFrameSource Source => _source;
    public IRenderer Renderer => _renderer;

    /// <summary>Raised before capture, on the frame thread. XR uses this to sync its origin.</summary>
    public event Action? BeforeCapture;

    /// <summary>Raised when the frame names a different presentation target.</summary>
    public event Action<RenderTargetHandle?>? PresentTargetChanged;

    /// <summary>Request one frame, including a fresh UI layout.</summary>
    public void ForceFrame()
    {
        _forceRender = true;
        _forceUi = true;
    }

    /// <summary>Request a UI recapture without necessarily rebuilding 3D state.</summary>
    public void ForceUi() => _forceUi = true;

    /// <summary>Resize the offscreen producer. UI surface sizing stays with <see cref="HostRuntime.ResizeUi"/>.</summary>
    public void Resize(int width, int height)
    {
        _producer.Resize(Math.Max(1, width), Math.Max(1, height));
        ForceFrame();
    }

    public void Render(float deltaTime)
    {
        using var _zone = V12Profiler.BeginZone("Runtime.FrameHost.Render", V12Profiler.Colors.Runtime);

        ThrowIfDisposed();
        _uiClock += Math.Max(0f, deltaTime);

        BeforeCapture?.Invoke();

        RenderEnvironmentData environment;
        try
        {
            environment = _options.EnvironmentProvider?.Invoke() ?? RenderEnvironmentData.Default;
        }
        catch (Exception ex)
        {
            GameRoot.Log.Warning(ex, "[FrameHost] Environment capture failed; using defaults");
            environment = RenderEnvironmentData.Default;
        }

        bool environmentChanged = !Equals(environment, _lastEnvironment);
        bool dirty = _source.ConsumeRenderDirty();

        bool uiDirty = false;
        UIFrame capturedUi = new();
        PaperFrame paperFrame = new();
        if (_options.CaptureUi)
        {
            float uiInterval = _options.UiRebuildMinIntervalSeconds;
            bool throttled = uiInterval > 0f
                && !_forceUi
                && _hasCapturedUi
                && _host.UiDirty
                && (_uiClock - _lastUiCaptureClock) < uiInterval;
            if (throttled)
            {
                // Coalesce: reuse the last layout this frame. UiDirty is only
                // peeked at above, never consumed, so the first frame after
                // the interval still captures fresh UI.
                capturedUi = _host.LastUiFrame;
                paperFrame = _host.LastPaperFrame;
            }
            else
            {
                using (V12Profiler.BeginZone("Runtime.FrameHost.CaptureUi", V12Profiler.Colors.Runtime))
                    uiDirty = _host.CaptureUi(_forceUi, out capturedUi, out paperFrame);
                if (uiDirty)
                {
                    _hasCapturedUi = true;
                    _lastUiCaptureClock = _uiClock;
                }
            }
        }

        if (!environmentChanged && !dirty && !_forceRender && !uiDirty)
            return;

        _forceRender = false;
        _forceUi = false;
        _time += Math.Max(0f, deltaTime);
        _lastEnvironment = environment;

        FrameSnapshot snapshot;
        using (V12Profiler.BeginZone("Runtime.FrameHost.CaptureFrame", V12Profiler.Colors.Capture))
            snapshot = _source.CaptureFrame();
        var uiContext = new UiFrameContext(
            capturedUi,
            paperFrame,
            _host.UiWidth,
            _host.UiHeight,
            uiDirty,
            _host.UiPixelWidth,
            _host.UiPixelHeight);

        RenderFrameLease? lease;
        bool built;
        using (V12Profiler.BeginZone("Runtime.FrameHost.Build", V12Profiler.Colors.Renderer))
            built = _producer.TryBuild(snapshot, environment, _time, deltaTime, uiContext, out lease);
        if (!built || lease is null)
        {
            // Pool back-pressure: retry on the next tick instead of losing the dirty state.
            _forceRender = true;
            return;
        }

        var presentTarget = lease.Frame.PresentTarget;
        try
        {
            using (V12Profiler.BeginZone("Runtime.FrameHost.Submit", V12Profiler.Colors.Renderer))
                _renderer.Submit(lease);
        }
        catch
        {
            // Ownership only transfers on a successful return.
            lease.Release();
            throw;
        }

        if (paperFrame.Meshes.Count > 0)
            _uiReady = true;

        if (!_presentedOnce || presentTarget != _lastPresentedTarget)
        {
            _presentedOnce = true;
            _lastPresentedTarget = presentTarget;
            PresentTargetChanged?.Invoke(presentTarget);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _producer.Dispose();
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(FrameHost));
    }
}

/// <summary>
/// Host-side scene bootstrap helpers that must know the root. These stay out
/// of <see cref="FrameHost"/> so the frame pipeline itself has no engine
/// simulation dependency.
/// </summary>
public static class SceneBootstrap
{
    /// <summary>
    /// A world with no <see cref="V12.Components.CameraComponent"/> only draws
    /// the sky, which looks like a broken build. Add a plain view camera and
    /// say so, once per selected world, so a scene can be built and run before
    /// anyone places a gameplay camera.
    /// </summary>
    public static bool EnsureDefaultCamera(GameRoot root)
    {
        ArgumentNullException.ThrowIfNull(root);

        var world = root.SelectedWorld;
        if (world == null)
            return false;

        if (world.FindElementWithComponentRecursive<V12.Components.CameraComponent>() != null)
            return false;

        var camera = new Element("GameCamera")
        {
            LocalTransform = new TRS { Position = new Vector3(0f, 2f, 6f) },
        };
        camera.AddComponent(new V12.Components.CameraComponent
        {
            IsCurrent = true,
            Fov = 60f,
            NearClip = 0.05f,
            FarClip = 500f,
        });
        world.AddElement(camera);

        GameRoot.Log.Warning(
            "[SceneBootstrap] World '{World}' has no camera; added a default view camera.",
            world.WorldName);
        return true;
    }
}
