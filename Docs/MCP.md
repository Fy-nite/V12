# V12 MCP

V12 MCP gives an MCP client read and write access to a **running** V12 game.
Ask an agent what is in the scene, move an element, change a light, attach a
component or press a key, and it happens in the live process at the next tick.

Nothing is compiled into the game. The probe is a module the host loads only
when you ask for it, and the MCP server is a separate process your client
launches. The module system itself is documented in
[`MODULES.md`](MODULES.md).


we also use this for an upcoming mobile app built with V12 designed to allow developers to use their devices to look at their running games on mobile and console platforms. The `/v1/inspector/*` routes below are that app's backend: screenshots, tap-to-inspect, watches, performance, timeline, diff, wait/step, tweak sessions and bug bundles.

---

## How it fits together

```
MCP client (OpenCode, Claude, ...)
      │  stdio, JSON-RPC
      ▼
V12.MCP                    separate process, no engine reference
      │  HTTPS + bearer token (TLS on network binds, pinned cert)
      ▼
V12.MCP.Probe              loaded module inside the game process
      │  SceneIntrospection
      ▼
GameRoot                   commands queued, drained at the tick boundary
```

Three pieces, three jobs:

| Piece | Owns | Shipped with the game? |
|---|---|---|
| `V12.MCP.Probe` | transport, auth, live snapshot/command hop | a NovaV2 Debug build embeds it; a release build needs it copied into `modules/` |
| `V12.MCP` | MCP tools and JSON shaping | no, it is launched by the client |
| `SceneIntrospection` | the actual read/write surface on the engine | always (it is the engine) |

The engine and the renderer reference neither binary. NovaV2's app shell does
reference the probe, but only in Debug builds (step 2). A game launched without a
probe switch runs exactly as before, and a build that never ships the probe DLL
has no code path that can open a port.

### The threading contract

This is the part that makes it safe:

- **Writes are queued.** A command goes into a concurrent queue and is applied
  at the start of a fixed step, before any world ticks. The tree is never
  mutated from an HTTP thread.
- **Reads are queued too.** `RequestSnapshotAsync` is answered by the same
  drain, after the commands queued before it, so a write followed by a read
  always observes the write.
- **Paused games still drain.** `FixedUpdate` runs no steps while paused, so
  `GameRoot.Update` drains with `paused: true` instead. Editing works with the
  clock stopped.
- **Timeouts instead of hangs.** If the host stops ticking, a snapshot request
  fails with `TimeoutException` and a command call returns 504 rather than
  blocking forever.

Any number of threads can call in at once. Each snapshot request gets its own
sequence number and is built on the tick thread, so no caller ever touches a
live component.

---

## Quick start

### 1. Build

```powershell
dotnet build V12.MCP.Probe
dotnet build V12.MCP
```

### 2. Put the probe where the game can find it

```powershell
New-Item -ItemType Directory -Force <game>/modules
Copy-Item V12.MCP.Probe/bin/Debug/net10.0/V12.MCP.Probe.dll <game>/modules/
```

Only that one DLL is needed. `V12.dll` and the framework are already in the game
process; the loader skips anything already loaded by name, so copying the whole
build output there is also safe.

NovaV2 Debug builds carry the probe already: `Debug` and `ExportDebug` reference
`V12.MCP.Probe` and start it from the CLR, which is the only route that works
inside an APK (`System.IO` cannot see into a package, so there is no `modules/`
folder to copy into). A DLL in `modules/` still wins, so a desktop session can
test a newer probe without rebuilding the host. `ExportRelease` ships neither the
reference nor the code; build with `-p:V12EmbedMcpProbe=true` to include it in a
release binary.

### 3. Launch the game with the probe

```powershell
NovaV2 --xr-mode off --mcp -- --mcp-port 7420 --mcp-token dev
```

| Switch | Effect |
|---|---|
| `--mcp` | start the probe: `modules/V12.MCP.Probe.dll` if present, else the copy a Debug build embeds |
| `--module <dll>` | load any module assembly |
| `--modules <dir>` | load every module in a directory |
| `--mcp-port <n>` | listen port, default 7420; `0` picks a free one |
| `--mcp-bind <ip>` | default `127.0.0.1`; `0.0.0.0` exposes it to the network |
| `--mcp-readonly` | reject every write at the probe |
| `--mcp-token <t>` | fixed token; otherwise one is generated per launch |
| `--mcp-tls` | force TLS, even on loopback |
| `--mcp-no-tls` | disable TLS; a network bind also needs `--mcp-allow-insecure` |
| `--mcp-allow-insecure` | accept plaintext with `--mcp-no-tls` on a network bind, for a throwaway test |
| `--no-modules` | disable module loading, including `--mcp` |

