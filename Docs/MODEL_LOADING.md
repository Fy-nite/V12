# 3D model loading

V12 imports model files in the engine, not in a renderer. Assimp is the single
importer: static meshes, skinned meshes and animation clips all come through
`ModelLoader`, and the result is ordinary scene content (`StaticMesh` or
`SkinnedMeshComponent` + a renderer + a material), so a model behaves like any
other element.

NovaV2 is the reference renderer. Pulsar (MonoGame) and Rockstar (Raylib) are
discontinued but kept in the repo.

## Import is explicit

The importer builds elements; it does not sit on a live component and rebuild
them later. Call it once, keep the root, and edit the tree like any other scene
content.

```csharp
var desk = new Element("Desk");
desk.SetPosition(3.0f, 0.575f, -3.6f);
desk.SetRotation(0f, -28f, 0f);
desk.AddComponent(new ScaleComponent(0.5f));
world.AddElement(desk);

Element model = ModelImporter.Import(desk, "v12://samples/Desk.glb");
```

`Import` returns the root it created under `desk`. The root carries a
`ModelInstance` metadata component, and the parts below it are persistent
elements.

```csharp
public sealed class ModelImportOptions
{
    public bool TriplanarFallback { get; set; } = true;
    public float AnimationSampleRate { get; set; } = 30f; // recorded; clips sample at 30 Hz
    public bool AddSkeletalPlayer { get; set; } = true;
    public bool AutoPlayFirstClip { get; set; } = true;
    public bool AddMeshColliders { get; set; }            // mesh collider per static part
}
```

If the file cannot be resolved, the importer logs the failure and leaves the
root in place without parts. It does not throw into gameplay code.

## What gets created

Static model:

```xml
<Element name="Desk">
  <LocalTransform>...</LocalTransform>
  <Component type="ModelInstance" AssetPath="v12://samples/Desk.glb" ModelName="Desk" />

  <Element name="Desk_top">
    <Component type="StaticMesh" SourcePath="v12://samples/Desk.glb" PartIndex="3" />
    <Component type="MeshRendererComponent" />
    <Component type="MaterialComponent" R="0.7" ... />
  </Element>
</Element>
```

Skinned model:

```xml
<Element name="Character">
  <Component type="ModelInstance" AssetPath="v12://Assets/CesiumMan.glb" ModelName="CesiumMan" />
  <Component type="SkeletalManagerComponent" AssetPath="v12://Assets/CesiumMan.glb" AutoPlay="True" />
  <Component type="SkeletalPlayerComponent" LoopOnLoad="True" />

  <Element name="CesiumMan">
    <Component type="SkinnedMeshComponent" PartIndex="0" />
    <Component type="SkinnedMeshRendererComponent" />
    <Component type="MaterialComponent" ... />
  </Element>
</Element>
```

No vertex arrays, bone streams or binary payloads are written to WorldML. The
source reference is the durable part; geometry is re-fetched when the world
loads.

## `ModelInstance` is metadata

`ModelInstance` records where the tree came from and how it was imported:

| Member | Purpose |
|---|---|
| `AssetPath` | Source path (`v12://`, `res://` or a file path) |
| `ModelName` | Name the tree was imported under |
| `TriplanarFallback` | Whether parts without UVs were projected at import |
| `SampleRate` | Animation sample rate requested at import |

It owns nothing. Delete it and the imported elements stay, save and reload
normally. It exists for provenance, reimport tooling and inspectors.

Changing `AssetPath` does **not** rebuild anything. Reimport explicitly:

```csharp
element.RemoveChild(oldRoot);
Element refreshed = ModelImporter.Import(element, newPath);
```

## Static parts

`StaticMesh` is the mesh resource for one part:

| Member | Meaning |
|---|---|
| `SourcePath` | Model the part came from |
| `PartIndex` | Index into the model's flat part list |
| `MeshPoints`, `MeshUvs`, `MeshNormals`, `MeshTangents`, `Indices` | Runtime arrays, filled from the source on first read when empty |
| `Material` | Legacy Assimp material; imported parts use `MaterialComponent` instead |

`MeshRendererComponent` is the draw entry. `GameRoot` prefers it over a bare
mesh component, so one element is one draw. The old `type="MeshRenderer"` name
still resolves through `[ComponentAlias("MeshRenderer")]`.

Each part is a normal element. Replace its material, reparent it, or toggle it:

```csharp
var part = desk.Children.First(child => child.Name == "Desk_top");
part.AddComponent(new MaterialComponent { ShaderUri = "shader://game/wood" });
```

`MaterialComponent` is the only material path. It wins over anything the file
authored, and the importer stamps one on every part so an imported surface never
falls back to a flat default.

Scale advice: glTF is authored in metres. Check the model's raw bounds (the
`Desk.glb` sample is about 4 x 2.3 x 2.1 units) and use `ScaleComponent` rather
than editing the file.

## Skinned parts

The importer splits a skinned model into a rig and parts:

