using System.IO;
using V12.Basic.Components.Origami;
using V12.Components.UI;
using V12.Core;
using V12.Core.Rendering;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The Origami file dialog is an engine-captured UI node with a Paper-backed
/// renderer. These tests cover the capture contract only; opening the real
/// modal needs a live Paper frame.
/// </summary>
public sealed class FileDialogCaptureTests
{
    [Fact]
    public void FileDialogComponent_CapturesItsConfiguration()
    {
        var (world, browser, dialog) = BuildScene();
        var startPath = Path.GetTempPath();
        dialog.Mode = FileDialogMode.Save;
        dialog.StartPath = startPath;
        dialog.Filters = new List<string> { ".txt", ".md" };
        dialog.FilterLabels = new List<string> { "Text files", "Markdown" };
        dialog.Inline = true;
        dialog.Width = 800f;
        dialog.Height = 500f;
        dialog.Open();

        var frame = GameRoot.Instance!.CaptureUI(world);
        var node = Assert.Single(frame.Nodes, n => n.Name == "Browser");

        Assert.Equal(UIWidgetKind.FileDialog, node.Kind);
        Assert.Equal((int)FileDialogMode.Save, node.DialogMode);
        Assert.Equal(startPath, node.StartPath);
        Assert.Equal(new[] { ".txt", ".md" }, node.Filters.ToArray());
        Assert.Equal(new[] { "Text files", "Markdown" }, node.FilterLabels.ToArray());
        Assert.True(node.DialogInline);
        Assert.Equal(800f, node.Width);
        Assert.Equal(500f, node.Height);
        Assert.Equal(dialog.RequestId, node.DialogRequestId);
        Assert.False(node.DialogCancel);
    }

    [Fact]
    public void CompletedDialog_WritesTheResultBackToTheComponent()
    {
        var (world, _, dialog) = BuildScene();
        dialog.Open();

        var frame = GameRoot.Instance!.CaptureUI(world);
        var node = Assert.Single(frame.Nodes, n => n.Name == "Browser");

        Assert.True(dialog.IsOpen);
        var resultPath = Path.Combine(Path.GetTempPath(), "notes.txt");
        node.OnDialogResult!(resultPath);

        Assert.False(dialog.IsOpen);
        Assert.Equal(resultPath, dialog.Result);

        var after = GameRoot.Instance!.CaptureUI(world);
        var completed = Assert.Single(after.Nodes, n => n.Name == "Browser");
        Assert.Equal(resultPath, completed.DialogResult);
    }

    [Fact]
    public void CancelRequest_IsVisibleToTheRenderer()
    {
        var (world, _, dialog) = BuildScene();
        dialog.Open();
        dialog.Cancel();

        var frame = GameRoot.Instance!.CaptureUI(world);
        var node = Assert.Single(frame.Nodes, n => n.Name == "Browser");

        Assert.True(node.DialogCancel);
        Assert.Equal(dialog.RequestId, node.DialogRequestId);
    }

    private static (World World, Element Browser, FileDialogComponent Dialog) BuildScene()
    {
        _ = new GameRoot();
        var world = new World("Scene");
        var hud = new Element("Hud");
        hud.AddComponent(new CanvasComponent { ScreenSpace = true });
        world.AddElement(hud);

        var browser = new Element("Browser");
        var dialog = new FileDialogComponent();
        browser.AddComponent(dialog);
        hud.AddChild(browser);

        return (world, browser, dialog);
    }
}
