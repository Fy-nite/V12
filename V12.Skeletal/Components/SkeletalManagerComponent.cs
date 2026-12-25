using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Skeletal.Components;

/// <summary>
/// Order in which pose overrides run after the animator samples a frame.
/// Stages run lowest first: a procedural gait lays the body out, IK reaches for
/// tracked targets, and a final stage reads the settled pose.
/// </summary>
public enum SkeletalPoseStage
{
    /// <summary>Procedural pose generation: gait, physics, ragdoll.</summary>
    Procedural = 0,

    /// <summary>Inverse kinematics layered on the generated pose.</summary>
    Ik = 100,

    /// <summary>Attachments and probes that must see the final pose.</summary>
    Final = 200,
}

/// <summary>
/// Owns one skeletal asset's rig and playback: bone table, clips, animator and
/// the sibling <see cref="SkeletalPlayerComponent"/>. The mesh parts are ordinary
/// scene elements built by <c>ModelImporter</c> and reference this manager; the
/// manager no longer generates or owns them.
/// </summary>
[ComponentEntry("RENDER", "Skeletal Manager", SingleInstance = true, SortOrder = 6, Icon = "asset")]
public class SkeletalManagerComponent : ComponentBase, IDisposable
{
    private string? _assetPath;
    private SkeletonAsset? _asset;
    private ISkeletalAnimator? _animator;
    private Matrix4x4[] _boneLocals = Array.Empty<Matrix4x4>();
    private Matrix4x4[] _inverseBindPoses = Array.Empty<Matrix4x4>();
    private int[] _boneParents = Array.Empty<int>();
    private bool _rebuilding;

    private readonly List<PoseStageEntry> _poseStages = new();
    private PoseStageEntry[] _poseStageOrder = Array.Empty<PoseStageEntry>();
    private bool _poseStagesDirty;
    private int _nextPoseStageOrder;

    private readonly record struct PoseStageEntry(
        SkeletalPoseStage Stage,
        int Order,
        Action<SkeletalManagerComponent> Handler);

    public override string Name => "Skeletal Manager";
    public override string Description => "Skeletal rig, clips and animator";

    /// <summary>Path to a model: <c>v12://</c>, <c>res://</c>, or a plain file path.</summary>
    public string? AssetPath
    {
        get => _assetPath;
        set
        {
            if (_assetPath == value)
                return;
            _assetPath = value;
            MarkDirty();
            Rebuild();
        }
    }

    /// <summary>Runtime backend name. Null selects the default (Prowl.Motion).</summary>
    public string? Backend { get; set; }

    /// <summary>Animation sample rate used when the model was imported. The
    /// importer currently samples at 30 Hz; this value is kept as metadata.</summary>
    public float SampleRate { get; set; } = 30f;

    public string? PlayOnLoad { get; set; }

    public bool LoopOnLoad { get; set; } = true;

    public bool AutoPlay { get; set; } = true;

    public SkeletonAsset? Asset => _asset;
    public ISkeletalAnimator? Animator => _animator;

    /// <summary>
    /// Delta time of the frame being simulated. Pose stages read it so a
    /// procedural solver advances once per update, not once per pose copy.
    /// </summary>
    public float LastDeltaTime { get; private set; }

    /// <summary>
    /// Raised after the animator pose and every <see cref="SkeletalPoseStage"/>
    /// has run, and before the frame is captured. This is the last-chance hook:
    /// stages have already shaped the pose, so a handler here wins over them.
    ///
    /// Most code should register a pose stage instead, so it participates in the
    /// ordered pipeline rather than depending on subscription order.
    /// </summary>
    public event Action<SkeletalManagerComponent>? PoseUpdated;

    /// <summary>
    /// Registers a pose override that runs after the animator sample. Handlers
    /// run in increasing <see cref="SkeletalPoseStage"/> order regardless of the
    /// order they were added, so IK always sees the procedural pose.
    /// Registering the same delegate twice is a no-op.
    /// </summary>
    public void AddPoseStage(SkeletalPoseStage stage, Action<SkeletalManagerComponent> handler)
    {
        if (handler is null)
            return;

        for (int i = 0; i < _poseStages.Count; i++)
        {
            if (ReferenceEquals(_poseStages[i].Handler, handler))
                return;
        }

        _poseStages.Add(new PoseStageEntry(stage, _nextPoseStageOrder++, handler));
        _poseStagesDirty = true;
    }

