using Godot;
using System;
using System.Diagnostics;
using V12.Core;
using V12.Core.Diagnostics;
using V12.Pak;

namespace NovaV2.Hosting;

/// <summary>
/// Drop-in Godot host node for the v1 renderer contract. Add it under a scene
/// root, then build or load a world through <see cref="Runtime"/>. If no
/// <see cref="GameRoot"/> exists it creates one; use <see cref="Attach"/> to
/// supply a prepared root instead.
/// </summary>
[GlobalClass]
public partial class NovaV2HostNode : Node3D, IPerformanceStats
{
    [Export] public bool CreateRootIfMissing { get; set; } = true;
    [Export] public bool LockMouseOnStart { get; set; }
    [Export] public string PakPath { get; set; } = "";

    /// <summary>
    /// Embedded pak resource (<c>res://MyGame.v12pak</c>), used when the game
    /// ships the archive inside its own package instead of beside the
    /// executable. Takes precedence over <see cref="PakPath"/>.
    /// </summary>
    [Export] public string PakResource { get; set; } = "";
    [Export] public string ShaderDirectory { get; set; } = "";
    [Export] public string GamepakDirectory { get; set; } = "gamepaks";
    [Export] public string ForceGamepak { get; set; } = "";
    [Export] public bool AutoStartFirstGamepak { get; set; } = true;
    /// <summary>Create the XR rig. On by default; it stays inert until XR is
    /// requested, so one build runs flat or in VR.</summary>
    [Export] public bool EnableXR { get; set; } = true;

    /// <summary>Start OpenXR immediately. Same as <c>--xr on</c>; the game can
    /// also enable XR later through <see cref="NovaV2Runtime.EnableXR"/>.</summary>
    [Export] public bool StartXR { get; set; }

    private NovaV2Runtime? _runtime;
    private PakModHost? _mods;

    public NovaV2Runtime? Runtime => _runtime;
    public GameRoot? Root => _runtime?.Root;

    public override void _Ready()
    {
        SetProcessInput(true);

        // Android apps have no shell environment to set, so the same telemetry
        // is also reachable from the export preset's command_line/extra_args.
        _frameTelemetry =
            System.Environment.GetEnvironmentVariable("V12_FPS_LOG") == "1" ||
            CommandLineFlag("--fps-log");

        // Keyboard events only reach _Input when the game window is focused.
        // Launches from a terminal/IDE otherwise leave focus on the console and
        // make every keybind appear dead. Running as a game is not the editor,
        // so pulling the window forward is the expected behavior here.
        if (!Engine.IsEditorHint())
        {
            DisplayServer.WindowMoveToForeground();
            GetWindow().GrabFocus();
        }

        if (_runtime is not null)
            return;

        var root = GameRoot.Instance;
        if (root is null)
        {
            if (!CreateRootIfMissing)
            {
                GD.PushError("[NovaV2Host] No GameRoot exists and CreateRootIfMissing is false.");
                return;
            }

            root = new GameRoot();
        }

        _runtime = new NovaV2Runtime(this, root, BuildOptions());
        root.Registry.RegisterOrReplace("IPerformanceStats", this);
        LoadModules(root);
    }

    public override void _EnterTree()
    {
        // `openxr/enabled` can initialise the module before _Ready runs. That
        // is only the runtime being available; the viewport is flagged for XR
        // here only when XR is actually requested now, so a normal launch keeps
        // rendering flat even with a headset connected.
        bool start = StartXR;
        bool enabled = EnableXR;

        if ((CommandLineValue("--xr-mode") ?? CommandLineValue("--xr")) is { } value)
        {
            bool on = IsXrOn(value);
            start = on;
            enabled = on;
        }

        if (!enabled || !start)
            return;

        // Only mark the viewport when OpenXR is already running. Otherwise the
        // XR service marks it once Initialize() succeeds; flagging a viewport
        // for XR with no interface running renders nothing.
        var xrInterface = XRServer.FindInterface("OpenXR");
        if (xrInterface is null || !xrInterface.IsInitialized())
            return;

        var viewport = GetTree()?.Root;
        if (viewport is not null && !viewport.UseXR)
            viewport.UseXR = true;
    }

    public override void _Process(double delta)
    {
        using var _zone = V12Profiler.BeginZone("NovaV2.Host.Process", V12Profiler.Colors.Renderer);

        long started = Stopwatch.GetTimestamp();
        _runtime?.Tick((float)delta);
        _runtime?.Renderer.ProcessDebugRequests();
        TrackMetrics(delta, started);
        TrackFrame(delta, started);
    }