TLS is on automatically for every non-loopback bind. The probe creates a
per-process self-signed certificate, puts the public half in the handshake file,
and refuses to start on a network bind if you disable TLS without
`--mcp-allow-insecure`. Loopback stays HTTP unless you pass `--mcp-tls`, so
existing local tooling keeps working.

Without `--mcp-token`, the generated token, URLs and pinning certificate are
written to `%TEMP%\v12-mcp\probe-<pid>.json`:

```json
{
  "url": "https://192.168.1.24:7420/",
  "localUrl": "https://127.0.0.1:7420/",
  "token": "…",
  "readOnly": false,
  "tls": true,
  "certificate": "-----BEGIN CERTIFICATE-----\n…",
  "certificateSha256": "…",
  "pid": 33164,
  "process": "NovaV2"
}
```

On Unix the handshake file is written mode `0600` and its directory `0700`.
On Windows it lives in the per-user temp directory.

### 4. Point the client at it

OpenCode (`opencode.jsonc`):

```jsonc
{
  "$schema": "https://opencode.ai/config.json",
  "mcp": {
    "servers": {
      "v12": {
        "type": "local",
        "command": ["dotnet", "D:/git/V12-Monorepo/V12.MCP/bin/Debug/net10.0/V12.MCP.dll"],
        "environment": {
          "V12_MCP_URL": "http://127.0.0.1:7420"
        }
      }
    }
  }
}
```

Any stdio MCP host works the same way: run `V12.MCP.dll` (or `V12.MCP.exe`) and
optionally give it a URL, token, PID or certificate.

| Variable | Default |
|---|---|
| `V12_MCP_URL` | discovered from the handshake when exactly one matches; otherwise `http://127.0.0.1:7420` |
| `V12_MCP_TOKEN` | discovered from the handshake; required when there is no matching handshake |
| `V12_MCP_PID` | unset; use it to choose one game when several are running |
| `V12_MCP_CERT` | discovered from the handshake; a PEM path or the PEM itself |
| `V12_MCP_CERT_SHA256` | discovered from the handshake; explicit certificate pin |

`V12.MCP` also accepts `--url`, `--token`, `--pid` and `--cert` directly.

### Choosing a running game

With no token, the client reads `%TEMP%\v12-mcp\probe-*.json`, ignores files
whose PID is gone or reused by a different process, and connects to the only
live probe. An explicit URL or PID narrows the search; an explicit
`V12_MCP_TOKEN` always wins and disables token discovery. If several probes
match, the server starts anyway and every tool call reports the candidate list
with their PIDs, so you can pick one with `V12_MCP_PID`.

If a game restarts and generates a new token, the first 401 makes the client
reread the handshake once and retry. A token you set explicitly is never
replaced.

TLS is pinned: the client trusts only the certificate hash in the handshake (or
`V12_MCP_CERT`/`V12_MCP_CERT_SHA256`), not an arbitrary self-signed certificate.
A network probe therefore needs no CA installation on the client. A probe on
another machine has no local handshake, so give the client the URL, token and
certificate explicitly.

---

## Probe HTTP API

Useful for debugging without an MCP client, and for scripts.

| Route | Purpose |
|---|---|
| `GET /v1/health` | liveness. **No token required**; exposes pid, port, read-only, TLS, world count, tick |
| `GET /v1/worlds` | world headers |
| `GET /v1/modules` | modules considered, with start state and rejection reasons |
| `GET /v1/mods` | mod paks considered, with load state and rejection reasons |
| `GET /v1/snapshot` | flat elements; `depth`, `limit`, `name`, `component`, `kind`, `active`, `components=false|types|true`, `full=true` |
| `GET /v1/element/{id}` | one element; `components=false` for a cheap read, `full=true` for the 4x4 matrix |
| `GET /v1/journal?take=n` | recent applied commands |
| `GET /v1/receipts/{requestId}` | result of one command |
| `POST /v1/commands` | apply one command, an array, or `{"commands":[…]}` |

Snapshots are compact by default: the derivable 4x4 `worldTransform` is omitted,
an empty `uid` is omitted (ordinary elements are addressed by `id`), and
`components=types` returns component identity without the property bags.
`full=true` adds the matrix; `components=true` adds the properties.

