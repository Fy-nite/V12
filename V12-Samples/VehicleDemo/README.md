# Vehicle Demo

A dusk proving ground for `V12.Vehicle`: four cars built from presets, one
surface strip per grip type, a slalom, ramps and a driver seat the player rig
can enter and leave.

The cars are ordinary package objects. The demo never applies a force or moves
a wheel; it chooses a seat, resets the line and reads telemetry for the HUD.

## What is in the yard

| Car | Tire | Drivetrain | Layout | Feel |
|---|---|---|---|---|
| Sedan | street | street5 | RWD | predictable road car |
| Sport | sport | race6 | RWD | more grip, sharper turn-in |
| Drift | drift | street5 | RWD | low breakaway grip, big steering |
| Buggy | offroad | buggy4 | AWD | tall suspension, gravel and grass |

Surface strips on the asphalt:

- **Ice** on the right: very low friction, long slides.
- **Rubber** on the left: more grip than dry asphalt.
- **Concrete** at the far end: the ramps and the oil patch sit here.
- **Gravel** behind the start line: loose, high rolling resistance.
- **Oil** on the concrete: deliberately almost undriveable.

Each strip is a physics slab with a `SurfaceZoneComponent`. The wheel resolves
its grip from the tire preset and the surface of the body it raycasts, so the
same car changes character when it leaves the asphalt.

## Build

```powershell
dotnet build V12-Samples\VehicleDemo\VehicleDemo.csproj
dotnet build NovaV2\NovaV2.Host\NovaV2.Host.csproj
```

Rebuild the host after any change to `V12-Engine`, `V12.Basic`, `V12.Physics`
or `V12.Vehicle`. The host keeps its own copies of those assemblies, and a
gamepak loaded with `--game` resolves them from the host.

## Run

From the monorepo root:

```powershell
$godot = $env:GODOT_EXE
if (-not $godot) { $godot = $env:GODOT }
if (-not $godot) { $godot = (Get-Command godot -ErrorAction Stop).Source }
& $godot --path "NovaV2\NovaV2.Host" `
  --xr-mode off `
  -- --game "V12-Samples\VehicleDemo" --xr 0
```

`--xr-mode off` and `--xr 0` keep a desktop run flat even when a headset is
connected.

The world file is intentionally tiny. `Scenes/Main.worldml` only carries
`VehicleDemoBootstrap`; the scene is built in C# after the world is unlocked,
so adding root elements cannot fight the parser's read lock.

## Controls

On foot:

| Input | Action |
|---|---|
| `WASD` | walk |
| Mouse | look |
| Right mouse | capture the pointer |
| `F` | enter the nearest car |
| `T` | return every car to the line |
| `Backspace` | reset the player to spawn |

Seated:

| Input | Action |
|---|---|
| `W` / `S` | throttle / brake, then reverse at a stop |
| `A` / `D` | steer |
| `Space` | handbrake |
| `F` | leave the car |
| Mouse | look around from the seat |

The same actions are bound to a gamepad: left stick steer, triggers
throttle/brake, right shoulder or A handbrake, Y seat, D-pad up reset.

## Layout

| Path | Purpose |
|---|---|
| `VehicleDemoGamepack.cs` | Registers `BasicRegistry` and `VehicleRegistration`, sets earth gravity |
| `VehicleDemoBootstrap.cs` | Builds the yard once after the world parse |
| `VehicleDemoScene.cs` | Environment, surfaces, props, player, cars, HUD |
| `VehicleDemoController.cs` | Reset, HUD and the on-foot/driving state; seat entry is the package's `VehicleSeatController` |
| `Scenes/Main.worldml` | The bootstrap element |

The HUD is Paper labels on a screen-space overlay canvas. It shows speed, gear,
RPM, the surface under the grounded wheels and the seat prompt. The palette is
ink/moss/brass, matching the yard rather than a default UI kit.

## Multiplayer note

The sample is solo, but the package is wired for V12's simulating-user model.
`VehicleAuthorityComponent` claims a car when its driver seat is occupied on a
client, `VehicleComponent` runs only on the simulating peer, and
`VehicleVisualComponent` applies synced wheel pose on every follower. The
builder assigns the chassis a `Uid`, so a host-spawned car can be delegated.
Surface zones run on every peer, so grip stays correct on clients whose ground
bodies are kinematic followers. See [`Docs/VEHICLE.md`](../../Docs/VEHICLE.md#multiplayer-and-the-simulating-user).

## Tuning notes

- Each car's spring rate is set from its mass so the static sag is small. A
  spring that is too soft sits on the bump stops; too stiff skips over bumps.
- `TirePreset` on a wheel overrides the vehicle preset; leave it empty to
  inherit.
- `DriveShare` and `BrakeShare` are normalized across the wheels, so
  `0.25` on all four is AWD, or `0.5` on the two rear wheels is RWD.
- `AntiRollStiffness` is the quickest fix for a car that rolls too far; the
  Sport ships stiffer than the Sedan.
- `MaxSteerAngle` and `HighSpeedSteerAngle` are degrees. Steering automatically
  reduces toward the high-speed value as speed rises.
