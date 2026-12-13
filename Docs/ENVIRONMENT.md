# Environment

The environment sample ships as the **`V12.Atmosphere`** package
(`Finite.V12.Atmosphere`). Its documentation lives with the code so it cannot
drift:

- `V12.Atmosphere/README.md` — the full guide: sample fields, precedence,
  component reference, WorldML and code examples, leak tuning and limits.

Short version: `EnvironmentService.Sample(point)` composes the containing
regions as a priority stack (sealed compartments, environment volumes, the
nearest planet profile, then sea-level air), and returns one
`EnvironmentSample` with fluid, pressure, oxygen, temperature, density and wind.
A partial volume edge blends into the next lower layer.
`SampleExcept(point, region)` ignores one region for a compartment equalising
with its surroundings; `SampleOutside(point)` ignores every region.
`EnvironmentProbeComponent` exposes the sample to HUDs, inspectors and Contract
scripts and runs on every peer.

Components: `EnvironmentProfileComponent`, `EnvironmentVolumeComponent`,
`SealedCompartmentComponent`, `EnvironmentProbeComponent`.

The package is named `Atmosphere` rather than `Environment` because a namespace
called `V12.Environment` shadows `System.Environment` inside every `V12.*`
namespace.