Component property values are plain JSON where the type is obvious:
`"Shape": "Box"`, `"IsTrigger": false`, `"Width": 1`, `"Texture": null`.
Vectors and quaternions stay objects (`{x,y,z}` / `{x,y,z,w}`), references use
`{"element": id}` or `{"component": id}`, collections use `{"list": count}`, and
colors use `{"color": "#AARRGGBB"}`. The probe still accepts the older
`{kind, flag, number, text}` value shape on commands, so existing clients keep
working.

Pinned elements show `uid=<guid>` in `get_tree` and `find_elements` output;
unpinned elements omit it. The raw element response still carries `uid` when it
is set.

`kind=light` matches every `*LightComponent`, so it finds
`GenericLightComponent`, `PointLightComponent` and `SpotLightComponent` without
knowing the concrete type. `kind=mesh` and `kind=camera` are also supported.

```powershell
$t = "dev"
curl.exe -H "Authorization: Bearer $t" http://127.0.0.1:7420/v1/health
curl.exe -H "Authorization: Bearer $t" "http://127.0.0.1:7420/v1/snapshot?depth=1&components=false"
```

A command and its receipt:

```json
{
  "requestId": "light-1",
  "op": "setProperty",
  "worldId": "8077ab29-4917-46cf-85f7-d291f80e047a",
  "targetId": 42,
  "componentType": "GenericLightComponent",
  "property": "Energy",
  "value": 4
}
```

```json
[
  {
    "requestId": "light-1",
    "op": "setProperty",
    "accepted": true,
    "appliedTick": 132,
    "previousValue": 1,
    "worldName": "Scene"
  }
]
```

The older `{ "kind": "float", "number": 4 }` value shape is still accepted.

Commands are idempotent by `requestId`: re-sending the same id returns the
original receipt instead of applying twice.

---

## Inspector API

`/v1/inspector/*` is the backend for the mobile inspector. Every route requires
the bearer token and is answered from the probe; renderer-specific work is
marshalled to the renderer's main thread.

### Screenshot and tap-to-inspect

| Route | Purpose |
|---|---|
| `GET /v1/inspector/screenshot?format=png\|raw&timeoutMs=5000` | current composed frame as base64 PNG (or RGBA8) |
| `POST /v1/inspector/pick` | cast a ray through a viewport pixel and return the nearest element |
| `GET /v1/inspector/renderstate/{id}` | V12 element beside the renderer's applied node, transform, mesh, material and shader |

Screenshot returns `{ success, format, width, height, blank, bytes, data }`.
`blank` is true when the sampled frame is uniform or fully transparent, which
usually means there is no presented frame rather than a useful screenshot.
NovaV2 captures the composed window (root viewport), not the UI-only present
target; a renderer without capture returns `501` with the reason.

The `get_screenshot` MCP tool turns the PNG into an MCP `image/png` content
block so image-capable clients render it directly. The text block beside it
reports dimensions, byte size and the blank warning. `format=raw` still returns
base64 RGBA8 in a text block for clients that need pixels.

Pick body:

```json
{ "x": 540, "y": 1200, "viewportId": 1, "screenWidth": 2424, "screenHeight": 1080 }
```

`x`/`y` are viewport pixels; `screenWidth`/`screenHeight` scale a screenshot
taken at a different surface size. The result is `{ hit, elementId, name,
worldId, distance, point, viewportId, excludedPlayerBody }` or `{ "hit":
false, excludedPlayerBody }`. The active camera's own player body and camera
element are excluded by default so a centre-screen tap does not return the
player; pass `"includePlayerBody": true` to pick them. Held or hand-attached
objects remain pickable. Picking uses `IViewportRegistry` and `SceneQuery`, so it
works without a renderer readback.

Render state returns `{ element, renderer, rendererError }`. `element` is the
normal compact V12 shape; `renderer` carries what Nova actually applied:

```json
{
  "elementId": 51,
  "backend": "NovaV2",
  "nodeName": "NovaV2Item_51_0",
  "nodePath": "/root/NovaV2Renderer/NovaV2Item_51_0",
  "visible": true,
  "transform": { "m11": 1, "m12": 0, "m13": 0, "m14": 0, "…": 0, "m44": 1 },
  "mesh": "Box",
  "material": "CrateMaterial",
  "shader": null,
  "materialValues": {
    "Type": "StandardMaterial3D",
    "AlbedoColor": "#…",
    "BlendMode": "Mix",
    "EmissionEnabled": "True",
    "Emission": "#ff00ff",
    "EmissionEnergy": "1",
    "EmissionOperator": "Add",
    "EmissionTexture": "res://textures/rainbow.png"
  }
}
```

