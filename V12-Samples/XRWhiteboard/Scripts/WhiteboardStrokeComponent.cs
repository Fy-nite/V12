using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using MongoDB.Bson.Serialization.Attributes;
using V12.Components;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace XRWhiteboard;

/// <summary>One sampled point of a whiteboard stroke.</summary>
public readonly struct WhiteboardPoint
{
    public readonly float U;
    public readonly float V;
    public readonly float Pressure;

    public WhiteboardPoint(float u, float v, float pressure)
    {
        U = Math.Clamp(u, 0f, 1f);
        V = Math.Clamp(v, 0f, 1f);
        Pressure = Math.Clamp(pressure, 0f, 1f);
    }

    public Vector2 Position => new(U, V);
}

/// <summary>
/// One saved stroke. Points are stored as a compact string so the stroke is
/// plain WorldML data: <c>u,v,pressure;u,v,pressure</c> with UV normalised to
/// the board. The board component rasterises the points into its render
/// texture; this component carries no pixels, so saving the board is the same
/// as saving its elements.
/// </summary>
[ComponentEntry("GAMEPLAY", "Whiteboard Stroke", SingleInstance = true, SortOrder = 21, Icon = "pencil")]
public sealed class WhiteboardStrokeComponent : ComponentBase
{
    private readonly List<WhiteboardPoint> _points = new();
    private string _pointsText = string.Empty;
    private bool _textDirty;
    private float _width = 0.012f;

    /// <summary>Points encoded as <c>u,v,pressure;...</c>.</summary>
    public string Points
    {
        get
        {
            if (_textDirty)
            {
                _pointsText = FormatPoints(_points);
                _textDirty = false;
            }

            return _pointsText;
        }
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_pointsText, next, StringComparison.Ordinal))
                return;

            _pointsText = next;
            _points.Clear();
            ParsePoints(next, _points);
            _textDirty = false;
            Version++;
        }
    }

    public float R { get; set; } = 0.08f;
    public float G { get; set; } = 0.09f;
    public float B { get; set; } = 0.11f;
    public float Width
    {
        get => _width;
        set => _width = Math.Clamp(value, 0.001f, 0.25f);
    }

    public bool Eraser { get; set; }

    public override string Name => "Whiteboard Stroke";
    public override string Description => "One saved whiteboard stroke";

    /// <summary>Local change counter; not serialized.</summary>
    [BsonIgnore]
    public int Version { get; private set; }

    [BsonIgnore]
    public int PointCount => _points.Count;

    [BsonIgnore]
    public IReadOnlyList<WhiteboardPoint> PointList => _points;

    public override void OnAttach(IWorldElement element)
    {
        base.OnAttach(element);
        _points.Clear();
        ParsePoints(_pointsText, _points);
    }

    public void Append(Vector2 position, float pressure)
    {
        _points.Add(new WhiteboardPoint(position.X, position.Y, pressure));
        _textDirty = true;
        Version++;
    }

    public void SetPoints(IReadOnlyList<WhiteboardPoint> points)
    {
        _points.Clear();
        for (int i = 0; i < points.Count; i++)
            _points.Add(points[i]);

        _pointsText = FormatPoints(_points);
        _textDirty = false;
        Version++;
    }

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Whiteboard Stroke");
        inspector.ReadOnly("Points", PointCount.ToString(CultureInfo.InvariantCulture));
        inspector.Float("Width", () => Width, v => Width = v);
        inspector.Bool("Eraser", () => Eraser, v => Eraser = v);
    }

    private static string FormatPoints(List<WhiteboardPoint> points)
    {
        if (points.Count == 0)
            return string.Empty;

        var builder = new StringBuilder(points.Count * 18);
        for (int i = 0; i < points.Count; i++)
        {
            WhiteboardPoint point = points[i];
            if (i > 0) builder.Append(';');
            builder.Append(point.U.ToString("0.#####", CultureInfo.InvariantCulture)).Append(',');
            builder.Append(point.V.ToString("0.#####", CultureInfo.InvariantCulture)).Append(',');
            builder.Append(point.Pressure.ToString("0.###", CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    private static void ParsePoints(string text, List<WhiteboardPoint> output)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        foreach (string token in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = token.Split(',');
            if (parts.Length < 2)
                continue;

            if (!float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float u) ||
                !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
                continue;

            float pressure = 1f;
            if (parts.Length > 2)
                float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out pressure);

            output.Add(new WhiteboardPoint(u, v, pressure));
        }
    }
}
