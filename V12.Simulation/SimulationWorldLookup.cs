using System;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Simulation
{
    internal static class SimulationWorldLookup
    {
        public static IWorldElement? FindRoot(World? world, string? name)
        {
            if (world == null || string.IsNullOrWhiteSpace(name)) return null;
            foreach (var root in world.Root)
            {
                if (root != null && string.Equals(root.Name, name, StringComparison.OrdinalIgnoreCase))
                    return root;
            }

            return null;
        }

        public static IWorldElement? FindCurrentCamera(World? world)
        {
            if (world == null) return null;
            foreach (var root in world.Root)
            {
                if (root == null) continue;
                if (FindCameraIn(root) is { } camera) return camera;
            }

            return null;
        }

        private static IWorldElement? FindCameraIn(IWorldElement element)
        {
            if (element.GetComponent<CameraComponent>() is { IsCurrent: true })
                return element;

            foreach (var child in element.Children)
            {
                if (child == null) continue;
                if (FindCameraIn(child) is { } found) return found;
            }

            return null;
        }

        public static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        public static float Lerp(float a, float b, float t) => a + (b - a) * t;
    }
}