Emission fields are always present on a standard material (`EmissionTexture` is
`"<none>"` when unset), so a rainbow/over-bright surface shows whether the
texture, tint, energy or operator is responsible. Custom shader materials list
their `Shader` path in both `shader` and `materialValues`.

### Performance

`GET /v1/inspector/performance?window=120` returns merged engine and host
metrics, plus rolling history:

| Field | Meaning |
|---|---|
| `frameCpuMs`, `frameWallMs`, `fps` | host frame CPU time, frame interval and instantaneous FPS |
| `updateMs`, `fixedUpdateMs` | engine `Update` and engine fixed-step average |
| `physicsMs` | host physics process time |
| `gpuMs` | renderer-reported GPU time, or null |
| `allocatedBytesPerFrame` | host managed allocation rate |
| `drawCalls`, `objects`, `videoMemoryBytes` | renderer counters |
| `managedBytes` | managed heap |
| `renderer` | backend name (`NovaV2`, …) |

The fields come from different clocks. `frameCpuMs` is the host's last frame CPU
time, while `fixedUpdateMs` is the engine's fixed-step average, so they are not
directly comparable and the probe names both in `sampling`. `engine` and `host`
repeat the raw snapshots side by side.

`history` samples the merged report every 500 ms in the background. Each series
(`frameCpuMs`, `fps`, `updateMs`, `fixedUpdateMs`, `physicsMs`, `gpuMs`,
`allocatedBytesPerFrame`, `drawCalls`) reports `{ samples, min, avg, max, worst }`
over the requested window (max 600 samples, five minutes), so a 145 FPS reading
and a 497 FPS spike show as a real distribution rather than two unrelated
numbers. `worst` is the minimum for FPS and the maximum for timings and counts.

### Logs and timeline

`GET /v1/inspector/logs?take=200&level=Information&sinceTick=0` returns recent
Serilog entries with tick, level, source, message and exception. Token values are
redacted.

`GET /v1/inspector/timeline?take=200&sinceTick=0&inputs=true&raw=false&inputDeadzone=0.2`
merges logs, input events and applied commands into one tick-ordered stream.
Each entry has `kind` (`log`, `input` or `command`) plus its own fields. Axis
input is filtered by default: values inside the deadzone are dropped, and
repeated near-identical values are collapsed, keeping one return-to-zero edge
after real travel. Set `raw=true` for every sample, `inputs=false` for logs and
commands only. The response's `inputs` block echoes the mode and deadzone.

### Watches

`POST /v1/inspector/watches`

```json
{
  "id": "crate-velocity",
  "elementId": 51,
  "componentType": "PhysicsBodyComponent",
  "property": "LinearVelocity",
  "intervalMs": 100,
  "capacity": 600
}
```

Use `path` instead of `componentType`/`property` for transform values:

`active`, `name`, `local.position.x|y|z`, `local.rotation.x|y|z|w`,
`local.scale.x|y|z`, `globalPosition.x|y|z|length`.

`GET /v1/inspector/watches` lists watches. `GET /v1/inspector/watches/{id}?take=200`
returns samples `{ tick, time, value, number, text }`; `number` is a graph-friendly
value (vector magnitude for vectors), `text` is a readable form. Remove with
`DELETE /v1/inspector/watches/{id}` or `POST …/{id}/remove` (the MCP client uses
POST).

### Snapshots and diff

| Route | Purpose |
|---|---|
| `POST /v1/inspector/snapshots` | capture `{ "name": "before" }` |
| `GET /v1/inspector/snapshots` | list saved snapshots |
| `GET /v1/inspector/snapshots/{name}` | read a compact scene |
| `DELETE /v1/inspector/snapshots/{name}` | delete (the MCP client uses `POST …/{name}/remove`) |
| `GET /v1/inspector/diff?from=before&to=after` | element/component/property diff |

The probe keeps the last 16 snapshots. Diff output contains `added`, `removed`
and `changed`; each change has a `path` (`active`, `local.position`,
`components/PhysicsBodyComponent/LinearVelocity`, …) and `from`/`to` values. That
is the "snapshot, reproduce, compare" workflow.

### Wait and step

`POST /v1/inspector/wait`

```json
{
  "timeoutMs": 10000,
  "intervalMs": 100,
  "condition": {
    "elementId": 51,
    "componentType": "PhysicsBodyComponent",
    "property": "LinearVelocity",
    "op": ">",
    "value": 0.5
  }
}
```

Supported conditions:

