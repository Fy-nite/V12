# V12.Simulation

Reusable simulation time for V12: a deterministic world clock, solar position
and a procedural sky dome (day gradient, sunset band, sun disc, stars and a
galaxy band). Any world can use it; nothing here is EcoVR-specific.

## Components

| Component | Scope | Role |
|---|---|---|
| `WorldClockComponent` | Simulator (default) | The world's single time source. Config: `DayLengthSeconds`, `StartHour`, `LatitudeDegrees`, `AxialTiltDegrees`, `StartDayOfYear`, `WorldTime` (`[Sync]`). The simulating peer advances `WorldTime`; every peer reads it. Hold `TimeWarpKey` (default `F12`) to run time at `TimeWarpMultiplier` (default 45x) until released. `Sample()` returns a `SolarSample` with local solar time, day number, day of year, sun direction, elevation, `Daylight` (0 night .. 1 day), `Twilight` and `StarAngleRadians`. |
| `SunLightComponent` | Everywhere | Put it on the same element as a `GenericLightComponent` (directional). Orients the light from the clock (local +Z toward the sun; the light shines along local -Z), drives energy/colour (white by day, warm and dim at the horizon) and the `EnvironmentComponent`'s ambient light. |
| `SkyDomeComponent` | Everywhere | Builds a camera-following, world-axis-aligned sphere (`SkyDomeMesh`, `LocalOnly` + `NonPersistent`) and feeds the embedded sky shader. Set `ShaderUri` to override the shader (default `shader://v12/sky`, registered automatically from the embedded GLSL). |

The clock is the only synced state (one `double` per tick). Sun and sky are
presentation and run on every peer. Hold `F12` (configurable via `TimeWarpKey`)
to fast-forward the clock by `TimeWarpMultiplier` (45x by default) while held:
a 24-minute day sweeps in about 32 seconds.

## Solar model

`SolarClock.Sample` is pure and deterministic: declination from axial tilt and
day of year (`doy - 80` = March equinox), hour angle from local solar time,
rotated into the observer's horizon frame (+X east, +Y zenith, -Z north). The
default world uses a 24-minute day (1440 s), 09:00 start, latitude 35 deg N,
23.44 deg axial tilt and day 172 (northern summer solstice). For real time set
`DayLengthSeconds="86400"`.

## Sky shader material contract

`SkyDomeComponent` maps the clock and authored colours onto the standard
`MaterialComponent` fields the renderer forwards to custom shaders:

| Uniform | Source | Meaning |
|---|---|---|
| `tint.rgb` | `HorizonR/G/B` | horizon colour (linear) |
| `emission.rgb` | sun colour | white by day, warm at the sunset |
| `emissionEnergy` | exposure | day/night sky exposure |
| `roughness` | clock `Twilight` | sunset band strength at the horizon |
| `metallic` | `1 - Daylight` | star visibility |
| `uvOffset.xy` | sun direction | azimuth, elevation (radians) |
| `uvScale.xy` | clock / latitude | star rotation about the pole, pole elevation |

The sky shader (`Shaders/sky.glsl`) is embedded in the assembly and registered
as `shader://v12/sky` on first attach. Its stars twinkle with `TIME`; stars and
the Milky Way rotate with `StarAngleRadians` around the celestial pole. The
galaxy uses rotated 3D gradient-noise octaves (no value-noise cells) with warm
amber core, rose dust lanes and teal/blue outer haze; stars carry blue-white and
warm amber tints. The dome mesh defaults to 64 x 128 segments and draws with
`depthWrite` off so a far 80 km dome cannot fight the depth buffer.

## Usage

```xml
<Element name="WorldClock">
  <Component type="WorldClockComponent" DayLengthSeconds="1440" StartHour="9"
             LatitudeDegrees="35" AxialTiltDegrees="23.44" StartDayOfYear="172" />
</Element>
<Element name="Sun">
  <Component type="GenericLightComponent" Type="Directional" />
  <Component type="SunLightComponent" ClockName="WorldClock" EnvironmentName="Environment" />
</Element>
<Element name="Sky">
  <Component type="SkyDomeComponent" ClockName="WorldClock" DomeElementName="SkyDome" />
</Element>
```

Pin the assembly and components in a gamepak's static entry point (the WorldML
parser discovers types in loaded assemblies):

```csharp
Assembly.Load("V12.Simulation");
_ = typeof(WorldClockComponent);
_ = typeof(SunLightComponent);
_ = typeof(SkyDomeComponent);
```

## Notes

- `LocalOnly + NonPersistent` runtime elements are not saved or replicated.
- Chain `World.RebaseOrigin` calls from a `FloatingOriginComponent` or a game
  bubble. `V12.Skeletal` / `V12.Avatar` procedural animation and render
  interpolation already handle the shift.
- Keep the dome radius well inside the camera far clip and the camera near plane
  large enough for depth precision (e.g. near 0.1, dome 80 km, far 500 km). A
  900 km dome with near 0.05 clips to the clear colour around the view centre
  on a 24-bit depth buffer.
