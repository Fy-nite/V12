using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using V12.Core.Diagnostics;

namespace V12.MCP.Probe
{
    internal sealed record PerformanceSample(
        DateTimeOffset Time,
        long Tick,
        double? FrameCpuMs,
        double? FrameWallMs,
        double? Fps,
        double? UpdateMs,
        double? FixedUpdateMs,
        double? PhysicsMs,
        double? GpuMs,
        long? AllocatedBytesPerFrame,
        int? DrawCalls);

    internal sealed record PerformanceReport(
        PerformanceStatsSnapshot Engine,
        PerformanceStatsSnapshot? Host,
        string Renderer)
    {
        public PerformanceSample Sample => new(
            DateTimeOffset.UtcNow,
            Engine.Tick ?? 0,
            Host?.FrameCpuMs,
            Host?.FrameWallMs,
            Host?.Fps,
            Engine.UpdateMs,
            Engine.FixedUpdateMs,
            Host?.PhysicsMs,
            Host?.GpuMs,
            Host?.AllocatedBytesPerFrame,
            Host?.DrawCalls);
    }

    /// <summary>
    /// Samples the merged performance report on a timer so the panel can show
    /// min/average/worst over a real window instead of two lucky readings.
    /// </summary>
    internal sealed class PerformanceHistory : IDisposable
    {
        public const int Capacity = 600;
        public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

        private readonly Func<PerformanceSample> _capture;
        private readonly Queue<PerformanceSample> _samples = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly object _gate = new();
        private Task? _loop;
        private bool _disposed;

        public PerformanceHistory(Func<PerformanceSample> capture)
        {
            _capture = capture ?? throw new ArgumentNullException(nameof(capture));
            _loop = Task.Run(LoopAsync);
        }

        private async Task LoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    Add(_capture());
                }
                catch (OperationCanceledException) when (_cts.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // A metrics read must never take the probe down.
                }

                try { await Task.Delay(Interval, _cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        private void Add(PerformanceSample sample)
        {
            lock (_gate)
            {
                _samples.Enqueue(sample);
                while (_samples.Count > Capacity && _samples.TryDequeue(out _)) { }
            }
        }

        public IReadOnlyList<PerformanceSample> Recent(int window)
        {
            lock (_gate)
                return _samples.TakeLast(Math.Clamp(window, 1, Capacity)).ToArray();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts.Cancel(); } catch { }
            _cts.Dispose();
        }
    }
}
