using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Godot;
using V12.Audio;
using V12.Basic.Building;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.GamePak;
using V12.Core.Input;
using V12.Core.Interfaces;
using V12.Core.Rendering;
using V12.Core.UI.Paper;
using V12.Hosting;
using V12.Pak;
using V12.Rendering;
using V12.Runtime;
using NovaV2.Host;
using NovaV2.Rendering;
using V12InputEvent = V12.Core.Input.InputEvent;
using RenderEnvironmentData = V12.Rendering.EnvironmentData;
using RenderWindowEvent = V12.Rendering.WindowEvent;

namespace NovaV2.Hosting;

/// <summary>
/// Minimal main-thread host for the push render contract. It composes a
/// <see cref="FrameHost"/> as the root's <see cref="IRenderFramePipeline"/>;
/// <see cref="GameRoot.V12Tick"/> runs the simulation and the frame host captures,
/// builds and submits the frame to <see cref="NovaV2Renderer"/>.
///
/// It owns input forwarding, audio, Paper UI layout, XR and gamepak discovery.
/// The renderer itself only sees the frame contract.
/// </summary>
public sealed class NovaV2Runtime : IDisposable
{
    private readonly GameRoot _root;
    private readonly Node3D _host;
    private readonly NovaV2RuntimeOptions _options;
    private readonly NovaV2Renderer _renderer;
    private readonly FrameHost _frameHost;
    private readonly GameRootAssetSource _assetSource;
    private readonly GodotPresentationHost _presentation;
    private readonly NovaV2InputHandler _inputHandler;
    private readonly GodotMouseCapture _mouseCapture;
    private readonly HostRuntime _runtime;
    private readonly NovaV2PerformanceSettings _performance;
    private readonly NovaV2XRService? _xr;
    private readonly int _initialWidth;
    private readonly int _initialHeight;
    private int _uiWidth;
    private int _uiHeight;
    private int _viewportWidth;
    private int _viewportHeight;
    private int _designWidth;
    private int _designHeight;
    private int _pendingUiWidth;
    private int _pendingUiHeight;
    private float _uiResizeTimer;

    private V12Host? _pakHost;
    private World? _cameraWorld;
    private IWorldElement? _fallbackCamera;
    private World? _fallbackWorld;
    private bool _cameraHandled;
    private int _cameraWaitTicks;
    private int _cameraCheckTicks;
    private long _tickCount;
    private long _fpsWindowStart = Stopwatch.GetTimestamp();
    private bool _fpsPrimed;
    private bool _disposed;
    private readonly Dictionary<string, TextureHandle> _skyboxTextures = new(StringComparer.OrdinalIgnoreCase);
    private static readonly bool DebugInput = InputDebugEnabled();

    private InputPointerKind _lastPointerKind = InputPointerKind.Mouse;
    private float _lastPointerPressure = 1f;
    private Godot.Vector2 _lastPointerTilt;
    private bool _lastPenInverted;
    private bool _loggedPen;
    private float _loggedPenPressure = -1f;

    private static bool InputDebugEnabled()
    {
        if (System.Environment.GetEnvironmentVariable("V12_MP_DEBUG") == "1")
            return true;

        return Array.IndexOf(OS.GetCmdlineUserArgs(), "--input-debug") >= 0 ||
               Array.IndexOf(OS.GetCmdlineArgs(), "--input-debug") >= 0;
    }

