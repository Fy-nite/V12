using System;
using System.Collections.Generic;
using System.Numerics;
using MongoDB.Bson.Serialization.Attributes;
using V12.Basic.Building;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Vehicle.Rail;

/// <summary>
/// Sweeps generated geometry along a <see cref="RailTrackComponent"/> and keeps
/// it in sync with the track. Edit a rail point at runtime (move it, change its
/// handles) and the track's version bumps; this component regenerates the mesh
/// on the next tick, so rails can be laid out and reshaped while the game runs.
/// <para>
/// Two rails sit at <c>±Gauge/2</c> with their tops on the rail contact line
/// (the path itself), so a carriage's body bottom rests on the visible rail.
/// Set <see cref="DoubleRail"/> to false for a monorail beam or cable, and
/// <see cref="SleeperSpacing"/> above zero to add cross sleepers.
/// </para>
/// </summary>
[ComponentEntry("PHYSICS", "Rail Track Render", SortOrder = 26, Icon = "route")]
public sealed class RailTrackRenderComponent : ComponentBase
{
    public override string Name => "Rail Track Render";
    public override string Description => "Generated rail geometry that rebuilds when the track is edited";

    public bool DoubleRail { get; set; } = true;
    public float RailWidth { get; set; } = 0.09f;
    public float RailHeight { get; set; } = 0.16f;

    /// <summary>Width of the single swept beam when <see cref="DoubleRail"/> is false.</summary>
    public float BeamWidth { get; set; } = 0.45f;

    /// <summary>Distance between sweep rings along the rail, metres.</summary>
    public float SampleSpacing { get; set; } = 0.5f;

    /// <summary>Distance between sleepers, metres. Zero disables sleepers.</summary>
    public float SleeperSpacing { get; set; }

    public float SleeperHeight { get; set; } = 0.08f;
    public float SleeperDepth { get; set; } = 0.22f;
    public float SleeperOverhang { get; set; } = 0.22f;

    [BsonIgnore]
    public MeshComponent? Mesh { get; private set; }

    [BsonIgnore]
    public IWorldElement? MeshElement { get; private set; }

    [BsonIgnore]
    public int BuiltVersion { get; private set; } = -1;

    [BsonIgnore]
    public int RebuildCount { get; private set; }

    private RailTrackComponent? _track;
    private int _builtVersion = -1;
    private bool _hasSignature;
    private bool _sigDoubleRail;
    private float _sigGauge;
    private float _sigRailWidth;
    private float _sigRailHeight;
    private float _sigBeamWidth;
    private float _sigSpacing;
    private float _sigSleeperSpacing;
    private float _sigSleeperHeight;
    private float _sigSleeperDepth;
    private float _sigSleeperOverhang;
    private bool _attached;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _attached = true;
        _track = worldElement.GetComponent<RailTrackComponent>();
        EnsureVisual();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        _attached = false;
        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        if (!_attached || Owner is not { } owner)
            return;

        _track ??= owner.GetComponent<RailTrackComponent>();
        if (_track is not { } track)
            return;

        EnsureVisual();
        if (Mesh is null)
            return;

        RailPath path = track.Path;
        float gauge = MathF.Max(0.05f, track.Gauge);

        bool changed = !_hasSignature
                       || _builtVersion != track.Version
                       || _sigDoubleRail != DoubleRail
                       || _sigGauge != gauge
                       || _sigRailWidth != RailWidth
                       || _sigRailHeight != RailHeight
                       || _sigBeamWidth != BeamWidth
                       || _sigSpacing != SampleSpacing
                       || _sigSleeperSpacing != SleeperSpacing
                       || _sigSleeperHeight != SleeperHeight
                       || _sigSleeperDepth != SleeperDepth
                       || _sigSleeperOverhang != SleeperOverhang;

        if (!changed)
            return;

        Rebuild(owner, track, path, gauge);

        _hasSignature = true;
        _builtVersion = track.Version;
        _sigDoubleRail = DoubleRail;
        _sigGauge = gauge;
        _sigRailWidth = RailWidth;
        _sigRailHeight = RailHeight;
        _sigBeamWidth = BeamWidth;
        _sigSpacing = SampleSpacing;
        _sigSleeperSpacing = SleeperSpacing;
        _sigSleeperHeight = SleeperHeight;
        _sigSleeperDepth = SleeperDepth;
        _sigSleeperOverhang = SleeperOverhang;

