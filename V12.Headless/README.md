# V12.Headless

A V12 host with no window, no renderer pipeline and no GPU. It loads a pak
through `V12.Host` and runs the same `GameRoot` the graphical renderers use, so
a world can be a dedicated server, a CI target or a load-test node.

It is installed as the `headless` renderer slot, which makes it selectable with
`-r headless` exactly like `-r novav2` or `-r rockstar`.

## Install and deploy

```powershell
# Build and install ~/.purr/renderers/headless/<rid>/
vcsdk sync --build-renderer headless --rid win-x64

# Package a game with it: the exe is renamed to the game and the pak sits beside it
vcsdk build V12-Samples/HelloMultiplayer -r headless
```

The packed game launches as a normal sibling-pak host:

```powershell
MyGame.exe --host --port 7777
MyGame.exe --join 127.0.0.1 --port 7777
```

Gameplay flags are not interpreted by the host. They pass through to
`GameRoot.LaunchArguments`, which is how every sample already reads `--host`,
`--port` and `--join`.

## Run from the monorepo

```powershell
dotnet run --project V12.Headless -c Debug -- \
  --pak V12-Samples/HelloMultiplayer/bin/HelloMultiplayer.v12pak \
  --host --port 7777

# CI: run 600 ticks and exit
dotnet run --project V12.Headless -c Debug -- \
  --pak MyGame.v12pak --ticks 600 --silent
```

## Options

| Option | Meaning |
|---|---|
| `--pak <file.v12pak>` | Explicit pak. A bare `MyGame.v12pak` positional also works. |
| `--world <name>` | Select a loaded world by name. |
| `--fps <n>` | Simulation ticks per second. Default 60. |
| `--ticks <n>` | Stop after n ticks. Runs unpaced, for CI. |
| `--seconds <n>` | Stop after n wall-clock seconds. |
| `--audio` | Start the audio backend. Off by default. |
| `--ui` | Lay out Paper UI. Off by default. |
| `--silent` | Suppress the console logger and banner. |
| `--xr off` | Accepted. `--xr on` is rejected. |

Without `--pak`, discovery is the normal host order: dev inbox, `game.json`,
then `<exe>.v12pak` beside the executable.

## What it does not do

- **No XR.** There is no tracking service and no stereo present target. Use
  NovaV2 for XR. Asking for `--xr on` fails with a clear message rather than
  starting a half-configured rig.
- **No presentation.** There is no `RenderPipeline`, so no frame is built,
  captured or read back. A renderer-neutral `GameRoot` is the whole point.
- **No audio or UI unless asked.** `--audio` and `--ui` exist for tests and
  headless tooling that needs Paper layout; a dedicated server normally wants
  neither.

## Tests

`V12.Architecture.Tests/HeadlessHostTests.cs` covers option parsing, pak
loading and the tick loop. `HeadlessConnectionTests.cs` uses
`HeadlessNetworkHarness` to run a headless server and real UDP clients over
loopback without a renderer.
