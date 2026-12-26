using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Skeletal.Components;

namespace V12.Avatar.Components
{
    /// <summary>
    /// Procedural motion for rig-less avatars: block parts with no armature
    /// still walk. The component measures the avatar element's own travel
    /// (distance-driven, so feet never cycle in place), advances one gait
    /// phase, and offsets each part's static placement - shoes step,
    /// hands swing against the same-side shoe, the head and chest bob,
    /// lean into speed and bank into turns. At a standstill it settles
    /// into a quiet idle (breathing, slight head sway) instead of freezing
    /// mid-stride.
    ///
    /// It writes the attachments' static placement before they tick, so
    /// the part attachment stays the single writer of part transforms.
    /// When a <see cref="SkeletalManagerComponent"/> is present the bone
    /// path owns the pose instead (see
    /// <c>SkeletalProceduralLocomotionComponent</c>) and this component
    /// stands down and restores the placements it touched.
    /// </summary>
    /// <remarks>
    /// Presentation only, like the part attachment: the parts tree is
    /// rebuilt locally on every peer from the replicated avatar transform,
    /// so this runs everywhere and never touches replicated state.
    /// </remarks>
    [ComponentEntry("AVATAR", "Avatar Procedural Animation", SingleInstance = true, SortOrder = 22, Icon = "person-walking")]
    public sealed class AvatarProceduralAnimationComponent : ComponentBase, IFloatingOriginAware
    {
        public AvatarProceduralAnimationComponent()
        {
            SimulationScope = ComponentSimulationScope.Everywhere;
        }

        private sealed class CacheEntry
        {
            public AvatarPartAttachmentComponent Attachment = null!;
            public AvatarSlot Slot;
            public Vector3 BasePosition;
            public Vector3 BaseRotationDegrees;
        }

        private readonly Dictionary<IWorldElement, CacheEntry> _cache = new();

        private Vector3 _previousPosition;
        private Quaternion _previousRotation;
        private bool _hasPrevious;
        private float _speed;
        private float _turnRate;
        private float _phaseCycles;
        private float _time;

        public override string Name => "Avatar Procedural Animation";
        public override string Description => "Procedural walk/idle motion for rig-less avatar parts";

        /// <summary>Speed the walk cycle is tuned for, in metres per second.</summary>
        public float WalkSpeed { get; set; } = 1.4f;

        /// <summary>Speed the run cycle is tuned for, in metres per second.</summary>
        public float RunSpeed { get; set; } = 4.2f;

        /// <summary>Seconds per full gait cycle (both feet) at walk speed.</summary>
        public float WalkCycleTime { get; set; } = 1.0f;

        /// <inheritdoc cref="WalkCycleTime"/>
        public float RunCycleTime { get; set; } = 0.62f;

        /// <summary>Exponential speed/turn smoothing per second.</summary>
        public float SpeedSmoothing { get; set; } = 14f;

        /// <summary>How far the hands swing fore-aft at full stride, degrees.</summary>
        public float ArmSwingDegrees { get; set; } = 28f;

        /// <summary>Shoe lift at mid-swing, metres.</summary>
        public float StepHeight { get; set; } = 0.06f;

        /// <summary>Fore-aft shoe travel amplitude at full stride, metres.</summary>
        public float ShoeSwing { get; set; } = 0.13f;

        /// <summary>Body bob depth over a stride, metres.</summary>
        public float BobHeight { get; set; } = 0.03f;

        /// <summary>Forward torso/head lean at walk speed, degrees.</summary>
        public float WalkLeanDegrees { get; set; } = 3f;

        /// <inheritdoc cref="WalkLeanDegrees"/>
        public float RunLeanDegrees { get; set; } = 10f;

        /// <summary>Roll into a turn, degrees per radian per second of turn rate.</summary>
        public float BankDegrees { get; set; } = 6f;

        /// <summary>Idle breathing/sway strength at a standstill, 0..1.</summary>
        public float IdleAmount { get; set; } = 1f;

        /// <summary>Current smoothed planar speed, for debugging and tuning.</summary>
        public float Speed => _speed;

        /// <summary>Current gait phase in cycles (unwrapped), for debugging.</summary>
        public float PhaseCycles => _phaseCycles;

