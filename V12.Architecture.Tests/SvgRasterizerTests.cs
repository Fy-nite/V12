using System;
using System.Text;
using V12.Rendering;
using V12.Runtime;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class SvgRasterizerTests
{
    private static (byte R, byte G, byte B, byte A) Pixel(TextureData? texture, int x, int y)
    {
        Assert.NotNull(texture);
        var bytes = texture!.Subresources.Span[0].Bytes.Span;
        int i = (y * texture.Width + x) * 4;
        return (bytes[i], bytes[i + 1], bytes[i + 2], bytes[i + 3]);
    }

    private static TextureData? Render(string svg, int width = 32, int height = 32)
        => SvgRasterizer.LoadSvgContent(svg, width, height);

    [Fact]
    public void Rasterize_SmallIcon_SupersamplesAndKeepsHole()
    {
        // The editor's camera glyph: a body with an even-odd lens hole. This
        // is the exact shape that rendered blank under Rockstar before.
        const string svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"16\" height=\"16\" fill=\"none\" viewBox=\"0 0 16 16\">" +
            "<path fill=\"#fc7f7f\" fill-rule=\"evenodd\" d=\"M10.382 2a1 1 0 0 1 .894.553L12 4h2a1 1 0 0 1 1 1v8a1 1 0 0 1-1 1H2a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1h2l.724-1.447A1 1 0 0 1 5.618 2zM8 6a3 3 0 1 0 0 6 3 3 0 0 0 0-6m5-1a1 1 0 1 0 0 2 1 1 0 0 0 0-2\" clip-rule=\"evenodd\"/></svg>";

        var texture = SvgRasterizer.Rasterize(Encoding.UTF8.GetBytes(svg));

        Assert.NotNull(texture);
        Assert.Equal(SvgRasterizer.DefaultRasterWidth, texture!.Width);
        Assert.Equal(SvgRasterizer.DefaultRasterWidth, texture.Height);
        // Body keeps its authored colour.
        Assert.Equal((252, 127, 127, 255), Pixel(texture, 32, 96));
        // Lens centre is the even-odd hole.
        Assert.Equal((0, 0, 0, 0), Pixel(texture, 64, 64));
        Assert.Equal((0, 0, 0, 0), Pixel(texture, 4, 4));
    }

    [Fact]
    public void FillRule_EvenOddLeavesHole()
    {
        var texture = Render("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>" +
            "<path fill='#ff0000' fill-rule='evenodd' d='M0 0h16v16H0z M4 4h8v8H4z'/></svg>");

        Assert.Equal((0, 0, 0, 0), Pixel(texture, 16, 16));
        Assert.Equal((255, 0, 0, 255), Pixel(texture, 4, 16));
    }

    [Fact]
    public void FillRule_NonZeroSameDirectionFillsOppositeLeavesHole()
    {
        var filled = Render("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>" +
            "<path fill='#00ff00' d='M0 0h16v16H0z M4 4H12V12H4z'/></svg>");
        Assert.Equal((0, 255, 0, 255), Pixel(filled, 16, 16));

        var holed = Render("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>" +
            "<path fill='#00ff00' d='M0 0h16v16H0z M4 4v8h8V4z'/></svg>");
        Assert.Equal((0, 0, 0, 0), Pixel(holed, 16, 16));
    }

    [Fact]
    public void ArcCommands_DrawCircle()
    {
        var texture = Render("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>" +
            "<path fill='#0000ff' d='M8 2a6 6 0 1 1 0 12 6 6 0 1 1 0-12z'/></svg>");

        Assert.Equal((0, 0, 255, 255), Pixel(texture, 16, 16));
        Assert.Equal((0, 0, 0, 0), Pixel(texture, 1, 1));
    }

    [Fact]
    public void CubicAndQuadCurves_Fill()
    {
        var cubic = Render("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>" +
            "<path fill='#ff00ff' d='M2 14C2 4 6 2 8 2s6 2 6 12z'/></svg>");
        Assert.Equal((255, 0, 255, 255), Pixel(cubic, 16, 20));
        Assert.Equal((0, 0, 0, 0), Pixel(cubic, 16, 1));

        var quad = Render("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>" +
            "<path fill='#ff00ff' d='M2 14Q8 0 14 14z'/></svg>");
        Assert.Equal((255, 0, 255, 255), Pixel(quad, 16, 20));
    }

    [Fact]
    public void Stroke_DrawsLineWithRoundCap()
    {
        var texture = Render("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>" +
            "<path d='M2 8h12' stroke='#123456' stroke-width='3' fill='none' stroke-linecap='round'/></svg>");

        Assert.Equal((18, 52, 86, 255), Pixel(texture, 16, 16));
        Assert.Equal((0, 0, 0, 0), Pixel(texture, 16, 8));
        Assert.Equal((18, 52, 86, 255), Pixel(texture, 3, 16));
    }

    [Fact]
    public void ClipPath_ClipsPaint()
    {
        var texture = Render("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>" +
            "<defs><clipPath id='c'><rect x='0' y='0' width='8' height='16'/></clipPath></defs>" +
            "<rect x='0' y='0' width='16' height='16' fill='#ff0000' clip-path='url(#c)'/></svg>");

        Assert.Equal((255, 0, 0, 255), Pixel(texture, 4, 16));
        Assert.Equal((0, 0, 0, 0), Pixel(texture, 28, 16));
    }

    [Fact]
    public void GradientPaint_UsesFirstStop()
    {
        var texture = Render("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>" +
            "<defs><linearGradient id='g'><stop offset='0' stop-color='#00ff00'/><stop offset='1' stop-color='#0000ff'/></linearGradient></defs>" +
            "<rect width='16' height='16' fill='url(#g)'/></svg>");

        Assert.Equal((0, 255, 0, 255), Pixel(texture, 16, 16));
    }

    [Fact]
    public void Primitives_RectAndCircle_Fill()
    {
        var rect = Render("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>" +
            "<rect x='4' y='4' width='8' height='8' fill='#ff0000'/></svg>");
        Assert.Equal((255, 0, 0, 255), Pixel(rect, 16, 16));
        Assert.Equal((0, 0, 0, 0), Pixel(rect, 2, 2));

        var circle = Render("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>" +
            "<circle cx='8' cy='8' r='6' fill='#0000ff'/></svg>");
        Assert.Equal((0, 0, 255, 255), Pixel(circle, 16, 16));
        Assert.Equal((0, 0, 0, 0), Pixel(circle, 1, 1));
    }

    [Fact]
    public void LoadSvgContent_ReturnsRequestedSize_AndNullOnMalformed()
    {
        var texture = Render("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>" +
            "<rect width='16' height='16' fill='#ff0000'/></svg>", width: 48, height: 24);

        Assert.NotNull(texture);
        Assert.Equal(48, texture!.Width);
        Assert.Equal(24, texture.Height);

        Assert.Null(Render("<svg><not xml"));
        Assert.Null(SvgRasterizer.LoadSvgContent("", 32, 32));
        Assert.Null(SvgRasterizer.LoadSvgContent("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'/>", 32, 32));
    }
}
