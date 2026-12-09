using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog.Events;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Diagnostics;
using V12.Core.Input;
using V12.Core.Introspection;
using V12.Core.Rendering;
using V12.Rendering;

namespace V12.MCP.Probe
{
    /// <summary>
    /// Probe-side inspector API used by the mobile app and the MCP tools:
    /// screenshots, picking, renderer state, performance, logs/timeline,
    /// watches, snapshot diffs, wait/step, tweak sessions and bug bundles.
    /// </summary>
    internal sealed class InspectorService : IDisposable
    {
        private readonly GameRoot _root;
        private readonly ProbeOptions _options;
        private readonly WatchService _watches;
        private readonly SnapshotStore _snapshots;
        private readonly SessionService _sessions;
        private readonly InputTimeline _inputs;
        private readonly BugReportStore _reports;
        private readonly PerformanceHistory _performanceHistory;
        private readonly CancellationTokenSource _cts = new();
        private bool _disposed;

        public InspectorService(GameRoot root, ProbeOptions options)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _options = options ?? throw new ArgumentNullException(nameof(options));

            InputService? input = null;
            try { input = root.Registry.Get<InputService>(); }
            catch { }

            _inputs = new InputTimeline(root, input);
            _watches = new WatchService(root);
            _snapshots = new SnapshotStore(root);
            _sessions = new SessionService(root);
            _reports = new BugReportStore(root, options.Token, _inputs, CaptureService, PerformanceService);
            _performanceHistory = new PerformanceHistory(() => CapturePerformanceReport().Sample);
        }

        public async Task<(int Status, object? Body)?> RouteAsync(
            string method,
            string path,
            IReadOnlyDictionary<string, string> query,
            byte[] body)
        {
            if (!path.StartsWith("/v1/inspector", StringComparison.OrdinalIgnoreCase))
                return null;

            try
            {
                if (method == "GET" && path.Equals("/v1/inspector/screenshot", StringComparison.OrdinalIgnoreCase))
                    return await ScreenshotAsync(query).ConfigureAwait(false);

                if (method == "POST" && path.Equals("/v1/inspector/pick", StringComparison.OrdinalIgnoreCase))
                    return await PickAsync(body).ConfigureAwait(false);

                if (method == "GET" && path.StartsWith("/v1/inspector/renderstate/", StringComparison.OrdinalIgnoreCase))
                    return await RenderStateAsync(path["/v1/inspector/renderstate/".Length..]).ConfigureAwait(false);

                if (method == "GET" && path.Equals("/v1/inspector/performance", StringComparison.OrdinalIgnoreCase))
                    return Performance(query);

                if (method == "GET" && path.Equals("/v1/inspector/logs", StringComparison.OrdinalIgnoreCase))
                    return Logs(query);

                if (method == "GET" && path.Equals("/v1/inspector/timeline", StringComparison.OrdinalIgnoreCase))
                    return Timeline(query);

                if (method == "POST" && path.Equals("/v1/inspector/watches", StringComparison.OrdinalIgnoreCase))
                    return AddWatch(body);

                if (method == "GET" && path.Equals("/v1/inspector/watches", StringComparison.OrdinalIgnoreCase))
                    return ListWatches();

                if (method == "POST"
                    && path.StartsWith("/v1/inspector/watches/", StringComparison.OrdinalIgnoreCase)
                    && path.EndsWith("/remove", StringComparison.OrdinalIgnoreCase))
                {
                    return RemoveWatch(Decode(path["/v1/inspector/watches/".Length..^"/remove".Length]));
                }

                if (method == "GET" && path.StartsWith("/v1/inspector/watches/", StringComparison.OrdinalIgnoreCase))
                    return ReadWatch(Decode(path["/v1/inspector/watches/".Length..]), query);

                if (method == "DELETE" && path.StartsWith("/v1/inspector/watches/", StringComparison.OrdinalIgnoreCase))
                    return RemoveWatch(Decode(path["/v1/inspector/watches/".Length..]));

                if (method == "POST" && path.Equals("/v1/inspector/snapshots", StringComparison.OrdinalIgnoreCase))
                    return await CaptureSnapshotAsync(body).ConfigureAwait(false);

                if (method == "GET" && path.Equals("/v1/inspector/snapshots", StringComparison.OrdinalIgnoreCase))
                    return ListSnapshots();

                if (method == "POST"
                    && path.StartsWith("/v1/inspector/snapshots/", StringComparison.OrdinalIgnoreCase)
                    && path.EndsWith("/remove", StringComparison.OrdinalIgnoreCase))
                {
                    return RemoveSnapshot(Decode(path["/v1/inspector/snapshots/".Length..^"/remove".Length]));
                }

                if (method == "GET" && path.StartsWith("/v1/inspector/snapshots/", StringComparison.OrdinalIgnoreCase))
                    return ReadSnapshot(Decode(path["/v1/inspector/snapshots/".Length..]));

                if (method == "DELETE" && path.StartsWith("/v1/inspector/snapshots/", StringComparison.OrdinalIgnoreCase))
                    return RemoveSnapshot(Decode(path["/v1/inspector/snapshots/".Length..]));

                if (method == "GET" && path.Equals("/v1/inspector/diff", StringComparison.OrdinalIgnoreCase))
                    return Diff(query);

                if (method == "POST" && path.Equals("/v1/inspector/wait", StringComparison.OrdinalIgnoreCase))
                    return await WaitAsync(body).ConfigureAwait(false);

                if (method == "POST" && path.Equals("/v1/inspector/step", StringComparison.OrdinalIgnoreCase))
                    return await StepAsync(body).ConfigureAwait(false);

                if (method == "POST" && path.Equals("/v1/inspector/undo", StringComparison.OrdinalIgnoreCase))
                    return await UndoAsync(body).ConfigureAwait(false);

                if (method == "POST" && path.Equals("/v1/inspector/revert", StringComparison.OrdinalIgnoreCase))
                    return await RevertAsync(body).ConfigureAwait(false);

                if (method == "GET" && path.Equals("/v1/inspector/export", StringComparison.OrdinalIgnoreCase))
                    return Export(query);

                if (method == "POST" && path.Equals("/v1/inspector/bugreport", StringComparison.OrdinalIgnoreCase))
                    return await CreateBugReportAsync(body).ConfigureAwait(false);

                if (method == "GET" && path.Equals("/v1/inspector/bugreport", StringComparison.OrdinalIgnoreCase))
                    return (200, new { reports = _reports.List() });

                if (method == "GET" && path.StartsWith("/v1/inspector/bugreport/", StringComparison.OrdinalIgnoreCase))
                {
                    string rest = path["/v1/inspector/bugreport/".Length..];
                    if (rest.EndsWith("/download", StringComparison.OrdinalIgnoreCase))
                    {
                        string id = Decode(rest[..^"/download".Length]);
                        var bundle = _reports.Download(id);
                        return bundle is null
                            ? (404, new { error = $"bug report '{id}' was not found or has expired" })
                            : (200, bundle.Value);
                    }

                    string reportId = Decode(rest);
                    var preview = _reports.GetPreview(reportId);
                    return preview is null
                        ? (404, new { error = $"bug report '{reportId}' was not found or has expired" })
                        : (200, preview);
                }

                return (404, new { error = $"unknown route {method} {path}" });
            }
            catch (JsonException ex)
            {
                return (400, new { error = "invalid JSON: " + ex.Message });
            }
            catch (TimeoutException ex)
            {
                return (504, new { error = ex.Message });
            }
            catch (OperationCanceledException)
            {
                return (504, new { error = "the inspector request was cancelled" });
            }
            catch (Exception ex)
            {
                GameRoot.Log.Warning(ex, "MCP inspector route {Method} {Path} failed", method, path);
                return (500, new { error = ex.GetBaseException().Message });
            }
        }

