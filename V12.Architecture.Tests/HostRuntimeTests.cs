using V12.Audio;
using V12.Core;
using V12.Runtime;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The host runtime owns audio and Paper without a renderer. These tests pin the
/// headless path: no GPU, no presentation, but services and UI frames exist.
/// </summary>
public sealed class HostRuntimeTests
{
    [Fact]
    public void HeadlessRuntime_RegistersAudioAndUi()
    {
        var root = new GameRoot();
        using var runtime = new HostRuntime(root, new HostRuntimeOptions
        {
            EnableAudio = false,
            UiWidth = 320,
            UiHeight = 200,
        });

        Assert.NotNull(root.Registry.Get<IAudioEngine>());
        Assert.NotNull(runtime.UiSource);
        Assert.Equal(320, runtime.UiWidth);
        Assert.Equal(200, runtime.UiHeight);

        bool dirty = runtime.CaptureUi(force: true, out var ui, out var paper);
        Assert.True(dirty);
        Assert.NotNull(ui);
        Assert.NotNull(paper);
    }

    [Fact]
    public void UiCanBeDisabled_ForPureHeadlessRuns()
    {
        var root = new GameRoot();
        using var runtime = new HostRuntime(root, new HostRuntimeOptions
        {
            EnableUi = false,
            EnableAudio = false,
        });

        Assert.Null(runtime.UiSource);
        Assert.False(runtime.CaptureUi(force: true, out _, out _));
    }

    [Fact]
    public void ResizeUi_UpdatesTheHostSurface()
    {
        var root = new GameRoot();
        using var runtime = new HostRuntime(root, new HostRuntimeOptions
        {
            EnableAudio = false,
            UiWidth = 320,
            UiHeight = 200,
        });

        runtime.ResizeUi(640, 360);

        Assert.Equal(640, runtime.UiWidth);
        Assert.Equal(360, runtime.UiHeight);
    }
}
