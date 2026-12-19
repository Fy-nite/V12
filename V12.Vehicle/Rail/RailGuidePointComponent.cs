using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Vehicle.Rail;

/// <summary>
/// Marks one guide point (a virtual wheelset) on a rail carriage. The child
/// element's local position is where the carriage meets the rail: put it at the
/// wheels' contact height, typically the bottom of the body under each bogie.
/// A <see cref="RailCarrierComponent"/> collects these children; with none it
/// synthesises two from the collider box.
/// </summary>
[ComponentEntry("PHYSICS", "Rail Guide Point", SortOrder = 22, Icon = "circle-dot")]
public sealed class RailGuidePointComponent : ComponentBase
{
    public override string Name => "Rail Guide Point";
    public override string Description => "One virtual wheelset where a rail carriage meets the track";

    public override IWorldElement BuildUI() => new Element();
}