        // ── Screenshot / picking / renderer state ───────────────────────────

        private async Task<(int Status, object? Body)> ScreenshotAsync(IReadOnlyDictionary<string, string> query)
        {
            var capture = CaptureService();
            if (capture is null)
            {
                return (501, new
                {
                    error = "the active renderer does not expose frame capture",
                });
            }

            string format = QueryString(query, "format", "png");
            int timeoutMs = QueryInt(query, "timeoutMs", 5000);
            var timeout = TimeSpan.FromMilliseconds(Math.Clamp(timeoutMs, 500, 20000));

            using var cts = new CancellationTokenSource(timeout);
            try
            {
                if (!format.Equals("raw", StringComparison.OrdinalIgnoreCase)
                    && !format.Equals("rgba", StringComparison.OrdinalIgnoreCase))
                {
                    var png = await capture.CapturePngAsync(cts.Token)
                        .AsTask()
                        .WaitAsync(timeout)
                        .ConfigureAwait(false);

                    if (png.Success && png.Png is not null)
                    {
                        return (200, new
                        {
                            success = true,
                            format = "png",
                            width = png.Width,
                            height = png.Height,
                            blank = png.Blank,
                            warning = png.Blank
                                ? "the captured frame is uniform or fully transparent; check the present target and renderer"
                                : null,
                            bytes = png.Png.Length,
                            data = Convert.ToBase64String(png.Png),
                        });
                    }
                }

                var raw = await capture.CaptureFrameAsync(cts.Token)
                    .AsTask()
                    .WaitAsync(timeout)
                    .ConfigureAwait(false);

                if (!raw.Success)
                    return (501, new { error = raw.Detail ?? "frame capture failed" });

                return (200, new
                {
                    success = true,
                    format = "rgba8",
                    width = raw.Width,
                    height = raw.Height,
                    bytes = raw.Pixels.Length,
                    data = Convert.ToBase64String(raw.Pixels.Span),
                });
            }
            catch (OperationCanceledException)
            {
                return (504, new { error = "the renderer did not produce a frame in time" });
            }
            catch (TimeoutException)
            {
                return (504, new { error = "the renderer did not produce a frame in time" });
            }
        }

