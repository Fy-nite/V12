using Contract.Runtime;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Bindings
{
    /// <summary>
    /// An <see cref="IV12Gamepack"/> backed by a precompiled ObjektRT module
    /// (<c>.orbt</c>/<c>.oil</c>), typically the single bundle
    /// <c>vcsdk build</c> ships in a built pak. The lifecycle mirrors .NET
    /// gamepaks: phase 1 (<see cref="Initialize"/>) loads the module and runs
    /// the entry type's <c>Initialize()</c> hook when it implements the facade
    /// <c>IV12Gamepack</c> interface; phase 2 (<see cref="OnStart"/>) runs
    /// <c>OnStart()</c> on that same instance — or, for plain exe bundles, the
    /// static <c>Main()</c> entry. Component contracts in the bundle register
    /// alongside the entry. An optional <c>OnUpdate(float deltaTime)</c> hook
    /// ticks per frame through a ScriptTickService.
    /// </summary>
    public sealed class ObjektRTGamepak : IV12Gamepack
    {
        private readonly string _modulePath;
        private readonly string _gamepackName;
        private ContractRuntime? _runtime;
        private GamepakEntry? _entry;
        private object? _instance;
        private bool _loaded;
        private bool _initialized;

        /// <summary>Path of the compiled module.</summary>
        public string ModulePath => _modulePath;

        /// <summary>The host runtime, available after <see cref="Initialize"/> or <see cref="OnStart"/>.</summary>
        public ContractRuntime? Runtime => _runtime;

        public string Name => _gamepackName;

        public ObjektRTGamepak(string modulePath, string? name = null)
        {
            _modulePath = modulePath;
            _gamepackName = name ?? Path.GetFileNameWithoutExtension(modulePath);
        }

        /// <summary>
        /// Phase 1: load the module, register its component types, and run the
        /// lifecycle entry's <c>Initialize()</c> hook when it has one.
        /// </summary>
        public void Initialize()
        {
            var root = GameRoot.Instance;
            if (root == null) return;
            EnsureLoaded(root);
            RunInitializeHook();
        }

        /// <summary>
        /// Phase 2: run the entry — the lifecycle <c>OnStart()</c> hook on the
        /// phase-1 instance (initializing first if the host skipped phase 1),
        /// or the static <c>Main()</c> for exe bundles — and register the
        /// per-frame tick service. Load failures throw.
        /// </summary>
        public void OnStart()
        {
            var root = GameRoot.Instance;
            if (root == null) return;
            EnsureLoaded(root);

            if (_entry == null)
            {
                // Silent success here hid a real failure class: a bundle whose
                // entry contract renamed its entry (e.g. to on_awake without
                // implementing IV12Gamepack) loaded and "started" while
                // running nothing at all.
                GameRoot.Log.Warning(
                    "ObjektRT gamepak '{Name}' has no entry point in '{Path}'; nothing was called. " +
                    "Declare `static fn Main()` or implement IV12Gamepack (Initialize()/OnStart()) on the entry contract.",
                    Name, _modulePath);
            }
            else if (_entry.IsLifecycle)
            {
                RunInitializeHook();
                if (_entry.StartHook != null && _runtime != null)
                    GamepakEntryResolver.CallHook(_runtime, _entry.StartHook, _instance);
            }
            else
            {
                _runtime!.CallMethod<object?>(_entry.StaticMain!);
            }

            root.Registry.RegisterOrReplace($"ObjektRTTick:{_gamepackName}", new ScriptTickService(_gamepackName, InvokeUpdate));
            GameRoot.Log.Information("ObjektRT gamepak '{Name}' started ({Path})", Name, _modulePath);
        }

        private void EnsureLoaded(GameRoot root)
        {
            if (_loaded) return;

            var runtime = new ContractRuntime();
            runtime.RegisterBindingAssembly(typeof(V12Log).Assembly);
            foreach (var asm in V12LinkedAssemblies.All)
                runtime.RegisterLinkedAssembly(asm);

            var module = ObjektRTModuleLoader.Load(runtime, _modulePath);
            runtime.Inner.LoadModule(module);
            _runtime = runtime;
            _loaded = true;

            // Component contracts shipped inside the bundle (e.g.
            // `Contract Spinner: ComponentBase`) register alongside the
            // gamepak entry, so built paks keep their .ct components usable
            // without shipping sources for a per-file registry load.
            var registry = ContractComponentRegistry.FromGameRoot() ?? new ContractComponentRegistry();
            registry.Register(root);
            registry.RegisterModuleTypes(runtime, _modulePath);

            _entry = GamepakEntryResolver.Resolve(runtime);
        }

        private void RunInitializeHook()
        {
            if (_initialized || _entry == null || !_entry.IsLifecycle || _runtime == null) return;
            _initialized = true;

            _instance ??= GamepakEntryResolver.AllocateInstance(_runtime, _entry);
            if (_entry.InitializeHook != null)
                GamepakEntryResolver.CallHook(_runtime, _entry.InitializeHook, _instance);
        }

        private void InvokeUpdate(float deltaTime)
        {
            var hook = FindHook("OnUpdate");
            if (hook == null || _runtime == null) return;
            _runtime.CallMethod<object?>(hook, deltaTime);
        }

        private string? FindHook(string methodName)
        {
            var reflector = _runtime?.Reflector;
            if (reflector == null) return null;
            foreach (var type in reflector.GetTypes())
            {
                var method = type.GetMethod(methodName);
                if (method != null) return method.QualifiedName;
            }
            return null;
        }
    }
}
