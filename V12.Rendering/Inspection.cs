using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;

namespace V12.Rendering;

/// <summary>One PNG capture. <see cref="Blank"/> is true when the sampled
/// frame is uniform or fully transparent, which is useful for diagnosing the
/// "tiny screenshot" case without decoding it on the client.</summary>
public readonly record struct PngCapture(
    bool Success,
    byte[]? Png,
    int Width,
    int Height,
    bool Blank,
    string? Detail = null);

/// <summary>
/// Optional renderer-side capture surface. The engine knows a frame was
/// submitted but only the backend owns the GPU target, so screenshot tools ask
/// the backend instead of guessing at a handle.
/// </summary>
public interface IRenderCapture
{
    /// <summary>Capture the current presented frame as RGBA8 pixels.</summary>
    ValueTask<ReadbackResult> CaptureFrameAsync(CancellationToken cancellationToken = default);

    /// <summary>Capture the current presented frame as PNG bytes, with dimensions
    /// and a blank-frame warning. Backends that cannot encode PNG return a
    /// failed <see cref="PngCapture"/>.</summary>
    ValueTask<PngCapture> CapturePngAsync(CancellationToken cancellationToken = default)
        => new(new PngCapture(false, null, 0, 0, false, "PNG capture is not supported."));
}

/// <summary>
/// Optional renderer inspection surface. It reports what the backend actually
/// applied for an element, beside the V12 snapshot of what it was asked to
/// apply. A renderer that cannot map element ids returns null.
/// </summary>
public interface IRendererInspection
{
    /// <summary>Inspect on the renderer's main thread and complete on the caller's.
    /// Renderer APIs are not thread-safe, so this is asynchronous even though the
    /// lookup itself is cheap.</summary>
    ValueTask<RendererElementState?> InspectElementAsync(
        long elementId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// One element as the renderer sees it. Values are strings so every backend can
/// fill what it has without exposing backend-specific types over JSON.
/// </summary>
public sealed record RendererElementState(
    long ElementId,
    string Backend,
    string? NodeName = null,
    string? NodePath = null,
    bool? Visible = null,
    Matrix4x4? Transform = null,
    string? Mesh = null,
    string? Material = null,
    string? Shader = null,
    IReadOnlyDictionary<string, string>? MaterialValues = null);
