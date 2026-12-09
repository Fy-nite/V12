using V12.Core.Interfaces;
using V12.Rendering;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Small contract checks for the runtime-facing window and performance surface.
/// </summary>
public sealed class RuntimeControlsTests
{
    [Fact]
    public void RenderTargetsDefaultToSubmitDrivenUpdates()
    {
        var desc = new RenderTargetDesc(128, 64);

        Assert.Equal(RenderTargetUpdatePolicy.OnSubmit, desc.UpdatePolicy);
    }

    [Fact]
    public void WindowResolutionIsOptionalForMinimalHosts()
    {
        IWindowService window = new HeadlessWindow();

        Assert.Equal(0, window.Width);
        Assert.Equal(0, window.Height);
        Assert.False(window.TrySetResolution(1280, 720));
    }

    private sealed class HeadlessWindow : IWindowService
    {
        public string? Title => null;
        public void SetTitle(string title) { }
        public void SetIcon(string? iconPath) { }
    }
}
