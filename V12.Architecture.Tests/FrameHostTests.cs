using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Rendering;
using V12.Runtime;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class FrameHostTests
{
    [Fact]
    public void FrameHost_SubmitsOnlyDirtyFrames()
    {
        var root = new GameRoot();
        var world = new World("Frames");
        var cube = new Element("Cube");
        cube.AddComponent(new MeshComponent(MeshShape.Box, 1, 1, 1));
        world.AddElement(cube);
        root.WorldManager.OpenWorld(world, focus: true);

        var renderer = new NullRenderer();
        using var host = new HostRuntime(root, new HostRuntimeOptions
        {
            EnableAudio = false,
            EnableUi = false,
        });
        using var frameHost = new FrameHost(root, host, renderer, new FrameHostOptions
        {
            CaptureUi = false,
            Width = 320,
            Height = 200,
        });
        root.RenderPipeline = frameHost;

        root.MarkRenderDirty();
        frameHost.Render(1f / 60f);
        var first = renderer.LastFrame;
        Assert.NotNull(first);

        frameHost.Render(1f / 60f);
        Assert.Same(first, renderer.LastFrame);

        frameHost.ForceFrame();
        frameHost.Render(1f / 60f);
        Assert.NotNull(renderer.LastFrame);
    }

    [Fact]
    public void FrameHost_ThrottlesUiRebuilds_WhenIntervalSet()
    {
        var root = new GameRoot();
        var world = new World("UiThrottle");
        root.WorldManager.OpenWorld(world, focus: true);

        var renderer = new NullRenderer();
        using var host = new HostRuntime(root, new HostRuntimeOptions
        {
            EnableAudio = false,
            EnableUi = true,
        });
        using var frameHost = new FrameHost(root, host, renderer, new FrameHostOptions
        {
            Width = 320,
            Height = 200,
            UiRebuildMinIntervalSeconds = 10f,
        });
        root.RenderPipeline = frameHost;

        // First render captures UI (forced): the layout is produced.
        root.MarkRenderDirty();
        frameHost.Render(1f / 60f);
        var firstLayout = host.Ui!.LastFrame;
        Assert.False(frameHost.IsUiReady);

        // UI dirtied again inside the interval: the rebuild is coalesced and
        // the previous layout is reused.
        root.MarkRenderDirty();
        frameHost.Render(1f / 60f);
        Assert.Same(firstLayout, host.Ui!.LastFrame);

        // Once the interval has elapsed the pending dirty flag (peeked, not
        // consumed while throttled) produces a fresh layout.
        root.MarkRenderDirty();
        frameHost.Render(11f);
        Assert.NotSame(firstLayout, host.Ui!.LastFrame);
    }

    [Fact]
    public void FrameHost_DefaultCameraIsCreatedByBootstrap()
    {
        var root = new GameRoot();
        var world = new World("Empty");
        root.WorldManager.OpenWorld(world, focus: true);

        Assert.True(SceneBootstrap.EnsureDefaultCamera(root));
        Assert.NotNull(world.FindElementWithComponentRecursive<CameraComponent>());
        Assert.False(SceneBootstrap.EnsureDefaultCamera(root));
    }
}