        private async Task<(int Status, object? Body)> PickAsync(byte[] body)
        {
            using var document = ParseBody(body);
            var request = document.RootElement;

            var registry = ViewportRegistry();
            if (registry is null)
                return (409, new { error = "the renderer has not published a viewport registry" });

            var viewports = registry.Viewports;
            if (viewports.Count == 0)
                return (409, new { error = "no viewports are available" });

            long? requestedId = InspectorJson.Long(request, "viewportId");
            var viewport = viewports[0];

            if (requestedId is { } id)
            {
                viewport = viewports.FirstOrDefault(v => v.Id == id);
                if (viewport.Id != id)
                    return (404, new { error = $"viewport {id} was not found" });
            }
            else
            {
                var withCamera = viewports.FirstOrDefault(v => v.HasCamera);
                if (withCamera.HasCamera)
                    viewport = withCamera;
            }

            if (!viewport.HasCamera)
                return (409, new { error = $"viewport {viewport.Id} has no camera" });

            double x = InspectorJson.Double(request, "x") ?? 0;
            double y = InspectorJson.Double(request, "y") ?? 0;
            double? sourceWidth = InspectorJson.Double(request, "screenWidth");
            double? sourceHeight = InspectorJson.Double(request, "screenHeight");

            if (sourceWidth is > 0 && sourceHeight is > 0)
            {
                x *= viewport.Width / sourceWidth.Value;
                y *= viewport.Height / sourceHeight.Value;
            }

            // A tap in the middle of the screen usually lands on the player's own
            // body, which is never what the user meant to inspect. Exclude the
            // active camera's player body unless the caller opts in.
            bool includePlayerBody = InspectorJson.Bool(request, "includePlayerBody") ?? false;
            HashSet<long>? excluded = includePlayerBody
                ? null
                : await ResolvePlayerBodyIdsAsync(viewport).ConfigureAwait(false);

            var point = new Vector2((float)x, (float)y);
            if (!ViewportMath.TryUnprojectRay(viewport, point, out var origin, out var direction))
                return (400, new { error = "the point is outside the viewport" });

            var hit = SceneQuery.Raycast(
                _root,
                viewport.WorldId,
                viewport.LayerMask,
                viewport.ViewId,
                origin,
                direction,
                excluded is null ? null : element => excluded.Contains(element.Id));

            if (hit is not { } found)
            {
                return (200, new
                {
                    hit = false,
                    viewportId = viewport.Id,
                    point = new { x, y },
                    excludedPlayerBody = excluded is not null,
                });
            }

            return (200, new
            {
                hit = true,
                elementId = found.Element.Id,
                name = found.Element.Name,
                worldId = viewport.WorldId,
                distance = found.Distance,
                point = new { x = found.Point.X, y = found.Point.Y, z = found.Point.Z },
                viewportId = viewport.Id,
                excludedPlayerBody = excluded is not null,
            });
        }

        /// <summary>
        /// Ids to skip when picking into the active camera's own view: the
        /// camera's player body and the camera element itself. Found by walking
        /// up from the camera to the nearest ancestor that owns a component whose
        /// type contains "Player". Only that element is excluded, not its whole
        /// subtree, so held or hand-attached objects stay pickable. Returns null
        /// when that relation cannot be established, in which case picking falls
        /// back to every element.
        /// </summary>
        private async Task<HashSet<long>?> ResolvePlayerBodyIdsAsync(V12.Core.Rendering.ViewportInfo viewport)
        {
            if (viewport.CameraElementId == 0)
                return null;

            WorldSnapshot snapshot;
            try
            {
                snapshot = await _root.Introspection
                    .RequestSnapshotAsync(TimeSpan.FromSeconds(2))
                    .ConfigureAwait(false);
            }
            catch
            {
                return null;
            }

            var byId = new Dictionary<long, ElementSnapshot>();
            foreach (var element in snapshot.Elements)
                byId[element.Id] = element;

            if (!byId.TryGetValue(viewport.CameraElementId, out var owner))
                return null;

            while (owner is not null)
            {
                bool controlsPlayer = owner.Components.Any(component =>
                    component.Type.Contains("Player", StringComparison.OrdinalIgnoreCase));

                if (controlsPlayer)
                    return new HashSet<long> { owner.Id, viewport.CameraElementId };

                owner = owner.ParentId != 0 && byId.TryGetValue(owner.ParentId, out var parent)
                    ? parent
                    : null;
            }

            return null;
        }

        private async Task<(int Status, object? Body)> RenderStateAsync(string idText)
        {
            if (!long.TryParse(idText, out long elementId))
                return (400, new { error = "element id must be an integer" });

            var snapshot = await _root.Introspection
                .RequestSnapshotAsync(TimeSpan.FromSeconds(2))
                .ConfigureAwait(false);

            var element = snapshot.Elements.FirstOrDefault(e => e.Id == elementId);
            if (element is null)
                return (404, new { error = $"element {elementId} was not found" });

            var inspection = InspectionService();
            RendererElementState? renderer = null;
            string? rendererError = null;

            if (inspection is null)
            {
                rendererError = "the active renderer does not expose applied-state inspection";
            }
            else
            {
                try
                {
                    var timeout = TimeSpan.FromSeconds(5);
                    using var cts = new CancellationTokenSource(timeout);
                    renderer = await inspection.InspectElementAsync(elementId, cts.Token)
                        .AsTask()
                        .WaitAsync(timeout)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    rendererError = ex.Message;
                }
            }

            return (200, new
            {
                element = SceneShaper.Element(element, includeComponents: true, typesOnly: false, includeFull: false),
                renderer = ShapeRendererState(renderer),
                rendererError,
            });
        }

        private static object? ShapeRendererState(RendererElementState? state)
        {
            if (state is null) return null;

            return new
            {
                state.ElementId,
                state.Backend,
                state.NodeName,
                state.NodePath,
                state.Visible,
                transform = state.Transform is { } matrix ? SceneShaper.Matrix(matrix) : null,
                state.Mesh,
                state.Material,
                state.Shader,
                state.MaterialValues,
            };
        }

        // ── Performance / logs / timeline ───────────────────────────────────

