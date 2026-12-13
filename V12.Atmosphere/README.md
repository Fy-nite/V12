# V12.Atmosphere

One environment query for a whole game.

Any entity can ask **"what is the environment at this point?"** and get back a
single sample: fluid, pressure, oxygen, temperature, density and wind. Health,
suits, diving, flight, cabins, sound and weather all read that sample instead of
each simulating their own atmosphere. A missing module means a sensible default,
never a crash.

This package is the "environment sample" idea from `v12-ideas`, promoted to a
shippable module.

## Install

Reference the package from a game project:

```xml
<PackageReference Include="Finite.V12.Atmosphere" Version="1.0.0" />
```

`V12.Atmosphere` is an optional engine module, not part of the renderer. After a
restore, run `tools/sync-v12.ps1` so every renderer slot carries
`V12.Atmosphere.dll`, or add this to the game project to put the assembly inside
the pak:

```xml
<ItemGroup>
  <V12PakExtension Include="V12.Atmosphere" />
</ItemGroup>
```

WorldML resolves component types by scanning assemblies that are already
loaded, and a referenced package loads lazily. If the world uses Atmosphere
components, pin the package in the gamepak's static constructor before world
parsing:

```csharp
static MyGamepak()
{
    System.Reflection.Assembly.Load("V12.Atmosphere");
    _ = typeof(V12.Atmosphere.EnvironmentService);
}
```

The service creates itself the first time a component needs it, so there is no
service-registration hook to write. Hosts that prefer explicit setup can call
`EnvironmentRegistry.RegisterAll(root)` first.

## The sample

`EnvironmentSample` is a small immutable value type.

| Field | Meaning | Typical |
|---|---|---|
| `Fluid` | `Vacuum`, `Air`, `Water`, `Custom` | `Air` |
| `PressureKPa` | absolute pressure | 101.325 at sea level |
| `OxygenFraction` | 0..1 | 0.2095 |
| `TemperatureC` | degrees Celsius | 15 |
| `Density` | kg/m³ | 1.225 air, 1000 water |
| `Wind` | m/s vector | zero for profiles, compartments and vacuum; a volume may author a current |

Helpers:

| Member | Meaning |
|---|---|
| `OxygenPartialPressureKPa` | `PressureKPa * OxygenFraction` |
| `IsBreathable(minO2 = 16, minTotal = 50)` | enough oxygen *partial* pressure and total pressure |
| `IsVacuum` | vacuum fluid or under 0.1 kPa |
| `SoundSpeed` | ideal-gas speed in air and custom fluids, 1480 m/s water, 0 in vacuum |
| `WindSpeed` | magnitude of `Wind` |
| `Describe()` | `"vacuum"`, `"thin air"`, `"breathable air"`, `"water"` |
| `Lerp(a, b, t)` | blend two samples, e.g. a volume edge |

**Breathability is about partial pressure.** 21% oxygen at a third of an
atmosphere is thin air, not sea level. With the default thresholds on an
Earth-like curve, breathability runs out around 2.4 km and the air is vacuum
above roughly 59 km.

## Precedence

`EnvironmentService.Sample(worldPoint)` composes a priority stack:

1. **Sealed compartments** — an interior reports its own atmosphere. Default
   priority 100.
2. **Environment volumes** — water, gas pockets, smoke, artificial air. Default
   priority 10. Highest `Priority` wins; a partial edge weight blends into the
   next lower layer rather than always into the bare planet.
3. **Environment profile** — the nearest enabled planet atmosphere, sampled by
   altitude with an exponential pressure curve and a temperature lapse.
4. **Sea-level air** — the fallback when nothing is authored.

A volume's `BlendDistance` is a soft edge inside its surface. A pool inside a
room volume therefore blends into the room at its edge, not into the planet
atmosphere.

`SampleExcept(point, region)` ignores one region and composes everything else.
A sealed compartment uses it to equalise with whatever surrounds it, so a
submarine leaks toward the water it sits in and a room inside a room leaks
toward the outer room.

`SampleOutside(point)` ignores every region and returns only the planet profile
or the fallback. Use it for weather that should ignore a cabin, or when you
really want the bare planet layer.

## Components

All four are authorable from WorldML (pin the package in a gamepak, see Install)
and editable in the inspector.

### `EnvironmentProfileComponent`

A planet or level atmosphere. The element's world position is the body centre.

| Property | Default | Meaning |
|---|---|---|
| `Radius` | 2,400,000 m | surface radius; altitude = distance from centre − radius |
| `SeaLevelPressureKPa` | 101.325 | pressure at the surface |
| `SeaLevelDensity` | 1.225 | kg/m³ at the surface |
| `SeaLevelTemperatureC` | 15 | surface temperature |
| `ScaleHeight` | 8,500 m | altitude for pressure to fall by 1/e |
| `LapseRatePerKm` | 6.5 | temperature drop per km (clamped at −90 °C) |
| `OxygenFraction` | 0.2095 | oxygen share of the gas |
| `VacuumThresholdKPa` | 0.1 | below this the sample is vacuum |
| `Enabled` | true | |

