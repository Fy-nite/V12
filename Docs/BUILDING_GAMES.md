# Building Games with V12: Cheatsheet

> Last updated: 2026-11-10
>
> A practical starting point for gamepacks, components, worlds, transforms,
> sync values, and deterministic gameplay. The release history lives in
> [`CHANGELOG.md`](CHANGELOG.md).

## 1. The game loop

The host calls `Update` once per rendered frame. Gameplay always receives a
fixed delta.

```csharp
gameRoot.Update((float)deltaTime);
```

Useful `GameRoot` members:

| Member | Use |
|---|---|
| `FixedDeltaTime` | Simulation step size, default `1f / 60f`. |
| `SimulationPaused` | Stop fixed steps while real time continues. |
| `TimeScale` | Slow down or speed up simulation. |
| `SimulationTick` | Fixed-step counter. |
| `SimulationTime` | Simulated time, not wall-clock time. |
| `InterpolationAlpha` | Fraction of a step left, consumed by render interpolation. |
| `RenderInterpolation` | Host opt-in: record and present interpolated poses. NovaV2 enables it. |
| `OnFixedUpdate` | Runs after worlds and services update. |
| `Random` | Seeded gameplay random source. |
| `SetSimulationSeed(ulong)` | Reset the random sequence. |
| `ResetSimulation(ulong)` | Reset the clock and random sequence. |

With `RenderInterpolation` on, capture reads `Element.RenderWorldTransform`:
position, rotation and scale are slerped between the last two fixed-step poses
using `InterpolationAlpha`. Gameplay reads `WorldTransform`, the exact simulated
pose, and `SceneQuery` still picks against it. The trade is up to one fixed step
of visual latency for smooth motion on a display faster than the simulation.
NovaV2 turns it on by default; set `NovaV2RuntimeOptions.RenderInterpolation` to
`false` to restore the old capture behaviour.

## 2. Determinism rules

Follow these in gameplay code:

1. **Use `GameRoot.Random`** for gameplay randomness. Do not use
   `System.Random`, `Guid.NewGuid()`, or wall-clock values.
2. **Do not read wall-clock time** inside simulation code. Use
   `SimulationTick` or `SimulationTime`.
3. **Treat world order as stable and meaningful.** `World.Update` walks roots
   and components in list order. Do not depend on dictionary or hash-set order.
4. **Defer structural changes during a tick when possible.** Adding or removing
   elements mid-walk changes the next tick's order.
5. **Use the fixed delta inside `Update`.** Do not substitute render delta or
   host `Time.deltaTime`.
6. **Capture replay state together.** Save `SimulationTick`, `SimulationTime`,
   and `Random.State` at the same checkpoint.
7. **Use `InterpolationAlpha` for rendering only.** Gameplay must not depend on
   frame interpolation.
8. **Seed deliberately.** Call `SetSimulationSeed` or `ResetSimulation` at
   session or replay start.
9. **Derive in-universe dates from `SimulationTick`.** Never from `DateTime.Now`
   or `Time.Now`, and never from seconds accumulated per frame. A Gregorian
   calendar is fine as long as it is a pure function of the tick. Full recipe:
   [`CONTRACT_TIME_AND_CALENDARS.md`](CONTRACT_TIME_AND_CALENDARS.md).

```csharp
gameRoot.SetSimulationSeed(1234);

float chance = gameRoot.Random.NextFloat();
int index = gameRoot.Random.NextInt(0, 16);

ulong checkpoint = gameRoot.Random.State;
// later
gameRoot.Random.RestoreState(checkpoint);
```

For strict lockstep, drive `FixedUpdate` or `StepOnce` from a shared tick
source rather than relying on real-time catch-up.

## 3. Elements and transforms

`IWorldElement.LocalTransform` is the only element pose. There is no
TransformComponent.

```csharp
element.LocalTransform = new TRS
{
    Position = new Vector3(4f, 0.5f, 0f),
    Rotation = Quaternion.CreateFromYawPitchRoll(
        yaw: 45f * MathF.PI / 180f,
        pitch: 0f,
        roll: 0f),
    Scale = Vector3.One
};
```