        private (int Status, object? Body) Performance(IReadOnlyDictionary<string, string> query)
        {
            var report = CapturePerformanceReport();
            int window = Math.Clamp(QueryInt(query, "window", 120), 1, PerformanceHistory.Capacity);
            var samples = _performanceHistory.Recent(window);

            var response = new Dictionary<string, object?>
            {
                ["tick"] = report.Sample.Tick,
                ["frameCpuMs"] = report.Sample.FrameCpuMs,
                ["frameWallMs"] = report.Sample.FrameWallMs,
                ["fps"] = report.Sample.Fps,
                ["updateMs"] = report.Sample.UpdateMs,
                ["fixedUpdateMs"] = report.Sample.FixedUpdateMs,
                ["physicsMs"] = report.Sample.PhysicsMs,
                ["renderCpuMs"] = report.Host?.RenderCpuMs,
                ["gpuMs"] = report.Sample.GpuMs,
                ["allocatedBytesPerFrame"] = report.Sample.AllocatedBytesPerFrame,
                ["drawCalls"] = report.Sample.DrawCalls,
                ["objects"] = report.Host?.Objects,
                ["managedBytes"] = report.Engine.ManagedBytes,
                ["videoMemoryBytes"] = report.Host?.VideoMemoryBytes,
                ["renderer"] = report.Renderer,
                ["sampling"] = new Dictionary<string, string>
                {
                    ["frameCpuMs"] = "last host frame CPU wall time",
                    ["frameWallMs"] = "last host frame interval",
                    ["fps"] = "host monitor, instantaneous",
                    ["updateMs"] = "last engine Update call",
                    ["fixedUpdateMs"] = "engine fixed-step exponential average",
                    ["physicsMs"] = "host physics process monitor",
                    ["gpuMs"] = "renderer-reported; null when unsupported",
                    ["allocatedBytesPerFrame"] = "host rolling average over 120 frames",
                },
                ["history"] = new Dictionary<string, object?>
                {
                    ["window"] = samples.Count,
                    ["windowMs"] = samples.Count * PerformanceHistory.Interval.TotalMilliseconds,
                    ["frameCpuMs"] = Stats(samples.Select(s => s.FrameCpuMs)),
                    ["frameWallMs"] = Stats(samples.Select(s => s.FrameWallMs)),
                    ["fps"] = Stats(samples.Select(s => s.Fps), higherIsBetter: true),
                    ["updateMs"] = Stats(samples.Select(s => s.UpdateMs)),
                    ["fixedUpdateMs"] = Stats(samples.Select(s => s.FixedUpdateMs)),
                    ["physicsMs"] = Stats(samples.Select(s => s.PhysicsMs)),
                    ["gpuMs"] = Stats(samples.Select(s => s.GpuMs)),
                    ["allocatedBytesPerFrame"] = Stats(samples.Select(s => (double?)s.AllocatedBytesPerFrame)),
                    ["drawCalls"] = Stats(samples.Select(s => (double?)s.DrawCalls)),
                },
                ["engine"] = ShapePerformance(report.Engine, report.Renderer),
                ["host"] = report.Host is null ? null : ShapePerformance(report.Host, report.Renderer),
            };

            return (200, response);
        }

        private PerformanceReport CapturePerformanceReport()
        {
            var engine = _root.CaptureEnginePerformance();
            var host = PerformanceService()?.Capture();

            string renderer = host?.Renderer ?? "";
            if (string.IsNullOrWhiteSpace(renderer))
            {
                renderer = ViewportRegistry()?.GetType().Name ?? "";
                if (renderer.Contains("NovaV2", StringComparison.OrdinalIgnoreCase))
                    renderer = "NovaV2";
            }

            if (string.IsNullOrWhiteSpace(renderer))
                renderer = engine.Renderer ?? "unknown";

            return new PerformanceReport(engine, host, renderer);
        }

        private static Dictionary<string, object?> ShapePerformance(
            PerformanceStatsSnapshot stats,
            string renderer)
            => new()
            {
                ["frameCpuMs"] = stats.FrameCpuMs,
                ["frameWallMs"] = stats.FrameWallMs,
                ["fps"] = stats.Fps,
                ["updateMs"] = stats.UpdateMs,
                ["fixedUpdateMs"] = stats.FixedUpdateMs,
                ["physicsMs"] = stats.PhysicsMs,
                ["renderCpuMs"] = stats.RenderCpuMs,
                ["gpuMs"] = stats.GpuMs,
                ["allocatedBytesPerFrame"] = stats.AllocatedBytesPerFrame,
                ["drawCalls"] = stats.DrawCalls,
                ["objects"] = stats.Objects,
                ["managedBytes"] = stats.ManagedBytes,
                ["videoMemoryBytes"] = stats.VideoMemoryBytes,
                ["renderer"] = renderer,
                ["tick"] = stats.Tick,
            };

        private static object Stats(IEnumerable<double?> values, bool higherIsBetter = false)
        {
            var numbers = values
                .Where(value => value.HasValue)
                .Select(value => value!.Value)
                .ToArray();

            if (numbers.Length == 0)
            {
                return new Dictionary<string, object?>
                {
                    ["samples"] = 0,
                    ["min"] = null,
                    ["avg"] = null,
                    ["max"] = null,
                    ["worst"] = null,
                };
            }

            double min = numbers.Min();
            double max = numbers.Max();

            return new Dictionary<string, object?>
            {
                ["samples"] = numbers.Length,
                ["min"] = min,
                ["avg"] = numbers.Average(),
                ["max"] = max,
                // Worst is the low value for FPS and the high value for timings
                // and counts, so a panel can colour it without knowing the metric.
                ["worst"] = higherIsBetter ? min : max,
            };
        }

