using V12.Basic.Launcher;
using V12.Basic.Variables;
using V12.Core;
using V12.Core.Core.Interfaces;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// LauncherState captures the physical room state (socket occupants, inserted
/// media, current world) and restores it by finding sockets and media by name
/// and id.
/// </summary>
public sealed class LauncherStateTests
{
    [Fact]
    public void CaptureAndRestoreSocketAndComputerState()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("LauncherWorld");

        var shelf = new Element("Shelf");
        world.AddElement(shelf);
        var shelfSocket = new SocketComponent { SocketType = "Floppy" };
        shelf.AddComponent(shelfSocket);

        var pc = new Element("Computer");
        world.AddElement(pc);
        var pcSocket = new SocketComponent { SocketType = "Floppy" };
        var space = new DynamicVariableSpaceComponent { SpaceName = "Media", Namespace = "media" };
        var computer = new ComputerComponent { AutoBoot = false };
        pc.AddComponent(pcSocket);
        pc.AddComponent(space);
        pc.AddComponent(computer);

        var shelfMedia = new Element("ShelfFloppy");
        shelfMedia.AddComponent(new MediaItemComponent
        {
            MediaId = "shelf-media",
            Label = "SHELF",
            Pak = "Scramble-Studio",
            World = "MainPoint",
        });
        shelfMedia.AddComponent(new SocketableComponent { SocketType = "Floppy" });
        world.AddElement(shelfMedia);

        var pcMedia = new Element("PcFloppy");
        pcMedia.AddComponent(new MediaItemComponent
        {
            MediaId = "pc-media",
            Label = "PC",
            Pak = "Sauna",
            World = "SaunaMain",
        });
        pcMedia.AddComponent(new SocketableComponent { SocketType = "Floppy" });
        world.AddElement(pcMedia);

        Assert.True(shelfSocket.TryInsert(shelfMedia));
        Assert.True(pcSocket.TryInsert(pcMedia));

        var state = new LauncherStateComponent();
        shelf.AddComponent(state);
        state.Capture();

        Assert.Contains(state.Slots, slot =>
            slot.SlotElementName == "Shelf" && slot.MediaId == "shelf-media");
        Assert.Contains(state.Slots, slot =>
            slot.SlotElementName == "Computer" && slot.MediaId == "pc-media");
        Assert.Equal("pc-media", state.InsertedMediaId);
        Assert.Equal("LauncherWorld", state.CurrentWorld);

        shelfSocket.TryEject();
        pcSocket.TryEject();

        Assert.Null(shelfSocket.Occupant);
        Assert.Null(pcSocket.Occupant);

        state.Restore();

        Assert.Same(shelfMedia, shelfSocket.Occupant);
        Assert.Same(pcMedia, pcSocket.Occupant);
    }

    [Fact]
    public void CaptureAndRestoreUseOwningWorldWhenAnotherWorldIsFocused()
    {
        var root = new GameRoot();
        var launcherWorld = root.CreateWorld("LauncherWorld");
        var otherWorld = root.CreateWorld("OtherWorld");

        var launcherShelf = new Element("LauncherShelf");
        launcherWorld.AddElement(launcherShelf);
        var launcherSocket = new SocketComponent { SocketType = "Floppy" };
        launcherShelf.AddComponent(launcherSocket);

        var otherShelf = new Element("OtherShelf");
        otherWorld.AddElement(otherShelf);
        var otherSocket = new SocketComponent { SocketType = "Floppy" };
        otherShelf.AddComponent(otherSocket);

        var launcherMedia = new Element("LauncherMedia");
        launcherMedia.AddComponent(new MediaItemComponent { MediaId = "launcher-media" });
        launcherMedia.AddComponent(new SocketableComponent { SocketType = "Floppy" });
        launcherWorld.AddElement(launcherMedia);

        var otherMedia = new Element("OtherMedia");
        otherMedia.AddComponent(new MediaItemComponent { MediaId = "other-media" });
        otherMedia.AddComponent(new SocketableComponent { SocketType = "Floppy" });
        otherWorld.AddElement(otherMedia);

        Assert.True(launcherSocket.TryInsert(launcherMedia));
        Assert.True(otherSocket.TryInsert(otherMedia));

        var state = new LauncherStateComponent();
        launcherShelf.AddComponent(state);

        // The other world is focused; capture must still read the launcher room.
        root.SelectWorld(otherWorld);
        state.Capture();

        Assert.Contains(state.Slots, slot =>
            slot.SlotElementName == "LauncherShelf" && slot.MediaId == "launcher-media");
        Assert.DoesNotContain(state.Slots, slot => slot.MediaId == "other-media");
        Assert.Equal("LauncherWorld", state.CurrentWorld);

        Assert.True(launcherSocket.TryEject());
        state.Restore();

        Assert.Same(launcherMedia, launcherSocket.Occupant);
        Assert.Same(otherMedia, otherSocket.Occupant);
    }
}
