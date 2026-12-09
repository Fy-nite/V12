using System;
using V12.Components;
using V12.Core;
using V12.Core.Rendering;
using V12.Rendering;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class RendererCapabilityTests
{
    [Fact]
    public void Producer_DegradesUnsupportedParticlesAndShadows()
    {
        var root = new GameRoot();
        var world = new World("Capabilities");
        var element = new Element("Emitter");
        element.AddComponent(new ParticleEmitterComponent { Amount = 8 });
        element.AddComponent(new PointLightComponent(1f, 1f, 1f, 10f, 1f));
        world.AddElement(element);
        root.WorldManager.OpenWorld(world, focus: true);

        var renderer = new NullRenderer(new RendererCapabilities(RendererFeature.None));
        using var producer = new RenderFrameProducer(renderer, 320, 200);

        var snapshot = root.CaptureFrame();
        var frame = producer.TryBuild(
            snapshot,
            V12.Rendering.EnvironmentData.Default,
            0f,
            1f / 60f,
            new UiFrameContext(new UIFrame(), new V12.Core.UI.Paper.PaperFrame(), 320, 200),
            out var lease);

        Assert.True(frame);
        Assert.NotNull(lease);
        try
        {
            Assert.Empty(lease!.Frame.Particles.Span.ToArray());
            Assert.All(lease.Frame.Lights.Span.ToArray(), light => Assert.False(light.CastShadows));
        }
        finally
        {
            lease!.Release();
        }
    }
}
