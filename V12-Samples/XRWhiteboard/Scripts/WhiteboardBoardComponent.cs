using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Rendering;
using V12.Core.UI;
using V12.WorldML;

namespace XRWhiteboard;

/// <summary>
/// The drawing surface. A <see cref="RenderTextureComponent"/> on the same
/// element supplies the pixels and the material samples them. Strokes live as
/// child elements under <see cref="StrokesRootName"/>; each stroke carries a
/// <see cref="WhiteboardStrokeComponent"/> with normalised points, so the board
/// saves and loads as ordinary WorldML.
/// <para>
/// Pixels are rasterised on the game thread into the CPU pixel store. The
/// render texture uploads only its dirty region. An in-progress stroke is drawn
/// directly; on release the controller commits it as one saved element.
/// </para>
/// </summary>
[ComponentEntry("GAMEPLAY", "Whiteboard Board", SingleInstance = true, SortOrder = 20, Icon = "presentation")]
public sealed class WhiteboardBoardComponent : ComponentBase
{
    private readonly struct DrawnState
    {
        public readonly int Points;
        public readonly int Version;

        public DrawnState(int points, int version)
        {
            Points = points;
            Version = version;
        }
    }

    private RenderTexture? _texture;
    private RenderTextureComponent? _textureComponent;
    private IWorldElement? _strokesRoot;
    private readonly Dictionary<WhiteboardStrokeComponent, DrawnState> _drawn = new();
    private readonly List<WhiteboardStrokeComponent> _seen = new();
    private bool _redrawAll = true;
    private bool _backgroundPainted;
    private bool _missingTextureLogged;
    private bool _missingRootLogged;
    private int _strokeCount;
    private int _nextStrokeId;

    public string TextureName { get; set; } = "whiteboard";
    public string StrokesRootName { get; set; } = "Strokes";

    /// <summary>Board width in world units, used to map a world hit to UV.</summary>
    public float WorldWidth { get; set; } = 3.6f;
    public float WorldHeight { get; set; } = 2f;

    public float BackgroundR { get; set; } = 0.96f;
    public float BackgroundG { get; set; } = 0.97f;
    public float BackgroundB { get; set; } = 0.98f;

    public float BrushR { get; set; } = 0.08f;
    public float BrushG { get; set; } = 0.09f;
    public float BrushB { get; set; } = 0.11f;

    /// <summary>Brush radius as a fraction of the board's short side.</summary>
    public float BrushWidth { get; set; } = 0.009f;

    /// <summary>Relative to the host user directory unless absolute.</summary>
    public string SavePath { get; set; } = "whiteboard.worldml";

    public override string Name => "Whiteboard Board";
    public override string Description => "Rasterises saved strokes into a render texture";

    public RenderTexture? Texture => _texture;

    public override void OnAttach(IWorldElement element)
    {
        base.OnAttach(element);
        ResolveTexture();
        _redrawAll = true;
    }

    public override void OnDetach(IWorldElement element)
    {
        if (_texture is not null)
            _backgroundPainted = false;
        _texture = null;
        _textureComponent = null;
        _strokesRoot = null;
        _drawn.Clear();
        _seen.Clear();
        base.OnDetach(element);
    }

    public override void Update(float deltaTime)
    {
        Resolve();
        if (_texture is null)
            return;

        if (!_backgroundPainted)
        {
            PaintBackground();
            _redrawAll = true;
        }

        if (_redrawAll)
        {
            RedrawAll();
            return;
        }

        CollectStrokes(_seen);
        if (_seen.Count != _strokeCount)
        {
            RedrawAll();
            return;
        }

        if (_drawn.Count != _seen.Count)
        {
            RedrawAll();
            return;
        }

        for (int i = 0; i < _seen.Count; i++)
        {
            WhiteboardStrokeComponent stroke = _seen[i];
            DrawnState state = _drawn.TryGetValue(stroke, out var found) ? found : default;

            // A replaced point list (load, undo) must redraw from scratch;
            // appended points only add new segments.
            if (stroke.PointCount < state.Points ||
                (stroke.PointCount == state.Points && stroke.Version != state.Version))
            {
                RedrawAll();
                return;
            }

            if (stroke.PointCount > state.Points)
            {
                DrawNewPoints(stroke, state.Points);
                _drawn[stroke] = new DrawnState(stroke.PointCount, stroke.Version);
            }
        }
    }

