using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Basic.Building;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using V12.Vehicle.Building;

namespace V12.Vehicle.Rail;

/// <summary>One spawned rail carriage and the pieces a game wants to inspect or reset.</summary>
public sealed class RailCarriageInstance
{
    public required Element Element { get; init; }
    public required RailCarrierComponent Carrier { get; init; }
    public RailMotorComponent? Motor { get; init; }
    public SeatComponent? Seat { get; init; }
    public RailCouplerComponent? Coupler { get; init; }
    public required IReadOnlyList<Element> GuidePoints { get; init; }
    public required RailCarriagePreset Preset { get; init; }

    /// <summary>Centre distance along the track this carriage was spawned at; useful for resetting a consist.</summary>
    public float HomeDistance { get; init; }

    public string Name => Element.Name ?? Preset.DisplayName;
}

/// <summary>One spawned train consist: lead carriage first, plus its consist grouping.</summary>
public sealed class RailTrainInstance
{
    public required IReadOnlyList<RailCarriageInstance> Carriages { get; init; }
    public required RailConsistComponent Consist { get; init; }

    public RailCarriageInstance Lead => Carriages[0];
    public Element LeadElement => Carriages[0].Element;
    public RailCarrierComponent LeadCarrier => Carriages[0].Carrier;
    public RailMotorComponent? Motor => Carriages[0].Motor;
    public SeatComponent? DriverSeat => Carriages[0].Seat;
    public string Name => Carriages[0].Element.Name ?? "Train";
}

/// <summary>
/// One-call rail building: a loop or path of <see cref="RailPointComponent"/>
/// children with a generated rail mesh, a single carriage, or a coupled and
/// drivable train. Every part is ordinary authoring afterwards, so a game can
/// move points live, uncouple carriages or add motors.
/// </summary>
public static class RailBuilder
{
    /// <summary>
    /// Builds a circular loop track in the XZ plane centred on
    /// <paramref name="center"/>, with Bezier handles sized so the curve is as
    /// close to a circle as cubic segments get. The track root sits at the
    /// origin and its points are authored in world space.
    /// </summary>
    public static RailTrackComponent SpawnRailLoop(
        this World world,
        string name,
        Vector3 center,
        float radius,
        int segments = 8,
        float gauge = 1.435f,
        float sleeperSpacing = 0.8f)
    {
        ArgumentNullException.ThrowIfNull(world);
        segments = Math.Max(3, segments);
        radius = MathF.Max(0.5f, radius);

        var track = new Element(name);
        float theta = 2f * MathF.PI / segments;
        float handle = (4f / 3f) * MathF.Tan(theta * 0.25f) * radius;

        for (int i = 0; i < segments; i++)
        {
            float angle = theta * i;
            Vector3 unit = new(MathF.Cos(angle), 0f, MathF.Sin(angle));
            Vector3 tangent = new(-MathF.Sin(angle), 0f, MathF.Cos(angle));
            Vector3 position = center + unit * radius;

            AddPointElement(track, $"Point{i}", position, -tangent * handle, tangent * handle, 0f);
        }

        var component = new RailTrackComponent { Closed = true, Gauge = gauge };
        track.AddComponent(component);
        track.AddComponent(new RailTrackRenderComponent { SleeperSpacing = sleeperSpacing });
        world.AddElement(track);
        return component;
    }