    public NovaV2Runtime(Node3D host, GameRoot root, NovaV2RuntimeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(root);

        _root = root;
        _host = host;
        _options = options ?? new NovaV2RuntimeOptions();
        _root.RenderInterpolation = _options.RenderInterpolation;
        _assetSource = new GameRootAssetSource(root);

        var windowSize = host.GetWindow().Size;
        var viewportSize = host.GetViewport().GetVisibleRect().Size;
        int configuredWidth = (int)ProjectSettings.GetSetting("display/window/size/viewport_width");
        int configuredHeight = (int)ProjectSettings.GetSetting("display/window/size/viewport_height");

        _initialWidth = windowSize.X > 128 ? windowSize.X :
            configuredWidth > 0 ? configuredWidth :
            viewportSize.X >= 1f ? (int)viewportSize.X : 1920;
        _initialHeight = windowSize.Y > 128 ? windowSize.Y :
            configuredHeight > 0 ? configuredHeight :
            viewportSize.Y >= 1f ? (int)viewportSize.Y : 1080;
        _viewportWidth = _initialWidth;
        _viewportHeight = _initialHeight;

        // Paper lays out in the project's design resolution; the presenter
        // stretches that surface to the real drawable. Using the raw phone
        // resolution here made every HUD element physically tiny on a 420dpi
        // panel because a 390px card stayed 390px out of 2424.
        _designWidth = configuredWidth > 0 ? configuredWidth : _initialWidth;
        _designHeight = configuredHeight > 0 ? configuredHeight : _initialHeight;
        _uiWidth = _designWidth;
        _uiHeight = _designHeight;

        _renderer = new NovaV2Renderer(host);
        _renderer.UiScaleChanged += OnUiScaleChanged;
        _presentation = new GodotPresentationHost(host.GetWindow());
        _presentation.WindowEvent += OnWindowEvent;
        root.Registry.RegisterOrReplace("IWindowService", new GodotWindowService(host.GetWindow()));
        root.Registry.RegisterOrReplace("IUiPresentation", _renderer);

        _performance = new NovaV2PerformanceSettings();
        root.Registry.RegisterOrReplace("IPerformanceSettings", _performance);
        _performance.TargetFps = _options.TargetFps;
        _renderer.ReportFps(_options.TargetFps);

        EnvironmentProvider = CaptureEnvironment;

        _inputHandler = new NovaV2InputHandler();
        NovaV2InputHandler.DebugGamepad = DebugInput;
        // Pad axes are cleared by InputActionMap at the end of every fixed step.
        // Refresh them before the next step so a 120 Hz simulation does not read
        // zero movement on the second step of a rendered frame.
        _root.OnFixedUpdate += RefreshGamepad;
        // Same contract for the XR controllers: an action map drops name axes at
        // the end of each fixed step, so a frame that runs two steps would read a
        // released trigger/stick on the second. Re-publish after every step.
        _root.OnFixedUpdate += RefreshXrInput;
        // Audio and Paper belong to the renderer-agnostic host runtime. The
        // Godot adapter supplies only the platform image decoder and the
        // renderer viewport resolver.
        _runtime = new HostRuntime(root, new HostRuntimeOptions
        {
            UiWidth = _uiWidth,
            UiHeight = _uiHeight,
            UiScale = Math.Clamp(_renderer.UiScale, 0.5f, 5f),
            AudioOptions = new AudioEngineOptions
            {
                SampleRate = 48_000,
                Channels = 2,
                BufferSize = 256,
                MaxChannels = 128,
                EnableInput = _options.EnableAudioInput,
                OutputDeviceName = string.IsNullOrWhiteSpace(_options.AudioDeviceName)
                    ? null
                    : _options.AudioDeviceName,
                InputDeviceName = string.IsNullOrWhiteSpace(_options.AudioInputDeviceName)
                    ? null
                    : _options.AudioInputDeviceName,
            },
            UiImageSource = new GodotUiImageSource(_assetSource),
            ViewportTextureProvider = viewId => new PaperTextureRef(viewId),
        });

        // Pointer capture is a host service: gameplay calls Capture/Release
        // through IMouseCapture and never reaches for Godot's Input API.
        _mouseCapture = new GodotMouseCapture();
        _mouseCapture.CaptureChanged += captured =>
        {
            _inputHandler.MouseCaptured = captured;
            if (root.Registry.Get<InputService>() is { } capturedInput)
                capturedInput.MouseLocked = captured;
        };
        root.Registry.Register("IMouseCapture", _mouseCapture);
        _inputHandler.MouseCaptured = _mouseCapture.IsCaptured;

        var inputService = root.Registry.Get<InputService>()
                           ?? throw new InvalidOperationException("InputService is not registered.");
        root.Registry.RegisterOrReplace("IViewportRegistry", _renderer);
        root.Registry.RegisterOrReplace("IRendererStatus", _renderer);

        _frameHost = new FrameHost(root, _runtime, _renderer, new FrameHostOptions
        {
            Width = _initialWidth,
            Height = _initialHeight,
            TextureLoader = path => GodotTextureLoader.Load(path, _assetSource),
            SvgRasterizer = GodotTextureLoader.LoadSvgContent,
            Input = inputService,
            // NovaV2 composites the UI as a full-screen overlay, so the engine
            // owns the target and names it in RenderFrame.PresentTarget. The
            // runtime never creates or names a UI target itself.
            ScreenUiTargetPolicy = UiTargetPolicy.OwnTarget,
            EnvironmentProvider = () => EnvironmentProvider(_root),
        });

        // XR runs before capture so the rendered hands and headset camera share
        // the pose the simulation just produced.
        _frameHost.BeforeCapture += () => _xr?.SyncOriginAfterSimulation();
        _frameHost.PresentTargetChanged += target =>
        {
            if (target is { } present)
                _renderer.PresentRenderTarget(present);
        };

        // The engine loop calls the frame host after it advances the simulation.
        // GameRoot owns none of the capture/build/submit work.
        _root.RenderPipeline = _frameHost;

        // XR is always *available* unless the host opts out. Creating the
        // service builds the rig but does not initialise OpenXR; StartXR is the
        // explicit "go into XR now" signal, so the same build runs flat on a
        // phone and can enter VR later from gameplay.
        if (_options.EnableXR)
            _xr = new NovaV2XRService(host, root, inputService, start: _options.StartXR);

        // A --game hot-reload service is registered before this runtime exists.
        // Its world swap recreates the Player/XR elements, so drop the XR cache
        // as soon as the new tree is in place.
        if (_xr is not null &&
            root.Registry.Get<NovaV2HotReloadService>("NovaV2HotReload") is { } hotReload)
        {
            hotReload.WorldReloaded += _xr.InvalidateElements;
        }

        if (_options.LockMouseOnStart)
            SetMouseCaptured(true);

        // Content (paks, gamepaks, worlds) must load before the engine
        // initializes services: a gamepak registers its gameplay systems from
        // its own Initialize(), and GameRoot.Initialize is what calls
        // IGameService.Initialize on everything registered. Doing it the other
        // way round leaves pak-loaded games with uninitialised physics.
        LoadContent();

        // A tool pak can own the whole window. Match the OS/window clear to its
        // backdrop so a transparent UI target never composites over the light
        // Godot default. Authored colors are sRGB; the renderer is linear.
        if (_root.Registry.Get<V12.Core.UI.Paper.IUiBackdrop>() is { Enabled: true } backdrop)
        {
            var backdropColor = new Color(
                backdrop.Color.X,
                backdrop.Color.Y,
                backdrop.Color.Z,
                1f);

            // The rendering-server clear is used in output (sRGB) space, so it
            // takes the authored colour directly. The 3D environment below is
            // linear, which is why it goes through the conversion.
            RenderingServer.SetDefaultClearColor(backdropColor);

            static float SrgbToLinear(float c)
                => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

            var linearBackdrop = new Color(
                SrgbToLinear(backdrop.Color.X),
                SrgbToLinear(backdrop.Color.Y),
                SrgbToLinear(backdrop.Color.Z),
                1f);

            // The screen UI is composited over the main window world. Give that
            // world the same backdrop so a dark editor surface is not fighting
            // the host's default clear. This only covers the frames before the
            // renderer submits: NovaV2Renderer takes the World3D environment
            // slot back on its first frame so the captured scene environment
            // is what actually renders.
            _host.GetViewport().World3D.Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color,
                BackgroundColor = linearBackdrop,
            };
        }

