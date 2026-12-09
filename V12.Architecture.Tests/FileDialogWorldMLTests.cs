using System.Collections.Generic;
using System.Linq;
using V12.Basic.Components.Origami;
using V12.Core;
using V12.WorldML;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// WorldML authoring for the Origami file dialog. Guards the list-property
/// form (Filters/FilterLabels are List&lt;string&gt; for exactly this reason).
/// </summary>
public sealed class FileDialogWorldMLTests
{
    [Fact]
    public void FileDialogComponent_IsAuthorableFromWorldML()
    {
        _ = new GameRoot();

        // Type resolution scans loaded assemblies, so V12.Basic must be loaded.
        _ = typeof(FileDialogComponent).Assembly;

        const string xml = """
            <World name="Dialog">
              <Element name="Hud">
                <Component type="CanvasComponent" ScreenSpace="true" />
                <Element name="Browser">
                  <Component type="FileDialogComponent"
                             Mode="Save"
                             StartPath="D:\git\V12-Monorepo"
                             Inline="true"
                             Width="800"
                             Height="500"
                             Filters=".v12pak,.zip"
                             FilterLabels="V12 packs,Zip files"
                             AutoOpen="true"
                             Action="save-pack" />
                </Element>
              </Element>
            </World>
            """;

        var root = new WorldMLParser().Parse(xml);
        var browser = root.FindChildByName("Hud")?.FindChildByName("Browser");
        Assert.NotNull(browser);

        var dialog = browser!.GetComponent<FileDialogComponent>();
        Assert.NotNull(dialog);

        Assert.Equal(FileDialogMode.Save, dialog!.Mode);
        Assert.Equal(@"D:\git\V12-Monorepo", dialog.StartPath);
        Assert.True(dialog.Inline);
        Assert.Equal(800f, dialog.Width);
        Assert.Equal(500f, dialog.Height);
        Assert.Equal(new List<string> { ".v12pak", ".zip" }, dialog.Filters);
        Assert.Equal(new List<string> { "V12 packs", "Zip files" }, dialog.FilterLabels);
        Assert.Equal("save-pack", dialog.Action);
        Assert.True(dialog.IsOpen);
        Assert.Equal(1L, dialog.RequestId);
    }

    [Fact]
    public void FileDialogComponent_AcceptsAListBlock()
    {
        _ = new GameRoot();
        _ = typeof(FileDialogComponent).Assembly;

        const string xml = """
            <World name="Dialog">
              <Element name="Hud">
                <Component type="CanvasComponent" ScreenSpace="true" />
                <Element name="Browser">
                  <Component type="FileDialogComponent" Mode="Open">
                    <Filters>
                      <Item>.txt</Item>
                      <Item>.md</Item>
                    </Filters>
                    <FilterLabels>
                      <Item>Text files</Item>
                      <Item>Markdown</Item>
                    </FilterLabels>
                  </Component>
                </Element>
              </Element>
            </World>
            """;

        var root = new WorldMLParser().Parse(xml);
        var dialog = root.FindChildByName("Hud")?.FindChildByName("Browser")
            ?.GetComponent<FileDialogComponent>();

        Assert.NotNull(dialog);
        Assert.Equal(new[] { ".txt", ".md" }, dialog!.Filters.ToArray());
        Assert.Equal(new[] { "Text files", "Markdown" }, dialog.FilterLabels.ToArray());
    }
}
