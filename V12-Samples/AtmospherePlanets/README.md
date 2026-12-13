# Atmosphere Planets

A two-world demo for `V12.Atmosphere`:

- **Terra** — 1,909,859 m radius, which is a 12,000 km circumference. Earth-like air, breathable near the surface.
- **Cinder** — a 600,000 m moon/Mars analogue, about 5,700 km from Terra's centre. Thin, cold, unbreathable air.

Both bodies carry an `EnvironmentProfileComponent`. The player carries one
`EnvironmentProbeComponent`, and the HUD shows what the service returns at the
player's current point. Flying from Terra to Cinder changes the sample from
breathable air, through thin high-altitude air, to vacuum, and back into thin
air at Cinder.

The planets are tessellated spheres, not `VoxelPlanetComponent`s. At 1,909 km
radius a full voxel planet would need billions of chunks and streaming/LOD; the
voxel package is intended for small moons, asteroids or local patches. The
atmosphere side is scale-independent — it only needs a body centre and an
altitude. Terra and Cinder use the SpaceFlight day maps for their surfaces; the
procedural palette in `PlanetSphereMesh` remains available through
`UseVertexColors` when a scene has no texture. Terra's map is offset half a turn
so the opening view lands on the Pacific/Americas rather than the brown
Asia/Africa landmass.

## Run

Build the sample and the host:

```powershell
dotnet build V12-Samples/AtmospherePlanets/AtmospherePlanets.csproj
dotnet build NovaV2/NovaV2.Host/NovaV2.Host.csproj
```

Run from the project folder (the host loads the sample assembly and
`Scenes/Main.worldml`):

```powershell
.\scripts\run-host.ps1 -Demo AtmospherePlanets -UseGame -Xr off
```

`-Xr off` keeps OpenXR from starting, like the other desktop samples.

If you launch through an installed renderer instead, make sure the renderer slot
has `V12.Atmosphere.dll`:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/sync-v12.ps1
```

The sample csproj also declares `<V12PakExtension Include="V12.Atmosphere" />`
so `vcsdk pack` can carry the module inside the pak.

## Controls

| Input | Action |
|---|---|
| Right mouse | Capture / release the pointer |
| Mouse | Look |
| `W A S D` | Fly |
| `Page Up` / `Page Down` | Up / down |
| `Shift` | Boost (8x) |
| Mouse wheel | Increase / decrease flight speed (2x per notch) |
| `R` | Toggle optional volumetric fog |
| `Esc` | Release the pointer (host) |

The flight controls come from the stock `PlayerComponent` (`IsFlying`,
`FlySpeed`, `SprintMultiplier`). `AtmosphereFlyController` only adds capture,
wheel-speed adjustment, HUD text and atmosphere-driven fog.

## What is in the scene

### Terra

```xml
<Component type="EnvironmentProfileComponent"
           Radius="1909859"
           SeaLevelPressureKPa="101.325"
           SeaLevelDensity="1.225"
           SeaLevelTemperatureC="15"
           ScaleHeight="8500"
           LapseRatePerKm="6.5"
           OxygenFraction="0.2095"
           VacuumThresholdKPa="0.1" />
```

The player starts 2,000 m above the surface. At that altitude the sample is
about 80 kPa with roughly 16.8 kPa O₂ partial pressure, which is just inside the
default `IsBreathable` thresholds. Climb past the ~2.4 km Earth-like limit and
the HUD switches to thin air; above roughly 59 km the sample is vacuum.

### Cinder

```xml
<Component type="EnvironmentProfileComponent"
           Radius="600000"
           SeaLevelPressureKPa="0.6"
           SeaLevelDensity="0.02"
           SeaLevelTemperatureC="-60"
           ScaleHeight="8000"
           LapseRatePerKm="3.0"
           OxygenFraction="0.001"
           VacuumThresholdKPa="0.1" />
```

This is a deliberate Mars-like profile: the HUD should show a low pressure, a
tiny oxygen fraction and a cold temperature, and `IsBreathable` should be false
everywhere.

## Atmosphere-driven fog

`EnvironmentComponent` is the renderer's fog source. `AtmosphereFlyController`
updates it from the current probe sample:

- in vacuum: fog density 0 and volumetric fog disabled
- in thin Mars air: faint ochre haze
- in breathable/water-bearing air: stronger blue/teal haze

Volumetric fog is optional and **off by default** so the planet day maps read
clearly at the edge of space. `R` toggles it at runtime; the lighter density and
length keep it from turning the whole scene into a flat fog colour. The
`EnvironmentComponent` is authored with volumetric fog off.

This is a demo approximation, not a volumetric atmosphere simulation: the
package returns one sample at the player, and the renderer applies one global
fog volume. A production game would blend fog per camera/planet and add a cloud
layer.

## Space backdrop

The environment uses the same equirectangular star panorama as the SpaceFlight
sample (`Assets/skybox_space.jpg`) through `EnvironmentComponent.SkyboxPath`.
The authored solid sky colour remains as the fallback, and `SkyEnergy` sets the
panorama brightness. Entering vacuum disables the fog, so the star field shows
through instead of the near-black fallback colour.

### Lighting

Three shadowless directional lights keep the near planet face readable: a warm
sun, a cool blue fill, and a neutral key parented to the player camera so it
follows wherever you look.

## Scale note

Terra's radius matches the requested 12,000 km circumference. Cinder is
moon-sized relative to it. The distance between them is compressed to about
5,700 km so the whole scene stays in a comfortable float32 bubble; a real-scale
solar system needs floating origin and separate world loading.

The camera clips from 10 m to 12,000 km (a ratio of 1.2 million). Keep the
far/near ratio below roughly 8.4 million (2^23): Godot builds the projection in
float32, and a larger ratio rounds `far - near` back to `far`. The far plane
then collapses to a zero normal and the light culler logs
`create_frustum_points` errors every frame. The scene fits both bodies inside a
clip range the projection can represent.

## Files

| File | Purpose |
|---|---|
| `Scenes/Main.worldml` | lights, planets, profiles, player, camera and HUD |
| `Assets/skybox_space.jpg` | shared SpaceFlight star panorama used as the space skybox |
| `Assets/2k_earth_daymap.jpg` | Terra surface texture (shared with SpaceFlight) |
| `Assets/2k_mars.jpg` | Cinder surface texture (shared with SpaceFlight) |
| `Scripts/PlanetSphereMesh.cs` | tessellated sphere with procedural vertex colours and optional day map |
| `Scripts/AtmosphereFlyController.cs` | PlayerComponent fly controls, wheel speed, fog, HUD |
| `Scripts/AtmospherePlanetsGamepack.cs` | pins `V12.Atmosphere` before WorldML parses |