    /// <summary>Removes a pose stage added with <see cref="AddPoseStage"/>.</summary>
    public void RemovePoseStage(Action<SkeletalManagerComponent> handler)
    {
        if (handler is null)
            return;

        for (int i = _poseStages.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(_poseStages[i].Handler, handler))
                continue;

            _poseStages.RemoveAt(i);
            _poseStagesDirty = true;
        }
    }

    public SkeletalPlayerComponent? Player { get; set; }

    public IReadOnlyList<Matrix4x4> LocalPose => _animator?.LocalPose ?? Array.Empty<Matrix4x4>();
    public Matrix4x4[] BoneLocals => _boneLocals;
    public Matrix4x4[] InverseBindPoses => _inverseBindPoses;
    public int[] BoneParents => _boneParents;

    public Vector3 BoundsMin => _asset?.BoundsMin ?? Vector3.Zero;
    public Vector3 BoundsMax => _asset?.BoundsMax ?? Vector3.Zero;
    public float Height => _asset?.Height ?? 0f;
    public float GroundOffset => _asset?.GroundOffset ?? 0f;

    public IReadOnlyList<string> Clips => _animator?.Clips ?? Array.Empty<string>();
    public string? CurrentClip => _animator?.CurrentClip;
    public float Duration => _animator?.Duration ?? 0f;
    public bool IsPlaying => _animator?.IsPlaying ?? false;

    /// <summary>Playback position in seconds. Assigning seeks immediately.</summary>
    public float Time
    {
        get => _animator?.Time ?? 0f;
        set => Seek(value);
    }

    public float Speed
    {
        get => _animator?.Speed ?? 1f;
        set
        {
            if (_animator is not null)
                _animator.Speed = value;
        }
    }

    public bool Loop
    {
        get => _animator?.Loop ?? true;
        set
        {
            if (_animator is not null)
                _animator.Loop = value;
        }
    }

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        Rebuild();
    }

    public override void Update(float deltaTime)
    {
        LastDeltaTime = deltaTime;

        if (_animator is null)
            return;

        _animator.Update(deltaTime);
        CopyPose();
        MarkDirty();
    }

    public bool Play(string clip, bool loop = true, float blendTime = 0f)
    {
        if (_animator is null ||
            !_animator.Clips.Any(c => string.Equals(c, clip, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        _animator.Play(clip, loop, blendTime);
        CopyPose();
        return true;
    }

    public bool CrossFade(string clip, float duration, bool loop = true) =>
        Play(clip, loop, duration);

    public void Seek(float seconds)
    {
        _animator?.Seek(seconds);
        CopyPose();
    }

    public void Pause() => _animator?.Pause();

    public void Resume() => _animator?.Resume();

    /// <summary>Bone index for a name, or -1.</summary>
    public int IndexOfBone(string? name) => _asset?.IndexOfBone(name) ?? -1;

    /// <summary>
    /// Model-space transform of a bone in the current pose. Walks the parent
    /// chain on demand; use it for attachments, aiming and gameplay probes.
    /// </summary>
    public Matrix4x4 GetBoneModelMatrix(int boneIndex)
    {
        if (_animator is null || boneIndex < 0 || boneIndex >= _boneLocals.Length)
            return Matrix4x4.Identity;

        Matrix4x4 model = _boneLocals[boneIndex];
        int parent = _boneParents[boneIndex];
        while (parent >= 0 && parent < _boneLocals.Length)
        {
            model *= _boneLocals[parent];
            parent = _boneParents[parent];
        }
        return model;
    }

    /// <summary>
    /// Loads the rig for <see cref="AssetPath"/>. Parts are not created here;
    /// they are scene content built by <c>ModelImporter</c>.
    /// </summary>
    public void Rebuild()
    {
        if (_rebuilding)
            return;

        _rebuilding = true;
        try
        {
            _animator?.Dispose();
            _animator = null;
            _asset = null;
            _boneLocals = Array.Empty<Matrix4x4>();
            _inverseBindPoses = Array.Empty<Matrix4x4>();
            _boneParents = Array.Empty<int>();

            if (string.IsNullOrWhiteSpace(_assetPath))
                return;

            SkeletonAsset? asset;
            try
            {
                asset = ModelLoader.Load(_assetPath!).Skeleton;
            }
            catch (Exception ex)
            {
                GameRoot.Log?.Error(ex, "[SkeletalManager] Could not import '{Asset}'", _assetPath);
                return;
            }

            if (asset is null)
            {
                GameRoot.Log?.Warning(
                    "[SkeletalManager] '{Asset}' has no skin, so nothing can be skinned.",
                    _assetPath);
                return;
            }

            InstallAsset(asset, _assetPath ?? "asset");
        }
        finally
        {
            _rebuilding = false;
        }
    }

    /// <summary>
    /// Installs an already-loaded asset instead of loading <see cref="AssetPath"/>.
    /// This is the hook for points-only rigs built in code (a synthetic
    /// skeleton with no clips and no mesh): the animator holds the
    /// reference pose and pose stages - procedural gait, IK - own the
    /// result from there. Replaces any current asset and animator.
    /// </summary>
    public void SetAsset(SkeletonAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (_rebuilding)
            return;

        _rebuilding = true;
        try
        {
            _animator?.Dispose();
            _animator = null;
            _asset = null;
            _boneLocals = Array.Empty<Matrix4x4>();
            _inverseBindPoses = Array.Empty<Matrix4x4>();
            _boneParents = Array.Empty<int>();

            InstallAsset(asset, asset.SourcePath ?? _assetPath ?? "synthetic");
        }
        finally
        {
            _rebuilding = false;
        }
    }

    private void InstallAsset(SkeletonAsset asset, string label)
    {
        foreach (string warning in asset.Warnings)
            GameRoot.Log?.Warning("[SkeletalManager] {Warning}", warning);

        _asset = asset;
        _boneParents = asset.BoneParents.ToArray();
        _inverseBindPoses = asset.InverseBindPoses.ToArray();
        _boneLocals = new Matrix4x4[asset.BoneCount];
        for (int i = 0; i < _boneLocals.Length; i++)
            _boneLocals[i] = asset.ReferenceLocals[i];

        _animator = SkeletalBackends.Resolve(Backend).Create(asset);
        CopyPose();

        GameRoot.Log?.Information(
            "[SkeletalManager] '{Asset}': {Bones} bones, {Clips} clip(s), height {Height:F2}, feet offset {Offset:F2}, backend {Backend}",
            label,
            asset.BoneCount,
            asset.Clips.Count,
            asset.Height,
            asset.GroundOffset,
            _animator.GetType().Name);

        string? initial = !string.IsNullOrWhiteSpace(PlayOnLoad)
            ? PlayOnLoad
            : AutoPlay && asset.Clips.Count > 0
                ? asset.Clips[0].Name
                : null;

        if (initial is not null)
            Play(initial, LoopOnLoad);
    }

    private void CopyPose()
    {
        if (_animator is null)
            return;

        IReadOnlyList<Matrix4x4> pose = _animator.LocalPose;
        if (_boneLocals.Length != pose.Count)
            _boneLocals = new Matrix4x4[pose.Count];

        for (int i = 0; i < pose.Count; i++)
            _boneLocals[i] = pose[i];

        RunPoseStages();
        PoseUpdated?.Invoke(this);
    }

    private void RunPoseStages()
    {
        if (_poseStagesDirty)
        {
            _poseStages.Sort(static (a, b) =>
                a.Stage != b.Stage ? a.Stage.CompareTo(b.Stage) : a.Order.CompareTo(b.Order));
            _poseStageOrder = _poseStages.ToArray();
            _poseStagesDirty = false;
        }

        PoseStageEntry[] stages = _poseStageOrder;
        for (int i = 0; i < stages.Length; i++)
            stages[i].Handler(this);
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        Dispose();
        base.OnDetach(worldElement);
    }

    public void Dispose()
    {
        _animator?.Dispose();
        _animator = null;
        _asset = null;
    }
}