- `SkeletalManagerComponent` owns the bone table, clips and animator.
- `SkeletalPlayerComponent` owns per-character clip/time/speed/pause state.
- `SkinnedMeshComponent` references one part of the manager's skeleton asset by
  `PartIndex`.
- `SkinnedMeshRendererComponent` implements `ISkinnedMeshRenderable` and reads
  the pose the manager publishes.

The manager no longer generates or owns the part elements. An imported skinned
tree is saved like any other scene, and `SkeletalManagerComponent` only reloads
the rig.

If a `SkinnedMeshComponent` has no explicit manager, it resolves one from its
element or its parent element, which covers the normal imported layout.

`V12.Skeletal` no longer imports files. Assimp produces the engine's
`SkeletonAsset`, and the module builds only the runtime (animator, backends, IK,
components). Clips are sampled at 30 Hz by the importer.

## Asset paths and mounts

`ModelLoader.ResolvePath` resolves a path in this order:

1. `v12://mount/path` through the registered `V12AssetResolver`.
2. `res://path` through the Godot project (NovaV2 only).
3. A path that already exists as a file.
4. The resolver's default mount (`ResolveRelative`).
5. Relative to the process working directory.

Mounts are how a game or tool exposes content:

```csharp
var resolver = new V12AssetResolver();
resolver.Mount("samples", @"<path-to-checkout>\V12-Samples");
root.Registry.RegisterOrReplace("AssetResolver", resolver);
// now v12://samples/Desk.glb resolves to <path-to-checkout>\V12-Samples\Desk.glb
```

The first segment of a `v12://` URI is a mount name. If it is not a registered
mount, the whole remaining path is resolved against the default mount, so
`v12://Models/rock.glb` works from the pack root. `SetDefaultMount` chooses that
root explicitly; otherwise the first registered mount wins.

For `.v12pak` content, models ship under `assets/meshes/` and are addressed
through the pack's manifest. See
[`../V12-Engine/Docs/v12pak-spec.md`](../V12-Engine/Docs/v12pak-spec.md).

## Textures

Embedded images are extracted once into a per-user cache and referenced by a
logical URI, so a world saved on one machine resolves on another:

- Windows: `%LOCALAPPDATA%/V12/models/v1/textures/`
- macOS: `~/Library/Caches/V12/models/v1/textures/`
- Linux: `$XDG_CACHE_HOME/V12/models/v1/textures/` or `~/.cache/...`

The file name is the SHA-256 of the image bytes plus the guessed extension, so
the same image shared by two models is written once. Material texture slots store
`v12://cache/models/v1/textures/<sha>.png`; `V12AssetResolver` mounts that
`cache` root automatically. The cache is disposable: delete it and the next
import regenerates what is missing.

Loose images resolve relative to the model file and are stored as absolute
paths. Embedded and loose paths both go through the normal texture loader later.

A texture that fails to load is warned once per path by the host and the slot is
left empty; the material still draws.

NovaV2's loader decodes PNG, JPEG, WebP, BMP, TGA, KTX, DDS, EXR and SVG.
Compressed container formats such as KTX2 are not handled by the embedded
extractor (it writes PNG/JPEG/WebP/BMP/TGA/DDS/EXR-style payloads); export PNG
or JPEG for portable embedded textures.

## Materials authored in the file

`MaterialComponent.FromModelMaterial` copies the file's PBR material:

| File value | Component field |
|---|---|
| Base colour / diffuse x opacity | `R`, `G`, `B`, `A` |
| Metallic / roughness factors | `Metallic`, `Roughness` |
| Emissive colour + strength | `EmissionR/G/B`, `EmissionEnergy` |
| Normal scale | `NormalScale` |
| Alpha cutoff / blend | `AlphaCutoff`, alpha |
| Two-sided / no shading | `DoubleSided`, `Unlit` |
| Base-colour texture UV set | `UvSet` |
| Base colour, normal, metallic, roughness, emission, occlusion | texture slot paths |

`MaterialName` records the authored material name for inspectors and debugging.

The importer picks the UV channel the material's textures actually address
(glTF often uses `TEXCOORD_1`), falling back to channel 0 and then scanning the
mesh's channels. A mesh with texturing but no UV set gets triplanar projection
when `TriplanarFallback` is on; otherwise it samples a single texel and reads as
flat colour.

glTF packs metallic (blue) and roughness (green) into one image. The importer
binds that file to both slots and the backend reads the right channel per slot;
NovaV2 documents this in its material path.

## Import conventions

`ModelLoader` imports with Assimp (`AssimpNetter`) and normalises the result:

- `Triangulate` + `JoinIdenticalVertices`; non-triangle faces cannot survive.
- `LimitBoneWeights`, so each vertex carries at most four influences.
- No global UV flip. OBJ and DAE author V bottom-up, so their V is flipped;
  glTF and FBX stay top-down, matching Godot/Vulkan.
- Normals are normalised; meshes without authored normals have them derived by
  the renderer from winding.
- Tangents are computed from the chosen UV set (Lengyel), Gram-Schmidt against
  the normal, with the binormal sign packed into `w`.
