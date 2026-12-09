using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json.Serialization;
using V12.Core;
using V12.Core.Introspection;

namespace V12.MCP.Probe
{
    internal sealed record StoredSnapshot(
        string Name,
        DateTimeOffset CapturedAt,
        long Tick,
        WorldSnapshot Snapshot);

    internal sealed class SnapshotStore
    {
        public const int Capacity = 16;

        private readonly GameRoot _root;
        private readonly Dictionary<string, StoredSnapshot> _snapshots = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate = new();

        public SnapshotStore(GameRoot root) => _root = root ?? throw new ArgumentNullException(nameof(root));

        public async System.Threading.Tasks.Task<StoredSnapshot> CaptureAsync(string name, TimeSpan timeout)
        {
            var snapshot = await _root.Introspection.RequestSnapshotAsync(timeout).ConfigureAwait(false);
            var stored = new StoredSnapshot(name, DateTimeOffset.UtcNow, snapshot.Tick, snapshot);

            lock (_gate)
            {
                _snapshots[name] = stored;
                while (_snapshots.Count > Capacity)
                {
                    var oldest = _snapshots.Values.OrderBy(s => s.CapturedAt).First();
                    _snapshots.Remove(oldest.Name);
                }
            }

            return stored;
        }

        public StoredSnapshot? Get(string name)
        {
            lock (_gate)
                return _snapshots.TryGetValue(name, out var snapshot) ? snapshot : null;
        }

        public IReadOnlyList<StoredSnapshot> List()
        {
            lock (_gate)
                return _snapshots.Values.OrderBy(s => s.CapturedAt).ToArray();
        }

        public bool Remove(string name)
        {
            lock (_gate)
                return _snapshots.Remove(name);
        }
    }

    internal sealed record SceneElementRef(long Id, Guid WorldId, string? Name);

