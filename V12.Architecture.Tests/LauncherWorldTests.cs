using System;
using System.IO;
using System.Linq;
using V12.Basic;
using V12.Basic.Launcher;
using V12.Basic.Variables;
using V12.Core;
using V12.WorldML;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The launcher room is authored in WorldML. Loading it must wire the shelf
/// sockets, the computer/terminal and the codex, and LauncherStateComponent must
/// capture that room and restore it from JSON.
/// </summary>
public sealed class LauncherWorldTests
{
    [Fact]
    public void LauncherRoom_LoadsAndRoundTripsSaveState()
    {
        var root = new GameRoot();
        BasicRegistry.RegisterAll(root);

        var path = Path.Combine(
            RepoRoot(), "V12-Samples", "Launcher", "Scenes", "Launcher.worldml");
        var contents = new WorldMLParser().ParseFile(path);

        var world = new World("ScrambleLauncher");
        world.AddElement(contents);
        root.Worlds.Add(world);
        root.SelectWorld(world);

        // Let media publish, sockets auto-insert, and the computer/terminal/codex
        // resolve their neighbours. Two ticks cover authoring order where the
        // drive socket inserts after the computer first resolves.
        world.Update(0.6f);
        world.Update(0.6f);

        var shelf = root.FindElement(world, e => e.Name == "Shelf");
        Assert.NotNull(shelf);

        var slotA = root.FindElement(world, e => e.Name == "ShelfSlotA");
        var slotB = root.FindElement(world, e => e.Name == "ShelfSlotB");
        var slotC = root.FindElement(world, e => e.Name == "ShelfSlotC");
        Assert.NotNull(slotA);
        Assert.NotNull(slotB);
        Assert.NotNull(slotC);

        var socketA = slotA!.GetComponent<SocketComponent>();
        var socketB = slotB!.GetComponent<SocketComponent>();
        var socketC = slotC!.GetComponent<SocketComponent>();
        Assert.NotNull(socketA);
        Assert.NotNull(socketB);
        Assert.NotNull(socketC);
        Assert.Equal(3, shelf!.Children.Count(c => c.GetComponent<SocketComponent>() != null));

        var relicA = root.FindElement(world, e => e.Name == "RelicAlpha");
        var relicB = root.FindElement(world, e => e.Name == "RelicBeta");
        var relicC = root.FindElement(world, e => e.Name == "RelicGamma");
        Assert.NotNull(relicA);
        Assert.NotNull(relicB);
        Assert.NotNull(relicC);
        Assert.Same(relicA, socketA!.Occupant);
        Assert.Same(relicB, socketB!.Occupant);
        Assert.Same(relicC, socketC!.Occupant);

        var computerElement = root.FindElement(world, e => e.Name == "Computer");
        Assert.NotNull(computerElement);
        var computer = computerElement!.GetComponent<ComputerComponent>();
        var computerSocket = computerElement.GetComponent<SocketComponent>();
        var mediaSpace = computerElement.GetComponent<DynamicVariableSpaceComponent>();
        Assert.NotNull(computer);
        Assert.NotNull(computerSocket);
        Assert.NotNull(mediaSpace);
        Assert.Same(computerElement, computer!.Owner);
        Assert.Same(computerSocket, computer.Socket);
        Assert.Same(mediaSpace, computer.Space);
        Assert.True(computer.Power, "computer power should be on");

        var cart = root.FindElement(world, e => e.Name == "LauncherCart");
        Assert.NotNull(cart);
        Assert.Same(cart, computerSocket!.Occupant);
        Assert.Equal(ComputerBootState.Ready, computer.State);
        Assert.True(mediaSpace!.TryGetString("pak", out string spacePak),
            $"media space did not find pak; occupant={computerSocket.Occupant?.Name}, children={computerElement.Children.Count}");
        Assert.Equal("Scramble-Studio", spacePak);

        Assert.Equal("Scramble-Studio", computer.BootPak);
        Assert.Equal("MainPoint", computer.BootWorld);

        var screen = root.FindElement(world, e => e.Name == "Screen");
        Assert.NotNull(screen);
        var terminal = screen!.GetComponent<TerminalComponent>();
        Assert.NotNull(terminal);
        Assert.Same(computer, terminal!.Computer);
        Assert.Equal("launcher-cart", terminal.MediaId);
        Assert.Contains("Ready", terminal.StatusText);

        var codexElement = root.FindElement(world, e => e.Name == "Codex");
        Assert.NotNull(codexElement);
        var codex = codexElement!.GetComponent<CodexComponent>();
        Assert.NotNull(codex);
        Assert.True(codex!.Count >= 4, $"expected four catalog entries, got {codex.Count}");
        Assert.Equal("relic-alpha", codex.SelectedEntry?.MediaId);

        var stateElement = root.FindElement(world, e => e.Name == "LauncherState");
        Assert.NotNull(stateElement);
        var state = stateElement!.GetComponent<LauncherStateComponent>();
        Assert.NotNull(state);
        Assert.Equal("launcher", state!.SaveId);
        Assert.Equal("saves/launcher.json", state.SavePath);

        Assert.True(codex.Unlock("relic-alpha"));
        state.Capture();

        Assert.Contains(state.Slots, slot =>
            slot.SlotElementName == "ShelfSlotA" && slot.MediaId == "relic-alpha");
        Assert.Contains(state.Slots, slot =>
            slot.SlotElementName == "Computer" && slot.MediaId == "launcher-cart");
        Assert.Equal("launcher-cart", state.InsertedMediaId);
        Assert.Contains("relic-alpha", state.UnlockedMedia);
        Assert.Equal("ScrambleLauncher", state.CurrentWorld);

        string directory = Path.Combine(
            Path.GetTempPath(), "v12-launcher-room", Guid.NewGuid().ToString("N"));
        string file = Path.Combine(directory, "launcher.json");

        try
        {
            Assert.True(state.SaveToFile(file));

            Assert.True(socketA.TryEject());
            Assert.True(socketB.TryEject());
            Assert.True(socketC.TryEject());
            Assert.True(computerSocket.TryEject());
            codex.ImportUnlocked(Array.Empty<string>());

            Assert.Null(socketA.Occupant);
            Assert.Null(computerSocket.Occupant);
            Assert.False(codex.IsUnlocked("relic-alpha"));

            var loaded = new LauncherStateComponent();
            Assert.True(loaded.LoadFromFile(file));
            loaded.Restore();

            Assert.Same(relicA, socketA.Occupant);
            Assert.Same(relicB, socketB.Occupant);
            Assert.Same(relicC, socketC.Occupant);
            Assert.Same(cart, computerSocket.Occupant);
            Assert.Equal("Scramble-Studio", computer.BootPak);
            Assert.True(codex.IsUnlocked("relic-alpha"));
            Assert.Equal(state.SaveId, loaded.SaveId);
            Assert.Equal(state.CurrentWorld, loaded.CurrentWorld);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "V12-Monorepo.slnx")))
            directory = directory.Parent;

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not find the V12-Monorepo root.");
    }
}