        private (int Status, object? Body) Logs(IReadOnlyDictionary<string, string> query)
        {
            int take = Math.Clamp(QueryInt(query, "take", 200), 1, 1000);
            long since = QueryLong(query, "sinceTick", 0);
            LogEventLevel level = ParseLevel(QueryString(query, "level", "Debug"));

            var entries = since > 0
                ? RecentLogSink.Instance.Since(since, take, level)
                : RecentLogSink.Instance.Recent(take, level);

            return (200, new
            {
                count = entries.Count,
                entries = entries.Select(entry => new
                {
                    time = entry.Time,
                    level = entry.Level,
                    tick = entry.Tick,
                    source = Redact(entry.Source),
                    message = Redact(entry.Message),
                    exception = Redact(entry.Exception),
                }),
            });
        }

        private (int Status, object? Body) Timeline(IReadOnlyDictionary<string, string> query)
        {
            int take = Math.Clamp(QueryInt(query, "take", 200), 1, 1000);
            long since = QueryLong(query, "sinceTick", 0);

            bool includeInputs = true;
            if (query.TryGetValue("inputs", out var inputsText)
                && bool.TryParse(inputsText, out bool parsedInputs))
            {
                includeInputs = parsedInputs;
            }

            bool rawInputs = false;
            if (query.TryGetValue("raw", out var rawText)
                && bool.TryParse(rawText, out bool parsedRaw))
            {
                rawInputs = parsedRaw;
            }

            double deadzone = query.TryGetValue("inputDeadzone", out var deadzoneText)
                              && double.TryParse(deadzoneText, out double parsedDeadzone)
                ? Math.Clamp(parsedDeadzone, 0, 1)
                : 0.2;

            var items = new List<(long Tick, double Time, object Payload)>();

            foreach (var entry in RecentLogSink.Instance.Since(since, take))
            {
                items.Add((entry.Tick, 0, new
                {
                    kind = "log",
                    tick = entry.Tick,
                    time = entry.Time,
                    level = entry.Level,
                    source = Redact(entry.Source),
                    message = Redact(entry.Message),
                    exception = Redact(entry.Exception),
                }));
            }

            if (includeInputs)
            {
                foreach (var entry in _inputs.Recent(Math.Max(1, take / 3), since, (float)deadzone, rawInputs))
                {
                    items.Add((entry.Tick, entry.Time, new
                    {
                        kind = "input",
                        tick = entry.Tick,
                        time = entry.Time,
                        type = entry.Type,
                        name = entry.Name,
                        key = entry.Key,
                        padButton = entry.PadButton,
                        padAxis = entry.PadAxis,
                        value = entry.Value,
                        isPressed = entry.IsPressed,
                        device = entry.Device,
                        source = entry.Source,
                    }));
                }
            }

            foreach (var entry in _root.Introspection.RecentJournal(take).Where(e => e.AppliedTick >= since))
            {
                items.Add((entry.AppliedTick, 0, new
                {
                    kind = "command",
                    tick = entry.AppliedTick,
                    requestId = entry.RequestId,
                    op = entry.Op,
                    actor = entry.Actor,
                    accepted = entry.Accepted,
                    error = entry.Error,
                    createdId = entry.CreatedId,
                    command = entry.Command,
                }));
            }

            return (200, new
            {
                count = Math.Min(items.Count, take),
                inputs = new
                {
                    included = includeInputs,
                    raw = rawInputs,
                    deadzone,
                },
                entries = items
                    .OrderBy(item => item.Tick)
                    .ThenBy(item => item.Time)
                    .TakeLast(take)
                    .Select(item => item.Payload)
                    .ToArray(),
            });
        }

        // ── Watches ─────────────────────────────────────────────────────────

        private (int Status, object? Body) AddWatch(byte[] body)
        {
            using var document = ParseBody(body);
            var request = document.RootElement;

            long? elementId = InspectorJson.Long(request, "elementId");
            if (elementId is null)
                return (400, new { error = "elementId is required" });

            string? componentType = InspectorJson.String(request, "componentType");
            string? property = InspectorJson.String(request, "property");
            string? path = InspectorJson.String(request, "path");

            if (string.IsNullOrWhiteSpace(path)
                && (string.IsNullOrWhiteSpace(componentType) || string.IsNullOrWhiteSpace(property)))
            {
                return (400, new { error = "give path, or componentType and property" });
            }

            string label = InspectorJson.String(request, "label")
                           ?? (string.IsNullOrWhiteSpace(path)
                               ? $"{elementId.Value}.{componentType}.{property}"
                               : $"{elementId.Value}.{path}");

            var definition = new WatchDefinition
            {
                Id = InspectorJson.String(request, "id") ?? "",
                ElementId = elementId.Value,
                ComponentType = componentType,
                Property = property,
                Path = path,
                IntervalMs = Math.Clamp(InspectorJson.Int(request, "intervalMs") ?? 100, 16, 5000),
                Capacity = Math.Clamp(InspectorJson.Int(request, "capacity") ?? 600, 10, 5000),
                Label = label,
            };

            try
            {
                var series = _watches.Add(definition);
                return (201, Describe(series));
            }
            catch (InvalidOperationException ex)
            {
                return (409, new { error = ex.Message });
            }
        }

        private (int Status, object? Body) ListWatches()
            => (200, new
            {
                watches = _watches.List().Select(Describe).ToArray(),
            });

        private (int Status, object? Body) ReadWatch(string id, IReadOnlyDictionary<string, string> query)
        {
            var series = _watches.Get(id);
            if (series is null)
                return (404, new { error = $"watch '{id}' was not found" });

            int take = Math.Clamp(QueryInt(query, "take", 200), 1, series.Definition.Capacity);
            return (200, new
            {
                watch = Describe(series),
                samples = series.Recent(take).Select(sample => new
                {
                    sample.Tick,
                    sample.Time,
                    value = sample.Value,
                    number = sample.Number,
                    text = sample.Text,
                }).ToArray(),
            });
        }

