using System;
using System.Numerics;
using Assimp;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace AtmospherePlanets;

/// <summary>Which simple, painted surface a demo planet uses.</summary>
public enum PlanetSurfaceStyle
{
    Earth,
    Mars,
    Moon,
}

/// <summary>
/// Tessellated UV sphere with baked vertex colours. The demo uses this instead
/// of the engine's 16x8 primitive sphere because a planet-sized faceted ball is
/// the first thing the eye notices. The colours are procedural and deterministic
/// so the sample needs no texture assets.
/// </summary>
public sealed class PlanetSphereMesh : ComponentBase, IMeshRenderable
{
    private float _radius = 1f;
    private int _stacks = 48;
    private int _slices = 96;
    private PlanetSurfaceStyle _style = PlanetSurfaceStyle.Earth;

    private double[]? _points;
    private double[]? _uvs;
    private double[]? _normals;
    private double[]? _colors;
    private uint[]? _indices;
    private readonly Material _material = new();

    public PlanetSphereMesh()
    {
        Name = "PlanetSphereMesh";
    }

    public float Radius
    {
        get => _radius;
        set { _radius = MathF.Max(0.001f, value); Invalidate(); }
    }

    public int Stacks
    {
        get => _stacks;
        set { _stacks = Math.Max(6, value); Invalidate(); }
    }

    public int Slices
    {
        get => _slices;
        set { _slices = Math.Max(6, value); Invalidate(); }
    }

    public PlanetSurfaceStyle Style
    {
        get => _style;
        set { if (_style != value) { _style = value; Invalidate(); } }
    }

    public RenderType RenderType => RenderType.Mesh;
    public double[] MeshPoints => _points ??= BuildPoints();
    public uint[] Indices => _indices ??= BuildIndices();
    public double[]? MeshUvs => _uvs ??= BuildUvs();
    public double[]? MeshNormals => _normals ??= BuildNormals();

    /// <summary>
    /// Publish the procedural palette as vertex colours. Turn this off when the
    /// MaterialComponent carries a day-map texture; otherwise the texture is
    /// multiplied by the palette and the continents lose their real colours.
    /// </summary>
    public bool UseVertexColors { get; set; } = true;

    public double[]? MeshColors => UseVertexColors ? (_colors ??= BuildColors()) : null;
    public Material Material => _material;
    public bool IsWorldLocked => true;
    public TRS LocalTransform => default;
    public Matrix4x4 WorldTransform => Owner?.WorldTransform ?? Matrix4x4.Identity;

    public override IWorldElement BuildUI() => new Element();

    private void Invalidate()
    {
        _points = null;
        _uvs = null;
        _normals = null;
        _colors = null;
        _indices = null;
        MarkDirty();
    }

    private double[] BuildPoints()
    {
        var points = new double[(_stacks + 1) * (_slices + 1) * 3];
        int k = 0;
        for (int i = 0; i <= _stacks; i++)
        {
            double phi = Math.PI * i / _stacks;
            double sinPhi = Math.Sin(phi);
            double cosPhi = Math.Cos(phi);
            for (int j = 0; j <= _slices; j++)
            {
                double theta = 2.0 * Math.PI * j / _slices;
                points[k++] = _radius * sinPhi * Math.Cos(theta);
                points[k++] = _radius * cosPhi;
                points[k++] = _radius * sinPhi * Math.Sin(theta);
            }
        }
        return points;
    }

    private double[] BuildNormals()
    {
        var normals = new double[(_stacks + 1) * (_slices + 1) * 3];
        int k = 0;
        for (int i = 0; i <= _stacks; i++)
        {
            double phi = Math.PI * i / _stacks;
            double sinPhi = Math.Sin(phi);
            double cosPhi = Math.Cos(phi);
            for (int j = 0; j <= _slices; j++)
            {
                double theta = 2.0 * Math.PI * j / _slices;
                normals[k++] = sinPhi * Math.Cos(theta);
                normals[k++] = cosPhi;
                normals[k++] = sinPhi * Math.Sin(theta);
            }
        }
        return normals;
    }

    private double[] BuildUvs()
    {
        var uvs = new double[(_stacks + 1) * (_slices + 1) * 2];
        int k = 0;
        for (int i = 0; i <= _stacks; i++)
        {
            double v = (double)i / _stacks;
            for (int j = 0; j <= _slices; j++)
            {
                uvs[k++] = (double)j / _slices;
                uvs[k++] = v;
            }
        }
        return uvs;
    }

