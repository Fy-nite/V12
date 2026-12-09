using System.Numerics;
using MongoDB.Bson.Serialization.Attributes;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Vehicle.Presets;

namespace V12.Vehicle;

/// <summary>
/// One raycast wheel. Authoring lives on the wheel element (a child of the
/// chassis); <see cref="VehicleComponent"/> finds every wheel under it, reads
/// this component and drives the suspension and tire model.
///
/// The wheel element is visual only. It carries no collider and no physics
/// body, so a wheel cannot snag on the ground it is measuring.
/// </summary>
[ComponentEntry("PHYSICS", "Vehicle Wheel", SortOrder = 10, Icon = "circle-dot")]
public sealed class WheelComponent : ComponentBase
{
    public override string Name => "Vehicle Wheel";
    public override string Description => "Suspension, tire and visual wheel for a vehicle";

    /// <summary>Hub position in chassis space when the suspension is fully extended.</summary>
    public Vector3 Mount { get; set; }

    public float Radius { get; set; } = 0.34f;
    public float Width { get; set; } = 0.25f;

    /// <summary>Distance from the mount to the hub at full extension.</summary>
    public float SuspensionLength { get; set; } = 0.38f;

    /// <summary>Available compression travel.</summary>
    public float SuspensionTravel { get; set; } = 0.22f;

    /// <summary>Spring rate in newtons per metre of compression.</summary>
    public float SpringRate { get; set; } = 32_000f;

    /// <summary>Damper rate in newton-seconds per metre.</summary>
    public float DamperRate { get; set; } = 3_600f;

    public bool Steerable { get; set; }

    /// <summary>Axle id; anti-roll pairs wheels that share it.</summary>
    public int Axle { get; set; } = 0;

    /// <summary>Share of total drive force sent to this wheel. Shares should sum to 1.</summary>
    public float DriveShare { get; set; } = 0.5f;

    /// <summary>Share of total brake force sent to this wheel.</summary>
    public float BrakeShare { get; set; } = 0.5f;

    /// <summary>This wheel also gets the handbrake force and loses lateral grip when it is pulled.</summary>
    public bool Handbrake { get; set; }

    /// <summary>A name from <see cref="TirePresets"/>; empty inherits the vehicle preset.</summary>
    public string TirePreset { get; set; } = string.Empty;

    /// <summary>Optional surface override for this wheel; empty uses the surface zone under it.</summary>
    public string SurfacePreset { get; set; } = string.Empty;

    /// <summary>Final multiplier for tuning one corner (worn tire, low grip).</summary>
    public float GripScale { get; set; } = 1f;

    public bool SpinVisual { get; set; } = true;
    public bool SteerVisual { get; set; } = true;

    [BsonIgnore]
    public TireProfile Tire => TirePresets.Get(TirePreset);

    [BsonIgnore]
    public SurfaceProfile? SurfaceOverride
        => string.IsNullOrWhiteSpace(SurfacePreset) ? null : SurfacePresets.Get(SurfacePreset);

    /// <summary>Snapshot for <see cref="VehicleDynamics"/>; the component stays authoring data.</summary>
    public WheelSetup ToSetup()
        => new()
        {
            Mount = Mount,
            Radius = Radius,
            Width = Width,
            SuspensionLength = SuspensionLength,
            SuspensionTravel = SuspensionTravel,
            SpringRate = SpringRate,
            DamperRate = DamperRate,
            Steerable = Steerable,
            Axle = Axle,
            DriveShare = DriveShare,
            BrakeShare = BrakeShare,
            Handbrake = Handbrake,
            GripScale = GripScale,
            Tire = Tire,
            Surface = SurfaceOverride,
        };

    public override IWorldElement BuildUI() => new Element();
}
