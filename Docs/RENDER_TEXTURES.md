# Render textures

A **render texture** is a named texture you own: an arbitrary-size pixel array
at a chosen resolution and pixel format that code can write colour values into
directly, and that cameras can render into. It's the building block for
anything that needs its own off-screen image — security cameras, mirrors,
minimaps, dynamic textures, picture-in-picture — including having several
cameras alive at once, each rendering into its own texture.

Render textures live in the engine (`V12-Engine/Core/Rendering/`):

- `RenderTexture` — the texture itself: CPU pixel store, dirty-region
  tracking, GPU upload.
- `RenderTextureRegistry` — `GameRoot.RenderTextures`, resolves by name/id.
- `RenderTextureComponent` — the authoring component (see
  [`COMPONENT_REFERENCE.md`](COMPONENT_REFERENCE.md)).

## Creating one (code)

```csharp
var minimap = new RenderTexture("minimap", 256, 256); // Rgba8Srgb by default
root.RenderTextures.Register(minimap);
```

| Parameter | Default | Notes |
|---|---|---|
| `name` | required | Registry key; referenced by views/materials |
| `width`, `height` | required | Target size in pixels |
| `format` | `Rgba8Srgb` | `R8Unorm` (1bpp), `Rgba8*` (4bpp), `Rgba16Float` (8bpp), `Rgba32Float` (16bpp). `Depth24Stencil8` exists for targets but is not CPU-writable |
| `colorSpace` | `Srgb` | |
| `useAsCameraTarget` | `false` | Views may render into it (below) |

## Writing pixels

`Pixels` is the raw row-major byte array (`RowPitch = Width * BytesPerPixel`).
Write it directly and call `MarkDirty()` (or a region), or use the helpers —
all of them clip to bounds and accumulate the dirty region:

```csharp
minimap.Clear(16, 16, 20, 255);
minimap.SetPixel(128, 128, 255, 255, 255, 255);
minimap.FillRect(0, 0, 256, 8, 255, 0, 0, 255);
minimap.SetPixels(x, y, w, h, tightlyPackedRows);
minimap.MarkDirty(new TextureRegion(10, 10, 32, 32)); // after raw Pixels writes
```

`Clear`/`SetPixel`/`FillRect` take byte colours and need an 8-bit format;
float formats use `SetPixels` with raw bytes. `Resize(w, h)` keeps the
overlapping top-left region; `Reconfigure(format, colorSpace, cameraTarget)`
recreates the GPU resources lazily.

## Dirty uploads

The frame producer calls `RenderTextureRegistry.UploadAllDirty` once per frame
before building items. Only the dirty region is uploaded when the backend
implements the optional `IPartialTextureUpload` interface; otherwise the
whole texture uploads. Creating the GPU texture uploads the current pixels
once.

| Backend | Partial upload |
|---|---|
| NovaV2 (Godot) | Yes — shadow-image blit + same-RID re-upload (Godot's C# bindings have no region-update call, so the GPU transfer is full-size; the texture object and materials are untouched) |
| Rockstar (Raylib) | Yes — `UpdateTextureRec` |
| NullRenderer | Records calls (tests) |
| Others | Full-upload fallback |

## Cameras: rendering into a texture

Set `UseAsCameraTarget` (or pass it to the constructor), then point a view at
it by name:

```xml
<Element name="SecurityCamView">
  <Component type="RenderViewComponent" CameraId="123" RenderTextureName="securitycam" />
</Element>
```

The view renders into the texture's own render target at the texture's fixed
size — no UI surface rect is needed or used for sizing. The producer owns
these external targets: they are never destroyed by the view-retire sweep;
they live and die with the registry entry.

CPU writes and camera rendering can coexist on one texture, with per-frame
semantics: dirty CPU regions upload *before* views render, so an actively
rendering camera overwrites CPU pixels in the regions it draws that frame.
CPU writes into a camera-target texture need a partial-capable backend;
without one they are dropped with a one-time warning (CPU-only textures
always work via full upload).

## Sampling in materials

Any texture path slot (albedo, normal, emission, sprites) accepts
`v12://RenderTextures/<name>`:

```xml
<Component type="MaterialComponent" TextureUrl="v12://RenderTextures/minimap" />
```

The producer resolves it to the render texture's sample handle (the camera
target's texture when a camera target, otherwise the uploaded CPU texture),
so content updates flow to bound materials without rebinding.

## Authoring in scenes

`RenderTextureComponent` registers a texture for its element's lifetime
(unregisters on detach):

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `TextureName` | string | element name | Registry name |
| `Width`, `Height` | int | `512` | |
| `Format` | enum | `Rgba8Srgb` | |
| `ColorSpace` | enum | `Srgb` | |
| `UseAsCameraTarget` | bool | `False` | Views may render into it |

## Lifecycle

- Registration is by name (case-insensitive) and id. Registering a second
  texture under an existing name replaces the first.
- Unregistered textures have their GPU resources destroyed on the producer's
  next sweep.
- Device loss/epoch changes drop handles transparently; the next use
  recreates them (re-uploading current CPU pixels for CPU textures).
