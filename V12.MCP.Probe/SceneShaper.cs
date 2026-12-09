using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using V12.Core;
using V12.Core.Interfaces.Renderer;
using V12.Core.Introspection;

namespace V12.MCP.Probe
{
    /// <summary>
    /// Shared compact element shaping for the normal snapshot routes and the
    /// inspector/bug-report surfaces. Keeps the "no derivable matrix, no empty
    /// uid, plain property values" contract in one place.
    /// </summary>
    internal static class SceneShaper
    {
        public static Dictionary<string, object?> Element(
            ElementSnapshot element,
            bool includeComponents,
            bool typesOnly,
            bool includeFull)
        {
            var shaped = new Dictionary<string, object?>
            {
                ["id"] = element.Id,
                ["parentId"] = element.ParentId,
                ["depth"] = element.Depth,
                ["worldId"] = element.WorldId,
                ["active"] = element.Active,
                ["local"] = Transform(element.Local),
                ["globalPosition"] = Offset(element.GlobalPosition),
            };

            if (!string.IsNullOrEmpty(element.Name))
                shaped["name"] = element.Name;

            if (!string.IsNullOrEmpty(element.Description))
                shaped["description"] = element.Description;

            if (element.Uid != Guid.Empty)
                shaped["uid"] = element.Uid;

            if (includeComponents)
            {
                shaped["components"] = typesOnly
                    ? element.Components.Select(c => new
                    {
                        id = c.Id,
                        type = c.Type,
                        name = c.Name,
                        active = c.Active,
                        persistent = c.IsPersistent,
                    }).ToList()
                    : element.Components;
            }

            if (includeFull)
                shaped["worldTransform"] = Matrix(element.WorldTransform);

            return shaped;
        }

        /// <summary>The three load-bearing TRS components, without the derived
        /// <c>Quaternion.IsIdentity</c> convenience field.</summary>
        private static object Transform(TRS value) => new
        {
            position = new { x = value.Position.X, y = value.Position.Y, z = value.Position.Z },
            rotation = new
            {
                x = value.Rotation.X,
                y = value.Rotation.Y,
                z = value.Rotation.Z,
                w = value.Rotation.W,
            },
            scale = new { x = value.Scale.X, y = value.Scale.Y, z = value.Scale.Z },
        };

        /// <summary>Global position without the derived <c>Length</c> field.</summary>
        private static object Offset(WorldOffset value)
            => new { x = value.X, y = value.Y, z = value.Z };

        /// <summary>Flat 16-number matrix. A default <c>Matrix4x4</c> serializes
        /// its basis vectors, translation and M fields, which triples the
        /// payload; only the 16 cells are load-bearing here.</summary>
        internal static object Matrix(Matrix4x4 value) => new
        {
            m11 = value.M11,
            m12 = value.M12,
            m13 = value.M13,
            m14 = value.M14,
            m21 = value.M21,
            m22 = value.M22,
            m23 = value.M23,
            m24 = value.M24,
            m31 = value.M31,
            m32 = value.M32,
            m33 = value.M33,
            m34 = value.M34,
            m41 = value.M41,
            m42 = value.M42,
            m43 = value.M43,
            m44 = value.M44,
        };
    }
}
