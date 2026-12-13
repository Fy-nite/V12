using System.Diagnostics;
using V12.Core;
using V12.Hosting;
using V12.Runtime;

namespace V12.Headless;

/// <summary>
/// A V12 game with no renderer. It owns the same pieces a graphical shell owns
/// (a <see cref="GameRoot"/>, a <see cref="HostRuntime"/> and a
/// <see cref="V12Host"/>) but assigns no <see cref="GameRoot.RenderPipeline"/>,
/// so <see cref="GameRoot.V12Tick"/> simulates without drawing.
/// </summary>
public sealed class HeadlessGame : IDisposable
{
    private readonly HeadlessOptions _options;
    private bool _started;
    private bool _disposed;

    public HeadlessGame(HeadlessOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        Root = new GameRoot();
    }

    public HeadlessOptions Options => _options;

    public GameRoot Root { get; }

    /// <summary>The pak host, once <see cref="Start"/> has run.</summary>
    public V12Host? Host { get; private set; }

    /// <summary>Audio, Paper UI and frame capture for this run.</summary>
    public HostRuntime? Runtime { get; private set; }

    public bool IsStarted => _started && !_disposed;

    /// <summary>
    /// Load the pak and initialise the root. Safe to call once. Content loads
    /// first so a gamepak can register its systems before
    /// <see cref="GameRoot.Initialize"/> runs, matching NovaV2.
    /// </summary>
    public HeadlessGame Start()
    {
        ThrowIfDisposed();
        if (_started)
            throw new InvalidOperationException("The headless game is already started.");

        _started = true;

        // The game sees the same parsed launch switches a graphical host
        // publishes, so `--host`, `--port` and `--join` work unchanged.
        Root.LaunchArguments = _options.LaunchArguments;

        // WorldML resolves component types by scanning loaded assemblies, and
        // .NET loads them lazily. Touch the engine assemblies that carry world
        // components so a pak without gameplay code still finds them.
        _ = typeof(V12.Components.CameraComponent);
        _ = typeof(V12.Components.MeshComponent);
        _ = typeof(V12.Components.Renderables.ModelInstance);

        Runtime = new HostRuntime(Root, new HostRuntimeOptions
        {
            EnableAudio = _options.EnableAudio,
            EnableUi = _options.EnableUi,
        });

        Host = new V12Host(Root, new V12HostOptions
        {
            ContentDirectory = AppContext.BaseDirectory,
            UseExecutableNameFallback = true,
            PakPath = _options.PakPath,
            ConfigureLogging = !_options.Silent,
            InitializeRoot = true,
            StartGamepaks = true,
        });

        Host.Start();
        SelectRequestedWorld();

        return this;
    }

    /// <summary>Advance the simulation by one frame.</summary>
    public void Tick(float deltaTime)
    {
        if (!IsStarted)
            throw new InvalidOperationException("Start the headless game before ticking it.");

        Root.V12Tick(deltaTime);
    }

    /// <summary>
    /// Run until the tick/second limit or cancellation. Returns 0. A tick
    /// limit runs as fast as the machine allows; the real-time loop paces
    /// itself to <see cref="HeadlessOptions.TickRate"/>.
    /// </summary>
    public int Run(CancellationToken cancellationToken = default)
    {
        if (!IsStarted)
            Start();

        float fixedDelta = _options.FixedDelta;
        long tickLimit = _options.Ticks ?? long.MaxValue;
        double secondLimit = _options.Seconds ?? double.PositiveInfinity;
        bool paced = _options.Ticks is null;

        var clock = Stopwatch.StartNew();
        double nextFrame = clock.Elapsed.TotalSeconds;
        long ticks = 0;

        while (!cancellationToken.IsCancellationRequested &&
               ticks < tickLimit &&
               clock.Elapsed.TotalSeconds < secondLimit)
        {
            Tick(fixedDelta);
            ticks++;

            if (!paced) continue;

            nextFrame += fixedDelta;
            double delay = nextFrame - clock.Elapsed.TotalSeconds;
            if (delay > 0.001)
            {
                // Cap each sleep so a cancelled run still notices quickly.
                Thread.Sleep(TimeSpan.FromSeconds(Math.Min(delay, 0.05)));
            }
            else if (delay < -0.5)
            {
                // A long stall (GC, debugger) should not make the loop sprint
                // through a backlog of frames it can never catch up on.
                nextFrame = clock.Elapsed.TotalSeconds;
            }
        }

        return 0;
    }

    private void SelectRequestedWorld()
    {
        if (string.IsNullOrWhiteSpace(_options.World))
            return;

        var world = Root.Worlds.FirstOrDefault(w =>
            string.Equals(w.WorldName, _options.World, StringComparison.OrdinalIgnoreCase));

        if (world is null)
        {
            string loaded = Root.Worlds.Count == 0
                ? "(none)"
                : string.Join(", ", Root.Worlds.Select(w => w.WorldName));
            throw new InvalidOperationException(
                $"World '{_options.World}' was not loaded. Loaded worlds: {loaded}.");
        }

        Root.SelectWorld(world);
    }

    public void Stop() => Dispose();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // Stop gamepaks and unload the pak while audio and UI are still alive.
        try { Host?.Shutdown(); }
        catch { }

        try { Runtime?.Dispose(); }
        catch { }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
