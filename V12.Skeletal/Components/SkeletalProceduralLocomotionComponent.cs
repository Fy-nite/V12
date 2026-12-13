using System;
using System.Collections.Generic;
using System.Numerics;
using MongoDB.Bson.Serialization.Attributes;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;

namespace V12.Skeletal.Components;

/// <summary>
/// Drives a humanoid rig entirely from procedural motion: no clips, no blend
/// tree. Walking, running, standing and stepping over uneven ground all come out
/// of one distance-driven gait, so there is nothing to author and no animation
/// asset to find.
///
/// <para>
/// The component measures the character's planar speed from its own world
/// movement and runs as the <see cref="SkeletalPoseStage.Procedural"/> stage, so
/// it lays out the body before any IK stage touches it. Feed it a rig with hips,
/// both legs and (optionally) spine and arms; or set <see cref="RigOverrides"/>
/// when the auto-matching does not find a bone.
/// </para>
///
/// <example>
/// <code>
/// var character = new Element("Character");
/// character.AddComponent(new SkeletalManagerComponent { AssetPath = "v12://Assets/CesiumMan.glb" });
/// character.AddComponent(new SkeletalProceduralLocomotionComponent
/// {
///     WalkSpeed = 1.4f,
///     RunSpeed = 4.0f,
/// });
/// </code>
/// </example>
/// </summary>
[ComponentEntry("GAMEPLAY", "Skeletal Procedural Locomotion", SingleInstance = true, SortOrder = 10, Icon = "person-walking")]
public sealed class SkeletalProceduralLocomotionComponent : ComponentBase
{
    private SkeletalManagerComponent? _manager;
    private SkeletonAsset? _boundAsset;
    private HumanoidRig? _rig;
    private bool _subscribed;
    private bool _warnedNoRig;
    private bool _groundCalibrated;
    private bool _loggedFirstPose;
    private int _framesWithoutManager;

    private readonly ProceduralGait _gait = new();
    private readonly SkeletalPoseSolver _pose = new();
    private readonly GaitSettings _settings = new();
    private GaitResult _lastResult;

    private float _planarSpeed;
    private float _turnRate;
    private Vector3 _previousPosition;
    private bool _hasPosition;
    private float _previousYaw;
    private bool _hasYaw;

    public override string Name => "Skeletal Procedural Locomotion";
    public override string Description => "Generates walking and running from a humanoid rig, with no clips";

    /// <summary>Explicit manager. When null it resolves on the element, parent or world.</summary>
    public SkeletalManagerComponent? Manager { get; set; }

    /// <summary>
    /// Optional bone mapping in <c>Role=Bone;Role=Bone</c> form, for a rig the
    /// alias table cannot read. Roles are <see cref="SkeletalBoneRole"/> names.
    /// Example: <c>LeftUpperLeg=thigh_l;LeftLowerLeg=shin_l;LeftFoot=foot_l</c>.
    /// </summary>
    public string? RigOverrides { get; set; }

    /// <summary>Speed the walk tuning targets, in metres per second.</summary>
    public float WalkSpeed { get; set; } = 1.4f;

    /// <summary>Speed the run tuning targets, in metres per second.</summary>
    public float RunSpeed { get; set; } = 4.2f;

    /// <summary>Seconds per full gait cycle at walk speed.</summary>
    public float WalkCycleTime { get; set; } = 1.0f;

    /// <inheritdoc cref="WalkCycleTime"/>
    public float RunCycleTime { get; set; } = 0.62f;

    /// <summary>Stance fraction of the cycle at walk speed. Above 0.5 is a walk.</summary>
    public float WalkDuty { get; set; } = 0.62f;

    /// <summary>Stance fraction at run speed. Below 0.5 gives a flight phase.</summary>
    public float RunDuty { get; set; } = 0.42f;

    /// <summary>Swing-foot lift as a fraction of leg length.</summary>
    public float StepHeight { get; set; } = 0.14f;

    /// <summary>Pelvis rise and fall as a fraction of leg length.</summary>
    public float HipBob { get; set; } = 0.035f;

    /// <summary>Sideways pelvis shift onto the stance leg, as a fraction of leg length.</summary>
    public float HipSway { get; set; } = 0.05f;

    /// <summary>How far the pelvis settles while moving, as a fraction of leg length.</summary>
    public float HipDrop { get; set; } = 0.03f;

    /// <summary>Pelvis yaw with the stride, in degrees.</summary>
    public float HipYawDegrees { get; set; } = 5f;

