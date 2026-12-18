using System;
using System.IO;
using System.Linq;
using Contract.Runtime;
using V12.Bindings;
using V12.Core;
using V12.Pak;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Built paks ship compiled code: the packer prefers a compiled
/// <c>.orbt</c> bundle over same-stem <c>.ct</c> sources, never packs the
/// build-time <c>.purr</c> packages, and the loader registers the bundle as
/// an <c>ObjektRTGamepak</c> (<c>IV12Gamepack</c>) that runs with no
/// host-side recompile of the game script.
/// </summary>
public sealed class PakCompiledScriptTests : IDisposable
{
    private readonly string _root;

    public PakCompiledScriptTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "v12pak-compiled-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string NewDirectory(string name)
    {
        string directory = Path.Combine(_root, name);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string WriteWorld(string input, string worldName = "BundleWorld")
    {
        string worlds = Path.Combine(input, "worlds", worldName);
        Directory.CreateDirectory(worlds);
        string entry = Path.Combine(worlds, "world.xml");
        File.WriteAllText(
            entry,
            $"""
             <?xml version="1.0" encoding="utf-8"?>
             <World name="{worldName}">
               <Element name="Marker" />
             </World>
             """);
        return $"worlds/{worldName}/world.xml";
    }

    private static byte[] CompileBundle(string ctPath)
    {
        var bytes = ContractCompiler.CompileFileToBinary(
            ctPath,
            out var diagnostics,
            new[] { typeof(V12Log).Assembly },
            V12LinkedAssemblies.All);
        Assert.True(bytes != null && !diagnostics.HasErrors,
            "bundle compile failed: " + string.Join("\n", diagnostics.Diagnostics));
        return bytes!;
    }

    [Fact]
    public void BuilderDiscovery_CompiledScriptWinsOverSameStemSource()
    {
        string input = NewDirectory("input-discovery");
        string scripts = Path.Combine(input, "scripts");
        Directory.CreateDirectory(scripts);

        File.WriteAllText(Path.Combine(scripts, "Main.ct"), "Contract Program { static fn Main() { } }");
        File.WriteAllBytes(Path.Combine(scripts, "main.orbt"), new byte[] { 1, 2, 3 });
        File.WriteAllText(Path.Combine(scripts, "Other.ct"), "Contract Other { static fn Main() { } }");

        // Build-time packages must never ship inside a built pak.
        string purrFile = Path.Combine(input, ".purr", "packages", "V12", "lib", "V12.Core.orbt");
        Directory.CreateDirectory(Path.GetDirectoryName(purrFile)!);
        File.WriteAllBytes(purrFile, new byte[] { 9, 9, 9 });

        string pak = Path.Combine(NewDirectory("out-discovery"), "Discovery.v12pak");
        V12PakBuilder.Build(input, pak);

        using var reader = new V12PakReader("Discovery.v12pak", () => File.OpenRead(pak));
        Assert.Contains("scripts/main.orbt", reader.Manifest.Scripts);
        Assert.DoesNotContain("scripts/Main.ct", reader.Manifest.Scripts);
        Assert.Contains("scripts/Other.ct", reader.Manifest.Scripts);
        Assert.DoesNotContain(reader.EntryNames, name => name.StartsWith(".purr/", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuiltPak_LoadsOrbtBundleAsGamepakAndRunsMain()
    {
        string input = NewDirectory("input-bundle");
        string scripts = Path.Combine(input, "scripts");
        Directory.CreateDirectory(scripts);
        WriteWorld(input);

        // The SDK template script (style B against the CLR facades), compiled
        // here with the in-process compiler + linked assemblies — the same
        // inputs `ccl build` uses — then shipped as the pak's only registered
        // script, next to its own source, exactly like a staged built pak
        // before source removal.
        string ctPath = Path.Combine(scripts, "Main.ct");
        File.WriteAllText(ctPath, """
            import __builtin.std;
            import V12.Core;
            import V12.Basic;

            Contract Program {
                static fn Main() {
                    var cube = new Element("bundlecube");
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

        var bytes = CompileBundle(ctPath);
        File.WriteAllBytes(Path.Combine(scripts, "main.orbt"), bytes);

        string pak = Path.Combine(NewDirectory("out-bundle"), "Bundle.v12pak");
        V12PakBuilder.Build(input, pak);

        var root = new GameRoot();
        var result = V12PakLoader.Load(pak, new V12PakOptions
        {
            LoadDlls = false,
            LoadContractScripts = true,
            LoadCSharpScripts = false,
        }, root);
        try
        {
            // The bundle registers as a gamepak (not a source compile) …
            var gamepak = Assert.IsType<ObjektRTGamepak>(root.Gamepaks.FindByName("main"));
            Assert.Equal("main", gamepak.Name);

            // … and starting it runs Main against the live world: the
            // type-rooted GameRoot.SelectedWorld.AddElement chain compiled
            // into the bundle dispatches at runtime, no recompile involved.
            // (Hosts select the entry world before starting gamepaks.)
            // This also guards the entry-call dispatch order: "Program.Main"
            // must run the bundle's Main, not a CLR Program.Main registered
            // by short name from a host assembly (V12.Headless.Program).
            var world = Assert.IsType<World>(root.Worlds.Single());
            root.SelectWorld(world);
            root.Gamepaks.InitializeAll();
            root.Gamepaks.StartAll();
            Assert.Contains(world.Root, e => e.Name == "bundlecube");

            // Component contracts inside the same bundle register alongside
            // the entry (the gamepak/component split): Spinner is attachable,
            // the entry Program type is not a component.
            var registry = ContractComponentRegistry.FromGameRoot();
            Assert.NotNull(registry);
            Assert.Contains("Spinner", registry!.TypeNames);
            Assert.DoesNotContain("Program", registry.TypeNames);
            var cube = world.Root.First(e => e.Name == "bundlecube");
            Assert.True(registry.Attach(cube, "Spinner"));
        }
        finally
        {
            result.Unload();
        }
    }

    [Fact]
    public void BuiltPak_LifecycleBundleRunsInitializeAndOnStart()
    {
        string input = NewDirectory("input-lifecycle");
        string scripts = Path.Combine(input, "scripts");
        Directory.CreateDirectory(scripts);
        WriteWorld(input);

        // The .NET-shaped entry: a lib-style bundle whose entry contract
        // implements IV12Gamepack. Initialize runs in phase 1, OnStart in
        // phase 2, on the same instance — no static Main involved.
        string ctPath = Path.Combine(scripts, "Main.ct");
        File.WriteAllText(ctPath, """
            import __builtin.std;
            import V12.Core;
            import V12.Basic;

            Contract GamePak: IV12GamePack {
                fn Initialize() {
                    var cube = new Element("lifecyclecube");
                    cube.AddComponent(new BoxMesh());
                    GameRoot.SelectedWorld.AddElement(cube);
                }

                fn OnStart() {
                    V12.Log.Info("lifecycle started");
                }
            }
            """);

        var bytes = CompileBundle(ctPath);
        File.WriteAllBytes(Path.Combine(scripts, "main.orbt"), bytes);

        string pak = Path.Combine(NewDirectory("out-lifecycle"), "Lifecycle.v12pak");
        V12PakBuilder.Build(input, pak);

        var root = new GameRoot();
        var result = V12PakLoader.Load(pak, new V12PakOptions
        {
            LoadDlls = false,
            LoadContractScripts = true,
            LoadCSharpScripts = false,
        }, root);
        try
        {
            var world = Assert.IsType<World>(root.Worlds.Single());
            root.SelectWorld(world);
            root.Gamepaks.InitializeAll();
            root.Gamepaks.StartAll();
            Assert.Contains(world.Root, e => e.Name == "lifecyclecube");
        }
        finally
        {
            result.Unload();
        }
    }
}
