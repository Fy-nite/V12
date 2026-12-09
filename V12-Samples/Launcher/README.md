# Launcher sample

`Scenes/Launcher.worldml` is the authored Scramble launcher room:

- three shelf sockets holding relic cartridges;
- a computer with a drive socket, a `DynamicVariableSpaceComponent` scoped to
  `media`, and a `TerminalComponent` screen;
- a `CodexComponent` bound to the shared `MediaCatalog`;
- a `LauncherStateComponent` that captures the room and persists it as JSON.

The room is content, not a separate game. Load it with the normal WorldML path:

```csharp
var contents = new WorldMLParser().ParseFile("Scenes/Launcher.worldml");
var world = new World("ScrambleLauncher");
world.AddElement(contents);
root.Worlds.Add(world);
root.SelectWorld(world);
```

`ComputerComponent.AutoBoot` is off so the host decides when a boot runs.
`ComputerComponent.BootRequested` carries the pak/world pair; the host performs
the actual switch.

`V12.Architecture.Tests/LauncherWorldTests.cs` loads the scene, lets the room
wire itself, captures the state, saves it, ejects everything, and restores the
save.
