using System;
using System.Numerics;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace V12.Vehicle;

/// <summary>
/// Shared wheel pose math. The simulating peer applies live dynamics; a replica
/// applies the same values from <see cref="VehicleComponent"/>'s synced visual
/// fields, so a wheel is drawn the same way on every peer.
/// </summary>
public static class VehicleWheelVisuals
{
    public static void Apply(
        IWorldElement element,
        WheelComponent wheel,
        float compression,
        float steer,
        float spin)
    {
        var position = wheel.Mount + new Vector3(0f, compression - wheel.SuspensionLength, 0f);

        // Cylinders are Y-aligned in V12, so the base rotation lays the axle
        // along X. Steering turns the hub around Y; roll spins the cylinder
        // around its own axis.
        var baseRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);
        var steerRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -steer);
        var spinRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, spin);
        var rotation = steerRotation * baseRotation * spinRotation;

        var local = element.LocalTransform;
        element.LocalTransform = new TRS(position, rotation, local.Scale);
    }
}
