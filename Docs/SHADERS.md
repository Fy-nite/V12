# Shaders

V12 shader support: what the contract already holds, which of Godot's three doors we use, and the order of work.

## The decision

**Author in V12 surface GLSL. Every backend accepts it; NovaV2 translates it to GDShader.**

This reverses the earlier GDShader-authoring decision. Arbitrary GLSL to GDShader was rejected there, and still is: arbitrary GLSL arrives with versions, extensions, `layout(...)` qualifiers, uniform blocks and custom vertex attributes, and has to be mapped onto Godot's fixed built-in set (`VERTEX`, `NORMAL`, `UV`, `ALBEDO`, ...). The failure modes are silent: a wrong `gl_Position` decomposition or a missing uniform hint produces plausible-looking output that renders wrong, with no error.

What changed is the shape of the authored language. Canonical V12 GLSL is a *defined subset*: one source, `void vertex()` / `void fragment()`, GLSL helper functions, plain `uniform`/`varying` declarations, and R3D surface-shader built-in names (`POSITION`, `TEXCOORD`, `ALBEDO`, `METALNESS`, ...). That shape is exactly what Rockstar's R3D surface shaders already consume natively, and it is the same shape as GDShader with a different built-in vocabulary, so GLSL-to-GDShader is a renaming exercise with a closed mapping table (below). Anything outside the subset — strict GLSL stage plumbing (`gl_Position`, `layout(...)`, `#version`, top-level `in`/`out`), Godot-only built-ins, R3D-only material sampling — fails in NovaV2's transpiler with a line number instead of silently miscompiling.

So no renderer knows what a game authored against: games and paks ship `ShaderSourceLanguage.Glsl`, Rockstar passes it to R3D verbatim, and NovaV2 runs `GlslToGodotTranspiler` (`NovaV2.Shared/Shaders/`) inside `CreateShader`. The `GodotSpatial`/`GodotCanvasItem` program languages remain as deprecated pass-through for pre-GLSL manifests.

## Three doors

Godot offers three separate mechanisms, and conflating them is what makes this confusing.

| Door | What it is | Consumer | Status |
| --- | --- | --- | --- |
| 0. `ShaderMaterial` | GDShader source on `Shader`, engine does the lighting | NovaV2, per-material lit shaders | shipped for gameplay materials via `MaterialComponent.ShaderUri` |
| 1. `CompositorEffect` | GLSL compute on the rendered frame (post-process) | NovaV2 screen-space effects | needs Phase 2 |
| 2. `RenderingDevice` | raw GLSL/SPIR-V, you own buffers, pipelines, lighting | NovaV2 procedural (fur shells, wind, noise) | needs Phase 2 |

Per-material toon is door 0. Raw GLSL in doors 1 and 2 is for procedural and screen-space work, where the result crosses back into an ordinary material through `Texture2DRD`. Doors 1 and 2 do not give you a custom lit material on a mesh.

## Why not SPIR-V for scene materials

Verified from Godot 4.7's class reference:

- `RDShaderFile` and `RDShaderSource` both state they are "only meant to be used with the `RenderingDevice` API" and are "not to be confused with Godot's own `Shader` resource, which is what Godot's various nodes use for high-level shader programming."
- `ShaderMaterial.shader` is typed `Shader`. There is no `ShaderRD` resource in the 4.7 class reference, and no documented bridge from `RDShaderSPIRV` to `Shader`.
- `Texture2DRD` is a **one-way** bridge: a raw `RenderingDevice` texture can be fed into `material.albedo_texture`. Shaders do not cross the other way.

So the `RenderingDevice` route means owning vertex/index buffers, uniform sets, pipelines, render passes, depth and blend state, per-frame command lists, **and lighting**. Godot's lights, shadows, tonemapping and PBR are all bypassed. That is writing a renderer inside Godot, not abusing an API.

Third-party work confirms the boundary rather than crossing it:

- `teamclouday/SPIRV-Importer` imports `.spv` as `RDShaderSPIRV`, and its own example scene feeds a **compute** shader into a `TextureRect`. Same door 2 pattern, with the import step automated.
- `shaderbridge` converts Unity ShaderLab/HLSL to GDShader. `glslify-godot` did GLSL to GDShader for Godot 3.x and is abandoned. `crshader` transpiles its own Crystal DSL to GDShader. There is no maintained general GLSL to GDShader tool.

## Door 0: per-material lit shaders

`light()` is what makes engine-style lit materials affordable. Godot lights the material; the shader overrides the lighting response:

