# Environment

The environment sample ships as the **`V12.Atmosphere`** package
(`Finite.V12.Atmosphere`). Its documentation lives with the code so it cannot
drift:

- `V12.Atmosphere/README.md` — the full guide: sample fields, precedence,
  component reference, WorldML and code examples, leak tuning and limits.

Short version: `EnvironmentService.Sample(point)` composes sealed compartments,
then environment volumes, then the nearest planet profile, then sea-level air,
and returns one `EnvironmentSample` with fluid, pressure, oxygen, temperature,
density and wind. `EnvironmentProbeComponent` exposes that sample to HUDs,
inspectors and Contract scripts.

Components: `EnvironmentProfileComponent`, `EnvironmentVolumeComponent`,
`SealedCompartmentComponent`, `EnvironmentProbeComponent`.

The package is named `Atmosphere` rather than `Environment` because a namespace
called `V12.Environment` shadows `System.Environment` inside every `V12.*`
namespace.