Builder shorthands:

```csharp
element.SetPosition(4f, 0.5f, 0f);
element.SetRotation(0f, 45f, 0f);
element.SetTransform(new Vector3(4f, 0.5f, 0f), new Vector3(0f, 45f, 0f));
```

Script-style handle:

```csharp
Owner.GetOrAddTransform().RY += 0.1f;   // radians
Owner.GetOrAddTransform().RotationY = 45f; // degrees
```

`TransformHandle` reads and writes `LocalTransform`. It does not create a
component and does not clamp rotation.

## 4. WorldML

Canonical transform block:

```xml
<Element name="Crate">
  <LocalTransform>
    <Position>4,0.5,0</Position>
    <Rotation>10,20,30</Rotation>
    <Scale>1,1,1</Scale>
  </LocalTransform>

  <Component type="MeshComponent" Shape="Box" Width="1" Height="1" Depth="1" />
</Element>
```

Rotation is XYZ degrees:

- X is pitch
- Y is yaw
- Z is roll

Yaw only:

```xml
<Rotation>0,45,0</Rotation>
```

Legacy files with `<TransformComponent>` still load, but the node is converted
to `LocalTransform` and is not attached. A legacy four-value quaternion is also
accepted.

### More WorldML

[`WORLDML.md`](WORLDML.md) is the full reference: every node, attribute, dialect
and round-trip rule. The short version:

- **Elements** take `name`, `description`, `uid` (a pinned GUID), and
  `template`. Any other attribute is a `${key}` override for the template.
- **Components** have three equivalent forms: `<Component type="X" />`, the
  terse `<XComponent />`, and the legacy `<Component><Type>X</Type>…`.
- A nested element whose name ends in `Component` must be wrapped in an explicit
  `<Element>` or it is parsed as a component.
- **Values** come from attributes, `<Property name="X" value="1" />`, or direct
  leaf children `<X>1</X>`. Vectors and colours need a `<Value>` block;
  `Position="1,2,3"` on one attribute does nothing.
- **Lists** are filled from a block named after the property, with `<Item>`
  children, or from `PropertyName="a,b"` for `List<string>` (for example
  `Tabs="a,b"`).
- **References** are selector strings: `Door B`, `Doors/Door B`, `Door B[2]`,
  `@uid`, and `Door B#PortalComponent` for a component.
