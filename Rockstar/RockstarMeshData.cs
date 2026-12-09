using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using V12.Rendering;

namespace Rockstar
{
    /// <summary>
    /// Backend-neutral CPU copy of one mesh. R3D needs an interleaved vertex
    /// buffer, and the screen-UI path needs raw positions/UVs/colours, so both
    /// read from the same decoded geometry. The copy is intentionally independent
    /// of the frame lease: pooled frame memory must never be retained.
    /// </summary>
    internal sealed class MeshGeometry
    {
        public Vector3[] Positions = Array.Empty<Vector3>();
        public Vector3[] Normals = Array.Empty<Vector3>();
        public Vector2[] Uvs = Array.Empty<Vector2>();
        public Vector4[] Colors = Array.Empty<Vector4>();
        public Vector4[] Tangents = Array.Empty<Vector4>();
        public uint[] Indices = Array.Empty<uint>();

        public int VertexCount => Positions.Length;
        public bool IsDrawable => Positions.Length > 0 && Indices.Length >= 3;
    }

    internal static class MeshDataReader
    {
        public static MeshGeometry Read(in MeshData data)
        {
            var geometry = new MeshGeometry();
            if (data.VertexStreams.Length == 0 || data.Layout.Length == 0)
                return geometry;

            var stream = data.VertexStreams.Span[0];
            if (stream.Stride <= 0 || stream.Data.Length < stream.Stride)
                return geometry;

            int vertexCount = stream.Data.Length / stream.Stride;
            var bytes = stream.Data.Span;
            var positions = new Vector3[vertexCount];
            var normals = new Vector3[vertexCount];
            var uvs = new Vector2[vertexCount];
            var colors = new Vector4[vertexCount];
            var tangents = new Vector4[vertexCount];
            bool hasPositions = false;

            foreach (var attribute in data.Layout.Span)
            {
                if (attribute.Stream != 0 || attribute.Offset < 0)
                    continue;

                switch (attribute.Semantic)
                {
                    case VertexSemantic.Position:
                        hasPositions = true;
                        ReadVector3(bytes, vertexCount, stream.Stride, attribute.Offset, positions);
                        break;
                    case VertexSemantic.Normal:
                        ReadVector3(bytes, vertexCount, stream.Stride, attribute.Offset, normals);
                        break;
                    case VertexSemantic.Uv0:
                        ReadVector2(bytes, vertexCount, stream.Stride, attribute.Offset, uvs);
                        break;
                    case VertexSemantic.Color:
                        ReadColor(bytes, vertexCount, stream.Stride, attribute.Offset, colors);
                        break;
                    case VertexSemantic.Tangent:
                        ReadVector4(bytes, vertexCount, stream.Stride, attribute.Offset, tangents);
                        break;
                }
            }

            if (!hasPositions)
                return geometry;

            for (int i = 0; i < vertexCount; i++)
            {
                var n = normals[i];
                normals[i] = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
                if (colors[i] == default)
                    colors[i] = Vector4.One;
            }

            var indices = ReadIndices(data.Indices.Span, data.IndexFormat, vertexCount);

            geometry.Positions = positions;
            geometry.Normals = normals;
            geometry.Uvs = uvs;
            geometry.Colors = colors;
            geometry.Tangents = tangents;
            geometry.Indices = indices;
            return geometry;
        }

        private static uint[] ReadIndices(ReadOnlySpan<byte> bytes, IndexFormat format, int vertexCount)
        {
            var decoded = new List<uint>(Math.Max(0, bytes.Length / 2));
            if (format == IndexFormat.UInt16)
            {
                int count = bytes.Length / sizeof(ushort);
                for (int i = 0; i + 2 < count; i += 3)
                {
                    ushort a = MemoryMarshal.Read<ushort>(bytes.Slice((i + 0) * 2, 2));
                    ushort b = MemoryMarshal.Read<ushort>(bytes.Slice((i + 1) * 2, 2));
                    ushort c = MemoryMarshal.Read<ushort>(bytes.Slice((i + 2) * 2, 2));
                    if (a >= vertexCount || b >= vertexCount || c >= vertexCount)
                        continue;
                    decoded.Add(a);
                    decoded.Add(b);
                    decoded.Add(c);
                }
            }
            else
            {
                int count = bytes.Length / sizeof(uint);
                for (int i = 0; i + 2 < count; i += 3)
                {
                    uint a = MemoryMarshal.Read<uint>(bytes.Slice((i + 0) * 4, 4));
                    uint b = MemoryMarshal.Read<uint>(bytes.Slice((i + 1) * 4, 4));
                    uint c = MemoryMarshal.Read<uint>(bytes.Slice((i + 2) * 4, 4));
                    if (a >= vertexCount || b >= vertexCount || c >= vertexCount)
                        continue;
                    decoded.Add(a);
                    decoded.Add(b);
                    decoded.Add(c);
                }
            }

            return decoded.ToArray();
        }

        private static void ReadVector3(
            ReadOnlySpan<byte> bytes,
            int count,
            int stride,
            int offset,
            Vector3[] target)
        {
            for (int i = 0; i < count; i++)
            {
                int o = i * stride + offset;
                target[i] = new Vector3(
                    MemoryMarshal.Read<float>(bytes.Slice(o, 4)),
                    MemoryMarshal.Read<float>(bytes.Slice(o + 4, 4)),
                    MemoryMarshal.Read<float>(bytes.Slice(o + 8, 4)));
            }
        }

        private static void ReadVector2(
            ReadOnlySpan<byte> bytes,
            int count,
            int stride,
            int offset,
            Vector2[] target)
        {
            for (int i = 0; i < count; i++)
            {
                int o = i * stride + offset;
                target[i] = new Vector2(
                    MemoryMarshal.Read<float>(bytes.Slice(o, 4)),
                    MemoryMarshal.Read<float>(bytes.Slice(o + 4, 4)));
            }
        }

        private static void ReadVector4(
            ReadOnlySpan<byte> bytes,
            int count,
            int stride,
            int offset,
            Vector4[] target)
        {
            for (int i = 0; i < count; i++)
            {
                int o = i * stride + offset;
                target[i] = new Vector4(
                    MemoryMarshal.Read<float>(bytes.Slice(o, 4)),
                    MemoryMarshal.Read<float>(bytes.Slice(o + 4, 4)),
                    MemoryMarshal.Read<float>(bytes.Slice(o + 8, 4)),
                    MemoryMarshal.Read<float>(bytes.Slice(o + 12, 4)));
            }
        }

        private static void ReadColor(
            ReadOnlySpan<byte> bytes,
            int count,
            int stride,
            int offset,
            Vector4[] target)
        {
            for (int i = 0; i < count; i++)
            {
                int o = i * stride + offset;
                target[i] = new Vector4(
                    MemoryMarshal.Read<float>(bytes.Slice(o, 4)),
                    MemoryMarshal.Read<float>(bytes.Slice(o + 4, 4)),
                    MemoryMarshal.Read<float>(bytes.Slice(o + 8, 4)),
                    MemoryMarshal.Read<float>(bytes.Slice(o + 12, 4)));
            }
        }
    }
}
