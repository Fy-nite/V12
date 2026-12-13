# The V12 Contract bindings package

> Last updated: 2026-11-29
>
> How game scripts get the V12 API. Two different script surfaces exist, only one
> of them is packaged today, and this page covers building, installing and
> verifying the one that works.

## 1. The gap

`V12.Bindings.dll` declares seven `[ClassBinding]` modules that game scripts call:

| Module | Purpose |
|---|---|
| `V12.World` | spawn, despawn, find, rename, position, world names |
| `V12.Components` | add/remove components, meshes, colliders, get/set fields by name |
| `V12.FileDialog` | open/configure the Origami file dialog and read its result |
| `V12.Assets` | resolve and read mounted assets |
| `V12.Registry` | named numeric/string values on the engine registry |
| `V12.Script` | `Owner()` for the element a script component runs on |
| `V12.Log` | info / warn / error |

Those modules exist in C# and the host registers the assembly at runtime, but no
`.coi` package shipped them. So a Contract project could only see them by passing
`--bind V12.Bindings.dll` to every compile, and the language server could not see
them at all.

`ccl pack` accepts a **bindings-only package**: no compiled modules, just binding
assemblies. That is exactly this artifact.

## 2. Two script styles, and which one works

V12 has two ways a `.ct` file can reach the engine, and they are not
interchangeable.

**A. Binding modules (works today).** The script calls a named module:

```ct
Contract Freight {
    static fn Main() {
        let id = V12.World.SpawnElementAt("crate", 0.0, 1.0, 0.0);
        V12.Components.AddMesh(id, 0, 1.0, 1.0, 1.0);
        V12.Log.Info("crate spawned");
    }
}
```

This needs the bindings package and no import line. Verified with
`ccl build` against the package produced by the script below.

**B. CLR namespace facades (`import V12.Core;`).** The `vcsdk new` game template
is written this way:

```ct
import V12.Core;
import V12.Basic;

Contract MyGame {
    static fn Main() {
        var cube = new Element("cube");
        cube.AddComponent(new BoxMesh());
        GameRoot.SelectedWorld.AddElement(cube);
    }
}
```

**This does not compile today.** With the bindings package installed,
`import V12.Core;` resolves to nothing (it warns "never used") and `new Element`
fails with `Unknown type 'Element'`. Namespaces need compiled facade modules
(`lib/*.orbt`) in the package, which is `ccl bindgen` territory.

`ccl bindgen V12.dll --coi ...` also fails right now:

```text
Error: Could not load file or assembly 'Origami, Version=3.9.3.0'.
```

The facade generator loads the target assembly and its references from the probe
path, and `Origami` is not next to `V12.dll` in the bindings build output. Until
that is fixed (copy the reference, or teach bindgen a probing path), style B is
not servable. Use style A.

## 3. Build and install

```powershell
# Build + pack, default output build/contract/V12.Bindings.coi
powershell -NoProfile -ExecutionPolicy Bypass -File tools/pack-v12-contract-bindings.ps1

# Pack and install into a game project
powershell -NoProfile -ExecutionPolicy Bypass -File tools/pack-v12-contract-bindings.ps1 -Install -Project ..\MyGame

# Reuse an existing build
powershell -NoProfile -ExecutionPolicy Bypass -File tools/pack-v12-contract-bindings.ps1 -NoBuild
```

| Option | Default | Meaning |
|---|---|---|
| `-Configuration` | `Release` | Build configuration. |
| `-Output` | `build/contract/V12.Bindings.coi` | Archive to write. |
| `-Project` | current dir, walked upward | Project root for `-Install`. |
| `-Install` | off | Run `ccl install` into that project. |
| `-NoBuild` | off | Skip `dotnet build`. |
| `-DryRun` | off | Print the command, change nothing. |

The script:

1. builds `V12.Basic/libs/V12.Bindings/V12.Bindings.csproj`,
2. takes every `V12*.dll` from that build output (minus editor/MCP/Studio/SDK and
   test assemblies),
3. runs `ccl pack V12.Bindings --bind <dll>... -o <out>`,
4. reopens the archive and checks the manifest and the binding count,
5. optionally installs.

It deliberately does **not** ship `Contract.*` or `ObjektRT.*` assemblies. The
compiler and the host already load those, and a second copy in `bindings/` only
creates load-order surprises.

## 4. What the package looks like

```text
V12.Bindings.coi
├── manifest.json          # name V12.Bindings, modules [], bindings [...]
└── bindings/
    ├── V12.Bindings.dll
    ├── V12.dll
    ├── V12.Basic.dll
    ├── V12.Audio.dll
    ├── V12.Gravity.dll
    ├── V12.Physics.dll
    └── V12.Rendering.dll
```

