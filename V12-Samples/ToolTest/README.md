# ToolTest

A desktop scene for the tool stack, with nothing in the way: a player tree, a
laser, the `world-editor` tool, three raycast buttons and a handful of static
targets to edit.

```
vcsdk build   # or run the sample through the host
```

Right-click captures the mouse. Escape releases it.

| Input | Action |
|---|---|
| Left mouse | Tool primary (`ToolComponent`) |
| Right mouse | Tool secondary / capture the pointer |
| `E` | Tool use (undo in the world editor) |
| `R` | Press a button under the crosshair (`ButtonSystem`) |
| `F` | Toggle the laser beam |
| `1` .. `8` | Select / Move / Rotate / Scale / Spawn / Inspect / Delete / Paint |
| `WASD`, `Space` | Walk and jump |

## What it is testing

- **The player tree.** The body element carries `PlayerRigComponent`,
  `PlayerViewRigComponent` (`ChildrenFollow="True"`), the laser and the tool;
  `DesktopCamera` is a child. The rig, aim, and camera all resolve from that one
  element.
- **Aim through the rig.** `ButtonSystem` and `PickupSystem` no longer ask the
  legacy `PlayerComponent` for a ray. They ask `PlayerRigComponent`, and
  `ToolAim` resolves the camera (or hand) from the player subtree. Pressing a
  button here exercises that path end to end.
- **The laser and tools.** `LaserComponent` casts the shared ray and
  `ToolComponent` feeds its hit to the world editor. Mode switches are driven by
  `ToolTestController`, which also writes the HUD.
- **Static props.** Targets are static bodies so select, move, rotate, scale,
  paint and delete act on stable elements. Spawn drops a new static box where the
  crosshair hits the floor.

## Reading the HUD

`MODE <name>` is the active editor mode. `EventLabel` shows the last thing that
happened: a mode change, a beam toggle, or which button was pressed.

## Files

- `Scenes/Main.worldml` - the scene and the player tree.
- `Scripts/ToolTestController.cs` - mode keys, button callbacks, HUD.
- `Scripts/ToolTestGamePack.cs` - registers `BasicRegistry` and pins the types
  the scene names.