    private uint[] BuildIndices()
    {
        var indices = new uint[_stacks * _slices * 6];
        int k = 0;
        for (int i = 0; i < _stacks; i++)
        {
            for (int j = 0; j < _slices; j++)
            {
                uint a = (uint)(i * (_slices + 1) + j);
                uint b = a + (uint)(_slices + 1);

                indices[k++] = a;
                indices[k++] = a + 1;
                indices[k++] = b;
                indices[k++] = a + 1;
                indices[k++] = b + 1;
                indices[k++] = b;
            }
        }
        return indices;
    }

    private double[] BuildColors()
    {
        var colors = new double[(_stacks + 1) * (_slices + 1) * 4];
        int k = 0;

        for (int i = 0; i <= _stacks; i++)
        {
            double phi = Math.PI * i / _stacks;
            double sinPhi = Math.Sin(phi);
            double cosPhi = Math.Cos(phi);

            for (int j = 0; j <= _slices; j++)
            {
                double theta = 2.0 * Math.PI * j / _slices;
                float nx = (float)(sinPhi * Math.Cos(theta));
                float ny = (float)cosPhi;
                float nz = (float)(sinPhi * Math.Sin(theta));

                Vector3 color = _style switch
                {
                    PlanetSurfaceStyle.Mars => MarsColor(nx, ny, nz),
                    PlanetSurfaceStyle.Moon => MoonColor(nx, ny, nz),
                    _ => EarthColor(nx, ny, nz),
                };

                colors[k++] = color.X;
                colors[k++] = color.Y;
                colors[k++] = color.Z;
                colors[k++] = 1.0;
            }
        }

        return colors;
    }

    private static Vector3 EarthColor(float x, float y, float z)
    {
        float lat = MathF.Asin(Math.Clamp(y, -1f, 1f));
        float lon = MathF.Atan2(z, x);

        // A few crossed sine bands make believable continents without a texture
        // and without a random seed that changes between runs.
        float land = MathF.Sin(lon * 3.1f + 0.7f) * MathF.Cos(lat * 2.3f)
                   + 0.55f * MathF.Sin(lon * 5.3f - 1.1f + lat * 1.7f)
                   + 0.35f * MathF.Cos(lat * 4.7f + 0.3f);

        if (MathF.Abs(y) > 0.82f)
            return new Vector3(0.78f, 0.83f, 0.87f);

        if (land > 0.10f)
        {
            float high = Math.Clamp((land - 0.10f) * 1.8f, 0f, 1f);
            return Vector3.Lerp(
                new Vector3(0.09f, 0.27f, 0.10f),
                new Vector3(0.32f, 0.32f, 0.16f),
                high);
        }

        if (land > -0.04f)
            return new Vector3(0.06f, 0.20f, 0.29f);

        return new Vector3(0.025f, 0.075f, 0.17f);
    }

    private static Vector3 MarsColor(float x, float y, float z)
    {
        float lat = MathF.Asin(Math.Clamp(y, -1f, 1f));
        float lon = MathF.Atan2(z, x);
        float mottle = MathF.Sin(lon * 4.7f + lat * 3.1f)
                     * MathF.Cos(lon * 2.3f - lat * 5.7f);

        if (MathF.Abs(y) > 0.86f)
            return new Vector3(0.74f, 0.75f, 0.73f);

        float t = Math.Clamp(0.5f + mottle * 0.35f, 0f, 1f);
        Vector3 dark = new(0.24f, 0.12f, 0.09f);
        Vector3 rust = new(0.56f, 0.27f, 0.16f);
        Vector3 bright = new(0.70f, 0.42f, 0.25f);
        return t < 0.5f
            ? Vector3.Lerp(dark, rust, t * 2f)
            : Vector3.Lerp(rust, bright, (t - 0.5f) * 2f);
    }

    private static Vector3 MoonColor(float x, float y, float z)
    {
        float lat = MathF.Asin(Math.Clamp(y, -1f, 1f));
        float lon = MathF.Atan2(z, x);
        float mottle = MathF.Sin(lon * 6.3f + lat * 4.1f)
                     * MathF.Cos(lon * 3.7f - lat * 7.3f);

        float t = Math.Clamp(0.5f + mottle * 0.3f, 0f, 1f);
        Vector3 dark = new(0.17f, 0.18f, 0.20f);
        Vector3 light = new(0.56f, 0.57f, 0.58f);
        return Vector3.Lerp(dark, light, t);
    }
}
