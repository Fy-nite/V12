using System;
using System.Collections.Generic;
using System.Numerics;

namespace V12.Vehicle.Rail;

/// <summary>
/// One authored path point. <see cref="TangentIn"/> and <see cref="TangentOut"/>
/// are Bezier handles stored as offsets from the point's position; when both are
/// zero the two adjacent segments are straight lines. <see cref="RollDegrees"/>
/// banks the track around its tangent (positive rolls the right edge down).
/// <see cref="UpHint"/> is the point orientation's up axis: the frame up is
/// interpolated from neighbouring hints (zero means world up), so rotating a
/// point around the track direction banks the track there. <see cref="RollDegrees"/>
/// is applied on top of the hint. <see cref="ForwardHint"/> with
/// <see cref="OrientHandles"/> lets a rotated point steer the curve by
/// orientation alone: any zero handle is derived from the forward axis
/// (scaled to a third of the segment chord), so duplicating points and
/// rotating each element bends the track with no handle editing. Explicit
/// non-zero handles always win over the derived ones.
/// </summary>
public readonly record struct RailPathPoint(
    Vector3 Position,
    Vector3 TangentIn,
    Vector3 TangentOut,
    float RollDegrees = 0f,
    Vector3 UpHint = default,
    Vector3 ForwardHint = default,
    bool OrientHandles = false);

/// <summary>The rail's orthonormal frame at one position along the track.</summary>
public readonly record struct RailFrame(
    Vector3 Position,
    Vector3 Tangent,
    Vector3 Right,
    Vector3 Up,
    float Curvature);

/// <summary>A projected rail position: distance along the track plus its frame.</summary>
public readonly record struct RailSample(float S, RailFrame Frame);

/// <summary>
/// A compiled rail curve: cubic Bezier and straight segments, arc-length
/// parameterised so <see cref="Sample"/> advances at a constant distance per
/// unit <c>s</c> regardless of how control points are spaced.
/// <para>
/// Pure geometry with no components or physics. It only needs the world-space
/// control points; <see cref="RailTrackComponent"/> compiles one whenever its
/// authoring points change. Each segment keeps a uniform-in-<c>t</c> chord table
/// (about 25 cm per entry) that drives both arc-length lookup and projection,
/// and projection refines the nearest table entry with a ternary search on the
/// segment so the result lands on the true curve.
/// </para>
/// </summary>
public sealed class RailPath
{
    private sealed class Segment
    {
        public bool Linear;
        public Vector3 P0, P1, P2, P3;
        public Vector3 Up0, Up1;
        public float Roll0, Roll1;
        public float StartS;
        public float Length;
        public float[] TableS = Array.Empty<float>();
        public int Divisions;
    }

    private readonly List<Segment> _segments = new();
    private readonly List<Vector3> _projectionPositions = new();
    private readonly List<float> _projectionS = new();
    private readonly List<int> _projectionSegment = new();
    private readonly List<float> _projectionT = new();

    public bool Closed { get; private set; }
    public float Length { get; private set; }
    public int SegmentCount => _segments.Count;

    private const float TargetChord = 0.25f;
    private const int MinDivisions = 8;
    private const int MaxDivisions = 512;

    private RailPath() { }

    /// <summary>
    /// Compiles ordered control points into a path. An open path needs at least
    /// two points; a closed path connects the last point back to the first.
    /// </summary>
    public static RailPath Create(IReadOnlyList<RailPathPoint> points, bool closed)
    {
        ArgumentNullException.ThrowIfNull(points);

        int count = points.Count;
        int segmentCount = closed ? count : count - 1;
        if (segmentCount < 1)
            throw new ArgumentException("A rail path needs at least two points.", nameof(points));

        var path = new RailPath { Closed = closed };
        float total = 0f;

        for (int i = 0; i < segmentCount; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % count];
            // Orientation-derived handles: a rotated point steers the curve
            // with its forward axis when the authored handle is zero.
            float chord = Vector3.Distance(a.Position, b.Position);
            Vector3 tangentOut = DerivedHandle(a.TangentOut, a.ForwardHint, a.OrientHandles, chord);
            Vector3 tangentIn = DerivedHandle(b.TangentIn, b.ForwardHint, b.OrientHandles, chord, incoming: true);
            bool linear = tangentOut.LengthSquared() < 1e-8f && tangentIn.LengthSquared() < 1e-8f;

            var segment = new Segment
            {
                Linear = linear,
                P0 = a.Position,
                P1 = a.Position + tangentOut,
                P2 = b.Position + tangentIn,
                P3 = b.Position,
                Roll0 = a.RollDegrees * MathF.PI / 180f,
                Roll1 = b.RollDegrees * MathF.PI / 180f,
                Up0 = a.UpHint.LengthSquared() > 1e-10f ? Vector3.Normalize(a.UpHint) : Vector3.UnitY,
                Up1 = b.UpHint.LengthSquared() > 1e-10f ? Vector3.Normalize(b.UpHint) : Vector3.UnitY,
                StartS = total,
            };

            float polygon = Vector3.Distance(segment.P0, segment.P1)
                            + Vector3.Distance(segment.P1, segment.P2)
                            + Vector3.Distance(segment.P2, segment.P3);
            int divisions = Math.Clamp((int)MathF.Ceiling(polygon / TargetChord), MinDivisions, MaxDivisions);
            segment.Divisions = divisions;
            segment.TableS = new float[divisions + 1];

            Vector3 previous = Evaluate(segment, 0f);
            segment.TableS[0] = 0f;
            float accumulated = 0f;
            for (int j = 1; j <= divisions; j++)
            {
                Vector3 current = Evaluate(segment, (float)j / divisions);
                accumulated += Vector3.Distance(previous, current);
                segment.TableS[j] = accumulated;
                previous = current;
            }

            segment.Length = accumulated;
            total += accumulated;
            path._segments.Add(segment);
        }

