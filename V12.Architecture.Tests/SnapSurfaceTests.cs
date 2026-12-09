using System.Numerics;
using V12.Basic.Snapping;
using V12.Components;
using V12.Core;
using V12.Core.Interfaces.Renderer;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Snap surfaces pick the closest face, prefer the largest stable face when two
/// are equally close, and snap the support point to the grid. The object keeps
/// its yaw unless SnapRotation is explicitly on.
/// </summary>
public sealed class SnapSurfaceTests
{
    private static (GameRoot Root, World World, Element Surface) CreateSurface()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("SnapWorld");

        var surface = new Element("Desk");
        world.AddElement(surface);
        surface.AddComponent(new MeshComponent
        {
            Name = "Mesh",
            Shape = MeshShape.Box,
            Width = 2f,
            Height = 0.2f,
            Depth = 2f,
        });
        surface.AddComponent(new SnapSurfaceComponent
        {
            FaceNormal = Vector3.UnitY,
            GridX = 0.5f,
            GridY = 0.5f,
            MaxDistance = 2f,
            PreferLargestFace = true,
        });

        return (root, world, surface);
    }

    private static Element CreateItem(World world, Vector3 position, bool withSnapPoint = false)
    {
        var item = new Element("Print");
        item.LocalTransform = new TRS(position, Quaternion.Identity, Vector3.One);
        item.AddComponent(new MeshComponent
        {
            Name = "Mesh",
            Shape = MeshShape.Box,
            Width = 1f,
            Height = 1f,
            Depth = 1f,
        });

        if (withSnapPoint)
        {
            item.AddComponent(new SnapPointComponent
            {
                LocalPosition = new Vector3(0f, -0.5f, 0f),
                LocalNormal = -Vector3.UnitY,
            });
        }

        world.AddElement(item);
        return item;
    }

    [Fact]
    public void SnapSurfacePutsTheClosestFaceOnTheGrid()
    {
        var (_, world, _) = CreateSurface();
        var item = CreateItem(world, new Vector3(0.3f, 1f, 0.3f));

        Assert.True(SnapService.TrySnap(item, 5f));

        Assert.Equal(0.5f, item.LocalTransform.Position.X, 3);
        Assert.Equal(0.6f, item.LocalTransform.Position.Y, 3);
        Assert.Equal(0.5f, item.LocalTransform.Position.Z, 3);
    }

    [Fact]
    public void SnapPointOverridesTheAutomaticFace()
    {
        var (_, world, _) = CreateSurface();
        var item = CreateItem(world, new Vector3(0.3f, 1f, 0.3f), withSnapPoint: true);

        Assert.True(SnapService.TrySnap(item, 5f));

        Assert.Equal(0.5f, item.LocalTransform.Position.X, 3);
        Assert.Equal(0.6f, item.LocalTransform.Position.Y, 3);
        Assert.Equal(0.5f, item.LocalTransform.Position.Z, 3);
    }

    [Fact]
    public void SnapSurfaceRejectsTheBackSide()
    {
        var (_, world, _) = CreateSurface();
        var item = CreateItem(world, new Vector3(0f, -1f, 0f));

        Assert.False(SnapService.TrySnap(item, 5f));
    }
}
