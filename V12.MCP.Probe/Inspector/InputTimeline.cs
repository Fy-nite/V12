using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using V12.Core;
using V12.Core.Input;

namespace V12.MCP.Probe
{
    internal sealed class InputTimeline : IInputHandler, IDisposable
    {
        public const int Capacity = 2000;

        private readonly GameRoot _root;
        private readonly InputService? _input;
        private readonly ConcurrentQueue<InputTimelineEntry> _entries = new();
        private bool _disposed;

        public InputTimeline(GameRoot root, InputService? input)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _input = input;
            _input?.RegisterHandler(this);
        }

        public void OnInputEvent(InputEvent evt)
        {
            if (evt is null) return;

            string? source = null;
            if (evt.Meta is not null && evt.Meta.TryGetValue("source", out var value))
                source = value?.ToString();

            _entries.Enqueue(new InputTimelineEntry(
                _root.SimulationTick,
                _root.SimulationTime,
                evt.Timestamp,
                evt.Type.ToString(),
                string.IsNullOrEmpty(evt.Name) ? null : evt.Name,
                evt.Key?.ToString(),
                evt.PadButton?.ToString(),
                evt.PadAxis?.ToString(),
                evt.Value,
                evt.IsPressed,
                evt.Device,
                source));

            while (_entries.Count > Capacity && _entries.TryDequeue(out _)) { }
        }

        public IReadOnlyList<InputTimelineEntry> Recent(
            int take,
            long sinceTick = 0,
            float deadzone = 0.2f,
            bool includeRaw = false)
        {
            int limit = Math.Clamp(take, 1, Capacity);
            var source = _entries.Where(entry => entry.Tick >= sinceTick);

            if (includeRaw)
                return source.TakeLast(limit).ToArray();

            var filtered = new List<InputTimelineEntry>();
            var lastAxis = new Dictionary<(int Device, string Axis), float>();

            foreach (var entry in source)
            {
                if (entry.PadAxis is not null)
                {
                    var key = (entry.Device, entry.PadAxis);
                    float previous = lastAxis.TryGetValue(key, out float last) ? last : 0f;
                    float value = entry.Value;

                    if (Math.Abs(value) < deadzone)
                    {
                        // Keep a single return-to-zero edge after real travel, but
                        // drop the constant small-value drift.
                        if (Math.Abs(previous) < deadzone)
                        {
                            lastAxis[key] = value;
                            continue;
                        }

                        lastAxis[key] = value;
                        filtered.Add(entry);
                        continue;
                    }

                    if (Math.Abs(value - previous) < 0.02f)
                    {
                        lastAxis[key] = value;
                        continue;
                    }

                    lastAxis[key] = value;
                }

                filtered.Add(entry);
            }

            return filtered.TakeLast(limit).ToArray();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _input?.UnregisterHandler(this);
        }
    }

    internal sealed record InputTimelineEntry(
        long Tick,
        double Time,
        double Timestamp,
        string Type,
        string? Name,
        string? Key,
        string? PadButton,
        string? PadAxis,
        float Value,
        bool IsPressed,
        int Device,
        string? Source);
}
