using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using V12.Core;
using V12.Core.Interfaces.Renderer;
using V12.Core.Introspection;

namespace V12.MCP.Probe
{
    /// <summary>
    /// Journal-backed tweak session. It can undo one command, revert every
    /// reversible command since the probe started, and export the commands that
    /// produced the current state.
    /// </summary>
    internal sealed class SessionService
    {
        private readonly GameRoot _root;
        private readonly long _startTick;
        private readonly HashSet<string> _undone = new(StringComparer.Ordinal);
        private readonly SemaphoreSlim _gate = new(1, 1);

        public SessionService(GameRoot root)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _startTick = root.SimulationTick;
        }

        public long StartTick => _startTick;

        public async Task<object> UndoAsync(string requestId, TimeSpan timeout)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var entry = FindEntry(requestId);
                if (entry is null)
                {
                    return new
                    {
                        requestId,
                        accepted = false,
                        error = "no journal entry for that request id",
                    };
                }

                if (!_root.Introspection.TryGetReceipt(requestId, out var receipt))
                {
                    return new
                    {
                        requestId,
                        accepted = false,
                        error = "the receipt has expired; the journal remains but the previous value is gone",
                    };
                }

                var inverse = BuildInverse(entry.Value, receipt);
                if (inverse is null)
                {
                    return new
                    {
                        requestId,
                        accepted = false,
                        error = $"undo is not supported for {entry.Value.Op}",
                    };
                }

