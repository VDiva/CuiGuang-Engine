"""Headless Blender adapter. No startup file, source edits or project scripts."""
import bpy
import os
import sys

source, target = sys.argv[sys.argv.index("--") + 1:]
ext = os.path.splitext(source)[1].lower()
if ext == ".blend":
    bpy.ops.wm.open_mainfile(filepath=source, load_ui=False, use_scripts=False)
else:
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=source)

meshes = [o for o in bpy.context.scene.objects if o.type == "MESH"]
if not meshes:
    raise RuntimeError("No mesh in input scene")
if any(o.find_armature() or o.data.shape_keys for o in meshes):
    raise RuntimeError("Bake armatures and shape keys before static conversion")

if target.endswith(".blend"):
    bpy.ops.file.pack_all()
    bpy.ops.wm.save_as_mainfile(filepath=target, copy=True)
else:
    bpy.ops.export_scene.gltf(filepath=target, export_format="GLB", export_apply=True,
                              export_animations=False, export_skins=False, export_morph=False)