    // ── Opt-in frame telemetry ──────────────────────────────────────────────
    // Set V12_FPS_LOG=1 to log average/max CPU time, wall frame time and
    // managed allocation per frame every two seconds. Off by default, so a
    // normal build pays nothing but a boolean check per frame.
    private bool _frameTelemetry;
    private int _telemetryFrames;
    private double _telemetryCpuMs;
    private double _telemetryCpuMaxMs;
    private double _telemetryWallMs;
    private double _telemetryWallMaxMs;
    private long _telemetryAllocStart;

    // Live performance panel metrics. Kept separate from the opt-in log
    // telemetry above so the probe can read them without enabling logging.
    private int _metricFrames;
    private double _metricCpuSumMs;
    private double _metricWallSumMs;
    private double _metricCpuLastMs;
    private double _metricWallLastMs;
    private long _metricAllocStart;
    private double _metricAllocatedPerFrame;
    private double _metricFps;
    private double _metricPhysicsMs;
    private int _metricDrawCalls;
    private int _metricObjects;
    private long _metricVideoBytes;

    private void TrackMetrics(double delta, long started)
    {
        double cpuMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        double wallMs = delta * 1000.0;

        if (_metricAllocStart == 0)
            _metricAllocStart = GC.GetTotalAllocatedBytes(precise: false);

        _metricCpuLastMs = cpuMs;
        _metricWallLastMs = wallMs;
        _metricCpuSumMs += cpuMs;
        _metricWallSumMs += wallMs;
        _metricFrames++;

        // Godot's monitors are main-thread values; cache them here so the probe
        // can read performance from an HTTP thread without touching Godot.
        _metricFps = Performance.GetMonitor(Performance.Monitor.TimeFps);
        _metricPhysicsMs = Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000.0;
        _metricDrawCalls = (int)Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame);
        _metricObjects = (int)Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame);
        _metricVideoBytes = (long)Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed);

        if (_metricFrames < 120)
            return;

        long allocated = GC.GetTotalAllocatedBytes(precise: false);
        _metricAllocatedPerFrame = (allocated - _metricAllocStart) / (double)_metricFrames;

        _metricFrames = 0;
        _metricCpuSumMs = 0;
        _metricWallSumMs = 0;
        _metricAllocStart = allocated;
    }

    public PerformanceStatsSnapshot Capture()
    {
        return new PerformanceStatsSnapshot(
            FrameCpuMs: _metricCpuLastMs > 0 ? _metricCpuLastMs : null,
            FrameWallMs: _metricWallLastMs > 0 ? _metricWallLastMs : null,
            Fps: _metricFps > 0 ? _metricFps : null,
            PhysicsMs: _metricPhysicsMs > 0 ? _metricPhysicsMs : null,
            AllocatedBytesPerFrame: _metricAllocatedPerFrame > 0 ? (long)_metricAllocatedPerFrame : null,
            DrawCalls: _metricDrawCalls > 0 ? _metricDrawCalls : null,
            Objects: _metricObjects > 0 ? _metricObjects : null,
            VideoMemoryBytes: _metricVideoBytes > 0 ? _metricVideoBytes : null,
            Renderer: "NovaV2");
    }

    private void TrackFrame(double delta, long started)
    {
        if (!_frameTelemetry)
            return;

        double cpuMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        double wallMs = delta * 1000.0;

        if (_telemetryAllocStart == 0)
            _telemetryAllocStart = GC.GetTotalAllocatedBytes(precise: false);

        _telemetryFrames++;
        _telemetryCpuMs += cpuMs;
        _telemetryCpuMaxMs = Math.Max(_telemetryCpuMaxMs, cpuMs);
        _telemetryWallMs += wallMs;
        _telemetryWallMaxMs = Math.Max(_telemetryWallMaxMs, wallMs);

        if (_telemetryFrames < 120)
            return;

        long allocated = GC.GetTotalAllocatedBytes(precise: false);
        double allocPerFrame = (allocated - _telemetryAllocStart) / (double)_telemetryFrames;

        GD.Print(
            $"[FPS] cpu avg {_telemetryCpuMs / _telemetryFrames:F2} ms " +
            $"(max {_telemetryCpuMaxMs:F2})  wall avg {_telemetryWallMs / _telemetryFrames:F2} ms " +
            $"(max {_telemetryWallMaxMs:F2})  alloc {allocPerFrame / 1024.0:F1} KB/frame");

        _telemetryFrames = 0;
        _telemetryCpuMs = 0;
        _telemetryCpuMaxMs = 0;
        _telemetryWallMs = 0;
        _telemetryWallMaxMs = 0;
        _telemetryAllocStart = allocated;
    }

    public override void _Input(InputEvent @event)
    {
        _runtime?.HandleInputEvent(@event);
    }

    public override void _ExitTree()
    {
        // Modules own process-wide resources (listeners, threads). Stop them
        // before the runtime tears the renderer down.
        Root?.Modules.DisposeAll();
        _mods?.Dispose();
        _mods = null;
        _runtime?.Dispose();
        _runtime = null;
    }

    public NovaV2Runtime Attach(GameRoot root, NovaV2RuntimeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        _runtime?.Dispose();
        _runtime = new NovaV2Runtime(this, root, options ?? BuildOptions());
        return _runtime;
    }

    /// <summary>
    /// Loads opt-in modules. Nothing is loaded unless the user asked with
    /// <c>--module</c>, <c>--modules</c> or a probe switch, so a game launched
    /// without a module flag carries no tooling. <c>--mcp</c> (or any
    /// <c>--mcp-*</c> switch) is sugar for "start V12.MCP.Probe": a DLL beside
    /// the executable if there is one, otherwise the copy a Debug build embeds.
    /// </summary>
    private void LoadModules(GameRoot root)
    {
        string[] args = AllCommandLineArgs();

        // Mod paks are ordinary .v12pak files with a module.json; content, scripts
        // and module code all arrive through the normal pak pipeline.
        _mods = new PakModHost(root);
        root.Registry.RegisterOrReplace("Mods", _mods);
        _mods.EnableFromArgs(args, AppContext.BaseDirectory);

        // --modules, --module and --no-modules are handled by the engine.
        root.Modules.EnableFromArgs(args, AppContext.BaseDirectory);

        if (!HasProbeSwitch(args) || CommandLineFlag("--no-modules"))
            return;

        string directory = CommandLineValue("--modules") is { Length: > 0 } configured
            ? (Path.IsPathRooted(configured) ? configured : Path.Combine(AppContext.BaseDirectory, configured))
            : Path.Combine(AppContext.BaseDirectory, "modules");

        // A probe beside the executable wins, so a desktop session can drop in a
        // newer build without recompiling the host.
        if (FindProbe(directory) is { } probe)
        {
            root.Modules.Load(probe, args);
            return;
        }

#if V12_MCP_EMBEDDED
        // Debug builds carry the probe as a normal assembly reference. That is
        // the only way to reach it in a packaged run: there is no modules/
        // folder beside the executable and System.IO cannot see into an APK.
        TryStartEmbeddedProbe(root, args);
#else
        GD.PushWarning(
            "[NovaV2Host] A probe switch was passed but V12.MCP.Probe.dll was not found. " +
            $"Searched '{directory}', '{Path.Combine(AppContext.BaseDirectory, "modules")}' " +
            $"and '{Path.Combine(AppContext.BaseDirectory, "plugins")}'. Pass --module <path>.");
#endif
    }

    /// <summary>
    /// Finds the probe DLL. <c>modules/</c> is the standard folder;
    /// <c>plugins/</c> is the older name and is still checked so an existing
    /// setup keeps working.
    /// </summary>
    private static string? FindProbe(string preferredDirectory)
    {
        string[] candidates =
        {
            Path.Combine(preferredDirectory, "V12.MCP.Probe.dll"),
            Path.Combine(AppContext.BaseDirectory, "modules", "V12.MCP.Probe.dll"),
            Path.Combine(AppContext.BaseDirectory, "plugins", "V12.MCP.Probe.dll"),
        };

        foreach (string candidate in candidates)
            if (File.Exists(candidate)) return candidate;

        return null;
    }

    /// <summary>
    /// True when the command line asks for the probe: <c>--mcp</c> or any
    /// <c>--mcp-*</c> switch. <c>V12.MCP.Probe.ProbeModule</c> stays the
    /// authority on whether those switches are valid; this only decides whether
    /// the host should go looking for the assembly.
    /// </summary>
    private static bool HasProbeSwitch(string[] args)
        => args.Any(argument =>
            string.Equals(argument, "--mcp", StringComparison.Ordinal) ||
            argument.StartsWith("--mcp-", StringComparison.Ordinal));