        path.Length = MathF.Max(total, 1e-3f);

        // Flatten the segment tables into one projection list.
        for (int s = 0; s < path._segments.Count; s++)
        {
            var segment = path._segments[s];
            for (int j = 0; j <= segment.Divisions; j++)
            {
                float t = (float)j / segment.Divisions;
                path._projectionPositions.Add(Evaluate(segment, t));
                path._projectionS.Add(segment.StartS + segment.TableS[j]);
                path._projectionSegment.Add(s);
                path._projectionT.Add(t);
            }
        }

        return path;
    }

    /// <summary>World frame at distance <paramref name="s"/> along the track.</summary>
    public RailFrame Sample(float s)
    {
        if (_segments.Count == 0)
            return new RailFrame(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, 0f);

        s = NormalizeS(s);

        Segment segment = _segments[_segments.Count - 1];
        for (int i = 0; i < _segments.Count; i++)
        {
            var candidate = _segments[i];
            if (s < candidate.StartS + candidate.Length || i == _segments.Count - 1)
            {
                segment = candidate;
                break;
            }
        }

        float localS = Math.Clamp(s - segment.StartS, 0f, segment.Length);
        return BuildFrame(segment, TAtS(segment, localS));
    }

    /// <summary>
    /// Finds the closest point on the rail. When a finite <paramref name="hint"/>
    /// is supplied the search is limited to <paramref name="hintWindow"/> metres
    /// either side of it, which keeps a carrier on one branch of a track that
    /// crosses itself; pass <see cref="float.NaN"/> (or a non-positive window)
    /// for a global search.
    /// </summary>
    public RailSample Project(Vector3 point, float hint = float.NaN, float hintWindow = 12f)
    {
        if (_projectionPositions.Count == 0)
            return new RailSample(0f, Sample(0f));

        bool global = !float.IsFinite(hint) || hintWindow <= 0f;

        int best = -1;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < _projectionPositions.Count; i++)
        {
            float s = _projectionS[i];
            if (!global && SDelta(s, hint) > hintWindow)
                continue;

            Vector3 offset = _projectionPositions[i] - point;
            float distance = offset.LengthSquared();
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }

        if (best < 0)
        {
            // The window missed every sample (teleport or a very short path):
            // fall back to a global search rather than reporting no contact.
            for (int i = 0; i < _projectionPositions.Count; i++)
            {
                Vector3 offset = _projectionPositions[i] - point;
                float distance = offset.LengthSquared();
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }
        }

        if (best < 0)
            return new RailSample(0f, Sample(0f));

        int segmentIndex = _projectionSegment[best];
        var segment = _segments[segmentIndex];
        float tCenter = _projectionT[best];
        float span = 1f / Math.Max(1, segment.Divisions);

        float left = Math.Clamp(tCenter - span, 0f, 1f);
        float right = Math.Clamp(tCenter + span, 0f, 1f);

        // Ternary search on the squared distance within the bracket. Twelve
        // iterations shrink it by (2/3)^12, well under a millimetre on a
        // 100 m segment.
        for (int i = 0; i < 14; i++)
        {
            float m1 = left + (right - left) / 3f;
            float m2 = right - (right - left) / 3f;
            float d1 = Vector3.DistanceSquared(Evaluate(segment, m1), point);
            float d2 = Vector3.DistanceSquared(Evaluate(segment, m2), point);
            if (d1 < d2)
                right = m2;
            else
                left = m1;
        }

        float tBest = (left + right) * 0.5f;
        float sBest = segment.StartS + SAtT(segment, tBest);
        if (Closed)
            sBest = NormalizeS(sBest);
        return new RailSample(sBest, BuildFrame(segment, tBest));
    }

    /// <summary>Closest point on the whole path, ignoring any continuity hint.</summary>
    public RailSample ProjectGlobal(Vector3 point) => Project(point, float.NaN, 0f);

    /// <summary>Shortest signed distance from <paramref name="s"/> to <paramref name="target"/> along the path.</summary>
    public float SDelta(float s, float target)
    {
        float delta = s - target;
        if (!Closed)
            return MathF.Abs(delta);

        float half = Length * 0.5f;
        delta %= Length;
        if (delta > half) delta -= Length;
        else if (delta < -half) delta += Length;
        return MathF.Abs(delta);
    }

    private static Vector3 DerivedHandle(Vector3 authored, Vector3 forwardHint, bool orientHandles, float chord, bool incoming = false)
    {
        if (authored.LengthSquared() > 1e-8f || !orientHandles || forwardHint.LengthSquared() < 1e-10f)
            return authored;

        Vector3 forward = Vector3.Normalize(forwardHint);
        float length = MathF.Max(chord, 0f) / 3f;
        return incoming ? -forward * length : forward * length;
    }

    private float NormalizeS(float s)
    {
        if (Closed)
        {
            s %= Length;
            if (s < 0f)
                s += Length;
            return s;
        }

        return Math.Clamp(s, 0f, Length);
    }

    private static float TAtS(Segment segment, float localS)
    {
        var table = segment.TableS;
        int divisions = segment.Divisions;
        if (localS <= 0f) return 0f;
        if (localS >= segment.Length) return 1f;

        int lo = 0;
        int hi = divisions;
        while (lo + 1 < hi)
        {
            int mid = (lo + hi) >> 1;
            if (table[mid] <= localS) lo = mid;
            else hi = mid;
        }

        float span = table[hi] - table[lo];
        float frac = span > 1e-7f ? (localS - table[lo]) / span : 0f;
        return (lo + frac) / divisions;
    }

    private static float SAtT(Segment segment, float t)
    {
        int divisions = segment.Divisions;
        float scaled = Math.Clamp(t, 0f, 1f) * divisions;
        int lo = Math.Min(divisions - 1, (int)MathF.Floor(scaled));
        float frac = scaled - lo;
        return segment.TableS[lo] + (segment.TableS[lo + 1] - segment.TableS[lo]) * frac;
    }

    private static RailFrame BuildFrame(Segment segment, float t)
    {
        Vector3 position = Evaluate(segment, t);
        Vector3 derivative = Derivative(segment, t);
        Vector3 tangent = derivative.LengthSquared() > 1e-10f
            ? Vector3.Normalize(derivative)
            : -Vector3.UnitZ;

        // Base up: interpolate the endpoint up hints (point orientation), then
        // project perpendicular to the tangent. Zero hints were stored as
        // world up at compile time, so unrotated points keep the old frame.
        Vector3 hintedUp = segment.Up0 + (segment.Up1 - segment.Up0) * t;
        if (hintedUp.LengthSquared() < 1e-6f)
            hintedUp = Vector3.UnitY;

        Vector3 up0 = hintedUp - tangent * Vector3.Dot(hintedUp, tangent);
        if (up0.LengthSquared() < 1e-6f)
        {
            // The hint is parallel to the tangent (a vertical segment with a
            // world-up hint): fall back to projecting world up, then a stable
            // perpendicular, so the frame stays orthonormal.
            up0 = Vector3.UnitY - tangent * Vector3.Dot(Vector3.UnitY, tangent);
            if (up0.LengthSquared() < 1e-6f)
                up0 = Vector3.UnitX - tangent * Vector3.Dot(Vector3.UnitX, tangent);
        }

        up0 = Vector3.Normalize(up0);
        Vector3 right0 = Vector3.Normalize(Vector3.Cross(tangent, up0));

        float roll = segment.Roll0 + (segment.Roll1 - segment.Roll0) * t;
        Vector3 up = up0;
        Vector3 right = right0;
        if (MathF.Abs(roll) > 1e-5f)
        {
            float c = MathF.Cos(roll);
            float s = MathF.Sin(roll);
            up = Vector3.Normalize(up0 * c + right0 * s);
            right = Vector3.Normalize(Vector3.Cross(tangent, up));
        }

        float curvature = segment.Linear ? 0f : ComputeCurvature(segment, t, tangent, right);
        return new RailFrame(position, tangent, right, up, curvature);
    }

    private static float ComputeCurvature(Segment segment, float t, Vector3 tangent, Vector3 right)
    {
        Vector3 first = Derivative(segment, t);
        float speed = first.Length();
        if (speed < 1e-4f)
            return 0f;

        float u = 1f - t;
        Vector3 second = 6f * u * (segment.P2 - 2f * segment.P1 + segment.P0)
                         + 6f * t * (segment.P3 - 2f * segment.P2 + segment.P1);

        Vector3 tangentChange = second - tangent * Vector3.Dot(second, tangent);
        return Vector3.Dot(tangentChange, right) / (speed * speed);
    }

    private static Vector3 Evaluate(in Segment segment, float t)
    {
        if (segment.Linear)
            return Vector3.Lerp(segment.P0, segment.P3, t);

        float u = 1f - t;
        return segment.P0 * (u * u * u)
               + segment.P1 * (3f * u * u * t)
               + segment.P2 * (3f * u * t * t)
               + segment.P3 * (t * t * t);
    }

    private static Vector3 Derivative(in Segment segment, float t)
    {
        if (segment.Linear)
            return segment.P3 - segment.P0;

        float u = 1f - t;
        return (segment.P1 - segment.P0) * (3f * u * u)
               + (segment.P2 - segment.P1) * (6f * u * t)
               + (segment.P3 - segment.P2) * (3f * t * t);
    }
}
