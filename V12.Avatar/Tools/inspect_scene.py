"""Print the avatar scene's collections and mesh objects with enough data to
identify which collection is which slot.

Run:
    blender -b "<path-to-avatar.blend>" -P inspect_scene.py
"""

import bpy

print("=== SCENE ROOT COLLECTIONS ===")
for child in bpy.context.scene.collection.children:
    print(f"ROOT: {child.name}")

print("=== COLLECTIONS ===")
for c in bpy.data.collections:
    direct = [o for o in c.objects]
    print(f"COL: {c.name} | direct={len(direct)} | all={len(c.all_objects)} | "
          f"objs={', '.join(o.name for o in direct)}")
    for o in direct:
        d = o.dimensions
        loc = o.location
        print(f"   OBJ {o.name:<12} type={o.type:<8} parent={o.parent.name if o.parent else '-':<10} "
              f"loc=({loc.x:.2f},{loc.y:.2f},{loc.z:.2f}) "
              f"dim=({d.x:.2f},{d.y:.2f},{d.z:.2f}) "
              f"mods={[m.type for m in o.modifiers]} "
              f"vgroups={len(o.vertex_groups)} "
              f"mats={[s.material.name if s.material else '-' for s in o.material_slots]}")

print("=== ARMATURES ===")
for o in bpy.data.objects:
    if o.type == "ARMATURE":
        print(f"ARM: {o.name} bones={len(o.data.bones)} names={[b.name for b in o.data.bones][:24]}")
