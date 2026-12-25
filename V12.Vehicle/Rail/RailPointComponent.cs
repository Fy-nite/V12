using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace V12.Vehicle.Rail;

/// <summary>
/// One authoring point of a <see cref="RailTrackComponent"/>. Put it on a child
/// element of the track: the element's position is the point. Its rotation
/// orients the Bezier handles (authored in the point's local space) and its
/// up axis banks the track frame at the point - rotating the point around
/// the track direction rolls the rail there even with zero handles.
/// A rotated point also steers the curve by orientation alone: any handle
/// left at zero is derived from the point's forward axis (a third of the
/// segment length), so duplicating points in order and rotating each one
/// bends the track - pitch climbs/dives, yaw steers - with no handle
/// editing. Unrotated points keep straight segments between positions, and
/// explicit non-zero handles always override the derived ones.
/// <see cref="RollDegrees"/> adds bank on top of the orientation hint.
/// Direct children are compiled in child order.
/// </summary>
[ComponentEntry("PHYSICS", "Rail Point", SortOrder = 21, Icon = "git-commit")]
public sealed class RailPointComponent : ComponentBase
{
    public override string Name => "Rail Point";
    public override string Description => "Authoring point and Bezier handles for a rail";

    /// <summary>Incoming Bezier handle as an offset from the point, in the point's local space.</summary>
    public Vector3 TangentIn { get; set; }

    /// <summary>Outgoing Bezier handle as an offset from the point, in the point's local space.</summary>
    public Vector3 TangentOut { get; set; }

    /// <summary>Bank angle around the track tangent at this point, degrees (positive rolls the right edge down).</summary>
    public float RollDegrees { get; set; }

    public override IWorldElement BuildUI() => new Element();
}
