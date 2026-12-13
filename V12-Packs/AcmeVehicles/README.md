# Acme Vehicles (prefab pack)

A prefab pack, not a game. It carries element subtrees plus any scripts and assets
they need, so an editor project can drop them in as regular assets.

```
AcmeVehicles/
  pack.json
  prefabs/
    acme.sedan.xml      baked by tools/PrefabBaker from VehiclePreset.Sedan
```

## What is in it

`acme.sedan` is the `V12.Vehicle` sedan: chassis with a box collider and dynamic
body, four suspension wheels with tire presets, a driver seat, headlights and
taillights. The prefab is generated, not hand-copied:

```powershell
dotnet run --project tools/PrefabBaker -- `
  --recipe sedan `
  --name acme.sedan `
  --out V12-Packs/AcmeVehicles/prefabs/acme.sedan.xml
```

Re-run that after changing `VehiclePreset.Sedan` or `VehicleBuilder`; the prefab
is a snapshot of the builder's output.

## Using it today

The editor import is not built yet, so install it by copying the prefab into the
project's template folder:

```powershell
copy V12-Packs/AcmeVehicles/prefabs/acme.sedan.xml `
    MyGame\scenes\templates\
```

Then open the project, find `acme.sedan` in the Project browser under
`scenes/templates`, and drag it in (or use Element -> Place Template).

The prefab needs `V12.Vehicle` in the host slot, which NovaV2 ships. A game
without that module sees the element but drops `VehicleComponent` with an
"unknown component type" warning.

## Pack rules

- `pack.json` is pack metadata. It is not the pak `manifest.json`; the project
  still packs its own manifest.
- Prefab files must sit flat in `scenes/templates/` after install, because
  `WorldTemplateProvider.LoadFromDirectory` only reads the top level.
- Template names are flat and case-sensitive, so every pack prefixes them with
  its id: `acme.sedan`, never `sedan`.
- Scripts ship as C# sources, not DLLs, so the editor can compile them into the
  project and attach them to prefabs. Prefix component class names with the pack
  id; component types share one simple-name registry.
- Assets live under `assets/<pack id>/` and are referenced as
  `v12://Assets/<pack id>/...`.
