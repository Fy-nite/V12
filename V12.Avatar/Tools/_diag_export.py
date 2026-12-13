"""Diagnose: does export_scene.gltf mutate object transforms?"""
import bpy
from mathutils import Vector

names = ["palm", "Cube.006", "Cube.007", "Cube.008", "Cube.009"]
objs = [bpy.data.objects[n] for n in names]

def show(tag):
    print(f"{tag}: " + " | ".join(
        f"{o.name} loc={tuple(round(v,3) for v in o.location)} "
        f"scale={tuple(round(v,3) for v in o.scale)} dim={tuple(round(v,3) for v in o.dimensions)}"
        for o in objs))

show("BEFORE")

snap = {o.name: (o.location.copy(), o.scale.copy()) for o in objs}
for o in objs:
    o.location = (o.location - Vector((0, 0, 0))) * 0.25
    o.scale = o.scale * 0.25

show("SCALED")

bpy.ops.object.select_all(action="DESELECT")
for o in objs:
    o.select_set(True)
bpy.context.view_layer.objects.active = objs[0]
bpy.ops.export_scene.gltf(filepath=bpy.path.abspath("//_diag.glb"), export_format="GLB",
                          use_selection=True, export_apply=True, export_yup=True,
                          export_animations=False)

show("AFTER EXPORT")

for name, (loc, scale) in snap.items():
    bpy.data.objects[name].location = loc
    bpy.data.objects[name].scale = scale

show("AFTER RESTORE")
