"""Export LowPolyHand.blend as rigged hand parts for the avatar library.

Run:
    blender -b LowPolyHand.blend -P export_lowpoly_hand.py -- <out-root> [--manifest <parts.json>]

Produces two skinned GLBs, each with the canonical 22-bone hand skeleton
(Forearm, Palm, and four bones per finger):
    parts/hand/hand_lowpoly_01.glb     left hand  (mirrored across model X)
    parts/hand/hand_lowpoly_01_r.glb   right hand
and (with --manifest) upserts both entries with fresh content hashes.

The bind pose is the authored rest pose, not a baked finger gesture: runtime
finger poses are driven by AvatarHandPose / AvatarHandPoseComponent (driver
finger tracking or a selected base pose).

Part frame (glTF, Y-up), wrist/forearm origin at the hand root:
    +Y fingers, +Z palm normal, +X thumb side on the right hand
    (-X thumb side on the mirrored left hand)
"""
import bpy
import hashlib
import json
import os
import sys
from mathutils import Matrix

SCALE = 0.08

# Armature deform bone -> canonical V12 avatar hand bone name.
RENAME = {
    "Bone.000": "Forearm",
    "Bone": "Palm",
    "dedo1.004": "IndexMetacarpal",
    "dedo1": "IndexProximal",
    "dedo2": "IndexIntermediate",
    "dedo3": "IndexDistal",
    "dedo1.005": "MiddleMetacarpal",
    "dedo1.000": "MiddleProximal",
    "dedo2.000": "MiddleIntermediate",
    "dedo3.000": "MiddleDistal",
    "dedo1.006": "RingMetacarpal",
    "dedo1.001": "RingProximal",
    "dedo2.001": "RingIntermediate",
    "dedo3.001": "RingDistal",
    "dedo1.007": "LittleMetacarpal",
    "dedo1.002": "LittleProximal",
    "dedo2.002": "LittleIntermediate",
    "dedo3.002": "LittleDistal",
    "dedo1.008": "ThumbMetacarpal",
    "dedo1.003": "ThumbProximal",
    "dedo2.003": "ThumbIntermediate",
    "dedo3.003": "ThumbDistal",
}

# Model units (Blender space) -> metres, with fingers along the exported +Y.
# Rows map the hand model's axes onto Blender's before the Y-up glTF export.
M_PART = Matrix(((0, 1, 0, 0), (0, 0, 1, 0), (1, 0, 0, 0), (0, 0, 0, 1)))


def prepare_hand(name, mirror, out_root):
    """Strip controls/pose, rename the 22 deform bones, bake the wrist frame
    and export one skinned GLB."""
    arm = bpy.data.objects["Huesos Mano"]
    hand = bpy.data.objects["Mano"]

    # Rest pose: clear the authored action and every pose transform.
    if arm.animation_data:
        arm.animation_data.action = None
    bpy.context.scene.frame_set(1)
    for pb in arm.pose.bones:
        pb.rotation_mode = "QUATERNION"
        pb.rotation_quaternion = (1, 0, 0, 0)
        pb.location = (0, 0, 0)
        pb.scale = (1, 1, 1)

    # Keep only the armature and the skinned mesh.
    for obj in list(bpy.data.objects):
        if obj not in (arm, hand):
            bpy.data.objects.remove(obj, do_unlink=True)
    bpy.context.view_layer.update()

    wrist_world = arm.matrix_world @ arm.data.bones["Bone"].tail_local
    original_arm_world = arm.matrix_world.copy()

    # Keep the deform bones only and give them the canonical names.
    bpy.context.view_layer.objects.active = arm
    for obj in bpy.data.objects:
        obj.select_set(obj == arm)
    bpy.ops.object.mode_set(mode="EDIT")
    bones = arm.data.edit_bones
    for eb in list(bones):
        if not eb.use_deform:
            bones.remove(eb)
    for eb in bones:
        if eb.name not in RENAME:
            raise RuntimeError(f"Unmapped deform bone {eb.name!r}")
        eb.name = RENAME[eb.name]
    bpy.ops.object.mode_set(mode="OBJECT")

    for group in hand.vertex_groups:
        if group.name in RENAME:
            group.name = RENAME[group.name]

    # Apply the wrist frame (metre scale + axis permutation + optional left
    # mirror) to both the armature and mesh. Applying the negative mirror to
    # the mesh leaves the winding outward, so no normal flip is needed.
    part_matrix = Matrix.Scale(SCALE, 4) @ M_PART @ Matrix.Translation(-wrist_world)
    arm.matrix_world = mirror @ part_matrix @ original_arm_world
    bpy.context.view_layer.update()

    bpy.context.view_layer.objects.active = arm
    for obj in bpy.data.objects:
        obj.select_set(obj in (arm, hand))
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

    folder = os.path.join(out_root, "parts", "hand")
    os.makedirs(folder, exist_ok=True)
    path = os.path.join(folder, name + ".glb")
    bpy.ops.export_scene.gltf(
        filepath=path,
        export_format="GLB",
        use_selection=True,
        export_yup=True,
        export_animations=False,
        export_skins=True,
        export_materials="EXPORT",
        export_normals=True,
        export_texcoords=True,
        export_apply=False,
        export_morph=False,
    )

    raw = open(path, "rb").read()
    digest = hashlib.sha256(raw).hexdigest()[:16]
    clen = int.from_bytes(raw[12:16], "little")
    doc = json.loads(raw[20:20 + clen])
    prim = doc["meshes"][0]["primitives"][0]
    acc = doc["accessors"][prim["attributes"]["POSITION"]]
    lo, hi = acc["min"], acc["max"]
    skins = doc.get("skins", [])
    joints = len(skins[0]["joints"]) if skins else 0
    print(
        f"  hand/{name}.glb  {acc['count']} verts  {joints} joints  "
        f"min=({lo[0]:.4f},{lo[1]:.4f},{lo[2]:.4f}) "
        f"max=({hi[0]:.4f},{hi[1]:.4f},{hi[2]:.4f}) hash={digest}"
    )
    return digest