- property/path comparison with `==`, `!=`, `>`, `<`, `>=`, `<=`, `contains`
- `active`: wait for the active flag
- `nearElementId` + `distance`: wait until two elements are close enough
- no `value`: wait until the value is truthy

The response is `{ matched, tick, elapsedMs, value, number, text }`; timeout is a
normal `matched: false` result, not an error.

`POST /v1/inspector/step` with `{ "ticks": 10 }` asks the host to run exactly ten
fixed steps. It works while paused and is consumed on the host thread. The
response reports `requested`, `applied`, `tick`, `timedOut` and `elapsedMs`.

### Tweak sessions

| Route | Purpose |
|---|---|
| `POST /v1/inspector/undo` | undo one `requestId` |
| `POST /v1/inspector/revert` | revert reversible commands in reverse order |
| `GET /v1/inspector/export?sinceTick=&requestIds=` | export the commands that produced the state |

Undo uses the receipt's `previousValue`/`previousTransform`. It supports
`set_transform`, `set_active`, `set_property`, `spawn` and `attach_component`.
`revert` reports unsupported ops (`despawn`, `detach_component`, `reparent`,
`send_input`, pause/time scale) individually instead of pretending they were
reverted. Undo commands are tagged `mcp-undo` and are not exported or reverted
again. When a command omitted `worldId`, the applier writes the resolved world
id back onto the command, so exports and replays carry the real world instead of
an all-zero Guid.

### Bug report bundle

`POST /v1/inspector/bugreport`

```json
{
  "note": "crate falls through the bin",
  "screenshot": true,
  "logs": true,
  "inputs": false,
  "journal": true,
  "snapshot": true
}
```

The response is a preview only: id, creation/expiry time, section names and byte
sizes, total size and a download path. Payloads stay in probe memory until
`GET /v1/inspector/bugreport/{id}/download`. The bundle contains device details,
performance, logs, filtered inputs, journal, compact scene and an optional
PNG/RGBA screenshot. Inputs are off by default because raw axes made the bundle
dominate by size; when enabled they use the same deadzone/dedup filter as the
timeline (200 entries). The probe token is replaced with `[redacted]` before the
bundle is stored. Reports expire after 30 minutes; the last eight are kept. `GET
/v1/inspector/bugreport` lists previews.

### Renderer support

The generic inspector routes work with any renderer. Three optional contracts
add backend-specific data:

| Contract | File | Used for |
|---|---|---|
| `IRenderCapture` | `V12.Rendering/Inspection.cs` | screenshot PNG/RGBA |
| `IRendererInspection` | `V12.Rendering/Inspection.cs` | applied transform/material beside V12 |
| `IPerformanceStats` | `V12-Engine/Core/Diagnostics/PerformanceStats.cs` | frame/GPU/draw-call metrics |

The probe finds them on the `IViewportRegistry` service or in the engine
registry. NovaV2 implements all three; capture and inspection are marshalled to
the Godot main thread through `ProcessDebugRequests`. A renderer that does not
implement them returns a clear `501`/`rendererError` instead of pretending.

---

## Tools

### Reads

| Tool | Returns |
|---|---|
| `probe_status` | pid, port, read-only, TLS, world count, tick |
| `list_worlds` | world ids, names, authority, element counts |
| `list_modules` | modules, versions, start state, rejection reasons |
| `list_mods` | mod paks, versions, load state, rejection reasons |
| `get_tree` | indented tree, filterable by depth/name/component/kind |
| `get_element` | one element, every component and property; `full=true` adds the matrix |
| `find_elements` | compact matches by name/component/kind/active |
| `find_lights` | every element with a generic, point or spot light |
| `get_journal` | recent applied commands, with their payloads |
| `get_receipt` | result of one request id |

### Writes

Every write returns a receipt with `accepted`, `error`, `appliedTick`,
`previousValue` or `previousTransform`, and `createdId`. The MCP client turns a
receipt with `accepted: false` into a tool error that names the op, request id
and reason, and includes the full receipt.

`spawn_element` with only a position sends identity rotation and unit scale. The
engine also normalizes a partial spawn transform, so a missing scale can no
longer create an invisible zero-scale element, and the journal records the pose
that was actually applied. Commands that omit `worldId` resolve it from the
target element (or the focused world for spawn) and write the resolved id back
into the command, so journal entries and exports always identify the world that
changed.