    /// <summary>
    /// Draw one segment for the in-progress stroke. The controller calls this
    /// while the pointer is down; the pixels are already final when the stroke
    /// is later committed as an element.
    /// </summary>
    public void DrawSegment(
        Vector2 from, float fromPressure,
        Vector2 to, float toPressure,
        bool eraser)
    {
        if (_texture is null)
            return;

        DrawLine(from, fromPressure, to, toPressure, eraser);
    }

    public void DrawDot(Vector2 point, float pressure, bool eraser)
        => DrawSegment(point, pressure, point, pressure, eraser);

    /// <summary>
    /// Persist the in-progress stroke as a child element under the strokes root.
    /// The element is added after the current world update releases its read
    /// lock, because hierarchy mutation is not allowed inside component Update.
    /// </summary>
    public void CommitStroke(
        IReadOnlyList<WhiteboardPoint> points,
        bool eraser,
        float r, float g, float b, float width)
    {
        if (points.Count == 0)
            return;

        var root = _strokesRoot;
        var world = GameRoot.Instance?.FindOwningWorld(Owner);
        if (root is null || world is null)
            return;

        var copy = new List<WhiteboardPoint>(points.Count);
        for (int i = 0; i < points.Count; i++)
            copy.Add(points[i]);

        int sequence = ++_nextStrokeId;
        world.EnqueueAfterUpdate(() =>
        {
            var element = new Element($"Stroke_{sequence}")
            {
                Uid = Guid.NewGuid(),
            };
            var strokeComponent = new WhiteboardStrokeComponent
            {
                Uid = Guid.NewGuid(),
                R = r,
                G = g,
                B = b,
                Width = width,
                Eraser = eraser,
            };
            strokeComponent.SetPoints(copy);
            element.AddComponent(strokeComponent);
            root.AddChild(element);

            // The pixels were drawn live. Mark the committed stroke as already
            // rendered so the next board update does not blend it twice.
            _drawn[strokeComponent] = new DrawnState(strokeComponent.PointCount, strokeComponent.Version);
            _strokeCount = CountStrokes(root);
        });
    }

    public void ClearBoard()
    {
        var root = _strokesRoot;
        var existing = root?.Children.ToArray() ?? Array.Empty<IWorldElement>();

        PaintBackground();
        _drawn.Clear();
        _strokeCount = 0;
        _redrawAll = false;

        var world = GameRoot.Instance?.FindOwningWorld(Owner);
        if (root is null || world is null)
            return;

        world.EnqueueAfterUpdate(() =>
        {
            foreach (var child in existing)
            {
                if (child.GetComponent<WhiteboardStrokeComponent>() is not null)
                    root.RemoveChild(child);
            }

            _strokeCount = CountStrokes(root);
        });
    }

    /// <summary>Save the stroke elements under the board as WorldML.</summary>
    public bool SaveWorldML(string? path = null)
    {
        var root = _strokesRoot;
        if (root is null)
        {
            GameRoot.Log.Warning("[Whiteboard] No strokes root to save.");
            return false;
        }

        string resolved = ResolvePath(string.IsNullOrWhiteSpace(path) ? SavePath : path);
        try
        {
            string xml = WorldMLSerializer.Serialize(root.Children, "Whiteboard");
            string? directory = Path.GetDirectoryName(resolved);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            string temporary = resolved + ".tmp";
            File.WriteAllText(temporary, xml);
            File.Move(temporary, resolved, overwrite: true);

            GameRoot.Log.Information(
                "[Whiteboard] Saved {Count} stroke(s) to {Path}.",
                CountStrokes(root), resolved);
            return true;
        }
        catch (Exception ex)
        {
            GameRoot.Log.Error(ex, "[Whiteboard] Could not save {Path}.", resolved);
            return false;
        }
    }

