using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using V12.Core;
using V12.Core.Introspection;

namespace V12.MCP.Probe
{
    internal sealed record WatchDefinition
    {
        public string Id { get; init; } = "";
        public long ElementId { get; init; }
        public string? ComponentType { get; init; }
        public string? Property { get; init; }
        public string? Path { get; init; }
        public int IntervalMs { get; init; } = 100;
        public int Capacity { get; init; } = 600;
        public string Label { get; init; } = "";
    }

    internal sealed record WatchSample(long Tick, double Time, SnapshotValue Value)
    {
        public double? Number => Value.Kind switch
        {
            SnapshotKind.Integer or SnapshotKind.Float or SnapshotKind.Color or SnapshotKind.List => Value.Number,
            SnapshotKind.Bool => Value.Flag ? 1d : 0d,
            SnapshotKind.Vector3 => Value.Vector.Length(),
            SnapshotKind.Quaternion => Value.Rotation.Length(),
            _ => null,
        };

        public string? Text => Value.Kind switch
        {
            SnapshotKind.Text => Value.Text,
            SnapshotKind.Bool => Value.Flag ? "true" : "false",
            SnapshotKind.Vector3 => Value.ToString(),
            SnapshotKind.Quaternion => Value.ToString(),
            SnapshotKind.Reference => Value.ToString(),
            SnapshotKind.List => Value.ToString(),
            _ => null,
        };
    }

    internal sealed class WatchSeries
    {
        private readonly object _gate = new();
        private readonly Queue<WatchSample> _samples = new();
        private long _lastSampleMs;

        public WatchSeries(WatchDefinition definition) => Definition = definition;

        public WatchDefinition Definition { get; }

        public bool IsDue(long nowMs)
        {
            lock (_gate)
                return nowMs - _lastSampleMs >= Definition.IntervalMs;
        }

        public void Add(long nowMs, WatchSample sample)
        {
            lock (_gate)
            {
                _lastSampleMs = nowMs;
                _samples.Enqueue(sample);
                while (_samples.Count > Definition.Capacity && _samples.TryDequeue(out _)) { }
            }
        }

        public IReadOnlyList<WatchSample> Recent(int take)
        {
            lock (_gate)
                return _samples.TakeLast(Math.Clamp(take, 1, Definition.Capacity)).ToArray();
        }

        public int Count
        {
            get { lock (_gate) return _samples.Count; }
        }
    }

    /// <summary>
    /// Samples selected element values on a timer and keeps a bounded series for
    /// the watches panel. One snapshot is built per sampling round, then every
    /// due watch reads from it.
    /// </summary>
    internal sealed class WatchService : IDisposable
    {
        private readonly GameRoot _root;
        private readonly ConcurrentDictionary<string, WatchSeries> _watches = new(StringComparer.OrdinalIgnoreCase);
        private readonly CancellationTokenSource _cts = new();
        private readonly object _loopGate = new();
        private Task? _loop;
        private int _nextId;
        private bool _disposed;

        public WatchService(GameRoot root) => _root = root ?? throw new ArgumentNullException(nameof(root));

        public WatchSeries Add(WatchDefinition definition)
        {
            string id = string.IsNullOrWhiteSpace(definition.Id)
                ? $"watch-{Interlocked.Increment(ref _nextId)}"
                : definition.Id.Trim();

            if (!_watches.TryAdd(id, new WatchSeries(definition with { Id = id })))
                throw new InvalidOperationException($"a watch named '{id}' already exists");

            EnsureLoop();
            return _watches[id];
        }

        public bool Remove(string id) => _watches.TryRemove(id, out _);

        public WatchSeries? Get(string id)
            => _watches.TryGetValue(id, out var series) ? series : null;

        public IReadOnlyList<WatchSeries> List()
            => _watches.Values.OrderBy(watch => watch.Definition.Id, StringComparer.OrdinalIgnoreCase).ToArray();

        private void EnsureLoop()
        {
            lock (_loopGate)
            {
                if (_loop is not null) return;
                _loop = Task.Run(LoopAsync);
            }
        }

        private async Task LoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    long now = Environment.TickCount64;
                    var due = _watches.Values.Where(watch => watch.IsDue(now)).ToArray();
                    if (due.Length > 0)
                    {
                        var snapshot = await _root.Introspection
                            .RequestSnapshotAsync(TimeSpan.FromSeconds(2))
                            .ConfigureAwait(false);

                        foreach (var watch in due)
                        {
                            var value = Extract(snapshot, watch.Definition);
                            watch.Add(now, new WatchSample(snapshot.Tick, snapshot.SimulationTime, value));
                        }
                    }
                }
                catch (TimeoutException) { }
                catch (OperationCanceledException) when (_cts.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    GameRoot.Log.Warning(ex, "MCP watch sampler failed");
                }

                try { await Task.Delay(25, _cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        private static SnapshotValue Extract(WorldSnapshot snapshot, WatchDefinition watch)
        {
            var element = snapshot.Elements.FirstOrDefault(e => e.Id == watch.ElementId);
            if (element is null) return SnapshotValue.Null;

            if (!string.IsNullOrWhiteSpace(watch.Path))
                return ExtractPath(element, watch.Path);

            if (string.IsNullOrWhiteSpace(watch.ComponentType)
                || string.IsNullOrWhiteSpace(watch.Property))
            {
                return SnapshotValue.Null;
            }

            var component = element.Components.FirstOrDefault(c =>
                string.Equals(c.Type, watch.ComponentType, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.FullType, watch.ComponentType, StringComparison.OrdinalIgnoreCase));

            return component is not null
                   && component.Properties.TryGetValue(watch.Property, out var value)
                ? value
                : SnapshotValue.Null;
        }

        private static SnapshotValue ExtractPath(ElementSnapshot element, string path)
        {
            var local = element.Local;
            var global = element.GlobalPosition;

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
                "globalposition.x" => SnapshotValue.FromFloat(global.X),
                "globalposition.y" => SnapshotValue.FromFloat(global.Y),
                "globalposition.z" => SnapshotValue.FromFloat(global.Z),
                "globalposition.length" => SnapshotValue.FromFloat(global.Length),
                _ => SnapshotValue.Null,
            };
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