| Tool | Notes |
|---|---|
| `set_transform` | omitted components keep their current value |
| `set_active` | show/hide; inactive elements are skipped by rendering |
| `set_property` | value inferred: bool, integer, float, `x,y,z`, else text |
| `spawn_element` | empty element, optional parent and position |
| `despawn_element` | removes the element and its subtree |
| `attach_component` | by type name |
| `detach_component` | by id or type name |
| `send_input` | injects through the real input service |
| `set_simulation` | pause and/or time scale |

### Inspector

These map to `/v1/inspector/*` and the mobile inspector. They are the same
building blocks: see the frame, tap an object, watch a value, compare snapshots,
wait/step, undo and package a bug report.

| Tool | Notes |
|---|---|
| `get_screenshot` | MCP `image/png` content block (or raw RGBA8 with `format=raw`); requires renderer capture |
| `pick_element` | tap-to-inspect at a viewport pixel; excludes the camera's own player body unless `includePlayerBody=true` |
| `get_render_state` | V12 element beside Nova's applied transform/material, including emission state, texture and operator |
| `get_performance` | frame, fixed-step, physics, GPU, allocation, draw-call and memory metrics, plus min/avg/max/worst history |
| `get_logs` | recent logs by level/tick, token-redacted |
| `get_timeline` | logs, inputs and commands merged by tick; inputs filtered by default |
| `watch_add` / `watch_list` / `watch_read` / `watch_remove` | sample a property or transform over time |
| `snapshot_capture` / `snapshot_list` / `snapshot_read` / `snapshot_remove` | named scene snapshots |
| `snapshot_diff` | added/removed/changed elements, transforms, components and properties |
| `wait_for` | property/path comparison or `nearElementId` + `distance` |
| `step_ticks` | advance exactly N fixed steps, works while paused |
| `undo_change` / `revert_changes` / `export_changes` | journal-backed tweak session |
| `create_bug_report` / `get_bug_report` / `download_bug_report` / `list_bug_reports` | preview-first redacted bundle |

`get_screenshot` and `get_render_state` return `501` or `renderer=null` with a
reason when the active backend does not implement capture/inspection. NovaV2
implements both.

`get_tree` returns text, not JSON, because a tree is what a model navigates:

```
world Scene  id=8077ab29-…  authority=Local  elements=3
  #1 Root
    #2 Lamp (1 comp)
    #3 Crate (2 comp) [inactive]
```

`get_element` returns JSON when you need the property bag. It is compact by
default; `full=true` adds `worldTransform` (the 4x4 matrix) and is only worth
requesting when a caller actually needs the matrix rather than `local` plus the
parent chain.

`find_lights` is the convenient filter for lighting work: it matches the whole
`*LightComponent` family instead of one concrete type name.

Snapshots always carry the local frame the renderer and physics use. When a
world has a non-zero floating origin, `get_element` also returns
`globalPosition` (double `Origin` plus local), and the world header carries
`origin`. Use `globalPosition` for gameplay coordinates and `local` for the
bubble the GPU and BEPU actually see.

---

## Recipes

**See what is actually in the scene**

> Use v12 get_tree with depth 3, then get_element on the two meshes you find.

**Tune a value without restarting**

> find_lights, then set_property Energy 4.5 on the one in the scene.

The receipt returns the previous value, so undo is another `set_property` with
that number.

**Reproduce an input bug**

> Pause the simulation, send_input buttonDown Jump, resume, then read get_journal.

`send_input` goes through `InputService`, so action maps, gameplay handlers and
script runtimes see it exactly like a real key. Tagged `Meta["source"] =
"introspection"` so handlers can tell it apart.

**Reproduce a session**

`get_journal` includes the command payloads. Re-post the entries in order with
fresh `requestId`s to replay the same edits. The deterministic fixed-step clock
makes input and edits repeatable.

**Spawn a marker, then clean up**

> spawn_element Marker at 0,2,0, then despawn_element it once you have checked the result.

**Tap an object and jump to its element**

> get_screenshot, tap the crate in the image, pick_element at that pixel, then get_element
> with the returned id and get_render_state to compare V12's material with Nova's applied material.

**Watch a brief state**

> watch_add elementId=51 path=active, play, then watch_read. Brief flips between true and
> false are kept in the sample ring instead of disappearing between one-off reads.

**Wait for the crate to enter the bin**

> wait_for elementId=<crate> nearElementId=<bin> distance=0.75 timeoutMs=15000, then
> get_timeline sinceTick=<the matched tick> to see the approach.

**What changed?**

> snapshot_capture before, reproduce the bug, snapshot_capture after, then snapshot_diff
> from=before to=after.

**Advance without waiting**