        BuiltVersion = track.Version;
        RebuildCount++;
    }

    private void EnsureVisual()
    {
        if (Mesh is not null || Owner is not { } owner)
            return;

        IWorldElement? child = owner.FindChildByName("RailMesh");
        if (child is null)
        {
            var element = new Element("RailMesh");
            owner.AddChild(element);
            child = element;
        }

        MeshComponent? mesh = child.GetComponent<MeshComponent>();
        if (mesh is null)
        {
            mesh = new MeshComponent(MeshShape.Custom);
            child.AddComponent(mesh);
        }

        if (child.GetComponent<MeshRendererComponent>() is null)
            child.AddComponent(new MeshRendererComponent { Mesh = mesh });

        if (child.GetComponent<MaterialComponent>() is null)
            child.AddMaterial(0.22f, 0.23f, 0.25f, 1f, metallic: 0.6f, roughness: 0.55f);

        Mesh = mesh;
        MeshElement = child;
    }

    private void Rebuild(IWorldElement owner, RailTrackComponent track, RailPath path, float gauge)
    {
        float length = path.Length;
        bool closed = path.Closed;
        float spacing = Math.Clamp(SampleSpacing, 0.1f, 10f);

        int spans = Math.Max(1, (int)MathF.Ceiling(length / spacing));
        if (closed)
            spans = Math.Max(spans, 3);

        int ringCount = closed ? spans : spans + 1;
        var frames = new RailFrame[ringCount];
        for (int i = 0; i < ringCount; i++)
        {
            float s = (float)i / spans * length;
            frames[i] = path.Sample(s);
        }

        Matrix4x4 inverse = Matrix4x4.Invert(owner.WorldTransform, out Matrix4x4 inv)
            ? inv
            : Matrix4x4.Identity;
        var builder = new SweepBuilder(inverse);

        if (DoubleRail)
        {
            float half = gauge * 0.5f;
            float halfWidth = MathF.Max(0.005f, RailWidth * 0.5f);
            float height = MathF.Max(0.01f, RailHeight);
            builder.AddSweptBox(frames, closed, -half, halfWidth, -height, 0f);
            builder.AddSweptBox(frames, closed, half, halfWidth, -height, 0f);
        }
        else
        {
            float halfWidth = MathF.Max(0.005f, BeamWidth * 0.5f);
            float height = MathF.Max(0.01f, RailHeight);
            builder.AddSweptBox(frames, closed, 0f, halfWidth, -height, 0f);
        }

        if (SleeperSpacing > 0.05f && DoubleRail)
        {
            float halfSpan = gauge * 0.3f + MathF.Max(0.005f, RailWidth * 0.5f) + SleeperOverhang;
            float halfDepth = MathF.Max(0.02f, SleeperDepth * 0.5f);
            float railBottom = -MathF.Max(0.01f, RailHeight);
            float sleeperBottom = railBottom - MathF.Max(0.01f, SleeperHeight);

            float step = MathF.Max(0.15f, SleeperSpacing);
            float start = closed ? step * 0.5f : MathF.Min(step * 0.5f, length * 0.5f);
            int guard = 0;
            for (float s = start; s < length && guard < 20_000; s += step, guard++)
            {
                RailFrame frame = path.Sample(s);
                builder.AddOrientedBox(frame, -halfSpan, halfSpan, -halfDepth, halfDepth, sleeperBottom, railBottom);
            }
        }

        double[] points = builder.Points.ToArray();
        uint[] indices = builder.Indices.ToArray();

        if (Mesh is { } mesh)
        {
            mesh.Shape = MeshShape.Custom;
            mesh.CustomMeshPoints = points;
            mesh.CustomIndices = indices;
        }
    }

    private sealed class SweepBuilder
    {
        public readonly List<double> Points = new();
        public readonly List<uint> Indices = new();
        private readonly Matrix4x4 _inverse;

        public SweepBuilder(Matrix4x4 inverse)
        {
            _inverse = inverse;
        }

        private uint Add(Vector3 worldPoint)
        {
            Vector3 local = Vector3.Transform(worldPoint, _inverse);
            Points.Add(local.X);
            Points.Add(local.Y);
            Points.Add(local.Z);
            return (uint)(Points.Count / 3 - 1);
        }

        private Vector3 GetPoint(uint index)
        {
            int i = (int)index * 3;
            return new Vector3((float)Points[i], (float)Points[i + 1], (float)Points[i + 2]);
        }

        private void AddQuad(uint a, uint b, uint c, uint d, Vector3 outwardWorld)
        {
            Vector3 pa = GetPoint(a);
            Vector3 pb = GetPoint(b);
            Vector3 pc = GetPoint(c);
            Vector3 outward = Vector3.TransformNormal(outwardWorld, _inverse);
            Vector3 normal = Vector3.Cross(pb - pa, pc - pa);

            if (Vector3.Dot(normal, outward) >= 0f)
            {
                Indices.Add(a); Indices.Add(b); Indices.Add(c);
                Indices.Add(a); Indices.Add(c); Indices.Add(d);
            }
            else
            {
                Indices.Add(a); Indices.Add(c); Indices.Add(b);
                Indices.Add(a); Indices.Add(d); Indices.Add(c);
            }
        }

        public void AddSweptBox(
            RailFrame[] frames,
            bool closed,
            float lateralCenter,
            float halfWidth,
            float bottomOffset,
            float topOffset)
        {
            int count = frames.Length;
            if (count < 2)
                return;

            var ring = new uint[count * 4];
            for (int i = 0; i < count; i++)
            {
                RailFrame frame = frames[i];
                Vector3 c0 = frame.Position + frame.Right * (lateralCenter - halfWidth) + frame.Up * bottomOffset;
                Vector3 c1 = frame.Position + frame.Right * (lateralCenter + halfWidth) + frame.Up * bottomOffset;
                Vector3 c2 = frame.Position + frame.Right * (lateralCenter + halfWidth) + frame.Up * topOffset;
                Vector3 c3 = frame.Position + frame.Right * (lateralCenter - halfWidth) + frame.Up * topOffset;

                int baseIndex = i * 4;
                ring[baseIndex + 0] = Add(c0);
                ring[baseIndex + 1] = Add(c1);
                ring[baseIndex + 2] = Add(c2);
                ring[baseIndex + 3] = Add(c3);
            }

            int linkCount = closed ? count : count - 1;
            for (int k = 0; k < linkCount; k++)
            {
                int i = k;
                int j = (k + 1) % count;
                int a = i * 4;
                int b = j * 4;

                Vector3 rightOut = frames[i].Right + frames[j].Right;
                Vector3 upOut = frames[i].Up + frames[j].Up;

                AddQuad(ring[a + 0], ring[a + 1], ring[b + 1], ring[b + 0], -upOut);
                AddQuad(ring[a + 1], ring[a + 2], ring[b + 2], ring[b + 1], rightOut);
                AddQuad(ring[a + 2], ring[a + 3], ring[b + 3], ring[b + 2], upOut);
                AddQuad(ring[a + 3], ring[a + 0], ring[b + 0], ring[b + 3], -rightOut);
            }

            if (!closed)
            {
                int last = (count - 1) * 4;
                AddQuad(ring[0], ring[1], ring[2], ring[3], -frames[0].Tangent);
                AddQuad(ring[last], ring[last + 1], ring[last + 2], ring[last + 3], frames[count - 1].Tangent);
            }
        }

        public void AddOrientedBox(
            in RailFrame frame,
            float lateralMin,
            float lateralMax,
            float tangentMin,
            float tangentMax,
            float upMin,
            float upMax)
        {
            var corners = new uint[8];
            for (int sx = 0; sx < 2; sx++)
            for (int st = 0; st < 2; st++)
            for (int su = 0; su < 2; su++)
            {
                Vector3 world = frame.Position
                                + frame.Right * (sx == 0 ? lateralMin : lateralMax)
                                + frame.Tangent * (st == 0 ? tangentMin : tangentMax)
                                + frame.Up * (su == 0 ? upMin : upMax);
                corners[sx | (st << 1) | (su << 2)] = Add(world);
            }

            Vector3 right = frame.Right;
            Vector3 forward = frame.Tangent;
            Vector3 up = frame.Up;

            AddQuad(corners[0], corners[2], corners[6], corners[4], -right);
            AddQuad(corners[1], corners[5], corners[7], corners[3], right);
            AddQuad(corners[0], corners[1], corners[5], corners[4], -forward);
            AddQuad(corners[2], corners[6], corners[7], corners[3], forward);
            AddQuad(corners[0], corners[2], corners[3], corners[1], -up);
            AddQuad(corners[4], corners[5], corners[7], corners[6], up);
        }
    }

    public override IWorldElement BuildUI() => new Element();
}
