using V12.Core;
using V12.Core.Input;

namespace V12.Bindings
{
    /// <summary>
    /// An <see cref="IV12Gamepack"/> backed by a Contract (<c>.ct</c>) script.
    /// The script is compiled on <see cref="OnStart"/> (phase 2, after the game
    /// loop is ready), its <c>Main</c> runs immediately, and an optional
    /// <c>OnUpdate(float deltaTime)</c> hook is invoked every frame through
    /// <see cref="ScriptTickService"/> registered on <see cref="GameRoot.Registry"/>.
    /// Precompiled ObjektRT modules (<c>.orbt</c>/<c>.oil</c>) use
    /// <see cref="ObjektRTGamepak"/> instead.
    ///
    /// This is how <c>.ct</c> entrypoints ship inside a <c>.v12pak</c>: the pak
    /// loader wraps each declared script into a gamepak and registers it with
    /// the engine's <see cref="GamePak.GamepackLoader"/> so it flows through
    /// the same two-phase lifecycle as DLL gamepaks.
    /// <para>
    /// When the script is a <c>.ct</c> source file on disk it is also watched
    /// (<see cref="WatchForChanges"/>, on by default — the <c>CSharpGamepack</c>
    /// analogue): saving the file recompiles it and re-runs the entry on the
    /// game thread, keeping the previous module when the edit does not
    /// compile. The watcher only observes the path this gamepak was loaded
    /// from, so a pak unpacked to a staging folder watches that staged copy;
    /// built paks ship compiled <c>.orbt</c> bundles (<c>ObjektRTGamepak</c>)
    /// and are unaffected.
    /// </para>
    /// </summary>
    public sealed class ContractGamepack : IV12Gamepack, IV12GamepackLifecycle
    {
        private readonly string _scriptPath;
        private readonly string _gamepackName;
        private ContractV12Host? _host;
        private ContractHotReloader? _reloader;

        /// <summary>Path of the compiled <c>.ct</c> source.</summary>
        public string ScriptPath => _scriptPath;

        /// <summary>The wrapped host, available after <see cref="OnStart"/>.</summary>
        public ContractV12Host? Host => _host;

        /// <summary>The source watcher started by <see cref="OnStart"/>, when
        /// <see cref="WatchForChanges"/> is on and the script exists on disk;
        /// null before start, when watching is disabled, and after <see cref="OnStop"/>.</summary>
        public ContractHotReloader? HotReloader => _reloader;

        /// <summary>Whether the <c>.ct</c> source is watched for edits. Default: true.</summary>
        public bool WatchForChanges { get; }

        public string Name => _gamepackName;

        public ContractGamepack(string scriptPath, string? name = null, bool watch = true)
        {
            _scriptPath = scriptPath;
            _gamepackName = name ?? Path.GetFileNameWithoutExtension(scriptPath);
            WatchForChanges = watch;
        }

        /// <summary>Phase 1. Nothing to set up; compilation is deferred to OnStart.</summary>
        public void Initialize()
        {
        }

        /// <summary>
        /// Phase 2. Compile the script, run its <c>Main</c>, and register a
        /// per-frame tick service that drives <c>OnUpdate</c> when present.
        /// The host is also registered with the engine's
        /// <see cref="InputService"/> so the script's optional
        /// <c>OnInputEvent(InputEvent)</c> hook receives raw input edges.
        /// Compile failures throw <see cref="ContractCompileException"/>.
        /// A <c>.ct</c> source on disk is watched for edits (see
        /// <see cref="WatchForChanges"/>); the tick service pumps pending
        /// reloads before each <c>OnUpdate</c>.
        /// </summary>
        public void OnStart()
        {
            // A script that fails its first compile/load still gets a host, a
            // watcher, and a tick registration (below) before the failure is
            // rethrown, so fixing the file and saving reloads it live instead
            // of requiring a restart. Callers that catch the throw (the pak
            // loader's StartAll, a dev host) keep a gamepak whose first
            // successful save runs the entry via ContractHotReloader.Pump.
            ContractV12Host host;
            Exception? loadFailure = null;
            try
            {
                host = ContractV12Host.Create(_scriptPath, V12LinkedAssemblies.All);
            }
            catch (Exception ex)
            {
                loadFailure = ex;
                host = new ContractV12Host(_scriptPath, V12LinkedAssemblies.All);
            }
            _host = host;

            var root = GameRoot.Instance;
            if (root == null)
            {
                if (loadFailure != null) throw loadFailure;
                return;
            }

            _reloader?.Dispose();
            _reloader = null;
            if (WatchForChanges
                && string.Equals(Path.GetExtension(_scriptPath), ".ct", StringComparison.OrdinalIgnoreCase)
                && File.Exists(_scriptPath))
            {
                _reloader = ContractHotReloader.Watch(_scriptPath, host);
                GameRoot.Log.Information("Contract gamepak '{Name}' watching '{Path}' for edits", _gamepackName, _scriptPath);
            }

            root.Registry.RegisterOrReplace($"ContractTick:{_gamepackName}", new ScriptTickService(_gamepackName, dt =>
            {
                _reloader?.Pump();
                host.InvokeUpdate(dt);
            }));
            root.Registry.Get<InputService>()?.RegisterHandler(host);
            if (loadFailure != null)
                throw loadFailure;

            GameRoot.Log.Information("Contract gamepak '{Name}' started ({Path})", Name, _scriptPath);
        }

        /// <summary>Stops the source watcher so a removed gamepak cannot
        /// reload a dead host. Called by the loader before a hot reload
        /// replaces this gamepak.</summary>
        public void OnStop()
        {
            _reloader?.Dispose();
            _reloader = null;
        }
    }
}
