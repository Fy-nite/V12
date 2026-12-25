"""Bake LowPolyHand.blend into static grip/open hand parts for the avatar library.

Run:
    blender -b LowPolyHand.blend -P export_lowpoly_hand.py -- <out-root> [--manifest <parts.json>]

Produces:
    parts/hand/hand_lowpoly_01.glb     left hand, open/relaxed pose
    parts/hand/hand_lowpoly_01_r.glb   right hand, closed grip pose
and (with --manifest) upserts both entries.

Part frame (glTF, Y-up), wrist joint at the origin:
    +Y fingers, +Z palm normal, +X thumb (right) / -X thumb (left)
"""
import bpy
import hashlib
import json
import math
import os
import sys
from mathutils import Vector, Quaternion

# Model units -> metres. Wrist-to-middle-fingertip in the open pose is 2.07
# model units; 0.08 puts it at ~16.6 cm on a 1.75 m avatar.
SCALE = 0.08

# Fraction of the authored "Mano Cer" closure used for the right grip pose.
# 0 = open, 1 = fully clenched (filmed fingers). At 0.5 the fist leaves a
# ~2.9 cm round tunnel that fits the inspector handle.
GRIP_CLOSURE = 0.5

# Tunnel centre in the closed pose, relative to the wrist joint in model axes
# (metres after SCALE): fingers +X, handle axis Y, palm -Z.
GRIP_MODEL_CENTRE = Vector((0.94, 0.0, -0.43)) * SCALE

# Natural model (Blender) -> part frame:
#   glTF natural = (Bx, Bz, -By)  [export_yup]
#   part frame   = natural rotated so fingers -> +Y, palm -> +Z, thumb -> +X
# Rows are the images of the natural glTF basis vectors.
M_PART_ROWS = (
    (0.0, 1.0, 0.0),
    (0.0, 0.0, -1.0),
    (-1.0, 0.0, 0.0),
)


def to_part(blender_rel: Vector) -> Vector:
    xg, yg, zg = blender_rel.x, blender_rel.z, -blender_rel.y
    natural = (xg, yg, zg)
    return Vector(tuple(sum(natural[i] * M_PART_ROWS[i][j] for i in range(3)) for j in range(3)))


def part_to_blender(p: Vector) -> Vector:
    # part (xg,yg,zg) -> Blender (xg, -zg, yg)
    return Vector((p.x, -p.z, p.y))


def closed_controls(arm):
    scene = bpy.context.scene
    arm.animation_data.action = bpy.data.actions['Mano Cer']
    scene.frame_set(2)
    bpy.context.view_layer.update()
    quats = {b.name: b.rotation_quaternion.copy()
             for b in arm.pose.bones if b.name.startswith('Controlador')}
    arm.animation_data.action = None
    scene.frame_set(1)
    return quats


def apply_pose(arm, quats, closure):
    for b in arm.pose.bones:
        b.rotation_mode = 'QUATERNION'
        b.rotation_quaternion = Quaternion()
        b.location = (0.0, 0.0, 0.0)
        b.scale = (1.0, 1.0, 1.0)
    if closure > 0.0:
        for name, q in quats.items():
            arm.pose.bones[name].rotation_quaternion = Quaternion().slerp(q, closure)
    bpy.context.view_layer.update()


def evaluated_mesh(hand_obj):
    dg = bpy.context.evaluated_depsgraph_get()
    eo = hand_obj.evaluated_get(dg)
    me = eo.to_mesh()
    world = eo.matrix_world
    verts = [world @ v.co for v in me.vertices]
    faces = [tuple(p.vertices) for p in me.polygons]
    eo.to_mesh_clear()
    return verts, faces


def export_hand(name, verts, faces, material, invert, out_root):
    scene = bpy.context.scene
    # Model-relative to the wrist, scaled. The left hand mirrors the model's
    # Y (thumb side) about the wrist before the shared axis change, then flips
    # winding so it stays outward-facing.
    part_verts = []
    for v in verts:
        rel = (v - WORLD_WRIST) * SCALE
        if invert:
            rel = Vector((rel.x, -rel.y, rel.z))
        part_verts.append(to_part(rel))
    blender_verts = [part_to_blender(p) for p in part_verts]

    if invert:
        faces = [tuple(reversed(f)) for f in faces]

    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata([tuple(v) for v in blender_verts], [], faces)
    mesh.update()
    if material is not None:
        mesh.materials.append(material)
    for poly in mesh.polygons:
        poly.use_smooth = True

    obj = bpy.data.objects.new(name, mesh)
    scene.collection.objects.link(obj)
    for o in scene.objects:
        o.select_set(o == obj)
    bpy.context.view_layer.objects.active = obj

    folder = os.path.join(out_root, "parts", "hand")
    os.makedirs(folder, exist_ok=True)
    path = os.path.join(folder, name + ".glb")
    bpy.ops.export_scene.gltf(
        filepath=path,
        export_format="GLB",
        use_selection=True,
        export_apply=True,
        export_yup=True,
        export_animations=False,
        export_skins=False,
        export_materials="EXPORT",
        export_normals=True,
    )
    bpy.data.objects.remove(obj)
    bpy.data.meshes.remove(mesh)

    raw = open(path, "rb").read()
    digest = hashlib.sha256(raw).hexdigest()[:16]
    clen = int.from_bytes(raw[12:16], "little")
    doc = json.loads(raw[20:20 + clen])
    acc = doc["meshes"][0]["primitives"][0]["attributes"]["POSITION"]
    lo, hi = doc["accessors"][acc]["min"], doc["accessors"][acc]["max"]
    print(f"  hand/{name}.glb  {len(part_verts)} verts  "
          f"min=({lo[0]:.3f},{lo[1]:.3f},{lo[2]:.3f}) "
          f"max=({hi[0]:.3f},{hi[1]:.3f},{hi[2]:.3f}) hash={digest}")
    return path, digest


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
    global WORLD_WRIST
    argv = sys.argv
    rest = argv[argv.index("--") + 1:] if "--" in argv else []
    out_root = None
    manifest = None
    i = 0
    while i < len(rest):
        if rest[i] == "--manifest" and i + 1 < len(rest):
            manifest = os.path.abspath(rest[i + 1]); i += 2
        else:
            out_root = os.path.abspath(rest[i]); i += 1
    if not out_root:
        out_root = os.path.abspath(os.path.join(os.path.dirname(bpy.data.filepath), "..", "..", "..", "Samples"))

    arm = bpy.data.objects['Huesos Mano']
    hand = bpy.data.objects['Mano']
    material = hand.material_slots[0].material if hand.material_slots else None
    WORLD_WRIST = arm.matrix_world @ arm.data.bones['Bone'].tail_local
    print("wrist", tuple(round(v, 4) for v in WORLD_WRIST), "scale", SCALE)

    quats = closed_controls(arm)

    # Right hand: partially closed grip.
    apply_pose(arm, quats, GRIP_CLOSURE)
    r_verts, r_faces = evaluated_mesh(hand)
    r_path, r_hash = export_hand("hand_lowpoly_01_r", r_verts, r_faces, material, False, out_root)
    grip_part = to_part(GRIP_MODEL_CENTRE)
    print("  grip centre (part frame) = (%.4f, %.4f, %.4f)" % (grip_part.x, grip_part.y, grip_part.z))

    # Left hand: open / relaxed.
    apply_pose(arm, quats, 0.0)
    l_verts, l_faces = evaluated_mesh(hand)
    l_path, l_hash = export_hand("hand_lowpoly_01", l_verts, l_faces, material, True, out_root)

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
