using System;
using V12.Basic.Components;
using V12.Basic.Launcher;
using V12.Basic.Variables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The launcher replaces a media-reader component with a scoped dynamic
/// variable space: the drive sees the inserted item's values, the shelf does
/// not. These tests cover the space, the media provider, the socket and the
/// computer bridge without a renderer or a pak loader.
/// </summary>
public sealed class LauncherTests
{
    private static (GameRoot Root, World World) CreateWorld(string name = "LauncherWorld")
    {
        var root = new GameRoot();
        var world = root.CreateWorld(name);
        return (root, world);
    }

    private static Element CreateMedia(string name = "Floppy")
    {
        var media = new Element(name);
        media.AddComponent(new MediaItemComponent
        {
            Kind = MediaKind.Floppy,
            MediaId = "scramble",
            Label = "SCRAMBLE",
            Pak = "Scramble-Studio",
            World = "MainPoint",
            Series = "V12",
            Order = 1,
            LoreTitle = "Home",
        });
        media.AddComponent(new SocketableComponent { SocketType = "Floppy" });
        return media;
    }

    [Fact]
    public void SpaceReadsMediaOnlyInsideItsSubtree()
    {
        var (_, world) = CreateWorld();

        var drive = new Element("Drive");
        world.AddElement(drive);
        var space = new DynamicVariableSpaceComponent { SpaceName = "Media", Namespace = "media" };
        drive.AddComponent(space);

        var inserted = CreateMedia("Inserted");
        world.AddElement(inserted);
        drive.AddChild(inserted);

        var shelf = CreateMedia("Shelf");
        world.AddElement(shelf);

        Assert.True(space.TryGetString("pak", out string pak));
        Assert.Equal("Scramble-Studio", pak);

        Assert.True(space.TryGetString("media/world", out string targetWorld));
        Assert.Equal("MainPoint", targetWorld);

        Assert.False(space.TryGetString("other/pak", out _));
    }

    [Fact]
    public void DynamicVariableComponentExposesTypedValues()
    {
        var (_, world) = CreateWorld();
        var element = new Element("Variables");
        world.AddElement(element);
        var space = new DynamicVariableSpaceComponent { SpaceName = "Game", Namespace = "game" };
        element.AddComponent(space);
        element.AddComponent(new DynamicVariableComponent
        {
            VariableName = "score",
            Type = DynamicVariableType.Int,
            IntValue = 42,
        });

        Assert.True(space.TryGet("game/score", out var value));
        Assert.True(value.TryGetInt(out int score));
        Assert.Equal(42, score);
    }

    [Fact]
    public void SocketParentsAndEjectsAnItem()
    {
        var (_, world) = CreateWorld();
        var socketElement = new Element("ShelfSlot");
        world.AddElement(socketElement);
        var socket = new SocketComponent { SocketType = "Floppy" };
        socketElement.AddComponent(socket);

        var media = CreateMedia();
        world.AddElement(media);
        var original = media.LocalTransform;

        Assert.True(socket.TryInsert(media));
        Assert.Same(media, socket.Occupant);
        Assert.Same(socketElement, media.Parent);
        Assert.Equal(0f, media.LocalTransform.Position.X, 3);

        Assert.True(socket.TryEject());
        Assert.Null(socket.Occupant);
        Assert.Null(media.Parent);
        Assert.Contains(media, world.Root);
        Assert.Equal(original.Position, media.LocalTransform.Position);
    }

    [Fact]
    public void SocketRejectsTheWrongType()
    {
        var (_, world) = CreateWorld();
        var socketElement = new Element("CartridgeDrive");
        world.AddElement(socketElement);
        var socket = new SocketComponent { SocketType = "Cartridge" };
        socketElement.AddComponent(socket);

        var floppy = CreateMedia();
        world.AddElement(floppy);

        Assert.False(socket.TryInsert(floppy));
        Assert.Null(socket.Occupant);
    }

    [Fact]
    public void SocketSuspendsAndRestoresThePhysicsBody()
    {
        var (_, world) = CreateWorld();
        var socketElement = new Element("Drive");
        world.AddElement(socketElement);
        var socket = new SocketComponent { SocketType = "Floppy" };
        socketElement.AddComponent(socket);

        var media = CreateMedia();
        media.AddComponent(new PhysicsBodyComponent { BodyType = PhysicsBodyType.Dynamic });
        world.AddElement(media);
        var body = media.GetComponent<PhysicsBodyComponent>();

        Assert.True(socket.TryInsert(media));

        // The body stays on the element so the item remains collidable and
        // grabbable; only its simulation is suspended.
        Assert.NotNull(body);
        Assert.True(body!.IsSocketSuspended);
        Assert.Same(body, media.GetComponent<PhysicsBodyComponent>());

        Assert.True(socket.TryEject());
        Assert.False(body.IsSocketSuspended);
    }

    [Fact]
    public void ComputerReadsInsertedMediaAndBoots()
    {
        var (_, world) = CreateWorld();
        var pc = new Element("Computer");
        world.AddElement(pc);
        var socket = new SocketComponent { SocketType = "Floppy" };
        var space = new DynamicVariableSpaceComponent { SpaceName = "Media", Namespace = "media" };
        var computer = new ComputerComponent { AutoBoot = true };
        pc.AddComponent(socket);
        pc.AddComponent(space);
        pc.AddComponent(computer);

        string? bootedPak = null;
        string? bootedWorld = null;
        computer.BootRequested += (_, pak, targetWorld) =>
        {
            bootedPak = pak;
            bootedWorld = targetWorld;
        };

        var media = CreateMedia();
        world.AddElement(media);

        Assert.True(socket.TryInsert(media));
        Assert.Same(media, computer.InsertedMedia);
        Assert.Equal("Scramble-Studio", computer.BootPak);
        Assert.Equal("MainPoint", computer.BootWorld);
        Assert.Equal("Scramble-Studio", bootedPak);
        Assert.Equal("MainPoint", bootedWorld);
        Assert.Equal(ComputerBootState.Running, computer.State);
    }

    [Fact]
    public void ComputerEjectClearsTheMedia()
    {
        var (_, world) = CreateWorld();
        var pc = new Element("Computer");
        world.AddElement(pc);
        var socket = new SocketComponent { SocketType = "Floppy" };
        var space = new DynamicVariableSpaceComponent { SpaceName = "Media", Namespace = "media" };
        var computer = new ComputerComponent { AutoBoot = false };
        pc.AddComponent(socket);
        pc.AddComponent(space);
        pc.AddComponent(computer);

        var media = CreateMedia();
        world.AddElement(media);
        socket.TryInsert(media);

        Assert.True(computer.Eject());
        Assert.Null(computer.InsertedMedia);
        Assert.Equal("", computer.BootPak);
        Assert.Equal(ComputerBootState.Off, computer.State);
    }
}