    /// <summary>
    /// Builds an open or closed track through the supplied world-space points.
    /// With <paramref name="smooth"/> the points get Catmull-Rom-style Bezier
    /// handles; without it every segment is a straight rail.
    /// </summary>
    public static RailTrackComponent SpawnRailTrack(
        this World world,
        string name,
        IReadOnlyList<Vector3> points,
        bool closed,
        bool smooth = false,
        float gauge = 1.435f,
        float sleeperSpacing = 0.8f)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count < 2)
            throw new ArgumentException("A rail track needs at least two points.", nameof(points));

        var track = new Element(name);
        int count = points.Count;

        for (int i = 0; i < count; i++)
        {
            Vector3 tangentIn = Vector3.Zero;
            Vector3 tangentOut = Vector3.Zero;

            if (smooth)
            {
                Vector3 prev = i > 0 ? points[i - 1] : (closed ? points[count - 1] : points[i]);
                Vector3 next = i < count - 1 ? points[i + 1] : (closed ? points[0] : points[i]);

                if (!closed && i == 0)
                {
                    tangentOut = (points[1] - points[0]) / 3f;
                }
                else if (!closed && i == count - 1)
                {
                    tangentIn = (points[count - 1] - points[count - 2]) / 3f;
                }
                else
                {
                    Vector3 direction = (next - prev) / 6f;
                    tangentIn = -direction;
                    tangentOut = direction;
                }
            }

            AddPointElement(track, $"Point{i}", points[i], tangentIn, tangentOut, 0f);
        }

        var component = new RailTrackComponent { Closed = closed, Gauge = gauge };
        track.AddComponent(component);
        track.AddComponent(new RailTrackRenderComponent { SleeperSpacing = sleeperSpacing });
        world.AddElement(track);
        return component;
    }

    /// <summary>
    /// Spawns one dynamic carriage on a track at <paramref name="distance"/>
    /// along it. The body is a box collider with visual box children, two
    /// bogie guide points derived from the preset, and a front/rear coupler.
    /// Motor and driver seat are added when the preset calls for them.
    /// </summary>
    public static RailCarriageInstance SpawnCarriage(
        this World world,
        RailCarriagePreset preset,
        RailTrackComponent track,
        float distance,
        string? name = null,
        float couplerGap = 0.5f)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(track);

        Vector3 size = preset.Size;
        float halfLength = size.Z * 0.5f;
        float halfHeight = size.Y * 0.5f;
        float bogieOffset = Math.Clamp(preset.BogieOffset, 0.3f, MathF.Max(0.35f, halfLength - 0.4f));

        var element = new Element(name ?? preset.DisplayName);
        element.AddCollider(MeshShape.Box, size.X, size.Y, size.Z);
        element.AddPhysics(PhysicsBodyType.Dynamic);
        element.AddComponent(new RigidBodyComponent
        {
            Mass = preset.Mass,
            GravityScale = 1f,
            CanSleep = false,
            AngularDamping = 0.06f,
            LinearDamping = 0.002f,
        });

        // Visible body: a box inside the collider, like the car's open shell.
        var visual = new Element("Body");
        visual.LocalTransform = new TRS(Vector3.Zero);
        visual.AddMesh(MeshShape.Box, size.X * 0.98f, size.Y * 0.98f, size.Z * 0.99f);
        visual.AddMaterial(
            preset.BodyColor.X, preset.BodyColor.Y, preset.BodyColor.Z, 1f,
            metallic: 0.25f, roughness: 0.6f);
        element.AddChild(visual);

        // Two guide points (virtual wheelsets) at the bottom of the box.
        var guides = new List<Element>(2);
        for (int i = 0; i < 2; i++)
        {
            float z = i == 0 ? -bogieOffset : bogieOffset;
            var guide = new Element(i == 0 ? "GuideFront" : "GuideRear");
            guide.LocalTransform = new TRS(new Vector3(0f, -halfHeight, z));
            guide.AddComponent(new RailGuidePointComponent());
            element.AddChild(guide);
            guides.Add(guide);
        }

        var carrier = new RailCarrierComponent
        {
            StartDistance = distance,
            Adhesion = preset.Adhesion,
            DerailRatio = preset.DerailRatio,
        };
        carrier.SetTrack(track);
        element.AddComponent(carrier);

        // Anchors sit at rail height (not body-centre height), so carriages of
        // different heights line up their couplers without a vertical pull.
        var coupler = new RailCouplerComponent
        {
            FrontAnchor = new Vector3(0f, -halfHeight, -halfLength - couplerGap * 0.5f),
            RearAnchor = new Vector3(0f, -halfHeight, halfLength + couplerGap * 0.5f),
        };
        element.AddComponent(coupler);

        RailMotorComponent? motor = null;
        SeatComponent? seat = null;
        if (preset.HasMotor)
        {
            motor = new RailMotorComponent
            {
                MaxTractiveForce = preset.MaxTractiveForce,
                MaxPower = preset.MaxPower,
                MaxSpeed = preset.MaxSpeed,
                MaxBrakeForce = preset.MaxBrakeForce,
                ReverseSpeed = preset.ReverseSpeed,
                RequiresDriver = true,
                BrakeWhenEmpty = true,
                DriverSeatName = "DriverSeat",
                DesktopInput = true,
            };
            element.AddComponent(motor);
        }

        if (preset.HasDriverSeat)
        {
            float seatZ = -halfLength + MathF.Min(1.6f, MathF.Max(0.8f, size.Z * 0.12f));
            seat = element.AddDriverSeat(new Vector3(0f, -halfHeight + 0.45f, seatZ));
            motor?.SetDriverSeat(seat);
        }

        if (element.Uid == Guid.Empty)
            element.Uid = Guid.NewGuid();

        world.AddElement(element);
        carrier.PlaceOnTrack(distance);

        return new RailCarriageInstance
        {
            Element = element,
            Carrier = carrier,
            Motor = motor,
            Seat = seat,
            Coupler = coupler,
            GuidePoints = guides,
            Preset = preset,
            HomeDistance = distance,
        };
    }

    /// <summary>
    /// Spawns a coupled and drivable train: by default a locomotive with a
    /// driver seat plus two coaches. Each carriage is placed behind the one
    /// ahead with <paramref name="couplerGap"/> between them, and the trailing
    /// carriage's front coupler links to the carriage ahead. A
    /// <see cref="RailConsistComponent"/> is added to the lead carriage.
    /// </summary>
    public static RailTrainInstance SpawnTrain(
        this World world,
        RailTrackComponent track,
        float startDistance,
        IReadOnlyList<RailCarriagePreset>? cars = null,
        string name = "Train",
        float couplerGap = 0.5f)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(track);

        cars ??= new[] { RailCarriagePreset.Loco, RailCarriagePreset.Coach, RailCarriagePreset.Coach };
        if (cars.Count == 0)
            throw new ArgumentException("A train needs at least one carriage.", nameof(cars));

        var instances = new List<RailCarriageInstance>(cars.Count);
        float cursor = startDistance;
        for (int i = 0; i < cars.Count; i++)
        {
            RailCarriagePreset preset = cars[i];
            if (i > 0)
                cursor -= cars[i - 1].Size.Z * 0.5f + couplerGap + preset.Size.Z * 0.5f;

            instances.Add(world.SpawnCarriage(preset, track, cursor, $"{name}_{i}", couplerGap));
        }

        for (int i = 0; i < instances.Count; i++)
        {
            RailCouplerComponent? coupler = instances[i].Coupler;
            if (coupler is null)
                continue;

            if (i > 0)
            {
                coupler.FrontPartner = instances[i - 1].Carrier;
                coupler.FrontPartnerName = instances[i - 1].Element.Name ?? string.Empty;
            }

            if (i < instances.Count - 1)
            {
                coupler.RearPartner = instances[i + 1].Carrier;
                coupler.RearPartnerName = instances[i + 1].Element.Name ?? string.Empty;
            }
        }

        RelaxCoupledPoses(instances);

        var consist = new RailConsistComponent();
        instances[0].Element.AddComponent(consist);
        for (int i = 0; i < instances.Count; i++)
            consist.AddMember(instances[i].Carrier);

        return new RailTrainInstance
        {
            Carriages = instances,
            Consist = consist,
        };
    }

    /// <summary>
    /// Nudges coupled carriage poses so their coupler anchors start coincident.
    /// Placing each body along the chord between its own bogies leaves a small
    /// anchor gap whenever neighbouring bodies have different length-to-bogie
    /// ratios (a locomotive ahead of a coach on a curve); a ball-socket joint
    /// is a zero-length constraint, so that gap would pull the cars together
    /// with a sharp yank on the first tick. Iteratively split each gap between
    /// the pair, which leaves every carriage only a few centimetres off its
    /// ideal pose with no preloaded coupler. Safe to call after re-placing a
    /// consist at runtime: it moves both the physics body and the element pose.
    /// </summary>
    public static void RelaxCoupledPoses(IReadOnlyList<RailCarriageInstance> instances)
    {
        if (instances.Count < 2)
            return;

        const int passes = 12;
        for (int pass = 0; pass < passes; pass++)
        {
            float worst = 0f;
            for (int i = 1; i < instances.Count; i++)
            {
                RailCarriageInstance previous = instances[i - 1];
                RailCarriageInstance current = instances[i];
                Vector3 rearLocal = previous.Coupler?.RearAnchor ?? Vector3.Zero;
                Vector3 frontLocal = current.Coupler?.FrontAnchor ?? Vector3.Zero;

                Vector3 rearWorld = AnchorWorld(previous, rearLocal);
                Vector3 frontWorld = AnchorWorld(current, frontLocal);
                Vector3 error = frontWorld - rearWorld;
                float length = error.Length();
                if (length < 1e-5f)
                    continue;

                worst = MathF.Max(worst, length);
                Vector3 half = error * 0.5f;
                MoveCarriage(previous, half);
                MoveCarriage(current, -half);
            }

            if (worst < 1e-4f)
                break;
        }
    }

    private static Vector3 AnchorWorld(RailCarriageInstance instance, Vector3 localPoint)
    {
        if (instance.Carrier.Body is { } body)
            return body.Position + Vector3.Transform(localPoint, body.Rotation);

        TRS transform = instance.Element.LocalTransform;
        return transform.Position + Vector3.Transform(localPoint, transform.Rotation);
    }

    private static void MoveCarriage(RailCarriageInstance instance, Vector3 delta)
    {
        if (instance.Carrier.Body is { } body)
            body.Position += delta;

        TRS transform = instance.Element.LocalTransform;
        transform.Position += delta;
        instance.Element.LocalTransform = transform;
    }

    private static Element AddPointElement(
        IWorldElement track,
        string name,
        Vector3 position,
        Vector3 tangentIn,
        Vector3 tangentOut,
        float rollDegrees)
    {
        var point = new Element(name);
        point.LocalTransform = new TRS(position);
        point.AddComponent(new RailPointComponent
        {
            TangentIn = tangentIn,
            TangentOut = tangentOut,
            RollDegrees = rollDegrees,
        });
        track.AddChild(point);
        return point;
    }
}
