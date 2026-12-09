using System;
using System.Collections.Generic;
using System.Globalization;
using V12.Core.Diagnostics;
using System.IO;
using System.Numerics;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using V12.Rendering;

namespace V12.Runtime;

/// <summary>
/// Backend-free SVG rasterizer producing tightly packed RGBA8
/// <see cref="TextureData"/>. NovaV2 rasterizes SVG with Godot's built-in
/// (nanosvg) loader; hosts without a native SVG decoder (Rockstar/Raylib, whose
/// stb_image backend rejects SVG outright) use this instead, so the same
/// <c>.svg</c> assets and inline <c>SvgComponent</c> content work everywhere.
/// </summary>
/// <remarks>
/// Paths are flattened to polylines, transformed into pixel space and filled
/// with a supersampled scanline pass honouring <c>fill-rule</c> (even-odd and
/// non-zero alike, including self-intersecting contours, which a naive
/// ear-clipping mesh triangulation gets wrong). Strokes are expanded to ribbon
/// polygons. Supported: path/rect/circle/ellipse/polygon/polyline/line,
/// nested <c>&lt;g&gt;</c>/<c>&lt;svg&gt;</c> transforms, inherited
/// fill/stroke presentation attributes and inline <c>style</c>, opacity and
/// fill/stroke-opacity, <c>clipPath</c> in user space, <c>&lt;use&gt;</c>
/// references, and flat colours (gradients resolve to their first stop).
/// Not supported: text and image elements (skipped), dash patterns (drawn
/// solid) and true group opacity (opacity is multiplied into each shape,
/// which only differs for overlapping translucent siblings).
/// </remarks>
public static class SvgRasterizer
{
    /// <summary>
    /// Icons ship a 16px viewBox. Rasterizing at that size and stretching to
    /// tens of physical pixels makes them soft, so small SVGs are supersampled
    /// once to this width and downscaled by filtering afterwards. Mirrors the
    /// supersample NovaV2's Godot loader applies to its SVG mask.
    /// </summary>
    public const int DefaultRasterWidth = 128;

    private const int MaxOutputDimension = 2048;

