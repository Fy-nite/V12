using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using V12.Core;
using V12.Core.Diagnostics;
using V12.Core.Introspection;
using V12.Rendering;

namespace V12.MCP.Probe
{
    internal sealed record BugReportSection(string Name, long Bytes);

    internal sealed record BugReportPreview(
        string Id,
        DateTimeOffset CreatedAt,
        DateTimeOffset ExpiresAt,
        string? Note,
        bool Redacted,
        long TotalBytes,
        IReadOnlyList<BugReportSection> Sections,
        string DownloadPath);

    /// <summary>
    /// Builds a preview-first bug bundle. Payloads stay in probe memory until
    /// the caller explicitly downloads; the preview only reports section sizes.
    /// </summary>
    internal sealed class BugReportStore
    {
        public const int Capacity = 8;
        public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

        private sealed class Entry
        {
            public BugReportPreview Preview = null!;
            public byte[] Json = Array.Empty<byte>();
        }

        private readonly GameRoot _root;
        private readonly string _token;
        private readonly InputTimeline _inputs;
        private readonly Func<IRenderCapture?> _capture;
        private readonly Func<IPerformanceStats?> _performance;
        private readonly Dictionary<string, Entry> _reports = new(StringComparer.Ordinal);
        private readonly object _gate = new();
        private int _nextId;

        public BugReportStore(
            GameRoot root,
            string token,
            InputTimeline inputs,
            Func<IRenderCapture?> capture,
            Func<IPerformanceStats?> performance)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _token = token ?? "";
            _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
            _capture = capture;
            _performance = performance;
        }

        public async Task<BugReportPreview> CreateAsync(
            string? note,
            bool includeScreenshot,
            bool includeLogs,
            bool includeInputs,
            bool includeJournal,
            bool includeSnapshot,
            TimeSpan timeout)
        {
            var now = DateTimeOffset.UtcNow;
            string id = $"bug-{now:yyyyMMdd-HHmmss}-{Interlocked.Increment(ref _nextId)}";
            var bundle = new Dictionary<string, object?>
            {
                ["schema"] = "v12.bugreport/1",
                ["id"] = id,
                ["createdAt"] = now,
                ["note"] = note,
                ["redacted"] = true,
            };

            bundle["device"] = CaptureDevice();

            var engine = _root.CaptureEnginePerformance();
            var host = _performance()?.Capture();
            bundle["performance"] = new { engine, host };

            if (includeLogs)
            {
                bundle["logs"] = RecentLogSink.Instance.Recent(500)
                    .Select(entry => new
                    {
                        time = entry.Time,
                        level = entry.Level,
                        tick = entry.Tick,
                        source = Redact(entry.Source),
                        message = Redact(entry.Message),
                        exception = Redact(entry.Exception),
                    })
                    .ToArray();
            }

            if (includeInputs)
            {
                bundle["inputs"] = _inputs.Recent(200)
                    .Select(entry => new
                    {
                        entry.Tick,
                        entry.Time,
                        entry.Type,
                        entry.Name,
                        entry.Key,
                        entry.PadButton,
                        entry.PadAxis,
                        entry.Value,
                        entry.IsPressed,
                        entry.Device,
                        entry.Source,
                    })
                    .ToArray();
            }

            if (includeJournal)
            {
                bundle["journal"] = _root.Introspection.RecentJournal(512)
                    .Select(entry => new
                    {
                        entry.RequestId,
                        entry.Op,
                        entry.Actor,
                        entry.AppliedTick,
                        entry.Accepted,
                        entry.Error,
                        entry.CreatedId,
                        entry.Command,
                    })
                    .ToArray();
            }

            if (includeSnapshot)
            {
                try
                {
                    var snapshot = await _root.Introspection
                        .RequestSnapshotAsync(timeout)
                        .ConfigureAwait(false);

                    bundle["scene"] = new
                    {
                        tick = snapshot.Tick,
                        sequence = snapshot.Sequence,
                        worlds = snapshot.Worlds,
                        elements = snapshot.Elements
                            .Select(element => SceneShaper.Element(
                                element,
                                includeComponents: true,
                                typesOnly: true,
                                includeFull: false))
                            .ToArray(),
                    };
                }
                catch (TimeoutException ex)
                {
                    bundle["sceneError"] = ex.Message;
                }
            }

            if (includeScreenshot)
            {
                var capture = _capture();
                if (capture is null)
                {
                    bundle["screenshotError"] = "the active renderer does not expose frame capture";
                }
                else
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(timeout);
                        var png = await capture.CapturePngAsync(cts.Token)
                            .AsTask()
                            .WaitAsync(timeout)
                            .ConfigureAwait(false);

                        if (png.Success && png.Png is not null)
                        {
                            bundle["screenshot"] = new
                            {
                                format = "png",
                                width = png.Width,
                                height = png.Height,
                                blank = png.Blank,
                                data = Convert.ToBase64String(png.Png),
                            };
                        }
                        else
                        {
                            var raw = await capture.CaptureFrameAsync(cts.Token)
                                .AsTask()
                                .WaitAsync(timeout)
                                .ConfigureAwait(false);

                            if (raw.Success)
                            {
                                bundle["screenshot"] = new
                                {
                                    format = "rgba8",
                                    width = raw.Width,
                                    height = raw.Height,
                                    data = Convert.ToBase64String(raw.Pixels.Span),
                                };
                            }
                            else
                            {
                                bundle["screenshotError"] = raw.Detail ?? "frame capture failed";
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        bundle["screenshotError"] = ex.Message;
                    }
                }
            }

            var options = new JsonSerializerOptions(ProbeJson.Options) { WriteIndented = true };
            var sections = new List<BugReportSection>();
            long total = 0;
            foreach (var pair in bundle)
            {
                long bytes;
                try
                {
                    bytes = JsonSerializer.SerializeToUtf8Bytes(pair.Value, ProbeJson.Options).LongLength;
                }
                catch
                {
                    bytes = 0;
                }

                sections.Add(new BugReportSection(pair.Key, bytes));
                total += bytes;
            }

            string json = JsonSerializer.Serialize(bundle, options);
            json = Redact(json) ?? "";
            byte[] payload = Encoding.UTF8.GetBytes(json);

            var preview = new BugReportPreview(
                id,
                now,
                now + Lifetime,
                Redact(note),
                Redacted: true,
                total,
                sections,
                $"/v1/inspector/bugreport/{id}/download");

            lock (_gate)
            {
                _reports[id] = new Entry { Preview = preview, Json = payload };
                CleanupLocked(now);
            }

            return preview;
        }

