using System.Linq;
using V12.Components;
using V12.Core;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Cross-world ownership: implicit moves are refused in both tree APIs, and the
/// only sanctioned move is <see cref="GameRoot.TransferElement"/>.
/// </summary>
public sealed class CrossWorldIsolationTests
{
    [Fact]
    public void AddElement_RefusesElementOwnedByAnotherWorld()
    {
        var root = new GameRoot();
        var worldA = root.CreateWorld("A");
        var worldB = root.CreateWorld("B");
        var element = new Element("Wanderer");
        worldA.AddElement(element);

        worldB.AddElement(element);

        Assert.Same(worldA, root.FindOwningWorld(element));
        Assert.Same(element, worldA.FindElementById(element.Id));
        Assert.Contains(element, worldA.Root);
        Assert.DoesNotContain(element, worldB.Root);
        Assert.Null(worldB.FindElementById(element.Id));
    }

    [Fact]
    public void AddChild_RefusesCrossWorldReparent()
    {
        var root = new GameRoot();
        var worldA = root.CreateWorld("A");
        var worldB = root.CreateWorld("B");
        var element = new Element("Target");
        worldA.AddElement(element);
        var parentB = new Element("ParentB");
        worldB.AddElement(parentB);

        parentB.AddChild(element);

        Assert.Null(element.Parent);
        Assert.DoesNotContain(element, parentB.Children);
        Assert.Same(worldA, root.FindOwningWorld(element));
        Assert.Same(element, worldA.FindElementById(element.Id));
    }

    [Fact]
    public void TransferElement_MovesElementAndPreservesComponentInstances()
    {
        var root = new GameRoot();
        var worldA = root.CreateWorld("A");
        var worldB = root.CreateWorld("B");
        var marker = new MarkerComponent();
        var element = new Element("Mover") { Uid = System.Guid.NewGuid() };
        element.AddComponent(marker);
        worldA.AddElement(element);

        var parentB = new Element("ParentB");
        worldB.AddElement(parentB);

        Assert.True(root.TransferElement(element, worldB, parentB));

        Assert.Null(worldA.FindElementById(element.Id));
        Assert.DoesNotContain(element, worldA.Root);
        Assert.Same(worldB, root.FindOwningWorld(element));
        Assert.Same(parentB, element.Parent);
        Assert.Same(element, worldB.FindElementById(element.Id));
        Assert.Contains(element, parentB.Children);
        Assert.Same(marker, element.GetComponent<MarkerComponent>());

        // Same world, no parent: promotes the nested element to a root.
        Assert.True(root.TransferElement(element, worldB));
        Assert.Null(element.Parent);
        Assert.Contains(element, worldB.Root);
        Assert.Same(worldB, root.FindOwningWorld(element));

        // Ambiguous calls fail cleanly.
        Assert.False(root.TransferElement(element, null!));
        Assert.False(root.TransferElement(null!, worldB));
    }

    [Fact]
    public void TransferElement_ChildTargetParentMustBelongToTargetWorld()
    {
        var root = new GameRoot();
        var worldA = root.CreateWorld("A");
        var worldB = root.CreateWorld("B");
        var element = new Element("Mover");
        worldA.AddElement(element);
        var parentA = new Element("ParentA");
        worldA.AddElement(parentA);

        Assert.False(root.TransferElement(element, worldB, parentA));
        Assert.Same(worldA, root.FindOwningWorld(element));
        Assert.Same(element, worldA.FindElementById(element.Id));
    }

    private sealed class MarkerComponent : ComponentBase
    {
    }
}