```glsl
shader_type spatial;

uniform sampler2D albedoTex : source_color, repeat_enable;

void fragment() {
    ALBEDO = texture(albedoTex, UV).rgb;
    METALLIC = 0.0;
    ROUGHNESS = 1.0;
}

void light() {
    float ndl = dot(NORMAL, LIGHT_DIRECTION);
    float ramp = smoothstep(0.35, 0.5, ndl);   // toon step
    LIGHT_COLOR = LIGHT_COLOR * ramp;
    LIGHT_ENERGY = ramp;
}
```

`light()` exposes `LIGHT_DIRECTION`, `LIGHT_COLOR`, `LIGHT_ENERGY`, `LIGHT_IS_DIRECTIONAL`, `ATTENUATION`, `SHADOW`, `NORMAL`, `VIEW`, and writes to `LIGHT`, `LIGHT_COLOR`, `LIGHT_ENERGY`. Shadows, tonemapping and the rest of the scene lighting stay intact.

Getting `render_mode` wrong gives unlit or double-lit output with **no error**, which is why the manifest carries the framing (below) instead of asking the shader to infer it.

## The asset: `.v12shader` and the `shader://` virtual file

One URI, three backing stores, resolved in order:

```
shader://<mount>/<name>
  ├─ 1. ShaderAssetRegistry (in-process)   built-ins: Paper's paper/text
  ├─ 2. Pak manifest                        vcsdk pack output
  └─ 3. On-disk .v12shader next to source  editor / loose dev run
```

A game writes `shader://game/wood` on a `MaterialComponent`. It never names a backend shader file:

```
shaders/wood.v12shader    manifest: reflection only, points at the source file (committed)
shaders/wood.glsl         canonical GLSL source, real file with LSP support (committed)
        │  shader://game/wood
        ├─► Rockstar:   R3D_LoadSurfaceShaderFromMemory(glsl)     verbatim
        └─► NovaV2:     GlslToGodotTranspiler(glsl) → Shader { Code = "shader_type spatial; ..." }
```

`.v12shader` is JSON. Source lives in a sibling `.glsl` file, never as an escaped string in JSON:

```json
{
  "name": "wood",
  "glsl": "wood.glsl",
  "framing": { "blend": "Alpha", "cull": "Back", "depthTest": true, "depthWrite": true, "lit": true }
}
```

- The top-level `glsl` value is a path relative to the manifest. `ShaderAssetLoader` reads the sibling file (loose directory and pak extraction both resolve it the same way); embedded-resource owners (Paper) resolve the matching embedded `.glsl` and pass the text to `ShaderAssetRegistry.RegisterJson`. `RegisterJson` with only a path and no resolved source throws. The `.glsl` file must travel beside the manifest everywhere the manifest goes, including pak assets.
- A legacy inline `backends` object (`glsl`, `godot_spatial`, `godot_canvas_item` source strings) is still accepted as fallback by `ShaderAssetRegistry`, but new manifests do not use it.
- Framing is structured manifest data (`framing` with V12 `BlendMode`/`CullMode` values plus `depthTest`/`depthWrite`/`lit`), parsed into `ShaderProgram.Framing`. NovaV2's transpiler turns it into the Godot `render_mode` line; Rockstar maps the same values onto its material, and `RenderFrameProducer` copies them into `MaterialDesc` for custom gameplay materials. The legacy `// v12-render-mode: ...` comment still works for programs created in code without framing; supplying both is a transpile error.
- Plain `uniform sampler2D tex0;` is canonical. NovaV2 emits the Godot hint `: filter_linear, repeat_disable`; writing Godot hints in canonical GLSL is an error.
- `parameters` and `textures` are derived from the GLSL `uniform` declarations by `GlslUniformScanner` at registration (declaration order, multi-declarators supported; arrays, uniform blocks and `layout(...)` are rejected with line numbers). Hand-written lists are still accepted for GLSL manifests but must match the derivation exactly. The registered version of a canonical GLSL shader is a hash of its source, so editing the source invalidates cached programs with no manual bump.
- `backends.spirv` is a reserved slot for a future Vulkan/D3D backend.

Reload: `ShaderAssetRegistry.Register(uri, program, version)` takes a version; canonical GLSL manifests get a content-hash version automatically (see above). `RendererResourceCache` documents that NovaV2 has no shader *update* entry point, so a version change destroys and recreates the shader. A watch mode that re-registers edited source gives hot reload.

## Canonical V12 GLSL (authored dialect) and the Godot mapping

