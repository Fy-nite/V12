# Component reference

> Last updated: 2026-12-13
>
> WorldML is the authoring surface while there is no GUI editor. This page lists
> the components a scene can attach, their WorldML type names, the properties
> `WorldMLParser` can set, and the defaults and units that matter. It is taken
> from the `[ComponentEntry]` classes in `V12-Engine/Components`, `V12.Basic`,
> `V12.Audio`, `V12.Physics` and `V12.Rendering`; when this page and the source
> disagree, the source is right.

## Contents

- [How to write a component](#how-to-write-a-component)
- [Values](#values)
- [Finding a component](#finding-a-component)
- [Pose](#pose)
- [Rendering](#rendering)
- [Lighting and environment](#lighting-and-environment)
- [Physics](#physics)
- [Input](#input)
- [Player](#player)
- [Tools](#tools)
- [Variables](#variables)
- [Launcher](#launcher)
- [Snapping](#snapping)
- [Gameplay](#gameplay)
- [Audio](#audio)
- [XR](#xr)
- [UI](#ui)
- [Common recipes](#common-recipes)

## How to write a component

Three equivalent forms:

```xml
<!-- 1. Canonical: type attribute -->
<Component type="MeshComponent" Shape="Box" Width="1" />

<!-- 2. Terse: the tag is the type -->
<MeshComponent Shape="Box" Width="1" />

<!-- 3. Legacy: Type child plus value children -->
<Component>
  <Type>MeshComponent</Type>
  <Shape>Box</Shape>
  <Width>1</Width>
</Component>
```

Rules that matter:

- `type`/`typename` wins, then a `<Type>` child, then the tag name.
- A tag is treated as a component only when it is `Component` or **ends in**
  `Component`. Types whose class name does not end in `Component` must use
  `type=`. Today that is `ModelInstance` and `StaticMesh`:

  ```xml
  <Component type="ModelInstance" AssetPath="v12://samples/Desk.glb" />
  ```

  `type="MeshRenderer"` still resolves to `MeshRendererComponent` through a
  component alias, so older worlds keep loading.

- The type name is the class name, short or fully qualified, case-insensitive.
  `V12.Components.CameraComponent` and `CameraComponent` are the same.
- Attributes are assigned to writable public properties first, then public
  scalar fields. Unknown names are ignored.
- `name="..."` sets the component's name, not the element's. Component names are
  how `MeshRendererComponent` and deferred component references find their target.
- A component type that is not loaded is skipped with a warning naming the
  parent element. Load gameplay assemblies before parsing.

## Values

| Target | Rule |
|---|---|
| `bool` | `True` / `False` |
| enum | case-insensitive name, for example `Type="Directional"` |
| `float`, `int` | invariant culture; `4.2`, `-0.5` |
| `string` | copied as-is |
| `Vector3` | `<Prop><Value X="1" Y="2" Z="3" /></Prop>`, not `Prop="1,2,3"` |
| `Quaternion` | `<Prop><Value X="0" Y="0" Z="0" W="1" /></Prop>` |
| `Color` (typed property) | channels `R G B A`; a value in `0..1` **containing a dot** is scaled by 255, so `R="1"` is 1/255 and `R="1.0"` is 255/255 |
| float colour channels | `ColorR`, `R`, `SkyR` and siblings are plain `0..1` floats; `R="1"` is full red. The dot rule only applies to a `Color`-typed property |
| `List<string>` | the property name with a comma list, for example `Tabs="a,b"` or `<Tabs>a, b</Tabs>` |
| object list | child `<Item ... />` blocks |
| `ElementRef` / `ComponentRef` | selector text or a name; see [`WORLDML.md`](WORLDML.md#47-references-and-hints) |
| component reference | the component's `name=`, resolved after the element is built |

`[BsonIgnore]` properties are runtime-only: they do not round-trip through save
or network sync. Set those from code.

## Finding a component

Every editor-facing component carries a catalogue entry:

```csharp
[ComponentEntry("PHYSICS", "Physics Body", SortOrder = 3, Icon = "atom")]
public class PhysicsBodyComponent : ComponentBase
```

`CATEGORY` and the display name are editor metadata. The WorldML type name is the
class name. Search the source with:

```powershell
Get-ChildItem -Recurse -Filter *.cs |
  Select-String -Pattern '\[ComponentEntry\('
```

Where the classes live:

| Path | Contents |
|---|---|
| `V12-Engine/Components` | Render, light, environment, collider, camera, audio, gameplay and XR components |
| `V12-Engine/Components/UI` | UI components |
| `V12-Engine/Components/Renderables` | `MeshRendererComponent`, `ModelInstance`, `StaticMesh`, `ModelImporter` |
| `V12.Basic/Components` | `PhysicsBodyComponent`, `RigidBodyComponent`, health, legacy players |
| `V12.Basic/Player` | `PlayerRigComponent`, `PlayerViewRigComponent`, `SeatComponent`, body steps and input sources |
| `V12.Vehicle` | `VehicleComponent`, `WheelComponent`, `SurfaceZoneComponent`, presets and builders |
| `V12.Basic/Grabbing` | `GrabberComponent`, `GrabSphereComponent`, `GrabbableComponent` |
| `V12.Basic/Snapping` | `SnapSurfaceComponent`, `SnapPointComponent`, `SnapService` |
| `V12.Basic/Tools` | `ToolComponent`, `ToolbeltComponent`, `LaserComponent`, `GizmoComponent`, tool metadata, `WorldEditorTool` and the factory |
| `V12.Basic/Variables` | `DynamicVariableComponent`, `DynamicVariableSpaceComponent`, `DynamicValue` |
| `V12.Basic/Launcher` | `MediaItemComponent`, `MediaCatalog`, `CodexComponent`, `SocketableComponent`, `SocketComponent`, `ComputerComponent`, `TerminalComponent`, `LauncherStateComponent`, `LauncherPersistence` |
| `V12.Basic/Commands` | `IWorldCommand`, `CommandHistory`, transform/spawn/delete/reparent/property/material/socket/duplicate commands, `EditorCommandNetwork` |

## Pose

An element owns its pose. Use `<LocalTransform>`; there is no transform component
to add.

```xml
<Element name="Crate">
  <LocalTransform>
    <Position>4,0.5,0</Position>
    <Rotation>0,45,0</Rotation>
    <Scale>1,1,1</Scale>
  </LocalTransform>
</Element>
```

- Position defaults to `(0,0,0)`, scale to `(1,1,1)`.
- Rotation is XYZ Euler in **degrees**: pitch, yaw, roll. `0,45,0` is a 45°
  yaw.
- Legacy `<Component type="TransformComponent" X="0" Y="1" RotationY="45" />` is
  read as pose data and is **never attached**. It wins over a `<LocalTransform>`
  block on the same element. New scenes should use `<LocalTransform>`.
- Scale on the element is `(1,1,1)` in the legacy dialect.

### `ScaleComponent`

Non-uniform scale applied to the element's visual representation. It is not the
element pose; the renderer reads it, and physics bodies use their collider size,
not this component.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `ScaleX` | float | `1` | |
| `ScaleY` | float | `1` | |
| `ScaleZ` | float | `1` | |

## Rendering

### `MeshComponent`

Primitive shape for the element.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Shape` | enum | `Box` | `Box`, `Sphere`, `Capsule`, `Cylinder`, `Plane`, `Custom` |
| `Width` | float | `1` | X size. Diameter for `Sphere` and `Capsule` |
| `Height` | float | `1` | Y size. Total height for `Capsule` |
| `Depth` | float | `1` | Z size |

The component's `Name` defaults to `"Mesh"`. A `MeshRendererComponent` links to
it by name or falls back to the first mesh renderable on the element.

Custom meshes use `Shape="Custom"` with `<vert>` / `<tri>` children; see
[`WORLDML.md`](WORLDML.md#5-special-payloads).

### `MeshRendererComponent`

Draws the mesh produced by a `MeshComponent` or `StaticMesh` on the same
element. `type="MeshRenderer"` is accepted as an alias. When this component is
present it is the element's single draw entry; a bare mesh component on the same
element is ignored.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `MeshTargetName` | string | `null` | `name` of the mesh component to draw. If omitted, the first mesh renderable is used |

### `MaterialComponent`

Surface colour and PBR parameters. All colour channels are `0..1`.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `R`, `G`, `B`, `A` | float | `1`, `1`, `1`, `1` | Albedo. Full red is `R="1"` |
| `Metallic` | float | `0` | |
| `Roughness` | float | `0.5` | |
| `EmissionR`, `EmissionG`, `EmissionB` | float | `0` | |
| `EmissionEnergy` | float | `1` | |
| `NormalScale` | float | `1` | |
| `AlphaCutoff` | float | `0.5` | |
| `DoubleSided` | bool | `False` | |
| `Unlit` | bool | `False` | Flat albedo, no lighting |
| `NoDepthTest` | bool | `False` | Always draw on top |
| `Triplanar` | bool | `False` | Project textures in object space |
| `TriplanarWorld` | bool | `False` | Project in world space |
| `TriplanarSharpness` | float | `1` | |
| `UvSet` | int | `0` | `0` or `1` |
| `Uv1OffsetX`, `Uv1OffsetY` | float | `0` | |
| `Uv1ScaleX`, `Uv1ScaleY` | float | `1` | |
| `AlbedoTexture` | string | `null` | `v12://...`, `res://...` or a relative path |
| `NormalTexture` | string | `null` | |
| `MetallicTexture` | string | `null` | |
| `RoughnessTexture` | string | `null` | |
| `EmissionTexture` | string | `null` | |
| `OcclusionTexture` | string | `null` | |
| `TextureUrl` | string | `null` | Legacy alias for the primary texture |
| `ShaderUri` | string | `null` | `shader://` URI of a registered shader |
| `MaterialName` | string | `null` | Cosmetic label from a model file |

### `ModelInstance`

Provenance metadata for an imported model tree. The importer
(`ModelImporter.Import`) creates the elements; this component only records where
they came from and can be deleted without affecting them. The type does not end
in `Component`, so write `type=`.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `AssetPath` | string | `null` | `v12://`, `res://` or a file path; `.glb`, `.gltf`, `.obj`, `.fbx`, `.dae`, `.ply`, `.stl`, `.3ds`, `.x`, `.off`, `.abc`, `.lwo`, `.ctm` |
| `ModelName` | string | `null` | Name the tree was imported under |
| `TriplanarFallback` | bool | `True` | Recorded import option |
| `SampleRate` | float | `30` | Recorded animation sample rate |

Changing `AssetPath` does not rebuild anything. Reimport by calling
`ModelImporter.Import` again after removing the previous root.

### `StaticMesh`

One imported mesh part. Geometry is runtime data; `SourcePath` and `PartIndex`
are the durable form and are re-fetched from the model when a world loads. The
type does not end in `Component`, so write `type=`.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `SourcePath` | string | `null` | Model the part came from |
| `PartIndex` | int | `-1` | Index into the model's flat part list |
| `MeshPoints` | double[] | empty | Runtime flat `[x0,y0,z0,...]`; not saved |
| `MeshUvs` | double[] | `null` | Runtime; not saved |
| `MeshNormals` | double[] | `null` | Runtime; not saved |
| `MeshTangents` | double[] | `null` | Runtime; not saved |
| `Indices` | uint[] | empty | Runtime triangle indices; not saved |
| `Material` | Material | new | Legacy; imported parts use `MaterialComponent` |

### `CameraComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Projection` | enum | `Perspective` | `Perspective`, `Orthographic` |
| `Fov` | float | `75` | Vertical field of view, degrees; clamped `1..179` |
| `NearClip` | float | `0.05` | |
| `FarClip` | float | `1000` | Keep `FarClip / NearClip` below roughly 8.4 million (2^23). Godot's float32 projection folds the far plane to a zero normal above that, and the light culler logs `create_frustum_points` errors every frame. |
| `OrthoSize` | float | `5` | Orthographic half-height |
| `IsCurrent` | bool | `False` | The active view uses this camera |
| `RotX`, `RotY`, `RotZ` | float | `0` | Legacy initial rotation, degrees |

A camera whose element is still at `(0,0,0)` with identity rotation is moved to
`(0,1.7,0)` on attach, so an author who forgets a pose still gets a sensible eye
height.

### `RenderFilterComponent`

Per-element render routing.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `LayerMask` | uint | `RenderLayers.Default` | Views whose mask matches draw the element |
| `ViewId` | long | `0` | `0` renders in every matching view |
| `ExcludedViewIds` | list of long | empty | Views this element is hidden from; it still renders in every other matching view |

`ExcludedViewIds` is the complement of `ViewId`: use it to hide one object
from one camera (for example a player's own head from their first-person
view) while a mirror or picture-in-picture view still shows it. The producer
emits one draw item per remaining view with that view's id, so renderers need
no new code. It applies to mesh and sprite draw items, the items that already
honor `DrawItem.ViewId`; lights and particles are not view-routed. View ids are
`RenderViewComponent` element ids and are remapped on world copy like `ViewId`.
Picking (`SceneQuery`) is not view-routed, so an excluded element can still be
hit-tested; the exclusion only affects drawing.

### `LocalViewOverrideComponent`

Hides chosen elements for this peer's view only. The elements stay visible on
other peers: only the local `Element.Active` state changes, and `Active` is not
replicated. Attach it to a player body to hide the head for a first-person
camera, or to a skinned model part element to drop just that part.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Enabled` | bool | `True` | Turn the override off without removing the component |
| `Targets` | string | empty | Element names or paths hidden for this peer always; separate with `;` or `,` |
| `XrTargets` | string | empty | Extra names or paths hidden only while an XR tracking service is registered |
| `OnlyForLocalOwner` | bool | `True` | Apply only on the peer that simulates the owner element or an ancestor. `False` applies on every peer locally |

Targets may be a plain name (`Head`, searched under the owner), an exact path
(`XRRig/Head`), a parent path (`../Avatar_1005/Head`), or a world-root path
(`/Avatar_1005/Head`). Ownership is assigned to the body root, so attaching the
component directly to a child part still resolves the avatar that owns it.
For skinned characters, the head must be its own element/part; the component
hides elements, not vertices inside one mesh.

```xml
<Component type="LocalViewOverrideComponent"
           Targets="Head"
           XrTargets="LeftHand;RightHand"
           OnlyForLocalOwner="True" />
```

### `RenderViewComponent`

One camera view rendered into a viewport surface.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `ViewportId` | long | `0` | Element id of the `ViewportComponent`; `0` uses this element |
| `WorldId` | Guid | empty | Empty renders the selected world |
| `CameraId` | long | `0` | `0` uses the first current camera |
| `LayerMask` | uint | `RenderLayers.Default` | |
| `Clear` | enum | `Sky` | `Sky`, `Color`, `DepthOnly`, `None` |
| `ClearColor` | string | `"#1a1a20"` | `#rrggbb` or `#aarrggbb` |
| `Priority` | int | `0` | Higher draws later |
| `IsActive` | bool | `True` | |
| `Width`, `Height` | int | `0` | `0` uses the UI surface rect (or the render texture's size) |
| `RenderTextureName` | string | `""` | Registered camera-target render texture this view renders into, overriding the surface target. See [`RENDER_TEXTURES.md`](RENDER_TEXTURES.md) |

### `RenderTextureComponent`

Registers a user-owned render texture under a name for the element's lifetime:
CPU-writable pixels, optionally a camera target. Sampled in materials as
`v12://RenderTextures/<name>`. See [`RENDER_TEXTURES.md`](RENDER_TEXTURES.md).

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `TextureName` | string | `""` | Registry name; empty uses the element's name |
| `Width`, `Height` | int | `512` | Texture size in pixels |
| `Format` | enum | `Rgba8Srgb` | `R8Unorm`, `Rgba8Unorm`, `Rgba8Srgb`, `Rgba16Float`, `Rgba32Float` |
| `ColorSpace` | enum | `Srgb` | `Linear`, `Srgb` |
| `UseAsCameraTarget` | bool | `False` | Views may render cameras into it |

## Lighting and environment

### `GenericLightComponent`

Directional light by default. The `Type` field also accepts `Point`, `Spot` and
`AreaLight`, but the dedicated `PointLightComponent` and `SpotLightComponent`
have fewer irrelevant fields.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Type` | enum | `Directional` | `Point`, `Directional`, `Spot`, `AreaLight` |
| `ColorR`, `ColorG`, `ColorB` | float | `1` | `0..1` |
| `Energy` | float | `1` | Brightness |
| `ShadowEnabled` | bool | `True` | |
| `Range` | float | `100` | World units; mostly for point/spot |
| `Angle` | float | `45` | Spot half-angle, degrees; clamped `0..90` |
| `SpotSoftness` | float | `0.5` | `0` hard edge, `1` very soft |

`Color` and `Intensity` are derived aliases. `Color` is marked `[BsonIgnore]`;
use `ColorR/G/B` and `Energy` in WorldML.

### `PointLightComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `ColorR`, `ColorG`, `ColorB` | float | `1` | |
| `Range` | float | `10` | World units |
| `Energy` | float | `1` | |

### `SpotLightComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `ColorR`, `ColorG`, `ColorB` | float | `1` | |
| `Range` | float | `15` | World units |
| `Energy` | float | `1` | |
| `Angle` | float | `45` | Half-angle, degrees; clamped `0..90` |
| `SpotSoftness` | float | `0.5` | `0..1` |

### `EnvironmentComponent`

Scene-wide sky and ambient settings. Single instance.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Mode` | enum | `SolidColor` | `SolidColor`, `Skybox` |
| `SkyR`, `SkyG`, `SkyB` | float | `0.5`, `0.6`, `0.8` | `0..1` |
| `AmbientR`, `AmbientG`, `AmbientB` | float | `0.2`, `0.2`, `0.25` | `0..1` |
| `AmbientEnergy` | float | `1` | |
| `SkyboxPath` | string | `""` | Panorama or cube map |
| `SkyEnergy` | float | `1` | Sky brightness |
| `SkyboxRotation` | float | `0` | Yaw of the panorama, degrees |
| `ShadowsEnabled` | bool | `True` | Master switch |
| `ShadowDistance` | float | `100` | World units |
| `ShadowBias` | float | `2` | Raise when a large floor shadows itself |
| `ShadowNormalBias` | float | `1` | |
| `ShadowOpacity` | float | `1` | `1` fully dark, `0` invisible |
| `FogMode` | enum | `None` | `None`, `Linear`, `Exponential`, `ExponentialSquared` |
| `FogR`, `FogG`, `FogB` | float | `0.8` | `0..1`, used by depth and volumetric fog |
| `FogStart`, `FogEnd` | float | `0`, `100` | Linear fog distances |
| `FogDensity` | float | `0.01` | Depth-fog density/falloff |
| `FogSkyAffect` | float | `0` | `0..1` |
| `VolumetricFogEnabled` | bool | `False` | Godot/R3D screen-space volumetric fog |
| `VolumetricFogDensity` | float | `0.01` | Scattering density |
| `VolumetricFogAnisotropy` | float | `0.5` | `-1..1`, forward/backward scattering |
| `VolumetricFogLength` | float | `64` | Maximum raymarch distance |
| `VolumetricFogSkyAffect` | float | `0` | `0..1` |

### `FogComponent`

Local volumetric fog volume.

> Global depth/volumetric fog is authored on `EnvironmentComponent`. Hosts
> currently capture that global environment; per-volume `FogComponent` data is
> not part of the renderer frame contract yet.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `ColorR`, `ColorG`, `ColorB` | float | `0.8` | `0..1` |
| `Density` | float | `0.1` | `0` invisible, `1` opaque |
| `FogHeight` | float | `10` | World units above the element origin |
| `HeightFalloff` | float | `1` | Higher is a sharper edge |

## Physics

### `ColliderComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Shape` | enum | `Box` | `Box`, `Sphere`, `Capsule`, `Cylinder`, `Plane`, `Custom` |
| `Width` | float | `1` | Diameter for `Sphere` / `Capsule` |
| `Height` | float | `1` | Total height for `Capsule` |
| `Depth` | float | `1` | |
| `IsTrigger` | bool | `False` | Overlap only; no collision response |

If an element with a `PhysicsBodyComponent` has no collider, the physics system
creates a `Box` of `1 x 2 x 1`. Author the collider you mean.

`Custom` is the mesh collider: collision comes from the triangles of the
mesh on the same element (`StaticMesh` model part, custom `MeshComponent`,
or any other mesh renderable), baked at the element's world scale, with the
body posed from the element's world transform. Width/Height/Depth are then
only the fallback size (and the box-inertia size) — `AddMeshCollider` /
`ColliderComponent.ForMesh` set them from the mesh bounds. In WorldML this
is `<Component type="ColliderComponent" Shape="Custom" ... />` on the part
element; `ModelImporter`'s `AddMeshColliders` import option authors it for
every static part.

### `MeshColliderComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `IsTrigger` | bool | `False` | Overlap only; no collision response |
| `IncludeDescendants` | bool | `True` | Also search children for a mesh when this element has none |

Grabbing variant of the mesh collider above: it uses the first mesh with
triangles it finds on its element (components in order), then depth-first
in descendants when `IncludeDescendants` is set — attach it to an imported
model's root and it collides with the first part mesh, with the relative
transform baked in. Takes precedence over `ColliderComponent` shape on the
same element; falls back to that shape when no mesh is found. Only the
first mesh is used — one per part for multi-part collision.

### `PhysicsBodyComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `BodyType` | enum | `Dynamic` | `Static`, `Kinematic`, `Dynamic`, `Character` |
| `GravityScale` | float | `1` | Used when no `RigidBodyComponent` is present |
| `GroundProbeDistance` | float | `0` | Ground probe length, world units. Dynamic bodies do not probe unless set |
| `LockRotation` | bool | `False` | Keep upright, ignore angular motion |
| `ContinuousKinematicMotion` | bool | `False` | Velocity-driven kinematic mover for platforms and planets |
| `SyncLocomotionVelocity` | bool | `True` | Legacy `LocomotionComponent` writes XZ velocity here |

For a dynamic player capsule, `GroundProbeDistance` around half the capsule
height plus `0.1` is the usual value. Without it `IsOnFloor` stays false and the
rig cannot jump.

### `RigidBodyComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Mass` | float | `1` | |
| `GravityScale` | float | `1` | |
| `LinearDamping` | float | `0` | |
| `AngularDamping` | float | `0` | |
| `IsKinematic` | bool | `False` | Legacy alias; prefer `PhysicsBodyComponent.BodyType` |
| `CanSleep` | bool | `True` | Set `False` for a player so the body does not sleep |

### `VelocityComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `VelX`, `VelY`, `VelZ` | float | `0` | Linear velocity, world units per second |
| `AngX`, `AngY`, `AngZ` | float | `0` | Angular velocity, degrees per second |

### `FloatingOriginComponent`

Keeps a large world's float bubble centred on an anchor.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Anchor` | element | owner | Runtime; set in code |
| `Threshold` | float | `2000` | Local distance that triggers a re-centre |
| `Enabled` | bool | `True` | |

## Input

### `PenInputComponent`

Pen-tablet pressure, tilt and eraser state with a tunable pressure response.
Reads the host pointer snapshot; the component does not capture input itself.
A mouse or touch reports pressure 1, so the same gameplay path works without a
tablet.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `UsePenPressure` | bool | `True` | Off reports pressure 1 for every pointer |
| `PressureMin` | float | `0` | Raw pressure that maps to 0 |
| `PressureMax` | float | `1` | Raw pressure that maps to 1 |
| `PressureExponent` | float | `1` | Gamma after the min/max remap; below 1 is softer |
| `DeadZone` | float | `0.01` | Raw pressure below this reads as 0 |
| `Smoothing` | float | `0.25` | 0 is instant, 1 is very smooth; frame-rate independent |

Read-only at runtime: `Pressure`, `RawPressure`, `Tilt`, `Pointer`,
`PointerNormalized`, `IsPen`, `IsTouch`, `IsInverted`, `TipDown`, `BarrelDown`.
NovaV2 maps Godot's `InputEventMouseMotion.Pressure`, `Tilt` and `PenInverted`.
If a tablet reports a constant pressure of 1, check the vendor driver's
Windows Ink / pen mode; mouse mode does not carry pressure.

## Player

The complete, annotated recipe is in
[`PLAYER_RIG.md#quick-start-a-working-player`](PLAYER_RIG.md#quick-start-a-working-player).

### `PlayerRigComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `PhysicsBody` | bool | `False` | Use the owner's `PhysicsBodyComponent` |
| `Walk` | bool | `False` | Create `WalkMotionMode` |
| `XrInput` | bool | `False` | XR controller source |
| `DesktopInput` | bool | `False` | Keyboard and mouse source |
| `AutoInput` | bool | `False` | XR when tracking is live, desktop otherwise |
| `NullInput` | bool | `False` | No input |
| `MoveSpeed` | float | `3.2` | World units per second |
| `LookSpeed` | float | `1.6` | Radians per second for stick and arrow keys; not the mouse |
| `MouseSensitivity` | float | `0.0024` | Radians per pixel of mouse travel |
| `LookDeadzone` | float | `0.22` | XR stick rest noise |
| `PitchLimit` | float | `1.15` | Radians |
| `JumpSpeed` | float | `5` | Upward speed |
| `FallResetHeight` | float | `-8` | Return to spawn below this Y |

Only one source is created. The order is `XrInput`, `DesktopInput`, `AutoInput`,
`NullInput`. The source copies `MouseSensitivity` at attach.

### `PlayerViewRigComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `BodyElementName` | string | `"PlayerBody"` | Element that owns the rig |
| `DesktopCameraName` | string | `"DesktopCamera"` | Child with a `CameraComponent` |
| `EyeHeight` | float | `1.6` | Camera height above the floor |
| `FloorOffset` | float | `0.9` | Half the capsule height |
| `EnableDesktop` | bool | `True` | |
| `HideHandsOnDesktop` | bool | `True` | |
| `CaptureToggle` | bool | `True` | Right mouse captures the pointer |

### `SeatComponent`

Anchors a `PlayerRigComponent` to a carrier. Put it on a child of the carrier.
See [`VEHICLE.md`](VEHICLE.md) for the vehicle driver seat and
[`PLAYER_RIG.md`](PLAYER_RIG.md#seats-and-carriers) for the seated flow.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `RiderHeight` | float | `0.9` | Body-centre height above the seat origin |
| `RiderForward` | float | `0` | Forward offset of the rider |
| `RiderLateral` | float | `0` | Lateral offset of the rider |
| `ExitSideOffset` | float | `1.8` | How far right the player steps out |
| `ExitBackOffset` | float | `-0.35` | How far behind the seat the exit lands |
| `ViewYawLimit` | float | `2.2` | Head-turn limit in radians |

Runtime: `TryEnter(rig)`, `Exit()`, `Occupant`, `IsOccupied`, `Entered`,
`Exited`. Occupying a seat suspends the rig's physics body until `Exit`.

### `SpawnPointComponent`

Marker. The element's `<LocalTransform>` is the spawn pose. No fields.

### `GrabberComponent`

Desktop and XR grabber. Attach to the player element; props need
`GrabbableComponent` and a dynamic body.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Reach` | float | `4.5` | Desktop ray length |
| `XrReach` | float | `3` | XR ray length |
| `HoldDistance` | float | `2.2` | Desktop hold distance |
| `FollowSharpness` | float | `18` | |
| `MaxFollowSpeed` | float | `18` | |
| `MassSpeedFalloff` | float | `0.35` | |
| `RotationSharpness` | float | `14` | |
| `MaxAngularSpeed` | float | `14` | Radians per second |
| `ThrowMultiplier` | float | `1.15` | |
| `MaxThrowSpeed` | float | `18` | |
| `BreakDistance` | float | `3.5` | |
| `BreakDelay` | float | `0.6` | Seconds |
| `RequireGrabbable` | bool | `True` | |
| `UseGrip` | bool | `True` | |
| `TriggerThreshold` | float | `0.55` | |
| `ReleaseThreshold` | float | `0.3` | |
| `EnableDesktop` | bool | `True` | |
| `EnableXr` | bool | `True` | |

When a matching `LaserComponent` is present (on the player or the hand), the
grabber uses `LaserComponent.Hit` and does not cast its own ray. It falls back
to its own cast only when no laser applies. Put the `LaserComponent` before the
`GrabberComponent` in the component list so the hit is current for the frame.

### `GrabbableComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `CanGrab` | bool | `True` | |
| `ThrowMultiplier` | float | `1` | Per-object throw scale |
| `RotateWithHand` | bool | `True` | |
| `LockRotation` | bool | `False` | Keep upright while held |
| `HoldDistance` | float | `0` | `0` uses the grabber's value |

`IsHeld` is read-only runtime state; sockets skip an item while a grabber holds
it.

### `GrabSphereComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Radius` | float | `0.5` | Scan radius, world units |
| `MaxTargets` | int | `0` | `0` is unlimited |
| `RequireGrabbable` | bool | `True` | |
| `Mode` | enum | `Auto` | `Auto`, `Parent`, `Spring` |
| `FollowSharpness` | float | `18` | Spring stiffness |
| `MaxFollowSpeed` | float | `12` | |
| `BreakDistance` | float | `1.5` | Release a spring item beyond this |
| `ThrowMultiplier` | float | `1` | |
| `MaxThrowSpeed` | float | `12` | |
| `HoldOffset` | Vector3 | zero | Local offset of the shared `GrabSlot` |

Read-only: `HeldCount`, `Slot`. Methods: `TryGrab(element)`, `ReleaseAll()`.
Events: `Grabbed`, `Released`. `Parent` holds non-physics items; `Spring` drives
a dynamic body at the world root; `Auto` chooses. A dynamic body is never
parented.

### Legacy movers

`LocomotionComponent` shares `ExclusiveGroup = "PlayerMotion"` with
`PlayerRigComponent`, so a scene that stacks them fails at load.
`PlayerMotorComponent` has been removed; the rig plus the view rig replaces it.

`PlayerComponent`, `DesktopPlayerComponent` and `VRPlayerComponent` are older
unified controllers. They still exist for the samples that use them, but new
scenes should author the player tree instead, and they are staged for removal
once the pickup and button aim ray moves onto the rig.

| Type | Key fields | Notes |
|---|---|---|
| `LocomotionComponent` | `Velocity`, `IsGrounded`, `MoveSpeed=2`, `JumpStrength=3`, `Gravity=9.8`, `CanJump=True`, `Acceleration=0`, `UseExternalVelocity=False` | Legacy velocity state |
| `PlayerComponent` | `IsLocalControlled=True`, `PreferredInputMethod=Auto`, `MoveSpeed=4`, `SprintMultiplier=1.9`, `JumpStrength=6`, `LookSensitivity=1.2`, `CanJump=True`, `IsFlying=False`, `FlySpeed=8` | Older unified controller; staged for removal |
| `DesktopPlayerComponent` | `IsLocalControlled=True`, `MoveSpeed=4`, `SprintMultiplier=1.9`, `JumpStrength=6`, `LookSensitivity=1.2`, `CanJump=True` | Desktop-only settings |
| `VRPlayerComponent` | `IsLocalControlled=True`, `MoveSpeed=4`, `SprintMultiplier=1.9`, `JumpStrength=6`, `LookSensitivity=1.2`, `CanJump=True`, `EnableHandTracking=True`, `VRMoveSpeed=3`, `VRSmoothLocomotion=True` | VR-only settings |

## Vehicles

Full guide: [`VEHICLE.md`](VEHICLE.md). A vehicle is a dynamic root chassis with
`VehicleComponent`; wheels are child elements with `WheelComponent`; the driver
seat is a child with `SeatComponent`.

### `VehicleComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `TirePreset` | string | `"street"` | Inherited by wheels with an empty tire preset |
| `SurfacePreset` | string | `"asphalt"` | Fallback when no surface zone is hit |
| `TransmissionPreset` | string | `"street5"` | `street5`, `race6`, `buggy4`, `electric`, `kart` |
| `MaxSteerAngle` | float | `34` | Degrees at a stop |
| `HighSpeedSteerAngle` | float | `12` | Degrees at speed |
| `SteerSpeedReference` | float | `30` | Speed that reaches the reduced angle, m/s |
| `SteerRate` | float | `240` | Degrees per second |
| `Downforce` | float | `0` | Force coefficient at speed squared |
| `Drag` | float | `0.30` | Drag coefficient |
| `AntiRollStiffness` | float | `0` | N per metre of left/right compression difference |
| `RequiresDriver` | bool | `True` | Empty cars ignore throttle |
| `BrakeWhenEmpty` | bool | `True` | Empty cars hold the brake |
| `DriverSeatName` | string | `"DriverSeat"` | Child element with `SeatComponent` |
| `DesktopInput` | bool | `True` | Keyboard and pad intent |
| `NullInput` | bool | `False` | No intent |
| `LodFocusRadius` | float | `0` | Voxel planet detail radius around the car, metres; `0` uses the planet default |

The owner needs a dynamic `PhysicsBodyComponent`, a `ColliderComponent` and a
`RigidBodyComponent` (mass). Builders place the chassis at the world root; the
physics layer also supports a nested chassis (see `PhysicsBodyComponent`).

`VehicleComponent` is `SimulationScope.Simulator`. It auto-adds
`VehicleAuthorityComponent` (`Everywhere`) and `VehicleVisualComponent`
(`Replica`) if they are missing. The authority companion claims the chassis
when the local player occupies the driver seat and releases it on exit; the
visual companion applies synced wheel pose on peers that follow the car. A car
needs a stable `uid` to be delegatable; `VehicleBuilder` assigns one.

### `VehicleSeatController`

Player-side seat entry and exit. Put it on the player element that carries the
`PlayerRigComponent` (or on the rig element).

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Reach` | float | `4.6` | Metres to the nearest seat |
| `SeatKey` | enum | `F` | Keyboard toggle |
| `ActionName` | string | `""` | Logical action bound next to the key (for example `"interact"`); empty disables it |
| `RequireAim` | bool | `False` | Only enter a seat on the carrier under the player's aim |
| `AimRange` | float | `20` | Aim ray length, metres, when `RequireAim` is on |
| `SeatButton` | enum | `Y` | Gamepad toggle |
| `UseGamepad` | bool | `True` | Bind `SeatButton` |
| `RequireVehicle` | bool | `False` | Only seats on a chassis with `VehicleComponent` |
| `AutoExitOnDetach` | bool | `True` | Leave the seat when the component detaches |

`Current`, `CurrentVehicle`, `IsSeated`, `SeatEntered` and `SeatExited` feed a HUD
or a game rule. `TryEnter`, `TryEnterNearest`, `ExitCurrent` and
`TryGetNearestSeat` work from code with no input. Leaving never requires aim, so
the player can climb out while the crosshair is inside the chassis.

### `VehicleAuthorityComponent` and `VehicleVisualComponent`

Both are added automatically by `VehicleComponent` when missing and have no
authoring fields.

| Type | Scope | Role |
|---|---|---|
| `VehicleAuthorityComponent` | `Everywhere` | Polls the child `SeatComponent`; claims the chassis when a local player sits and releases it on exit |
| `VehicleVisualComponent` | `Replica` | Applies the synced steering, compression and spin values to the child wheels |

Add them explicitly only if a scene tool stripped runtime components.

### `WheelComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Mount` | Vector3 | `0,0,0` | Hub position in chassis space at full extension; author as `<Mount X="..." Y="..." Z="..." />` |
| `Radius` | float | `0.34` | Wheel radius |
| `Width` | float | `0.25` | Tire width |
| `SuspensionLength` | float | `0.38` | Mount-to-hub distance at full extension |
| `SuspensionTravel` | float | `0.22` | Compression travel |
| `SpringRate` | float | `32000` | N/m |
| `DamperRate` | float | `3600` | N·s/m |
| `Steerable` | bool | `False` | Steers |
| `Axle` | int | `0` | Anti-roll pairs wheels with the same value |
| `DriveShare` | float | `0.5` | Normalized across driven wheels |
| `BrakeShare` | float | `0.5` | Normalized across braking wheels |
| `Handbrake` | bool | `False` | Loses lateral grip when the handbrake is pulled |
| `TirePreset` | string | `""` | Empty inherits the vehicle |
| `SurfacePreset` | string | `""` | Optional per-wheel surface override |
| `GripScale` | float | `1` | Per-corner tuning |

### `SurfaceZoneComponent`

Put it on any ground element that has a physics body.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `SurfacePreset` | string | `"asphalt"` | `asphalt`, `concrete`, `rubber`, `grass`, `dirt`, `gravel`, `sand`, `snow`, `ice`, `slippery`, `metal`, `wood` |

## Tools

Tools are the equipped interaction layer. A `ToolComponent` owns exactly one
`ITool`; a `ToolbeltComponent` owns the ordered list. The `LaserComponent` is
the shared ray and hit source. The contract, input map and a working example are
in [`TOOLS.md`](TOOLS.md).

### `LaserComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Length` | float | `6` | Ray length, world units |
| `Radius` | float | `0.008` | Beam radius |
| `ColorR`, `ColorG`, `ColorB`, `ColorA` | float | `0.35`, `0.8`, `1`, `0.75` | Beam colour |
| `ShowBeam` | bool | `True` | Draw the transient beam |
| `Enabled` | bool | `True` | Ray and beam |
| `OriginElementName` | string | `""` | Optional explicit origin element |
| `UseCameraOnDesktop` | bool | `True` | Desktop aims from the camera |
| `UseHandInXr` | bool | `True` | XR aims from the right hand |

Read-only: `Hit`, `HasHit`, `Origin`, `Direction`, `End`, `Beam`. The beam is a
transient child with a cylinder mesh and an unlit/emissive material. The grabber
consumes `Hit` when the laser is on the player or the matching hand.

### `ToolComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `ToolId` | string | `""` | `ToolFactory` id used when no tool is assigned in code |
| `Enabled` | bool | `True` | Stop ticking without changing the tool |
| `InputEnabled` | bool | `True` | Let another system own the buttons |

Public API: `SetTool(ITool?)`, `ReloadTool()`, `Tool`, `Laser`, `HasTool`,
`ToolChanged`. Input is primary (left mouse / right shoulder / XR trigger),
secondary (right mouse / left shoulder / XR grip) and use (`E` / `Y` / XR
primary). `GrabberComponent` also binds left mouse and the XR trigger, so a
scene should disable one of them until the grabber reads the laser.

### `ToolbeltComponent`

No authored fields; the list is populated from code or by equipping an item.
`Add`, `Remove`, `Clear`, `Equip(int)`, `Next`, `Previous`, `Unequip`,
`EquipFrom(IWorldElement)`, `Equipped`, `EquippedIndex`, `Tools`.

### `ToolDefinitionComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `ToolId` | string | `""` | Factory id |
| `DisplayName` | string | `""` | |
| `Icon` | string | `""` | |
| `DescriptionText` | string | `""` | |
| `Modes` | string | `""` | Comma-separated mode names |
| `CanEdit` | bool | `False` | |
| `CanSpawn` | bool | `False` | |
| `CanInspect` | bool | `False` | |

### `EquippableComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `ToolId` | string | `""` | Used when the definition has no id |
| `AttachPoint` | string | `"RightHand"` | |
| `TwoHanded` | bool | `False` | |
| `CanEquip` | bool | `True` | |

`ToolFactory` is a service registered by `BasicRegistry.RegisterAll`; call
`factory.Register(id, () => new MyTool())` before the world loads, or press
**Reload Tool** on the `ToolComponent` afterwards. The built-in `world-editor`
id is registered by default.

### `WorldEditorTool`

Not a component: an `ITool` registered as `world-editor`. Modes: `Select`,
`Move`, `Rotate`, `Scale`, `Spawn`, `Inspect`, `Delete`, `Paint`. It resolves
`SelectionService` and `CommandHistory` from the registry; `Use` undoes and
`Redo` redoes (bound to R / gamepad X). Move previews directly and commits one
`TransformCommand` on release. Edits to elements the local user does not
simulate are rejected, and the gizmo hides for them. When the session has a
`NetworkWorldLink`, the tool attaches an `EditorCommandNetwork` and replicates
rotate, scale, move, spawn, delete, reparent, property, material, socket,
duplicate, paint, undo and redo edits. `Reparent`, `SetProperty`, `SetMaterial`,
`SetSocket` and `Duplicate` are explicit methods, not modes. `Paint` is a mode:
it finds the hit element's material (or first descendant material), copies the
current `PaintColorR/G/B/A`, `PaintMetallic` and `PaintRoughness` into a
`MaterialState`, and runs a `MaterialCommand`. The editor drives
`GizmoComponent` from `Mode` and the current selection.

### `EditorCommandNetwork`

Not a component: the session-side relay for editor edits.

| Member | Type | Notes |
|---|---|---|
| `Session` | `WorldSession` | The world it applies to |
| `IsHost` | bool | Host broadcasts, client sends to server |
| `AppliedCommands` | int | Remote commands applied, for tests/diagnostics |
| `SendTransform(element, before, after)` | method | Publishes a pose edit |
| `SendDelete(element)` | method | Publishes a deletion |
| `SendSpawn(element, parent?, actor?, preserveIds?)` | method | Publishes an element subtree |
| `SendReparent(element, newParent?)` | method | Publishes a hierarchy move |
| `SendProperty(element, component, property, type, value)` | method | Publishes a component property edit |
| `SendMaterial(element, material, state)` | method | Publishes a full material snapshot |
| `SendSocket(element, socket, item, insert)` | method | Publishes a socket insert/eject |
| `SendDuplicate(duplicate, parent?, actor?)` | method | Publishes a duplicated subtree |
| `Attach(session)` | static | Returns null for a local-only session |

`EditorCommandDTO` carries `Kind`, `WorldId`, `ElementUid`, `ElementId`,
`ParentUid`/`ParentId`, `ActorUid` and the target position/rotation/scale. A
spawn also carries an `ElementSyncDTO` with the element's components and
children, using the same serialization as a world snapshot. A reparent carries
the new parent in `ParentUid`/`ParentId` and the resulting local pose. A
property edit carries the component id/type, the property name, and the value
type plus JSON value, so the receiver rebuilds the exact type. A material edit
carries a `MaterialState` snapshot of the whole surface (colour, PBR, emission,
projection, UVs and texture paths). A socket edit carries the socket owner,
component id/type, the item id/uid and an insert/eject flag. A duplicate
carries the duplicated subtree with fresh ids/uids. Messages ride
`MessageType.Command` with a `V12E` magic prefix, so they coexist with game
commands. On the host the relay checks `EntityAuthorityStore.CanWrite` for the
sending player, applies the command and forwards it with the original
`SenderToken` so the author is not echoed. A spawn is checked against the
sender's `ActorUid` (the editor owner), so a client can only spawn what it
simulates. Spawned and duplicated subtrees are recorded against their author on
the host, so the author can edit or undo them. Remote commands apply directly
to the world, never through `CommandHistory`, so the local history never
records another peer's edit. A local `Use`/`Redo` publishes the resulting
transform, spawn, delete, reparent, property, material, socket or duplicate
state instead.

A client spawn is authoritative on the host: the client sends the authored
payload without adding it locally, the host rebuilds it with host-validated ids
(fresh for a new spawn, preserved for an undo of a delete when the id is free)
and broadcasts the subtree to every client, including the author.
`IEditorCommandTransport` is the seam: `NetworkWorldLinkEditorTransport` wraps a
real link; tests use a fake.

### `GizmoComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Mode` | enum | `None` | `None`, `Move`, `Rotate`, `Scale` |
| `Visible` | bool | `True` | Master visibility |
| `Target` | element | null | Selected element to follow |

Read-only: `Root`, `MoveHandles`, `RotateHandles`, `ScaleHandles`. Methods:
`SetMode`, `SetTarget`, `Show`. The handle groups are transient children of a
world-space root; only the active mode is visible, and the root follows the
target's world position. `WorldEditorTool` syncs mode and target every tick.

`SelectionService` and `CommandHistory` are services registered by
`BasicRegistry.RegisterAll`; `IWorldCommand` implementations are in
`V12.Basic/Commands`.

The grab sphere and snap surfaces are implemented; see
[`INTERACTION_AND_LAUNCHER.md`](INTERACTION_AND_LAUNCHER.md).

## Variables

Dynamic variables are a scoped namespace: a provider is only readable or
writable while it sits under a `DynamicVariableSpaceComponent`. There is no
global fallback.

### `DynamicVariableComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `VariableName` | string | `""` | Lookup name |
| `Type` | enum | `String` | `String`, `Float`, `Int`, `Bool`, `Vector3` |
| `StringValue` | string | `""` | Used when `Type="String"` |
| `FloatValue` | float | `0` | Used when `Type="Float"` |
| `IntValue` | int | `0` | Used when `Type="Int"` |
| `BoolValue` | bool | `False` | Used when `Type="Bool"` |
| `VectorValue` | Vector3 | zero | Used when `Type="Vector3"`; set with a `<Value>` block |

Implements `IDynamicVariableProvider`. `TrySetVariable` writes the declared
type (string, float, int, bool or vector), marks the component dirty and returns
false for a mismatched value type.

### `DynamicVariableSpaceComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `SpaceName` | string | `"Space"` | Display name |
| `Namespace` | string | `""` | Lookup prefix; falls back to `SpaceName` |
| `SearchChildren` | bool | `True` | Search the owner's subtree |
| `IncludeSelf` | bool | `True` | Search the owner element itself |

Read-only: `EffectiveNamespace`. Methods: `TryGet(name, out DynamicValue)`,
`TryGetString(name, out string)`, `TrySet(name, value)`, `TrySetString`,
`TrySetFloat`, `TrySetInt`, `TrySetBool`, `TrySetVector`, `Refresh()`.
Event: `Changed`.

Lookup accepts `pak` or `media/pak` when the namespace is `media`. It is
child-scoped and first match wins; keep keys unique per space. `TrySet` resolves
the same first matching provider, requires the provider's owner element to be
simulated locally, and raises `Changed` on success. Read-only providers such as
`MediaItemComponent` reject writes through the default
`TrySetVariable => false`.

## Launcher

The launcher uses a `SocketComponent` for the drive or shelf, a
`MediaItemComponent` for the floppy/cartridge data, and a `ComputerComponent`
that reads `media/pak` and `media/world` from a dynamic variable space.
`TerminalComponent` binds a screen to the computer, and
`LauncherStateComponent` captures and restores the room.

### `MediaItemComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Kind` | enum | `Floppy` | `Floppy`, `Cartridge`, `Disc`, `Tape`, `Holo` |
| `MediaId` | string | `""` | Stable id for saves/catalogs |
| `Label` | string | `""` | Physical label |
| `Pak` | string | `""` | Pak name to launch |
| `World` | string | `""` | Entry world |
| `Icon` | string | `""` | Asset path/URI |
| `Series` | string | `""` | Catalog grouping |
| `Order` | int | `0` | Catalog order |
| `LoreTitle` | string | `""` | |
| `LoreBody` | string | `""` | |
| `Writable` | bool | `False` | When true, media metadata accepts dynamic-variable writes |
| `RegisterInCatalog` | bool | `True` | Publish to the shared `MediaCatalog` on attach |

Implements `IDynamicVariableProvider` with `id`, `label`, `pak`, `world`,
`icon`, `kind`, `series`, `order`, `loretitle`, `lorebody`, `writable`.
`ToEntry()` maps the component to a `MediaEntry`; `PublishTo(catalog)` registers
it explicitly. With `Writable=true`, `TrySetVariable` accepts metadata writes
for `label`, `pak`, `world`, `icon`, `series`, `order`, `loretitle` and
`lorebody`; the stable id, kind and writable flag stay read-only.

### `MediaCatalog` / `MediaEntry`

`MediaCatalog` is a shared registry service (registered by `BasicRegistry`) that
holds one `MediaEntry` per media id, case-insensitively. Registering an id again
replaces the entry. `All` sorts by series, then order, then display name;
`Changed` fires on register, unregister and clear. `MediaEntry` mirrors the
authoring fields on `MediaItemComponent` without holding an element reference.
`DisplayName` falls back to the id, and `Summary` falls back to the display
name.

### `CodexComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Unlocked` | `List<string>` | empty | Media ids the player has seen |
| `SelectedMediaId` | string | `""` | Current codex selection |
| `ShowLocked` | bool | `True` | UI hint for unread entries |

Methods: `Bind(catalog)`, `IsUnlocked(id)`, `Unlock(id)`, `Unlock(media)`,
`Select(id)`, `ImportUnlocked(ids)`, `ExportUnlocked()`, `Refresh()`. The codex
binds the registry's `MediaCatalog` on attach and refreshes on its `Changed`
event. `Entries`, `Count` and `SelectedEntry` are read-only views for Paper UIs,
and `Changed` fires on unlock or selection changes. `LauncherStateComponent`
captures `ExportUnlocked()` into `UnlockedMedia` and restores it with
`ImportUnlocked`.

### `SocketableComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `SocketType` | string | `"Default"` | Must match the socket |
| `CanSocket` | bool | `True` | |
| `FilterTags` | string | `""` | Optional tag filter |

### `SocketComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `SocketType` | string | `"Default"` | |
| `SnapDistance` | float | `0.25` | Auto-insert radius, world units |
| `Snap` | bool | `True` | Parent the item and zero its position |
| `SnapRotation` | bool | `True` | Zero rotation as well |
| `AutoInsert` | bool | `True` | Pull in a nearby matching item |
| `Locked` | bool | `False` | Refuse new inserts |
| `EjectOnUse` | bool | `False` | Reserved for interaction |
| `FilterTags` | string | `""` | Optional tag filter |

Read-only: `Occupant`, `HasOccupant`. Methods: `TryInsert(element)`,
`TryEject()`. Events: `OnInsert`, `OnRemove`. Insert stores the original parent
and transform and restores them on eject. While occupied, the item's
`PhysicsBodyComponent` is removed and restored on eject, because a simulated
body cannot be parented under the socket.

### `ComputerComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Power` | bool | `True` | |
| `AutoBoot` | bool | `True` | Boot as soon as media is inserted |

Read-only: `State` (`Off`, `Ready`, `Running`), `InsertedMedia`, `Socket`,
`Space`, `BootPak`, `BootWorld`. Methods: `Boot()`, `Eject()`,
`RefreshMedia()`. Events: `BootRequested(pak, world)`, `MediaChanged`,
`StateChanged`. The component does not load a pak itself; the game/host handles
`BootRequested`. It also re-syncs an occupant that was inserted before the
component resolved its socket, so a loaded room never reports Ready with an
empty `BootPak`.

### `TerminalComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Title` | string | `"Scramble"` | Screen title |
| `ShowLore` | bool | `True` | Include the media lore line |

Read-only: `Computer`, `State`, `Pak`, `World`, `Media`, `MediaLabel`, `MediaId`,
`LoreTitle`, `LoreBody`, `Series`, `Order`, `StatusText`, `ActionLabel`,
`Lines`. Methods: `Boot()`, `Eject()`, `Refresh()`. Event: `Changed`.

Finds a `ComputerComponent` on the same element, a child, or an ancestor. It is
the data side of the screen; a Paper UI binds to its properties and event.

### `LauncherStateComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `SaveId` | string | `"launcher"` | Save slot id |
| `SavePath` | string | `""` | JSON file used by `Save()`/`Load()` |
| `Slots` | `List<MediaSlotState>` | empty | Socket element name + media id |
| `InsertedMediaId` | string | `""` | Last inserted media |
| `EquippedToolId` | string | `""` | Equipped tool factory id |
| `CurrentWorld` | string | `""` | Owning world at capture |
| `UnlockedMedia` | `List<string>` | empty | Game-owned unlock list |

Methods: `Capture()`, `Restore()`, `SaveToFile(path)`, `LoadFromFile(path)`,
`Save()`, `Load()`. `MediaSlotState` has `SlotElementName` and `MediaId`.
Restore ejects every socket first, then re-inserts the saved media and
re-equips the saved tool. Capture and restore are scoped to the component's
owning world, so a loaded launcher can stay behind another focused world without
reading or writing that world's sockets.

`LauncherPersistence` writes the six fields as indented JSON through a
temporary file and replaces the target, so a crash cannot leave a truncated
save. Load validates before applying, so a missing or malformed file leaves the
live component untouched.

## Snapping

`SnapSurfaceComponent` marks a mesh face as a grid; `SnapService.TrySnap(item)`
picks the object's closest face and places its support point on the grid. The
object keeps its current yaw unless `SnapRotation` is on. A hammer therefore
stands on its handle end or sits upside-down on its head depending on which face
is closest.

### `SnapSurfaceComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `SurfaceMeshName` | string | `"Mesh"` | Mesh name on the surface element |
| `FaceNormal` | Vector3 | `(0,1,0)` | Local face axis |
| `GridX`, `GridY` | float | `0.25` | Grid spacing, world units |
| `OffsetX`, `OffsetY` | float | `0` | Grid origin offset |
| `PreferLargestFace` | bool | `True` | Prefer a large stable face when close |
| `SnapRotation` | bool | `False` | Align the chosen face; keep yaw by default |
| `RotationStep` | float | `45` | Yaw rounding when `SnapRotation` is on |
| `MaxDistance` | float | `0.4` | Surface search radius |
| `FilterTags` | string | `""` | Optional tag filter |

### `SnapPointComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `LocalPosition` | Vector3 | zero | Explicit support point |
| `LocalNormal` | Vector3 | `(0,1,0)` | Explicit support face normal |
| `AlignToSurface` | bool | `True` | Honor `SnapRotation` for this point |
| `FilterTags` | string | `""` | Optional tag filter |

Optional. Without it, `SnapService` evaluates the object's six mesh faces and
uses the closest one, preferring the largest stable face within a small
tolerance.

`SnapService.TrySnap(item, maxDistance)` is static; call it on release from the
grabber, grab sphere or editor.

## Gameplay

### `TagComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Tags` | string | `""` | Comma-separated; whitespace is trimmed |

### `HealthComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `MaxHealth` | float | `100` | |
| `CurrentHealth` | float | `MaxHealth` | Clamped to `0..MaxHealth` |
| `IsInvincible` | bool | `False` | |

Write `MaxHealth` before `CurrentHealth` in the XML if you override both, because
the setter clamps against the current maximum.

### `InteractionComponent`

Runtime raycast/laser state: `IsPointing`, `IsSelecting`, `HitEntityId`,
`HitPosition`, `HitNormal`. Usually written by a controller, not by hand.

### `ParticleEmitterComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Amount` | int | `32` | |
| `Lifetime` | float | `2` | Seconds |
| `EmissionRadius` | float | `0` | World units |
| `SpeedMin`, `SpeedMax` | float | `1`, `3` | World units per second |
| `DirX`, `DirY`, `DirZ` | float | `0`, `1`, `0` | Emission direction |
| `SpreadAngle` | float | `45` | Degrees, `0..180` |
| `Emitting` | bool | `True` | |
| `OneShot` | bool | `False` | One burst then stop |
| `ColorR`, `ColorG`, `ColorB`, `ColorA` | float | `1` | `0..1` |
| `Size` | float | `0.1` | Quad size, world units |
| `Gravity` | float | `0` | Downward acceleration, m/s² |

### `ScriptComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Source` | string | `""` | Asset path or URI of a script |
| `ScriptText` | string | `""` | Inline source; wins over `Source` |

The runtime is chosen by extension (`.lua`, `.ct`, `.orbt`, ...). `on_init` runs
on attach and `on_update(deltaTime)` each tick.

## Audio

### `AudioSourceComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `AudioClipPath` | string | `""` | |
| `Volume` | float | `1` | `0..1` |
| `Pitch` | float | `1` | |
| `Loop` | bool | `False` | |
| `Autoplay` | bool | `False` | |
| `MinDistance` | float | `1` | |
| `MaxDistance` | float | `40` | |
| `Pan` | float | `0` | `-1..1` |
| `SpatialBlend` | float | `1` | `0` 2D, `1` 3D |
| `Attenuation` | enum | `InverseDistance` | `None`, `Linear`, `InverseDistance`, `Exponential` |
| `Bus` | enum | `Sfx` | `Master`, `Music`, `Sfx`, `Ui`, `Voice` |
| `MixerChannel` | string | `""` | Overrides `Bus` when set |
| `Priority` | int | `0` | |

### `AudioListenerComponent`

Marker. The listener pose is the owner's world transform. No fields.

### `AudioMixerComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `MasterVolume` | float | `1` | `0..1` |
| `MusicVolume` | float | `1` | `0..1` |
| `SfxVolume` | float | `1` | `0..1` |
| `UiVolume` | float | `1` | `0..1` |
| `VoiceVolume` | float | `1` | `0..1` |
| `MuteMusic`, `MuteSfx`, `MuteUi`, `MuteVoice` | bool | `False` | |

### `AudioBusComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `BusName` | string | `"Custom"` | |
| `ParentBusName` | string | `"Master"` | |
| `Gain` | float | `1` | `0..1` |
| `Muted` | bool | `False` | |
| `Solo` | bool | `False` | |

### `AudioChannelComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `MixerName` | string | `"Channel"` | Sources route here by `MixerChannel` |
| `BusName` | string | `"Sfx"` | |
| `Gain` | float | `1` | `0..1` |
| `Pan` | float | `0` | `-1..1` |
| `Muted` | bool | `False` | |
| `Solo` | bool | `False` | |

### `AudioEffectComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Target` | enum | `Source` | `Source`, `MixerChannel` |
| `TargetName` | string | `""` | Mixer channel name when targeting one |
| `Kind` | enum | `Reverb` | Native effect kind |
| `Enabled` | bool | `True` | |
| `Mix` | float | `0.25` | `0..1` |
| `ParameterName` | string | `""` | Optional effect parameter |
| `ParameterValue` | float | `0` | |

### `ManagedAudioSourceComponent`

Abstract base for a C#-rendered source in the managed DSP graph. Derive from it
in a project script and override `OnRender`; it is not added directly. See
[`MANAGED_AUDIO.md`](MANAGED_AUDIO.md).

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Bus` | string | `"Sfx"` | Native bus name; `Master` or empty routes to the master |
| `Gain` | float | `1` | `0..1`, applied after the source chain |
| `Pan` | float | `0` | `-1..1`, equal-power |
| `Autoplay` | bool | `False` | Starts on the first component update |

`PeakLeft` / `PeakRight` are runtime meters and are not saved.

### `ManagedOscillatorComponent`

Procedural managed source. It inherits the managed source fields above, with
`Autoplay` defaulting to `True`.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Waveform` | enum | `Sine` | `Sine`, `Square`, `Saw`, `Triangle`, `Noise` |
| `Frequency` | float | `220` | `1..20000` Hz |
| `Amplitude` | float | `0.25` | `0..1` |

### `ManagedAudioEffectChainComponent`

Composite chain for a managed source or a managed bus. Child elements carrying a
`ManagedAudioEffectComponent` become nodes in hierarchy order; a child element
with another enabled chain nests recursively.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Target` | enum | `Source` | `Source`, `Bus` |
| `BusName` | string | `""` | Required when `Target = Bus` |
| `Enabled` | bool | `True` | A disabled chain contributes no nodes |

### `ManagedAudioEffectComponent`

One C# effect definition inside a chain. Changing `EffectId` resets the parameter
lists to that effect's defaults. Built-in ids: `gain`, `tremolo`, `lowpass`,
`delay`, `reverb`.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `EffectId` | string | `"reverb"` | Registered id, including project script effects |
| `Enabled` | bool | `True` | Bypasses this node |
| `Mix` | float | `1` | `0..1`; chain blends dry input with the effect's wet output |
| `ParameterNames` | `List<string>` | effect defaults | Applied by name |
| `ParameterValues` | `List<float>` | effect defaults | Parallel to `ParameterNames` |

```xml
<Element name="Tone">
  <Component type="ManagedOscillatorComponent" Bus="Sfx" Frequency="220" />
  <Component type="ManagedAudioEffectChainComponent" Target="Source" />
  <Element name="Reverb">
    <Component type="ManagedAudioEffectComponent" EffectId="reverb" Mix="0.4">
      <ParameterNames>RoomSize,Damping</ParameterNames>
      <ParameterValues>0.6,0.5</ParameterValues>
    </Component>
  </Element>
</Element>
```

### `AudioPlaylistComponent`

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Clips` | `List<string>` | empty | Played in order; `Clips="a,b"` works |
| `PlaylistLoop` | bool | `True` | |
| `Shuffle` | bool | `False` | |
| `Autoplay` | bool | `False` | |
| `Volume` | float | `1` | |
| `Pitch` | float | `1` | |
| `MinDistance`, `MaxDistance` | float | `1`, `40` | |
| `Pan` | float | `0` | |
| `SpatialBlend` | float | `1` | |
| `Attenuation` | enum | `InverseDistance` | |
| `Bus` | enum | `Music` | |
| `MixerChannel` | string | `""` | |
| `Priority` | int | `0` | |

### `VoiceSpeakerComponent`

A remote player's mouth. It creates one voice channel and plays whatever that
player transmits, positioned like an audio source. Gameplay spawns one per player
and binds `PlayerId`; the id replicates so peers agree on whose voice this is.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `PlayerId` | long | `0` | Server-assigned id; `0` is unbound |
| `Volume` | float | `1` | `0..1` |
| `Muted` | bool | `False` | |
| `MinDistance` | float | `1.5` | |
| `MaxDistance` | float | `30` | |
| `SpatialBlend` | float | `1` | `0` 2D, `1` 3D |
| `Attenuation` | enum | `InverseDistance` | `None`, `Linear`, `InverseDistance`, `Exponential` |

### `VoiceMicrophoneComponent`

The local player's microphone. One per process; the voice system uses the first
one in the active worlds. There is no echo cancellation: a headset is the
supported configuration, and the gate keeps an idle microphone off the wire.

| Attribute | Type | Default | Notes |
|---|---|---|---|
| `Enabled` | bool | `True` | Releasing it closes the capture device |
| `Muted` | bool | `False` | Temporary mute, keeps the device open |
| `PushToTalk` | bool | `False` | When true, audio flows only while `Held` is true |
| `Held` | bool | `True` | Drive from an input action for push-to-talk |
| `Gain` | float | `1` | `0..4` |
| `GateThresholdDb` | float | `-50` | `-90..0`, applied live |

## XR

| Type | Fields | Notes |
|---|---|---|
| `XRRootComponent` | none | Marks the origin that follows the tracked headset |
| `XRHeadComponent` | none | Marks the tracked head |
| `XRHandComponent` | `Side` | `Left` or `Right` |

Put them under the `Player` floor element, as in the XR usage example in
[`PLAYER_RIG.md`](PLAYER_RIG.md#usage).

## UI

UI components are in `V12-Engine/Components/UI`. The type names are registered
and use the same attribute syntax; the property sets are large and live in the
source files. The catalogue is:

| Type | Purpose |
|---|---|
| `CanvasComponent` | Root UI surface |
| `RectComponent` | Position, size and anchor |
| `HLayoutComponent` / `VLayoutComponent` | Horizontal / vertical layout |
| `LayoutElementComponent` | Flex and sizing hints |
| `LabelComponent` | Text |
| `ButtonComponent` | Clickable button |
| `ImageComponent` | Image |
| `IconComponent` | Icon glyph |
| `TextInputComponent` | Text field |
| `ToggleComponent` / `CheckboxComponent` | Boolean control |
| `SliderComponent` | Numeric slider |
| `ProgressBarComponent` | Progress display |
| `DropdownComponent` | Option list |
| `TabsComponent` / `TabPageComponent` | Tabbed container |
| `TableComponent` | Rows and columns |
| `TreeComponent` | Hierarchical list |
| `ScrollComponent` | Scroll container |
| `SplitterComponent` | Resizable split |
| `SeparatorComponent` | Divider |
| `SpinnerComponent` | Loading indicator |
| `ViewportComponent` | Surface that displays a `RenderViewComponent` |
| `PropertyGridComponent` | Key/value grid |
| `UIStyleComponent` | Shared style values |

## Common recipes

**Static box with a material and collider.**

```xml
<Element name="Crate">
  <LocalTransform>
    <Position>0,0.5,0</Position>
  </LocalTransform>
  <Component type="MeshComponent" Shape="Box" Width="1" Height="1" Depth="1" />
  <Component type="MeshRendererComponent" MeshTargetName="Mesh" />
  <Component type="MaterialComponent" R="0.7" G="0.5" B="0.3" Roughness="0.8" />
  <Component type="ColliderComponent" Shape="Box" Width="1" Height="1" Depth="1" />
  <Component type="PhysicsBodyComponent" BodyType="Static" />
</Element>
```

**Dynamic prop you can grab.**

```xml
<Element name="Barrel">
  <LocalTransform>
    <Position>2,0.5,0</Position>
  </LocalTransform>
  <Component type="MeshComponent" Shape="Cylinder" Width="0.6" Height="1" Depth="0.6" />
  <Component type="MeshRendererComponent" MeshTargetName="Mesh" />
  <Component type="MaterialComponent" R="0.25" G="0.45" B="0.6" Metallic="0.4" Roughness="0.4" />
  <Component type="ColliderComponent" Shape="Cylinder" Width="0.6" Height="1" Depth="0.6" />
  <Component type="RigidBodyComponent" Mass="12" CanSleep="False" />
  <Component type="PhysicsBodyComponent" BodyType="Dynamic" />
  <Component type="GrabbableComponent" />
</Element>
```

The player needs a `GrabberComponent` to pick it up; add one to the `Player`
floor element.

**Directional light and sky.**

```xml
<Element name="Sun">
  <LocalTransform>
    <Rotation>-34,-38,0</Rotation>
  </LocalTransform>
  <Component type="GenericLightComponent" Type="Directional"
             ColorR="1" ColorG="0.97" ColorB="0.92" Energy="1.2"
             ShadowEnabled="True" />
  <Component type="EnvironmentComponent" Mode="SolidColor"
             SkyR="0.4" SkyG="0.55" SkyB="0.75"
             AmbientR="0.2" AmbientG="0.2" AmbientB="0.25" />
</Element>
```

**Trigger volume.**

```xml
<Element name="DoorTrigger">
  <LocalTransform>
    <Position>0,1,3</Position>
  </LocalTransform>
  <Component type="ColliderComponent" Shape="Box" Width="2" Height="2" Depth="1"
             IsTrigger="True" />
  <Component type="PhysicsBodyComponent" BodyType="Static" />
</Element>
```

**Launcher floppy and drive.**

```xml
<Element name="Floppy_Scramble">
  <LocalTransform>
    <Position>0,1.2,0</Position>
  </LocalTransform>
  <Component type="MeshComponent" Shape="Box" Width="0.09" Height="0.003" Depth="0.094" />
  <Component type="MeshRendererComponent" MeshTargetName="Mesh" />
  <Component type="MaterialComponent" R="0.85" G="0.85" B="0.8" Roughness="0.6" />
  <Component type="ColliderComponent" Shape="Box" Width="0.09" Height="0.003" Depth="0.094" />
  <Component type="PhysicsBodyComponent" BodyType="Dynamic" />
  <Component type="GrabbableComponent" />
  <Component type="SocketableComponent" SocketType="Floppy" />
  <Component type="MediaItemComponent" Kind="Floppy" MediaId="scramble"
             Label="SCRAMBLE" Pak="Scramble-Studio" World="MainPoint" />
</Element>

<Element name="FloppyDrive">
  <Component type="DynamicVariableSpaceComponent" SpaceName="Media" Namespace="media" />
  <Component type="SocketComponent" SocketType="Floppy" />
  <Component type="ComputerComponent" />
</Element>
```

The socket parks the floppy's physics body while it is inserted and restores it
on eject. `ComputerComponent.BootRequested` carries the pak and world; the
game/host performs the actual switch.

**First-person player.** Use the full block in
[`PLAYER_RIG.md#quick-start-a-working-player`](PLAYER_RIG.md#quick-start-a-working-player).
