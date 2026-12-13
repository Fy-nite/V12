# ProceduralCharacter

A biped that walks and runs with **no animation clips**. The pose is generated
every frame by `V12.Skeletal`'s procedural gait: a distance-driven phase places
the feet, a pelvis solve keeps the legs inside reach, and two two-bone solves
turn the targets into bone rotations.

This sample exists because finding good walk/run clips is a pain, and a
procedural gait adapts to speed and (with a physics backend) to uneven ground.

## Run it

```powershell
dotnet build V12-Samples\ProceduralCharacter

vcsdk pack V12-Samples\ProceduralCharacter --no-renderer -o V12-Samples\ProceduralCharacter\bin\ProceduralCharacter.v12pak

cd NovaV2\NovaV2.Host
Godot_v4.8-beta3_mono_win64_console.exe --path . -- --game ..\..\V12-Samples\ProceduralCharacter --xr-mode off
```

## Controls

| Input | Action |
|---|---|
| W / S | move forward and back |
| A / D | move left and right (the body turns to face travel) |
| Left Shift | run |
| mouse | free orbit is not bound here; the chase camera follows the body |

## What is happening

- `ProceduralCharacterGamePack.OnStart` imports `CesiumMan.glb` under the scene's
  `Character` slot. `ModelImporter` builds the `SkeletalManagerComponent` and the
  skinned parts, exactly like the clip sample.
- The gamepack then adds `SkeletalProceduralLocomotionComponent` to that imported
  root. It binds a `HumanoidRig` from the bones and registers a `Procedural` pose
  stage. It is added at runtime rather than authored in the scene so it exists
  even if `V12.Skeletal` was not loaded when WorldML parsed the world.
- `ProceduralCharacterController` moves the `Character` element. The locomotion
  component measures that world movement, so there is no coupling between the
  controller and the gait: any movement system works.
- On every pose update the gait resets the bones to the reference pose, places
  the feet from the phase, lowers the pelvis onto the planted legs, solves both
  legs with the analytic two-bone solver, and swings the arms and spine.

The phase advances with **distance travelled**, not time. During stance the foot
moves backward in model space at exactly body speed, which is what makes it look
planted while the element slides forward under it.

The sample uses 0.8 m/s walk and 2.0 m/s run because CesiumMan has fairly short
legs for its height, and the gait clamps stride to what the leg can actually
reach. On a longer-legged rig, raise both the controller speed and the
component's `WalkSpeed` / `RunSpeed` together.

## Tuning

The scene sets the useful knobs; everything else defaults in
`SkeletalProceduralLocomotionComponent`.

| Property | Meaning |
|---|---|
| `WalkSpeed` / `RunSpeed` | Speeds the two ends of the gait are tuned for |
| `WalkCycleTime` / `RunCycleTime` | Seconds per full cycle (two steps) |
| `WalkDuty` / `RunDuty` | Stance fraction. Above 0.5 walks; below 0.5 runs with flight |
| `StepHeight` | Swing-foot lift as a fraction of leg length |
| `HipBob` / `HipSway` / `HipDrop` | Pelvis motion, fractions of leg length |
| `HipYawDegrees` | Pelvis rotation with the stride |
| `ArmSwingDegrees` / `ArmRestDownDegrees` | Arm travel and how far the arms hang from the reference pose |
| `WalkLeanDegrees` / `RunLeanDegrees` | Forward torso lean |
| `MaxReachFraction` | Longest allowed leg extension; keeps the knee from snapping straight |
| `RigOverrides` | `Role=Bone;Role=Bone` mapping when auto-binding cannot read the rig |
| `GroundProbeDistance` | Downward probe for uneven ground; 0 disables |

## Rig requirements

A bind that works needs a hips bone and both legs (upper leg, lower leg, foot).
Spine, chest, arms and toes are optional and only add detail. Bone roles are
matched by name, so common rigs (Mixamo, generic `thigh_l`/`shin_l`, and
CesiumMan's `leg_joint_L_1` naming) bind without configuration. If a rig uses
opaque names, set `RigOverrides`:

```xml
<Component type="SkeletalProceduralLocomotionComponent"
           RigOverrides="LeftUpperLeg=l_upper;LeftLowerLeg=l_lower;LeftFoot=l_end;..." />
```

The rig derives up, left and forward from the bones, so a Z-up model (CesiumMan
is Z-up in model space after import) and a Y-up model both work.

## Limitations

- No clip blending. The gait owns the whole pose; an authored idle or upper-body
  clip would need a layered stage.
- Feet stay flat to the reference foot orientation. Toe-off and heel-roll are not
  animated yet.
- Turning steps are placed in body space, so a very tight turn can skate the
  planted foot slightly; wide arcs are fine.
- `GroundProbeDistance` needs a registered physics backend. This sample does not
  add `V12.Physics`, so it runs on the flat floor only.
