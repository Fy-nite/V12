using System;
using System.IO;
using System.Linq;
using System.Numerics;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Persistence;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class WorldPersistenceTests
{
    [Fact]
    public void EncodeDecode_RoundTripsUidTreeAndComponents()
    {
        var root = new GameRoot();
        var world = new World("SaveTest");
        var parent = new Element("Parent")
        {
            Uid = Guid.NewGuid(),
            LocalTransform = new V12.Core.Interfaces.Renderer.TRS
            {
                Position = new Vector3(1, 2, 3),
            },
        };
        parent.AddComponent(new MeshComponent(MeshShape.Box, 2, 3, 4));
        parent.AddComponent(new MaterialComponent(0.2f, 0.4f, 0.6f, 1f, 0.1f, 0.7f));

        var child = new Element("Child") { Uid = Guid.NewGuid() };
        child.AddComponent(new PointLightComponent(1f, 0.5f, 0.25f, 8f, 2f));
        parent.AddChild(child);
        world.AddElement(parent);
        root.WorldManager.OpenWorld(world, focus: true);

        var state = root.CaptureWorldState(world);
        byte[] file = WorldStateSerializer.Encode(state);
        var decoded = WorldStateSerializer.Decode(file);

        Assert.Equal(WorldState.CurrentSchemaVersion, decoded.SchemaVersion);
        Assert.Equal(2, decoded.Elements.Count);
        Assert.Equal(parent.Uid, decoded.Elements[0].Uid);
        Assert.Equal(child.Uid, decoded.Elements[1].Uid);
        Assert.Equal(parent.Uid, decoded.Elements[1].ParentUid);
        Assert.Equal(2, decoded.Elements[0].Components.Count);

        // A fresh root makes the save create a new world rather than replace it.
        var restoredRoot = new GameRoot();
        var result = restoredRoot.RestoreWorldState(decoded, options: new WorldLoadOptions
        {
            Focus = false,
        });

        Assert.False(result.ReplacedExisting);
        Assert.Equal(2, result.ElementCount);
        Assert.Equal(parent.Uid, result.World.Root[0].Uid);
        Assert.Equal(child.Uid, result.World.Root[0].Children[0].Uid);
        Assert.NotNull(result.World.Root[0].GetComponent<MeshComponent>());
        Assert.NotNull(result.World.Root[0].Children[0].GetComponent<PointLightComponent>());
    }

    [Fact]
    public void SaveWorld_CompressesAndWritesAFile()
    {
        var root = new GameRoot();
        var world = new World("FileSave");
        var element = new Element("Box") { Uid = Guid.NewGuid() };
        element.AddComponent(new MeshComponent(MeshShape.Box, 1, 1, 1));
        world.AddElement(element);
        root.WorldManager.OpenWorld(world, focus: true);

        string path = Path.Combine(Path.GetTempPath(), $"v12-save-{Guid.NewGuid():N}.v12save");
        try
        {
            var result = root.SaveWorld(path, world);
            Assert.True(File.Exists(path));
            Assert.True(result.Bytes > 0);
            Assert.True(result.UncompressedBytes > 0);

            byte[] bytes = File.ReadAllBytes(path);
            Assert.Equal((byte)'V', bytes[0]);
            Assert.Equal((byte)'1', bytes[1]);
            Assert.Equal((byte)'2', bytes[2]);
            Assert.Equal((byte)'S', bytes[3]);

            var loaded = WorldStateSerializer.ReadFile(path);
            Assert.Single(loaded.Elements);
            Assert.Equal(element.Uid, loaded.Elements[0].Uid);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void RestoreIntoLiveWorld_PreservesLocalOnlySubtrees()
    {
        var root = new GameRoot();
        var world = new World("Live");
        var content = new Element("Content") { Uid = Guid.NewGuid() };
        content.AddComponent(new MeshComponent(MeshShape.Box, 1, 1, 1));
        world.AddElement(content);

        var player = new Element("Player") { Uid = Guid.NewGuid() };
        player.AddComponent(new NonPersistentComponent());
        world.AddElement(player);

        root.WorldManager.OpenWorld(world, focus: true);
        var state = root.CaptureWorldState(world);
        Assert.Single(state.Elements); // player is transient and is not saved

        var result = root.RestoreWorldState(state, target: world, options: new WorldLoadOptions
        {
            PreserveLocalOnly = true,
        });

        Assert.True(result.ReplacedExisting);
        Assert.Contains(world.Root, e => e.Name == "Player");
        Assert.Contains(world.Root, e => e.Name == "Content");
    }

    [Fact]
    public void Restore_RemapsLegacyCameraAndViewportIds()
    {
        var root = new GameRoot();
        var world = new World("Views");
        var camera = new Element("Camera") { Uid = Guid.NewGuid() };
        camera.AddComponent(new CameraComponent());
        world.AddElement(camera);

        var view = new Element("View") { Uid = Guid.NewGuid() };
        var viewComponent = new RenderViewComponent
        {
            CameraId = camera.Id,
            ViewportId = view.Id,
        };
        view.AddComponent(viewComponent);
        world.AddElement(view);

        root.WorldManager.OpenWorld(world, focus: true);
        var state = root.CaptureWorldState(world);

        var restoredRoot = new GameRoot();
        var result = restoredRoot.RestoreWorldState(state, options: new WorldLoadOptions
        {
            Focus = false,
        });

        var restoredView = result.World.Root.First(e => e.Name == "View")
            .GetComponent<RenderViewComponent>();
        var restoredCamera = result.World.Root.First(e => e.Name == "Camera");

        Assert.NotNull(restoredView);
        Assert.Equal(restoredCamera.Id, restoredView!.CameraId);
        Assert.Equal(restoredView.Owner!.Id, restoredView.ViewportId);
    }

    [Fact]
    public void ComponentSaveState_RoundTripsPhysicsVelocity()
    {
        var root = new GameRoot();
        var world = new World("Physics");
        var element = new Element("Crate") { Uid = Guid.NewGuid() };
        var body = new PhysicsBodyComponent();
        body.LinearVelocity = new Vector3(1, 2, 3);
        element.AddComponent(body);
        world.AddElement(element);
        root.WorldManager.OpenWorld(world, focus: true);

        var state = root.CaptureWorldState(world);
        var restoredRoot = new GameRoot();
        var result = restoredRoot.RestoreWorldState(state, options: new WorldLoadOptions
        {
            Focus = false,
        });

        var restored = result.World.Root[0].GetComponent<PhysicsBodyComponent>();
        Assert.NotNull(restored);
        Assert.Equal(new Vector3(1, 2, 3), restored!.LinearVelocity);
    }
}