    internal sealed record SceneChange(
        string Path,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] object? From,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] object? To);

    internal sealed record SceneElementChange(
        long Id,
        Guid WorldId,
        string? Name,
        IReadOnlyList<SceneChange> Changes);

    internal sealed record SceneDiffResult(
        string From,
        string To,
        long FromTick,
        long ToTick,
        IReadOnlyList<SceneElementRef> Added,
        IReadOnlyList<SceneElementRef> Removed,
        IReadOnlyList<SceneElementChange> Changed);

    internal static class SceneDiff
    {
        public static SceneDiffResult Compare(StoredSnapshot from, StoredSnapshot to)
        {
            var fromElements = from.Snapshot.Elements.ToDictionary(ElementKey);
            var toElements = to.Snapshot.Elements.ToDictionary(ElementKey);

            var added = new List<SceneElementRef>();
            var removed = new List<SceneElementRef>();
            var changed = new List<SceneElementChange>();

            foreach (var pair in toElements)
            {
                if (fromElements.ContainsKey(pair.Key)) continue;
                added.Add(new SceneElementRef(pair.Value.Id, pair.Value.WorldId, pair.Value.Name));
            }

            foreach (var pair in fromElements)
            {
                if (toElements.ContainsKey(pair.Key)) continue;
                removed.Add(new SceneElementRef(pair.Value.Id, pair.Value.WorldId, pair.Value.Name));
            }

            foreach (var pair in fromElements)
            {
                if (!toElements.TryGetValue(pair.Key, out var after)) continue;
                var changes = CompareElement(pair.Value, after);
                if (changes.Count == 0) continue;
                changed.Add(new SceneElementChange(after.Id, after.WorldId, after.Name, changes));
            }

            return new SceneDiffResult(
                from.Name,
                to.Name,
                from.Tick,
                to.Tick,
                added,
                removed,
                changed);
        }

        private static (Guid WorldId, long Id) ElementKey(ElementSnapshot element)
            => (element.WorldId, element.Id);

        private static List<SceneChange> CompareElement(ElementSnapshot before, ElementSnapshot after)
        {
            var changes = new List<SceneChange>();

            if (!string.Equals(before.Name, after.Name, StringComparison.Ordinal))
                changes.Add(new SceneChange("name", before.Name, after.Name));

            if (!string.Equals(before.Description, after.Description, StringComparison.Ordinal))
                changes.Add(new SceneChange("description", before.Description, after.Description));

            if (before.Uid != after.Uid)
                changes.Add(new SceneChange("uid", before.Uid, after.Uid));

            if (before.Active != after.Active)
                changes.Add(new SceneChange("active", before.Active, after.Active));

            if (before.ParentId != after.ParentId)
                changes.Add(new SceneChange("parentId", before.ParentId, after.ParentId));

            if (before.Depth != after.Depth)
                changes.Add(new SceneChange("depth", before.Depth, after.Depth));

            CompareVector(changes, "local.position", before.Local.Position, after.Local.Position);
            CompareQuaternion(changes, "local.rotation", before.Local.Rotation, after.Local.Rotation);
            CompareVector(changes, "local.scale", before.Local.Scale, after.Local.Scale);

            CompareComponents(changes, before.Components, after.Components);
            return changes;
        }

        private static void CompareVector(
            List<SceneChange> changes,
            string path,
            Vector3 before,
            Vector3 after)
        {
            if (Vector3.DistanceSquared(before, after) <= 1e-10f) return;
            changes.Add(new SceneChange(path, before, after));
        }

        private static void CompareQuaternion(
            List<SceneChange> changes,
            string path,
            Quaternion before,
            Quaternion after)
        {
            float dot = MathF.Abs(Quaternion.Dot(before, after));
            if (dot >= 1f - 1e-6f) return;
            changes.Add(new SceneChange(path, before, after));
        }

        private static void CompareComponents(
            List<SceneChange> changes,
            IReadOnlyList<ComponentSnapshot> before,
            IReadOnlyList<ComponentSnapshot> after)
        {
            var beforeByKey = before.ToDictionary(ComponentKey);
            var afterByKey = after.ToDictionary(ComponentKey);
            var typeCounts = before.Concat(after)
                .GroupBy(c => c.Type, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(c => c.Id).Distinct().Count(), StringComparer.OrdinalIgnoreCase);

            foreach (var pair in afterByKey)
            {
                if (beforeByKey.ContainsKey(pair.Key)) continue;
                changes.Add(new SceneChange(
                    $"components/{ComponentPath(pair.Value, typeCounts)}",
                    null,
                    ComponentShape(pair.Value)));
            }

            foreach (var pair in beforeByKey)
            {
                if (afterByKey.ContainsKey(pair.Key)) continue;
                changes.Add(new SceneChange(
                    $"components/{ComponentPath(pair.Value, typeCounts)}",
                    ComponentShape(pair.Value),
                    null));
            }

            foreach (var pair in beforeByKey)
            {
                if (!afterByKey.TryGetValue(pair.Key, out var afterComponent)) continue;
                var path = $"components/{ComponentPath(afterComponent, typeCounts)}";

                foreach (var property in afterComponent.Properties)
                {
                    if (!pair.Value.Properties.TryGetValue(property.Key, out var oldValue))
                    {
                        changes.Add(new SceneChange($"{path}/{property.Key}", null, property.Value));
                        continue;
                    }

                    if (!SnapshotEquals(oldValue, property.Value))
                        changes.Add(new SceneChange($"{path}/{property.Key}", oldValue, property.Value));
                }

                foreach (var property in pair.Value.Properties)
                {
                    if (afterComponent.Properties.ContainsKey(property.Key)) continue;
                    changes.Add(new SceneChange($"{path}/{property.Key}", property.Value, null));
                }
            }
        }

        private static (string Type, long Id) ComponentKey(ComponentSnapshot component)
            => (component.Type, component.Id);

        private static string ComponentPath(
            ComponentSnapshot component,
            IReadOnlyDictionary<string, int> typeCounts)
            => typeCounts.TryGetValue(component.Type, out int count) && count > 1
                ? $"{component.Type}#{component.Id}"
                : component.Type;

        private static object ComponentShape(ComponentSnapshot component) => new
        {
            id = component.Id,
            type = component.Type,
            name = component.Name,
            active = component.Active,
            persistent = component.IsPersistent,
            properties = component.Properties,
        };

        private static bool SnapshotEquals(SnapshotValue a, SnapshotValue b)
        {
            if (a.Kind != b.Kind) return false;

            return a.Kind switch
            {
                SnapshotKind.Null => true,
                SnapshotKind.Bool => a.Flag == b.Flag,
                SnapshotKind.Integer => a.Number == b.Number,
                SnapshotKind.Float => Math.Abs(a.Number - b.Number) < 1e-6,
                SnapshotKind.Text => string.Equals(a.Text, b.Text, StringComparison.Ordinal),
                SnapshotKind.Vector3 => Vector3.DistanceSquared(a.Vector, b.Vector) < 1e-10f,
                SnapshotKind.Quaternion => MathF.Abs(Quaternion.Dot(a.Rotation, b.Rotation)) >= 1f - 1e-6f,
                SnapshotKind.Color => a.Number == b.Number,
                SnapshotKind.Reference => a.Number == b.Number &&
                                            string.Equals(a.Text, b.Text, StringComparison.Ordinal),
                SnapshotKind.List => a.Number == b.Number,
                _ => false,
            };
        }
    }
}