Presets exist in code: `EnvironmentProfile.Earth`, `.EcoVRWorking`, `.Thin`.

### `EnvironmentVolumeComponent`

A box or sphere of a specific fluid, in the element's local space (rotation
included).

| Property | Default | Meaning |
|---|---|---|
| `Shape` | `Box` | `Box` or `Sphere` |
| `Width` / `Height` / `Depth` | 4 / 3 / 4 | box size |
| `Radius` | 2 | sphere radius |
| `BlendDistance` | 0.5 | metres of soft edge; 0 is a hard boundary. Clamped to the volume's half-thickness. |
| `Fluid` | `Water` | fluid type |
| `PressureKPa` | 101.325 | pressure inside |
| `OxygenFraction` | 0.2095 | oxygen inside |
| `TemperatureC` | 15 | temperature inside |
| `Density` | 1000 | kg/m³ |
| `Wind` | zero | vector, m/s |
| `Priority` | 10 | higher wins when volumes overlap |
| `Enabled` | true | |

Volumes are static: pressure does not rise with depth yet. Drive `PressureKPa`
from a script if you want a depth curve.

### `SealedCompartmentComponent`

A pressurised interior: cabin, cockpit, cargo hold, submarine or suit volume.

| Property | Default | Meaning |
|---|---|---|
| `Radius` | 3 m | interior test sphere |
| `VolumeM3` | 30 | interior volume; the gas leak uses a 30 m³ reference |
| `PressureKPa` | 101.325 | interior pressure |
| `OxygenFraction` | 0.2095 | interior oxygen |
| `TemperatureC` | 21 | interior temperature |
| `LeakRate` | 0 (1/s) | gas equalisation toward the outside; 0 is sealed |
| `TemperatureLeakRate` | 0 (1/s) | temperature equalisation; 0 holds the interior temperature |
| `Priority` | 100 | beats volumes by default |
| `Enabled` | true | |

Gas leak rates worth starting from:

| Situation | `LeakRate` |
|---|---|
| Sealed gas | 0 |
| Pinhole | 0.01 – 0.1 |
| Open hatch | 0.5 |
| Blown door | 2+ |

Gameplay hooks: `OpenLeak(rate, temperatureRate)`, `Seal()`,
`Repressurise(pressure, oxygen)`, `Heat(degreesC)` and `Cool(degreesC)`.

Each `Update` moves pressure and oxygen toward whatever surrounds the
compartment (`SampleExcept`, so water still counts) and temperature at
`TemperatureLeakRate`. A sealed compartment with `LeakRate = 0` and
`TemperatureLeakRate = 0` holds its pressure, oxygen and temperature on its own.

`OpenLeak(rate)` opens the gas and, when no temperature rate was authored,
derives a slower temperature exchange at one twentieth of the gas rate. Pass
`temperatureRate: 0` for a gas-only leak. `Seal()` closes both.

A heater or life-support script calls `Heat(rate * deltaTime)`; a sun or
day/night cycle can drive `EnvironmentProfileComponent.SeaLevelTemperatureC`
and a compartment with a non-zero `TemperatureLeakRate` follows it. This keeps
a sealed room comfortable and makes it possible to heat a leaking one.

```csharp
// A sun/day-night driver on the planet profile. A hull with
// TemperatureLeakRate > 0 follows it; the default 0 stays insulated.
profile.SeaLevelTemperatureC = 15f + 10f * MathF.Sin(dayPhase);

// A heater warms a sealed room without touching the outside.
compartment.Heat(heaterDegreesPerSecond * deltaTime);
```

### `EnvironmentProbeComponent`

Reads the sample at the element and exposes it as properties, for HUDs,
inspectors and Contract scripts.

| Property | Default | Meaning |
|---|---|---|
| `Enabled` | true | |
| `LogEverySeconds` | 0 | log the sample at this interval; 0 disables |

Read-only members: `PressureKPa`, `OxygenFraction`, `OxygenPartialKPa`,
`TemperatureC`, `Density`, `Wind`, `Fluid`, `Breathable`, `InVacuum`,
`DescriptionText`, and the raw `Sample`.

Put it on the player body (or a HUD anchor) and read the properties. No
atmosphere maths leaks into gameplay code. The probe runs on every peer
(`SimulationScope.Everywhere`), so a client HUD samples the remote world it
renders even when the player body is host-simulated.

## WorldML quick start