    /// <summary>Load strokes from WorldML and redraw the board.</summary>
    public bool LoadWorldML(string? path = null)
    {
        var root = _strokesRoot;
        var world = GameRoot.Instance?.FindOwningWorld(Owner);
        if (root is null || world is null)
        {
            GameRoot.Log.Warning("[Whiteboard] No strokes root to load into.");
            return false;
        }

        string resolved = ResolvePath(string.IsNullOrWhiteSpace(path) ? SavePath : path);
        if (!File.Exists(resolved))
        {
            GameRoot.Log.Warning("[Whiteboard] No saved board at {Path}.", resolved);
            return false;
        }

        IWorldElement parsed;
        try
        {
            parsed = new WorldMLParser().ParseFile(resolved);
        }
        catch (Exception ex)
        {
            GameRoot.Log.Error(ex, "[Whiteboard] Could not parse {Path}.", resolved);
            return false;
        }

        var replacement = parsed.Children.ToArray();
        var old = root.Children.ToArray();

        PaintBackground();
        _drawn.Clear();
        _strokeCount = 0;
        _redrawAll = true;

        world.EnqueueAfterUpdate(() =>
        {
            foreach (var child in old)
                root.RemoveChild(child);

            foreach (var stroke in replacement)
                root.AddChild(stroke);
        });

        GameRoot.Log.Information(
            "[Whiteboard] Loading {Count} stroke(s) from {Path}.",
            replacement.Length, resolved);
        return true;
    }

