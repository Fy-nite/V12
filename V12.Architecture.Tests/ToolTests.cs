using System.Numerics;
using V12.Basic.Tools;
using V12.Core;
using V12.Core.Core.Interfaces;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Tools are exclusive plain objects owned by one ToolComponent, exactly like
/// the player rig owns one motion mode. These tests exercise the contract, the
/// belt, the factory and the laser without a renderer or input devices.
/// </summary>
public sealed class ToolTests
{
    private sealed class FakeTool : ITool
    {
        public FakeTool(string name = "fake") => Name = name;

        public string Name { get; }
        public int Enters { get; private set; }
        public int Ticks { get; private set; }
        public int Exits { get; private set; }
        public int PrimaryCalls { get; private set; }
        public int SecondaryCalls { get; private set; }
        public int UseCalls { get; private set; }

        public void Enter(in ToolContext context) => Enters++;
        public void Tick(in ToolContext context, float deltaTime) => Ticks++;
        public void Exit(in ToolContext context) => Exits++;
        public void Primary(in ToolContext context) => PrimaryCalls++;
        public void Secondary(in ToolContext context) => SecondaryCalls++;
        public void Use(in ToolContext context) => UseCalls++;
    }

    private static (GameRoot Root, IWorldElement Element) CreateWorld(string name = "ToolWorld")
    {
        var root = new GameRoot();
        var world = root.CreateWorld(name);
        var element = new Element("Player");
        world.AddElement(element);
        return (root, element);
    }

    [Fact]
    public void SetToolEntersTicksAndExits()
    {
        var (_, element) = CreateWorld();
        var component = new ToolComponent();
        element.AddComponent(component);

        var tool = new FakeTool();
        component.SetTool(tool);

        Assert.Same(tool, component.Tool);
        Assert.Equal(1, tool.Enters);

        component.Update(0.1f);
        Assert.Equal(1, tool.Ticks);

        component.SetTool(null);
        Assert.Null(component.Tool);
        Assert.Equal(1, tool.Exits);
    }

    [Fact]
    public void ToolbeltEquipsCyclesAndUnequips()
    {
        var (_, element) = CreateWorld();
        var toolComponent = new ToolComponent();
        element.AddComponent(toolComponent);

        var belt = new ToolbeltComponent();
        element.AddComponent(belt);

        var first = new FakeTool("first");
        var second = new FakeTool("second");
        belt.Add(first);
        belt.Add(second);

        belt.Equip(0);
        Assert.Same(first, belt.Equipped);
        Assert.Same(first, toolComponent.Tool);
        Assert.Equal(1, first.Enters);

        belt.Next();
        Assert.Same(second, belt.Equipped);
        Assert.Same(second, toolComponent.Tool);

        belt.Previous();
        Assert.Same(first, belt.Equipped);

        belt.Unequip();
        Assert.Null(belt.Equipped);
        Assert.Null(toolComponent.Tool);
    }

    [Fact]
    public void ToolFactoryBuildsByToolId()
    {
        var (root, element) = CreateWorld();
        var factory = new ToolFactory();
        factory.Register("fake", () => new FakeTool("built"));
        root.Registry.Register("ToolFactory", factory);

        var toolComponent = new ToolComponent { ToolId = "fake" };
        element.AddComponent(toolComponent);

        Assert.NotNull(toolComponent.Tool);
        Assert.Equal("built", toolComponent.Tool!.Name);
    }

    [Fact]
    public void ToolbeltEquipsFromAnEquippableItem()
    {
        var (root, element) = CreateWorld();
        var factory = new ToolFactory();
        factory.Register("fake", () => new FakeTool("from-item"));
        root.Registry.Register("ToolFactory", factory);

        var toolComponent = new ToolComponent();
        element.AddComponent(toolComponent);
        var belt = new ToolbeltComponent();
        element.AddComponent(belt);

        var item = new Element("ToolItem");
        item.AddComponent(new EquippableComponent { ToolId = "fake" });
        item.AddComponent(new ToolDefinitionComponent { ToolId = "fake" });

        Assert.True(belt.EquipFrom(item));
        Assert.NotNull(belt.Equipped);
        Assert.Equal("from-item", belt.Equipped!.Name);
        Assert.Same(belt.Equipped, toolComponent.Tool);
    }

    [Fact]
    public void LaserCreatesABeamAndSurvivesWithoutAPhysicsBackend()
    {
        var (_, element) = CreateWorld();
        var laser = new LaserComponent();
        element.AddComponent(laser);

        Assert.NotNull(laser.Beam);
        laser.Update(0.1f);

        Assert.NotNull(laser.Beam);
        Assert.False(laser.HasHit);
    }

    [Fact]
    public void FactoryReturnsNullForAnUnknownId()
    {
        var factory = new ToolFactory();
        Assert.Null(factory.Create("missing"));
    }
}