```xml
<World name="EnvironmentDemo">
  <!-- Planet: element position is the centre, Radius is the surface. -->
  <Element name="Planet">
    <Component type="TransformComponent" x="0" y="0" z="0" />
    <Component type="EnvironmentProfileComponent" Radius="2400000" />
  </Element>

  <!-- A pool with soft edges. -->
  <Element name="Pool">
    <Component type="TransformComponent" x="4" y="0" z="0" />
    <Component type="EnvironmentVolumeComponent" Shape="Box"
               Width="8" Height="3" Depth="8" BlendDistance="0.4"
               Fluid="Water" Density="1000" PressureKPa="120" TemperatureC="18" />
  </Element>

  <!-- A cabin, sealed until something opens it. -->
  <Element name="Cabin">
    <Component type="TransformComponent" x="0" y="2" z="-6" />
    <Component type="SealedCompartmentComponent" Radius="3" VolumeM3="30"
               LeakRate="0" />
  </Element>

  <!-- Read it. -->
  <Element name="PlayerBody">
    <Component type="EnvironmentProbeComponent" LogEverySeconds="2" />
  </Element>
</World>
```

In a packaged gamepak, pin `V12.Atmosphere` in the gamepak's static constructor
before this world is parsed (see Install). Otherwise the WorldML parser cannot
see the component types and silently drops them.

## Code

```csharp
using V12.Atmosphere;

var env = EnvironmentService.Ensure(root);
var sample = env.Sample(playerWorldPosition);

if (!sample.IsBreathable())
    health.DrainOxygen(sample.OxygenPartialPressureKPa);

// Drag and lift key off density and wind.
float drag = sample.Density * sample.WindSpeed * dragCoefficient;

// Sound is silent in vacuum, muffled in thin air.
if (sample.SoundSpeed <= 0f)
    audio.Mute();
```

Tuning numbers (Earth-like curve):

| Altitude | Pressure | O₂ partial | Feels like |
|---|---|---|---|
| 0 m | 101.3 kPa | 21.2 kPa | sea level |
| 2,400 m | 76.4 kPa | 16.0 kPa | breathability limit |
| 3,000 m | 71.2 kPa | 14.9 kPa | thin air, exertion |
| 8,500 m | 37.3 kPa | 7.8 kPa | one scale height |
| 59,000 m | ~0.1 kPa | ~0 | vacuum threshold |
| Water 1 m+ | as authored | — | liquid, 1000 kg/m³ |
| Space | 0 | 0 | vacuum, silent |

## Design notes

- **One truth, many consumers.** Atmosphere is a module. Health, flight, suits
  and weather subscribe to the sample; they do not depend on each other.
- **Air is a curve, not a fluid simulation.** That is the point: it is cheap and
  it covers altitude, pools, cabins and space.
- **Deterministic and local.** The sample is a pure function of current world
  state and a point. The service scans loaded worlds, including remote replicas
  on a client and paused preview worlds. Mutable fields (`PressureKPa`,
  `OxygenFraction`, `TemperatureC`, `LeakRate`, and the volume fields a game
  drives at runtime) are `[Sync]`, so clients compute from replicated state
  instead of streaming results. The probe itself runs everywhere.
- **The outside is just another sample.** Decompression, diving and altitude use
  the same comparison; `SampleExcept` is what lets a submerged compartment
  compare against the water rather than the bare planet.

## Deliberate limits

- Volumes are local-space box/sphere, not mesh-accurate. Mesh volumes need the
  flood-fill work from the `sealed-compartments` idea.
- One compartment is one node. A graph of linked compartments, panel strength
  and decompression push is not in this cut.
- Depth pressure in water is not automatic; set `PressureKPa` per volume or drive
  it from a script.
- Rotating planets and nested atmospheres are out of scope; gravity still comes
  from `V12.Gravity`.
- The service is world-agnostic: `Sample(point)` composes every loaded world at
  that coordinate. A game that simulates several worlds at once should keep
  their volumes/profile centres apart or query the service through a
  world-aware wrapper of its own.

## Extending

Any component can contribute a sample by implementing `IEnvironmentRegion`:

```csharp
public interface IEnvironmentRegion
{
    int Priority { get; }
    bool IsActive { get; }
    bool TrySample(Vector3 worldPoint, out EnvironmentSample sample, out float weight);
}
```

`weight` is 0..1 so the service can blend across a boundary. The service rescans
the world every 0.25 s and when elements are added or removed.

## Tests

`V12.Architecture.Tests/EnvironmentPackageTests.cs` covers the altitude curve,
vacuum falloff, partial-pressure breathability, the no-authored-world fallback,
volume override and edge blending, compartment override, leak and seal, remote
world sampling, probe scope, volume-scaled leaks, submerged compartments and
layered volume edges.

```powershell
dotnet test V12.Architecture.Tests -c Release --filter "FullyQualifiedName~EnvironmentPackageTests"
```

## Naming

The package is `V12.Atmosphere`, not `V12.Environment`. A namespace called
`V12.Environment` shadows `System.Environment` for any file inside a `V12.*`
namespace, which breaks `Environment.GetEnvironmentVariable(...)` throughout the
repo and in consuming games. `Atmosphere` has no such collision.