    /// <summary>
    /// Rasterize an SVG file at a friendly size: its natural size, scaled up
    /// (at most 16x) toward <see cref="DefaultRasterWidth"/> when smaller.
    /// </summary>
    public static TextureData? Rasterize(byte[] svgBytes)
    {
        using var _zone = V12Profiler.BeginZone("Runtime.Svg.Rasterize", V12Profiler.Colors.Runtime);

        if (svgBytes is null || svgBytes.Length == 0)
            return null;

        try
        {
            var document = ParseDocument(svgBytes, out var root);
            var metrics = Measure(root);
            float scale = metrics.SourceWidth < DefaultRasterWidth
                ? MathF.Min(16f, DefaultRasterWidth / MathF.Max(0.0001f, metrics.SourceWidth))
                : 1f;
            int width = ClampDimension(metrics.SourceWidth * scale);
            int height = ClampDimension(metrics.SourceHeight * scale);
            return Render(document, root, metrics, width, height);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Rasterize an SVG file into exactly <paramref name="width"/> x <paramref name="height"/> pixels.</summary>
    public static TextureData? Rasterize(byte[] svgBytes, int width, int height)
    {
        using var _zone = V12Profiler.BeginZone("Runtime.Svg.Rasterize", V12Profiler.Colors.Runtime);

        if (svgBytes is null || svgBytes.Length == 0 || width <= 0 || height <= 0)
            return null;

        try
        {
            var document = ParseDocument(svgBytes, out var root);
            return Render(document, root, Measure(root), width, height);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Rasterize inline SVG markup. Matches the
    /// <see cref="FrameHostOptions.SvgRasterizer"/> delegate shape so a host
    /// can hand it straight to <see cref="FrameHost"/>.
    /// </summary>
    public static TextureData? LoadSvgContent(string content, int width, int height)
    {
        if (string.IsNullOrWhiteSpace(content) || width <= 0 || height <= 0)
            return null;

        return Rasterize(Encoding.UTF8.GetBytes(content), width, height);
    }

    private static int ClampDimension(float value)
        => (int)Math.Clamp(MathF.Round(value), 1, MaxOutputDimension);

    // ------------------------------------------------------------------ sizing

    private readonly record struct Metrics(
        float SourceX, float SourceY, float SourceWidth, float SourceHeight,
        string PreserveAspectRatio);

    private static Metrics Measure(XElement root)
    {
        float? viewBoxX = null, viewBoxY = null, viewBoxW = null, viewBoxH = null;
        string? viewBox = GetAttr(root, "viewBox");
        if (!string.IsNullOrWhiteSpace(viewBox))
        {
            var parts = ParseNumbers(viewBox);
            if (parts.Count >= 4 && parts[2] > 0 && parts[3] > 0)
            {
                viewBoxX = parts[0];
                viewBoxY = parts[1];
                viewBoxW = parts[2];
                viewBoxH = parts[3];
            }
        }

        float? width = ParseLength(GetAttr(root, "width"));
        float? height = ParseLength(GetAttr(root, "height"));

        return new Metrics(
            viewBoxX ?? 0f,
            viewBoxY ?? 0f,
            Math.Max(0.0001f, viewBoxW ?? width ?? 100f),
            Math.Max(0.0001f, viewBoxH ?? height ?? 100f),
            GetAttr(root, "preserveAspectRatio") ?? "xMidYMid meet");
    }

    /// <summary>SVG viewBox transform into a viewport rect, honouring preserveAspectRatio.</summary>
    private static Matrix3x2 ViewTransform(
        float viewX, float viewY, float viewW, float viewH,
        float viewportX, float viewportY, float viewportW, float viewportH,
        string? preserveAspectRatio)
    {
        if (viewW <= 0 || viewH <= 0 || viewportW <= 0 || viewportH <= 0)
            return Matrix3x2.Identity;

        string par = (preserveAspectRatio ?? "").Trim();
        if (par.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            float sx = viewportW / viewW;
            float sy = viewportH / viewH;
            return Matrix3x2.CreateScale(sx, sy) *
                   Matrix3x2.CreateTranslation(viewportX - viewX * sx, viewportY - viewY * sy);
        }

        var tokens = par.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string align = tokens.Length > 0 ? tokens[0] : "xMidYMid";
        bool slice = tokens.Length > 1 && tokens[1].Equals("slice", StringComparison.OrdinalIgnoreCase);

        float scaleX = viewportW / viewW;
        float scaleY = viewportH / viewH;
        float scale = slice ? MathF.Max(scaleX, scaleY) : MathF.Min(scaleX, scaleY);

        float offsetX = align.Contains("xMax") ? viewportW - viewW * scale
            : align.Contains("xMid") ? (viewportW - viewW * scale) * 0.5f
            : 0f;
        float offsetY = align.Contains("YMax") ? viewportH - viewH * scale
            : align.Contains("YMid") ? (viewportH - viewH * scale) * 0.5f
            : 0f;

        return Matrix3x2.CreateScale(scale) *
               Matrix3x2.CreateTranslation(viewportX + offsetX - viewX * scale, viewportY + offsetY - viewY * scale);
    }

    // ------------------------------------------------------------------ model

    private enum FillRule
    {
        NonZero,
        EvenOdd,
    }

    private readonly record struct ColorF(float R, float G, float B, float A)
    {
        public static readonly ColorF Black = new(0, 0, 0, 1);
        public static readonly ColorF Transparent = new(0, 0, 0, 0);
    }

    private sealed class Style
    {
        public ColorF? Fill = ColorF.Black;
        public float FillOpacity = 1f;
        public FillRule FillRule = FillRule.NonZero;
        public ColorF? Stroke;
        public float StrokeWidth = 1f;
        public float StrokeOpacity = 1f;
        public string StrokeLineCap = "butt";
        public string StrokeLineJoin = "miter";
        public float Opacity = 1f;
        public ColorF Color = ColorF.Black;
        public string? ClipPathId;
        public bool Hidden;

        public Style Clone() => (Style)MemberwiseClone();
    }

    private sealed class Shape
    {
        public required List<List<Vector2>> Contours;
        public required List<bool> ContourClosed;
        public ColorF? Fill;
        public FillRule FillRule;
        public ColorF? Stroke;
        public float StrokeWidth;
        public string LineCap = "butt";
        public string LineJoin = "miter";
        public float Alpha = 1f;
        public List<List<Vector2>>? ClipContours;
        public FillRule ClipRule = FillRule.NonZero;
    }

    private sealed class Context
    {
        public required Dictionary<string, XElement> ById;
        public Matrix3x2 ViewTransform;
        public float FlattenTolerance = 0.25f;
        public int Depth;

        public float ScaleOf(Matrix3x2 matrix)
        {
            var origin = Vector2.Transform(Vector2.Zero, matrix);
            var x = Vector2.Transform(new Vector2(1, 0), matrix) - origin;
            var y = Vector2.Transform(new Vector2(0, 1), matrix) - origin;
            float scale = MathF.Max(x.Length(), y.Length());
            return scale > 0 ? scale : 1f;
        }
    }

    // ------------------------------------------------------------------ render

    private static TextureData? Render(XDocument document, XElement root, Metrics metrics, int width, int height)
    {
        width = Math.Clamp(width, 1, MaxOutputDimension);
        height = Math.Clamp(height, 1, MaxOutputDimension);

        var context = new Context
        {
            ById = BuildIdIndex(document),
            ViewTransform = ViewTransform(
                metrics.SourceX, metrics.SourceY, metrics.SourceWidth, metrics.SourceHeight,
                0, 0, width, height, metrics.PreserveAspectRatio),
        };
        context.FlattenTolerance = 0.25f / context.ScaleOf(context.ViewTransform);

        var shapes = new List<Shape>();
        if (root.Name.LocalName.Equals("svg", StringComparison.Ordinal))
        {
            var style = new Style();
            ApplyStyle(root, style, context);
            WalkChildren(root, style, Matrix3x2.Identity, shapes, context);
        }
        else
        {
            Walk(root, new Style(), Matrix3x2.Identity, shapes, context);
        }

        if (shapes.Count == 0)
            return null;

        int supersample = Math.Max(width, height) <= 256 ? 4 : Math.Max(width, height) <= 512 ? 2 : 1;
        int bufferWidth = width * supersample;
        int bufferHeight = height * supersample;
        var framebuffer = new float[bufferWidth * bufferHeight * 4];

        foreach (var shape in shapes)
            Paint(shape, framebuffer, bufferWidth, bufferHeight, supersample, context);

        var pixels = new byte[width * height * 4];
        int samples = supersample * supersample;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                // Downsample in premultiplied space so transparent pixels do
                // not drag the colour of their opaque neighbours to black.
                float r = 0, g = 0, b = 0, a = 0;
                for (int sy = 0; sy < supersample; sy++)
                {
                    int row = (y * supersample + sy) * bufferWidth;
                    for (int sx = 0; sx < supersample; sx++)
                    {
                        int i = (row + x * supersample + sx) * 4;
                        float sampleAlpha = framebuffer[i + 3];
                        r += framebuffer[i] * sampleAlpha;
                        g += framebuffer[i + 1] * sampleAlpha;
                        b += framebuffer[i + 2] * sampleAlpha;
                        a += sampleAlpha;
                    }
                }

                float outAlpha = a / samples;
                int o = (y * width + x) * 4;
                pixels[o] = ToByte(outAlpha > 0 ? r / samples / outAlpha : 0f);
                pixels[o + 1] = ToByte(outAlpha > 0 ? g / samples / outAlpha : 0f);
                pixels[o + 2] = ToByte(outAlpha > 0 ? b / samples / outAlpha : 0f);
                pixels[o + 3] = ToByte(outAlpha);
            }
        }

        int rowPitch = width * 4;
        return new TextureData(
            TextureDimension.Texture2D,
            width,
            height,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureColorSpace.Linear,
            TextureUsage.Sampled,
            new[] { new TextureSubresource(0, 0, rowPitch, rowPitch * height, pixels) });
    }

    private static byte ToByte(float value)
        => (byte)Math.Clamp((int)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f), 0, 255);

    private static void Paint(Shape shape, float[] framebuffer, int width, int height, int supersample, Context context)
    {
        // Contours are already in root user space; the view transform (and
        // only it) takes them to supersampled pixels.
        var toPixels = context.ViewTransform * Matrix3x2.CreateScale(supersample);
        if (shape.Fill is { } fill)
        {
            var contours = TransformContours(shape.Contours, toPixels);
            var coverage = ComputeCoverage(contours, shape.FillRule, width, height);
            ApplyClip(shape, coverage, width, height, toPixels);
            Composite(framebuffer, coverage, fill, shape.Alpha);
        }

        if (shape.Stroke is { } stroke && shape.StrokeWidth > 0)
        {
            var ribbon = BuildStrokeRibbon(shape);
            if (ribbon.Count > 0)
            {
                var contours = TransformContours(ribbon, toPixels);
                var coverage = ComputeCoverage(contours, FillRule.NonZero, width, height);
                ApplyClip(shape, coverage, width, height, toPixels);
                Composite(framebuffer, coverage, stroke, shape.Alpha);
            }
        }
    }

    private static void ApplyClip(Shape shape, float[] coverage, int bufferWidth, int bufferHeight, Matrix3x2 toPixels)
    {
        if (shape.ClipContours is null)
            return;

        var contours = TransformContours(shape.ClipContours, toPixels);
        var clipCoverage = ComputeCoverage(contours, shape.ClipRule, bufferWidth, bufferHeight);
        for (int i = 0; i < coverage.Length; i++)
            coverage[i] *= clipCoverage[i];
    }

    private static void Composite(float[] framebuffer, float[] coverage, ColorF color, float alpha)
    {
        for (int pixel = 0; pixel < coverage.Length; pixel++)
        {
            float sourceAlpha = MathF.Min(coverage[pixel], 1f) * color.A * alpha;
            if (sourceAlpha <= 0f)
                continue;

            int i = pixel * 4;
            float destinationAlpha = framebuffer[i + 3];
            float outAlpha = sourceAlpha + destinationAlpha * (1f - sourceAlpha);
            if (outAlpha <= 0f)
                continue;

            float destinationWeight = destinationAlpha * (1f - sourceAlpha) / outAlpha;
            framebuffer[i] = color.R * sourceAlpha / outAlpha + framebuffer[i] * destinationWeight;
            framebuffer[i + 1] = color.G * sourceAlpha / outAlpha + framebuffer[i + 1] * destinationWeight;
            framebuffer[i + 2] = color.B * sourceAlpha / outAlpha + framebuffer[i + 2] * destinationWeight;
            framebuffer[i + 3] = outAlpha;
        }
    }

    private static List<List<Vector2>> TransformContours(List<List<Vector2>> contours, Matrix3x2 matrix)
    {
        var result = new List<List<Vector2>>(contours.Count);
        foreach (var contour in contours)
        {
            var transformed = new List<Vector2>(contour.Count);
            foreach (var point in contour)
                transformed.Add(Vector2.Transform(point, matrix));
            result.Add(transformed);
        }

        return result;
    }

    /// <summary>Scanline fill producing per-pixel coverage in [0,1] (honours fill rule).</summary>
    private static float[] ComputeCoverage(List<List<Vector2>> contours, FillRule rule, int width, int height)
    {
        var coverage = new float[width * height];
        var edges = new List<(float X1, float Y1, float X2, float Y2)>();
        foreach (var contour in contours)
        {
            if (contour.Count < 2)
                continue;

            // Fill implicitly closes open subpaths (SVG paint semantics).
            for (int i = 0; i < contour.Count; i++)
            {
                var a = contour[i];
                var b = contour[(i + 1) % contour.Count];
                if (a.Y == b.Y)
                    continue;
                edges.Add((a.X, a.Y, b.X, b.Y));
            }
        }

        if (edges.Count == 0)
            return coverage;

        // Active-edge scanline walk: sort edges by their top end once, then
        // each row only intersects the edges that actually span it instead
        // of testing every edge against every row.
        edges.Sort((a, b) => MathF.Min(a.Y1, a.Y2).CompareTo(MathF.Min(b.Y1, b.Y2)));
        var active = new List<(float X1, float Y1, float X2, float Y2)>();
        int nextEdge = 0;

        var crossings = new List<(float X, int Delta)>();
        for (int py = 0; py < height; py++)
        {
            float y = py + 0.5f;
            while (nextEdge < edges.Count && MathF.Min(edges[nextEdge].Y1, edges[nextEdge].Y2) <= y)
            {
                active.Add(edges[nextEdge]);
                nextEdge++;
            }

            active.RemoveAll(e => MathF.Max(e.Y1, e.Y2) <= y);

            crossings.Clear();
            foreach (var e in active)
            {
                if (e.Y1 <= y && e.Y2 > y)
                    crossings.Add((e.X1 + (y - e.Y1) / (e.Y2 - e.Y1) * (e.X2 - e.X1), 1));
                else if (e.Y2 <= y && e.Y1 > y)
                    crossings.Add((e.X1 + (y - e.Y1) / (e.Y2 - e.Y1) * (e.X2 - e.X1), -1));
            }

            if (crossings.Count < 2)
                continue;

            crossings.Sort((a, b) => a.X.CompareTo(b.X));

            int winding = 0;
            bool evenInside = false;
            float spanStart = crossings[0].X;
            for (int c = 0; c < crossings.Count; c++)
            {
                float x = crossings[c].X;
                bool spanInside = rule == FillRule.EvenOdd ? evenInside : winding != 0;
                if (spanInside && x > spanStart)
                    AddSpan(coverage, py, width, spanStart, x);
                winding += crossings[c].Delta;
                evenInside = !evenInside;
                spanStart = x;
            }
        }

        // Spans on a row are disjoint by construction, so per-pixel coverage
        // cannot exceed 1; Composite still clamps defensively.
        return coverage;
    }

    private static void AddSpan(float[] coverage, int py, int width, float x0, float x1)
    {
        int start = Math.Max(0, (int)MathF.Floor(x0));
        int end = Math.Min(width - 1, (int)MathF.Ceiling(x1) - 1);
        int row = py * width;
        for (int px = start; px <= end; px++)
        {
            float overlap = MathF.Min(x1, px + 1f) - MathF.Max(x0, px);
            if (overlap > 0)
                coverage[row + px] += overlap;
        }
    }

    // ------------------------------------------------------------------ stroke

    private static List<List<Vector2>> BuildStrokeRibbon(Shape shape)
    {
        var contours = new List<List<Vector2>>();
        float half = shape.StrokeWidth * 0.5f;
        for (int c = 0; c < shape.Contours.Count; c++)
        {
            var contour = shape.Contours[c];
            if (contour.Count < 2)
                continue;

            bool closed = c < shape.ContourClosed.Count && shape.ContourClosed[c];
            int segmentCount = closed ? contour.Count : contour.Count - 1;
            for (int s = 0; s < segmentCount; s++)
            {
                var a = contour[s];
                var b = contour[(s + 1) % contour.Count];
                var delta = b - a;
                float length = delta.Length();
                if (length < 1e-6f)
                    continue;

                var direction = delta / length;
                var normal = new Vector2(-direction.Y, direction.X) * half;
                contours.Add(new List<Vector2> { a + normal, b + normal, b - normal, a - normal });

                bool isLast = s == segmentCount - 1;
                if (!closed && isLast)
                {
                    AddCap(contours, b, direction, half, shape.LineCap);
                }
                else
                {
                    var nextPoint = contour[(s + 1) % contour.Count];
                    var nextDelta = contour[(s + 2) % contour.Count] - nextPoint;
                    float nextLength = nextDelta.Length();
                    if (nextLength > 1e-6f)
                        AddJoin(contours, nextPoint, direction, nextDelta / nextLength, half, shape.LineJoin);
                }

                if (s == 0 && !closed)
                    AddCap(contours, a, -direction, half, shape.LineCap);
            }
        }

        return contours;
    }

    private static void AddCap(List<List<Vector2>> contours, Vector2 centre, Vector2 direction, float half, string cap)
    {
        var normal = new Vector2(-direction.Y, direction.X);
        if (cap.Equals("round", StringComparison.OrdinalIgnoreCase))
        {
            var fan = new List<Vector2> { centre };
            const int steps = 8;
            for (int i = 0; i <= steps; i++)
            {
                float angle = MathF.PI * i / steps;
                var offset = (normal * MathF.Cos(angle) + direction * MathF.Sin(angle)) * half;
                fan.Add(centre + offset);
            }

            contours.Add(fan);
        }
        else if (cap.Equals("square", StringComparison.OrdinalIgnoreCase))
        {
            var extended = direction * half;
            contours.Add(new List<Vector2>
            {
                centre + normal * half + extended,
                centre - normal * half + extended,
                centre - normal * half,
                centre + normal * half,
            });
        }
        // "butt" needs nothing beyond the segment quad.
    }

    private static void AddJoin(List<List<Vector2>> contours, Vector2 point, Vector2 inDir, Vector2 outDir, float half, string join)
    {
        var inNormal = new Vector2(-inDir.Y, inDir.X);
        var outNormal = new Vector2(-outDir.Y, outDir.X);
        float cross = inDir.X * outDir.Y - inDir.Y * outDir.X;
        if (MathF.Abs(cross) < 1e-6f)
            return;

        // The fan lives on the outside of the turn.
        float side = cross > 0 ? 1f : -1f;
        var a = point + inNormal * (half * side);
        var b = point + outNormal * (half * side);

        if (join.Equals("round", StringComparison.OrdinalIgnoreCase))
        {
            var fan = new List<Vector2> { point, a };
            float start = MathF.Atan2(a.Y - point.Y, a.X - point.X);
            float end = MathF.Atan2(b.Y - point.Y, b.X - point.X);
            float sweep = end - start;
            while (sweep > MathF.PI) sweep -= MathF.PI * 2;
            while (sweep < -MathF.PI) sweep += MathF.PI * 2;
            int steps = Math.Max(2, (int)MathF.Ceiling(MathF.Abs(sweep) / (MathF.PI / 8f)));
            for (int i = 1; i < steps; i++)
            {
                float angle = start + sweep * i / steps;
                fan.Add(point + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * half);
            }

            fan.Add(b);
            contours.Add(fan);
        }
        else if (join.Equals("bevel", StringComparison.OrdinalIgnoreCase))
        {
            contours.Add(new List<Vector2> { point, a, b });
        }
        else
        {
            // Miter (clamped): extend the two offset edges to their crossing,
            // falling back to bevel when the miter would be extreme.
            var miter = MiterPoint(point + inNormal * (half * side), inDir, point + outNormal * (half * side), outDir);
            float miterLength = (miter - point).Length();
            if (miterLength <= half * 4f)
                contours.Add(new List<Vector2> { point, a, miter, b });
            else
                contours.Add(new List<Vector2> { point, a, b });
        }
    }

    private static Vector2 MiterPoint(Vector2 onFirst, Vector2 dirFirst, Vector2 onSecond, Vector2 dirSecond)
    {
        float denominator = dirFirst.X * dirSecond.Y - dirFirst.Y * dirSecond.X;
        if (MathF.Abs(denominator) < 1e-9f)
            return onFirst;

        var delta = onSecond - onFirst;
        float t = (delta.X * dirSecond.Y - delta.Y * dirSecond.X) / denominator;
        return onFirst + dirFirst * t;
    }

    // ------------------------------------------------------------------ parsing

    private static XDocument ParseDocument(byte[] bytes, out XElement root)
    {
        string text = Encoding.UTF8.GetString(bytes).Trim();
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
        };

        XDocument document;
        try
        {
            using var reader = new StringReader(text);
            using var xml = XmlReader.Create(reader, settings);
            document = XDocument.Load(xml);
        }
        catch
        {
            // Inline SvgContent may be a bare fragment without an <svg> wrapper.
            string wrapped = "<svg xmlns=\"http://www.w3.org/2000/svg\">" + text + "</svg>";
            using var reader = new StringReader(wrapped);
            using var xml = XmlReader.Create(reader, settings);
            document = XDocument.Load(xml);
        }

        root = document.Root ?? throw new InvalidOperationException("SVG has no root element.");
        return document;
    }