One source. `void vertex()` and/or `void fragment()` (at least one required); helper functions take built-ins as parameters, never read stage built-ins directly. R3D `#pragma usage` / `#pragma motion` and `R3D_*` defines are accepted in the source and dropped by the Godot transpiler.

| Canonical (vertex) | Godot | Canonical (fragment) | Godot |
| --- | --- | --- | --- |
| `POSITION` | `VERTEX` | `POSITION` (world) | `(INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).xyz` |
| `TEXCOORD` | `UV` | `TEXCOORD` | `UV` |
| `NORMAL` | `NORMAL` | `NORMAL` | `NORMAL` * |
| `TANGENT` | `TANGENT` | `TANGENT` / `BITANGENT` | `TANGENT` / `BINORMAL` |
| `COLOR` | `COLOR` | `ALBEDO`, `ALPHA`, `EMISSION`, `NORMAL_MAP`, `SPECULAR`, `ROUGHNESS`, `TIME` | same names |
| `MATRIX_MODEL` | `MODEL_MATRIX` | `OCCLUSION` | `AO` |
| `MATRIX_NORMAL` | `MODEL_NORMAL_MATRIX` | `METALNESS` | `METALLIC` |
| `MATRIX_INV_VIEW` | `INV_VIEW_MATRIX` | | |
| `MATRIX_VIEW_PROJECTION` | `(PROJECTION_MATRIX * VIEW_MATRIX)` | | |
| `INSTANCE_CUSTOM`, `TIME` | same names | | |

\* Space warning: R3D fragment `NORMAL`/`TANGENT` are world space, Godot's are view space, so lighting math in `fragment()` is not portable between the two today; unshaded and normal-mapped usage is unaffected. `light()`-style custom lighting is out of scope for v1 and rejected.

Rejected loudly (line-numbered `TranspileException`, surfaced by NovaV2 as a `CreateShader` contract failure): `#version`, `#extension`, `layout(...)`, top-level `in`/`out`, `gl_Position`/`gl_FragColor`, `void main()`, `void light()`, `shader_type`, Godot sampler hints, sampler types other than `sampler2D` and sampler arrays, stage built-ins used in the wrong entry point or inside helper functions, `TANGENT.w` handedness, `INSTANCE_POSITION`/`INSTANCE_ROTATION`/`INSTANCE_SCALE`/`INSTANCE_COLOR`, `FRAME_INDEX`/`JITTER_INDEX`, fragment `COLOR` (pass a varying), fragment `MATRIX_*`, and R3D material auto-fetch (`R3D_NO_AUTO_FETCH`, `FetchMaterial`). `texture2D()` is accepted and renamed to `texture()`.

`ShaderProgram.VertexSpirV` / `FragmentSpirV` and the `Slang`/`Hlsl` languages remain unused reserved slots.

## Backend targets

| Backend | Consumer | Input | Notes |
| --- | --- | --- | --- |
| `glsl` (canonical) | Rockstar | `R3D.LoadSurfaceShaderFromMemory(source)` | verbatim, native |
| `glsl` (canonical) | NovaV2 | `GlslToGodotTranspiler` → `Shader { Code }` | rename/framing translation in `CreateShader` |
| `godot_spatial` / `godot_canvas_item` (legacy) | NovaV2 | `Shader { Code }` | pass-through, deprecated |
| `spirv` | a future Vulkan/D3D V12 renderer | `ShaderProgram.VertexSpirV` / `FragmentSpirV` | fields already exist, unused |

Authoring is canonical GLSL only; the `godot_*` manifest keys are fallback for old manifests.

## Phases

| # | Deliverable | Consumer |
| --- | --- | --- |
| 0 | `MaterialComponent.ShaderUri` → snapshot → `RenderFrameProducer` → `ShaderAssetRegistry` → `MaterialDesc`. Wired end to end; the remaining acceptance step is the hand-written lit toon `.gdshader` screenshot. | NovaV2, shipped |
| 1 | `shader://` resolution across all three stores, `godot` framing field, `Shaders` list in `V12PakManifest`, `vcsdk pack` step, watch mode, optional `EditorImportPlugin` for `.v12shader`. | NovaV2, now |
| 2 | Door 1 and door 2: `RDShaderSource` + `shader_compile_spirv_from_source` with GLSL, `Texture2DRD` into a material uniform, per-stage error reporting, `CompositorEffect` for post-process. | NovaV2 effects |
| 3 | Canonical GLSL authoring (manifest `glsl` path to a sibling `.glsl` file) with the NovaV2 GLSL-to-Godot transpiler; Paper's five shaders migrated as the proof corpus. Still deferred: `backends.spirv`, the `render_mode` to pipeline-state table for native renderers, optional Slang front-end via `slangc -target glsl`. | shipped (NovaV2 + Rockstar) |

