# V12.MCP.Probe

In-game half of V12 MCP. A loadable module that serves the engine's
`SceneIntrospection` surface over loopback HTTP, or HTTPS on a network bind, so
the MCP server (or `curl`) can read and edit a running game.

It is deliberately not referenced by the engine, NovaV2 or any game. A host
loads it from a modules folder only when asked, so a build that never passes
`--mcp` carries no probe code.

> Full guide: [`Docs/MCP.md`](../Docs/MCP.md)

## Load it

```powershell
dotnet build .
Copy-Item bin/Debug/net10.0/V12.MCP.Probe.dll <game>/modules/
NovaV2 --xr-mode off --mcp -- --mcp-port 7420
```

NovaV2 Debug builds embed this assembly, so a packaged run (Android, iOS, a
release-folder desktop build) can start it without a `modules/` folder at all. The
`--mcp*` switches are still the opt-in: an embedded copy stays inert otherwise.

Switches: `--mcp`, `--mcp-port`, `--mcp-bind`, `--mcp-token`, `--mcp-readonly`,
`--mcp-tls`, `--mcp-no-tls`, `--mcp-allow-insecure`,
`--mcp-snapshot-timeout-ms`, `--mcp-command-timeout-ms`.

A non-loopback bind enables TLS automatically with a per-process self-signed
certificate. The public certificate is written to the handshake file for client
pinning; plaintext on the network requires `--mcp-no-tls --mcp-allow-insecure`.

The URL, local URL, token and certificate pin are written to
`%TEMP%\v12-mcp\probe-<pid>.json` and printed to the log.

## Routes

`GET /v1/health` (no token), `/v1/worlds`, `/v1/modules`, `/v1/mods`,
`/v1/snapshot`, `/v1/element/{id}`, `/v1/journal`, `/v1/receipts/{id}`;
`POST /v1/commands`.

The mobile inspector lives under `/v1/inspector/*`:

- `GET screenshot`, `POST pick`, `GET renderstate/{id}`
- `GET performance?window=`, `GET logs`, `GET timeline?inputs=&raw=&inputDeadzone=`
- `POST/GET/DELETE watches`, `GET watches/{id}`
- `POST/GET/DELETE snapshots`, `GET snapshots/{name}`, `GET diff`
- `POST wait`, `POST step`
- `POST undo`, `POST revert`, `GET export`
- `POST bugreport`, `GET bugreport`, `GET bugreport/{id}`, `GET bugreport/{id}/download`

Screenshot and applied render state need `IRenderCapture`/`IRendererInspection`;
they return `501`/`rendererError` on a backend that does not implement them.
NovaV2 does, capturing the composed root viewport and reporting `blank` when the
frame is empty. `pick` excludes the active camera's player body and camera
element unless `includePlayerBody` is true. Timeline input is deadzoned and
deduplicated by default; bug reports include filtered inputs only when asked.
Watches, snapshots, sessions and bug reports are bounded in probe memory; bug
bundles are preview-first and token-redacted before storage.

Snapshots are compact: no derivable 4x4 matrix, no empty `uid`, and component
values are plain JSON when obvious (`"Shape": "Box"`, `"IsTrigger": false`), with
structured references/lists and the old `{kind, flag, number, text}` command
shape still accepted. A position-only spawn transform is normalized to identity
rotation and unit scale.

Reads are answered on the tick thread through
`SceneIntrospection.RequestSnapshotAsync`; writes go through the same command
queue the rest of the engine uses. A failed write returns a receipt with
`accepted:false` and an `error` naming the reason; a read-only rejection or a
missing receipt returns a JSON `error` directly.