    private static Dictionary<string, XElement> BuildIdIndex(XDocument document)
    {
        var index = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var element in document.Descendants())
        {
            string? id = GetAttr(element, "id");
            if (!string.IsNullOrEmpty(id) && !index.ContainsKey(id))
                index[id!] = element;
        }

        return index;
    }

    private static string? GetAttr(XElement element, string name)
    {
        var attr = element.Attribute(name);
        if (attr is not null)
            return attr.Value;

        foreach (var candidate in element.Attributes())
        {
            if (candidate.Name.LocalName.Equals(name, StringComparison.Ordinal))
                return candidate.Value;
        }

        return null;
    }

    private static void WalkChildren(XElement parent, Style style, Matrix3x2 transform, List<Shape> shapes, Context context)
    {
        foreach (var child in parent.Elements())
            Walk(child, style, transform, shapes, context);
    }

    private static void Walk(XElement element, Style inherited, Matrix3x2 transform, List<Shape> shapes, Context context)
    {
        if (context.Depth > 64)
            return;
        context.Depth++;

        try
        {
            string name = element.Name.LocalName;
            switch (name)
            {
                case "defs":
                case "clipPath":
                case "title":
                case "desc":
                case "metadata":
                case "style":
                case "script":
                    return;
            }

            var style = inherited.Clone();
            ApplyStyle(element, style, context);
            var local = ParseTransform(GetAttr(element, "transform")) * transform;

            if (style.Hidden)
                return;

            switch (name)
            {
                case "svg":
                    WalkSvg(element, style, local, shapes, context);
                    break;
                case "g":
                case "a":
                case "switch":
                case "symbol":
                    WalkChildren(element, style, local, shapes, context);
                    break;
                case "use":
                    WalkUse(element, style, local, shapes, context);
                    break;
                case "path":
                case "rect":
                case "circle":
                case "ellipse":
                case "polygon":
                case "polyline":
                case "line":
                    AddShape(element, name, style, local, shapes, context);
                    break;
                default:
                    // Unknown containers may still nest shapes we support.
                    WalkChildren(element, style, local, shapes, context);
                    break;
            }
        }
        finally
        {
            context.Depth--;
        }
    }

    private static void WalkSvg(XElement element, Style style, Matrix3x2 transform, List<Shape> shapes, Context context)
    {
        var parts = ParseNumbers(GetAttr(element, "viewBox") ?? "");
        float? width = ParseLength(GetAttr(element, "width"));
        float? height = ParseLength(GetAttr(element, "height"));
        float x = ParseLength(GetAttr(element, "x")) ?? 0f;
        float y = ParseLength(GetAttr(element, "y")) ?? 0f;

        Matrix3x2 local = transform;
        if (parts.Count >= 4 && width is > 0 && height is > 0)
        {
            local = ViewTransform(parts[0], parts[1], parts[2], parts[3], x, y, width.Value, height.Value,
                      GetAttr(element, "preserveAspectRatio") ?? "xMidYMid meet") * transform;
        }

        WalkChildren(element, style, local, shapes, context);
    }

    private static void WalkUse(XElement element, Style style, Matrix3x2 transform, List<Shape> shapes, Context context)
    {
        string? href = GetAttr(element, "href");
        if (string.IsNullOrWhiteSpace(href) || !href.StartsWith('#'))
            return;

        if (!context.ById.TryGetValue(href.Substring(1), out var referenced))
            return;

        float x = ParseLength(GetAttr(element, "x")) ?? 0f;
        float y = ParseLength(GetAttr(element, "y")) ?? 0f;

        if (referenced.Name.LocalName is "symbol" or "svg")
        {
            var cloneStyle = style.Clone();
            ApplyStyle(referenced, cloneStyle, context);
            float width = ParseLength(GetAttr(element, "width")) ?? ParseLength(GetAttr(referenced, "width")) ?? 0f;
            float height = ParseLength(GetAttr(element, "height")) ?? ParseLength(GetAttr(referenced, "height")) ?? 0f;
            var parts = ParseNumbers(GetAttr(referenced, "viewBox") ?? "");
            Matrix3x2 view = Matrix3x2.CreateTranslation(x, y) * transform;
            if (parts.Count >= 4 && width > 0 && height > 0)
            {
                view = ViewTransform(parts[0], parts[1], parts[2], parts[3], x, y, width, height,
                           GetAttr(referenced, "preserveAspectRatio") ?? "xMidYMid meet") * transform;
            }

            WalkChildren(referenced, cloneStyle, view, shapes, context);
            return;
        }

        var local = Matrix3x2.CreateTranslation(x, y) * transform;
        Walk(referenced, style, local, shapes, context);
    }

    private static void AddShape(XElement element, string name, Style style, Matrix3x2 transform, List<Shape> shapes, Context context)
    {
        float matrixScale = context.ScaleOf(transform);
        float localTolerance = context.FlattenTolerance / MathF.Max(matrixScale, 0.0001f);

        List<List<Vector2>> contours;
        List<bool> closedFlags;
        switch (name)
        {
            case "path":
                contours = ParsePath(GetAttr(element, "d") ?? "", transform, localTolerance, out closedFlags);
                break;
            case "rect":
                contours = RectContours(element, transform, localTolerance);
                closedFlags = AllClosed(contours.Count, true);
                break;
            case "circle":
                contours = EllipseContours(
                    ParseLength(GetAttr(element, "cx")) ?? 0f,
                    ParseLength(GetAttr(element, "cy")) ?? 0f,
                    ParseLength(GetAttr(element, "r")) ?? 0f,
                    ParseLength(GetAttr(element, "r")) ?? 0f,
                    transform, localTolerance);
                closedFlags = AllClosed(contours.Count, true);
                break;
            case "ellipse":
                contours = EllipseContours(
                    ParseLength(GetAttr(element, "cx")) ?? 0f,
                    ParseLength(GetAttr(element, "cy")) ?? 0f,
                    ParseLength(GetAttr(element, "rx")) ?? 0f,
                    ParseLength(GetAttr(element, "ry")) ?? 0f,
                    transform, localTolerance);
                closedFlags = AllClosed(contours.Count, true);
                break;
            case "polygon":
                contours = PointsContours(GetAttr(element, "points"), transform);
                closedFlags = AllClosed(contours.Count, true);
                break;
            case "polyline":
                contours = PointsContours(GetAttr(element, "points"), transform);
                closedFlags = AllClosed(contours.Count, false);
                break;
            case "line":
                contours = new List<List<Vector2>>
                {
                    new()
                    {
                        Vector2.Transform(new Vector2(
                            ParseLength(GetAttr(element, "x1")) ?? 0f,
                            ParseLength(GetAttr(element, "y1")) ?? 0f), transform),
                        Vector2.Transform(new Vector2(
                            ParseLength(GetAttr(element, "x2")) ?? 0f,
                            ParseLength(GetAttr(element, "y2")) ?? 0f), transform),
                    },
                };
                closedFlags = AllClosed(contours.Count, false);
                break;
            default:
                return;
        }

        if (contours.Count == 0)
            return;

        var shape = new Shape
        {
            Contours = contours,
            ContourClosed = closedFlags,
            Fill = style.Fill is { } fill ? new ColorF(fill.R, fill.G, fill.B, fill.A * style.FillOpacity) : null,
            FillRule = style.FillRule,
            Stroke = style.Stroke is { } stroke ? new ColorF(stroke.R, stroke.G, stroke.B, stroke.A * style.StrokeOpacity) : null,
            StrokeWidth = style.StrokeWidth * matrixScale,
            LineCap = style.StrokeLineCap,
            LineJoin = style.StrokeLineJoin,
            Alpha = style.Opacity,
        };

        if (!string.IsNullOrWhiteSpace(style.ClipPathId) &&
            context.ById.TryGetValue(style.ClipPathId, out var clip) &&
            clip.Name.LocalName == "clipPath" &&
            !"objectBoundingBox".Equals(GetAttr(clip, "clipPathUnits"), StringComparison.OrdinalIgnoreCase))
        {
            var clipStyle = new Style();
            var clipContours = new List<List<Vector2>>();
            var clipTransform = ParseTransform(GetAttr(clip, "transform")) * transform;
            foreach (var child in clip.Elements())
            {
                string childName = child.Name.LocalName;
                if (childName is not ("path" or "rect" or "circle" or "ellipse" or "polygon" or "polyline" or "line" or "use" or "g"))
                    continue;

                var childShapes = new List<Shape>();
                Walk(child, clipStyle, clipTransform, childShapes, context);
                foreach (var childShape in childShapes)
                    clipContours.AddRange(childShape.Contours);
            }

            if (clipContours.Count > 0)
            {
                shape.ClipContours = clipContours;
                shape.ClipRule = ParseFillRule(GetAttr(clip, "clip-rule")) ?? FillRule.NonZero;
            }
        }

        shapes.Add(shape);
    }

    private static List<bool> AllClosed(int count, bool value)
    {
        var flags = new List<bool>(count);
        for (int i = 0; i < count; i++)
            flags.Add(value);
        return flags;
    }

    private static List<List<Vector2>> RectContours(XElement element, Matrix3x2 transform, float tolerance)
    {
        float x = ParseLength(GetAttr(element, "x")) ?? 0f;
        float y = ParseLength(GetAttr(element, "y")) ?? 0f;
        float w = ParseLength(GetAttr(element, "width")) ?? 0f;
        float h = ParseLength(GetAttr(element, "height")) ?? 0f;
        if (w <= 0 || h <= 0)
            return new List<List<Vector2>>();

        float rx = ParseLength(GetAttr(element, "rx")) ?? ParseLength(GetAttr(element, "ry")) ?? 0f;
        float ry = ParseLength(GetAttr(element, "ry")) ?? rx;
        rx = Math.Min(rx, w * 0.5f);
        ry = Math.Min(ry, h * 0.5f);

        var points = new List<Vector2>();
        if (rx <= 0 || ry <= 0)
        {
            points.Add(new Vector2(x, y));
            points.Add(new Vector2(x + w, y));
            points.Add(new Vector2(x + w, y + h));
            points.Add(new Vector2(x, y + h));
        }
        else
        {
            AppendArc(points, new Vector2(x + w - rx, y + ry), rx, ry, -90f, 0f, tolerance, includeStart: true);
            AppendArc(points, new Vector2(x + w - rx, y + h - ry), rx, ry, 0f, 90f, tolerance);
            AppendArc(points, new Vector2(x + rx, y + h - ry), rx, ry, 90f, 180f, tolerance);
            AppendArc(points, new Vector2(x + rx, y + ry), rx, ry, 180f, 270f, tolerance);
        }

        return new List<List<Vector2>> { TransformPoints(points, transform) };
    }

    private static List<List<Vector2>> EllipseContours(float cx, float cy, float rx, float ry, Matrix3x2 transform, float tolerance)
    {
        if (rx <= 0 || ry <= 0)
            return new List<List<Vector2>>();

        var points = new List<Vector2>();
        AppendArc(points, new Vector2(cx, cy), rx, ry, 0f, 360f, tolerance, includeStart: true, full: true);
        return new List<List<Vector2>> { TransformPoints(points, transform) };
    }

    private static List<List<Vector2>> PointsContours(string? pointsAttr, Matrix3x2 transform)
    {
        var numbers = ParseNumbers(pointsAttr ?? "");
        if (numbers.Count < 4)
            return new List<List<Vector2>>();

        var points = new List<Vector2>(numbers.Count / 2);
        for (int i = 0; i + 1 < numbers.Count; i += 2)
            points.Add(new Vector2(numbers[i], numbers[i + 1]));
        return new List<List<Vector2>> { TransformPoints(points, transform) };
    }

    private static List<Vector2> TransformPoints(List<Vector2> points, Matrix3x2 matrix)
    {
        var result = new List<Vector2>(points.Count);
        foreach (var point in points)
            result.Add(Vector2.Transform(point, matrix));
        return result;
    }

    private static void AppendArc(List<Vector2> points, Vector2 centre, float rx, float ry, float startDeg, float endDeg, float tolerance, bool includeStart = false, bool full = false)
    {
        float radius = MathF.Max(rx, ry);
        float step = 15f;
        if (tolerance > 0 && radius > tolerance)
        {
            float cos = Math.Clamp(1f - tolerance / radius, -1f, 1f);
            step = Math.Clamp(2f * MathF.Acos(cos) * 180f / MathF.PI, 2f, 30f);
        }

        float sweep = endDeg - startDeg;
        int segments = Math.Max(2, (int)MathF.Ceiling(MathF.Abs(sweep) / step));
        for (int i = includeStart ? 0 : 1; i <= segments; i++)
        {
            if (full && i == segments)
                break;
            float angle = (startDeg + sweep * i / segments) * MathF.PI / 180f;
            points.Add(new Vector2(centre.X + rx * MathF.Cos(angle), centre.Y + ry * MathF.Sin(angle)));
        }
    }

    // ------------------------------------------------------------------ path

    private static List<List<Vector2>> ParsePath(string d, Matrix3x2 transform, float tolerance, out List<bool> closedFlags)
    {
        var contours = new List<List<Vector2>>();
        var closedList = new List<bool>();
        closedFlags = closedList;
        if (string.IsNullOrWhiteSpace(d))
            return contours;

        List<Vector2>? currentContour = null;
        Vector2 current = Vector2.Zero;
        Vector2 subpathStart = Vector2.Zero;
        Vector2? lastCubicControl = null;
        Vector2? lastQuadControl = null;
        char command = '\0';
        bool movePending = false;

        var reader = new PathReader(d);

        Vector2 Absolute(float x, float y, bool relative)
            => relative ? new Vector2(current.X + x, current.Y + y) : new Vector2(x, y);

        void BeginSubpath(Vector2 point)
        {
            EndSubpath(false);
            current = point;
            subpathStart = point;
            movePending = false;
            currentContour = new List<Vector2> { Vector2.Transform(point, transform) };
        }

        void EndSubpath(bool closed)
        {
            if (currentContour is { Count: > 0 })
            {
                contours.Add(currentContour);
                closedList.Add(closed);
            }

            currentContour = null;
        }

        void LineTo(Vector2 point)
        {
            currentContour ??= new List<Vector2> { Vector2.Transform(current, transform) };
            currentContour.Add(Vector2.Transform(point, transform));
            current = point;
            lastCubicControl = null;
            lastQuadControl = null;
        }

        void CurveTo(Vector2 control1, Vector2 control2, Vector2 end)
        {
            currentContour ??= new List<Vector2> { Vector2.Transform(current, transform) };
            FlattenCubic(currentContour, current, control1, control2, end, tolerance, transform);
            current = end;
            lastCubicControl = control2;
            lastQuadControl = null;
        }

        void QuadTo(Vector2 control, Vector2 end)
        {
            currentContour ??= new List<Vector2> { Vector2.Transform(current, transform) };
            FlattenQuadratic(currentContour, current, control, end, tolerance, transform);
            current = end;
            lastQuadControl = control;
            lastCubicControl = null;
        }

        void ArcTo(float rx, float ry, float rotationDeg, bool largeArc, bool sweep, Vector2 end)
        {
            currentContour ??= new List<Vector2> { Vector2.Transform(current, transform) };
            FlattenArc(currentContour, current, rx, ry, rotationDeg, largeArc, sweep, end, tolerance, transform);
            current = end;
            lastCubicControl = null;
            lastQuadControl = null;
        }

        while (!reader.End)
        {
            if (reader.TryReadCommand(out char letter))
            {
                command = letter;
                movePending = command is 'M' or 'm';
                if (command is 'Z' or 'z')
                {
                    if (currentContour is not null)
                    {
                        current = subpathStart;
                        EndSubpath(true);
                    }

                    lastCubicControl = null;
                    lastQuadControl = null;
                    continue;
                }

                continue;
            }

            bool relative = char.IsLower(command);
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    if (!reader.ReadNumber(out float mx) || !reader.ReadNumber(out float my))
                        goto Done;

                    if (movePending)
                    {
                        BeginSubpath(Absolute(mx, my, relative));
                        command = relative ? 'l' : 'L';
                    }
                    else
                    {
                        LineTo(Absolute(mx, my, relative));
                    }

                    break;
                case 'L':
                    if (!reader.ReadNumber(out float lx) || !reader.ReadNumber(out float ly))
                        goto Done;

                    LineTo(Absolute(lx, ly, relative));
                    break;
                case 'H':
                    if (!reader.ReadNumber(out float hx))
                        goto Done;

                    LineTo(new Vector2(relative ? current.X + hx : hx, current.Y));
                    break;
                case 'V':
                    if (!reader.ReadNumber(out float vy))
                        goto Done;

                    LineTo(new Vector2(current.X, relative ? current.Y + vy : vy));
                    break;
                case 'C':
                    if (!reader.ReadNumber(out float c1x) || !reader.ReadNumber(out float c1y) ||
                        !reader.ReadNumber(out float c2x) || !reader.ReadNumber(out float c2y) ||
                        !reader.ReadNumber(out float cx) || !reader.ReadNumber(out float cy))
                        goto Done;

                    CurveTo(Absolute(c1x, c1y, relative), Absolute(c2x, c2y, relative), Absolute(cx, cy, relative));
                    break;
                case 'S':
                    if (!reader.ReadNumber(out float s2x) || !reader.ReadNumber(out float s2y) ||
                        !reader.ReadNumber(out float sx) || !reader.ReadNumber(out float sy))
                        goto Done;

                    var sControl1 = lastCubicControl is { } reflectedCubic
                        ? new Vector2(2 * current.X - reflectedCubic.X, 2 * current.Y - reflectedCubic.Y)
                        : current;
                    CurveTo(sControl1, Absolute(s2x, s2y, relative), Absolute(sx, sy, relative));
                    break;
                case 'Q':
                    if (!reader.ReadNumber(out float q1x) || !reader.ReadNumber(out float q1y) ||
                        !reader.ReadNumber(out float qx) || !reader.ReadNumber(out float qy))
                        goto Done;

                    QuadTo(Absolute(q1x, q1y, relative), Absolute(qx, qy, relative));
                    break;
                case 'T':
                    if (!reader.ReadNumber(out float tx) || !reader.ReadNumber(out float ty))
                        goto Done;

                    var tControl = lastQuadControl is { } reflectedQuad
                        ? new Vector2(2 * current.X - reflectedQuad.X, 2 * current.Y - reflectedQuad.Y)
                        : current;
                    QuadTo(tControl, Absolute(tx, ty, relative));
                    break;
                case 'A':
                    if (!reader.ReadNumber(out float arx) || !reader.ReadNumber(out float ary) ||
                        !reader.ReadNumber(out float arot) || !reader.ReadFlag(out bool largeArc) ||
                        !reader.ReadFlag(out bool sweepFlag) ||
                        !reader.ReadNumber(out float ax) || !reader.ReadNumber(out float ay))
                        goto Done;

                    ArcTo(MathF.Abs(arx), MathF.Abs(ary), arot, largeArc, sweepFlag, Absolute(ax, ay, relative));
                    break;
                default:
                    goto Done;
            }
        }

    Done:
        EndSubpath(false);
        return contours;
    }

    private sealed class PathReader
    {
        private readonly string _text;
        private int _index;

        public PathReader(string text) => _text = text;

        public bool End
        {
            get
            {
                SkipSeparators();
                return _index >= _text.Length;
            }
        }

        private void SkipSeparators()
        {
            while (_index < _text.Length && (_text[_index] is ' ' or '\t' or '\r' or '\n' or ','))
                _index++;
        }

        public bool TryReadCommand(out char letter)
        {
            SkipSeparators();
            letter = '\0';
            if (_index < _text.Length && char.IsLetter(_text[_index]))
            {
                // Exponent markers are consumed by ReadNumber, so a letter
                // here is a command (or garbage the caller abandons on).
                letter = _text[_index++];
                return true;
            }

            return false;
        }

        public bool ReadNumber(out float value)
        {
            value = 0f;
            SkipSeparators();
            if (_index >= _text.Length)
                return false;

            int start = _index;
            if (_text[_index] is '-' or '+')
                _index++;

            bool anyDigit = false;
            while (_index < _text.Length && char.IsDigit(_text[_index]))
            {
                _index++;
                anyDigit = true;
            }

            if (_index < _text.Length && _text[_index] == '.')
            {
                _index++;
                while (_index < _text.Length && char.IsDigit(_text[_index]))
                {
                    _index++;
                    anyDigit = true;
                }
            }

            if (!anyDigit)
            {
                _index = start;
                return false;
            }

            if (_index < _text.Length && (_text[_index] is 'e' or 'E'))
            {
                int exponentStart = _index;
                _index++;
                if (_index < _text.Length && (_text[_index] is '-' or '+'))
                    _index++;

                bool exponentDigit = false;
                while (_index < _text.Length && char.IsDigit(_text[_index]))
                {
                    _index++;
                    exponentDigit = true;
                }

                if (!exponentDigit)
                    _index = exponentStart;
            }

            return float.TryParse(
                _text.Substring(start, _index - start),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value);
        }

        public bool ReadFlag(out bool value)
        {
            value = false;
            SkipSeparators();
            if (_index >= _text.Length || _text[_index] is not ('0' or '1'))
                return false;

            value = _text[_index++] == '1';
            return true;
        }
    }

    private static void FlattenCubic(List<Vector2> output, Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float tolerance, Matrix3x2 transform, int depth = 0)
    {
        if (depth >= 16 || CubicFlatness(p0, p1, p2, p3) <= tolerance)
        {
            output.Add(Vector2.Transform(p3, transform));
            return;
        }

        var q0 = Midpoint(p0, p1);
        var q1 = Midpoint(p1, p2);
        var q2 = Midpoint(p2, p3);
        var r0 = Midpoint(q0, q1);
        var r1 = Midpoint(q1, q2);
        var mid = Midpoint(r0, r1);
        FlattenCubic(output, p0, q0, r0, mid, tolerance, transform, depth + 1);
        FlattenCubic(output, mid, r1, q2, p3, tolerance, transform, depth + 1);
    }

    private static void FlattenQuadratic(List<Vector2> output, Vector2 p0, Vector2 p1, Vector2 p2, float tolerance, Matrix3x2 transform, int depth = 0)
    {
        if (depth >= 14 || DistanceToLine(p1, p0, p2) <= tolerance)
        {
            output.Add(Vector2.Transform(p2, transform));
            return;
        }

        var q0 = Midpoint(p0, p1);
        var q1 = Midpoint(p1, p2);
        var mid = Midpoint(q0, q1);
        FlattenQuadratic(output, p0, q0, mid, tolerance, transform, depth + 1);
        FlattenQuadratic(output, mid, q1, p2, tolerance, transform, depth + 1);
    }

    private static float CubicFlatness(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3)
    {
        if ((p3 - p0).LengthSquared() < 1e-12f)
            return MathF.Max((p1 - p0).Length(), (p2 - p0).Length());

        return MathF.Max(DistanceToLine(p1, p0, p3), DistanceToLine(p2, p0, p3));
    }

    private static float DistanceToLine(Vector2 point, Vector2 lineStart, Vector2 lineEnd)
    {
        var delta = lineEnd - lineStart;
        float length = delta.Length();
        if (length < 1e-9f)
            return (point - lineStart).Length();

        return MathF.Abs((point - lineStart).X * delta.Y - (point - lineStart).Y * delta.X) / length;
    }

    private static Vector2 Midpoint(Vector2 a, Vector2 b) => (a + b) * 0.5f;

    private static void FlattenArc(
        List<Vector2> output, Vector2 from, float rx, float ry, float rotationDeg,
        bool largeArc, bool sweep, Vector2 to, float tolerance, Matrix3x2 transform)
    {
        if (rx <= 0f || ry <= 0f || from == to)
        {
            output.Add(Vector2.Transform(to, transform));
            return;
        }

        float phi = rotationDeg * MathF.PI / 180f;
        float cosPhi = MathF.Cos(phi);
        float sinPhi = MathF.Sin(phi);

        var delta = (from - to) * 0.5f;
        float primeX = cosPhi * delta.X + sinPhi * delta.Y;
        float primeY = -sinPhi * delta.X + cosPhi * delta.Y;

        float lambda = primeX * primeX / (rx * rx) + primeY * primeY / (ry * ry);
        if (lambda > 1f)
        {
            float scale = MathF.Sqrt(lambda);
            rx *= scale;
            ry *= scale;
        }

        float numerator = MathF.Max(0f, rx * rx * ry * ry - rx * rx * primeY * primeY - ry * ry * primeX * primeX);
        float denominator = rx * rx * primeY * primeY + ry * ry * primeX * primeX;
        float factor = denominator <= 0f ? 0f : MathF.Sqrt(numerator / denominator);
        if (largeArc == sweep)
            factor = -factor;

        float centrePrimeX = factor * rx * primeY / ry;
        float centrePrimeY = -factor * ry * primeX / rx;

        var centre = new Vector2(
            cosPhi * centrePrimeX - sinPhi * centrePrimeY,
            sinPhi * centrePrimeX + cosPhi * centrePrimeY) + (from + to) * 0.5f;

        // unitStart/unitEnd are already in unit-circle space, so a plain
        // atan2 pair gives the start angle and signed sweep directly.
        var unitStart = new Vector2((primeX - centrePrimeX) / rx, (primeY - centrePrimeY) / ry);
        var unitEnd = new Vector2((-primeX - centrePrimeX) / rx, (-primeY - centrePrimeY) / ry);
        float startAngle = MathF.Atan2(unitStart.Y, unitStart.X);
        float deltaAngle = MathF.Atan2(unitEnd.Y, unitEnd.X) - startAngle;
        while (!sweep && deltaAngle > 0)
            deltaAngle -= MathF.PI * 2f;
        while (sweep && deltaAngle < 0)
            deltaAngle += MathF.PI * 2f;

        float radius = MathF.Max(rx, ry);
        float stepAngle = tolerance > 0 && radius > tolerance
            ? Math.Clamp(2f * MathF.Acos(Math.Clamp(1f - tolerance / radius, -1f, 1f)), 0.02f, 0.5f)
            : 0.25f;
        int segments = Math.Clamp((int)MathF.Ceiling(MathF.Abs(deltaAngle) / stepAngle), 1, 720);

        for (int i = 1; i <= segments; i++)
        {
            float angle = startAngle + deltaAngle * i / segments;
            var unit = new Vector2(MathF.Cos(angle) * rx, MathF.Sin(angle) * ry);
            var point = new Vector2(
                cosPhi * unit.X - sinPhi * unit.Y,
                sinPhi * unit.X + cosPhi * unit.Y) + centre;
            output.Add(Vector2.Transform(i == segments ? to : point, transform));
        }
    }

    // ------------------------------------------------------------------ style

    private static void ApplyStyle(XElement element, Style style, Context context)
    {
        ApplyPaint(style, GetAttr(element, "fill"), context, isStroke: false);
        ApplyPaint(style, GetAttr(element, "stroke"), context, isStroke: true);
        if (ParseFloat(GetAttr(element, "fill-opacity"), out float fillOpacity))
            style.FillOpacity = Math.Clamp(fillOpacity, 0f, 1f);
        if (ParseFloat(GetAttr(element, "stroke-opacity"), out float strokeOpacity))
            style.StrokeOpacity = Math.Clamp(strokeOpacity, 0f, 1f);
        if (ParseFloatValue(GetAttr(element, "stroke-width"), out float strokeWidth))
            style.StrokeWidth = Math.Max(0f, strokeWidth);
        if (ParseFillRule(GetAttr(element, "fill-rule")) is { } fillRule)
            style.FillRule = fillRule;
        if (GetAttr(element, "stroke-linecap") is { } lineCap)
            style.StrokeLineCap = lineCap.Trim().ToLowerInvariant();
        if (GetAttr(element, "stroke-linejoin") is { } lineJoin)
            style.StrokeLineJoin = lineJoin.Trim().ToLowerInvariant();
        if (ParseFloat(GetAttr(element, "opacity"), out float opacity))
            style.Opacity = Math.Clamp(opacity, 0f, 1f);
        if (ParsePaint(GetAttr(element, "color"), style, context) is { } color)
            style.Color = color;
        if (ParseUrlId(GetAttr(element, "clip-path")) is { } clipId)
            style.ClipPathId = clipId;

        string? display = GetAttr(element, "display")?.Trim();
        if (display is not null && display.Equals("none", StringComparison.OrdinalIgnoreCase))
            style.Hidden = true;
        string? visibility = GetAttr(element, "visibility")?.Trim();
        if (visibility is not null &&
            (visibility.Equals("hidden", StringComparison.OrdinalIgnoreCase) ||
             visibility.Equals("collapse", StringComparison.OrdinalIgnoreCase)))
            style.Hidden = true;

        string? inlineStyle = GetAttr(element, "style");
        if (!string.IsNullOrWhiteSpace(inlineStyle))
        {
            foreach (var declaration in inlineStyle.Split(';'))
            {
                int colon = declaration.IndexOf(':');
                if (colon <= 0)
                    continue;

                string property = declaration.Substring(0, colon).Trim().ToLowerInvariant();
                string value = declaration.Substring(colon + 1).Trim();
                switch (property)
                {
                    case "fill":
                        ApplyPaint(style, value, context, isStroke: false);
                        break;
                    case "stroke":
                        ApplyPaint(style, value, context, isStroke: true);
                        break;
                    case "fill-opacity":
                        if (ParseFloat(value, out float fo)) style.FillOpacity = Math.Clamp(fo, 0f, 1f);
                        break;
                    case "stroke-opacity":
                        if (ParseFloat(value, out float so)) style.StrokeOpacity = Math.Clamp(so, 0f, 1f);
                        break;
                    case "stroke-width":
                        if (ParseFloatValue(value, out float sw)) style.StrokeWidth = Math.Max(0f, sw);
                        break;
                    case "fill-rule":
                        if (ParseFillRule(value) is { } fr) style.FillRule = fr;
                        break;
                    case "stroke-linecap":
                        style.StrokeLineCap = value.ToLowerInvariant();
                        break;
                    case "stroke-linejoin":
                        style.StrokeLineJoin = value.ToLowerInvariant();
                        break;
                    case "opacity":
                        if (ParseFloat(value, out float op)) style.Opacity = Math.Clamp(op, 0f, 1f);
                        break;
                    case "color":
                        if (ParsePaint(value, style, context) is { } c) style.Color = c;
                        break;
                    case "clip-path":
                        if (ParseUrlId(value) is { } cp) style.ClipPathId = cp;
                        break;
                    case "display":
                        style.Hidden = value.Equals("none", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "visibility":
                        style.Hidden = value.Equals("hidden", StringComparison.OrdinalIgnoreCase) ||
                                       value.Equals("collapse", StringComparison.OrdinalIgnoreCase);
                        break;
                }
            }
        }
    }

    private static void ApplyPaint(Style style, string? value, Context context, bool isStroke)
    {
        if (value is null)
            return;

        string trimmed = value.Trim();
        if (trimmed.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            return;

        var paint = ParsePaint(trimmed, style, context);
        if (isStroke)
            style.Stroke = paint;
        else
            style.Fill = paint;
    }

    private static FillRule? ParseFillRule(string? value)
        => value?.Trim().ToLowerInvariant() switch
        {
            "evenodd" => FillRule.EvenOdd,
            "nonzero" => FillRule.NonZero,
            _ => null,
        };

    private static string? ParseUrlId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string trimmed = value.Trim();
        int hash = trimmed.IndexOf('#');
        if (hash < 0)
            return null;

        int end = trimmed.IndexOf(')', hash);
        string id = end > hash ? trimmed.Substring(hash + 1, end - hash - 1) : trimmed.Substring(hash + 1);
        return id.Trim().Trim('\'', '"');
    }

    private static ColorF? ParsePaint(string? value, Style style, Context context)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string trimmed = value.Trim();
        if (trimmed.Equals("none", StringComparison.OrdinalIgnoreCase))
            return null;
        if (trimmed.Equals("currentColor", StringComparison.OrdinalIgnoreCase))
            return style.Color;
        if (trimmed.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
        {
            // Gradients collapse to their first stop colour; patterns too.
            string? id = ParseUrlId(trimmed);
            if (id is not null && context.ById.TryGetValue(id, out var paintElement))
            {
                foreach (var stop in paintElement.Elements())
                {
                    if (!stop.Name.LocalName.Equals("stop", StringComparison.Ordinal))
                        continue;

                    string? stopColor = GetAttr(stop, "stop-color");
                    string? inline = GetAttr(stop, "style");
                    if (inline is not null)
                    {
                        foreach (var declaration in inline.Split(';'))
                        {
                            int colon = declaration.IndexOf(':');
                            if (colon > 0 && declaration.Substring(0, colon).Trim().Equals("stop-color", StringComparison.OrdinalIgnoreCase))
                                stopColor = declaration.Substring(colon + 1).Trim();
                        }
                    }

                    var stopStyle = new Style();
                    if (ParsePaint(stopColor, stopStyle, context) is { } color)
                    {
                        float a = color.A;
                        if (ParseFloat(GetAttr(stop, "stop-opacity"), out float stopOpacity))
                            a *= Math.Clamp(stopOpacity, 0f, 1f);
                        return new ColorF(color.R, color.G, color.B, a);
                    }
                }
            }

            return ColorF.Black;
        }

        return ParseColor(trimmed);
    }

    private static ColorF? ParseColor(string value)
    {
        string text = value.Trim().ToLowerInvariant();
        if (text.Equals("transparent", StringComparison.Ordinal))
            return ColorF.Transparent;
        if (NamedColors.TryGetValue(text, out var named))
            return named;

        if (text.StartsWith('#'))
        {
            string hex = text.Substring(1);
            try
            {
                float Channel(int index) => Convert.ToByte(hex.Substring(index, 2), 16) / 255f;
                float Nibble(int index) => Convert.ToByte(new string(hex[index], 2), 16) / 255f;

                return hex.Length switch
                {
                    3 => new ColorF(Nibble(0), Nibble(1), Nibble(2), 1f),
                    4 => new ColorF(Nibble(0), Nibble(1), Nibble(2), Nibble(3)),
                    6 => new ColorF(Channel(0), Channel(2), Channel(4), 1f),
                    8 => new ColorF(Channel(0), Channel(2), Channel(4), Channel(6)),
                    _ => null,
                };
            }
            catch
            {
                return null;
            }
        }

        if (text.StartsWith("rgb(", StringComparison.Ordinal) || text.StartsWith("rgba(", StringComparison.Ordinal))
        {
            int open = text.IndexOf('(');
            int close = text.IndexOf(')', open);
            if (open < 0 || close < 0)
                return null;

            var tokens = SplitColorArgs(text.Substring(open + 1, close - open - 1));
            if (tokens.Count < 3)
                return null;

            float ChannelValue(string token, bool isAlpha)
            {
                token = token.Trim();
                if (token.EndsWith('%'))
                    return float.TryParse(token.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out float percent)
                        ? Math.Clamp(percent, 0f, 100f) / 100f
                        : 0f;

                if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out float number))
                    return 0f;

                return isAlpha ? Math.Clamp(number, 0f, 1f) : Math.Clamp(number / 255f, 0f, 1f);
            }

            float alpha = tokens.Count > 3 ? ChannelValue(tokens[3], isAlpha: true) : 1f;
            return new ColorF(ChannelValue(tokens[0], false), ChannelValue(tokens[1], false), ChannelValue(tokens[2], false), alpha);
        }

        if (text.StartsWith("hsl(", StringComparison.Ordinal) || text.StartsWith("hsla(", StringComparison.Ordinal))
        {
            int open = text.IndexOf('(');
            int close = text.IndexOf(')', open);
            if (open < 0 || close < 0)
                return null;

            var tokens = SplitColorArgs(text.Substring(open + 1, close - open - 1));
            if (tokens.Count < 3)
                return null;

            float hue = ParseFloatValue(tokens[0], out float h) ? h : 0f;
            float saturation = PercentValue(tokens[1]);
            float lightness = PercentValue(tokens[2]);
            float alpha = tokens.Count > 3 && ParseFloatValue(tokens[3], out float a) ? Math.Clamp(a, 0f, 1f) : 1f;
            return HslToColor(hue, saturation, lightness, alpha);
        }

        return null;
    }

    private static List<string> SplitColorArgs(string inside)
        => new List<string>(inside.Split(new[] { ',', '/', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static float PercentValue(string token)
    {
        token = token.Trim().TrimEnd('%');
        return float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? Math.Clamp(value / 100f, 0f, 1f)
            : 0f;
    }

    private static bool ParseFloatValue(string? value, out float result)
        => ParseFloat(value, out result);

    private static ColorF HslToColor(float hueDeg, float saturation, float lightness, float alpha)
    {
        float hue = ((hueDeg % 360f) + 360f) % 360f / 60f;
        float chroma = (1f - MathF.Abs(2f * lightness - 1f)) * saturation;
        float x = chroma * (1f - MathF.Abs(hue % 2f - 1f));
        float m = lightness - chroma * 0.5f;
        (float r, float g, float b) = hue switch
        {
            < 1f => (chroma, x, 0f),
            < 2f => (x, chroma, 0f),
            < 3f => (0f, chroma, x),
            < 4f => (0f, x, chroma),
            < 5f => (x, 0f, chroma),
            _ => (chroma, 0f, x),
        };
        return new ColorF(
            Math.Clamp(r + m, 0f, 1f),
            Math.Clamp(g + m, 0f, 1f),
            Math.Clamp(b + m, 0f, 1f),
            alpha);
    }

    private static bool ParseFloat(string? value, out float result)
    {
        result = 0f;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        return float.TryParse(value.Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
    }

    private static float? ParseLength(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string trimmed = value.Trim();
        if (trimmed.EndsWith('%'))
            return null;

        int end = 0;
        while (end < trimmed.Length && (char.IsDigit(trimmed[end]) || trimmed[end] is '.' or '-' or '+' or 'e' or 'E'))
            end++;
        if (end == 0)
            return null;

        return float.TryParse(trimmed.Substring(0, end), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
            ? parsed
            : null;
    }

    private static List<float> ParseNumbers(string value)
    {
        var numbers = new List<float>();
        int i = 0;
        while (i < value.Length)
        {
            char c = value[i];
            if (char.IsDigit(c) || c == '.' || c == '-' || c == '+')
            {
                int start = i;
                if (c == '-' || c == '+') i++;
                bool anyDigit = false;
                while (i < value.Length && char.IsDigit(value[i])) { i++; anyDigit = true; }
                if (i < value.Length && value[i] == '.')
                {
                    i++;
                    while (i < value.Length && char.IsDigit(value[i])) { i++; anyDigit = true; }
                }

                if (i < value.Length && (value[i] == 'e' || value[i] == 'E'))
                {
                    int expStart = i;
                    i++;
                    if (i < value.Length && (value[i] == '-' || value[i] == '+')) i++;
                    bool expDigit = false;
                    while (i < value.Length && char.IsDigit(value[i])) { i++; expDigit = true; }
                    if (!expDigit) i = expStart;
                }

                if (anyDigit && float.TryParse(value.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
                    numbers.Add(parsed);
                else if (i == start)
                    i++;
            }
            else
            {
                i++;
            }
        }

        return numbers;
    }

    private static readonly Dictionary<string, ColorF> NamedColors = new(StringComparer.Ordinal)
    {
        ["black"] = new(0, 0, 0, 1),
        ["silver"] = new(192f / 255, 192f / 255, 192f / 255, 1),
        ["gray"] = new(128f / 255, 128f / 255, 128f / 255, 1),
        ["grey"] = new(128f / 255, 128f / 255, 128f / 255, 1),
        ["white"] = new(1, 1, 1, 1),
        ["maroon"] = new(128f / 255, 0, 0, 1),
        ["red"] = new(1, 0, 0, 1),
        ["purple"] = new(128f / 255, 0, 128f / 255, 1),
        ["fuchsia"] = new(1, 0, 1, 1),
        ["green"] = new(0, 128f / 255, 0, 1),
        ["lime"] = new(0, 1, 0, 1),
        ["olive"] = new(128f / 255, 128f / 255, 0, 1),
        ["yellow"] = new(1, 1, 0, 1),
        ["navy"] = new(0, 0, 128f / 255, 1),
        ["blue"] = new(0, 0, 1, 1),
        ["teal"] = new(0, 128f / 255, 128f / 255, 1),
        ["aqua"] = new(0, 1, 1, 1),
        ["cyan"] = new(0, 1, 1, 1),
        ["magenta"] = new(1, 0, 1, 1),
        ["orange"] = new(1, 165f / 255, 0, 1),
        ["pink"] = new(1, 192f / 255, 203f / 255, 1),
        ["brown"] = new(165f / 255, 42f / 255, 42f / 255, 1),
        ["gold"] = new(1, 215f / 255, 0, 1),
        ["violet"] = new(238f / 255, 130f / 255, 238f / 255, 1),
        ["indigo"] = new(75f / 255, 0, 130f / 255, 1),
        ["coral"] = new(1, 127f / 255, 80f / 255, 1),
        ["salmon"] = new(250f / 255, 128f / 255, 114f / 255, 1),
    };

    // ------------------------------------------------------------------ transform

    private static Matrix3x2 ParseTransform(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Matrix3x2.Identity;

        // SVG transform lists compose as A*B*C (column-vector order): the
        // rightmost transform applies first. With row-vector System.Numerics
        // matrices that reads as accumulating `next * result`.
        var result = Matrix3x2.Identity;
        int i = 0;
        while (i < value.Length)
        {
            while (i < value.Length && !char.IsLetter(value[i])) i++;
            if (i >= value.Length) break;

            int nameStart = i;
            while (i < value.Length && char.IsLetter(value[i])) i++;
            string name = value.Substring(nameStart, i - nameStart).ToLowerInvariant();
            while (i < value.Length && char.IsWhiteSpace(value[i])) i++;
            if (i >= value.Length || value[i] != '(')
                break;

            int close = value.IndexOf(')', i);
            if (close < 0)
                break;

            var args = ParseNumbers(value.Substring(i + 1, close - i - 1));
            i = close + 1;

            Matrix3x2 next = name switch
            {
                "translate" => args.Count >= 1
                    ? Matrix3x2.CreateTranslation(args[0], args.Count > 1 ? args[1] : 0f)
                    : Matrix3x2.Identity,
                "scale" => args.Count >= 1
                    ? Matrix3x2.CreateScale(args[0], args.Count > 1 ? args[1] : args[0])
                    : Matrix3x2.Identity,
                "rotate" => args.Count >= 3
                    ? Matrix3x2.CreateTranslation(-args[1], -args[2]) *
                      Matrix3x2.CreateRotation(args[0] * MathF.PI / 180f) *
                      Matrix3x2.CreateTranslation(args[1], args[2])
                    : args.Count >= 1
                        ? Matrix3x2.CreateRotation(args[0] * MathF.PI / 180f)
                        : Matrix3x2.Identity,
                "skewx" => args.Count >= 1
                    ? new Matrix3x2(1f, MathF.Tan(args[0] * MathF.PI / 180f), 0f, 1f, 0f, 0f)
                    : Matrix3x2.Identity,
                "skewy" => args.Count >= 1
                    ? new Matrix3x2(1f, 0f, MathF.Tan(args[0] * MathF.PI / 180f), 1f, 0f, 0f)
                    : Matrix3x2.Identity,
                "matrix" => args.Count >= 6
                    ? new Matrix3x2(args[0], args[1], args[2], args[3], args[4], args[5])
                    : Matrix3x2.Identity,
                _ => Matrix3x2.Identity,
            };

            result = next * result;
        }

        return result;
    }
}
