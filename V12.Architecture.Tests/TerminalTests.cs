using System.Linq;
using V12.Basic.Launcher;
using V12.Basic.Variables;
using V12.Core;
using V12.Core.Core.Interfaces;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// TerminalComponent is the screen-side binding for ComputerComponent: state,
/// media, pak/world and Boot/Eject all flow through it.
/// </summary>
public sealed class TerminalTests
{
    private static (GameRoot Root, World World, Element Computer, SocketComponent Socket,
        ComputerComponent ComputerComponent, TerminalComponent Terminal, Element Media) CreateTerminal()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("TerminalWorld");

        var computerElement = new Element("Computer");
        world.AddElement(computerElement);

        var socket = new SocketComponent { SocketType = "Floppy" };
        var space = new DynamicVariableSpaceComponent { SpaceName = "Media", Namespace = "media" };
        var computer = new ComputerComponent { AutoBoot = false };
        var terminal = new TerminalComponent();

        computerElement.AddComponent(socket);
        computerElement.AddComponent(space);
        computerElement.AddComponent(computer);
        computerElement.AddComponent(terminal);

        var media = new Element("Floppy");
        media.AddComponent(new MediaItemComponent
        {
            MediaId = "scramble",
            Label = "SCRAMBLE",
            Pak = "Scramble-Studio",
            World = "MainPoint",
            LoreTitle = "Home",
        });
        media.AddComponent(new SocketableComponent { SocketType = "Floppy" });
        world.AddElement(media);

        return (root, world, computerElement, socket, computer, terminal, media);
    }

    [Fact]
    public void TerminalBindsStateMediaAndActions()
    {
        var (_, _, _, socket, _, terminal, media) = CreateTerminal();
        int changed = 0;
        terminal.Changed += _ => changed++;

        Assert.True(socket.TryInsert(media));

        Assert.Equal(ComputerBootState.Ready, terminal.State);
        Assert.Equal("Scramble-Studio", terminal.Pak);
        Assert.Equal("MainPoint", terminal.World);
        Assert.Equal("SCRAMBLE", terminal.MediaLabel);
        Assert.Contains("Ready", terminal.StatusText);
        Assert.Contains(terminal.Lines, line => line.Contains("Pak: Scramble-Studio"));
        Assert.True(changed > 0);

        terminal.Boot();

        Assert.Equal(ComputerBootState.Running, terminal.State);
        Assert.Equal("Eject", terminal.ActionLabel);
        Assert.Contains("Running", terminal.StatusText);

        Assert.True(terminal.Eject());

        Assert.Equal(ComputerBootState.Off, terminal.State);
        Assert.Null(terminal.Media);
        Assert.Equal("", terminal.Pak);
        Assert.Equal("", terminal.World);
        Assert.Equal("Boot", terminal.ActionLabel);
    }

    [Fact]
    public void TerminalFindsAComputerOnAChildElement()
    {
        var (_, _, computerElement, socket, _, _, media) = CreateTerminal();

        var screen = new Element("Screen");
        computerElement.AddChild(screen);
        var screenTerminal = new TerminalComponent();
        screen.AddComponent(screenTerminal);

        Assert.True(socket.TryInsert(media));
        Assert.Equal(ComputerBootState.Ready, screenTerminal.State);
        Assert.Equal("Scramble-Studio", screenTerminal.Pak);
    }
}
