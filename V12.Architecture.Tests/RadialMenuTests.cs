using V12.Basic.UI;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Covers the radial-menu stick mapping. Item zero is at the top and sectors run
/// clockwise, which is the convention shared by the editor wheel and game menus.
/// </summary>
public sealed class RadialMenuTests
{
    [Theory]
    [InlineData(0f, -1f, 0)]  // up
    [InlineData(1f, 0f, 1)]   // right
    [InlineData(0f, 1f, 2)]   // down
    [InlineData(-1f, 0f, 3)]  // left
    public void FourSectors_MapClockwiseFromTop(float x, float y, int expected)
    {
        Assert.Equal(expected, RadialMenuComponent.ResolveIndex(x, y, 4, 0.35f));
    }

    [Theory]
    [InlineData(0f, -1f, 0)]
    [InlineData(1f, 0f, 1)]
    [InlineData(0f, 1f, 2)]
    [InlineData(-1f, 0f, 4)]
    public void FiveSectors_KeepTopAndRightOnTheirNearestSector(float x, float y, int expected)
    {
        Assert.Equal(expected, RadialMenuComponent.ResolveIndex(x, y, 5, 0.35f));
    }

    [Fact]
    public void Deadzone_ReturnsNoSelection()
    {
        Assert.Equal(-1, RadialMenuComponent.ResolveIndex(0.1f, 0.1f, 6, 0.35f));
    }

    [Fact]
    public void EmptyMenu_ReturnsNoSelection()
    {
        Assert.Equal(-1, RadialMenuComponent.ResolveIndex(1f, 0f, 0, 0.35f));
    }
}
