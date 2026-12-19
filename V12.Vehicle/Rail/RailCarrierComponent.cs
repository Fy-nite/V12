using System;
using System.Collections.Generic;
using System.Numerics;
using MongoDB.Bson.Serialization.Attributes;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;

namespace V12.Vehicle.Rail;

/// <summary>
/// The scene adapter for one rail-guided rigid body: a carriage, a tram, a
/// monorail pod, a ski-lift chair, a coaster car. It stays a normal dynamic
/// <see cref="PhysicsBodyComponent"/>; <see cref="RailGuideDynamics"/> holds it
/// to a <see cref="RailTrackComponent"/> with capped spring-damper forces, and
/// when those forces exceed what the wheels can hold the carrier derails and is
/// left as an ordinary tumbling rigid body.
/// <para>
/// Put this on a root element carrying a dynamic body and collider. Guide
/// points are child elements with <see cref="RailGuidePointComponent"/>; with
/// none, two are derived from the collider box. An optional sibling
/// <see cref="RailMotorComponent"/> turns it into a drivable vehicle.
/// </para>
/// </summary>
[ComponentEntry("PHYSICS", "Rail Carrier", SortOrder = 20, Icon = "tram-front")]
public sealed class RailCarrierComponent : ComponentBase
{
    public override string Name => "Rail Carrier";
    public override string Description => "Guides a dynamic body along a rail; derails when the wheels lose the track";

    // ── Authoring ────────────────────────────────────────────────────────────

    /// <summary>Direct track reference. When null the track is found by <see cref="TrackName"/>.</summary>
    [BsonIgnore]
    public RailTrackComponent? Track { get; set; }

    /// <summary>Element name of the track to follow when <see cref="Track"/> is not set.</summary>
    public string TrackName { get; set; } = "Track";

    /// <summary>Distance along the track used by automatic placement, metres.</summary>
    public float StartDistance { get; set; }

    /// <summary>Place the body on the rail at <see cref="StartDistance"/> on its first tick if it was not placed explicitly.</summary>
    public bool AutoPlace { get; set; } = true;

    /// <summary>Gauge override in metres; 0 uses the track's <see cref="RailTrackComponent.Gauge"/>.</summary>
    public float Gauge { get; set; }

    /// <summary>Wheel/rail friction for traction and braking. 0.22 is steel; raise for rubber-tyred metros.</summary>
    public float Adhesion { get; set; } = 0.22f;

    /// <summary>Lateral guide force cap as a multiple of wheelset load before the flange climbs.</summary>
    public float DerailRatio { get; set; } = 1.0f;

    // ── Runtime ──────────────────────────────────────────────────────────────

    [BsonIgnore]
    public RailGuideDynamics Dynamics { get; } = new();

    [BsonIgnore]
    public IPhysicsBody? Body => Owner?.GetComponent<PhysicsBodyComponent>()?.Body;

    [BsonIgnore]
    public IPhysicsBackend? PhysicsBackend { get; private set; }

    [BsonIgnore]
    public bool IsDerailed => Dynamics.IsDerailed;

    [BsonIgnore]
    public RailDerailReason DerailReason => Dynamics.DerailReason;

    [BsonIgnore]
    public float ForwardSpeed => Dynamics.ForwardSpeed;

    [BsonIgnore]
    public float SpeedKph => Dynamics.SpeedKph;

    [BsonIgnore]
    public float S => Dynamics.S;

    [BsonIgnore]
    public float TotalLoad => Dynamics.TotalLoad;

    [BsonIgnore]
    public float LateralDemand => Dynamics.LateralDemand;

    [BsonIgnore]
    public float AppliedDriveForce => Dynamics.AppliedDriveForce;

    [BsonIgnore]
    public float AdhesionUsage => Dynamics.AdhesionUsage;

    [BsonIgnore]
    public Vector3 Position => Body?.Position ?? Owner?.WorldTransform.Translation ?? Vector3.Zero;

    /// <summary>Raised on the simulating peer when the carrier leaves the rails.</summary>
    public event Action<RailCarrierComponent, RailDerailReason>? Derailed;

    /// <summary>Raised after <see cref="Rerail"/> puts the carrier back on the track.</summary>
    public event Action<RailCarrierComponent>? Rerailled;

