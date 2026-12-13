namespace V12.Skeletal;

/// <summary>
/// A humanoid bone slot. Procedural locomotion needs to know which bone is a
/// thigh before it can solve a leg, and rigs name those bones differently
/// (<c>mixamorig:LeftUpLeg</c>, <c>leg_joint_L_1</c>, <c>thigh_l</c>).
///
/// <see cref="HumanoidRig"/> binds these roles to bone indices by name, then
/// every solve works on indices so a swapped model only changes the mapping.
/// </summary>
public enum SkeletalBoneRole
{
    Hips,
    Spine,
    Chest,
    Neck,
    Head,

    LeftUpperArm,
    LeftLowerArm,
    LeftHand,
    RightUpperArm,
    RightLowerArm,
    RightHand,

    LeftUpperLeg,
    LeftLowerLeg,
    LeftFoot,
    LeftToe,
    RightUpperLeg,
    RightLowerLeg,
    RightFoot,
    RightToe,
}
