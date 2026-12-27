"""Export the rigged smooth hand source as canonical 22-bone V12 hand GLBs.

Run: blender -b "Hands + armature.blend" -P export_rigged_hand.py -- <out-root>
"""
import bpy
import hashlib
import json
import os
import sys
from mathutils import Matrix, Vector

SCALE_TARGET_HAND = 0.19   # wrist to middle fingertip, metres
MULTIRES_LEVEL = 1         # 1102 base verts -> ~4.4k skinned verts
SOURCE_PATH = None

RENAME = {
    "Bone.020": "Forearm",
    "Bone.016": "Palm",
    "Bone.021": "ThumbMetacarpal",
    "Bone.017": "ThumbProximal",
    "Bone.018": "ThumbIntermediate",
    "Bone.019": "ThumbDistal",
    "Bone.012": "IndexMetacarpal",
    "Bone": "IndexProximal",
    "Bone.001": "IndexIntermediate",
    "Bone.002": "IndexDistal",
    "Bone.013": "MiddleMetacarpal",
    "Bone.003": "MiddleProximal",
    "Bone.004": "MiddleIntermediate",
    "Bone.005": "MiddleDistal",
    "Bone.014": "RingMetacarpal",
    "Bone.006": "RingProximal",
    "Bone.007": "RingIntermediate",
    "Bone.008": "RingDistal",
    "Bone.015": "LittleMetacarpal",
    "Bone.009": "LittleProximal",
    "Bone.010": "LittleIntermediate",
    "Bone.011": "LittleDistal",
}
CONTROL = {"index control", "Major control", "Ring control", "Pinky control"}

SOURCES = [
    ("hand_lowpoly_01", "Hand_Left", "Hand.L", "Left"),
    ("hand_lowpoly_01_r", "Hand_Right", "Hand.R", "Right"),
]


def world_pos(arm, bname, tail=False):
    b = arm.data.bones[bname]
    p = b.tail_local if tail else b.head_local
    return arm.matrix_world @ p