    /// <summary>Arm swing amplitude, in degrees.</summary>
    public float ArmSwingDegrees { get; set; } = 30f;

    /// <summary>Degrees the arms rotate down from the reference pose.</summary>
    public float ArmRestDownDegrees { get; set; } = 55f;

    /// <summary>Constant elbow bend, in degrees.</summary>
    public float ElbowBendDegrees { get; set; } = 14f;

    /// <summary>Forward torso lean at walk speed, in degrees.</summary>
    public float WalkLeanDegrees { get; set; } = 4f;

    /// <inheritdoc cref="WalkLeanDegrees"/>
    public float RunLeanDegrees { get; set; } = 12f;

    /// <summary>Longest leg extension allowed, as a fraction of segment length.</summary>
    public float MaxReachFraction { get; set; } = 0.97f;

    /// <summary>Exponential speed smoothing per second.</summary>
    public float SpeedSmoothing { get; set; } = 14f;

    /// <summary>Planar speed used instead of measuring world movement. Negative means measure.</summary>
    public float SpeedOverride { get; set; } = -1f;

    /// <summary>
    /// Downward probe length used to plant the feet on uneven ground, in metres.
    /// Zero disables probing and keeps the reference-pose floor.
    /// </summary>
    public float GroundProbeDistance { get; set; }

    /// <summary>Physics body to ignore when probing for ground (usually the character).</summary>
    [BsonIgnore]
    public IPhysicsBody? GroundIgnoreBody { get; set; }

    /// <summary>True when a biped rig was bound and the gait is driving it.</summary>
    public bool IsReady => _rig is not null && _manager?.Asset is not null;

    /// <summary>Current smoothed speed, from the last solve.</summary>
    public float Speed => _lastResult.Speed;