Phase 0's plumbing is in place: a project's `shaders/**/*.v12shader` files and a
pak's shader assets are registered at startup, and a material naming the URI
compiles it. Phase 1 (full three-store resolution and pak packing) is next.

## Godot's rendering constraints

Verified against the 4.7 documentation:

- **Compositor effects are Mobile and Forward+ only.** NovaV2 runs Forward+.
- **Runtime compilation versus import.** `shader_compile_spirv_from_source` is documented as great for prototyping, with the warning that it "prevents precompiling and caching this shader which may be an issue on some platforms such as consoles." The tutorial's alternative is a `.glsl` file containing the whole shader, which Godot precompiles and caches. So: runtime compile for hot reload and error reporting, `.glsl` import for shipped content.
- **The compositor callback runs on the rendering thread.** Guard shared state with a `Mutex`; `free_rid` is deferred safely by the engine.
- **Uniform sets must be built with `UniformSetCacheRD.get_cache`**, which invalidates automatically when buffers are freed. Building them by hand each frame leaks or goes stale.
- **Push constants need 16-byte alignment**: the `PackedFloat32Array` length must be a multiple of 4 floats.
- **`RenderSceneBuffersRD` differs per renderer**, hence the cast in the tutorial.
- **`RenderingDevice` needs a renderer that exposes it.** Headless runs must be assumed not to have it: confirm before relying on RD in a headless test, and use the windowed screenshot path in `Main.cs` otherwise.

## Verification

- **Phase 0**: one hand-written lit toon shader on a mesh, screenshot through the Godot binary showing the toon ramp under the scene's directional light. The `V12_SCREENSHOT=<path>` hook in `NovaV2.Host/Main.cs` captures a frame and quits.
- **Phase 1**: generated manifest round-trips through `ShaderAssetRegistry`; `shader://` resolves from all three stores; existing `ShaderAssetRegistryTests` and the engine test suite pass.
- **Phase 2**: needs a windowed run, not headless. Assert the compile error strings are empty and a `Texture2DRD` reaches the material. Use the existing probe harness style: synthetic events, assertions, no human at the window.
- **Phase 3**: the GLSL-to-Godot transpiler is covered by `GlslToGodotTranspilerTests` (renames, framing, sampler hints, and a negative test per rejected construct with line numbers) plus the Paper corpus test, which transpiles all five migrated Paper shaders and asserts the Godot output the old hand-written GDShader produced. Godot itself is the compile oracle when NovaV2 runs.

## Risks

- **Framing mapping per backend**: structured framing is one source, but NovaV2 (render modes) and Rockstar (material fields) map it separately, so a new framing dimension must be added in both mappings.
- **`render_mode` to pipeline mapping** needs a documented table. `skip_vertex_transform` and `world_vertex_coords` change how the MVP is emitted, and getting them wrong is silent.
- **A manifest `glsl` path with no sibling file, or a `RegisterJson` call with no resolved source, fails loudly** (loader warning / `InvalidDataException`) rather than silently falling back. Packing must include the `.glsl` beside its manifest or pak shaders will not load.
- **Phase 2 is GPU-bound**, so it cannot be covered by the headless test runs used everywhere else.

## Checklist

- [ ] `MaterialComponent.ShaderUri` reaches `MaterialDesc` and renders in NovaV2.
- [ ] A lit toon `.gdshader` renders under the scene's directional light.
- [ ] `shader://` resolves from registry, pak, and disk in that order.
- [x] `parameters` and `textures` are generated from the GLSL uniforms, never hand-written (hand-written lists are validated against the derivation).
- [x] Framing (`blend`, `cull`, `depthTest`, `depthWrite`, `lit`) lives in the manifest as structured V12 values, not inferred from the source.
- [ ] Unsupported constructs fail with a file and line, never silently.
- [ ] `ShaderAssetRegistryTests` and `dotnet test V12.Architecture.Tests` pass.
- [ ] No `RDShaderFile` / `RDShaderSource` value is ever assigned to `ShaderMaterial.shader`.
- [x] Canonical GLSL authoring: manifest `glsl` path resolved by `ShaderAssetLoader`/embedded owners, NovaV2 transpiles in `CreateShader`, Rockstar consumes verbatim, Paper's shaders migrated to sibling `.glsl` files, `GlslToGodotTranspilerTests` pass.