        private (int Status, object? Body) RemoveWatch(string id)
            => _watches.Remove(id)
                ? (200, new { removed = true, id })
                : (404, new { error = $"watch '{id}' was not found" });

        private static object Describe(WatchSeries series) => new
        {
            series.Definition.Id,
            series.Definition.ElementId,
            series.Definition.ComponentType,
            series.Definition.Property,
            series.Definition.Path,
            series.Definition.IntervalMs,
            series.Definition.Capacity,
            series.Definition.Label,
            samples = series.Count,
        };

        // ── Snapshots / diff ────────────────────────────────────────────────

        private async Task<(int Status, object? Body)> CaptureSnapshotAsync(byte[] body)
        {
            using var document = ParseBody(body);
            string? name = InspectorJson.String(document.RootElement, "name");
            if (string.IsNullOrWhiteSpace(name))
                return (400, new { error = "name is required" });

            var stored = await _snapshots
                .CaptureAsync(name.Trim(), TimeSpan.FromSeconds(5))
                .ConfigureAwait(false);

            return (201, new
            {
                stored.Name,
                stored.Tick,
                stored.CapturedAt,
                elements = stored.Snapshot.Elements.Count,
                worlds = stored.Snapshot.Worlds.Count,
            });
        }

        private (int Status, object? Body) ListSnapshots()
            => (200, new
            {
                snapshots = _snapshots.List().Select(snapshot => new
                {
                    snapshot.Name,
                    snapshot.Tick,
                    snapshot.CapturedAt,
                    elements = snapshot.Snapshot.Elements.Count,
                    worlds = snapshot.Snapshot.Worlds.Count,
                }).ToArray(),
            });

        private (int Status, object? Body) ReadSnapshot(string name)
        {
            var stored = _snapshots.Get(name);
            if (stored is null)
                return (404, new { error = $"snapshot '{name}' was not found" });

            return (200, new
            {
                stored.Name,
                stored.Tick,
                stored.CapturedAt,
                worlds = stored.Snapshot.Worlds,
                elements = stored.Snapshot.Elements
                    .Select(element => SceneShaper.Element(
                        element,
                        includeComponents: true,
                        typesOnly: true,
                        includeFull: false))
                    .ToArray(),
            });
        }

        private (int Status, object? Body) RemoveSnapshot(string name)
            => _snapshots.Remove(name)
                ? (200, new { removed = true, name })
                : (404, new { error = $"snapshot '{name}' was not found" });

        private (int Status, object? Body) Diff(IReadOnlyDictionary<string, string> query)
        {
            string? fromName = QueryString(query, "from", "");
            string? toName = QueryString(query, "to", "");
            if (string.IsNullOrWhiteSpace(fromName) || string.IsNullOrWhiteSpace(toName))
                return (400, new { error = "from and to snapshot names are required" });

            var from = _snapshots.Get(fromName);
            var to = _snapshots.Get(toName);
            if (from is null) return (404, new { error = $"snapshot '{fromName}' was not found" });
            if (to is null) return (404, new { error = $"snapshot '{toName}' was not found" });

            return (200, SceneDiff.Compare(from, to));
        }

        // ── Wait / step ─────────────────────────────────────────────────────

        private async Task<(int Status, object? Body)> WaitAsync(byte[] body)
        {
            using var document = ParseBody(body);
            var root = document.RootElement;
            var condition = InspectorJson.Value(root, "condition") ?? root;

            int timeoutMs = Math.Clamp(InspectorJson.Int(root, "timeoutMs") ?? 10000, 100, 30000);
            int intervalMs = Math.Clamp(InspectorJson.Int(root, "intervalMs") ?? 100, 25, 1000);
            long started = Stopwatch.GetTimestamp();
            long? lastTick = null;
            SnapshotValue lastValue = SnapshotValue.Null;

            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    var snapshot = await _root.Introspection
                        .RequestSnapshotAsync(TimeSpan.FromSeconds(2))
                        .ConfigureAwait(false);

                    lastTick = snapshot.Tick;
                    if (Evaluate(snapshot, condition, out lastValue))
                    {
                        return (200, new
                        {
                            matched = true,
                            tick = snapshot.Tick,
                            elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                            value = lastValue,
                            number = NumericValue(lastValue),
                            text = TextValue(lastValue),
                        });
                    }
                }
                catch (TimeoutException) { }

