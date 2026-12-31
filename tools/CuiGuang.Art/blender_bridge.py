"""Headless Blender adapter. No startup file, source edits or project scripts."""
import bpy
import os
import sys

source, target, mode = sys.argv[sys.argv.index("--") + 1:]
ext = os.path.splitext(source)[1].lower()
if ext == ".blend":
    bpy.ops.wm.open_mainfile(filepath=source, load_ui=False, use_scripts=False)
else:
    bpy.ops.wm.read_factory_settings(use_empty=True)
    if ext == ".fbx":
        if hasattr(bpy.ops.wm, "fbx_import"):
            bpy.ops.wm.fbx_import(filepath=source)
        else:
            bpy.ops.import_scene.fbx(filepath=source, use_anim=False)
    else:
        bpy.ops.import_scene.gltf(filepath=source)

meshes = [o for o in bpy.context.scene.objects if o.type == "MESH"]
if not meshes:
    raise RuntimeError("No mesh in input scene")
if any(o.find_armature() or o.data.shape_keys for o in meshes):
    raise RuntimeError("Bake armatures and shape keys before static conversion")
if mode == "uv":
    bpy.ops.object.select_all(action="DESELECT")
    for obj in meshes:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = meshes[0]
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    result = bpy.ops.uv.smart_project(angle_limit=1.151917, island_margin=0.006)
    bpy.ops.object.mode_set(mode="OBJECT")
    if "FINISHED" not in result or not all(obj.data.uv_layers for obj in meshes):
        raise RuntimeError("UV unwrapping failed")

if target.endswith(".blend"):
    bpy.ops.file.pack_all()
    bpy.ops.wm.save_as_mainfile(filepath=target, copy=True)
elif target.endswith(".fbx"):
    bpy.ops.export_scene.fbx(filepath=target, bake_anim=False, object_types={"MESH", "EMPTY"},
                             path_mode="COPY", embed_textures=True)
else:
    bpy.ops.export_scene.gltf(filepath=target, export_format="GLB", export_apply=True,
                              export_animations=False, export_skins=False, export_morph=False)
