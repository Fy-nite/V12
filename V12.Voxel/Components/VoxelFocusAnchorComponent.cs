using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Voxel.Components;

/// <summary>
/// Keeps full-detail terrain under the element it is attached to, even when the
/// camera is somewhere else. Attach it to an AI car, a rolling prop, a remote
/// player or anything else that needs a level-0 ring of its own.
///
/// This is the authoring form of <see cref="ILodFocusAnchor"/>: it does the same
/// thing <c>VehicleComponent</c> does for cars, with no code. The planet reads the
/// element's world position every selection pass, so the anchor follows the
/// element as it moves.
/// </summary>
[ComponentEntry("VOXEL", "Focus Anchor", SortOrder = 11, Icon = "crosshair")]
public sealed class VoxelFocusAnchorComponent : ComponentBase, ILodFocusAnchor
{
    public override string Name => "Focus Anchor";
    public override string Description => "Keeps full-detail terrain around this element";

    /// <summary>
    /// Radius kept at the finest LOD around this element, in metres. Zero uses
    /// the planet's <c>AnchorDetailDistance</c> default (two chunk sizes).
    /// </summary>
    public float Radius { get; set; }

    /// <summary>Turn the anchor off without removing the component.</summary>
    public bool Enabled { get; set; } = true;

    public bool IsLodFocusActive => Enabled && Owner is { Active: true };

    public Vector3 LodFocusPosition => Owner is { } owner
        ? owner.WorldTransform.Translation
        : Vector3.Zero;

    public float LodFocusRadius => Radius;

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Focus Anchor");
        inspector.Bool("Enabled", () => Enabled, value => Enabled = value);
        inspector.Float("Radius", () => Radius, value => Radius = value);
    }

    public override IWorldElement BuildUI() => new Element();
}