def upsert_manifest(manifest_path, entries):
    with open(manifest_path, encoding="utf-8") as f:
        manifest = json.load(f)
    ids = {e["id"] for e in entries}
    parts = [p for p in manifest.get("parts", []) if p.get("id") not in ids]
    parts.extend(entries)

    # New hands become the default (first per slot): keep them ahead of the
    # old block hands.
    def sort_key(p):
        return (0 if p.get("id", "").startswith("hand_lowpoly") else 1, p.get("id", ""))

    parts.sort(key=sort_key)
    manifest["parts"] = parts
    with open(manifest_path, "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=2)
        f.write("\n")


def main():
    argv = sys.argv
    rest = argv[argv.index("--") + 1:] if "--" in argv else []
    out_root = None
    manifest = None
    i = 0
    while i < len(rest):
        if rest[i] == "--manifest" and i + 1 < len(rest):
            manifest = os.path.abspath(rest[i + 1])
            i += 2
        else:
            out_root = os.path.abspath(rest[i])
            i += 1
    if not out_root:
        out_root = os.path.abspath(
            os.path.join(os.path.dirname(bpy.data.filepath), "..", "..", "..", "Samples")
        )

    source_path = bpy.data.filepath
    print("source", source_path, "scale", SCALE)

    # Right hand: authored rest pose.
    r_hash = prepare_hand("hand_lowpoly_01_r", Matrix.Identity(4), out_root)

    # Left hand: reload the untouched source and mirror across model X.
    bpy.ops.wm.open_mainfile(filepath=source_path)
    l_hash = prepare_hand("hand_lowpoly_01", Matrix.Scale(-1, 4, (1, 0, 0)), out_root)

    if manifest:
        entries = [
            {
                "id": "hand_lowpoly_01_r",
                "slot": "HandRight",
                "attach": "Bone",
                "model": "parts/hand/hand_lowpoly_01_r.glb",
                "anchorBone": "RightHand",
                "anchorAtBoneTip": True,
                "scale": 1.0,
                "hash": r_hash,
                "rotationZ": -90.0,
            },
            {
                "id": "hand_lowpoly_01",
                "slot": "HandLeft",
                "attach": "Bone",
                "model": "parts/hand/hand_lowpoly_01.glb",
                "anchorBone": "LeftHand",
                "anchorAtBoneTip": True,
                "scale": 1.0,
                "hash": l_hash,
                "rotationZ": 90.0,
            },
        ]
        upsert_manifest(manifest, entries)
        print("manifest updated", manifest)
    print("V12_HAND_EXPORT_OK")


if __name__ == "__main__":
    main()
