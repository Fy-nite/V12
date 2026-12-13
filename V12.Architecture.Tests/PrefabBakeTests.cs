using System;
using System.Linq;
using System.Xml;
using V12.Basic.Player;
using V12.Core.Core.Interfaces;
using V12.Prefabs.Baking;
using V12.Vehicle;
using V12.Vehicle.Building;
using V12.WorldML;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// A prefab is the bridge between a library builder and an editor asset, so the
/// bake has to survive the same round trip a saved scene does: serialize, parse,
/// and instance it as a template.
/// </summary>
public sealed class PrefabBakeTests
{
    [Fact]
    public void SedanPrefab_ReloadsWithWheelsSeatAndRebaitedCompanions()
    {
        string xml = PrefabBaker.BakeVehicle(VehiclePreset.Sedan, "acme.sedan");

        Assert.Contains("<World name=\"acme.sedan\">", xml);
        Assert.DoesNotContain("VehicleAuthorityComponent", xml);
        Assert.DoesNotContain("VehicleVisualComponent", xml);

        var parsed = new WorldMLParser().Parse(xml);
        var chassis = Assert.Single(parsed.Children);

        Assert.Equal("Sedan", chassis.Name);
        Assert.Equal(0f, chassis.LocalTransform.Position.Length(), 3);
        Assert.NotNull(chassis.GetComponent<VehicleComponent>());
        Assert.DoesNotContain("uid=", xml);
        Assert.Equal(4, chassis.Children.Count(c => c.GetComponent<WheelComponent>() is not null));

        // OnAttach puts the runtime companions back; they were never data.
        Assert.NotNull(chassis.GetComponent<VehicleAuthorityComponent>());
        Assert.NotNull(chassis.GetComponent<VehicleVisualComponent>());

        // The driver seat is a child named DriverSeat, and the vehicle resolves
        // it lazily by that name.
        var seat = chassis.FindChildByNameRecursive("DriverSeat");
        Assert.NotNull(seat);
        Assert.NotNull(seat!.GetComponent<SeatComponent>());
    }

    [Fact]
    public void SedanPrefab_InstancesAsATemplateWithoutSharingIdentity()
    {
        string xml = PrefabBaker.BakeVehicle(VehiclePreset.Sedan, "acme.sedan");

        var document = new XmlDocument();
        document.LoadXml(xml);

        var templates = new WorldTemplateProvider();
        templates.AddDocument(document, "acme.sedan");

        var parser = new WorldMLParser { TemplateProvider = templates };
        var parsed = parser.Parse(
            "<World name=\"Instanced\">" +
            "<Element name=\"Holder\">" +
            "<Instance template=\"acme.sedan\" />" +
            "<Instance template=\"acme.sedan\" />" +
            "</Element>" +
            "</World>");

        // <Instance> expands under its owning element, so the holder gets two
        // independent sedan roots.
        var holder = Assert.Single(parsed.Children);
        Assert.Equal(2, holder.Children.Count);
        Assert.All(holder.Children, chassis =>
        {
            Assert.Equal(4, chassis.Children.Count(c => c.GetComponent<WheelComponent>() is not null));
            Assert.NotNull(chassis.GetComponent<VehicleComponent>());
        });

        // The editor places a prefab as a root <Instance>. The parser expands it
        // into an anonymous wrapper, which PlaceTemplate lifts the roots out of.
        var rootInstance = parser.Parse(
            "<World name=\"Scene\"><Instance template=\"acme.sedan\" /></World>");
        var wrapper = Assert.Single(rootInstance.Children);
        var lifted = Assert.Single(wrapper.Children);
        Assert.Equal("Sedan", lifted.Name);
        Assert.Equal(4, lifted.Children.Count(c => c.GetComponent<WheelComponent>() is not null));

        // The prefab does not pin a chassis uid, so every instance is its own
        // element rather than a pinned copy of the baked one.
        Assert.NotSame(holder.Children[0], holder.Children[1]);
        Assert.Equal(Guid.Empty, holder.Children[0].Uid);
        Assert.Equal(Guid.Empty, holder.Children[1].Uid);
    }
}
