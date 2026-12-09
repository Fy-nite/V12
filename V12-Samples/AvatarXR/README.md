# AvatarXR

An XR sample that loads a rigged model, then solves the skeleton in the engine so
the player can "wear" it: the avatar's head follows the headset, the arms reach
for the tracked hands, and the body turns to the player's look direction.

The renderer only receives the resulting bone transforms. No IK runs in the
renderer, so switching backends does not change the pose.

## What it does

- Loads `CesiumMan.glb` through `ModelImporter.Import`, which reuses the
  `SkeletalManagerComponent` authored in the scene and adds the skinned parts.
- Uses `SkeletalIKComponent` to solve:
  - the left arm chain, toward the `LeftHand` element,
  - the right arm chain, toward the `RightHand` element,
  - the neck chain, toward the `Head` element,
- with the analytic two-bone solver on the arms and CCD on the neck by default.
  Set `Solver="Fabrik"` on the component to run the neck with
  `SkeletalIk.SolveFabrik` instead,
- turns the avatar to the head yaw.

The solve runs on `SkeletalManagerComponent.PoseUpdated`, which fires after the
animator copies its local pose and before the frame is captured. The renderer
sees a normal `RenderFrame.Skins` / `BoneTransforms` payload.

Movement is the shared `PlayerRigComponent` on `Player`: left stick moves, right
stick turns. The avatar is a child of the player, so it rides along.

## Run it

```powershell
dotnet build V12-Samples\AvatarXR

vcsdk pack V12-Samples\AvatarXR --no-renderer -o V12-Samples\AvatarXR\bin\AvatarXR.v12pak
cd NovaV2\NovaV2.Host
Godot_v4.8-beta3_mono_win64_console.exe --path . --xr-mode off -- `
  --game ..\..\V12-Samples\AvatarXR
```

With a headset and an OpenXR runtime, drop `--xr-mode off` and start XR with
`--xr on` (the manifest also declares `"Xr": true`). On desktop the head target
stays at the origin, `MinimumTargetHeight` treats it as untracked and the avatar
stays in its reference pose, which is useful for inspecting the model.

## Bone chains

CesiumMan's bone names are not friendly, so the chains are explicit in
`Scenes/Main.worldml`:

| Chain | Bones |
|---|---|
| Left arm | `Skeleton_arm_joint_L__4_` → `Skeleton_arm_joint_L__3_` → `Skeleton_arm_joint_L__2_` |
| Right arm | `Skeleton_arm_joint_R` → `Skeleton_arm_joint_R__2_` → `Skeleton_arm_joint_R__3_` |
| Neck | `Skeleton_torso_joint_2` → `torso_joint_3` → `Skeleton_neck_joint_1` → `Skeleton_neck_joint_2` |

Chains are root to end effector. If an arm bends the wrong way, the chain order
or a bone name is wrong; `SkeletalIKComponent` logs how many bones it resolved.

Start each arm at the shoulder, not the torso root. Rotating the shared root is
correctly going to move both arms.

## Tuning

| Property | Meaning |
|---|---|
| `YawOffsetDegrees` | `0` in the scene. If the avatar faces you instead of away, switch to `180` |
| `SwapHands` | Set true if the avatar faces away but the arms are still mirrored |
| `UseTwoBone` | Analytic elbow/knee solve with a pole. On by default |
| `Solver` | `Ccd`, `TwoBone` or `Fabrik` for the neck and for arms two-bone does not take. `Fabrik` suits long chains; CCD is the default |
| `PoleDirection` | Model-space direction elbows bend toward. Default is down and slightly back |
| `AutoScaleToHead` | Scale the avatar once so its head bone reaches your eye height |
| `FloorOffset` | Vertical nudge for a model whose feet do not sit on the tracked floor |
| `MinimumTargetHeight` | Below this the head target counts as untracked, so desktop runs leave the pose alone |
| `Iterations` / `Tolerance` | CCD/FABRIK settings, used for the neck and when two-bone is off |
| `FaceHeadYaw` | Turn the avatar to the look direction |

## Limitations

- CesiumMan has no finger or toe bones; controllers drive the wrist, not a hand
  pose.
- The head follows position and yaw. Pitch and roll of the headset are not
  applied to the head bone yet.
- No leg IK. The avatar stands in its reference pose from the hips down.
- The model is a stand-in for a proper humanoid avatar. The point is the engine
  side integration, not the art.