- Node matrices are transposed from Assimp into the row-vector convention V12
  uses everywhere (`local x parent`).
- An `AssimpContext` is created and disposed per import, so no native memory is
  retained.

Supported extensions: `glb`, `gltf`, `obj`, `fbx`, `dae`, `ply`, `stl`, `3ds`,
`x`, `off`, `abc`, `lwo`, `ctm`. glTF/GLB is the recommended interchange format.

## Animated and skinned models

Bones, inverse binds, skin weights and node-channel clips come from the same
Assimp import. The importer:

- builds the bone table from the node tree plus `Mesh.Bones`;
- folds non-bone ancestors into each bone's reference local;
- transposes `Bone.OffsetMatrix` into the inverse bind;
- maps clips to bones by node name and samples them at 30 Hz;
- computes skinned bounds from the reference pose.

`SkeletalPlayerComponent` drives playback:

```csharp
player.Play("Walk", loop: true);
player.Time = 0.75f;   // seek
```

See [`ANIMATION.md`](ANIMATION.md) for clips, bone attachments and IK. The
runnable sample is
[`V12-Samples/SkinnedCharacter`](../V12-Samples/SkinnedCharacter/README.md).

## Editor and WorldML

`ModelInstance`, `StaticMesh` and the skeletal components expose `AssetPath` (or
`SourcePath`) inspector fields restricted to the model extensions above.

WorldML instantiates components by type name, and the imported tree is normal
scene content:

```xml
<Element name="Desk">
  <LocalTransform>
    <Position>3,0.575,-3.6</Position>
    <Rotation>0,-28,0</Rotation>
    <Scale>0.5,0.5,0.5</Scale>
  </LocalTransform>
  <Component type="ModelInstance" AssetPath="v12://samples/Desk.glb" />
  <Element name="Desk_top">
    <Component type="StaticMesh" SourcePath="v12://samples/Desk.glb" PartIndex="0" />
    <Component type="MeshRendererComponent" />
    <Component type="MaterialComponent" R="0.7" G="0.5" B="0.3" />
  </Element>
</Element>
```

Only source references, transforms and materials are saved. `StaticMesh` refills
the arrays from the source when the world loads.

The old `MeshAsset` component is gone. `type="MeshRenderer"` still loads through
the alias and resolves to `MeshRendererComponent`.

## Lifecycle and performance

- Import is synchronous and explicit. `ModelImporter.Import` loads the file at
  call time.
- `ModelLoader` caches one `ModelDocument` per resolved path, shared by every
  part. Call `ModelLoader.ClearCache()` after changing a model on disk or
  reloading content.
- `StaticMesh` re-fetches its part from the shared document on first read, so a
  reloaded world pays one import, not one per part.
- `ModelImporter` produces one element (and usually one draw) per mesh part.
  Flatten a large prop in the source or add a dedicated merged mesh if the part
  count is a problem.
- Generated geometry is derived data: do not sync or save the arrays, and do not
  hold live part references across a reimport.

## Limitations

- Static and skinned loading only. Morph targets are ignored.
- Multiple skins in one file are merged into one bone table; a file with two
  unrelated skeletons needs separate imports.
- No LOD generation, instancing or mesh compression. Draco/meshopt-compressed
  glTF can fail to import depending on the Assimp build; export uncompressed if
  a file loads empty or throws.
- Uncompressed embedded textures are skipped (compressed embedded images are
  extracted).
- Node transforms that cannot decompose to TRS lose rotation/scale.
- One material per mesh part; Assimp's material split determines the parts.
- Reparenting a `SkinnedMeshComponent` away from its manager element loses the
  implicit manager reference unless `Manager` is set explicitly.

## Troubleshooting

| Symptom | Check |
|---|---|
| `FileNotFoundException` | Resolution order above; the mount name is the first `v12://` segment; the pak manifest maps the file |
| Model draws black/flat | Missing texture path (check the host warning), no UVs and triplanar off, or a material override with no textures |
| Textures look wrong on OBJ/DAE | V flip is format-specific; do not pre-flip on export |
| Inside-out faces | Enable `DoubleSided` on the material or fix winding in the source |
| Model invisible | Scale/position, camera near/far, or the host did not load a renderer that draws the mesh layer |
| Animation does not play | Check `SkeletalManagerComponent.Asset`, the clip name, and that the parts carry `SkinnedMeshComponent` |
| Skinned parts are static | The skeletal builder was not registered; load `V12.Skeletal` before importing |
| Very slow first frame | Import is synchronous; preload before the first visible frame |

## Related documents

- [`ANIMATION.md`](ANIMATION.md) - skeletal animation, clips, bone attachments
- [`BUILDING_GAMES.md`](BUILDING_GAMES.md) - scene and gameplay cheatsheet
- [`SHADERS.md`](SHADERS.md) - custom materials on imported parts
- [`../V12-Engine/Docs/v12pak-spec.md`](../V12-Engine/Docs/v12pak-spec.md) - asset layout inside a pak
