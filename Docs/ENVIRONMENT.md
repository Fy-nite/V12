# Environment

`V12.Atmosphere` (`Finite.V12.Atmosphere`) answers one question for the whole
game:

> **What is the environment at this point?**

Health, suits, diving, flight, cabins, sound and weather all read that answer
instead of each simulating their own atmosphere. A missing module means a
sensible default, never a crash.

## The sample

`EnvironmentSample` is a small value type:

| Field | Meaning |
|---|---|
| `Fluid` | `Vacuum`, `Air`, `Water` or `Custom` |
| `PressureKPa` | absolute pressure (sea level air is 101.325) |
| `OxygenFraction` | 0..1 (Earth air is 0.2095) |
| `TemperatureC` | degrees Celsius |
| `Density` | kg/m³ (air ~1.225, water ~1000) |
| `Wind` | m/s vector (zero in liquids and vacuum) |

Helpers: `OxygenPartialPressureKPa`, `IsBreathable()`, `IsVacuum`,
`SoundSpeed`, `Describe()` and `EnvironmentSample.Lerp(a, b, t)` for blending.

Breathing is judged on **partial pressure**, not the raw fraction: 21% oxygen at
a third of an atmosphere is thin air.

## Precedence

`EnvironmentService.Sample(worldPoint)` composes, in order:

1. **Sealed compartments** (`SealedCompartmentComponent`) — an interior reports
   its own atmosphere, not the planet's.
2. **Environment volumes** (`EnvironmentVolumeComponent`) — water, gas pockets,
   smoke, artificial atmospheres. Higher `Priority` wins; edges blend over
   `BlendDistance`.
3. **Environment profile** (`EnvironmentProfileComponent`) — the nearest enabled
   planet atmosphere, sampled by altitude with an exponential pressure curve and
   a temperature lapse.
4. **Sea-level air** — the fallback when nothing is authored.

`SampleOutside(point)` skips regions. Use it when a compartment equalises with
the outside, or for weather that should ignore a cabin.

## Authoring in WorldML

```xml
<!-- The planet: element position is the centre, Radius is the surface. -->
<Element name="Planet">
  <Component type="TransformComponent" x="0" y="0" z="0" />
  <Component type="EnvironmentProfileComponent" Radius="2400000"
             SeaLevelPressureKPa="101.325" ScaleHeight="8500" />
</Element>

<!-- A pool: a box of water with soft edges. -->
<Element name="Pool">
  <Component type="TransformComponent" x="4" y="0" z="0" />
  <Component type="EnvironmentVolumeComponent" Shape="Box"
             Width="8" Height="3" Depth="8" BlendDistance="0.4"
             Fluid="Water" Density="1000" PressureKPa="120" TemperatureC="18" />
</Element>

<!-- A cabin: sealed until something opens it. -->
<Element name="Cabin">
  <Component type="TransformComponent" x="0" y="2" z="-6" />
  <Component type="SealedCompartmentComponent" Radius="3" VolumeM3="30"
             PressureKPa="101.325" OxygenFraction="0.2095" LeakRate="0" />
</Element>

<!-- Read it: on the player, a HUD anchor or a debug prop. -->
<Element name="PlayerBody">
  <Component type="EnvironmentProbeComponent" LogEverySeconds="2" />
</Element>
```

Add `V12.Atmosphere.dll` to the pak (reference `Finite.V12.Atmosphere` in the
project). The service is created lazily by the first component, so no gamepak
hook is required; hosts that like explicit setup can call
`EnvironmentRegistry.RegisterAll(root)`.

## Reading it from code

```csharp
var env = EnvironmentService.Ensure();
var sample = env.Sample(playerWorldPosition);

if (!sample.IsBreathable())
    health.DrainOxygen(sample);

float drag = sample.Density * sample.WindSpeed * dragCoefficient;
```

`EnvironmentProbeComponent` exposes the same values as properties
(`PressureKPa`, `OxygenPartialKPa`, `TemperatureC`, `Fluid`, `Breathable`,
`DescriptionText`, ...) so UI, Contract scripts and inspectors can read them
without touching the maths.

## Sealed compartments

`SealedCompartmentComponent` is the simple node model: an interior sphere, its
pressure/oxygen/temperature, and a `LeakRate` in 1/s.

- `LeakRate = 0` is perfectly sealed.
- A pinhole is ~0.01–0.1; a blown door is ~2.
- Each tick it equalises pressure, oxygen and (slower) temperature toward
  `SampleOutside`.

`OpenLeak(rate)`, `Seal()` and `Repressurise()` are the gameplay hooks. The full
design (a graph of nodes and links, flood-fill volumes, panel strength and
decompression push) builds on this component; see the `sealed-compartments`
idea for that scope.

## Deliberate limits

- Air is a curve, not a fluid simulation. That is the point: it is cheap and it
  covers altitude, pools, cabins and space.
- `EnvironmentProfileComponent` uses the element position as the body centre and
  an axis-aligned atmosphere. Rotating planets and nested moons are a later
  concern; gravity still comes from `V12.Gravity`.
- Volume containment is local-space box/sphere. Mesh-accurate volumes would need
  the flood-fill work from the sealed-compartments idea.