def prepare(out_root):
    hashes = {}
    for name, arm_name, mesh_name, side in SOURCES:
        bpy.ops.wm.open_mainfile(filepath=SOURCE_PATH)
        bpy.context.scene.frame_set(1)
        arm = bpy.data.objects[arm_name]
        mesh = bpy.data.objects[mesh_name]

        # Rest pose: clear animation and all pose transforms/constraints.
        if arm.animation_data:
            arm.animation_data.action = None
        for pb in arm.pose.bones:
            for c in list(pb.constraints):
                pb.constraints.remove(c)
            pb.rotation_mode = "QUATERNION"
            pb.rotation_quaternion = (1, 0, 0, 0)
            pb.location = (0, 0, 0)
            pb.scale = (1, 1, 1)
        bpy.context.view_layer.update()

        # --- canonical basis from the rest geometry (in source world) ---
        wrist = world_pos(arm, "Bone.016")                       # Palm head
        f = (world_pos(arm, "Bone.005", True) - world_pos(arm, "Bone.013")).normalized()  # middle finger
        index_base = world_pos(arm, "Bone.012")
        little_base = world_pos(arm, "Bone.015")
        s = (index_base - little_base).normalized()              # little -> index (thumb side)
        palm_sign = 1.0 if side == "Right" else -1.0
        p = s.cross(f).normalized() * palm_sign                  # palm-out normal

        # Orthonormal target frame.
        y = f.normalized()
        z = (p - y * p.dot(y)).normalized()
        x = y.cross(z).normalized()
        z = x.cross(y).normalized()
        # Blender Z-up pre-export frame: +Z = fingers, -Y = palm out, +X = hand X.
        xb, yb, zb = x, -z, y
        rot_world_to_local = Matrix((
            (xb.x, xb.y, xb.z, 0.0),
            (yb.x, yb.y, yb.z, 0.0),
            (zb.x, zb.y, zb.z, 0.0),
            (0.0, 0.0, 0.0, 1.0),
        ))
        # rot_world_to_local has basis vectors as ROWS => its transform is R^T * v.
        middle_tip = world_pos(arm, "Bone.005", True)
        hand_len = (rot_world_to_local.to_3x3() @ (middle_tip - wrist)).z
        scale = SCALE_TARGET_HAND / max(1e-5, hand_len)
        G = Matrix.Scale(scale, 4) @ rot_world_to_local @ Matrix.Translation(-wrist)

        # --- strip everything except the one armature + mesh, clear controls ---
        for obj in list(bpy.data.objects):
            if obj not in (arm, mesh):
                bpy.data.objects.remove(obj, do_unlink=True)

        for obj in list(bpy.data.objects):
            obj.select_set(False)
        arm.select_set(True)
        bpy.context.view_layer.objects.active = arm
        bpy.ops.object.mode_set(mode="EDIT")
        ebones = arm.data.edit_bones
        for eb in list(ebones):
            if eb.name not in RENAME:
                ebones.remove(eb)
        for eb in ebones:
            eb.name = RENAME[eb.name]
        bpy.ops.object.mode_set(mode="OBJECT")

        # Vertex groups: Blender syncs group names on bone rename, so only
        # rename leftovers still using source bone names and drop controls.
        keep_names = set(RENAME.values())
        for vg in list(mesh.vertex_groups):
            if vg.name in RENAME:
                vg.name = RENAME[vg.name]
            if vg.name not in keep_names:
                mesh.vertex_groups.remove(vg)
        # Bake multires at the chosen level so the skinned vertices are smooth.
        for md in list(mesh.modifiers):
            if md.type == "MULTIRES":
                md.levels = MULTIRES_LEVEL
                md.render_levels = MULTIRES_LEVEL
                for obj in list(bpy.data.objects):
                    obj.select_set(False)
                mesh.select_set(True)
                bpy.context.view_layer.objects.active = mesh
                bpy.ops.object.modifier_apply(modifier=md.name)
                break

        # Transform armature + mesh into the canonical part frame and apply.
        arm_w = G @ arm.matrix_world
        mesh_w = G @ mesh.matrix_world
        mesh.parent = None
        mesh.matrix_world = mesh_w
        arm.matrix_world = arm_w
        for obj in list(bpy.data.objects):
            obj.select_set(False)
        arm.select_set(True)
        mesh.select_set(True)
        bpy.context.view_layer.objects.active = arm
        bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
        mesh.parent = arm
        mesh.matrix_parent_inverse = Matrix.Identity(4)
        mesh.matrix_world = Matrix.Identity(4)

        # Skin weights: max 4 influences, normalized.
        gidx = {vg.index: vg for vg in mesh.vertex_groups}
        gidx = {vg.index: vg for vg in mesh.vertex_groups}
        dropped = 0
        for v in mesh.data.vertices:
            ws = sorted(((g.weight, g.group) for g in v.groups if g.weight > 1e-6), reverse=True)
            kept = ws[:4]
            total = sum(w for w, _ in kept)
            if total <= 1e-9:
                continue
            keep_ids = {g for _, g in kept}
            for _, g in ws[4:]:
                dropped += 1
                gidx[g].remove([v.index])
            for w, g in kept:
                gidx[g].add([v.index], w / total, "REPLACE")

        # Strip unused vertex colours (the material is a flat skin tone).
        while len(mesh.data.color_attributes):
            mesh.data.color_attributes.remove(mesh.data.color_attributes[0])

        # Every mesh gets a UV set: the engine picks its triplanar fallback when
        # a model carries no UVs, and one hand without UVs then takes a
        # different material path from the other.
        if not mesh.data.uv_layers:
            uv = mesh.data.uv_layers.new(name="UVMap")
            for loop in mesh.data.loops:
                co = mesh.data.vertices[loop.vertex_index].co
                uv.data[loop.index].uv = (co.x * 4.0 + 0.5, co.z * 4.0)

        # Smooth import material.
        mesh.data.materials.clear()
        mat = bpy.data.materials.new("HandSkin")
        mat.use_nodes = True
        mat.use_backface_culling = False
        bsdf = mat.node_tree.nodes.get("Principled BSDF")
        if bsdf is not None:
            bsdf.inputs["Base Color"].default_value = (0.78, 0.72, 0.66, 1.0)
            bsdf.inputs["Roughness"].default_value = 0.62
        mesh.data.materials.append(mat)
        for poly in mesh.data.polygons:
            poly.use_smooth = True

        # Export.
        folder = os.path.join(out_root, "parts", "hand")
        os.makedirs(folder, exist_ok=True)
        path = os.path.join(folder, name + ".glb")
        for obj in list(bpy.data.objects):
            obj.select_set(obj in (arm, mesh))
        bpy.context.view_layer.objects.active = arm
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
        with open(path, "rb") as f:
            hashes[name] = hashlib.sha256(f.read()).hexdigest()[:16]
        print(f"EXPORTED {name}: verts={len(mesh.data.vertices)} polys={len(mesh.data.polygons)} dropped={dropped} scale={scale:.4f} path={path}")

    print("V12_HAND_EXPORT_OK")
    return hashes


def upsert_manifest(manifest_path, entries):
    with open(manifest_path, encoding="utf-8") as f:
        manifest = json.load(f)
    ids = {e["id"] for e in entries}
    parts = [p for p in manifest.get("parts", []) if p.get("id") not in ids]
    parts.extend(entries)

    # Keep the rigged hands as the default (first per slot), ahead of the
    # block-hand fallbacks.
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
    global SOURCE_PATH
    SOURCE_PATH = bpy.data.filepath
    hashes = prepare(out_root)
    if manifest:
        entries = [
            {
                "id": "hand_lowpoly_01",
                "slot": "HandLeft",
                "attach": "Bone",
                "model": "parts/hand/hand_lowpoly_01.glb",
                "anchorBone": "LeftHand",
                "anchorAtBoneTip": True,
                "scale": 1.0,
                "hash": hashes["hand_lowpoly_01"],
                "rotationZ": 90.0,
            },
            {
                "id": "hand_lowpoly_01_r",
                "slot": "HandRight",
                "attach": "Bone",
                "model": "parts/hand/hand_lowpoly_01_r.glb",
                "anchorBone": "RightHand",
                "anchorAtBoneTip": True,
                "scale": 1.0,
                "hash": hashes["hand_lowpoly_01_r"],
                "rotationZ": -90.0,
            },
        ]
        upsert_manifest(manifest, entries)
        print("manifest updated", manifest)
    print("V12_HAND_EXPORT_OK")


if __name__ == "__main__":
    main()