        public BugReportPreview? GetPreview(string id)
        {
            lock (_gate)
            {
                CleanupLocked(DateTimeOffset.UtcNow);
                return _reports.TryGetValue(id, out var entry) ? entry.Preview : null;
            }
        }

        public JsonElement? Download(string id)
        {
            byte[] payload;
            lock (_gate)
            {
                CleanupLocked(DateTimeOffset.UtcNow);
                if (!_reports.TryGetValue(id, out var entry)) return null;
                payload = entry.Json;
            }

            using var document = JsonDocument.Parse(payload);
            return document.RootElement.Clone();
        }

        public IReadOnlyList<BugReportPreview> List()
        {
            lock (_gate)
            {
                CleanupLocked(DateTimeOffset.UtcNow);
                return _reports.Values
                    .Select(entry => entry.Preview)
                    .OrderByDescending(preview => preview.CreatedAt)
                    .ToArray();
            }
        }

        private void CleanupLocked(DateTimeOffset now)
        {
            foreach (var pair in _reports.Where(pair => pair.Value.Preview.ExpiresAt <= now).ToArray())
                _reports.Remove(pair.Key);

            while (_reports.Count > Capacity)
            {
                var oldest = _reports.Values.OrderBy(entry => entry.Preview.CreatedAt).First();
                _reports.Remove(oldest.Preview.Id);
            }
        }

        private static object CaptureDevice()
        {
            using Process process = Process.GetCurrentProcess();
            DateTimeOffset? startedAt = null;
            long workingSet = 0;
            try { startedAt = process.StartTime.ToUniversalTime(); }
            catch { }
            try { workingSet = process.WorkingSet64; }
            catch { }

            return new
            {
                os = RuntimeInformation.OSDescription,
                runtime = RuntimeInformation.FrameworkDescription,
                processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
                process = process.ProcessName,
                pid = Environment.ProcessId,
                machine = Environment.MachineName,
                processorCount = Environment.ProcessorCount,
                managedBytes = GC.GetTotalMemory(forceFullCollection: false),
                workingSetBytes = workingSet,
                startedAt,
            };
        }

        private string? Redact(string? text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (string.IsNullOrEmpty(_token)) return text;
            return text.Replace(_token, "[redacted]", StringComparison.Ordinal);
        }
    }
}