                var task = _root.Introspection.Enqueue(inverse);
                try
                {
                    var result = await task.WaitAsync(timeout).ConfigureAwait(false);
                    if (result.Accepted)
                    {
                        lock (_undone) _undone.Add(requestId);
                    }

                    return new
                    {
                        requestId,
                        accepted = result.Accepted,
                        error = result.Error,
                        undoRequestId = result.RequestId,
                        appliedTick = result.AppliedTick,
                    };
                }
                catch (TimeoutException)
                {
                    return new
                    {
                        requestId,
                        accepted = false,
                        error = "the undo command was queued but the simulation did not drain it in time",
                        undoRequestId = inverse.RequestId,
                    };
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<object> RevertAsync(long? sinceTick, TimeSpan timeout)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                long floor = Math.Max(_startTick, sinceTick ?? 0);
                var candidates = _root.Introspection.RecentJournal(SceneIntrospection.JournalHistory)
                    .Where(entry => entry.Accepted
                                    && entry.AppliedTick >= floor
                                    && !string.Equals(entry.Actor, "mcp-undo", StringComparison.Ordinal)
                                    && !IsUndone(entry.RequestId))
                    .Reverse()
                    .ToArray();

                var queued = new List<(string Original, SceneCommand Command, string? Skip)>();
                foreach (var entry in candidates)
                {
                    if (!_root.Introspection.TryGetReceipt(entry.RequestId, out var receipt))
                    {
                        queued.Add((entry.RequestId, null!, "receipt expired"));
                        continue;
                    }

                    var inverse = BuildInverse(entry, receipt);
                    if (inverse is null)
                    {
                        queued.Add((entry.RequestId, null!, $"unsupported op {entry.Op}"));
                        continue;
                    }

                    queued.Add((entry.RequestId, inverse, null));
                }

                var tasks = new List<Task<CommandReceipt>>();
                foreach (var item in queued)
                {
                    if (item.Command is not null)
                        tasks.Add(_root.Introspection.Enqueue(item.Command));
                }

                var results = new List<object>();
                if (tasks.Count > 0)
                {
                    try
                    {
                        var receipts = await Task.WhenAll(tasks).WaitAsync(timeout).ConfigureAwait(false);
                        int index = 0;
                        foreach (var item in queued)
                        {
                            if (item.Command is null)
                            {
                                results.Add(new { requestId = item.Original, accepted = false, error = item.Skip });
                                continue;
                            }

                            var receipt = receipts[index++];
                            if (receipt.Accepted)
                                lock (_undone) _undone.Add(item.Original);

                            results.Add(new
                            {
                                requestId = item.Original,
                                accepted = receipt.Accepted,
                                error = receipt.Error,
                                undoRequestId = receipt.RequestId,
                                appliedTick = receipt.AppliedTick,
                            });
                        }
                    }
                    catch (TimeoutException)
                    {
                        return new
                        {
                            accepted = false,
                            error = "the revert commands were queued but the simulation did not drain them in time",
                            queued = tasks.Count,
                        };
                    }
                }

                return new
                {
                    accepted = true,
                    sinceTick = floor,
                    reverted = results.Count(result => result.GetType().GetProperty("accepted")?.GetValue(result) is true),
                    commands = results,
                };
            }
            finally
            {
                _gate.Release();
            }
        }

        public object Export(long? sinceTick, IReadOnlyCollection<string>? requestIds)
        {
            long floor = Math.Max(_startTick, sinceTick ?? 0);
            var ids = requestIds is { Count: > 0 }
                ? new HashSet<string>(requestIds, StringComparer.Ordinal)
                : null;

            var commands = _root.Introspection.RecentJournal(SceneIntrospection.JournalHistory)
                .Where(entry => entry.AppliedTick >= floor)
                .Where(entry => ids is null || ids.Contains(entry.RequestId))
                .Where(entry => !string.Equals(entry.Actor, "mcp-undo", StringComparison.Ordinal))
                .Select(entry => new
                {
                    requestId = entry.RequestId,
                    op = entry.Op,
                    actor = entry.Actor,
                    appliedTick = entry.AppliedTick,
                    accepted = entry.Accepted,
                    error = entry.Error,
                    createdId = entry.CreatedId,
                    command = entry.Command,
                })
                .ToArray();

            return new
            {
                startTick = _startTick,
                sinceTick = floor,
                count = commands.Length,
                commands,
            };
        }

        private CommandJournalEntry? FindEntry(string requestId)
        {
            foreach (var entry in _root.Introspection.RecentJournal(SceneIntrospection.JournalHistory))
            {
                if (string.Equals(entry.RequestId, requestId, StringComparison.Ordinal))
                    return entry;
            }
            return null;
        }

        private bool IsUndone(string requestId)
        {
            lock (_undone) return _undone.Contains(requestId);
        }

        private static SceneCommand? BuildInverse(CommandJournalEntry entry, CommandReceipt receipt)
        {
            var original = entry.Command;

            SceneOp op;
            long targetId = original.TargetId;
            long componentId = original.ComponentId;
            string? componentType = original.ComponentType;
            SnapshotValue value = default;
            TRS? transform = null;

            switch (entry.Op)
            {
                case SceneOp.SetActive:
                    op = SceneOp.SetActive;
                    value = receipt.PreviousValue ?? SnapshotValue.Null;
                    break;

                case SceneOp.SetProperty:
                    op = SceneOp.SetProperty;
                    value = receipt.PreviousValue ?? SnapshotValue.Null;
                    break;

                case SceneOp.SetTransform:
                    if (receipt.PreviousTransform is null) return null;
                    op = SceneOp.SetTransform;
                    transform = receipt.PreviousTransform;
                    break;

                case SceneOp.Spawn:
                    if (receipt.CreatedId is not { } created) return null;
                    op = SceneOp.Despawn;
                    targetId = created;
                    break;

                case SceneOp.AttachComponent:
                    if (receipt.CreatedId is not { } component) return null;
                    op = SceneOp.DetachComponent;
                    componentId = component;
                    componentType = null;
                    break;

                default:
                    return null;
            }

            return new SceneCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Op = op,
                WorldId = original.WorldId,
                TargetId = targetId,
                ComponentId = componentId,
                ComponentType = componentType,
                Property = original.Property,
                Value = value,
                Transform = transform,
                Actor = "mcp-undo",
            };
        }
    }
}
