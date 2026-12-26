using System;
using System.Numerics;
using Assimp;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace V12.Simulation.Components
{
    /// <summary>
    /// Closed UV sphere used as the geometry of a <see cref="SkyDomeComponent"/>.
    /// The sky shader only reads the direction of each vertex, so the mesh
    /// carries no UVs or normals.
    /// </summary>
    public sealed class SkyDomeMesh : ComponentBase, IMeshRenderable
    {
        private float _radius = 900000f;
        private int _stacks = 64;
        private int _slices = 128;
        private double[]? _points;
        private uint[]? _indices;
        private readonly Material _material = new();

        public SkyDomeMesh()
        {
            Name = "SkyDomeMesh";
        }

        /// <summary>Dome radius in metres. Must stay below the camera far clip and beyond every scene object.</summary>
        public float Radius
        {
            get => _radius;
            set
            {
                float v = MathF.Max(1f, value);
                if (MathF.Abs(v - _radius) < 0.5f) return;
                _radius = v;
                Invalidate();
            }
        }

        public int Stacks
        {
            get => _stacks;
            set
            {
                int v = Math.Clamp(value, 8, 128);
                if (v == _stacks) return;
                _stacks = v;
                Invalidate();
            }
        }

        public int Slices
        {
            get => _slices;
            set
            {
                int v = Math.Clamp(value, 8, 256);
                if (v == _slices) return;
                _slices = v;
                Invalidate();
            }
        }

        public RenderType RenderType => RenderType.Mesh;
        public double[] MeshPoints => _points ??= BuildPoints();
        public uint[] Indices => _indices ??= BuildIndices();
        public Material Material => _material;
        public bool IsWorldLocked => true;
        public TRS LocalTransform => default;
        public Matrix4x4 WorldTransform => Owner?.WorldTransform ?? Matrix4x4.Identity;

        public override IWorldElement BuildUI() => new Element();

        private void Invalidate()
        {
            _points = null;
            _indices = null;
            MarkDirty();
        }

        private double[] BuildPoints()
        {
            int stacks = _stacks;
            int slices = _slices;
            var points = new double[(stacks + 1) * (slices + 1) * 3];
            int k = 0;
            for (int i = 0; i <= stacks; i++)
            {
                double phi = Math.PI * i / stacks;
                double sinPhi = Math.Sin(phi);
                double cosPhi = Math.Cos(phi);
                for (int j = 0; j <= slices; j++)
                {
                    double theta = 2.0 * Math.PI * j / slices;
                    points[k++] = _radius * sinPhi * Math.Cos(theta);
                    points[k++] = _radius * cosPhi;
                    points[k++] = _radius * sinPhi * Math.Sin(theta);
                }
            }

            return points;
        }

        private uint[] BuildIndices()
        {
            int stacks = _stacks;
            int slices = _slices;
            int stride = slices + 1;
            var indices = new uint[stacks * slices * 6];
            int k = 0;
            for (int i = 0; i < stacks; i++)
            {
                for (int j = 0; j < slices; j++)
                {
                    uint a = (uint)(i * stride + j);
                    uint b = (uint)((i + 1) * stride + j);
                    uint c = (uint)((i + 1) * stride + j + 1);
                    uint d = (uint)(i * stride + j + 1);
                    indices[k++] = a; indices[k++] = b; indices[k++] = c;
                    indices[k++] = a; indices[k++] = c; indices[k++] = d;
                }
            }

            return indices;
        }
    }
}