#if V12_MCP_EMBEDDED
    /// <summary>
    /// Starts the probe this Debug build embeds. The probe switches remain the
    /// opt-in: <c>ProbeModule.Start</c> declines when none is present, so an
    /// embedded copy stays inert until asked.
    /// </summary>
    private static void TryStartEmbeddedProbe(GameRoot root, string[] args)
    {
        try
        {
            root.Modules.LoadAssembly(typeof(V12.MCP.Probe.ProbeModule).Assembly, args);
        }
        catch (Exception ex)
        {
            GD.PushError(
                "[NovaV2.Host] Embedded MCP probe is referenced but could not be loaded: " +
                ex.GetBaseException().Message);
        }
    }
#endif

    /// <summary>Engine and user arguments together, for modules that parse their own switches.</summary>
    private static string[] AllCommandLineArgs()
        => OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();

    private NovaV2RuntimeOptions BuildOptions()
    {
        var options = new NovaV2RuntimeOptions
        {
            PakPath = string.IsNullOrWhiteSpace(PakPath) ? null : PakPath,
            PakResource = string.IsNullOrWhiteSpace(PakResource) ? null : PakResource,
            ShaderDirectory = string.IsNullOrWhiteSpace(ShaderDirectory) ? null : ShaderDirectory,
            GamepakDirectory = string.IsNullOrWhiteSpace(GamepakDirectory) ? string.Empty : GamepakDirectory,
            ForceGamepak = string.IsNullOrWhiteSpace(ForceGamepak) ? null : ForceGamepak,
            AutoStartFirstGamepak = AutoStartFirstGamepak,
            LockMouseOnStart = LockMouseOnStart,
            EnableXR = EnableXR,
            StartXR = StartXR,
            AudioDeviceName = CommandLineValue("--audio-device"),
            AudioInputDeviceName = CommandLineValue("--input-device"),
            EnableAudioInput = !CommandLineFlag("--no-mic")
                && !CommandLineFlag("--no-audio-input"),
        };

        // Godot keeps everything after "--" out of GetCmdlineArgs, so user
        // options have to be read from GetCmdlineUserArgs first.
        if (CommandLineValue("--pak") is { } pak)
        {
            // A Godot virtual path is opened through FileAccess, not System.IO.
            if (pak.StartsWith("res://", StringComparison.OrdinalIgnoreCase) ||
                pak.StartsWith("user://", StringComparison.OrdinalIgnoreCase))
                options.PakResource ??= pak;
            else
                options.PakPath ??= pak;
        }

        options.ForceGamepak ??= CommandLineValue("--gamepak");

        if (CommandLineValue("--max-fps") is { } maxFpsText
            && int.TryParse(maxFpsText, out int maxFps))
            options.TargetFps = Math.Max(0, maxFps);

        // `--xr on` enables the rig and starts it; `--xr off` disables the rig
        // entirely. Anything else only changes whether XR starts now, never
        // whether the game can enter XR later.
        // `--xr-mode` is the current desktop-test spelling; `--xr` remains for
        // older launch scripts.
        var xrMode = CommandLineValue("--xr-mode") ?? CommandLineValue("--xr");
        if (xrMode is { } xr)
        {
            bool on = IsXrOn(xr);
            options.EnableXR = on;
            options.StartXR = on;
        }

        return options;
    }

    /// <summary>
    /// True for a <c>--xr</c> value that should start XR. <c>0</c>, <c>false</c>
    /// and <c>off</c> (any case) turn it off; <c>on</c>, <c>1</c> and <c>true</c>
    /// turn it on; an absent value leaves the current default.
    /// </summary>
    public static bool IsXrOn(string? value)
        => value is not null
           && !value.Equals("0", StringComparison.OrdinalIgnoreCase)
           && !value.Equals("false", StringComparison.OrdinalIgnoreCase)
           && !value.Equals("off", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="name"/> appears as a bare switch on the command line.</summary>
    public static bool CommandLineFlag(string name)
        => Array.IndexOf(OS.GetCmdlineUserArgs(), name) >= 0
           || Array.IndexOf(OS.GetCmdlineArgs(), name) >= 0;

    /// <summary>
    /// Reads the value following <paramref name="name"/> from the command line.
    /// User arguments (after <c>--</c>) are checked first, then engine
    /// arguments, so both <c>--pak x</c> and <c>-- --pak x</c> work.
    /// </summary>
    public static string? CommandLineValue(string name)
    {
        var user = OS.GetCmdlineUserArgs();
        int index = Array.IndexOf(user, name);
        if (index >= 0 && index + 1 < user.Length)
            return user[index + 1];

        var engine = OS.GetCmdlineArgs();
        index = Array.IndexOf(engine, name);
        return index >= 0 && index + 1 < engine.Length ? engine[index + 1] : null;
    }
}