> step_ticks 10, then get_element or watch_read. Works while paused.

**Package a bug report**

> create_bug_report note="crate falls through" screenshot=true, inspect the preview sizes,
> then download_bug_report with the id. The bundle is redacted before it is stored.

### Verifying writes and receipts

Run this against a game started **without** `--mcp-readonly`:

1. `get_tree depth 2` and pick an element that is safe to move.
2. `set_transform` with a small position change, confirm the new position in
   `get_element`, then restore the `previousTransform` from the receipt.
3. `set_active targetId=<id> active=false`, then `get_receipt` with the
   `requestId` from the receipt array. The element disappears from the render
   path; set it back to `true`.
4. `set_property` with a harmless value (for a light, `Energy`), then use the
   `previousValue` in the receipt to restore it.
5. `attach_component` a type the element does not already have, then
   `detach_component` it by `componentId` from the receipt.
6. `spawn_element` a marker, confirm the `createdId`, then `despawn_element` it.
7. `set_simulation paused=true`, confirm the tick stops, then resume.
8. `send_input buttonDown Jump` and `send_input buttonUp Jump` while the
   simulation is running; the player should jump exactly like a real key.
9. `get_journal take=20` to confirm every command, actor and receipt is present.

The probe keeps the last 512 receipts. A missing id returns the receipt error
shown in the troubleshooting table rather than an empty response.

To verify read-only enforcement, restart with `--mcp-readonly` and repeat any write
step. The tool must return `403 ... read-only mode (--mcp-readonly)` and the
element must not change.

---

## Security

- Loopback by default. `--mcp-bind 0.0.0.0` is an explicit decision, not a default.
- A network bind uses TLS automatically. The probe refuses plaintext on a
  non-loopback address unless both `--mcp-no-tls` and `--mcp-allow-insecure` are
  passed.
- The TLS certificate is generated per process and public; the client pins its
  SHA-256 hash from the handshake file. There is no CA to install and no
  certificate warning to click through.
- A bearer token is required on every route except `/v1/health`, including on
  loopback. A local port is reachable by every process on the machine.
- Token comparison is fixed-time, so a local process cannot learn it byte by
  byte from response timing.
- `--mcp-readonly` is enforced by the probe, not just hidden from the tool list.
  The rejection says that is why the write failed.
- Writes to a `WorldAuthority.Remote` world are rejected by the engine.
- Tokens are per-process and regenerated each launch unless you pass one. A
  command-line `--mcp-token` is visible in the process list; prefer the
  generated token and the handshake file.
- Handshake files are per-user. On Unix they are mode `0600`; on Windows they sit
  in the per-user temp directory.
- Inspector routes use the same bearer token. Screenshots and render-state reads
  are read-only; watches/snapshots are bounded in probe memory.
- Logs are token-redacted. A bug report is preview-first: the probe stores the
  redacted bundle and returns only section sizes until an explicit download. It
  still contains scene data and device details, so download/share it deliberately.
- `probe_status` and `/v1/health` expose no scene data, only liveness.

### UIDs

`uid` is an optional authored identity, not an engine-assigned one. Elements
spawned at runtime (the sample's `Sun`, `Fill`, `Player`, `HudStatus` and
`WorkLight`, for example) intentionally have no UID and are addressed by their
numeric `id`. A pinned element keeps its UID across reloads and shows it as
`uid=<guid>` in `get_tree`/`find_elements`. The probe omits an empty `uid` from
shaped output instead of printing sixteen zero bytes for every loose prop.

---

## Extending

**A new tool** is one annotated method in `V12.MCP/Tools/`:

```csharp
[McpServerTool(Name = "get_camera"), Description("Current camera transform.")]
public static async Task<string> GetCamera(CancellationToken cancellationToken = default)
    => Wire.Pretty(await ProbeClient.Current.GetAsync("v1/camera", cancellationToken));
```

`WithToolsFromAssembly` picks it up; no registration list to update.

**A new probe route** is a branch in `ProbeServer.RouteAsync`. Keep the handler
on `ProbeClient`/`SceneIntrospection` and off live components.

**A new inspector route** is a branch in
`V12.MCP.Probe/Inspector/InspectorService.cs`. Renderer-specific work goes through
`IRenderCapture`/`IRendererInspection` and must be marshalled to the renderer's
main thread; never touch Godot objects from the probe's HTTP thread.

**A new command op** needs three edits: a value in `SceneOp`, a case in
`SceneCommandApplier.Apply`, and a tool in `WriteTools`. Commands must route
through `World`/`IWorldElement` entry points so `DirtyTracker` and replication
still see them.