        _root.Initialize();
    }

    public GameRoot Root => _root;
    public NovaV2Renderer Renderer => _renderer;
    public RenderFrameProducer Producer => _frameHost.Producer;
    public GodotPresentationHost Presentation => _presentation;
    public NovaV2InputHandler InputHandler => _inputHandler;
    public GodotMouseCapture MouseCapture => _mouseCapture;
    public IAudioEngine Audio => _runtime.Audio;
    public bool IsDisposed => _disposed;
    public bool LockMouseOnStart { get; set; }

    /// <summary>
    /// XR rig and tracking service. Present by default; OpenXR only starts when
    /// requested (<c>StartXR</c>, <c>--xr on</c>, a manifest <c>"Xr": true</c>,
    /// or <see cref="EnableXR"/>).
    /// </summary>
    public NovaV2XRService? XR => _xr;

    /// <summary>True while the viewport is rendering to the headset.</summary>
    public bool IsXRActive => _xr?.IsAvailable == true;

    /// <summary>
    /// Enter XR during gameplay, in this process. Returns false when OpenXR
    /// cannot start (no headset, no runtime, or the host passed
    /// <c>EnableXR = false</c>); the game keeps rendering flat and nothing polls
    /// in the background. Call it again later to retry.
    /// </summary>
    public bool EnableXR()
    {
        bool active = _xr?.Enable() == true;
        SyncXRRenderState();
        return active;
    }

    /// <summary>
    /// Stop rendering to the headset. The OpenXR session stays up, so
    /// <see cref="EnableXR"/> is immediate; the game continues flat.
    /// </summary>
    public void DisableXR()
    {
        _xr?.Disable();
        SyncXRRenderState();
    }

    /// <summary>Flip XR on/off and return the new active state.</summary>
    public bool ToggleXR()
    {
        bool active = _xr?.Toggle() == true;
        SyncXRRenderState();
        return active;
    }

    /// <summary>
    /// Pushes the XR state into the renderer immediately, so a toggle from
    /// gameplay applies to the frame that is already being built instead of
    /// one frame later, then requests a capture.
    /// </summary>
    private void SyncXRRenderState()
    {
        bool active = _xr?.IsAvailable == true;
        _renderer.XREnabled = active;
        _performance.SetXrActive(active);
        ForceRender();
    }

    /// <summary>Environment source. Replace to supply host-owned skyboxes or effects.</summary>
    public Func<GameRoot, RenderEnvironmentData> EnvironmentProvider { get; set; }

    /// <summary>
    /// Main-thread frame entry: forwards input, updates XR, then runs
    /// <see cref="GameRoot.V12Tick"/>, which advances the simulation and calls
    /// this runtime's render pipeline.
    /// </summary>
    public void Tick(float deltaTime)
    {
        ThrowIfDisposed();

        // Re-check the fallback camera periodically: a bootstrap-built scene
        // (player rig and camera added on the first fixed tick, after startup)
        // must be able to reclaim the view from the host's fallback camera.
        if (++_cameraCheckTicks >= 15)
        {
            _cameraCheckTicks = 0;
            EnsureWorldCamera();
        }

        SyncViewportSize();

        // Report the loop rate, not the rendered-frame rate: the host renders on
        // demand, so Godot's frame counter under-reports an idle editor badly.
        _tickCount++;
        double fpsElapsed = (Stopwatch.GetTimestamp() - _fpsWindowStart) / (double)Stopwatch.Frequency;
        if (fpsElapsed >= 1.0)
        {
            // The first window includes content load and the first UI build. It
            // is not a frame-rate sample, so skip it instead of flashing "2 fps".
            if (!_fpsPrimed)
            {
                _fpsPrimed = true;
            }
            else
            {
                _renderer.ReportFps((int)Math.Round(_tickCount / fpsElapsed));
            }

            _tickCount = 0;
            _fpsWindowStart = Stopwatch.GetTimestamp();
        }

        if (_uiResizeTimer > 0f)
        {
            _uiResizeTimer -= deltaTime;
            if (_uiResizeTimer <= 0f)
                ApplyUiSize(_pendingUiWidth, _pendingUiHeight);
        }

        // Input uses the state from the previous frame (tracking is not updated
        // yet); the renderer is told after XR has had its turn this frame.
        bool xrAvailable = _xr?.IsAvailable == true;

        var inputService = _root.Registry.Get<InputService>();
        if (inputService is not null)
        {
            bool escape = _inputHandler.ProcessFrame(inputService, xrAvailable, _root);
            if (escape)
                _mouseCapture.SetCaptured(!_mouseCapture.IsCaptured);
        }

        // XR poses and controller events must land before the world ticks, so
        // gameplay reads this frame's tracking rather than last frame's.
        _xr?.Update();

        // Update can activate XR (a retry succeeded) or drop back to flat (the
        // runtime stopped); the renderer and frame cap need that before this
        // frame builds.
        bool xrActive = _xr?.IsAvailable == true;
        _performance.SetXrActive(xrActive);
        _renderer.XREnabled = xrActive;

        // V12Tick runs the fixed-step simulation, then calls the frame host's
        // IRenderFramePipeline.Render for the frame.
        _root.V12Tick(deltaTime);
    }

    public void ForceRender() => _frameHost.ForceFrame();

    public void HandleInputEvent(Godot.InputEvent inputEvent)
    {
        var inputService = _root.Registry.Get<InputService>();
        if (inputService is null)
            return;

        // Pointer/key/text events change Paper's hover, focus and caret state.
        // Raw gamepad events are published every frame and must not force a UI
        // step; Paper does not consume them.
        if (inputEvent is not (InputEventJoypadButton or InputEventJoypadMotion))
            _frameHost.ForceUi();

        if (DebugInput)
        {
            if (inputEvent is Godot.InputEventKey { Echo: false } key)
                GD.Print($"[NovaV2.Input] key physical={key.PhysicalKeycode} " +
                         $"keycode={key.Keycode} device={key.Device} pressed={key.Pressed}");
            else if (inputEvent is Godot.InputEventMouseButton button)
                GD.Print($"[NovaV2.Input] mouse {button.ButtonIndex} pressed={button.Pressed}");
        }

        switch (inputEvent)
        {
            // Android touch has no mouse device. Godot can emulate one from
            // touch, but that path is invisible to the host and misses the
            // two-finger gestures we need later. Translate the primary touch
            // explicitly (emulation is disabled in project.godot).
            case Godot.InputEventScreenTouch touch when touch.Index == 0:
            {
                if (DebugInput)
                    Godot.GD.Print($"[NovaV2.Input] touch {touch.Index} " +
                                   $"pressed={touch.Pressed} at {touch.Position}");
                var pointer = UiPointer(touch.Position);
                SendPointerMove(
                    inputService, touch.Position, pointer,
                    InputPointerKind.Touch, 1f, Godot.Vector2.Zero, penInverted: false);
                inputService.SendEvent(new V12InputEvent
                {
                    Type = touch.Pressed ? InputEventType.ButtonDown : InputEventType.ButtonUp,
                    Name = "mouse_left",
                    Button = PointerButton.Left,
                    IsPressed = touch.Pressed,
                    Pointer = pointer,
                    PointerNormalized = NormalizedPointer(touch.Position),
                    PointerKind = InputPointerKind.Touch,
                    Pressure = 1f,
                });
                _frameHost.ForceFrame();
                break;
            }

            case Godot.InputEventScreenDrag drag when drag.Index == 0:
                if (DebugInput)
                    Godot.GD.Print($"[NovaV2.Input] drag {drag.Index} at {drag.Position}");
                SendPointerMove(
                    inputService, drag.Position, UiPointer(drag.Position),
                    InputPointerKind.Touch, 1f, Godot.Vector2.Zero, penInverted: false);
                _frameHost.ForceFrame();
                break;

            case Godot.InputEventMouseMotion motion:
                _inputHandler.AccumulateMouseLook(motion.Relative);

                bool pen = motion.PenInverted ||
                           motion.Tilt.LengthSquared() > 1e-8f ||
                           (motion.Pressure > 0.001f && motion.Pressure < 0.999f);
                var kind = pen ? InputPointerKind.Pen : InputPointerKind.Mouse;
                float pressure = pen ? motion.Pressure : 1f;
                if (pen)
                {
                    _lastPointerKind = kind;
                    _lastPointerPressure = Math.Clamp(pressure, 0f, 1f);
                    _lastPointerTilt = motion.Tilt;
                    _lastPenInverted = motion.PenInverted;

                    if (!_loggedPen)
                    {
                        _loggedPen = true;
                        Godot.GD.Print(
                            $"[NovaV2.Input] Pen tablet detected (pressure {_lastPointerPressure:0.###}, " +
                            $"tilt {motion.Tilt.X:0.###},{motion.Tilt.Y:0.###}).");
                    }

                    if (DebugInput && Math.Abs(_lastPointerPressure - _loggedPenPressure) > 0.05f)
                    {
                        _loggedPenPressure = _lastPointerPressure;
                        Godot.GD.Print(
                            $"[NovaV2.Input] pen pressure={_lastPointerPressure:0.###} " +
                            $"tilt={motion.Tilt.X:0.###},{motion.Tilt.Y:0.###} inverted={motion.PenInverted}");
                    }
                }
                else
                {
                    _lastPointerKind = InputPointerKind.Mouse;
                    _lastPointerPressure = 1f;
                    _lastPointerTilt = Godot.Vector2.Zero;
                    _lastPenInverted = false;
                }

                SendPointerMove(
                    inputService, motion.Position, UiPointer(motion.Position),
                    kind, _lastPointerPressure, _lastPointerTilt, _lastPenInverted);
                _frameHost.ForceFrame();
                break;

            case Godot.InputEventMouseButton button:
                if (button.ButtonIndex is Godot.MouseButton.WheelUp or Godot.MouseButton.WheelDown
                    or Godot.MouseButton.WheelLeft or Godot.MouseButton.WheelRight)
                {
                    float wheel = button.ButtonIndex switch
                    {
                        Godot.MouseButton.WheelUp => 1f,
                        Godot.MouseButton.WheelDown => -1f,
                        Godot.MouseButton.WheelLeft => -1f,
                        _ => 1f,
                    };
                    inputService.SendEvent(new V12InputEvent
                    {
                        Type = InputEventType.Axis,
                        Name = "ui_wheel",
                        Value = wheel,
                        Pointer = UiPointer(button.Position),
                    });
                }
                else
                {
                    var pointerButton = button.ButtonIndex switch
                    {
                        Godot.MouseButton.Left => PointerButton.Left,
                        Godot.MouseButton.Right => PointerButton.Right,
                        Godot.MouseButton.Middle => PointerButton.Middle,
                        Godot.MouseButton.Xbutton1 => PointerButton.Button4,
                        Godot.MouseButton.Xbutton2 => PointerButton.Button5,
                        _ => PointerButton.None,
                    };

                    inputService.SendEvent(new V12InputEvent
                    {
                        Type = button.Pressed ? InputEventType.ButtonDown : InputEventType.ButtonUp,
                        Name = "mouse_" + pointerButton.ToString().ToLowerInvariant(),
                        Button = pointerButton,
                        IsPressed = button.Pressed,
                        Pointer = UiPointer(button.Position),
                        PointerNormalized = NormalizedPointer(button.Position),
                        PointerKind = _lastPointerKind,
                        Pressure = _lastPointerPressure,
                        Tilt = new System.Numerics.Vector2(_lastPointerTilt.X, _lastPointerTilt.Y),
                        PenInverted = _lastPenInverted,
                    });
                }
                _frameHost.ForceFrame();
                break;

            case Godot.InputEventKey key:
                // Every physical key edge is forwarded as a raw engine key so
                // games can bind their own actions to InputKey values instead of
                // relying on host-registered named actions.
                _inputHandler.ForwardKeyEdge(inputService, key);

                if (key.Pressed && !key.Echo && key.Unicode != 0)
                {
                    inputService.SendEvent(new V12InputEvent
                    {
                        Type = InputEventType.Char,
                        Character = char.ConvertFromUtf32((int)key.Unicode)[0],
                    });
                }
                _frameHost.ForceFrame();
                break;
        }
    }

    /// <summary>Maps a drawable-space pointer position onto the Paper design surface.</summary>
    private System.Numerics.Vector2 UiPointer(Godot.Vector2 position) =>
        new(
            position.X * _runtime.UiWidth / Math.Max(1, _viewportWidth),
            position.Y * _runtime.UiHeight / Math.Max(1, _viewportHeight));

    /// <summary>Maps a drawable-space pointer position to 0..1 across the drawable.</summary>
    private System.Numerics.Vector2 NormalizedPointer(Godot.Vector2 position) =>
        new(
            Math.Clamp(position.X / Math.Max(1, _viewportWidth), 0f, 1f),
            Math.Clamp(position.Y / Math.Max(1, _viewportHeight), 0f, 1f));

    private void SendPointerMove(
        InputService inputService,
        Godot.Vector2 position,
        System.Numerics.Vector2 uiPosition,
        InputPointerKind kind,
        float pressure,
        Godot.Vector2 tilt,
        bool penInverted)
    {
        inputService.SendEvent(new V12InputEvent
        {
            Type = InputEventType.PointerMove,
            Pointer = uiPosition,
            PointerNormalized = NormalizedPointer(position),
            PointerKind = kind,
            Pressure = Math.Clamp(pressure, 0f, 1f),
            Tilt = new System.Numerics.Vector2(tilt.X, tilt.Y),
            PenInverted = penInverted,
        });
    }

    public void SetMouseCaptured(bool captured)
    {
        _mouseCapture.SetCaptured(captured);
    }

    private void RefreshGamepad(float fixedDeltaTime)
    {
        if (_root.Registry.Get<InputService>() is { } input)
            _inputHandler.ForwardGamepad(input);
    }

    private void RefreshXrInput(float fixedDeltaTime) => _xr?.PublishInput();

    public void LoseDevice()
    {
        ThrowIfDisposed();
        _renderer.LoseDevice();
    }

    public void RecoverDevice()
    {
        ThrowIfDisposed();
        _renderer.RecoverDevice();
        _frameHost.ForceFrame();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // Stop the engine loop from calling into a disposed pipeline.
        if (ReferenceEquals(_root.RenderPipeline, _frameHost))
            _root.RenderPipeline = null;

        _root.OnFixedUpdate -= RefreshGamepad;
        _root.OnFixedUpdate -= RefreshXrInput;

        // Stop gamepaks and unload the pak while the services they may touch
        // (UI, audio, renderer) are still alive.
        _pakHost?.Dispose();

        _presentation.WindowEvent -= OnWindowEvent;
        _mouseCapture.Shutdown();
        if (_root.Registry.Get<NovaV2HotReloadService>("NovaV2HotReload") is { } hotReload)
        {
            hotReload.Dispose();
            _root.Registry.Unregister("NovaV2HotReload");
        }
        _xr?.Dispose();
        _frameHost.Dispose();
        _runtime.Dispose();

        foreach (var skybox in _skyboxTextures.Values)
        {
            if (skybox.IsValid)
                _renderer.DestroyTexture(skybox);
        }
        _skyboxTextures.Clear();

        _renderer.Dispose();
        _presentation.Dispose();
    }

    private void OnWindowEvent(RenderWindowEvent windowEvent)
    {
        if (windowEvent.Kind == WindowEventKind.FocusLost)
        {
            // The OS frees the cursor when the window loses focus. Mirror that
            // in the capture service, or the next capture request is a no-op and
            // the pointer can never be locked again.
            SetMouseCaptured(false);
        }

        if (windowEvent.Kind == WindowEventKind.Resize)
        {
            ApplyViewportSize(windowEvent.Width, windowEvent.Height);
            // The producer resizes the UI target from the next UiFrameContext;
            // the host no longer owns that target.
        }
    }

    private void ApplyViewportSize(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width == _viewportWidth && height == _viewportHeight)
            return;

        _viewportWidth = width;
        _viewportHeight = height;
        _frameHost.Resize(width, height);
        // Rebuild the Paper surface at the new size so text is crisp at native
        // resolution instead of a 1280x720 layout stretched to the window.
        // Debounced: a live drag changes size every frame, and rebuilding the
        // layout per frame would thrash the atlas and the dock.
        // UI scale shrinks the design surface, which the presenter stretches to
        // the window. A 0.8 surface makes every control 25% larger on screen.
        // Android keeps the authored design resolution here: the window is a
        // 2424x1080 drawable but the editor/launcher layout is authored at
        // 1280x720. Laying out at the raw drawable put the launcher frame
        // mostly outside its own Paper surface (only the backdrop remained).
        float scale = Math.Clamp(_renderer.UiScale, 0.5f, 5f);
        int baseWidth = OperatingSystem.IsAndroid() ? _designWidth : width;
        int baseHeight = OperatingSystem.IsAndroid() ? _designHeight : height;
        _pendingUiWidth = Math.Max(1, (int)MathF.Round(baseWidth / scale));
        _pendingUiHeight = Math.Max(1, (int)MathF.Round(baseHeight / scale));
        _uiResizeTimer = 0.12f;
        _frameHost.ForceFrame();
    }

    private void OnUiScaleChanged()
    {
        float scale = Math.Clamp(_renderer.UiScale, 0.5f, 5f);
        int baseWidth = OperatingSystem.IsAndroid() ? _designWidth : _viewportWidth;
        int baseHeight = OperatingSystem.IsAndroid() ? _designHeight : _viewportHeight;
        _pendingUiWidth = Math.Max(1, (int)MathF.Round(baseWidth / scale));
        _pendingUiHeight = Math.Max(1, (int)MathF.Round(baseHeight / scale));
        _uiResizeTimer = 0.02f;
        _frameHost.ForceFrame();
    }

    private void ApplyUiSize(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        float scale = Math.Clamp(_renderer.UiScale, 0.5f, 5f);
        _runtime.ResizeUi(width, height, scale);
        _frameHost.ForceFrame();
        Godot.GD.Print($"[NovaV2] UI surface -> {width}x{height} @ {scale}x");
        V12.Core.GameRoot.Log?.Information(
            "[NovaV2] UI surface -> {W}x{H} @ {Scale}x", width, height, scale);
    }

    /// <summary>
    /// Re-reads the drawable size every frame. A fullscreen toggle does not always
    /// deliver a resize event on every platform, and a stale size leaves the
    /// screen UI short of the bottom edge (and its input region short with it).
    /// </summary>
    private void SyncViewportSize()
    {
        if (!GodotObject.IsInstanceValid(_host))
            return;

        var size = _host.GetWindow().Size;
        ApplyViewportSize(size.X, size.Y);
    }

    private void LoadContent()
    {
        var (assemblyLoader, assemblyFinder) = SetupAssemblyLoadContext();

        bool startedAny = false;

        string? pakResource = _options.PakResource;
        if (!string.IsNullOrWhiteSpace(pakResource) && !Godot.FileAccess.FileExists(pakResource))
            pakResource = null;

        // A host that only knows about PakPath can still pass `res://...`.
        if (pakResource is null &&
            _options.PakPath is { } resourcePath &&
            (resourcePath.StartsWith("res://", StringComparison.OrdinalIgnoreCase) ||
             resourcePath.StartsWith("user://", StringComparison.OrdinalIgnoreCase)))
        {
            if (Godot.FileAccess.FileExists(resourcePath))
                pakResource = resourcePath;
        }

        bool pakFileExists = !string.IsNullOrWhiteSpace(_options.PakPath) && File.Exists(_options.PakPath);

        // Content selection, loading, shader registration and gamepak startup
        // belong to the engine-side host. The shell only translates Godot
        // resource paths, which System.IO cannot see inside a package.
        var hostOptions = new V12HostOptions
        {
            ContentDirectory = AppContext.BaseDirectory,
            UserDirectory = ProjectSettings.GlobalizePath("user://"),
            // An embedded mobile pak extracts into user:// where the OS does
            // not clear it; V12_PAK_CACHE still wins inside the host.
            PakCacheDirectory = OS.HasFeature("mobile")
                ? ProjectSettings.GlobalizePath("user://v12paks")
                : null,
            ShaderDirectory = _options.ShaderDirectory,
            AssemblyLoader = assemblyLoader,
            AssemblyFinder = assemblyFinder,
            // Content loads first so a gamepak can register its systems;
            // GameRoot.Initialize runs after this method returns.
            InitializeRoot = false,
        };

        if (pakResource is not null)
        {
            hostOptions.OpenPak = () => GodotPakStream.Open(pakResource);
            hostOptions.EmbeddedPakName = pakResource;
        }
        else if (pakFileExists)
        {
            hostOptions.PakPath = _options.PakPath;
        }

        try
        {
            _pakHost = new V12Host(_root, hostOptions).Start();

            foreach (var diagnostic in _pakHost.Diagnostics)
                ReportPakDiagnostic(diagnostic);

            DiagnosticOverlay.Show(_host, _pakHost.Diagnostics, _xr);

            if (_pakHost.Source is not null && _pakHost.Pak is not null)
            {
                GD.Print($"[NovaV2] Loaded pak '{Path.GetFileName(_pakHost.Source.Path)}' " +
                         $"({_pakHost.Pak.LoadedWorlds.Count} world(s), " +
                         $"{_pakHost.Pak.LoadedGamepaks} gamepak(s)).");
            }

            startedAny = _root.Gamepaks.Gamepaks.Count > 0;
        }
        catch (V12PakLoadException ex)
        {
            // The host already logged the structured diagnostic; surface the same
            // message in the engine log and on screen so a headset sees it.
            DiagnosticOverlay.Show(_host, new[] { ex.Diagnostic }, _xr);
            GD.PushError($"[NovaV2] {ex.Message}");
        }
        catch (Exception ex)
        {
            var diagnostic = new V12PakDiagnostic(
                V12DiagnosticSeverity.Error,
                "V12PAK001",
                "The game failed to start.",
                ex.Message,
                "Check the log for the failing step.");

            DiagnosticOverlay.Show(_host, new[] { diagnostic }, _xr);
            GD.PushError($"[NovaV2] Failed to load pak: {ex.Message}");
        }

        if (!string.IsNullOrWhiteSpace(_options.GamepakDirectory) &&
            Directory.Exists(_options.GamepakDirectory))
        {
            _root.LoadGamepacks(_options.GamepakDirectory);
        }

        if (_options.GamepakAssemblies is { Count: > 0 })
        {
            foreach (var assembly in _options.GamepakAssemblies)
            {
                string assemblyName = assembly.GetName().Name ?? string.Empty;
                bool alreadyLoaded = _root.Gamepaks.Gamepaks.Any(p =>
                    string.Equals(
                        p.GetType().Assembly.GetName().Name,
                        assemblyName,
                        StringComparison.OrdinalIgnoreCase));
                if (alreadyLoaded)
                    continue;

                try
                {
                    if (_root.LoadGamepacksFromAssembly(assembly) > 0)
                        startedAny = true;
                }
                catch (Exception ex)
                {
                    GD.PrintErr($"[NovaV2] Failed to load gamepaks from '{assemblyName}': {ex.Message}");
                }
            }
        }

        if (!startedAny && !string.IsNullOrWhiteSpace(_options.ForceGamepak))
        {
            var pak = _root.Gamepaks.FindByName(_options.ForceGamepak);
            if (pak is not null)
            {
                pak.OnStart();
                startedAny = true;
            }
            else
            {
                GD.PrintErr($"[NovaV2] Gamepak '{_options.ForceGamepak}' was not found.");
            }
        }

        if (!startedAny && _options.AutoStartFirstGamepak)
        {
            var pak = _root.Gamepaks.Gamepaks.FirstOrDefault();
            if (pak is not null)
            {
                pak.OnStart();
                startedAny = true;
            }
        }

        if (!startedAny &&
            _options.CreateEmptyWorldIfNoPak &&
            _root.Worlds.Count == 0 &&
            _root.SelectedWorld is null)
        {
            _root.CreateWorld("Empty");
        }

        if (_root.SelectedWorld is null && _root.Worlds.Count > 0)
            _root.SelectWorld(_root.Worlds[0]);

        EnsureWorldCamera();
    }

    /// <summary>
    /// A world with no <see cref="CameraComponent"/> only draws the sky, which
    /// looks like a broken build. Add a plain view camera and say so, once per
    /// selected world, so a scene can be built and run before anyone places a
    /// gameplay camera.
    ///
    /// A gameplay world owns its own view: <c>PlayerComponent</c> creates a
    /// camera and <c>PlayerViewRigComponent</c> drives an authored one. Adding
    /// this demo camera there leaves two <c>IsCurrent</c> cameras, and a view
    /// with no explicit camera can bind the one that happens to come first in
    /// scene order instead of the player's. Leave those worlds alone and let
    /// the game author the camera it means.
    ///
    /// Bootstrap-built scenes break the "already present at startup" check:
    /// their world contains only a bootstrap element when this runs, the
    /// fallback is added, and the scene's own camera appears a tick later -
    /// leaving the fallback current and the player view dead. So the fallback
    /// is only added after a short grace period (about 15 frames, long enough
    /// for a first-tick bootstrap build), and it is withdrawn as soon as the
    /// world supplies its own view (a player rig or any other camera).
    /// <see cref="Tick"/> re-checks periodically; see <see cref="_fallbackCamera"/>.
    /// </summary>
    private void EnsureWorldCamera()
    {
        var world = _root.SelectedWorld;
        if (world == null) return;

        if (!ReferenceEquals(world, _cameraWorld))
        {
            RemoveFallbackCamera();
            _cameraWorld = world;
            _cameraHandled = false;
            _cameraWaitTicks = 0;
        }

        if (_fallbackCamera is not null)
        {
            if (OwningGameplayView(world) || HasCameraOtherThan(world, _fallbackCamera))
            {
                GD.Print(
                    $"[NovaV2] Removing fallback camera; world '{world.WorldName}' now provides its own view.");
                RemoveFallbackCamera();
                _cameraHandled = true;
            }

            return;
        }

        if (_cameraHandled)
            return;

        if (world.FindElementWithComponentRecursive<CameraComponent>() != null)
        {
            _cameraHandled = true;
            return;
        }

        if (OwningGameplayView(world))
        {
            GD.PushWarning(
                $"[NovaV2] World '{world.WorldName}' has no camera but owns a player view; " +
                "not adding a fallback camera. Author a CameraComponent for the player.");
            _cameraHandled = true;
            return;
        }

        // Grace period for scenes built by a bootstrap component on the first
        // fixed tick: their player rig and camera appear a few frames after
        // startup, after this check would otherwise have added the fallback.
        if (++_cameraWaitTicks < 2)
            return;

        var camera = new Element("GameCamera");
        camera.SetPosition(0f, 2f, 6f);
        // Runtime-only: a host-added default must never be saved into the scene.
        camera.AddComponent(new NonPersistentComponent());
        camera.AddComponent(new CameraComponent
        {
            IsCurrent = true,
            Fov = 60f,
            NearClip = 0.05f,
            FarClip = 500f,
        });
        world.AddElement(camera);
        _fallbackCamera = camera;
        _fallbackWorld = world;

        GD.PushWarning(
            $"[NovaV2] World '{world.WorldName}' has no camera; added a default view camera.");
    }

    private void RemoveFallbackCamera()
    {
        if (_fallbackCamera is not null && _fallbackWorld is not null)
        {
            try
            {
                _fallbackWorld.RemoveElement(_fallbackCamera);
            }
            catch
            {
                // The world may already be mid-teardown; nothing to clean up.
            }
        }

        _fallbackCamera = null;
        _fallbackWorld = null;
    }

    private static bool HasCameraOtherThan(World world, IWorldElement fallback)
    {
        foreach (var root in world.Root)
        {
            if (HasCameraOtherThan(root, fallback))
                return true;
        }

        return false;
    }

    private static bool HasCameraOtherThan(IWorldElement element, IWorldElement fallback)
    {
        if (!ReferenceEquals(element, fallback)
            && element.GetComponent<CameraComponent>() is not null)
        {
            return true;
        }

        foreach (var child in element.Children)
        {
            if (HasCameraOtherThan(child, fallback))
                return true;
        }

        return false;
    }

    /// <summary>
    /// True when a player stack in the world supplies or drives the view, so a
    /// host camera would compete with it.
    /// </summary>
    private static bool OwningGameplayView(World world)
        => world.FindElementWithComponentRecursive<PlayerViewRigComponent>() != null
           || world.FindElementWithComponentRecursive<PlayerRigComponent>() != null;

    /// <summary>
    /// Prints a pak diagnostic through Godot so it reaches the console and
    /// <c>adb logcat</c>, not just the Serilog file.
    /// </summary>
    private static void ReportPakDiagnostic(V12PakDiagnostic diagnostic)
    {
        string text = $"[NovaV2] {diagnostic.Code} {diagnostic.Message}";
        if (!string.IsNullOrWhiteSpace(diagnostic.Detail))
            text += $"\n  Detail: {diagnostic.Detail!.Trim()}";
        if (!string.IsNullOrWhiteSpace(diagnostic.Suggestion))
            text += $"\n  Fix: {diagnostic.Suggestion!.Trim()}";

        if (diagnostic.Severity == V12DiagnosticSeverity.Error)
            GD.PushError(text);
        else
            GD.PushWarning(text);
    }

    private static (Func<string, Assembly>? Loader, Func<string, Assembly?>? Finder) SetupAssemblyLoadContext()
    {
        var context = AssemblyLoadContext.GetLoadContext(typeof(NovaV2Runtime).Assembly);
        if (context is null)
            return (null, null);

        Func<string, Assembly> loader = path => context.LoadFromAssemblyPath(path);
        Func<string, Assembly?> finder = name => context.Assemblies
            .FirstOrDefault(a => string.Equals(
                a.GetName().Name,
                name,
                StringComparison.OrdinalIgnoreCase));

        GamepackLoader.AssemblyLoader = loader;
        GamepackLoader.AssemblyFinder = finder;

        return (loader, finder);
    }

    private RenderEnvironmentData CaptureEnvironment(GameRoot root) =>
        RenderEnvironmentCapture.Capture(root, GetSkyboxTexture);

    /// <summary>
    /// Resolves an environment skybox path to a GPU texture once. The handle is
    /// cached by path, so switching worlds back and forth does not thrash it;
    /// all cached handles are released with the runtime.
    /// </summary>
    private TextureHandle? GetSkyboxTexture(string path)
    {
        if (_skyboxTextures.TryGetValue(path, out var existing))
            return existing;

        var data = GodotTextureLoader.Load(path, _assetSource);
        if (data is null)
            return null;

        var handle = _renderer.CreateTexture(data);
        _skyboxTextures[path] = handle;
        return handle;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(NovaV2Runtime));
    }
}