    /// <summary>Map a world-space ray to board-local UV (0..1, V up).</summary>
    public bool TryMapRay(Vector3 origin, Vector3 direction, out Vector2 uv)
    {
        uv = default;
        var owner = Owner;
        if (owner is null)
            return false;

        if (!Matrix4x4.Invert(owner.WorldTransform, out var inverse))
            return false;

        Vector3 localOrigin = Vector3.Transform(origin, inverse);
        Vector3 localDirection = Vector3.TransformNormal(direction, inverse);

        if (MathF.Abs(localDirection.Z) < 1e-7f)
            return false;

        float distance = -localOrigin.Z / localDirection.Z;
        if (distance < 0f)
            return false;

        Vector3 local = localOrigin + localDirection * distance;
        float halfWidth = MathF.Max(0.001f, WorldWidth) * 0.5f;
        float halfHeight = MathF.Max(0.001f, WorldHeight) * 0.5f;

        if (MathF.Abs(local.X) > halfWidth || MathF.Abs(local.Y) > halfHeight)
            return false;

        uv = new Vector2(
            local.X / (halfWidth * 2f) + 0.5f,
            local.Y / (halfHeight * 2f) + 0.5f);
        return true;
    }

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Whiteboard Board");
        inspector.String("Texture", () => TextureName, v => TextureName = v ?? "");
        inspector.String("Strokes Root", () => StrokesRootName, v => StrokesRootName = v ?? "");
        inspector.Float("World Width", () => WorldWidth, v => WorldWidth = MathF.Max(0.1f, v));
        inspector.Float("World Height", () => WorldHeight, v => WorldHeight = MathF.Max(0.1f, v));
        inspector.Float("Brush Width", () => BrushWidth, v => BrushWidth = Math.Clamp(v, 0.001f, 0.25f));
        inspector.String("Save Path", () => SavePath, v => SavePath = v ?? "");
        inspector.ReadOnly("Texture", _texture is null ? "(none)" : $"{_texture.Width}x{_texture.Height}");
        inspector.ReadOnly("Strokes", _strokeCount.ToString(CultureInfo.InvariantCulture));
    }

    private void Resolve()
    {
        ResolveTexture();
        ResolveStrokesRoot();
    }

    private void ResolveTexture()
    {
        var owner = Owner;
        if (owner is null)
            return;

        _textureComponent ??= owner.GetComponent<RenderTextureComponent>();
        if (_textureComponent is null)
        {
            if (!_missingTextureLogged)
            {
                _missingTextureLogged = true;
                GameRoot.Log.Error(
                    "[Whiteboard] Board '{Name}' needs a RenderTextureComponent on the same element.",
                    owner.Name);
            }
            return;
        }

        if (string.IsNullOrWhiteSpace(_textureComponent.TextureName))
            _textureComponent.TextureName = TextureName;

        _texture ??= _textureComponent.Texture;
    }

    private void ResolveStrokesRoot()
    {
        var owner = Owner;
        if (owner is null)
            return;

        _strokesRoot ??= owner.FindChildByNameRecursive(StrokesRootName);
        if (_strokesRoot is null && !_missingRootLogged)
        {
            _missingRootLogged = true;
            GameRoot.Log.Error(
                "[Whiteboard] Board '{Name}' has no '{Root}' child to hold strokes.",
                owner.Name, StrokesRootName);
        }
    }

    private void PaintBackground()
    {
        if (_texture is null)
            return;

        _texture.Clear(
            ToByte(BackgroundR),
            ToByte(BackgroundG),
            ToByte(BackgroundB),
            255);
        _texture.MarkDirty();
        _backgroundPainted = true;
    }

    private void RedrawAll()
    {
        if (_texture is null)
            return;

        PaintBackground();
        _drawn.Clear();
        CollectStrokes(_seen);

        for (int i = 0; i < _seen.Count; i++)
        {
            WhiteboardStrokeComponent stroke = _seen[i];
            DrawWholeStroke(stroke);
            _drawn[stroke] = new DrawnState(stroke.PointCount, stroke.Version);
        }

        _strokeCount = _seen.Count;
        _redrawAll = false;
    }

    private void DrawWholeStroke(WhiteboardStrokeComponent stroke)
    {
        IReadOnlyList<WhiteboardPoint> points = stroke.PointList;
        if (points.Count == 0)
            return;

        if (points.Count == 1)
        {
            DrawDot(stroke, points[0]);
            return;
        }

        for (int i = 1; i < points.Count; i++)
            DrawPoint(stroke, points[i - 1], points[i]);
    }

    private void DrawNewPoints(WhiteboardStrokeComponent stroke, int alreadyDrawn)
    {
        IReadOnlyList<WhiteboardPoint> points = stroke.PointList;
        if (points.Count == 0)
            return;

        if (alreadyDrawn <= 0)
        {
            DrawDot(stroke, points[0]);
            alreadyDrawn = 1;
        }

        for (int i = alreadyDrawn; i < points.Count; i++)
            DrawPoint(stroke, points[i - 1], points[i]);
    }

    private void DrawDot(WhiteboardStrokeComponent stroke, WhiteboardPoint point)
        => DrawLine(
            point.Position, point.Pressure,
            point.Position, point.Pressure,
            stroke.Eraser, stroke.Width, stroke.R, stroke.G, stroke.B);

    private void DrawPoint(WhiteboardStrokeComponent stroke, WhiteboardPoint from, WhiteboardPoint to)
        => DrawLine(
            from.Position, from.Pressure,
            to.Position, to.Pressure,
            stroke.Eraser, stroke.Width, stroke.R, stroke.G, stroke.B);

    private void DrawLine(
        Vector2 from, float fromPressure,
        Vector2 to, float toPressure,
        bool eraser)
        => DrawLine(from, fromPressure, to, toPressure, eraser, BrushWidth, BrushR, BrushG, BrushB);

    private void DrawLine(
        Vector2 from, float fromPressure,
        Vector2 to, float toPressure,
        bool eraser, float width, float r, float g, float b)
    {
        var texture = _texture;
        if (texture is null)
            return;

        int pixelWidth = texture.Width;
        int pixelHeight = texture.Height;

        float ax = Math.Clamp(from.X, 0f, 1f) * (pixelWidth - 1);
        float ay = (1f - Math.Clamp(from.Y, 0f, 1f)) * (pixelHeight - 1);
        float bx = Math.Clamp(to.X, 0f, 1f) * (pixelWidth - 1);
        float by = (1f - Math.Clamp(to.Y, 0f, 1f)) * (pixelHeight - 1);

        float baseRadius = MathF.Max(0.75f, width * MathF.Min(pixelWidth, pixelHeight));
        float maxRadius = baseRadius * (0.25f + 0.75f);
        float pad = maxRadius + 1.5f;

        int minX = Math.Max(0, (int)MathF.Floor(MathF.Min(ax, bx) - pad));
        int maxX = Math.Min(pixelWidth - 1, (int)MathF.Ceiling(MathF.Max(ax, bx) + pad));
        int minY = Math.Max(0, (int)MathF.Floor(MathF.Min(ay, by) - pad));
        int maxY = Math.Min(pixelHeight - 1, (int)MathF.Ceiling(MathF.Max(ay, by) + pad));

        if (maxX < minX || maxY < minY)
            return;

        float dx = bx - ax;
        float dy = by - ay;
        float lengthSquared = dx * dx + dy * dy;

        byte bgR = ToByte(BackgroundR);
        byte bgG = ToByte(BackgroundG);
        byte bgB = ToByte(BackgroundB);
        byte srcR = ToByte(r);
        byte srcG = ToByte(g);
        byte srcB = ToByte(b);

        byte[] pixels = texture.Pixels;
        int pitch = texture.RowPitch;

        for (int y = minY; y <= maxY; y++)
        {
            float py = y + 0.5f;
            for (int x = minX; x <= maxX; x++)
            {
                float px = x + 0.5f;
                float t = lengthSquared <= 1e-6f
                    ? 0f
                    : Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lengthSquared, 0f, 1f);

                float qx = ax + dx * t;
                float qy = ay + dy * t;
                float distance = MathF.Sqrt((px - qx) * (px - qx) + (py - qy) * (py - qy));

                float pressure = Math.Clamp(fromPressure + (toPressure - fromPressure) * t, 0f, 1f);
                float radius = baseRadius * (0.25f + 0.75f * pressure);
                if (radius < 0.6f)
                    radius = 0.6f;

                float coverage = Math.Clamp(radius + 0.5f - distance, 0f, 1f);
                if (coverage <= 0f)
                    continue;

                float alpha = eraser
                    ? coverage
                    : coverage * (0.2f + 0.8f * pressure) * 0.95f;

                byte targetR = eraser ? bgR : srcR;
                byte targetG = eraser ? bgG : srcG;
                byte targetB = eraser ? bgB : srcB;

                int index = y * pitch + x * 4;
                pixels[index] = Blend(pixels[index], targetR, alpha);
                pixels[index + 1] = Blend(pixels[index + 1], targetG, alpha);
                pixels[index + 2] = Blend(pixels[index + 2], targetB, alpha);
                pixels[index + 3] = 255;
            }
        }

        texture.MarkDirty(new TextureRegion(minX, minY, maxX - minX + 1, maxY - minY + 1));
    }

    private static byte Blend(byte destination, byte source, float alpha)
        => (byte)Math.Clamp(
            MathF.Round(destination + (source - destination) * Math.Clamp(alpha, 0f, 1f)),
            0f, 255f);

    private static byte ToByte(float value)
        => (byte)Math.Clamp(MathF.Round(value * 255f), 0f, 255f);

    private static void CollectStrokes(IWorldElement root, List<WhiteboardStrokeComponent> output)
    {
        output.Clear();
        foreach (var child in root.Children)
            if (child.GetComponent<WhiteboardStrokeComponent>() is { } stroke)
                output.Add(stroke);
    }

    private void CollectStrokes(List<WhiteboardStrokeComponent> output)
    {
        if (_strokesRoot is null)
        {
            output.Clear();
            return;
        }

        CollectStrokes(_strokesRoot, output);
    }

    private static int CountStrokes(IWorldElement root)
    {
        int count = 0;
        foreach (var child in root.Children)
            if (child.GetComponent<WhiteboardStrokeComponent>() is not null)
                count++;
        return count;
    }

    private static string ResolvePath(string path)
    {
        if (Path.IsPathRooted(path))
            return path;

        var root = GameRoot.Instance;
        string? user = root?.Registry.Get<string>("UserDirectory");
        string baseDirectory = string.IsNullOrWhiteSpace(user)
            ? AppContext.BaseDirectory
            : user;
        return Path.Combine(baseDirectory, "Whiteboard", path);
    }
}
