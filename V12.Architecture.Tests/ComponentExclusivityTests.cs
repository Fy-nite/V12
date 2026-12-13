using System;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.WorldML;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// <see cref="ComponentEntryAttribute.ExclusiveGroup"/> is the cross-type
/// exclusivity check. <c>SingleInstance</c> only covers one type, which is not
/// enough for "one of Walk, Fly, Seat".
/// </summary>
public sealed class ComponentExclusivityTests
{
    [ComponentEntry("TEST", "Group A", ExclusiveGroup = "test-motion")]
    private sealed class GroupA : ComponentBase { }

    [ComponentEntry("TEST", "Group B", ExclusiveGroup = "test-motion")]
    private sealed class GroupB : ComponentBase { }

    [ComponentEntry("TEST", "Group C", ExclusiveGroup = "other-group")]
    private sealed class GroupC : ComponentBase { }

    [ComponentEntry("TEST", "No Group")]
    private sealed class NoGroup : ComponentBase { }

    [Fact]
    public void TwoComponentsInTheSameGroupCannotShareAnElement()
    {
        var element = new Element("Player");
        element.AddComponent(new GroupA());

        var exception = Assert.Throws<InvalidOperationException>(
            () => element.AddComponent(new GroupB()));

        Assert.Contains("test-motion", exception.Message);
        Assert.Single(element.Components);
    }

    [Fact]
    public void DifferentGroupsCanCoexist()
    {
        var element = new Element("Player");
        element.AddComponent(new GroupA());
        element.AddComponent(new GroupC());

        Assert.Equal(2, element.Components.Count);
    }

    [Fact]
    public void RemovingTheOccupantAllowsAnotherMember()
    {
        var element = new Element("Player");
        var first = new GroupA();
        element.AddComponent(first);

        element.RemoveComponent(first);
        element.AddComponent(new GroupB());

        Assert.Single(element.Components);
    }

    [Fact]
    public void TheInterfaceDefaultAlsoEnforcesTheGroup()
    {
        IWorldElement element = new Element("Player");
        element.AddComponent(new GroupA());

        Assert.Throws<InvalidOperationException>(
            () => element.AddComponent(new GroupB()));
    }

    [Fact]
    public void WorldMLRejectsTheLegacyLocomotionBesideTheRig()
    {
        var xml = """
            <World name="Scene">
              <Element name="Player">
                <Component type="LocomotionComponent" />
                <Component type="PlayerRigComponent" Walk="True" />
              </Element>
            </World>
            """;

        var exception = Assert.Throws<InvalidOperationException>(
            () => new WorldMLParser().Parse(xml));

        Assert.Contains("PlayerMotion", exception.Message);
    }

    [Fact]
    public void TheRigAndTheLegacyLocomotionCannotShareAnElement()
    {
        var element = new Element("PlayerBody");
        element.AddComponent(new LocomotionComponent());

        Assert.Throws<InvalidOperationException>(
            () => element.AddComponent(new PlayerRigComponent()));
    }

    [Fact]
    public void TheRegistryExposesTheGroupForTheAddMenu()
    {
        var rig = new PlayerRigComponent();
        var locomotion = new LocomotionComponent();

        Assert.Equal("PlayerMotion", ComponentRules.ExclusiveGroupOf(rig));
        Assert.Equal("PlayerMotion", ComponentRules.ExclusiveGroupOf(locomotion));
        Assert.Null(ComponentRules.ExclusiveGroupOf(new NoGroup()));
    }
}
