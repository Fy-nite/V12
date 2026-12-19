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

**This compiles today, provided the facade package is installed next to the
bindings package** (see §3, `-Facades`). Style B needs compiled facade modules
(`lib/*.orbt`) in a package, which is `ccl bindgen` territory:

```powershell
# Generates V12.Facades.coi covering the whole Finite.V12.All assembly set
powershell -NoProfile -ExecutionPolicy Bypass -File tools/pack-v12-contract-bindings.ps1 -Facades

ccl install build/contract/V12.Facades.coi
ccl build   # the style-B script above now compiles with no --bind/--link
```

Bindgen previously failed on real V12 outputs (`Could not load file or assembly
'Origami, Version=3.9.3.0'` — dependencies are not copied flat beside a library
build). It now probes target directories, `--probe` dirs, and the
`.deps.json`/NuGet closure, skips members whose CLR names are not valid
Contract identifiers (e.g. a record's `_<Clone>$`), and the compiler keeps
facade method signatures in compiled modules so instance calls like
`cube.AddComponent(...)` and type-rooted chains like
`GameRoot.SelectedWorld.AddElement(...)` resolve. See
[`../Contract/docs/BINDGEN.md`](../Contract/docs/BINDGEN.md).

Prefer style A for new game code unless you specifically want CLR types: the
binding modules are the smaller, stabler surface. Style B tracks the exact
CLR API (including its churn) and the facade package is correspondingly large.

## 3. Build and install

```powershell
# Build + pack, default output build/contract/V12.Bindings.coi
powershell -NoProfile -ExecutionPolicy Bypass -File tools/pack-v12-contract-bindings.ps1

# Pack and install into a game project
powershell -NoProfile -ExecutionPolicy Bypass -File tools/pack-v12-contract-bindings.ps1 -Install -Project ..\MyGame

# Also generate the CLR facade package (all of Finite.V12.All) and install both
powershell -NoProfile -ExecutionPolicy Bypass -File tools/pack-v12-contract-bindings.ps1 -Facades -Install -Project ..\MyGame

# Reuse an existing build
powershell -NoProfile -ExecutionPolicy Bypass -File tools/pack-v12-contract-bindings.ps1 -NoBuild
```

| Option | Default | Meaning |
|---|---|---|
| `-Configuration` | `Release` | Build configuration. |
| `-Output` | `build/contract/V12.Bindings.coi` | Bindings archive to write. |
| `-FacadeOutput` | `V12.Facades.coi` beside `-Output` | Facade archive to write (with `-Facades`). |
| `-Project` | current dir, walked upward | Project root for `-Install`. |
| `-Install` | off | Run `ccl install` into that project (facades too, with `-Facades`). |
| `-NoBuild` | off | Skip `dotnet build`. |
| `-DryRun` | off | Print the commands, change nothing. |
| `-Facades` | off | Also run `ccl bindgen` over the `Finite.V12.All` assembly set and pack `V12.Facades.coi`. |

The script:

1. builds `V12.Bindings/V12.Bindings.csproj` (top-level at the monorepo root),
2. takes every `V12*.dll` from that build output (minus editor/MCP/Studio/SDK and
   test assemblies),
3. runs `ccl pack V12.Bindings --bind <dll>... -o <out>`,
4. reopens the archive and checks the manifest and the binding count,
5. with `-Facades`: builds `V12.All`, stages every module assembly listed in
   `V12.All.csproj` flat (with its `.deps.json`, so bindgen resolves packaged
   dependencies from the NuGet cache), runs
   `ccl bindgen <targets...> --bind V12.Bindings.dll --coi <facade-out>`, and
   verifies the facade archive's module/binding counts,
6. optionally installs.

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
    ├── V12.Rendering.dll
    └── V12.Voice.dll
```

The `-Facades` archive (`V12.Facades.coi`, currently ~15 MB) covers the whole
`Finite.V12.All` set — every module `V12.All.csproj` references, derived from
that file so new modules flow in automatically (`Bindings` itself ships as
the `--bind` assembly, reserving the `V12.*` binding names):

```text
V12.Facades.coi
├── manifest.json          # name V12, namespaces { V12, V12.Core, ... -> lib modules }
├── lib/
│   ├── V12.orbt
│   ├── V12.Core.orbt
│   ├── V12.Basic.orbt
│   └── ...                # one module per generated facade namespace
└── bindings/
    ├── V12.dll            # every V12.All module assembly
    ├── V12.Basic.dll
    ├── ...
    └── V12.Bindings.dll
```

Install both archives into a game project to use style A and B side by side;
the binding modules win their reserved names, everything else resolves
through the facades.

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

## 4b. NuGet alternative: `Finite.V12.All` from the local feed

Instead of installing the `.coi` archives, a project can consume the same
assemblies through Contract's NuGet support. `tools/pack-purr.ps1` /
`vcsdk sync` publish `Finite.V12.*` (including the dependency-only
`Finite.V12.All` metapackage) to `$(PURR_HOME)/packages`, which `ccl restore`
now reads alongside `nuget.config` local sources and the local NuGet caches:

```json
{
  "Name": "MyGame",
  "Type": "exe",
  "Main": "scripts/Main.ct",
  "Output": "bin",
  "LinkAssemblies": ["V12", "V12.Basic"],
  "NuGetDependencies": [
    { "Name": "Finite.V12.All", "Version": "1.0.0" }
  ]
}
```

`ccl build` / `vcsdk build` auto-restore the full transitive graph into
`.purr/nuget/`, register `[ClassBinding]` modules from `V12.Bindings.dll`,
resolve `<ClrImport>` types/`Path:` names, and resolve `LinkAssemblies` /
`<AssemblyRef>` simple names from the restored DLLs. No `ccl install` and no
hand-staged `bin/`/`obj/` copies of `V12*.dll` are required, and a deleted
`.purr/nuget` tree is repaired automatically on the next build. The
`.coi` path above remains available for compiled facade modules.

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
# 1. Package builds and carries 8 assemblies
tools/pack-v12-contract-bindings.ps1 -NoBuild

# 2. A style-A project compiles against it with no --bind
ccl install build/contract/V12.Bindings.coi
ccl build

# 3. Facades: full Finite.V12.All set, then a style-B project compiles too
tools/pack-v12-contract-bindings.ps1 -Facades -NoBuild
ccl install build/contract/V12.Facades.coi
ccl build   # with `import V12.Core; ... new Element(...)` in Main.ct
```

A new binding module added to `V12.Bindings` needs nothing else: rebuild the
package, reinstall, and the module appears. A module that calls into a *new*
assembly needs that assembly's `V12*.dll` in the build output, which the `V12*`
sweep already covers. A new *engine module* joins the facade package by being
referenced from `V12.All.csproj` (`Finite.V12.All`); `-Facades` derives its
target list from there.

## 7. Known gaps

- **Scaffolding does not install the packages for you.** A fresh `vcsdk new`
  game still needs `ccl install` for `V12.Bindings.coi` (style A) and
  `V12.Facades.coi` (style B) before `ccl build`/`vcsdk build` succeeds. The
  template script itself is style B and compiles once both are installed.
- **Built paks ship compiled code only.** `vcsdk build` stages the single
  `ccl build` bundle as `scripts/main.orbt` (registered as an
  `ObjektRTGamepak`/`IV12Gamepak`, no host-side recompile) and precompiles
  `scripts/**/*.cs` components into `paks/V12CSharp_<project>.dll`; `.ct`/`.cs`
  sources and `.purr` packages are not packed. The bundle entry is the first
  `Main` type in bundle order, so keep `Main` in one contract — the build
  warns when a bundle carries several.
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
