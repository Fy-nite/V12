using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Rendering;
using V12.Runtime;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class RenderEnvironmentCaptureTests
{
    [Fact]
    public void CapturesFogAndVolumetricFogFromEnvironmentComponent()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("FogCapture");
        var element = new Element("Environment");
        element.AddComponent(new EnvironmentComponent
        {
            FogMode = FogMode.ExponentialSquared,
            FogR = 0.6f,
            FogG = 0.7f,
            FogB = 0.8f,
            FogDensity = 0.03f,
            FogSkyAffect = 0.4f,
            VolumetricFogEnabled = true,
            VolumetricFogDensity = 0.02f,
            VolumetricFogAnisotropy = 0.65f,
            VolumetricFogLength = 48f,
            VolumetricFogSkyAffect = 0.3f,
        });
        world.AddElement(element);

        var environment = RenderEnvironmentCapture.Capture(root);

        Assert.True(environment.HasValue);
        Assert.Equal(FogMode.ExponentialSquared, environment.Fog.Mode);
        Assert.Equal(new Vector3(0.6f, 0.7f, 0.8f), environment.Fog.Color);
        Assert.Equal(0.03f, environment.Fog.Density);
        Assert.Equal(0.4f, environment.Fog.SkyAffect);
        Assert.True(environment.Fog.VolumetricEnabled);
        Assert.Equal(0.02f, environment.Fog.VolumetricDensity);
        Assert.Equal(0.65f, environment.Fog.VolumetricAnisotropy);
        Assert.Equal(48f, environment.Fog.VolumetricLength);
        Assert.Equal(0.3f, environment.Fog.VolumetricSkyAffect);
    }

    [Fact]
    public void CapturesTheWorldActiveViewsRender()
    {
        // Editor shape: the chrome world is focused while its viewport targets
        // the edited scene world. The scene's environment must win.
        var root = new GameRoot();

        var scene = root.CreateWorld("Scene");
        var sceneEnvironment = new Element("SceneEnvironment");
        sceneEnvironment.AddComponent(new EnvironmentComponent
        {
            SkyR = 0.9f,
            SkyG = 0.1f,
            SkyB = 0.2f,
        });
        scene.AddElement(sceneEnvironment);

        var chrome = root.CreateWorld("Editor");
        var chromeEnvironment = new Element("EditorEnvironment");
        chromeEnvironment.AddComponent(new EnvironmentComponent
        {
            SkyR = 0.03f,
            SkyG = 0.03f,
            SkyB = 0.03f,
        });
        chrome.AddElement(chromeEnvironment);

        var view = new Element("SceneView");
        view.AddComponent(new RenderViewComponent { WorldId = scene.Id });
        chrome.AddElement(view);

        var environment = RenderEnvironmentCapture.Capture(root);

        Assert.True(environment.HasValue);
        Assert.Equal(new Vector3(0.9f, 0.1f, 0.2f), environment.Sky.Color);
    }

    [Fact]
    public void FallsBackToTheFocusedWorldWhenTheViewWorldHasNoEnvironment()
    {
        var root = new GameRoot();

        var scene = root.CreateWorld("Scene");

        var chrome = root.CreateWorld("Editor");
        var chromeEnvironment = new Element("EditorEnvironment");
        chromeEnvironment.AddComponent(new EnvironmentComponent
        {
            SkyR = 0.03f,
            SkyG = 0.04f,
            SkyB = 0.05f,
        });
        chrome.AddElement(chromeEnvironment);

        var view = new Element("SceneView");
        view.AddComponent(new RenderViewComponent { WorldId = scene.Id });
        chrome.AddElement(view);

        var environment = RenderEnvironmentCapture.Capture(root);

        Assert.True(environment.HasValue);
        Assert.Equal(new Vector3(0.03f, 0.04f, 0.05f), environment.Sky.Color);
    }
}
