# Skeletal animation (`V12.Skeletal`)

The engine imports the model; `V12.Skeletal` runs it. Assimp produces the
neutral `SkeletonAsset` (bones, inverse binds, weights, sampled clips), and the
module turns that into an animator plus components. There is no second importer.

For static geometry, use `ModelImporter.Import` too - see
[`MODEL_LOADING.md`](MODEL_LOADING.md). This document covers the animated path.

```
V12.Skeletal
├─ Components
│   SkeletalManagerComponent      rig, asset, clips, animator
│   SkeletalPlayerComponent       clip / time / speed / loop / pause
│   SkeletalBoneAttachmentComponent
│   SkinnedMeshComponent          one part reference (geometry + bone streams)
│   SkinnedMeshRendererComponent  draw link / ISkinnedMeshRenderable
├─ ISkeletalAnimator / ISkeletalBackend
│   └─ ProwlMotionAnimator        default backend ("prowl")
└─ (import lives in the engine: V12.Components.Renderables.ModelLoader)
```

`Prowl.Motion` evaluates skeletons and clips. It sits entirely behind
`ISkeletalBackend`; swapping it does not touch the imported data.

## Quick start

```csharp
var character = new Element("Character");
character.SetPosition(0f, 0f, 0f);
world.AddElement(character);

// Builds SkeletalManagerComponent + SkeletalPlayerComponent on the root, then
// SkinnedMeshComponent + SkinnedMeshRendererComponent + MaterialComponent per part.
ModelImporter.Import(character, "v12://Assets/CesiumMan.glb");
```

The imported tree is ordinary scene content. The manager no longer generates
parts and the parts are not transient: only the source path, transforms and
materials are saved, and the parts reload their geometry from the model.

## Playback and seeking

`SkeletalPlayerComponent` owns per-character playback state and forwards to the
manager. Seeking is a first-class time set:

```csharp
player.Play("Run", loop: true, blendTime: 0.25f);
player.CrossFade("Walk", 0.4f);

player.Time = 0.75f;      // seek to 0.75 s in the current clip
float length = player.Duration;
player.Speed = 0.5f;      // slow motion
player.Pause();
player.Resume();
player.Restart();         // seek to 0
```

`player.Time` reads the live cursor, so a scrubber or replay system can use it
directly. The manager exposes the same operations for code that does not need a
player component, plus `GetBoneModelMatrix(index)` for attachments and probes.

`Time` assignment samples the pose immediately, which is what makes scrubbing
and deterministic replays work: the backend has no hidden cursor that only
advances on `Update`.

## Components

### `SkeletalManagerComponent`

| Member | Purpose |
| --- | --- |
| `AssetPath` | `v12://`, `res://`, or a filesystem path. Reloads the rig on change, not the part tree. |
| `Backend` | Backend registry name. Null picks the default. |
| `SampleRate` | Recorded animation sample rate. The importer currently samples clips at 30 Hz. |
| `PlayOnLoad`, `LoopOnLoad`, `AutoPlay` | Initial clip behavior. |
| `Asset` | The imported `SkeletonAsset` (bone table, clips, parts). |
| `Clips`, `CurrentClip`, `Duration` | Read-only playback info. |
| `Play`, `CrossFade`, `Seek`, `Pause`, `Resume` | Direct control. |
| `Time`, `Speed`, `Loop`, `IsPlaying` | Playback state. |
| `LocalPose`, `BoneLocals`, `BoneParents`, `InverseBindPoses` | Pose for renderers and gameplay. |
| `BoundsMin`, `BoundsMax`, `Height`, `GroundOffset` | Skinned reference-pose bounds. |
| `IndexOfBone(name)`, `GetBoneModelMatrix(index)` | Bone lookup and model-space pose. |

### `SkeletalPlayerComponent`

Owns `PlayOnLoad`, `LoopOnLoad`, `Speed`, and the live `Time` / `Duration` /
`CurrentClip` / `IsPlaying` view. It resolves its manager on the same element,
then the parent, then a child, then the world, and can also be assigned
explicitly.

### `SkinnedMeshComponent`

One part of the manager's asset. The inspector-facing data is small:
`PartIndex`, plus an optional `Manager` reference. Geometry, UVs, normals,
tangents, indices, bone weights and bone indices are read from
`Manager.Asset.Parts[PartIndex]` on demand. When `Manager` is unset it resolves
one from its element or parent element, which covers the imported layout.

### `SkinnedMeshRendererComponent`

Implements `ISkinnedMeshRenderable`: it forwards the part's geometry and bone
streams and reads `BoneParents`, `BoneLocals` and `InverseBindPoses` from the
manager. It is the element's draw entry, paired with a `MaterialComponent`.

### `SkeletalBoneAttachmentComponent`

Follows a named bone and converts its model transform into the element's parent
space. Use it for weapons, hats, camera mounts and props:

```csharp
var sword = new Element("Sword");
sword.AddComponent(new SkeletalBoneAttachmentComponent
{
    Manager = character.GetComponent<SkeletalManagerComponent>(),
    Bone = "hand_r",
    Offset = new Vector3(0f, 0.1f, 0f),
});
character.AddChild(sword);
```

## Swapping the runtime

The backend is a registry keyed by name:

```csharp
SkeletalBackends.Register(new MyBackend());   // ISkeletalBackend
manager.Backend = "my";
```