        /// <summary>
        /// Keep the cached previous world pose in the new bubble frame after a
        /// floating-origin rebase, so the avatar does not read the shift as one
        /// huge step (which would spike speed and the gait phase).
        /// </summary>
        public void OnOriginShift(Vector3 delta)
        {
            if (_hasPrevious)
                _previousPosition -= delta;
        }

        public override void OnDetach(IWorldElement worldElement)
        {
            Restore();
            _hasPrevious = false;
            _speed = 0f;
            _turnRate = 0f;
            _phaseCycles = 0f;
            base.OnDetach(worldElement);
        }

        public override void Update(float deltaTime)
        {
            var owner = Owner;
            if (owner is null) return;

            _time += deltaTime;

            // A skeletal rig owns the pose through the bone path; restore
            // anything we touched and stay out of the way.
            if (HasSkeletalManager(owner))
            {
                if (_cache.Count > 0) Restore();
                _hasPrevious = false;
                return;
            }

            var avatar = owner.GetComponent<AvatarComponent>()
                         ?? owner.Parent?.GetComponent<AvatarComponent>();
            if (avatar is null) return;

            Measure(owner, deltaTime);
            Apply(avatar);
        }

        private static bool HasSkeletalManager(IWorldElement owner)
            => owner.GetComponent<SkeletalManagerComponent>() is not null
               || owner.Parent?.GetComponent<SkeletalManagerComponent>() is not null;

        /// <summary>
        /// Speed, turn rate and gait phase from the avatar's own world
        /// travel. Deltas are taken in the avatar's previous local frame,
        /// so gravity-aligned walkers on a planet measure forward travel
        /// correctly whatever way is down. Phase advances by signed
        /// forward distance: backpedalling runs the cycle backwards.
        /// </summary>
        private void Measure(IWorldElement owner, float deltaTime)
        {
            if (!Matrix4x4.Decompose(owner.WorldTransform, out _, out Quaternion rotation, out Vector3 position))
                return;

            if (_hasPrevious && deltaTime > 1e-5f)
            {
                Vector3 delta = position - _previousPosition;

                // A teleport or a long hitch would read as a huge speed
                // spike for one frame; skip the measurement instead.
                if (delta.Length() <= 1.5f)
                {
                    Vector3 local = Vector3.Transform(delta, Quaternion.Inverse(_previousRotation));
                    float planar = MathF.Sqrt(local.X * local.X + local.Z * local.Z);
                    float rawSpeed = planar / deltaTime;

                    float runBlend = RunBlend(_speed);
                    float cycleDistance = Math.Max(0.05f,
                        Lerp(WalkSpeed * WalkCycleTime, RunSpeed * RunCycleTime, runBlend));
                    _phaseCycles += -local.Z / cycleDistance;

                    Vector3 previousForward = Vector3.Transform(-Vector3.UnitZ, _previousRotation);
                    Vector3 forward = Vector3.Transform(-Vector3.UnitZ, rotation);
                    Vector3 up = Vector3.Transform(Vector3.UnitY, rotation);
                    float turnAngle = MathF.Atan2(
                        Vector3.Dot(Vector3.Cross(previousForward, forward), up),
                        Vector3.Dot(previousForward, forward));

                    float k = 1f - MathF.Exp(-Math.Max(0f, SpeedSmoothing) * deltaTime);
                    _speed += (rawSpeed - _speed) * k;
                    _turnRate += (turnAngle / deltaTime - _turnRate) * k;
                }
                else
                {
                    _speed = 0f;
                    _turnRate = 0f;
                }
            }

            _previousPosition = position;
            _previousRotation = rotation;
            _hasPrevious = true;
        }

