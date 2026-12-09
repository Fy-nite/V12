using System.Numerics;
using V12.Basic.Components;
using V12.Basic.Grabbing;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The volume grabber shares one hold slot. Non-physics items parent under it;
/// a dynamic body is never parented, because the physics system assumes
/// simulated bodies are root-level.
/// </summary>
public sealed class GrabSphereTests
{
    private static (GameRoot Root, World World, Element Sphere) CreateSphere(
        GrabSphereComponent sphere,
        float radius = 2f)
    {
        var root = new GameRoot();
        var world = root.CreateWorld("GrabWorld");
        var element = new Element("Hand");
        world.AddElement(element);
        sphere.Radius = radius;
        element.AddComponent(sphere);
        return (root, world, element);
    }

    private static Element CreateItem(World world, Vector3 position, bool withBody = false)
    {
        var item = new Element("Item");
        item.LocalTransform = new TRS(position, Quaternion.Identity, Vector3.One);
        item.AddComponent(new GrabbableComponent());
        if (withBody)
            item.AddComponent(new PhysicsBodyComponent { BodyType = PhysicsBodyType.Dynamic });
        world.AddElement(item);
        return item;
    }

    [Fact]
    public void GrabSphereParentsAndReleasesStaticItems()
    {
        var sphere = new GrabSphereComponent { Mode = GrabMode.Parent };
        var (_, world, _) = CreateSphere(sphere);
        var item = CreateItem(world, new Vector3(0.5f, 0f, 0f));

        sphere.Update(0.1f);

        Assert.Equal(1, sphere.HeldCount);
        Assert.Same(sphere.Slot, item.Parent);
        Assert.True(item.GetComponent<GrabbableComponent>().IsHeld);

        sphere.ReleaseAll();

        Assert.Equal(0, sphere.HeldCount);
        Assert.Null(item.Parent);
        Assert.Contains(item, world.Root);
        Assert.False(item.GetComponent<GrabbableComponent>().IsHeld);
    }

    [Fact]
    public void GrabSphereRespectsMaxTargets()
    {
        var sphere = new GrabSphereComponent { Mode = GrabMode.Parent, MaxTargets = 1 };
        var (_, world, _) = CreateSphere(sphere);
        CreateItem(world, new Vector3(0.2f, 0f, 0f));
        CreateItem(world, new Vector3(-0.2f, 0f, 0f));

        sphere.Update(0.1f);

        Assert.Equal(1, sphere.HeldCount);
    }

    [Fact]
    public void GrabSphereDoesNotParentADynamicBodyWithoutABackendBody()
    {
        var sphere = new GrabSphereComponent { Mode = GrabMode.Parent };
        var (_, world, _) = CreateSphere(sphere);
        var item = CreateItem(world, new Vector3(0.2f, 0f, 0f), withBody: true);

        Assert.False(sphere.TryGrab(item));
        Assert.Equal(0, sphere.HeldCount);
        Assert.Null(item.Parent);
    }
}
