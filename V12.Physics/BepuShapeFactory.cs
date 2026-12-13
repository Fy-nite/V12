using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuUtilities.Memory;
using V12.Components;
using V12.Core.Diagnostics;
using V12.Core.Interfaces.Renderer;

namespace V12.Physics;

/// <summary>Builds Bepu shape indices from V12's generic collider description.</summary>
internal static class BepuShapeFactory
{
    public static TypedIndex Create(Simulation simulation, BufferPool pool, MeshShape shape, Vector3 size,
        IMeshRenderable? mesh = null, Vector3 meshScale = default)
    {
        using var _zone = V12Profiler.BeginZone("Physics.CreateShape", V12Profiler.Colors.Physics);
        if (V12Profiler.IsEnabled)
            _zone.SetText(shape.ToString());

        switch (shape)
        {
            case MeshShape.Sphere:
                return simulation.Shapes.Add(new Sphere(Half(size.X)));
            case MeshShape.Capsule:
            {
                var (radius, segment) = CapsuleDimensions(size);
                return simulation.Shapes.Add(new Capsule(radius, segment));
            }
            case MeshShape.Cylinder:
                return simulation.Shapes.Add(new Cylinder(Half(size.X), size.Y));
            case MeshShape.Plane:
                return simulation.Shapes.Add(new Box(size.X, 0.1f, size.Z));
            case MeshShape.Custom when mesh != null:
                return CreateMesh(simulation, pool, mesh, meshScale);
            case MeshShape.Box:
            default:
                return simulation.Shapes.Add(new Box(size.X, size.Y, size.Z));
        }
    }

    private static TypedIndex CreateMesh(Simulation simulation, BufferPool pool, IMeshRenderable mesh, Vector3 meshScale)
    {
        using var _zone = V12Profiler.BeginZone("Physics.CreateShape.Mesh", V12Profiler.Colors.Physics);

        var points = mesh.MeshPoints;
        var indices = mesh.Indices;

        if (points == null || indices == null || indices.Length < 3)
            return simulation.Shapes.Add(new Box(1f, 1f, 1f));

        // Zero (struct default / unset axis) means unit scale on that axis.
        var scale = new Vector3(
            meshScale.X != 0f ? meshScale.X : 1f,
            meshScale.Y != 0f ? meshScale.Y : 1f,
            meshScale.Z != 0f ? meshScale.Z : 1f);
        // A mirrored scale (odd number of negative axes) flips triangle
        // orientation; the winding swap below runs the other way to keep the
        // Bepu-facing side outward.
        bool mirrored = ((scale.X < 0f ? 1 : 0) + (scale.Y < 0f ? 1 : 0) + (scale.Z < 0f ? 1 : 0)) % 2 == 1;

        int triangleCount = indices.Length / 3;
        if (V12Profiler.IsConnected())
            V12Profiler.Plot("Physics Mesh Triangles", triangleCount);

        pool.Take<BepuPhysics.Collidables.Triangle>(triangleCount, out var triangles);

        int vertexBytes = points.Length;
        int written = 0;
        for (int i = 0; i < triangleCount; i++)
        {
            int i0 = (int)indices[i * 3];
            int i1 = (int)indices[i * 3 + 1];
            int i2 = (int)indices[i * 3 + 2];

            // Skip triangles that index outside the vertex array instead of
            // throwing: a malformed imported part should lose a few triangles,
            // not take down body creation for the whole element.
            if (i0 < 0 || i1 < 0 || i2 < 0
                || i0 * 3 + 2 >= vertexBytes || i1 * 3 + 2 >= vertexBytes || i2 * 3 + 2 >= vertexBytes)
                continue;

            // Bepu meshes are one-sided: only the side that sees the triangle
            // wound clockwise (right-handed) collides. The engine's mesh
            // contract is counter-clockwise as seen from the front, so the
            // second and third indices are swapped here. Without this, a mesh
            // that renders front-facing has its collider facing inward. A
            // mirrored scale undoes that flip, so it swaps them back.
            int first = mirrored ? i1 : i2;
            int second = mirrored ? i2 : i1;

            triangles[written++] = new BepuPhysics.Collidables.Triangle(
                Scaled(points, i0, scale),
                Scaled(points, first, scale),
                Scaled(points, second, scale));
        }

        if (written == 0)
            return simulation.Shapes.Add(new Box(1f, 1f, 1f));

        var bepuMesh = new BepuPhysics.Collidables.Mesh(triangles.Slice(0, written), Vector3.One, pool);
        return simulation.Shapes.Add(bepuMesh);
    }

    private static Vector3 Scaled(double[] points, int index, Vector3 scale) => new(
        (float)points[index * 3] * scale.X,
        (float)points[index * 3 + 1] * scale.Y,
        (float)points[index * 3 + 2] * scale.Z);

    private static float Half(float diameter) => MathF.Max(diameter * 0.5f, 0.001f);

    /// <summary>
    /// V12 colliders describe a capsule by its total height. Bepu's
    /// <see cref="Capsule"/> constructor takes the length of the internal line
    /// segment, so the two hemispherical caps (<c>2 * radius</c>) have to be
    /// removed. The radius is clamped to half the height to match
    /// <c>MeshComponent</c>'s capsule mesh, which does the same for squat capsules.
    /// </summary>
    internal static (float Radius, float Segment) CapsuleDimensions(Vector3 size)
    {
        float height = MathF.Max(size.Y, 0.001f);
        float diameter = size.Z > 0f ? MathF.Min(size.X, size.Z) : size.X;
        float radius = MathF.Min(Half(diameter), height * 0.5f);
        float segment = MathF.Max(height - radius * 2f, 0.001f);
        return (radius, segment);
    }
}