                if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= timeoutMs)
                    break;

                try { await Task.Delay(intervalMs, _cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }

            return (200, new
            {
                matched = false,
                tick = lastTick,
                elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                value = lastValue,
                number = NumericValue(lastValue),
                text = TextValue(lastValue),
            });
        }

        private async Task<(int Status, object? Body)> StepAsync(byte[] body)
        {
            using var document = ParseBody(body);
            int ticks = Math.Clamp(InspectorJson.Int(document.RootElement, "ticks") ?? 1, 1, 10_000);
            long before = _root.SimulationTick;
            _root.RequestFixedSteps(ticks);

            long started = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(started).TotalMilliseconds < 5000)
            {
                if (_root.SimulationTick >= before + ticks) break;
                try { await Task.Delay(10, _cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }

            long applied = _root.SimulationTick - before;
            return (200, new
            {
                requested = ticks,
                applied,
                tick = _root.SimulationTick,
                timedOut = applied < ticks,
                elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            });
        }

        // ── Tweak session ───────────────────────────────────────────────────

        private async Task<(int Status, object? Body)> UndoAsync(byte[] body)
        {
            using var document = ParseBody(body);
            string? requestId = InspectorJson.String(document.RootElement, "requestId");
            if (string.IsNullOrWhiteSpace(requestId))
                return (400, new { error = "requestId is required" });

            var result = await _sessions.UndoAsync(requestId, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            return (200, result);
        }

        private async Task<(int Status, object? Body)> RevertAsync(byte[] body)
        {
            using var document = ParseBody(body);
            long? sinceTick = InspectorJson.Long(document.RootElement, "sinceTick");
            var result = await _sessions.RevertAsync(sinceTick, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            return (200, result);
        }

        private (int Status, object? Body) Export(IReadOnlyDictionary<string, string> query)
        {
            long? sinceTick = query.TryGetValue("sinceTick", out var text) && long.TryParse(text, out long tick)
                ? tick
                : null;

            string? idsText = QueryString(query, "requestIds", "");
            string[]? ids = string.IsNullOrWhiteSpace(idsText)
                ? null
                : idsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            return (200, _sessions.Export(sinceTick, ids));
        }

        // ── Bug report ──────────────────────────────────────────────────────

        private async Task<(int Status, object? Body)> CreateBugReportAsync(byte[] body)
        {
            using var document = ParseBody(body);
            var root = document.RootElement;

            string? note = InspectorJson.String(root, "note");
            bool screenshot = InspectorJson.Bool(root, "screenshot") ?? false;
            bool logs = InspectorJson.Bool(root, "logs") ?? true;
            bool inputs = InspectorJson.Bool(root, "inputs") ?? false;
            bool journal = InspectorJson.Bool(root, "journal") ?? true;
            bool scene = InspectorJson.Bool(root, "snapshot") ?? true;

            var preview = await _reports.CreateAsync(
                note,
                screenshot,
                logs,
                inputs,
                journal,
                scene,
                TimeSpan.FromSeconds(5)).ConfigureAwait(false);

            return (201, preview);
        }

        // ── Condition evaluation ────────────────────────────────────────────

        private static bool Evaluate(WorldSnapshot snapshot, JsonElement condition, out SnapshotValue value)
        {
            value = SnapshotValue.Null;

            long? elementId = InspectorJson.Long(condition, "elementId");
            if (elementId is null) return false;

            var element = snapshot.Elements.FirstOrDefault(e => e.Id == elementId.Value);
            if (element is null) return false;

            long? nearId = InspectorJson.Long(condition, "nearElementId");
            if (nearId is { } near)
            {
                var other = snapshot.Elements.FirstOrDefault(e => e.Id == near);
                if (other is null) return false;

                double distance = DoubleDistance(element.GlobalPosition, other.GlobalPosition);
                double threshold = InspectorJson.Double(condition, "distance") ?? 1.0;
                value = SnapshotValue.FromFloat(distance);
                return distance <= threshold;
            }

            bool? active = InspectorJson.Bool(condition, "active");
            if (active is { } expectedActive)
            {
                value = SnapshotValue.From(element.Active);
                return element.Active == expectedActive;
            }

            string? path = InspectorJson.String(condition, "path");
            if (!string.IsNullOrWhiteSpace(path))
            {
                value = ExtractPath(element, path);
            }
            else
            {
                string? componentType = InspectorJson.String(condition, "componentType");
                string? property = InspectorJson.String(condition, "property");
                if (string.IsNullOrWhiteSpace(componentType) || string.IsNullOrWhiteSpace(property))
                    return false;

                var component = element.Components.FirstOrDefault(c =>
                    string.Equals(c.Type, componentType, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c.FullType, componentType, StringComparison.OrdinalIgnoreCase));

                if (component is null || !component.Properties.TryGetValue(property, out value))
                    return false;
            }

            string op = InspectorJson.String(condition, "op") ?? "==";
            var expected = InspectorJson.Value(condition, "value");
            return expected is null
                ? Truthy(value)
                : Matches(value, expected.Value, op);
        }

        private static SnapshotValue ExtractPath(ElementSnapshot element, string path)
        {
            var local = element.Local;
            return path.Trim().ToLowerInvariant() switch
            {
                "active" => SnapshotValue.From(element.Active),
                "name" => SnapshotValue.FromText(element.Name),
                "local.position.x" => SnapshotValue.FromFloat(local.Position.X),
                "local.position.y" => SnapshotValue.FromFloat(local.Position.Y),
                "local.position.z" => SnapshotValue.FromFloat(local.Position.Z),
                "local.rotation.x" => SnapshotValue.FromFloat(local.Rotation.X),
                "local.rotation.y" => SnapshotValue.FromFloat(local.Rotation.Y),
                "local.rotation.z" => SnapshotValue.FromFloat(local.Rotation.Z),
                "local.rotation.w" => SnapshotValue.FromFloat(local.Rotation.W),
                "local.scale.x" => SnapshotValue.FromFloat(local.Scale.X),
                "local.scale.y" => SnapshotValue.FromFloat(local.Scale.Y),
                "local.scale.z" => SnapshotValue.FromFloat(local.Scale.Z),
                "globalposition.x" => SnapshotValue.FromFloat(element.GlobalPosition.X),
                "globalposition.y" => SnapshotValue.FromFloat(element.GlobalPosition.Y),
                "globalposition.z" => SnapshotValue.FromFloat(element.GlobalPosition.Z),
                "globalposition.length" => SnapshotValue.FromFloat(element.GlobalPosition.Length),
                _ => SnapshotValue.Null,
            };
        }

        private static bool Matches(SnapshotValue value, JsonElement expected, string op)
        {
            if (expected.ValueKind == JsonValueKind.Number)
            {
                double? actual = NumericValue(value);
                if (actual is null) return false;
                double number = actual.Value;
                double target = expected.GetDouble();

                return op switch
                {
                    ">" => number > target,
                    "<" => number < target,
                    ">=" => number >= target,
                    "<=" => number <= target,
                    "!=" => Math.Abs(number - target) > 1e-6,
                    _ => Math.Abs(number - target) <= 1e-6,
                };
            }

            if (expected.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                bool target = expected.GetBoolean();
                bool? actual = value.Kind == SnapshotKind.Bool ? value.Flag : null;
                if (actual is null) return false;
                return op == "!=" ? actual != target : actual == target;
            }

            if (expected.ValueKind == JsonValueKind.String)
            {
                string target = expected.GetString() ?? "";
                string actual = TextValue(value) ?? "";
                return op.ToLowerInvariant() switch
                {
                    "contains" => actual.Contains(target, StringComparison.OrdinalIgnoreCase),
                    "!=" => !string.Equals(actual, target, StringComparison.Ordinal),
                    _ => string.Equals(actual, target, StringComparison.Ordinal),
                };
            }

            if (expected.ValueKind == JsonValueKind.Object
                && expected.TryGetProperty("x", out var x)
                && expected.TryGetProperty("y", out var y)
                && expected.TryGetProperty("z", out var z)
                && value.Kind == SnapshotKind.Vector3)
            {
                var target = new Vector3((float)x.GetDouble(), (float)y.GetDouble(), (float)z.GetDouble());
                float distance = Vector3.Distance(value.Vector, target);
                return op == "!=" ? distance > 1e-4f : distance <= 1e-4f;
            }

            return false;
        }

        private static bool Truthy(SnapshotValue value) => value.Kind switch
        {
            SnapshotKind.Bool => value.Flag,
            SnapshotKind.Integer or SnapshotKind.Float => Math.Abs(value.Number) > 1e-9,
            SnapshotKind.Text => !string.IsNullOrEmpty(value.Text),
            SnapshotKind.Vector3 => value.Vector.LengthSquared() > 1e-9f,
            SnapshotKind.Quaternion => value.Rotation.LengthSquared() > 1e-9f,
            SnapshotKind.Reference or SnapshotKind.List => value.Number != 0,
            _ => false,
        };

        private static double? NumericValue(SnapshotValue value) => value.Kind switch
        {
            SnapshotKind.Integer or SnapshotKind.Float or SnapshotKind.Color or SnapshotKind.List => value.Number,
            SnapshotKind.Bool => value.Flag ? 1d : 0d,
            SnapshotKind.Vector3 => value.Vector.Length(),
            SnapshotKind.Quaternion => value.Rotation.Length(),
            _ => null,
        };

        private static string? TextValue(SnapshotValue value) => value.Kind switch
        {
            SnapshotKind.Text => value.Text,
            SnapshotKind.Bool => value.Flag ? "true" : "false",
            SnapshotKind.Vector3 or SnapshotKind.Quaternion or SnapshotKind.Reference or SnapshotKind.List
                => value.ToString(),
            _ => null,
        };

        private static double DoubleDistance(WorldOffset a, WorldOffset b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            double dz = a.Z - b.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        // ── Services and helpers ────────────────────────────────────────────

        private IViewportRegistry? ViewportRegistry()
        {
            try { return _root.Registry.Get<IViewportRegistry>("IViewportRegistry"); }
            catch { return null; }
        }

        private IRenderCapture? CaptureService()
        {
            if (ViewportRegistry() is IRenderCapture capture)
                return capture;
            return _root.Registry.Get("IRendererStatus")?.ServiceInstance as IRenderCapture;
        }

        private IRendererInspection? InspectionService()
        {
            if (ViewportRegistry() is IRendererInspection inspection)
                return inspection;
            return _root.Registry.Get("IRendererStatus")?.ServiceInstance as IRendererInspection;
        }

        private IPerformanceStats? PerformanceService()
        {
            try { return _root.Registry.Get<IPerformanceStats>("IPerformanceStats"); }
            catch { return null; }
        }

        private string? Redact(string? text)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(_options.Token))
                return text;
            return text.Replace(_options.Token, "[redacted]", StringComparison.Ordinal);
        }

        private static JsonDocument ParseBody(byte[] body)
        {
            if (body.Length == 0)
                return JsonDocument.Parse("{}");
            return JsonDocument.Parse(body);
        }

        private static string QueryString(
            IReadOnlyDictionary<string, string> query,
            string key,
            string fallback)
            => query.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
                ? value
                : fallback;

        private static string Decode(string value)
        {
            try { return Uri.UnescapeDataString(value); }
            catch { return value; }
        }

        private static int QueryInt(IReadOnlyDictionary<string, string> query, string key, int fallback)
            => query.TryGetValue(key, out var text) && int.TryParse(text, out int value)
                ? value
                : fallback;

        private static long QueryLong(IReadOnlyDictionary<string, string> query, string key, long fallback)
            => query.TryGetValue(key, out var text) && long.TryParse(text, out long value)
                ? value
                : fallback;

        private static LogEventLevel ParseLevel(string text)
            => Enum.TryParse(text, ignoreCase: true, out LogEventLevel level)
                ? level
                : LogEventLevel.Debug;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try { _cts.Cancel(); } catch { }
            _cts.Dispose();
            _performanceHistory.Dispose();
            _watches.Dispose();
            _inputs.Dispose();
        }
    }
}
