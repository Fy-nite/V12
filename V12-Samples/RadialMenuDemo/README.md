# RadialMenuDemo

A world-space demo for the reusable radial menu, with one pie wheel per side.

Two wheels are authored in `Scenes/Main.worldml` on world-space
`CanvasComponent`s. Each menu has no input code. A separate
`RadialMenuControllerComponent` on the same element adds a gamepad gesture:

- Hold **LB** to open the left (colour) wheel and aim it with the **left stick**.
- Hold **RB** to open the right (motion) wheel and aim it with the **right stick**.
- Release the bumper to confirm.
- Press **B** to cancel.
- A programmatic or pointer-opened menu confirms with **A**.

The demo opens both wheels once after a second so the layout is visible. Press
**B** to close them, then use **LB** / **RB** to try the real gesture. The HUD
buttons and the pie sectors are clickable, so the demo works without a controller.

## What it shows

Left wheel:

- **Amber / Mint / Sky** repaint the centre cube.

Right wheel:

- **Spin** toggles rotation.
- **Pulse** toggles the scale pulse.
- **Reset** restores the target.

The two add-ons differ only by `OpenButton` and `Stick`, so a game can reuse the
same menu driver for any number of wheels.

## Pie layout

`RadialMenuComponent` draws a ring of pills by default. Set `PieStyle = true` for
sectors, then tune:

- `PieSliceGapDegrees`: empty space between slices.
- `PieSliceCornerRadius`: rounding inside each slice; large values give pill caps.
- `PieInnerRadius` / `PieOuterRadius`: the hole and the rim.
- `PieLabelRadius`: how far the labels sit from the centre.
- `PieSelectedBorderColor` / `PieSelectedBorderWidth`: an outline drawn on
  top of the selected slice. Leave the colour empty to select with the fill
  alone, or make `PieSelectedColor` transparent to select with the outline only.

The same sectors are available as a standalone `PieMenuComponent` for charts and
other HUDs.

## Run it

From the repo root, with the Godot binary:

```powershell
cd NovaV2\NovaV2.Host
Godot_v4.8-beta3_mono_win64_console.exe --path . -- --game ..\..\V12-Samples\RadialMenuDemo
```

Or package it:

```powershell
vcsdk pack V12-Samples\RadialMenuDemo -o RadialMenuDemo.v12pak
```

## The split

`RadialMenuComponent` owns only items, selection, open state and the Paper tree.
`PieMenuComponent` owns the sector geometry. `RadialMenuControllerComponent` is
the optional pad driver and works with any `IRadialMenu` implementation. Remove
it and the same wheel still runs in a game from code or pointer input.
