using System;
using System.Collections.Generic;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace V12.Avatar.Components
{
    /// <summary>
    /// Keeps the local player's own head-family avatar parts out of their
    /// first-person camera views, while every other view (a mirror, picture in
    /// picture, another player's screen) keeps drawing them.
    ///
    /// It works through <see cref="RenderFilterComponent.ExcludedViewIds"/> on
    /// the part subtrees instead of deactivating anything, so hands, held items
    /// and the rest of the body are untouched: only the configured slots are
    /// targeted.
    ///
    /// Attach it to the avatar element that carries <see cref="AvatarComponent"/>
    /// (or to an ancestor of it). Every peer runs it, but only the peer
    /// simulating the avatar applies it.
    /// </summary>
    [ComponentEntry("AVATAR", "Avatar First Person", SingleInstance = true, SortOrder = 30, Icon = "eye-slash")]
    public sealed class AvatarFirstPersonViewComponent : ComponentBase
    {
        private readonly HashSet<long> _views = new();
        private readonly HashSet<IWorldElement> _wanted = new();
        private readonly HashSet<IWorldElement> _wantedParts = new();
        private readonly Dictionary<IWorldElement, HashSet<long>> _applied = new();
        private readonly HashSet<IWorldElement> _createdFilters = new();
        private readonly Dictionary<IWorldElement, bool> _deactivated = new();
        private readonly HashSet<World> _visitedWorlds = new();
        private readonly HashSet<IWorldElement> _xrWanted = new();
        private readonly List<IWorldElement> _elementScratch = new();
        private readonly List<long> _viewScratch = new();
        private HashSet<AvatarSlot> _cachedSlots = new();
        private string _cachedSlotsText = "";

        public AvatarFirstPersonViewComponent()
        {
            // Presentation only: every peer runs it so each local viewer can
            // decide what its own views hide. Ownership is checked in Update.
            SimulationScope = ComponentSimulationScope.Everywhere;
        }

        public override string Name => "Avatar First Person";
        public override string Description => "Hides chosen avatar slots from the local first-person view";

        /// <summary>Turn the override off without removing the component.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Slot names hidden from first-person views. The default is
        /// the head family; hands and held items are never targeted.</summary>
        public string HiddenSlots { get; set; } = "Head,Face,Headwear";

        /// <summary>Explicit view element ids, separated by commas. Empty
        /// resolves the local player's first-person views automatically.</summary>
        public string ViewIds { get; set; } = "";

        /// <summary>Deactivate the hidden slots while an XR tracking service is
        /// registered: the headset camera owns that view, so per-view routing
        /// cannot reach it.</summary>
        public bool HideInXr { get; set; } = true;

        public override void Update(float deltaTime)
        {
            var owner = Owner;
            if (owner is null) return;

            var root = GameRoot.Instance;
            var world = root?.FindOwningWorld(owner);
            var session = world is null ? null : root!.FindWorldSession(world);

            if (!Enabled || (session is not null && !session.IsSimulatedLocallyInTree(owner)))
            {
                Restore();
                return;
            }

            CollectViews(root, world, session);
            CollectWanted(owner);
            ApplyViewExclusions();
            ApplyXrFallback(root);
        }

        public override void OnDetach(IWorldElement element)
        {
            Restore();
            base.OnDetach(element);
        }

        /// <summary>
        /// The slot a part host belongs to, from the
        /// <c>AvatarPart_{slot}_{partId}</c> name <see cref="AvatarAssembler"/>
        /// gives it. Works on any element, not just a live avatar.
        /// </summary>
        public static bool TryGetSlot(IWorldElement part, out AvatarSlot slot)
        {
            slot = default;
            string? name = part.Name;
            if (string.IsNullOrEmpty(name) ||
                !name.StartsWith(AvatarAssembler.PartPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int start = AvatarAssembler.PartPrefix.Length;
            int end = name.IndexOf('_', start);
            string token = end < 0 ? name[start..] : name[start..end];
            return Enum.TryParse(token, ignoreCase: true, out slot);
        }

        private void CollectViews(GameRoot? root, World? avatarWorld, WorldSession? session)
        {
            _views.Clear();

            // Explicit ids are trusted as-is; the producer drops ids with no view.
            if (TryParseViewIds(ViewIds)) return;
            if (root is null || avatarWorld is null) return;

            _visitedWorlds.Clear();
            foreach (var candidate in CandidateWorlds(root))
            {
                if (candidate is null || !_visitedWorlds.Add(candidate)) continue;
                CollectViewsFromWorld(candidate, root, avatarWorld, session);
            }
        }

        private static IEnumerable<World> CandidateWorlds(GameRoot root)
        {
            // The UI (and therefore the usual first-person view) lives in the
            // persistent world and targets the game world by id.
            yield return root.PersistentWorld;
            if (root.SelectedWorld is { } selected) yield return selected;
            foreach (var session in root.WorldSessions) yield return session.World;
        }

        private void CollectViewsFromWorld(
            World sourceWorld,
            GameRoot root,
            World avatarWorld,
            WorldSession? session)
        {
            void Walk(IWorldElement element)
            {
                if (element is null) return;

                if (element.GetComponent<RenderViewComponent>() is { IsActive: true } view)
                {
                    var targetWorld = view.WorldId == Guid.Empty
                        ? root.SelectedWorld
                        : FindWorld(root, view.WorldId);

                    if (targetWorld != null && targetWorld.Id == avatarWorld.Id)
                    {
                        long cameraId = view.CameraId != 0
                            ? view.CameraId
                            : FindCurrentCameraId(targetWorld);
                        var camera = cameraId == 0 ? null : targetWorld.FindElementById(cameraId);

                        if (camera?.GetComponent<CameraComponent>() is { IsCurrent: true } &&
                            (session is null || session.IsSimulatedLocallyInTree(camera)))
                        {
                            _views.Add(element.Id);
                        }
                    }
                }

                foreach (var child in element.Children)
                    Walk(child);
            }

            foreach (var element in sourceWorld.Root)
                Walk(element);
        }

        private static World? FindWorld(GameRoot root, Guid worldId)
        {
            if (worldId == Guid.Empty) return null;
            if (root.PersistentWorld.Id == worldId) return root.PersistentWorld;

            foreach (var session in root.WorldSessions)
                if (session.World.Id == worldId) return session.World;

            return null;
        }

        private static long FindCurrentCameraId(World world)
        {
            foreach (var element in world.Root)
            {
                long found = FindCurrentCameraId(element);
                if (found != 0) return found;
            }

            return 0;
        }

        private static long FindCurrentCameraId(IWorldElement element)
        {
            if (element.GetComponent<CameraComponent>() is { IsCurrent: true })
                return element.Id;

            foreach (var child in element.Children)
            {
                long found = FindCurrentCameraId(child);
                if (found != 0) return found;
            }

            return 0;
        }

        private void CollectWanted(IWorldElement owner)
        {
            _wanted.Clear();
            _wantedParts.Clear();

            var avatar = FindAvatar(owner);
            if (avatar is null) return;

            var slots = ParseSlots(HiddenSlots);
            if (slots.Count == 0) return;

            foreach (var part in avatar.Parts)
            {
                if (part is null) continue;
                if (!TryGetSlot(part, out var slot) || !slots.Contains(slot)) continue;

                _wantedParts.Add(part);
                CollectRenderableElements(part);
            }
        }

        private static AvatarComponent? FindAvatar(IWorldElement owner)
        {
            for (var current = owner; current is not null; current = current.Parent)
                if (current.GetComponent<AvatarComponent>() is { } avatar)
                    return avatar;

            return null;
        }

        private void CollectRenderableElements(IWorldElement element)
        {
            if (element.Components is { } components)
            {
                foreach (var component in components)
                {
                    if (component is IRenderable)
                    {
                        _wanted.Add(element);
                        break;
                    }
                }
            }

            foreach (var child in element.Children)
                CollectRenderableElements(child);
        }

        private HashSet<AvatarSlot> ParseSlots(string? text)
        {
            text ??= "";
            if (string.Equals(text, _cachedSlotsText, StringComparison.Ordinal))
                return _cachedSlots;

            _cachedSlotsText = text;
            _cachedSlots = new HashSet<AvatarSlot>();
            if (string.IsNullOrWhiteSpace(text)) return _cachedSlots;

            foreach (var token in text.Split(',', ';', ' ', '\n', '\r', '\t'))
            {
                if (Enum.TryParse<AvatarSlot>(token.Trim(), ignoreCase: true, out var slot))
                    _cachedSlots.Add(slot);
            }

            return _cachedSlots;
        }

        private bool TryParseViewIds(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;

            foreach (var token in text!.Split(',', ';', ' ', '\n', '\r', '\t'))
            {
                if (long.TryParse(token.Trim(), out long id) && id != 0)
                    _views.Add(id);
            }

            return true;
        }

        private void ApplyViewExclusions()
        {
            // Elements that stopped being targets: drop everything we added.
            _elementScratch.Clear();
            foreach (var pair in _applied)
                if (!_wanted.Contains(pair.Key))
                    _elementScratch.Add(pair.Key);

            foreach (var element in _elementScratch)
            {
                _viewScratch.Clear();
                _viewScratch.AddRange(_applied[element]);
                foreach (var viewId in _viewScratch)
                    RemoveExclusion(element, viewId);
                _applied.Remove(element);
                _createdFilters.Remove(element);
            }

            // Remaining elements: drop views that stopped qualifying.
            foreach (var pair in _applied)
            {
                _viewScratch.Clear();
                foreach (var viewId in pair.Value)
                    if (!_views.Contains(viewId))
                        _viewScratch.Add(viewId);

                foreach (var viewId in _viewScratch)
                {
                    RemoveExclusion(pair.Key, viewId);
                    pair.Value.Remove(viewId);
                }
            }

            // Add the current wanted set.
            foreach (var element in _wanted)
            {
                var filter = element.GetComponent<RenderFilterComponent>();
                if (filter is null)
                {
                    filter = new RenderFilterComponent();
                    element.AddComponent(filter);
                    _createdFilters.Add(element);
                }

                if (!_applied.TryGetValue(element, out var ids))
                    _applied[element] = ids = new HashSet<long>();

                foreach (var viewId in _views)
                {
                    if (filter.ExcludesView(viewId)) continue;
                    filter.ExcludedViewIds.Add(viewId);
                    ids.Add(viewId);
                }
            }
        }

        private void RemoveExclusion(IWorldElement element, long viewId)
        {
            var filter = element.GetComponent<RenderFilterComponent>();
            if (filter is null) return;

            filter.ExcludedViewIds.Remove(viewId);

            if (_createdFilters.Contains(element) && filter.IsDefaultRouting)
            {
                element.RemoveComponent(filter);
                _createdFilters.Remove(element);
            }
        }

        private void ApplyXrFallback(GameRoot? root)
        {
            bool xr = HideInXr && root?.Registry.Get("XRTrackingService") is not null;

            _xrWanted.Clear();
            if (xr)
            {
                foreach (var part in _wantedParts)
                    _xrWanted.Add(part);
            }

            _elementScratch.Clear();
            foreach (var pair in _deactivated)
                if (!_xrWanted.Contains(pair.Key))
                    _elementScratch.Add(pair.Key);

            foreach (var element in _elementScratch)
            {
                element.Active = _deactivated[element];
                _deactivated.Remove(element);
            }

            foreach (var part in _xrWanted)
            {
                if (_deactivated.ContainsKey(part)) continue;
                _deactivated[part] = part.Active;
                part.Active = false;
            }
        }

        private void Restore()
        {
            foreach (var pair in _applied)
            {
                _viewScratch.Clear();
                _viewScratch.AddRange(pair.Value);
                foreach (var viewId in _viewScratch)
                    RemoveExclusion(pair.Key, viewId);
            }

            _applied.Clear();
            _createdFilters.Clear();

            foreach (var pair in _deactivated)
                pair.Key.Active = pair.Value;
            _deactivated.Clear();

            _views.Clear();
            _wanted.Clear();
            _wantedParts.Clear();
        }

        public override IWorldElement BuildUI() => new Element();

        public override void BuildInspector(V12.Core.UI.IInspector inspector)
        {
            inspector.Section("Avatar First Person");
            inspector.Bool("Enabled", () => Enabled, v => Enabled = v);
            inspector.String("Hidden Slots", () => HiddenSlots, v => HiddenSlots = v ?? "");
            inspector.String("View Ids", () => ViewIds, v => ViewIds = v ?? "");
            inspector.Bool("Hide In XR", () => HideInXr, v => HideInXr = v);
        }
    }
}
