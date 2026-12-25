using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Vehicle.Rail;

/// <summary>
/// A generic rail: anything that runs on a path (trains, trams, monorails, ski
/// lifts, coasters) attaches to this component, not the other way around.
/// <para>
/// The rail is compiled from the direct child elements that carry
/// <see cref="RailPointComponent"/>, in child order. Editing a point's position,
/// handles or roll at runtime is picked up automatically: <see cref="Version"/>
/// bumps whenever the authored data changes, and both <see cref="Sample"/> and
/// the render component rebuild from the new curve. Set <see cref="Closed"/> for
/// a loop.
/// </para>
/// </summary>
[ComponentEntry("PHYSICS", "Rail Track", SortOrder = 19, Icon = "route")]
public sealed class RailTrackComponent : ComponentBase
{
    public override string Name => "Rail Track";
    public override string Description => "A compiled rail path from child rail points; guides rail carriers";

    /// <summary>Connect the last point back to the first, making a loop.</summary>
    public bool Closed { get; set; }

    /// <summary>Nominal distance between the two rails, metres. Visuals read this too.</summary>
    public float Gauge { get; set; } = 1.435f;

    /// <summary>Increments every time the compiled path is rebuilt after an edit.</summary>
    public int Version { get; private set; }

    /// <summary>The compiled curve. Rebuilt automatically when the authoring points change.</summary>
    public RailPath Path
    {
        get
        {
            EnsurePath();
            return _path!;
        }
    }

    public float Length => Path.Length;

    private RailPath? _path;
    private readonly List<IWorldElement> _points = new();
    private Vector3[] _lastPositions = Array.Empty<Vector3>();
    private Vector3[] _lastTangentIn = Array.Empty<Vector3>();
    private Vector3[] _lastTangentOut = Array.Empty<Vector3>();
    private Vector3[] _lastUps = Array.Empty<Vector3>();
    private Vector3[] _lastForwards = Array.Empty<Vector3>();
    private bool[] _lastOrientHandles = Array.Empty<bool>();
    private float[] _lastRoll = Array.Empty<float>();
    private bool _lastClosed;
    private bool _hasStamp;

    public override void Update(float deltaTime)
    {
        if (Owner is null)
            return;

        EnsurePath();
    }

    /// <summary>Frame at distance <paramref name="s"/> along the rail.</summary>
    public RailFrame Sample(float s) => Path.Sample(s);

    /// <summary>Closest point on the rail, optionally limited to a window around a continuity hint.</summary>
    public RailSample Project(Vector3 point, float hint = float.NaN, float hintWindow = 12f)
        => Path.Project(point, hint, hintWindow);

    /// <summary>Closest point on the whole rail, ignoring any branch hint.</summary>
    public RailSample ProjectGlobal(Vector3 point) => Path.ProjectGlobal(point);

    /// <summary>Force a rebuild on the next access.</summary>
    public void InvalidatePath()
    {
        _hasStamp = false;
        _points.Clear();
    }

    private void EnsurePath()
    {
        if (Owner is null)
            return;

        CollectPoints(Owner, _points);

        int count = _points.Count;
        bool changed = !_hasStamp || _path is null || _lastClosed != Closed || count != _lastPositions.Length;
        bool valid = count >= (Closed ? 2 : 2);

        if (!changed)
        {
            for (int i = 0; i < count; i++)
            {
                ReadPoint(_points[i], out Vector3 position, out Vector3 tangentIn, out Vector3 tangentOut, out float roll, out Vector3 up, out Vector3 forward, out bool orientHandles);
                if (position != _lastPositions[i]
                    || tangentIn != _lastTangentIn[i]
                    || tangentOut != _lastTangentOut[i]
                    || roll != _lastRoll[i]
                    || up != _lastUps[i]
                    || forward != _lastForwards[i]
                    || orientHandles != _lastOrientHandles[i])
                {
                    changed = true;
                    break;
                }
            }
        }

        if (!changed)
            return;

        _hasStamp = true;
        _lastClosed = Closed;
        _lastPositions = new Vector3[count];
        _lastTangentIn = new Vector3[count];
        _lastTangentOut = new Vector3[count];
        _lastUps = new Vector3[count];
        _lastForwards = new Vector3[count];
        _lastOrientHandles = new bool[count];
        _lastRoll = new float[count];

        var pathPoints = new List<RailPathPoint>(count);
        for (int i = 0; i < count; i++)
        {
            ReadPoint(_points[i], out Vector3 position, out Vector3 tangentIn, out Vector3 tangentOut, out float roll, out Vector3 up, out Vector3 forward, out bool orientHandles);
            _lastPositions[i] = position;
            _lastTangentIn[i] = tangentIn;
            _lastTangentOut[i] = tangentOut;
            _lastUps[i] = up;
            _lastForwards[i] = forward;
            _lastOrientHandles[i] = orientHandles;
            _lastRoll[i] = roll;

            if (valid)
                pathPoints.Add(new RailPathPoint(position, tangentIn, tangentOut, roll, up, forward, orientHandles));
        }

        if (!valid)
            return;

        _path = RailPath.Create(pathPoints, Closed);
        Version++;
    }

    private static void CollectPoints(IWorldElement parent, List<IWorldElement> points)
    {
        points.Clear();
        foreach (var child in parent.Children)
        {
            if (child.GetComponent<RailPointComponent>() is not null)
                points.Add(child);
        }
    }

    private static void ReadPoint(
        IWorldElement element,
        out Vector3 position,
        out Vector3 tangentIn,
        out Vector3 tangentOut,
        out float roll,
        out Vector3 up,
        out Vector3 forward,
        out bool orientHandles)
    {
        Matrix4x4 world = element.WorldTransform;
        position = world.Translation;

        Quaternion rotation = Quaternion.Identity;
        if (Matrix4x4.Decompose(world, out _, out Quaternion decomposed, out _))
            rotation = decomposed;

        // The point's world Y axis is its up hint: rotating the point around
        // the track direction banks the frame there, even with zero handles.
        up = Vector3.Transform(Vector3.UnitY, rotation);

        // The point's world forward axis (-Z) steers the tangent at the point
        // when handles are left zero - but only for points someone actually
        // rotated. Unrotated (identity local rotation) builder/editor points
        // keep straight segments between their positions, so a track running
        // along +X is not bent toward -Z by a default forward hint.
        forward = Vector3.Transform(-Vector3.UnitZ, rotation);
        Quaternion localRotation = element.LocalTransform.Rotation;
        orientHandles = localRotation != Quaternion.Identity
                        && localRotation != default
                        && localRotation.LengthSquared() > 1e-6f;

        var component = element.GetComponent<RailPointComponent>();
        if (component is null)
        {
            tangentIn = Vector3.Zero;
            tangentOut = Vector3.Zero;
            roll = 0f;
            return;
        }

        tangentIn = Vector3.Transform(component.TangentIn, rotation);
        tangentOut = Vector3.Transform(component.TangentOut, rotation);
        roll = component.RollDegrees;
    }

    public override IWorldElement BuildUI() => new Element();
}
