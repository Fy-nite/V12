using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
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
    /// Captures the environment of the world the active scene views render,
    /// falling back to the focused world and then the persistent shell.
    /// <paramref name="skyboxResolver"/> is optional and host-specific: it
    /// uploads a skybox path and returns the renderer texture handle.
    /// </summary>
    public static EnvironmentData Capture(
        GameRoot root,
        Func<string, TextureHandle?>? skyboxResolver = null)
    {
        ArgumentNullException.ThrowIfNull(root);

        // The environment is global for the frame, so it belongs to the world
        // the views draw, not necessarily the focused world. That distinction
        // only exists for tool hosts: an editor keeps its chrome focused while
        // its viewport views target the edited scene world, so capturing the
        // focused world silently ignored the scene's EnvironmentComponent.
        // A game whose views render its own focused world resolves to the same
        // world as before.
        var focused = root.SelectedWorld ?? root.PersistentWorld;
        var viewWorld = ResolveViewWorld(root, focused);

        var element = viewWorld?.FindElementWithComponentRecursive<EnvironmentComponent>()
                      // Keep the focused world's environment when the rendered
                      // scene has none (the editor's dark chrome clear).
                      ?? focused.FindElementWithComponentRecursive<EnvironmentComponent>()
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

    /// <summary>
    /// The other world the focused world's active views draw, when there is
    /// one. Views that render the focused world itself return null so the
    /// focused world stays the environment source. The highest-priority view
    /// wins; equal priorities resolve in scene order.
    /// </summary>
    private static World? ResolveViewWorld(GameRoot root, World focused)
    {
        World? best = null;
        int bestPriority = int.MinValue;

        void Scan(IWorldElement? element)
        {
            if (element?.Components == null)
                return;

            if (element.GetComponent<RenderViewComponent>() is { IsActive: true } view &&
                view.WorldId != Guid.Empty)
            {
                var target = root.WorldManager.FindSession(view.WorldId)?.World;
                if (target != null && !ReferenceEquals(target, focused) && view.Priority > bestPriority)
                {
                    best = target;
                    bestPriority = view.Priority;
                }
            }

            foreach (var child in element.Children.ToArray())
                Scan(child);
        }

        foreach (var element in focused.Root.ToArray())
            Scan(element);

        return best;
    }
}