        private void Apply(AvatarComponent avatar)
        {
            var live = new HashSet<IWorldElement>(avatar.Parts);

            // Parts are rebuilt wholesale on a definition change; drop
            // entries for elements that no longer exist.
            List<IWorldElement>? stale = null;
            foreach (var element in _cache.Keys)
                if (!live.Contains(element))
                    (stale ??= new List<IWorldElement>()).Add(element);
            if (stale is not null)
                foreach (var element in stale)
                    _cache.Remove(element);

            float theta = MathF.Tau * _phaseCycles;
            float move = SmoothStep(0.12f, Math.Max(0.4f, WalkSpeed * 0.75f), _speed);
            float idle = Math.Clamp(IdleAmount, 0f, 1f) * (1f - move);
            float runBlend = RunBlend(_speed);
            float lean = Lerp(WalkLeanDegrees, RunLeanDegrees, runBlend) * move;
            float bank = Math.Clamp(_turnRate, -1.5f, 1.5f) * BankDegrees * (0.35f + 0.65f * move);
            float bob = -BobHeight * (0.5f - 0.5f * MathF.Cos(2f * theta)) * move;
            float breathe = MathF.Sin(_time * MathF.Tau * 0.22f) * idle;

            foreach (var part in avatar.Parts)
            {
                if (!_cache.TryGetValue(part, out var entry))
                {
                    if (part.GetComponent<AvatarPartAttachmentComponent>() is not { } attachment
                        || !attachment.UseStaticPlacement)
                        continue;

                    entry = new CacheEntry
                    {
                        Attachment = attachment,
                        Slot = AvatarFirstPersonViewComponent.TryGetSlot(part, out var slot)
                            ? slot
                            : AvatarSlot.Optional,
                        BasePosition = attachment.StaticPosition,
                        BaseRotationDegrees = attachment.StaticRotationDegrees,
                    };
                    _cache[part] = entry;
                }

                Vector3 pos = entry.BasePosition;
                Vector3 rot = entry.BaseRotationDegrees;

                switch (entry.Slot)
                {
                    case AvatarSlot.HandLeft:
                        // Pitch past the hanging 180 swings the fingers
                        // forward. Left hand peaks with the RIGHT shoe
                        // (sin(theta+pi) = -sin(theta)): arms counter-swing.
                        rot.X += -MathF.Sin(theta) * ArmSwingDegrees * move;
                        rot.Z += bank * 0.5f;
                        pos.Y += bob * 0.6f;
                        break;

                    case AvatarSlot.HandRight:
                        rot.X += MathF.Sin(theta) * ArmSwingDegrees * move;
                        rot.Z += bank * 0.5f;
                        pos.Y += bob * 0.6f;
                        break;

                    case AvatarSlot.ShoeLeft:
                        pos.Z += -MathF.Sin(theta) * ShoeSwing * move;
                        pos.Y += Math.Max(0f, MathF.Cos(theta)) * StepHeight * move;
                        break;

                    case AvatarSlot.ShoeRight:
                        pos.Z += MathF.Sin(theta) * ShoeSwing * move;
                        pos.Y += Math.Max(0f, -MathF.Cos(theta)) * StepHeight * move;
                        break;

                    case AvatarSlot.Head:
                    case AvatarSlot.Face:
                    case AvatarSlot.Headwear:
                        // Yaw-180 base: positive pitch leans toward -Z (forward).
                        pos.Y += bob + breathe * 0.004f;
                        rot.X += lean;
                        rot.Z += bank + MathF.Sin(_time * 0.6f) * 1.2f * idle;
                        rot.Y += MathF.Sin(_time * 0.43f) * 4f * idle;
                        break;

                    case AvatarSlot.Top:
                        pos.Y += bob * 0.9f + breathe * 0.006f;
                        rot.X += lean * 0.7f;
                        rot.Z += bank * 0.7f;
                        break;

                    case AvatarSlot.Body:
                    case AvatarSlot.Bottom:
                        pos.Y += bob * 0.45f;
                        pos.X += MathF.Sin(theta) * 0.018f * move;
                        rot.X += lean * 0.35f;
                        rot.Y += MathF.Sin(theta) * 4f * move;
                        rot.Z += bank * 0.4f;
                        break;

                    default:
                        pos.Y += bob * 0.5f;
                        rot.X += lean * 0.5f;
                        rot.Z += bank * 0.5f;
                        break;
                }

                entry.Attachment.StaticPosition = pos;
                entry.Attachment.StaticRotationDegrees = rot;
            }
        }

        private void Restore()
        {
            foreach (var entry in _cache.Values)
            {
                entry.Attachment.StaticPosition = entry.BasePosition;
                entry.Attachment.StaticRotationDegrees = entry.BaseRotationDegrees;
            }
            _cache.Clear();
        }

        private float RunBlend(float speed) => SmoothStep(WalkSpeed, RunSpeed, speed);

        private static float SmoothStep(float from, float to, float value)
        {
            if (to <= from) return value >= to ? 1f : 0f;
            float t = Math.Clamp((value - from) / (to - from), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);

        public override IWorldElement BuildUI() => new Element();
    }
}
