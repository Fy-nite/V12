using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Rendering;

namespace V12.Runtime;

/// <summary>
/// Host-side capture of the renderer-neutral <see cref="EnvironmentData"/> from
/// the scene's <see cref="EnvironmentComponent"/>. Keeping this in the shared
/// runtime means every backend reads the same sky, ambient, shadow, fog and
/// volumetric-fog values instead of each host re-implementing a field subset.
/// </summary>
public static class RenderEnvironmentCapture
{
    /// <summary>
    /// Captures the selected world's environment, falling back to the persistent
    /// world. <paramref name="skyboxResolver"/> is optional and host-specific:
    /// it uploads a skybox path and returns the renderer texture handle.
    /// </summary>
    public static EnvironmentData Capture(
        GameRoot root,
        Func<string, TextureHandle?>? skyboxResolver = null)
    {
        ArgumentNullException.ThrowIfNull(root);

        var element = root.SelectedWorld?.FindElementWithComponentRecursive<EnvironmentComponent>()
                      ?? root.PersistentWorld.FindElementWithComponentRecursive<EnvironmentComponent>();
        var component = element?.GetComponent<EnvironmentComponent>();
        if (component is null)
            return EnvironmentData.Default;

        TextureHandle? skybox = null;
        if (component.Mode == BackgroundMode.Skybox &&
            !string.IsNullOrWhiteSpace(component.SkyboxPath) &&
            skyboxResolver is not null)
        {
            skybox = skyboxResolver(component.SkyboxPath);
        }

        bool hasSkybox = skybox.HasValue && skybox.Value.IsValid;
        var defaults = EnvironmentData.Default;

        return defaults with
        {
            HasValue = true,
            Ambient = new AmbientSettings(
                new Vector3(component.AmbientR, component.AmbientG, component.AmbientB),
                component.AmbientEnergy),
            Shadows = new ShadowSettings(
                component.ShadowsEnabled,
                component.ShadowDistance,
                component.ShadowBias,
                component.ShadowNormalBias,
                component.ShadowOpacity),
            Sky = defaults.Sky with
            {
                Color = new Vector3(component.SkyR, component.SkyG, component.SkyB),
                Energy = MathF.Max(0f, component.SkyEnergy),
                SkyboxEnabled = hasSkybox,
                Skybox = hasSkybox ? skybox : null,
                SkyboxRotation = Quaternion.CreateFromAxisAngle(
                    Vector3.UnitY,
                    component.SkyboxRotation * (MathF.PI / 180f)),
            },
            Fog = new FogSettings(
                component.FogMode,
                new Vector3(component.FogR, component.FogG, component.FogB),
                component.FogStart,
                component.FogEnd,
                component.FogDensity,
                component.FogSkyAffect,
                component.VolumetricFogEnabled,
                component.VolumetricFogDensity,
                component.VolumetricFogAnisotropy,
                component.VolumetricFogLength,
                component.VolumetricFogSkyAffect),
        };
    }
}