`modules` is empty on purpose: there is no compiled module to import, only
binding assemblies to register. `ccl install` extracts to
`.purr/packages/V12.Bindings/`, records the dependency in `contract.ctproj`, and
from then on the compiler, the language server and `vcsdk build` pick it up with
no `--bind`.

`vcsdk sync` publishes the same project to the Purr NuGet feed as
`Finite.V12.Bindings`. The assembly and this `.coi` archive keep the
`V12.Bindings` name, so existing `--bind V12.Bindings.dll` flags do not change.

The current CLI packs a raw bindings-only package at version `1.0.0` and has no
`--version` flag for that form. That is fine for a dev artifact: consumers care
about the assembly identity, not the package version.

## 5. Using it

After `ccl install`, no import and no flag are needed:

```ct
Contract Freight {
    static fn Main() {
        let door = V12.World.FindByName("Gate");
        V12.Components.SetBool(door, "GateComponent", "Locked", false);
        V12.Log.Info("gate unlocked");
    }

    static fn OnUpdate(dt: float) {
        // dt is the fixed step, already deterministic
    }
}
```

Numbers passed to `V12.Components` shape parameters are the `MeshShape` enum as
an integer (`0` box, `1` sphere, and so on), so prefer element-level authoring in
WorldML over spawning shapes by number when the shape matters.

The Origami file dialog is a component plus a binding module. Attach one to an
element under a UI canvas, open it, then poll `IsOpen` and read `Result`:

```ct
Contract SaveWorld {
    static fn Main() {
        let id = V12.World.FindByName("Browser");
        V12.Components.AddComponent(id, "FileDialog");
        V12.FileDialog.Open(id, 0, "", ".v12pak", "V12 packs");
    }

    // Call from your tick. Result holds the last completion until the next
    // open, so compare it with the previous value before acting on it.
    static fn CheckResult() {
        let id = V12.World.FindByName("Browser");
        if (V12.FileDialog.IsOpen(id)) { return; }
        V12.Log.Info(V12.FileDialog.Result(id));
    }
}
```

Modes are `0` open, `1` save, `2` select folder. `Filters`/`FilterLabels` are
comma-separated extension suffixes (`.v12pak,.zip`), not globs.
`V12.FileDialog.SetInline(id, true, 800.0, 500.0)` draws the browser in the
element's own rect instead of a modal.

### Runtime registration

`ContractScriptRuntime`, `ContractComponentRegistry`, `ContractV12Host` and
`ObjektRTGamepak` all call `RegisterBindingAssembly(typeof(V12Log).Assembly)`
themselves, so the *host* already exposes these modules at runtime. The package
is a compile-time and editor-time fix: it is what lets `ccl build`, the LSP and
`vcsdk build` see the same surface the host will provide.

## 6. Verifying a change

```powershell
# 1. Package builds and carries 7 assemblies
tools/pack-v12-contract-bindings.ps1 -NoBuild

# 2. A project compiles against it with no --bind
ccl install build/contract/V12.Bindings.coi
ccl build
```

A new binding module added to `V12.Bindings` needs nothing else: rebuild the
package, reinstall, and the module appears. A module that calls into a *new*
assembly needs that assembly's `V12*.dll` in the build output, which the `V12*`
sweep already covers.

## 7. Known gaps

- **The `vcsdk new` template does not compile** (section 2B). Either rewrite it
  to binding-module style, or fix `bindgen` for V12 assemblies first.
- **`ccl bindgen` needs `Origami` on the probe path** before facade packages can
  be produced.
- **No simulated clock binding.** `V12.Time` does not exist; `DateTime.Now()` and
  `Time.Now()` are wall clock. See
  [`CONTRACT_TIME_AND_CALENDARS.md`](CONTRACT_TIME_AND_CALENDARS.md).
- **Bindings-only packages are fixed at `1.0.0`** by the current `ccl pack`
  raw-module form.

## 8. Related docs

- [`../Contract/docs/COI_FORMAT.md`](../Contract/docs/COI_FORMAT.md): archive
  layout, manifest fields, install behaviour
- [`../Contract/docs/BINDGEN.md`](../Contract/docs/BINDGEN.md): generated
  facades and `--coi` mode
- [`../Contract/docs/ctproj.md`](../Contract/docs/ctproj.md): `Dependencies`,
  `NuGetDependencies`, project fields
- [`CONTRACT_TIME_AND_CALENDARS.md`](CONTRACT_TIME_AND_CALENDARS.md): the clock
  side of the same surface
- [`BUILDING_GAMES.md`](BUILDING_GAMES.md): gameplay cheatsheet
