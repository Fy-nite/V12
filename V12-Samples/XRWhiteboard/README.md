# XR Whiteboard

A wall-sized whiteboard you draw on with a mouse, a pen tablet, or an XR hand.
The surface is a CPU-written render texture on a world mesh, and every stroke is
a normal element carrying its points, so the board saves and loads as WorldML.

## What it does

- Draws into a `1600x900` `RenderTextureComponent` on the board face.
- Uses pen pressure, tilt, and the inverted eraser end through the engine's
  `PenInputComponent`.
- Works in desktop and XR:
  - desktop casts a ray from the current camera through the pointer,
  - XR casts from the right hand.
- Saves the strokes as `WhiteboardStrokeComponent` elements under the board's
  `Strokes` child. `F5` writes WorldML, `F9` reads it back and redraws the
  surface.
- The board fills most of a desktop view, so a tablet feels like a drawing
  surface rather than a tiny panel in a 3D room.

## Controls

| Action | Desktop | Pen tablet | XR |
|---|---|---|---|
| Draw | Left mouse | Tip | Right trigger |
| Erase | Right mouse | Inverted eraser end | Left trigger |
| Clear | `C` | `C` | left trigger + right trigger? use a keyboard while prototyping |
| Save board | `F5` | `F5` | keyboard |
| Load board | `F9` | `F9` | keyboard |
| Move | `WASD` | `WASD` | left stick |

Pointer capture is off in this sample (`PlayerViewRigComponent.CaptureToggle`),
so the pointer stays free for drawing. Mouse look is therefore not used; the
camera is positioned in front of the board.

## Pen tablets

The engine now carries pointer pressure, tilt, and inverted-pen state through
`InputSnapshot`. NovaV2 maps Godot's `InputEventMouseMotion.Pressure`,
`Tilt`, and `PenInverted` into it. `PenInputComponent` exposes the smoothed,
curved pressure to gameplay.

Tuning fields (inspector, WorldML, or MCP):

| Field | Meaning |
|---|---|
| `UsePenPressure` | Turn the tablet pressure off and report 1 for every device |
| `PressureMin` / `PressureMax` | Raw pressure range that maps to 0..1 |
| `PressureExponent` | Pressure curve, below 1 softer, above 1 firmer |
| `DeadZone` | Raw pressure below this reads as 0 |
| `Smoothing` | 0 is instant, 1 is very smoothed |

The Ugee tablet on the dev machine reports real pressure and tilt in Windows
Ink mode. If a tablet reports a constant pressure of 1, check the vendor driver:
many tablets have a "mouse mode" and a "Windows Ink" or "pen" mode, and only the
latter carries pressure. Run with `--input-debug` to log pressure changes.

## Saving

`WhiteboardBoardComponent.SavePath` is relative to the host user directory
(`.../Whiteboard/whiteboard.worldml`). An absolute path also works. The file is
ordinary WorldML and can be edited by hand:

```xml
<World name="Whiteboard">
  <Element name="Stroke_1" uid="...">
    <Component type="WhiteboardStrokeComponent"
               Points="0.21,0.44,1;0.28,0.46,0.72;..."
               R="0.08" G="0.09" B="0.11" Width="0.009" Eraser="False" />
  </Element>
</World>
```

Each point is `u,v,pressure` with UV normalised to the board. Loading replaces
the `Strokes` children and replays them into the texture, so pixels and saved
strokes stay in agreement.

## Build and run

```powershell
dotnet build V12-Samples/XRWhiteboard

# source run, useful while iterating on engine code
.\scripts\run-app.ps1 -App V12-Samples/XRWhiteboard -UseGame -Xr off

# pak run
vcsdk pack V12-Samples/XRWhiteboard --no-renderer
```

Add `--input-debug` to the host arguments when diagnosing a tablet driver.

## What is wired in the scene

- `Board` owns a `MeshComponent` box, an unlit `MaterialComponent` sampling
  `v12://RenderTextures/whiteboard`, a `RenderTextureComponent`, and the
  `WhiteboardBoardComponent`.
- `Board/Strokes` is the parent of every saved stroke element.
- `Player` carries `PlayerRigComponent`, `PlayerViewRigComponent`,
  `PenInputComponent`, and `WhiteboardControllerComponent`.
- `Player/DesktopCamera` is the desktop ray origin.
- `Player/XRRig/RightHand` is the XR ray origin.

## Limits

- One local board; strokes are elements but the sample does not start a
  multiplayer session. The stroke elements are ordinary persistent elements, so
  a networked whiteboard is mostly a matter of replicating them and giving each
  peer the same board.
- No undo yet. `C` clears everything.
- The board is a 3D surface, not a screen-space canvas. A full-screen 2D drawing
  mode can be added later by reusing the same controller and texture.
