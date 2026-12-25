"""
Export a single per-part source blend to its runtime GLB (+ manifest entry).

Headless:
    blender -b "<part>.blend" -P export_one.py -- "<out-root>" [--manifest "<parts.json>"]

<out-root> is the library root that receives parts/<folder>/<id>.glb
(default: V12.Avatar/Samples, derived from the blend's location under
V12.Avatar/Source/parts/). Part metadata (id, slot, folder, bone, anchor,
objects, rotation) is read from the scene custom property "v12_part",
stamped by split_parts.py or stamp_part.py - loud failure if absent.

With --manifest, the part's entry is upserted into that parts.json
(sorted by id) with a fresh hash, so a contributor only ever touches
their own blend, GLB, and manifest entry. Prints V12_EXPORT_OK on
success (Blender exits 0 even when a script raises, so callers match
this token instead of the exit code).
"""

import bpy
import json
import os
import sys
import traceback

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import export_parts  # noqa: E402


def parse_args():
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
    return out_root, manifest


def default_out_root():
    # <V12.Avatar>/Source/parts/<folder>/<id>.blend -> <V12.Avatar>/Samples
    folder_dir = os.path.dirname(os.path.abspath(bpy.data.filepath))
    avatar_root = os.path.abspath(os.path.join(folder_dir, "..", "..", ".."))
    return os.path.join(avatar_root, "Samples")


def part_from_scene():
    raw = bpy.context.scene.get("v12_part")
    if not raw:
        raise RuntimeError(
            'scene has no "v12_part" metadata: stamp it with stamp_part.py '
            "(see V12.Avatar/Source/README.md)")
    part = json.loads(raw)
    for key in ("id", "slot", "folder", "bone", "anchor"):
        if key not in part:
            raise RuntimeError(f"v12_part is missing required key {key!r}: {part}")
    if not part.get("objects"):
        part["objects"] = [o.name for o in bpy.data.objects if o.type in {"MESH", "CURVE"}]
    for vec_key in ("rotation", "offset"):
        if vec_key in part and (len(part[vec_key]) != 3
                                or any(not isinstance(v, (int, float)) for v in part[vec_key])):
            raise RuntimeError(f"v12_part {vec_key} must be 3 numbers, got {part[vec_key]!r} "
                               "(re-stamp with stamp_part.py)")
    return part


def upsert_manifest(manifest_path, entry):
    if os.path.exists(manifest_path):
        with open(manifest_path, encoding="utf-8") as f:
            manifest = json.load(f)
    else:
        manifest = {"id": "core-avatars", "version": 1, "bones": export_parts.BONES, "parts": []}
    manifest.setdefault("bones", export_parts.BONES)
    parts = [p for p in manifest.get("parts", []) if p.get("id") != entry["id"]]
    parts.append(entry)
    parts.sort(key=lambda p: p["id"])
    manifest["parts"] = parts
    os.makedirs(os.path.dirname(manifest_path), exist_ok=True)
    with open(manifest_path, "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=2)
        f.write("\n")
    print(f"  manifest updated: {manifest_path}")


def main():
    try:
        out_root, manifest = parse_args()
        if not out_root:
            out_root = default_out_root()
        part = part_from_scene()
        entry = export_parts.export_part(part, out_root)
        if entry is None:
            raise RuntimeError(f"export produced nothing for part {part['id']!r} "
                               "(objects named in v12_part not found in this file?)")
        if manifest:
            upsert_manifest(manifest, entry)
        print(f"V12_EXPORT_OK {entry['id']} {entry['model']} hash={entry['hash']}")
    except Exception:
        traceback.print_exc()
        print("V12_EXPORT_FAIL")


if __name__ == "__main__":
    main()
