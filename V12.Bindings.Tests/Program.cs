using System.Threading;
using V12.Bindings;
using V12.Components;
using V12.Core;

int failures = 0;

void Check(bool cond, string label)
{
    if (cond) Console.WriteLine($"PASS  {label}");
    else { Console.WriteLine($"FAIL  {label}"); failures++; }
}

try
{
    var root = new GameRoot();
    var world = root.CreateWorld("TestWorld", "empty");
    Check(world != null && root.SelectedWorld == world, "world created and selected");

    string scriptPath = Path.Combine(Path.GetTempPath(), $"v12_bindings_smoke_{Guid.NewGuid():N}.ct");
    string v1 = """
        Contract Program {
            static fn Main() {
                var crate = V12.World.SpawnElementAt("crate", 1.0, 2.0, 3.0);
                V12.Components.AddMesh(crate, 0, 2.0, 1.0, 1.0);
                V12.Components.SetColor(crate, 0.8, 0.1, 0.1, 1.0);
                V12.Components.AddCollider(crate, 0, 2.0, 1.0, 1.0);
                V12.Registry.RegisterString("game.title", "V12 From Contract");
                V12.Registry.Register("crate.count", 1);
                V12.Log.Info("crate spawned from Contract");
            }
            static fn OnUpdate(deltaTime: float) {
                V12.Log.Info("OnUpdate tick");
            }
        }
        """;
    File.WriteAllText(scriptPath, v1);

    var host = ContractV12Host.Create(scriptPath);
    Check(host != null, "host created (compile + Main ran)");

    var crate = root.FindElement(e => e.Name == "crate");
    Check(crate != null, "V12.World.SpawnElementAt spawned 'crate'");
    if (crate == null) throw new Exception("crate missing");
    Check(Math.Abs(crate.LocalTransform.Position.X - 1.0f) < 1e-4f
        && Math.Abs(crate.LocalTransform.Position.Y - 2.0f) < 1e-4f
        && Math.Abs(crate.LocalTransform.Position.Z - 3.0f) < 1e-4f, "SpawnElementAt position (1,2,3)");
    Check(crate.GetComponent("Mesh") != null, "V12.Components.AddMesh added Mesh");
    Check(crate.GetComponent("Material") is MaterialComponent mat && Math.Abs(mat.R - 0.8f) < 1e-3f, "SetColor set R=0.8");
    Check(crate.GetComponent("Collider") != null, "V12.Components.AddCollider added Collider");

    var title = root.Registry.Get("game.title")?.ServiceInstance as string;
    Check(title == "V12 From Contract", $"V12.Registry.RegisterString stored '{title}'");

    var count = root.Registry.Get("crate.count")?.ServiceInstance;
    Check(count is long l && l == 1, $"V12.Registry.Register stored long {count}");

    Check(host.InvokeUpdate(0.016f), "OnUpdate hook invoked");

    string v2 = """
        Contract Program {
            static fn Main() {
                var crate = V12.World.SpawnElementAt("crate", 1.0, 2.0, 3.0);
                var beacon = V12.World.SpawnElement("beacon");
                V12.Components.AddTransform(beacon, 5.0, 0.5, 5.0);
                V12.Registry.RegisterString("game.title", "V12 Reloaded");
            }
            static fn OnUpdate(deltaTime: float) {
                V12.Log.Info("reloaded tick");
            }
        }
        """;
    File.WriteAllText(scriptPath, v2);
    host.Reload();

    int crateCount = root.FindElements(e => e.Name == "crate").Count;
    Check(crateCount == 1, $"reload rebuilt world without duplicate 'crate' (found {crateCount})");
    var beacon = root.FindElement(e => e.Name == "beacon");
    Check(beacon != null, "reload ran new Main (spawned 'beacon')");
    var title2 = root.Registry.Get("game.title")?.ServiceInstance as string;
    Check(title2 == "V12 Reloaded", $"reload updated registry ('{title2}')");

    string bad = "Contract Program { static fn Main() { V12.World.Nope(); } }";
    File.WriteAllText(scriptPath, bad);
    try
    {
        host.Reload();
        Check(false, "compile error surfaced as ContractCompileException");
    }
    catch (ContractCompileException)
    {
        Check(true, "compile error surfaced as ContractCompileException");
    }

    // ── Hot reload ────────────────────────────────────────────────────────
    // host still holds the LAST GOOD module (v2): beacon exists, title "V12 Reloaded".
    Check(root.FindElement(e => e.Name == "beacon") != null, "host kept last good module after failed compile");

    var watcher = ContractHotReloader.Watch(scriptPath, host);
    using (watcher)
    {
        string v3 = """
            Contract Program {
                static fn Main() {
                    var beacon = V12.World.SpawnElement("hot_beacon");
                    V12.Components.AddTransform(beacon, 9.0, 1.0, 1.0);
                    V12.Registry.RegisterString("game.title", "V12 Hot");
                }
            }
            """;

        // The watcher must exist BEFORE the write — FileSystemWatcher does not
        // replay changes that happened before it subscribed.
        File.WriteAllText(scriptPath, v3);
        bool enqueued = false;
        for (int i = 0; i < 40 && !enqueued; i++)
        {
            Thread.Sleep(100);
            enqueued = watcher.PendingReloads > 0;
        }
        watcher.Pump();
        Check(enqueued, "file change enqueued a reload request");
        Check(root.FindElement(e => e.Name == "hot_beacon") != null, "hot reload ran new Main (spawned 'hot_beacon')");
        var title3 = root.Registry.Get("game.title")?.ServiceInstance as string;
        Check(title3 == "V12 Hot", $"hot reload swapped module ('{title3}')");

        // Broken save keeps the old module and does not throw.
        Thread.Sleep(300); // respect the reloader's debounce window
        File.WriteAllText(scriptPath, "Contract Program { static fn Main() { V12.World.Nope(); } }");
        bool enqueued2 = false;
        for (int i = 0; i < 40 && !enqueued2; i++)
        {
            Thread.Sleep(100);
            enqueued2 = watcher.PendingReloads > 0;
        }
        watcher.Pump();
        Check(true, "broken save pumped without throwing");
        Check(root.FindElement(e => e.Name == "hot_beacon") != null, "old module still running after broken save");

        // Good save recovers.
        Thread.Sleep(300);
        File.WriteAllText(scriptPath, "Contract Program { static fn Main() { V12.World.SpawnElement(\"recovered\"); } }");
        bool enqueued3 = false;
        for (int i = 0; i < 40 && !enqueued3; i++)
        {
            Thread.Sleep(100);
            enqueued3 = watcher.PendingReloads > 0;
        }
        watcher.Pump();
        Check(root.FindElement(e => e.Name == "recovered") != null, "hot reload recovered after broken save");
    }

    // ── Element scripts (ScriptRuntimeRegistry dispatch) ──────────────────
    var runtimeRegistry = V12ScriptRuntimeRegistration.RegisterAll(root);
    Check(runtimeRegistry.CreateForExtension(".lua") is MoonSharpScriptRuntime, ".lua resolves to MoonSharp runtime");
    Check(runtimeRegistry.CreateForExtension(".ct") is ContractScriptRuntime, ".ct resolves to Contract runtime");
    Check(runtimeRegistry.CreateForScript("scripts/mob.ct") is ContractScriptRuntime, "CreateForScript dispatches .ct by extension");
    Check(runtimeRegistry.CreateForScript("scripts/mob.lua") is MoonSharpScriptRuntime, "CreateForScript dispatches .lua by extension");

    // Inline Contract element script. Source must carry the ".ct" extension so
    // the registry picks the Contract runtime; ScriptText supplies the code.
    // The element is added to the world BEFORE the script component attaches,
    // so on_init can address it via V12.World.* lookups.
    var scriptedElement = new Element("ScriptedCube");
    scriptedElement.LocalTransform = new V12.Core.Interfaces.Renderer.TRS
    {
        Position = new System.Numerics.Vector3(4f, 4f, 4f),
        Rotation = System.Numerics.Quaternion.Identity,
        Scale = System.Numerics.Vector3.One,
    };
    world!.AddElement(scriptedElement);
    scriptedElement.AddComponent(new ScriptComponent
    {
        Source = "inline.ct",
        ScriptText = """
            Contract ScriptedCube {
                static fn on_init() {
                    var me = V12.Script.Owner();
                    V12.World.SetName(me, "RenamedByScript");
                    V12.Registry.Register("script.init.calls", 1);
                }
                static fn on_update(deltaTime: float) {
                    V12.Registry.RegisterDouble("script.last.dt", deltaTime);
                }
            }
            """
    });
    Check(scriptedElement.Name == "RenamedByScript", "on_init ran and V12.Script.Owner() resolved the element");
    var initCalls = root.Registry.Get("script.init.calls")?.ServiceInstance;
    Check(initCalls is long il && il == 1, "on_init ran (registry write)");

    var scriptComp = scriptedElement.GetComponent("Script") as ScriptComponent;
    Check(scriptComp != null, "ScriptComponent attached");
    scriptComp?.Update(0.5f);
    var lastDt = root.Registry.Get("script.last.dt")?.ServiceInstance;
    Check(lastDt is double d && Math.Abs(d - 0.5) < 1e-9, "on_update ran with deltaTime");

    // Broken .ct inline source logs the compile errors and never throws.
    var brokenElement = new Element("BrokenScriptCube");
    brokenElement.AddComponent(new ScriptComponent
    {
        Source = "broken.ct",
        ScriptText = "Contract Broken { static fn on_init() { V12.World.Nope(); } }"
    });
    world.AddElement(brokenElement);
    Check(true, "broken .ct compile logged without throwing");

    // ── Assembly-link: call the real V12 engine API directly by CLR name ──
    string linkPath = Path.Combine(Path.GetTempPath(), $"v12_link_{Guid.NewGuid():N}.ct");
    File.WriteAllText(linkPath, """
        Contract Program {
            static fn Main() {
                var m = new V12.Components.MeshComponent();
                m.Width = 1.5;
                V12.Registry.RegisterDouble("link.mesh.width", m.Width);
                V12.Log.Info("assembly-link set a real MeshComponent");
            }
        }
        """);
    var linkHost = ContractV12Host.Create(linkPath, V12LinkedAssemblies.All);
    Check(linkHost != null, "assembly-link host created against the V12 engine");
    var linkWidth = root.Registry.Get("link.mesh.width")?.ServiceInstance;
    Check(linkWidth is double lw && Math.Abs(lw - 1.5) < 1e-6, $"assembly-link called real V12 API (Width={linkWidth})");
    File.Delete(linkPath);

    // The SDK template's type-rooted chain, compiled from source through the
    // linked-assembly path (the dev/unpacked pak fallback). Regression guard
    // for "External method 'GameRoot.SelectedWorld.AddElement' not found":
    // SelectedWorld is an instance property reached through the type name.
    // Own subdir, not the Temp root: the compiler content-scans the importing
    // file's directory tree for namespace imports, and %TEMP% can hold stray
    // .ct experiments that would otherwise win resolution.
    string chainDir = Path.Combine(Path.GetTempPath(), $"v12_link_chain_{Guid.NewGuid():N}");
    Directory.CreateDirectory(chainDir);
    string chainPath = Path.Combine(chainDir, "chain.ct");
    File.WriteAllText(chainPath, """
        import V12.Core;
        import V12.Basic;

        Contract Program {
            static fn Main() {
                var cube = new Element("linkcube");
                cube.AddComponent(new BoxMesh());
                GameRoot.SelectedWorld.AddElement(cube);
            }
        }

        Contract Spinner: ComponentBase {
            fn on_attach() {
            }

            fn on_update(dt: float) {
            }
        }
        """);
    var chainHost = ContractV12Host.Create(chainPath, V12LinkedAssemblies.All);
    Check(chainHost != null, "assembly-link template-chain host created");
    var linkCube = root.FindElement(e => e.Name == "linkcube");
    Check(linkCube != null && world!.Root.Contains(linkCube),
        "GameRoot.SelectedWorld.AddElement(cube) spawned into the selected world");
    var chainRegistry = ContractComponentRegistry.FromGameRoot();
    Check(chainRegistry != null && chainRegistry.TypeNames.Contains("Spinner"),
        "component contract in source script registered alongside the gamepak entry");
    Check(chainRegistry != null && !chainRegistry.TypeNames.Contains("Program"),
        "gamepak entry type is not registered as a component");
    File.Delete(chainPath);
    Directory.Delete(chainDir);

    // Safe-access (?.) on a ClrImport facade field: `?.ServiceInstance` must
    // dispatch through the native resolver like a plain member read, not emit
    // ldfld against a module field table the external type has no record in
    // ("Unresolved field 'V12.Core.Registry.RegistryService.ServiceInstance'"
    // at module load). Mirrors the garage gamepak's HUD line.
    string uiDir = Path.Combine(Path.GetTempPath(), $"v12_link_ui_{Guid.NewGuid():N}");
    Directory.CreateDirectory(uiDir);
    string uiPath = Path.Combine(uiDir, "ui.ct");
    File.WriteAllText(uiPath, """
        import V12.Core;
        import V12.Basic;

        Contract Program {
            static fn Main() {
                var ui = GameRoot.Instance.Registry.Get("UIBuilder")?.ServiceInstance as UIBuilder;
                ui.Label(ui.Root, "Hello", "Score: 9");
            }
        }
        """);
    var uiHost = ContractV12Host.Create(uiPath, V12LinkedAssemblies.All);
    Check(uiHost != null, "assembly-link UIBuilder safe-access host created");
    var uiSvc = root.Registry.Get("UIBuilder")?.ServiceInstance as V12.Core.UI.UIBuilder;
    var helloLabel = uiSvc?.Root.Children.FirstOrDefault(c => c.Name == "Hello");
    Check(helloLabel?.GetComponent<V12.Components.UI.LabelComponent>()?.Text == "Score: 9",
        "UIBuilder.Label via ?.ServiceInstance added the label under the canvas root");
    File.Delete(uiPath);
    Directory.Delete(uiDir);

    // ContractGamepack watches its .ct source: OnStart starts a
    // ContractHotReloader and the registered tick service pumps it, so a
    // save recompiles + re-runs the entry with no manual Reload() call.
    // Own subdir for the same content-scan reason as the chain test above.
    string hotDir = Path.Combine(Path.GetTempPath(), $"v12_link_hot_{Guid.NewGuid():N}");
    Directory.CreateDirectory(hotDir);
    string hotPath = Path.Combine(hotDir, "hot.ct");
    File.WriteAllText(hotPath, """
        Contract Program {
            static fn Main() {
                V12.World.SpawnElement("hotpack_v1");
            }
        }
        """);
    var hotPack = new ContractGamepack(hotPath, "HotPack");
    hotPack.Initialize();
    hotPack.OnStart();
    Check(hotPack.HotReloader != null && hotPack.WatchForChanges,
        "ContractGamepack.OnStart started watching its .ct source");
    Check(root.FindElement(e => e.Name == "hotpack_v1") != null,
        "ContractGamepack initial Main spawned 'hotpack_v1'");

    void TickServices()
    {
        foreach (var svc in root.Registry.GetAll<V12.Core.Core.Interfaces.IGameService>())
            svc.Update(0.016f);
    }

    File.WriteAllText(hotPath, """
        Contract Program {
            static fn Main() {
                V12.World.SpawnElement("hotpack_v2");
            }
        }
        """);
    bool reloaded = false;
    for (int i = 0; i < 50 && !reloaded; i++)
    {
        Thread.Sleep(100);
        TickServices();
        reloaded = root.FindElement(e => e.Name == "hotpack_v2") != null;
    }
    Check(reloaded, "ContractGamepack save + tick reloaded the script ('hotpack_v2')");
    Check(root.FindElement(e => e.Name == "hotpack_v1") == null,
        "hot reload despawned the previous run's element");

    ((V12.IV12GamepackLifecycle)hotPack).OnStop();
    Check(hotPack.HotReloader == null, "ContractGamepack.OnStop disposed the watcher");
    File.Delete(hotPath);
    Directory.Delete(hotDir);

    // A script that fails its FIRST load still gets a watcher + tick, so
    // fixing it and saving retries live instead of requiring a restart.
    string brokenDir = Path.Combine(Path.GetTempPath(), $"v12_link_broken_{Guid.NewGuid():N}");
    Directory.CreateDirectory(brokenDir);
    string brokenPackPath = Path.Combine(brokenDir, "broken.ct");
    File.WriteAllText(brokenPackPath, "Contract Program { static fn Main() { V12.World.Nope(); } }");
    var brokenPack = new ContractGamepack(brokenPackPath, "BrokenPack");
    brokenPack.Initialize();
    bool startThrew = false;
    try { brokenPack.OnStart(); }
    catch (ContractCompileException) { startThrew = true; }
    Check(startThrew && brokenPack.HotReloader != null,
        "ContractGamepack broken first load rethrows but keeps the watcher");

    Thread.Sleep(300); // respect the reloader's debounce window
    File.WriteAllText(brokenPackPath, """
        Contract Program {
            static fn Main() {
                V12.World.SpawnElement("hotpack_fixed");
            }
        }
        """);
    bool fixedLoaded = false;
    for (int i = 0; i < 50 && !fixedLoaded; i++)
    {
        Thread.Sleep(100);
        TickServices();
        fixedLoaded = root.FindElement(e => e.Name == "hotpack_fixed") != null;
    }
    Check(fixedLoaded, "fixed save after broken start reloads live ('hotpack_fixed')");
    ((V12.IV12GamepackLifecycle)brokenPack).OnStop();
    File.Delete(brokenPackPath);
    Directory.Delete(brokenDir);

    File.Delete(scriptPath);
}
catch (Exception ex)
{
    Console.WriteLine($"FAIL  harness threw: {ex.GetType().Name}: {ex.Message}");
    Console.WriteLine(ex.StackTrace);
    failures++;
}

Console.WriteLine(failures == 0 ? "\nALL TESTS PASSED" : $"\n{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;
