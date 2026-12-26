using System;
using System.Linq;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Networking;
using V12.Core.Systems;
using V12.Physics;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Element destruction and replication lifecycle: destroying an element tears
/// down its subtree's components and backend resources, while plain removal
/// stays non-destructive for reparenting.
/// </summary>
public sealed class ElementReplicationLifecycleTests
{
    [Fact]
    public void DestroyElement_Root_DetachesSubtreeAndReleasesPhysicsAndSync()
    {
        var root = new GameRoot();
        using var physics = new PhysicsService { AutoStep = false, Gravity = System.Numerics.Vector3.Zero };
        physics.Initialize(root);
        root.Registry.Register("Physics", physics);
        var system = new PhysicsLocomotionSystem(root);
        system.Initialize(root);
        var world = root.WorldManager.OpenWorld(new World("DestroyRoot"), focus: true).World;

        var survivor = new Element("Survivor");
        AddBody(survivor);
        var survivorProbe = new LifecycleProbe();
        survivor.AddComponent(survivorProbe);
        var survivorSync = new SyncValue<float>(UniqueSyncKey(), 1f, markDirtyInitially: false);
        survivor.AddComponent(new SyncProbe { Value = survivorSync });
        world.AddElement(survivor);

        var doomed = new Element("Doomed");
        var doomedProbe = new LifecycleProbe();
        doomed.AddComponent(doomedProbe);
        var child = new Element("Child");
        var childProbe = new LifecycleProbe();
        child.AddComponent(childProbe);
        var childSync = new SyncValue<float>(UniqueSyncKey(), 2f, markDirtyInitially: false);
        child.AddComponent(new SyncProbe { Value = childSync });
        AddBody(child);
        doomed.AddChild(child);
        world.AddElement(doomed);

        system.Update(1f / 60f);
        Assert.NotNull(child.GetComponent<PhysicsBodyComponent>()!.Body);
        Assert.Equal(2, physics.BodyCount);
        Assert.True(SyncRegistry.Default.TryGet(childSync.Key, out _));

        Assert.True(world.DestroyElement(doomed));

        Assert.Equal(1, doomedProbe.Detached);
        Assert.Equal(1, doomedProbe.Destroyed);
        Assert.Equal(1, childProbe.Detached);
        Assert.Equal(1, childProbe.Destroyed);
        Assert.Null(child.GetComponent<PhysicsBodyComponent>()!.Body);
        Assert.Equal(1, physics.BodyCount);
        Assert.False(SyncRegistry.Default.TryGet(childSync.Key, out _));
        Assert.True(SyncRegistry.Default.TryGet(survivorSync.Key, out _));
        Assert.DoesNotContain(doomed, world.Root);
        Assert.Null(world.FindElementById(doomed.Id));
        Assert.Null(world.FindElementById(child.Id));
        Assert.Equal(0, survivorProbe.Detached);
        Assert.Equal(0, survivorProbe.Destroyed);
        Assert.NotNull(survivor.GetComponent<PhysicsBodyComponent>()!.Body);
    }

    [Fact]
    public void DestroyElement_Nested_DetachesSubtreeOnlyAndRemovesFromParent()
    {
        var root = new GameRoot();
        var world = root.WorldManager.OpenWorld(new World("DestroyNested"), focus: true).World;
        var parent = new Element("Parent");
        var parentProbe = new LifecycleProbe();
        parent.AddComponent(parentProbe);
        var target = new Element("Target");
        var targetProbe = new LifecycleProbe();
        target.AddComponent(targetProbe);
        var grandchild = new Element("Grandchild");
        var grandchildProbe = new LifecycleProbe();
        grandchild.AddComponent(grandchildProbe);
        target.AddChild(grandchild);
        var sibling = new Element("Sibling");
        var siblingProbe = new LifecycleProbe();
        sibling.AddComponent(siblingProbe);
        parent.AddChild(target);
        parent.AddChild(sibling);
        world.AddElement(parent);

        Assert.True(world.DestroyElement(target));

        Assert.Equal(1, targetProbe.Detached);
        Assert.Equal(1, targetProbe.Destroyed);
        Assert.Equal(1, grandchildProbe.Detached);
        Assert.Equal(1, grandchildProbe.Destroyed);
        Assert.Equal(0, parentProbe.Detached);
        Assert.Equal(0, parentProbe.Destroyed);
        Assert.Equal(0, siblingProbe.Detached);
        Assert.Equal(0, siblingProbe.Destroyed);
        Assert.Null(target.Parent);
        Assert.DoesNotContain(target, parent.Children);
        Assert.Contains(sibling, parent.Children);
        Assert.Contains(parent, world.Root);
        Assert.Same(parent, world.FindElementById(parent.Id));
        Assert.Null(world.FindElementById(target.Id));
        Assert.Null(world.FindElementById(grandchild.Id));
    }

    [Fact]
    public void RemoveChild_DoesNotDetachComponents()
    {
        var root = new GameRoot();
        var world = root.WorldManager.OpenWorld(new World("ReparentSafe"), focus: true).World;
        var parent = new Element("Parent");
        var target = new Element("Target");
        var targetProbe = new LifecycleProbe();
        target.AddComponent(targetProbe);
        parent.AddChild(target);
        world.AddElement(parent);

        parent.RemoveChild(target);

        Assert.Equal(0, targetProbe.Detached);
        Assert.Equal(0, targetProbe.Destroyed);
        Assert.NotNull(targetProbe.Owner);
    }

    private static void AddBody(Element element)
    {
        element.AddComponent(new PhysicsBodyComponent());
        element.AddComponent(new ColliderComponent(MeshShape.Box, 1f, 1f, 1f));
    }

    private static string UniqueSyncKey() => $"test/lifecycle/{Guid.NewGuid():N}";

    private sealed class LifecycleProbe : ComponentBase
    {
        public int Detached;
        public int Destroyed;

        public override void OnDetach(IWorldElement worldElement)
        {
            Detached++;
            base.OnDetach(worldElement);
        }

        public override void OnDestroy()
        {
            Destroyed++;
            base.OnDestroy();
        }
    }

    private sealed class SyncProbe : ComponentBase
    {
        public SyncValue<float> Value { get; set; } =
            new($"test/lifecycle/default/{Guid.NewGuid():N}", 0f, markDirtyInitially: false);
    }
}
