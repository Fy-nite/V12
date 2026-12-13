# Prefab packs

Installable bundles of prefabs, scripts and assets. A pack is content plus code,
not a game: it has no world and no entry point.

```
<pack id>/
  pack.json
  prefabs/*.xml        WorldML element subtrees, one file per prefab
  scripts/**/*.cs      components compiled into the project
  assets/**            resolved as v12://Assets/<pack id>/...
```

`pack.json` is editor metadata (id, version, display names, thumbnails,
parameters, required modules). The project's `manifest.json` is still generated
by the editor or `vcsdk`; a pack never replaces it.

Current packs:

| Pack | Contents |
|---|---|
| `AcmeVehicles` | `acme.sedan`, baked from `VehiclePreset.Sedan` by `tools/PrefabBaker` |

## Status

The format is defined here and the first prefab is baked, but the editor import
is not built yet. For now, copy a pack's prefab into the project:

```powershell
copy V12-Packs/AcmeVehicles/prefabs/acme.sedan.xml `
     MyGame\scenes\templates\
```

Then open the project in V12 Studio and drag the prefab from the Project browser.

## Rules

- Template names are flat and case-sensitive, so prefix every prefab with the
  pack id: `acme.sedan`, not `sedan`. Keep one root element per file.
- After install, prefab files must sit directly in `scenes/templates/`, because
  `WorldTemplateProvider.LoadFromDirectory` does not recurse.
- Component class names share one simple-name registry. Prefix them with the pack
  id (`AcmeSedanController`) or two packs will silently lose one component.
- Ship scripts as C# sources, not DLLs, so the editor can compile them and attach
  them to prefabs. Project `paks/*.dll` are not loaded while editing.
- Put assets under `assets/<pack id>/` and reference them as
  `v12://Assets/<pack id>/...`.
- A prefab must not carry `uid` values. Template expansion strips them anyway, so
  baking a pinned uid only makes the file misleading.
