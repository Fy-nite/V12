# V12.MCP

Stdio MCP server that gives an MCP client live read and write access to a running
V12 game: inspect the scene tree, move things, change component values, attach
components, inject input.

> Full guide: [`Docs/MCP.md`](../Docs/MCP.md)

This project does **not** reference `V12-Engine`. It speaks HTTP or HTTPS to
[`V12.MCP.Probe`](../V12.MCP.Probe), a module the game loads only when launched
with `--mcp`. The engine stays free of transport and tooling code.

## Run

```powershell
dotnet build ..\V12.MCP.Probe
dotnet build .

# copy the probe next to the game
New-Item -ItemType Directory -Force <game>/modules
Copy-Item ..\V12.MCP.Probe\bin\Debug\net10.0\V12.MCP.Probe.dll <game>/modules/

NovaV2 --xr-mode off --mcp
```

A NovaV2 Debug build already embeds the probe, so this copy is only needed for a
release build or a different shell. A `modules/` copy wins when both exist.

Then point an MCP host at this project's DLL:

```jsonc
{
  "$schema": "https://opencode.ai/config.json",
  "mcp": {
    "servers": {
      "v12": {
        "type": "local",
        "command": ["dotnet", "<pathtomcpserver>/V12.MCP.dll"],
        "environment": {
          "V12_MCP_URL": "http://127.0.0.1:7420"
        }
      }
    }
  }
}
```

| Variable | Default |
|---|---|
| `V12_MCP_URL` | discovered from the handshake when exactly one matches; otherwise `http://127.0.0.1:7420` |
| `V12_MCP_TOKEN` | discovered from the handshake; required when there is no matching handshake |
| `V12_MCP_PID` | unset; choose one game when several are running |
| `V12_MCP_CERT` | discovered from the handshake; PEM path or PEM text |
| `V12_MCP_CERT_SHA256` | discovered from the handshake; explicit pin |

Without `--mcp-token`, the generated token, URL and TLS pin are in
`%TEMP%\v12-mcp\probe-<pid>.json`. If several live handshakes match, the server
starts anyway and every tool call lists the candidates so you can choose with
`V12_MCP_PID`. A network bind uses TLS automatically and the client pins the
probe's self-signed certificate. A probe on another machine has no local
handshake, so pass `V12_MCP_URL`, `V12_MCP_TOKEN` and `V12_MCP_CERT` (or
`V12_MCP_CERT_SHA256`) explicitly.

## Tools

Reads: `probe_status`, `list_worlds`, `list_modules`, `list_mods`, `get_tree`,
`get_element`, `find_elements`, `find_lights`, `get_journal`, `get_receipt`.

Writes: `set_transform`, `set_active`, `set_property`, `spawn_element`,
`despawn_element`, `attach_component`, `detach_component`, `send_input`,
`set_simulation`.

Inspector: `get_screenshot`, `pick_element`, `get_render_state`,
`get_performance`, `get_logs`, `get_timeline`, `watch_add`/`watch_list`/
`watch_read`/`watch_remove`, `snapshot_capture`/`snapshot_list`/
`snapshot_read`/`snapshot_remove`/`snapshot_diff`, `wait_for`, `step_ticks`,
`undo_change`/`revert_changes`/`export_changes`, and `create_bug_report`/
`get_bug_report`/`download_bug_report`/`list_bug_reports`.

Screenshot and applied render state need `IRenderCapture`/`IRendererInspection`;
NovaV2 implements both. Watches, diffs and bug bundles are served by the probe's
`/v1/inspector/*` routes, so the mobile inspector uses the same backend without
the MCP server in the middle.

Every write goes through the game's command queue and is applied on its own
thread at the next tick. A rejected write is returned as a tool error that names
the op, request id and reason. See [`Docs/MCP.md`](../Docs/MCP.md) for the tool
reference, recipes, security and troubleshooting.


