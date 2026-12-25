"""
Stamp part metadata onto the current scene (for new contributor parts).

Headless (after copying the nearest existing part blend and replacing
its objects). PowerShell safe form (no quoted JSON):
    blender -b "<new-part>.blend" -P stamp_part.py -- id=top_jacket_01 slot=Top folder=top bone=Chest anchor=bottom_center

A single JSON-object argument also works from cmd/bash:
    blender -b "<new-part>.blend" -P stamp_part.py -- '{"id":"top_jacket_01","slot":"Top","folder":"top","bone":"Chest","anchor":"bottom_center"}'

Required keys: id, slot, folder, bone, anchor. Optional: objects (list of
object names; defaults to every mesh/curve object in the file),
rotation ([x, y, z] degrees), exclude (object names), offset
([x, y, z] metres in bone space, applied by the runtime at assembly -
the placement fix-up knob; key=value form: offset=0,0.1,0). Valid slots and
bones are listed in V12.Avatar/Samples/parts.json and Docs/AVATAR.md.
"""

import bpy
import json
import sys
import traceback

REQUIRED = ("id", "slot", "folder", "bone", "anchor")


def main():
    try:
        argv = sys.argv
        rest = argv[argv.index("--") + 1:] if "--" in argv else []
        if not rest:
            raise RuntimeError("usage: stamp_part.py -- id=<id> slot=<slot> folder=<folder> "
                               "bone=<bone> anchor=<anchor> [objects=a,b] [rotation=x,y,z]")
        if rest[0].startswith("{"):
            part = json.loads("".join(rest))
        else:
            # key=value form: PowerShell strips quotes from native-command
            # arguments, so a JSON argument arrives unparseable there.
            part = {}
            for token in rest:
                key, sep, value = token.partition("=")
                if not sep:
                    raise RuntimeError(f"expected key=value argument, got {token!r}")
                if key == "objects":
                    part[key] = [v for v in value.split(",") if v]
                elif key in ("rotation", "offset"):
                    part[key] = [float(v) for v in value.split(",")]
                else:
                    part[key] = value
        for key in REQUIRED:
            if key not in part:
                raise RuntimeError(f"metadata is missing required key {key!r}")
        if not part.get("objects"):
            exclude = set(part.get("exclude", []))
            part["objects"] = [o.name for o in bpy.data.objects
                               if o.type in {"MESH", "CURVE"} and o.name not in exclude]
        if not part["objects"]:
            raise RuntimeError("no mesh/curve objects found to stamp")
        for vec_key in ("rotation", "offset"):
            if vec_key in part and len(part[vec_key]) != 3:
                raise RuntimeError(f"{vec_key} must have exactly 3 components: {part[vec_key]}")
        bpy.context.scene["v12_part"] = json.dumps(part)
        bpy.ops.wm.save_as_mainfile(filepath=bpy.data.filepath)
        print(f"V12_STAMP_OK {part['id']} slot={part['slot']} folder={part['folder']} "
              f"bone={part['bone']} anchor={part['anchor']} objects={part['objects']}")
    except Exception:
        traceback.print_exc()
        print("V12_STAMP_FAIL")


if __name__ == "__main__":
    main()