    private readonly List<Vector3> _guideScratch = new();
    private bool _attached;
    private bool _seeded;
    private bool _wasDerailed;
    private RailTrackComponent? _resolvedTrack;
    private float _settingsMass = -1f;
    private float _settingsGauge = -1f;
    private int _settingsCount = -1;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _attached = true;
        _seeded = false;
        _wasDerailed = false;
        _resolvedTrack = null;
        _settingsMass = -1f;
        Dynamics.ClearGuidePoints();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        _attached = false;
        _resolvedTrack = null;
        Dynamics.ClearGuidePoints();
        base.OnDetach(worldElement);
    }

    /// <summary>Assign the track this carrier follows.</summary>
    public void SetTrack(RailTrackComponent track)
    {
        Track = track;
        _resolvedTrack = track;
    }

    /// <summary>
    /// Places the carrier at distance <paramref name="s"/> on its rail and stops
    /// it. Writes the element pose immediately (so the physics body spawns in
    /// the right place when it is created next) and the body pose when the body
    /// already exists. Clears derail state.
    /// </summary>
    public void PlaceOnTrack(float s)
    {
        if (Owner is not { } owner)
            return;

        RailTrackComponent? track = Track ?? _resolvedTrack;
        if (track is null)
            return;

        RailPath path = track.Path;
        RefreshGuidePoints(owner);
        if (Dynamics.GuidePointCount == 0)
            return;

        Dynamics.GetPlacement(path, s, out Vector3 position, out Quaternion rotation, out RailFrame frame);
        WriteElementPose(owner, position, rotation);
        _seeded = true;
        _wasDerailed = false;

        if (Body is { } body)
        {
            Dynamics.Place(body, path, s);
        }
        else
        {
            Dynamics.PlacePose(position, rotation, path, s, frame);
        }
    }

    /// <summary>Put a derailed or stranded carrier back on the rails, at <paramref name="s"/> or the nearest point.</summary>
    public void Rerail(float? s = null)
    {
        if (Owner is not { } owner)
            return;

        RailTrackComponent? track = Track ?? _resolvedTrack;
        if (track is null)
            return;

        RailPath path = track.Path;
        Vector3 position = Body?.Position ?? owner.WorldTransform.Translation;
        float target = s ?? path.ProjectGlobal(position).S;
        PlaceOnTrack(target);
        Rerailled?.Invoke(this);
    }

    /// <summary>Force a derail (collision response, scripted event).</summary>
    public void Derail()
    {
        Dynamics.Derail(RailDerailReason.Scripted);
        NotifyDerailIfNeeded();
    }

    public override void Update(float deltaTime)
    {
        if (!_attached || Owner is not { } owner || GameRoot.Instance is not { } root)
            return;

        RailTrackComponent? track = ResolveTrack(root);
        if (track is null)
            return;

        RailPath path = track.Path;
        RefreshGuidePoints(owner);

        PhysicsBodyComponent? bodyComponent = owner.GetComponent<PhysicsBodyComponent>();
        IPhysicsBody? body = bodyComponent?.Body;
        if (body is null)
            return;

        if (!_seeded && AutoPlace)
            PlaceOnTrack(StartDistance);

        if (!body.IsDynamic)
            return;

        PhysicsBackend ??= root.PhysicsBackend;
        if (PhysicsBackend is not { } backend)
            return;

        if (Dynamics.IsDerailed)
        {
            NotifyDerailIfNeeded();
            return;
        }

        EnsureSettings(owner, body, track);

        var command = default(RailDriveCommand);
        if (owner.GetComponent<RailMotorComponent>() is { } motor)
            command = motor.SampleDrive(this, root, deltaTime);

        Dynamics.Step(backend, body, path, command, deltaTime);
        NotifyDerailIfNeeded();
    }

    private RailTrackComponent? ResolveTrack(GameRoot root)
    {
        if (_resolvedTrack is not null)
            return _resolvedTrack;

        if (Track is not null)
        {
            _resolvedTrack = Track;
            return _resolvedTrack;
        }

        if (string.IsNullOrWhiteSpace(TrackName))
            return null;

        string wanted = TrackName;
        IWorldElement? element = root.FindElement(e =>
            e.Name == wanted && e.GetComponent<RailTrackComponent>() is not null);
        if (element is null)
            return null;

        _resolvedTrack = element.GetComponent<RailTrackComponent>();
        return _resolvedTrack;
    }

    private void RefreshGuidePoints(IWorldElement owner)
    {
        _guideScratch.Clear();
        CollectGuideChildren(owner, _guideScratch);
        if (_guideScratch.Count == 0)
            AutoGuidePoints(owner, _guideScratch);

        if (_guideScratch.Count == Dynamics.GuideLocals.Count)
        {
            bool same = true;
            for (int i = 0; i < _guideScratch.Count; i++)
            {
                if (_guideScratch[i] != Dynamics.GuideLocals[i])
                {
                    same = false;
                    break;
                }
            }

            if (same)
                return;
        }

        Dynamics.ClearGuidePoints();
        for (int i = 0; i < _guideScratch.Count; i++)
            Dynamics.AddGuidePoint(_guideScratch[i]);

        _settingsMass = -1f;
    }

    private static void CollectGuideChildren(IWorldElement parent, List<Vector3> guides)
    {
        foreach (var child in parent.Children)
        {
            if (child.GetComponent<RailGuidePointComponent>() is null)
                continue;

            // A guide child might be nested under a visual element; use its
            // position relative to the carrier, which is its local transform
            // when it is a direct child (the normal authoring case).
            Vector3 local = child.Parent == parent
                ? child.LocalTransform.Position
                : Vector3.Zero;
            guides.Add(local);
        }
    }

    private static void AutoGuidePoints(IWorldElement owner, List<Vector3> guides)
    {
        var collider = owner.GetComponent<ColliderComponent>();
        float height = collider?.Height ?? 2f;
        float depth = collider?.Depth ?? 4f;
        float y = -height * 0.5f;
        float z = MathF.Max(0.5f, depth * 0.3f);
        guides.Add(new Vector3(0f, y, -z));
        guides.Add(new Vector3(0f, y, z));
    }

    private void EnsureSettings(IWorldElement owner, IPhysicsBody body, RailTrackComponent track)
    {
        float mass = owner.GetComponent<RigidBodyComponent>()?.Mass ?? 0f;
        if (mass <= 0f)
            mass = body.Mass;
        if (mass <= 0f)
            mass = 1_000f;

        float gauge = Gauge > 0f ? Gauge : track.Gauge;

        if (_settingsMass != mass || _settingsGauge != gauge || _settingsCount != Dynamics.GuidePointCount)
        {
            var settings = RailGuideSettings.ForMass(mass, Dynamics.GuidePointCount, gauge);
            settings.Adhesion = Adhesion;
            settings.DerailRatio = DerailRatio;
            Dynamics.Settings = settings;
            _settingsMass = mass;
            _settingsGauge = gauge;
            _settingsCount = Dynamics.GuidePointCount;
        }
        else
        {
            // Keep live tuning edits effective.
            Dynamics.Settings.Adhesion = Adhesion;
            Dynamics.Settings.DerailRatio = DerailRatio;
        }
    }

    private void NotifyDerailIfNeeded()
    {
        if (!Dynamics.IsDerailed || _wasDerailed)
            return;

        _wasDerailed = true;
        Derailed?.Invoke(this, Dynamics.DerailReason);
    }

    private static void WriteElementPose(IWorldElement owner, Vector3 worldPosition, Quaternion worldRotation)
    {
        Vector3 localPosition = worldPosition;
        Quaternion localRotation = worldRotation;

        if (owner.Parent is { } parent)
        {
            Matrix4x4 parentWorld = parent.WorldTransform;
            if (Matrix4x4.Decompose(parentWorld, out _, out Quaternion parentRotation, out Vector3 parentPosition))
            {
                Quaternion inverse = Quaternion.Inverse(parentRotation);
                localPosition = Vector3.Transform(worldPosition - parentPosition, inverse);
                localRotation = Quaternion.Normalize(inverse * worldRotation);
            }
        }

        var local = owner.LocalTransform;
        owner.LocalTransform = new TRS(localPosition, localRotation, local.Scale);
    }

    public override IWorldElement BuildUI() => new Element();
}
