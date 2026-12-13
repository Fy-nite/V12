using System;
using System.IO;
using System.Linq;
using System.Numerics;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Interfaces.Renderer;
using V12.WorldML;
using XRWhiteboard;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class WhiteboardTests
{
    [Fact]
    public void WorldRayMapsToBoardUv()
    {
        var setup = CreateBoard();

        Assert.True(setup.Board.TryMapRay(
            new Vector3(0f, 1.55f, 0f), -Vector3.UnitZ, out Vector2 center));
        Assert.Equal(0.5f, center.X, 3);
        Assert.Equal(0.5f, center.Y, 3);

        Assert.True(setup.Board.TryMapRay(
            new Vector3(0.9f, 1.55f, 0f), -Vector3.UnitZ, out Vector2 right));
        Assert.True(right.X > 0.7f);

        Assert.False(setup.Board.TryMapRay(
            new Vector3(4f, 1.55f, 0f), -Vector3.UnitZ, out _));
    }

    [Fact]
    public void DrawingAStrokeChangesPixels()
    {
        var setup = CreateBoard(width: 64, height: 64);
        setup.BoardComponent.Update(1f / 60f);

        var before = setup.Texture.Pixels.ToArray();
        setup.BoardComponent.DrawSegment(
            new Vector2(0.15f, 0.5f), 1f,
            new Vector2(0.85f, 0.5f), 1f,
            eraser: false);

        Assert.NotEqual(before, setup.Texture.Pixels);

        // The centre row must contain something darker than the paper.
        int row = 32;
        int offset = row * setup.Texture.RowPitch + 32 * 4;
        Assert.True(setup.Texture.Pixels[offset] < 245);
    }

    [Fact]
    public void ErasingRestoresThePaper()
    {
        var setup = CreateBoard(width: 256, height: 256);
        setup.BoardComponent.Update(1f / 60f);

        setup.BoardComponent.DrawSegment(
            new Vector2(0.2f, 0.5f), 1f,
            new Vector2(0.8f, 0.5f), 1f,
            eraser: false);

        int row = 128;
        int offset = row * setup.Texture.RowPitch + 128 * 4;
        Assert.True(setup.Texture.Pixels[offset] < 245);

        setup.BoardComponent.DrawSegment(
            new Vector2(0.2f, 0.5f), 1f,
            new Vector2(0.8f, 0.5f), 1f,
            eraser: true);

        Assert.True(setup.Texture.Pixels[offset] > 240,
            $"erased pixel still {setup.Texture.Pixels[offset]}");
    }

    [Fact]
    public void SavedStrokesRoundTripThroughWorldML()
    {
        var setup = CreateBoard();
        setup.BoardComponent.Update(1f / 60f);

        var strokeElement = new Element("Stroke_1") { Uid = Guid.NewGuid() };
        var stroke = new WhiteboardStrokeComponent { Uid = Guid.NewGuid(), R = 0.1f, G = 0.1f, B = 0.1f };
        stroke.SetPoints(new[]
        {
            new WhiteboardPoint(0.2f, 0.4f, 1f),
            new WhiteboardPoint(0.8f, 0.6f, 1f),
        });
        strokeElement.AddComponent(stroke);
        setup.Strokes.AddChild(strokeElement);

        string path = Path.Combine(Path.GetTempPath(), $"whiteboard-{Guid.NewGuid():N}.worldml");
        try
        {
            Assert.True(setup.BoardComponent.SaveWorldML(path));
            string xml = File.ReadAllText(path);
            Assert.Contains("WhiteboardStrokeComponent", xml);
            Assert.Contains("0.2,0.4,1", xml);

            setup.BoardComponent.ClearBoard();
            setup.Root.FixedUpdate(1f / 60f);
            Assert.Empty(setup.Strokes.Children);

            Assert.True(setup.BoardComponent.LoadWorldML(path));
            setup.Root.FixedUpdate(1f / 60f);
            setup.BoardComponent.Update(1f / 60f);

            var restored = setup.Strokes.Children
                .Select(child => child.GetComponent<WhiteboardStrokeComponent>())
                .FirstOrDefault(component => component is not null);

            Assert.NotNull(restored);
            Assert.Equal(2, restored!.PointCount);
            Assert.Equal(0.2f, restored.PointList[0].U, 3);
            Assert.Equal(0.6f, restored.PointList[1].V, 3);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void SampleWorld_WiresTheboardPenAndPlayer()
    {
        var path = Path.Combine(RepoRoot(), "V12-Samples", "XRWhiteboard", "Scenes", "Main.worldml");

        var root = new GameRoot();
        var contents = new WorldMLParser().ParseFile(path);
        var world = root.CreateWorld("XRWhiteboard");
        world.AddElement(contents);
        root.SelectWorld(world);

        var board = root.FindElement(world, element => element.Name == "Board");
        Assert.NotNull(board);
        Assert.NotNull(board!.GetComponent<RenderTextureComponent>()?.Texture);
        var boardComponent = board.GetComponent<WhiteboardBoardComponent>();
        Assert.NotNull(boardComponent);
        Assert.Equal(3.6f, boardComponent!.WorldWidth, 3);
        Assert.Equal(2f, boardComponent.WorldHeight, 3);
        Assert.NotNull(board.FindChildByName("Strokes"));

        var player = root.FindElement(world, element => element.Name == "Player");
        Assert.NotNull(player);
        Assert.NotNull(player!.GetComponent<PenInputComponent>());
        Assert.NotNull(player.GetComponent<WhiteboardControllerComponent>());
        Assert.NotNull(player.GetComponent<V12.Basic.Player.PlayerViewRigComponent>());
    }

    private static Setup CreateBoard(int width = 64, int height = 64)
    {
        var root = new GameRoot();
        var world = root.CreateWorld("Whiteboard");

        var board = new Element("Board")
        {
            LocalTransform = new TRS(new Vector3(0f, 1.55f, -2f)),
        };

        var renderTexture = new RenderTextureComponent
        {
            TextureName = "whiteboard",
            Width = width,
            Height = height,
        };
        board.AddComponent(renderTexture);

        var boardComponent = new WhiteboardBoardComponent
        {
            TextureName = "whiteboard",
            WorldWidth = 3.6f,
            WorldHeight = 2f,
        };
        board.AddComponent(boardComponent);

        var strokes = new Element("Strokes");
        board.AddChild(strokes);
        world.AddElement(board);
        root.SelectWorld(world);
        root.Initialize();

        Assert.NotNull(boardComponent.Texture);
        return new Setup(root, world, board, strokes, boardComponent, boardComponent.Texture!);
    }

    private sealed record Setup(
        GameRoot Root,
        World World,
        Element BoardElement,
        Element Strokes,
        WhiteboardBoardComponent BoardComponent,
        V12.Core.Rendering.RenderTexture Texture)
    {
        public WhiteboardBoardComponent Board => BoardComponent;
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