- **Templates** live in `<Templates><Template name="crate">` or a `templates/`
  folder, and expand with `template="crate"` or `<Instance template="crate" />`.
  Overrides are `${key}`; a missing key becomes `0`. In the editor, save a
  selection as a template (hierarchy footer's **Save as Template**) and place
  templates from the Element menu or by dragging them into the viewport.
- **Saving** writes only simple and representable values, drops runtime and
  render state, and writes rotation back as XYZ degrees. No ids are written, so
  rebind by name, path or tag after a load.

## 5. Components

For the scene-authoring catalogue - type names, properties, defaults and units -
see [`COMPONENT_REFERENCE.md`](COMPONENT_REFERENCE.md). This section covers the
component lifecycle and authoring rules.

Lifecycle:

```text
OnAttach -> Update / OnUpdate -> OnDetach -> OnDestroy
```

Minimal component:

```csharp
public sealed class SpinComponent : ComponentBase
{
    public float Speed { get; set; } = 45f;

    public override void Update(float deltaTime)
    {
        if (Owner == null) return;
        Owner.GetOrAddTransform().RY += Speed * deltaTime * (MathF.PI / 180f);
    }
}
```

Keep per-tick work deterministic and avoid host-frame assumptions.

### One of a role: `ExclusiveGroup`

`[ComponentEntry]` metadata drives the Add Component menu. `SingleInstance`
stops a second copy of the *same* type. When several different types fill one
role, give them the same `ExclusiveGroup`:

```csharp
[ComponentEntry("GAMEPLAY", "Walk Mode", ExclusiveGroup = "PlayerMotion")]
public sealed class WalkModeComponent : ComponentBase { }

[ComponentEntry("GAMEPLAY", "Fly Mode", ExclusiveGroup = "PlayerMotion")]
public sealed class FlyModeComponent : ComponentBase { }
```

Adding the second one throws `InvalidOperationException` from
`ComponentRules.EnsureExclusiveGroup`, whichever path adds it: `Element.AddComponent`,
the `IWorldElement` default, WorldML parsing, scene commands, or network sync.
The scene fails at load rather than running with two writers.

Built-in groups:

| Group | Members |
|---|---|
| `PlayerMotion` | `PlayerRigComponent`, `LocomotionComponent` |

That is how the legacy locomotion and the rig are kept apart: migrate an element
by removing the old mover, not by stacking both. A group is per element, so
`LocomotionComponent` on a body element and the rig on the player tree root still
coexist as separate elements.

`SingleInstance` is menu metadata only; `ExclusiveGroup` is enforced at runtime.

## 6. SyncValue

Two ways to replicate a value, and they coexist on the same component.

**`[Sync]` on a field or property** — the no-plumbing path. The binder creates one
`SyncValue<T>` per member, polls it on the peer that simulates the element, and
writes remote updates back. A plain assignment is enough:

```csharp
public sealed class DoorComponent : ComponentBase
{
    [Sync] public float OpenAmount;          // key: OpenAmount
    [Sync("state/locked")] public bool Locked;
    public float AnimationCache;             // local
}
```

**`SyncValue<T>` explicitly** — when you want to decide when a large or derived
value is sent. You own the write-back via `OnRemoteApplied`. Marked `[Sync]` too
so tooling sees it:

```csharp
[Sync]
public SyncValue<float>? HealthValue { get; set; }
```

BSON automatically ignores `ISyncValue` and delegate members, so no `[BsonIgnore]`
is needed. Use `SyncAutoCreator.EnsureSyncValues` on attach when you want the
value created automatically.

Rule of thumb: `[Sync]` for ordinary user-facing state, `SyncValue<T>` for large
or explicitly-timed values. Neither is for meshes, textures or terrain — those go
through the content/asset path. Full details in
[`../V12-Engine/Docs/SYNC_VALUE_GUIDE.md`](../V12-Engine/Docs/SYNC_VALUE_GUIDE.md).

## 7. The simulating user

Every element has exactly one **simulating user**. The host simulates everything
by default; a player becomes the simulating user of an object it holds, wears, or
otherwise drives. The peer simulating an element runs its components; every other
peer treats the element as a replica and only applies what arrives.

Full call sequence, order of operations, physics behaviour and current gaps:
[`SIMULATING_USER.md`](SIMULATING_USER.md).

This is why a grabbed object is smooth and a host prop is authoritative: only one
peer steps it, and the result is replicated.

```csharp
// Host: hand the object to a player, or pass 0 to take it back.
gameLink.AssignSimulatingUser(element, playerId);

// Client: which player am I? Set this once from your welcome message.
session.LocalPlayerId = welcome.PlayerId;

// Client: ask for a grabbed object, and give it back on release.
gameLink.RequestSimulatingUser(element);
gameLink.ReleaseSimulatingUser(element);
```

`AssignSimulatingUser` applies locally and broadcasts `EntityAuthority`, so the
new owner starts simulating and every other peer stops. A claim is granted when
the element is unowned or already yours (first claim wins); a denied claim is not
answered. `PickupSystem` and `GrabberComponent` already claim and release for you.
A client that disconnects hands its elements back to the host automatically.
The assignment is keyed by `element.Uid`, so an element without a stable uid
cannot be delegated.

A component picks where it runs with `SimulationScope`:

| Scope | Runs on |
|---|---|
| `Simulator` (default) | the peer simulating the element — host, or the owning client |
| `Replica` | peers that do **not** simulate the element (interpolation, HUD, local prediction) |
| `Everywhere` | every peer, even those that do not simulate it (validation, compute) |

`ScriptComponent` and Contract (`.ct`) mod components are `Simulator`, so the VM
runs for whoever owns the object and nowhere else.

Rules:

- A client only writes what it simulates. `SyncValue<T>` writes are relayed
  last-write-wins, but ticking is the real gate: a well-behaved client cannot
  produce a write for an object it does not simulate.
- `EntityAuthorityStore.CanWrite` is the policy check for enforcing that against
  a modifier; the host still arbitrates. It is not wired into the value relay
  yet.
- `WorldSession.SimulateRemoteWorld` (default `true`) disables the client
  tick pass for a session when you want a pure viewer.
- The host's tick path stays free when nothing is delegated: the ownership lookup
  is skipped entirely until the first assignment.
- Grab/release does not drive assignment automatically yet. A game calls
  `AssignSimulatingUser` on grab and passes 0 on release.

## 8. Networking quick notes

- `DirtyTracker` handles component and element state.
- `SyncValue<T>` handles individual hot values.
- `SyncValue<T>` writes are not host-only. `NetworkWorldLink` relays a client's
  value batch to the other peers (`RelayRemoteValueWrites`, default on) and
  conflicts resolve last-write-wins on a `(clock, writerId)` stamp. Permission is
  not enforced yet, so use it in trusted sessions until the per-entity
  `CanWrite` gate lands (`Docs/PEER_HOSTING_AND_AUTHORITY.md` §5).
- `World.Id` is a stable `Guid`.
- `World.FindElementById` scopes a lookup to one world.
- `WorldSyncDTO`, element updates, component snapshots, and removals carry
  `WorldId`.
- Use `Uid` or selector references when an element must survive renames.

## 9. Launch arguments

A gamepak reads its own switches from
`GameRoot.Instance.LaunchArguments`. The host parses the process arguments once;
NovaV2 replaces the value with Godot's user-argument view before gamepaks
initialize, so both `--host` and `-- --host` work.

```csharp
var args = GameRoot.Instance?.LaunchArguments ?? LaunchArguments.Empty;

bool hosting  = args.GetBool("host");
string? join  = args.Get("join");
int port      = args.GetInt("port", 7777);
string mode   = args.Get("mode", hosting ? "host" : "client");
```

Supported forms are `--key value`, `--key=value`, `-k value`, and a bare `--key`
which reads as `true`. Names are case insensitive and leading dashes are
ignored. `--` ends option parsing; the rest is `Positional`. Unknown tokens are
kept in `Positional` rather than discarded.

NovaV2 already consumes `--game`, `--pak`, `--world`, `--xr`, `--audio-device`,
`--input-device` and `--no-mic`; a gamepak is free to read the rest. There is no
interface to implement and no registry key to remember: the object is on the
root.

## 10. Common recipes

Spawn a box:

```csharp
var box = new Element("Crate");
box.SetPosition(0f, 0.5f, 0f);
box.AddMesh(MeshShape.Box, 1f, 1f, 1f);
box.AddCollider(MeshShape.Box, 1f, 1f, 1f);
box.AddPhysics(kinematic: false);
world.AddElement(box);
```

Query by component:

```csharp
var player = root.FindElementWithComponent<PlayerComponent>();
var allLights = root.FindElementsWithComponent<PointLightComponent>();
```

Spawn a player:

```csharp
world.SpawnPlayer3D(new Vector3(0f, 1.5f, 0f));
```

### Shared desktop/XR player

For a player that works on desktop and in a headset, use
`V12.Basic.Player.PlayerRigComponent` on the body element and
`PlayerViewRigComponent` on the floor rig. The rig owns intent, look and the
body; the view rig only follows the body with the camera and XR origin.

```xml
<Element name="Player">
  <LocalTransform>
    <Position>0,0,2</Position>
  </LocalTransform>
  <Component type="PlayerViewRigComponent" BodyElementName="PlayerBody" />
  <Element name="DesktopCamera">
    <Component type="CameraComponent" Projection="Perspective" Fov="70" IsCurrent="True" />
  </Element>
  <!-- XRRig with XRRoot, Head and Hands -->
</Element>
<Element name="PlayerBody">
  <LocalTransform>
    <Position>0,0.9,2</Position>
  </LocalTransform>
  <Component type="RigidBodyComponent" Mass="1" CanSleep="False" />
  <Component type="ColliderComponent" Shape="Capsule" Width="0.7" Height="1.8" Depth="0.7" />
  <Component type="PhysicsBodyComponent" BodyType="Dynamic" LockRotation="True"
             GroundProbeDistance="1" />
  <Component type="PlayerRigComponent" PhysicsBody="True" AutoInput="True" Walk="True" />
  <!-- capsule mesh -->
</Element>
```

The full annotated version, including the spawn pose and the input flags, is
[`PLAYER_RIG.md#quick-start-a-working-player`](PLAYER_RIG.md#quick-start-a-working-player).

The rig picks the body step from the physics body: velocity for a character
controller, a capped impulse for a dynamic capsule. `ExternalVelocity` carries a
moving platform; `ResetRequested` fires after `ResetToSpawn`;
`AddTrackedOffset` feeds room-scale headset travel through the body step.
`AutoInputSource` uses XR when the host reports `XRTrackingService`, desktop
otherwise.

`PlayerMotorComponent` was the older single-element mover and has been removed.
The rig plus the view rig is the replacement.

`MovementEnvelope` is reusable on its own when a game owns its movement math, as
`MultiplayerDemo` does for its deterministic host/client step.

### Space and point gravity

A planet is an element with a `GravitySourceComponent`. The component publishes
`Mu` and `SurfaceRadius`; `GravityFieldSystem` collects every enabled source in
the ticking worlds and hands the field to the physics backend.

Known bodies can be built from a `PlanetProfile` instead of hand-entering the
numbers. `PlanetProfile.EcoVRWorking` is the 2,400 km, 1g target from
`EcoVR-Planet-Design-Doc.docx`; `GravitySourceComponent.FromProfile` copies it
onto an element.

```csharp
planet.AddComponent(new V12.Gravity.Components.GravitySourceComponent
{
    Mu = 3.986004418e14f,          // Earth
    SurfaceRadius = 6.371e6f,
});
```

For a pure point-gravity scene, zero the uniform field once:

```csharp
gameRoot.PhysicsBackend!.Gravity = Vector3.Zero;
```

### Statics and triggers

`PhysicsBodyType.Static` creates a real Bepu static collidable. It participates
in raycasts and contact solving, can be pose-updated, but never integrates.

A `ColliderComponent` with `IsTrigger = true` creates an overlap-only body. The
Bepu backend suppresses contact response and raises trigger events on the game
thread after each step:

```csharp
if (gameRoot.PhysicsBackend is IPhysicsTriggerEvents triggers)
{
    triggers.TriggerEnter += (trigger, other) => { /* entered */ };
    triggers.TriggerExit += (trigger, other) => { /* exited */ };
}
```

The trigger body is always the first argument. Overlap is tested against the
collider's broadphase bounds, so use a simple volume for gameplay triggers
rather than an exact contact shape.

Custom colliders carry their mesh through `PhysicsBodyDesc.Mesh`;
`PhysicsLocomotionSystem` fills it from the element's mesh component. The
backend uses the triangle mesh for collision but a box approximation for
inertia.

### Mesh colliders (models)

A `ColliderComponent` with `Shape = MeshShape.Custom` collides with the
triangles of the mesh on the same element, at the element's world scale.
Build one with `AddMeshCollider`, and give a whole imported model collision
in one call:

```csharp
using V12.Basic.Building;
using V12.Core.Interfaces.Physics;

// One element with a mesh (StaticMesh part, custom MeshComponent, ...):
element.AddMeshCollider();
element.AddPhysics(PhysicsBodyType.Static);

// A whole imported model: every mesh part gets a mesh collider sized from
// its bounds plus a static body. Other bodies land on it and raycasts hit it.
var model = ModelImporter.Import(parent, "v12://Assets/level.glb");
model.AddMeshColliders(PhysicsBodyType.Static);
```

The editor-facing form is the `MeshColliderComponent`: attach it (PHYSICS >
Mesh Collider) and it grabs the first mesh it finds — this element's first
mesh renderable in component order, or, with descendants included (the
default), the first mesh below it, so it works on an imported model's root
with no `ColliderComponent` at all:

```csharp
model.AddMeshColliderComponent(); // first part mesh below the root
model.AddPhysics(PhysicsBodyType.Static);
```

It uses only that first mesh; for a model where every part must collide,
prefer `AddMeshColliders` above or put a mesh collider component on each
part.

`ModelImporter` can also author the colliders at import time
(`new ModelImportOptions { AddMeshColliders = true }`); that part is
engine-only, so it adds the `ColliderComponent` but no body — add bodies
with `AddMeshColliders(...)` in game code. Bodies for nested model parts
are posed in world space from the part's world transform, so a scaled or
offset model root collides where it renders.

Mesh colliders are one-sided like the render mesh: they collide from the
front face. They suit static level geometry — walls, ramps, props — where
a box approximation would catch or miss. Dynamic mesh bodies work, but
each contact tests triangles, so moving props usually want a primitive
collider instead. Skinned parts get no mesh collider from
`AddMeshColliders`: a bind-pose triangle body would not follow the pose;
give characters their usual capsule.

Vessels should be root elements with a `ColliderComponent`, a
`RigidBodyComponent` and a `PhysicsBodyComponent`. A `LocomotionComponent`
owns XZ velocity and would overwrite orbital motion; leave it off a vessel, or
set `PhysicsBodyComponent.SyncLocomotionVelocity = false` so the physics
velocity is preserved.

Use `AddForce` for thrust (applied over the step) and `AddImpulse` for an
instant change such as a jump or a decoupler kick. `BodyMass` can be changed on
staging; the backend recomputes inertia from the collider shape.

For time warp, propagate a `V12.Gravity.OrbitalState` on rails in double
precision and only run local physics for the active vessel.

A runnable NovaV2 example lives in `V12-Samples/SpaceFlight`: it builds a
scaled planet, a dynamic ship on a circular orbit, a camera, and live orbital
telemetry. Build it and launch the NovaV2 host.

`V12-Samples/UiShowcase` shows the UI side: a screen-space HUD and a world-space
canvas authored entirely in WorldML, with every widget kind, list data declared
inline (tabs, table columns/rows, dropdown items), and widgets bound to named
actions (`Action="pulse"`) that a script registers with `UiActions.Register`.
Its README lists which components still need code and which behave as
approximations in the Paper backend.

`CanvasComponent.Interactive` defaults to **true**, so a decorative HUD swallows
pointer events across its rect unless you set `Interactive="false"`. A HUD with
no buttons should opt out, or right-click capture and gameplay clicks stop working
over the HUD. The VoxelPlanet crosshair and the PhysicsPlayground HUD both do.

`V12-Samples/PhysicsPlayground` is the ground-physics sample: a dynamic player
capsule, static level geometry, a rotated ramp, a continuous kinematic platform,
trigger volumes, mass-varied grabbable props and a throw-scoring bin. It uses
`GrabberComponent`/`GrabbableComponent` from `V12.Basic/Grabbing` for both the
desktop ray and XR hands, and sets `LocomotionComponent.UseExternalVelocity` so
its own controller owns the velocity.

Load a pak:

```csharp
using var load = root.LoadPak("game.v12pak", new V12PakOptions
{
    LoadDlls = true,
    LoadContractScripts = true,
});
```

### Mouse capture

The host owns the pointer. Gameplay asks for it through `IMouseCapture`
(`V12.Rendering`), never through a windowing API:

```csharp
var mouse = gameRoot.MouseCapture;
mouse?.Capture();                 // lock for relative look
mouse?.Release();                 // give the cursor back for menus
bool captured = mouse?.IsCaptured == true;
```

The service is optional: a headless or test host leaves it null, so null-check
once and cache the answer. NovaV2 registers it as `IMouseCapture` and wires the
Escape key to the same toggle, so `CaptureChanged` is the single source of truth
for a pause menu. While released, accumulated mouse-look delta is discarded, so
re-capturing never snaps the view.

### Window and performance

`IWindowService` is the renderer-neutral window surface. NovaV2 registers it as
`"IWindowService"`; resolve it through `GameRoot.Window`:

```csharp
var window = GameRoot.Instance.Window;
window?.SetTitle("My Game");
window?.TrySetResolution(1920, 1080);

int width = window?.Width ?? 0;
int height = window?.Height ?? 0;
```

The service is optional, and the resolution members are default interface
members, so older hosts still compile and return false/0.

`IPerformanceSettings` controls the host frame cap and vsync:

```csharp
var performance = GameRoot.Instance.PerformanceSettings;
if (performance != null)
    performance.TargetFps = 144; // 0 = uncapped; NovaV2 defaults to 60
```

NovaV2 defaults to 60 FPS. `--max-fps <n>` overrides it at launch. XR
temporarily uncaps the loop so the headset owns pacing, then restores the
desktop cap when XR stops.

The UI design surface does not re-layout when the window changes.
`IUiPresentation` selects how it is mapped:

```csharp
using V12.Rendering;

GameRoot.Instance.UiPresentation?.ScaleMode = UiScaleMode.DesignSizeCentered;
```

- `Stretch` fills the window. This is the default and what the editor uses.
- `DesignSizeCentered` keeps the design resolution at native pixel size and
  centres it, with the window clear around it.
- `KeepAspect` and `KeepAspectCentered` scale uniformly while preserving the
  aspect ratio.

### Custom material shaders

`MaterialComponent.ShaderUri` compiles a registered V12 shader for that surface:

```csharp
element.AddComponent(new MaterialComponent
{
    ShaderUri = "shader://toon",
    AlbedoTexture = "textures/wood.png",
    Roughness = 0.2f,
});
```

Manifests are registered automatically from a project's `shaders` folder and
from a pak's assets. A shader that declares these uniforms gets the material
fields with no extra plumbing:

| Uniform | Source |
|---|---|
| `albedoTex`, `normalTex`, `metallicTex`, `roughnessTex`, `emissionTex`, `occlusionTex` | the matching material texture |
| `albedoColor` (also `tint`, `baseColor`) | R/G/B/A |
| `metallic`, `roughness`, `normalScale`, `alphaCutoff` | the matching field |
| `emission`, `emissionEnergy` | emission fields |
| `uvOffset`, `uvScale` | UV1 fields |

Other uniforms keep their shader defaults. A URI that is not registered logs a
warning and falls back to the built-in lit shader, so a missing manifest never
blanks a scene.

### Particles

`ParticleEmitterComponent` is simulation data for the renderer; the engine does
not step particles.

```csharp
var sparks = new Element("Sparks");
sparks.SetPosition(0f, 1f, 0f);
sparks.AddComponent(new ParticleEmitterComponent
{
    Amount = 48,
    Lifetime = 0.8f,
    SpeedMin = 1f,
    SpeedMax = 3f,
    SpreadAngle = 35f,
    Size = 0.08f,
    ColorR = 1f,
    ColorG = 0.6f,
    ColorB = 0.1f,
    Gravity = 9.81f,
});
```

`Emitting = false` stops emission without destroying the emitter; flip it back
to true to restart a one-shot burst. Backends that do not advertise
`RendererFeature.Particles` ignore the emitter.

### Skybox

Set the world's `EnvironmentComponent` to `BackgroundMode.Skybox` and point
`SkyboxPath` at an equirectangular panorama:

```csharp
environment.Mode = BackgroundMode.Skybox;
environment.SkyboxPath = "textures/sky.png";   // or v12://..., res://...
environment.SkyEnergy = 1f;                    // brighten a dim panorama
environment.SkyboxRotation = 90f;              // yaw in degrees
```

The host resolves and uploads the panorama once per path; a failed or empty path
falls back to the solid sky colour. It is a 2D image, not a mesh: a GLB skybox
(a sphere with the nebula baked on) has to be unpacked into its panorama first,
because a mesh shell only works while it is between the camera and the far clip
and drawn with both faces.

`SkyEnergy` scales the panorama (and the solid sky colour) and
`SkyboxRotation` rotates it around the world up axis, so the interesting part of
the image can be lined up with the view a game opens on. Both are captured from
the component every frame, so they are safe to animate.

### Static 3D models

Importing builds a tree of ordinary elements: the file's nodes become elements,
every mesh part becomes `StaticMesh` + `MeshRendererComponent` +
`MaterialComponent`, and the root carries a deletable `ModelInstance` metadata
component.

```csharp
var desk = new Element("Desk");
desk.SetPosition(3f, 0.575f, -3.6f);
desk.SetRotation(0f, -28f, 0f);
desk.AddComponent(new ScaleComponent(0.5f));
world.AddElement(desk);

ModelImporter.Import(desk, "v12://samples/Desk.glb");
```

The imported tree is scene content, so it saves and reloads normally; only the
source path, transforms and materials are written. Paths resolve through mounts,
so `v12://` URIs work for gamepak and sample content alike. See
[`MODEL_LOADING.md`](MODEL_LOADING.md) for materials from the file, embedded
textures, triplanar fallback and import conventions.

### Skinned and animated characters

The importer builds the rig and the skinned parts, and `V12.Skeletal` runs them:

```csharp
var character = new Element("Character");
character.SetPosition(0f, 0f, 0f);
world.AddElement(character);

// Adds SkeletalManagerComponent + SkeletalPlayerComponent on the root, then
// SkinnedMeshComponent + SkinnedMeshRendererComponent + MaterialComponent per part.
ModelImporter.Import(character, "v12://Assets/CesiumMan.glb");
```

Playback lives on the player, including time-based seeking:

```csharp
player.Play("Run", loop: true, blendTime: 0.25f);
player.Time = 0.75f;         // seek to 0.75 s
player.Speed = 0.5f;
player.Pause();
player.Resume();
```

The runtime backend (`ISkeletalAnimator`) is swappable by name; the default is
Prowl.Motion. Import is Assimp, shared with static models. See
[`ANIMATION.md`](ANIMATION.md) for the components, bone attachment and the full
asset model.

A character can also run with no clips at all. Add
`SkeletalProceduralLocomotionComponent` to the imported slot and the gait
generates walk, run and idle from the measured movement speed:

```csharp
character.AddComponent(new SkeletalProceduralLocomotionComponent
{
    WalkSpeed = 1.4f,
    RunSpeed = 3.2f,
});
```

It binds a humanoid rig by bone name, solves the legs and pelvis every frame and
registers as a `Procedural` pose stage, so IK can still layer arms on top. See
[`ANIMATION.md`](ANIMATION.md#procedural-locomotion-no-clips) and the
`ProceduralCharacter` sample.




## 11. Pitfalls

- Do not add a TransformComponent. It no longer exists.
- Do not use render delta in gameplay.
- Do not use `System.Random` for gameplay.
- Do not assume `Update(dt)` runs exactly once per rendered frame.
- Do not write quaternions in WorldML unless you are reading an old file.
- Do not add `[BsonIgnore]` to `SyncValue<T>` properties.
- Do not rely on structural changes made mid-tick being visible in the same tick.

## 12. Related docs

- [`CHANGELOG.md`](CHANGELOG.md)
- [`WORLDML.md`](WORLDML.md)
- [`CONTRACT_TIME_AND_CALENDARS.md`](CONTRACT_TIME_AND_CALENDARS.md)
- [`CONTRACT_BINDINGS_PACKAGE.md`](CONTRACT_BINDINGS_PACKAGE.md)
- [`../V12-Engine/Docs/SIMULATION_TIMING.md`](../V12-Engine/Docs/SIMULATION_TIMING.md)
- [`../V12-Engine/Docs/SYNC_VALUE_GUIDE.md`](../V12-Engine/Docs/SYNC_VALUE_GUIDE.md)
- [`../V12-Engine/Docs/WORLDML_BINDINGS.md`](../V12-Engine/Docs/WORLDML_BINDINGS.md)
- [`FEDERATED_INSTANCES.md`](FEDERATED_INSTANCES.md)
- [`SCENE_SWITCHING.md`](SCENE_SWITCHING.md)