`ISkeletalBackend.Create(SkeletonAsset)` returns an `ISkeletalAnimator`. The
animator interface is deliberately small: `LocalPose`, `Clips`, `CurrentClip`,
`Time`, `Duration`, `Speed`, `Loop`, `IsPlaying`, `Play`, `CrossFade`, `Seek`,
`Pause`, `Resume`, `Update`. A backend that cannot cross-fade can implement it
as an immediate switch; a backend that cannot seek can clamp.

The default `"prowl"` backend converts the neutral clip frames to
`Prowl.Motion.AnimationClip` once, then samples them itself so seeking, pausing
and blending are explicit.

## Asset model

`SkeletonAsset` is importer/backend neutral and lives in the engine:

- bone names, parent indices;
- reference parent-space transforms and inverse bind poses;
- `SkeletalClipData` clips, stored as uniformly sampled `BoneLocal`
  (position/rotation/scale) frames;
- skinned mesh parts (positions, UVs, normals, tangents, indices, four weights
  and four bone indices per vertex, material);
- reference-pose skinned bounds and import warnings.

Because clips are neutral frames rather than a library type, another backend can
consume the same asset without re-importing.

## Import details

- Assimp reads the file once in `ModelLoader`. Static and skinned parts share the
  same geometry read.
- The bone table is built from the node tree plus `Mesh.Bones`. Non-bone
  ancestors (a glTF `Armature`, pivot groups) are folded into each bone's
  reference local; dropping them leaves the character sideways.
- `Bone.OffsetMatrix` becomes the inverse bind (transposed into V12's row-vector
  convention).
- Weights are limited to four influences (`LimitBoneWeights`) and normalized at
  import; the renderer and bounds pass agree.
- Node animation channels are mapped to bones by node name and sampled at 30 Hz.
- Embedded textures use the same per-user content-addressed cache as static
  models.

## Sample

[`V12-Samples/SkinnedCharacter`](../V12-Samples/SkinnedCharacter/README.md) is
a runnable CesiumMan walk with a turntable camera, clip selection, pause/restart
and a captured-mouse orbit camera. It imports the model from
`SkinnedCharacterGamePack.OnStart`.

```powershell
dotnet build V12-Samples\SkinnedCharacter
cd NovaV2\NovaV2.Host
Godot_v4.7-stable_mono_win64_console.exe --path . -- --game ..\..\V12-Samples\SkinnedCharacter --xr-mode off
```

## Inverse kinematics

`SkeletalIk.SolveCcd` is a backend-neutral CCD solver over parent-space bone
transforms. `SkeletalIKComponent` binds it to named chains and ordinary target
elements, normally the XR head and hand elements. It subscribes to
`SkeletalManagerComponent.PoseUpdated`, so the solve runs after the animation
sample and before the renderer sees the frame.

For arms and legs prefer `SkeletalIk.SolveTwoBone`, which takes a pole direction
and keeps elbows and knees on a chosen side. CCD picks an arbitrary bend plane,
which reads as chicken-wing elbows. `SkeletalIKComponent` uses two-bone for
chains of three or more, CCD for the neck, can scale the avatar once to the
headset eye height, and offsets the root for floor calibration.

`SkeletalIk.SolveFabrik` is FABRIK: a backward pass pulls the end effector onto
the target and rebuilds the chain toward the root, then a forward pass pins the
root and rebuilds it back out. Segment lengths are fixed by construction, so the
chain cannot stretch, and it converges in fewer passes than CCD on long chains.
It also keeps the bend plane the pose already had, which suits spines, necks and
tails. It has no pole input, so keep two-bone for arms and legs.
`SkeletalIKComponent.Solver` picks CCD (the default) or FABRIK for the neck and
for any arm chain two-bone does not take; set `Solver="Fabrik"` in the scene.

Chain resolution checks that every bone is a child of the one before it, because
the solvers rotate subtrees. A chain that jumps across the hierarchy logs the
broken link and is skipped instead of silently doing nothing.

`SkeletalIKComponent` drives every chain through one `SkeletalPoseSolver` per
frame: it composes the animator pose once, solves the neck and both arms against
that same model-space pose, then writes the parent-space locals back once. A
chain therefore starts from the bones the previous solve moved rather than a
stale copy, and the frame pays for one compose instead of three. The session
reuses its scratch arrays, so a steady-state solve does not allocate.

The renderer receives the solved `RenderFrame.BoneTransforms`; it never receives
a target. Swapping backends keeps the pose.

`V12-Samples/AvatarXR` is the reference: CesiumMan, with the arm and neck chains
solved toward the XR head and hand elements. It imports the model from
`AvatarXRGamePack.OnStart` and reuses the manager already authored in the scene.

## Limitations

- **Multiple skins merge into one bone table.** A file with two unrelated
  skeletons needs separate imports.
- **8-bit bone indices** in the skin index stream; import warns above 255 bones.
- **Animated non-joint nodes** (Armature motion) are treated as static; only
  joint curves are sampled.
- **One player per manager.** A manager is one character; give each character
  its own manager.
- **Blend shapes** are not carried in the neutral clip format yet.
- **Graphs and humanoid retargeting** exist in Prowl.Motion but are not exposed
  as components yet. IK is engine-side now (`SkeletalIk`); graphs are still
  unexposed.