    /// <summary>Current gait phase in [0, 1).</summary>
    public float Phase => _lastResult.Phase;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        ResolveManager(worldElement);
        Bind();
        Subscribe();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_subscribed && _manager is not null)
            _manager.RemovePoseStage(OnPoseUpdated);

        _subscribed = false;
        _manager = null;
        _boundAsset = null;
        _rig = null;
        _gait.Reset();
        _hasPosition = false;
        _hasYaw = false;

        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        if (_manager is null || _manager.Animator is null)
        {
            ResolveManager(Owner);
            Subscribe();
        }

        if (_manager?.Animator is null)
        {
            _planarSpeed = 0f;

            // A character with no manager under it never poses. Say so once
            // instead of leaving a silent reference pose on screen.
            if (++_framesWithoutManager == 180)
            {
                GameRoot.Log?.Warning(
                    "[SkeletalLocomotion] '{Owner}' has had no SkeletalManagerComponent for 3 s; " +
                    "the pose stays at the reference pose.",
                    Owner?.Name ?? "(element)");
            }

            return;
        }

        _framesWithoutManager = 0;

        // A rig reload or a model swap invalidates the role map and the cached
        // limb lengths, so rebind before measuring against the new skeleton.
        if (!ReferenceEquals(_boundAsset, _manager.Asset))
            Bind();

        MeasureMovement(deltaTime);
    }

    /// <summary>Forces the rig role map to be rebuilt. Call after changing <see cref="RigOverrides"/>.</summary>
    public void Rebind()
    {
        _boundAsset = null;
        Bind();
    }

    private void ResolveManager(IWorldElement? owner)
    {
        if (_manager is not null && _manager.Animator is not null)
            return;

        _manager = Manager
                   ?? owner?.GetComponent<SkeletalManagerComponent>()
                   ?? owner?.Parent?.GetComponent<SkeletalManagerComponent>()
                   ?? FindManager(owner);

        if (_manager is null)
        {
            _manager = GameRoot.Instance?.SelectedWorld?
                .FindElementWithComponentRecursive<SkeletalManagerComponent>()?
                .GetComponent<SkeletalManagerComponent>();
        }
    }

    /// <summary>
    /// Depth-first search of the owner's subtree. The importer puts the manager
    /// on a child of the authored slot, and a world can hold more than one
    /// character, so the world-wide lookup is only a last resort.
    /// </summary>
    private static SkeletalManagerComponent? FindManager(IWorldElement? owner)
    {
        if (owner is null)
            return null;

        var stack = new Stack<IWorldElement>();
        for (int i = owner.Children.Count - 1; i >= 0; i--)
            stack.Push(owner.Children[i]);

        while (stack.Count > 0)
        {
            IWorldElement element = stack.Pop();
            if (element.GetComponent<SkeletalManagerComponent>() is { } manager)
                return manager;

            for (int i = element.Children.Count - 1; i >= 0; i--)
                stack.Push(element.Children[i]);
        }

        return null;
    }

    private void Subscribe()
    {
        if (_subscribed || _manager is null)
            return;

        _manager.AddPoseStage(SkeletalPoseStage.Procedural, OnPoseUpdated);
        _subscribed = true;
    }

    private void Bind()
    {
        _rig = null;
        _gait.Reset();
        _hasPosition = false;
        _hasYaw = false;
        _warnedNoRig = false;
        _groundCalibrated = false;

        if (_manager?.Asset is null)
            return;

        _boundAsset = _manager.Asset;

        Dictionary<SkeletalBoneRole, string>? overrides = ParseOverrides(RigOverrides);
        if (HumanoidRig.TryCreate(_manager.Asset, overrides, out HumanoidRig rig, out string? error))
        {
            _rig = rig;
            GameRoot.Log?.Information(
                "[SkeletalLocomotion] Bound '{Asset}': hips '{Hips}', legs {LegLength:F2} m, arms {Arms}, spine {Spine}, ground {Ground:F2}.",
                _manager.Asset.SourcePath ?? "(asset)",
                BoneName(rig, SkeletalBoneRole.Hips),
                MathF.Min(rig.LeftThighLength + rig.LeftShinLength, rig.RightThighLength + rig.RightShinLength),
                rig.HasArms,
                rig.HasSpine,
                rig.GroundHeight);
            return;
        }

        if (!_warnedNoRig)
        {
            GameRoot.Log?.Warning("[SkeletalLocomotion] {Error}", error);
            _warnedNoRig = true;
        }
    }

    private static string BoneName(HumanoidRig rig, SkeletalBoneRole role)
    {
        int index = rig.Bone(role);
        return index >= 0 && index < rig.BoneNames.Length ? rig.BoneNames[index] : "?";
    }

    private void MeasureMovement(float deltaTime)
    {
        IWorldElement? owner = _manager?.Owner ?? Owner;
        if (owner is null)
        {
            _planarSpeed = 0f;
            return;
        }

        Matrix4x4 world = owner.WorldTransform;
        Vector3 position = world.Translation;

        if (SpeedOverride >= 0f)
        {
            _planarSpeed = SpeedOverride;
        }
        else if (_hasPosition && deltaTime > 1e-5f)
        {
            Vector3 delta = position - _previousPosition;
            _planarSpeed = new Vector2(delta.X, delta.Z).Length() / deltaTime;
        }
        else
        {
            _planarSpeed = 0f;
        }

        _previousPosition = position;
        _hasPosition = true;

        Vector3 forward = _rig?.Forward ?? Vector3.UnitZ;
        Vector3 worldForward = Vector3.TransformNormal(forward, world);
        worldForward.Y = 0f;
        float yaw = worldForward.LengthSquared() > 1e-8f
            ? MathF.Atan2(worldForward.X, worldForward.Z)
            : 0f;

        if (_hasYaw && deltaTime > 1e-5f)
        {
            float delta = yaw - _previousYaw;
            while (delta > MathF.PI) delta -= MathF.Tau;
            while (delta < -MathF.PI) delta += MathF.Tau;
            _turnRate = delta / deltaTime;
        }
        else
        {
            _turnRate = 0f;
        }

        _previousYaw = yaw;
        _hasYaw = true;
    }

    private void OnPoseUpdated(SkeletalManagerComponent manager)
    {
        if (!ReferenceEquals(manager, _manager) || _rig is null)
            return;

        Matrix4x4[] locals = manager.BoneLocals;
        int[] parents = manager.BoneParents;
        if (locals.Length == 0 || parents.Length != locals.Length)
            return;

        CaptureSettings();

        var input = new GaitInput
        {
            DeltaTime = manager.LastDeltaTime,
            PlanarSpeed = _planarSpeed,
            TurnRate = _turnRate,
        };

        SampleGround(manager, _rig, ref input);

        _lastResult = _gait.Solve(_pose, locals, _rig, _settings, input);

        if (!_loggedFirstPose)
        {
            GameRoot.Log?.Information(
                "[SkeletalLocomotion] Pose stage active: {Bones} bones, stride {Stride:F2} m.",
                locals.Length,
                _lastResult.Stride);
            _loggedFirstPose = true;
        }
    }

    private void CaptureSettings()
    {
        _settings.WalkSpeed = WalkSpeed;
        _settings.RunSpeed = RunSpeed;
        _settings.WalkCycleTime = WalkCycleTime;
        _settings.RunCycleTime = RunCycleTime;
        _settings.WalkDuty = WalkDuty;
        _settings.RunDuty = RunDuty;
        _settings.StepHeight = StepHeight;
        _settings.HipBob = HipBob;
        _settings.HipSway = HipSway;
        _settings.HipDrop = HipDrop;
        _settings.HipYawDegrees = HipYawDegrees;
        _settings.ArmSwingDegrees = ArmSwingDegrees;
        _settings.ArmRestDownDegrees = ArmRestDownDegrees;
        _settings.ElbowBendDegrees = ElbowBendDegrees;
        _settings.WalkLeanDegrees = WalkLeanDegrees;
        _settings.RunLeanDegrees = RunLeanDegrees;
        _settings.MaxReachFraction = MaxReachFraction;
        _settings.SpeedSmoothing = SpeedSmoothing;
    }

    private void SampleGround(
        SkeletalManagerComponent manager,
        HumanoidRig rig,
        ref GaitInput input)
    {
        IPhysicsBackend? physics = GameRoot.Instance?.PhysicsBackend;
        if (GroundProbeDistance <= 0f || physics is null || manager.Owner is not { } owner)
            return;

        Matrix4x4 world = owner.WorldTransform;
        if (!Matrix4x4.Invert(world, out Matrix4x4 inverse))
            return;

        input.HasLeftGround = TryProbe(physics, world, inverse, rig.Up, rig.LeftAnkleRest, out float leftGround);
        input.HasRightGround = TryProbe(physics, world, inverse, rig.Up, rig.RightAnkleRest, out float rightGround);
        input.LeftGroundHeight = leftGround;
        input.RightGroundHeight = rightGround;

        // The reference pose puts the feet at the joint heights, but the mesh
        // sole sits below the ankle. Use the first ground hit as the true floor,
        // so later probes are all relative to it instead of to a guessed offset.
        if (!_groundCalibrated && (input.HasLeftGround || input.HasRightGround))
        {
            float floor = input.HasLeftGround && input.HasRightGround
                ? (leftGround + rightGround) * 0.5f
                : input.HasLeftGround ? leftGround : rightGround;

            rig.SetGroundHeight(floor);
            _groundCalibrated = true;
        }
    }

    /// <summary>
    /// Drops the cached ground plane so the next probe re-reads the floor. Call
    /// it after teleporting the character.
    /// </summary>
    public void RecalibrateGround() => _groundCalibrated = false;

    private bool TryProbe(
        IPhysicsBackend physics,
        Matrix4x4 world,
        Matrix4x4 inverse,
        Vector3 up,
        Vector3 localFoot,
        out float groundHeight)
    {
        groundHeight = 0f;

        Vector3 worldUp = Vector3.TransformNormal(up, world);
        worldUp = worldUp.LengthSquared() > 1e-8f ? Vector3.Normalize(worldUp) : Vector3.UnitY;

        Vector3 origin = Vector3.Transform(localFoot, world) + worldUp * 0.1f;
        var ray = new Ray
        {
            Origin = origin,
            Direction = -worldUp,
            MaxDistance = GroundProbeDistance + 0.1f,
        };

        if (!physics.Raycast(ray, GroundIgnoreBody, out RaycastHit hit))
            return false;

        Vector3 local = Vector3.Transform(hit.Point, inverse);
        groundHeight = Vector3.Dot(local, up);
        return true;
    }

    private static Dictionary<SkeletalBoneRole, string>? ParseOverrides(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var result = new Dictionary<SkeletalBoneRole, string>();
        foreach (string part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int equals = part.IndexOf('=');
            if (equals <= 0 || equals == part.Length - 1)
                continue;

            string roleText = part[..equals].Trim();
            string boneName = part[(equals + 1)..].Trim();
            if (!Enum.TryParse(roleText, ignoreCase: true, out SkeletalBoneRole role))
            {
                GameRoot.Log?.Warning("[SkeletalLocomotion] Unknown bone role '{Role}' in RigOverrides.", roleText);
                continue;
            }

            result[role] = boneName;
        }

        return result.Count > 0 ? result : null;
    }

    public override IWorldElement BuildUI() => new Element();
}