---

## Troubleshooting

| Symptom | Cause |
|---|---|
| A probe switch was passed but `V12.MCP.Probe.dll` was not found | probe DLL not in `modules/`, and the build does not embed it (a release export) | use a Debug build, or `--module <path>` |
| `Started module` never appears in the log | module was not loaded; check the launch arguments |
| `No live V12 probe handshake matched ...` | no game is running with `--mcp`, or the probe is on another machine; set `V12_MCP_URL`, `V12_MCP_TOKEN` and `V12_MCP_CERT`/`V12_MCP_CERT_SHA256` |
| `More than one live V12 probe matched` | several games are running; pick one with `V12_MCP_PID` or `--pid` |
| `V12 probe returned 401` | the token is stale; clear `V12_MCP_TOKEN` so the client can reread the handshake, or use a fixed `--mcp-token` |
| `V12 probe returned 403 ... read-only` | the probe was started with `--mcp-readonly`; restart without it |
| `V12 probe returned 404 ... no receipt` | the id is wrong or the probe has already evicted that receipt (last 512) |
| `V12 probe returned 504` | the game stopped ticking; it is hung or the window is blocked |
| `screenshot returned 501` | the renderer has no `IRenderCapture` or no presented target; NovaV2 needs a presented UI/frame target |
| `renderstate` has `renderer: null` | the renderer has no `IRendererInspection`; NovaV2 implements it |
| `wait_for` returned `matched: false` | timeout; increase `timeoutMs`, check the element/property path, or use `nearElementId` |
| `step_ticks` returned `timedOut: true` | the host is not calling `Update`/ticking; step is consumed on the host thread |
| `get_bug_report`/download 404 | the report expired (30 min) or was evicted (last 8) |
| a watch has no samples | the game is not ticking or the element/property was not found |
| TLS handshake failure | the certificate changed (game restarted); clear a manually pinned `V12_MCP_CERT_SHA256` |
| `element … was not found` | wrong id or wrong world; re-read with `get_tree` |
| edit accepted but nothing changes | element inactive, or the component reads the value elsewhere; check `get_element` |

---

## Limits

- Screenshot and applied render state depend on optional renderer contracts.
  A headless backend returns `501`/`rendererError`; NovaV2 implements both.
- GPU time is only present when the host/renderer reports it. NovaV2 reports FPS,
  physics, draw calls, objects and video memory; GPU time is null.
- Watches, named snapshots and bug reports are in-memory and bounded: 2000 log
  entries, 16 snapshots, 8 bug reports with a 30-minute lifetime. The watch ring
  capacity is per watch (default 600 samples).
- Tweak-session undo is receipt-backed. `spawn`, `set_transform`, `set_active`,
  `set_property` and `attach_component` are reversible; `despawn`,
  `detach_component`, `reparent`, `send_input` and simulation controls are
  reported as unsupported rather than guessed.
- `spawn_element` creates empty elements; templates come later.
- No automated replay tool; the journal makes one trivial to build.
- The probe is not deployed by `vcsdk pack`. Copying it into `modules/` is manual
  on purpose, so a pak cannot opt a game into a debug port on its own. A NovaV2
  Debug build embeds it instead, and it still stays inert without a probe switch.
- One probe per process. Several games can run at once, each with its own port
  and handshake file.

---

## File map

| Path | Contents |
|---|---|
| `V12-Engine/Core/Introspection/` | snapshot DTOs, command queue, applier, journal |
| `V12-Engine/Core/Diagnostics/` | recent log sink, performance DTO/contract |
| `V12-Engine/Core/Modules/` | `IV12Module`, `ModuleHost` |
| `V12.Rendering/Inspection.cs` | `IRenderCapture`, `IRendererInspection`, `RendererElementState` |
| `V12.MCP.Probe/` | HTTP/HTTPS probe, options, module entry point |
| `V12.MCP.Probe/Inspector/` | watches, snapshots/diff, wait/step, sessions, bug reports |
| `V12.MCP/` | stdio MCP server, probe client, tools |
| `NovaV2/NovaV2.Shared/NovaV2Renderer.cs` | Nova capture, applied-state inspection, main-thread debug requests |
| `NovaV2/NovaV2.Host/NovaV2HostNode.cs` | host metrics, `IPerformanceStats`, debug request pump |
| `V12.Architecture.Tests/SceneIntrospectionTests.cs` | concurrency, ordering, paused drain, spawn normalization, fixed-step requests |
