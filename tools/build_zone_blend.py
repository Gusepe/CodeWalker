"""Private Blender worker used by CodeWalker.ZoneBlendBuilder.exe.

Import/save and previews run in separate fresh Blender processes. The supervisor
publishes the saved asset before starting previews and enforces phase timeouts.
"""
import argparse
import importlib.util
import hashlib
import json
import sys
import time
import traceback
import uuid
from pathlib import Path

import bpy
from mathutils import Vector


def write_result(path, result):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(".tmp")
    temporary.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
    temporary.replace(path)


def importer_module():
    spec = importlib.util.spec_from_file_location("rq_zone_worker_import", Path(__file__).with_name("import_zone_package.py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    module.register()
    return module


def save(path):
    Path(path).parent.mkdir(parents=True, exist_ok=True)
    # Keep an existing published blend untouched: save to a separate staging file.
    bpy.context.preferences.filepaths.save_version = 0
    result = bpy.ops.wm.save_as_mainfile(filepath=str(Path(path).resolve()), check_existing=False, compress=True)
    if "FINISHED" not in result:
        raise RuntimeError("Blender did not finish saving the asset")


def enable_sollumz(args):
    if args.addons:
        sys.path.insert(0, str(Path(args.addons).resolve()))
    try:
        bpy.ops.preferences.addon_enable(module="Sollumz")
    except Exception as exc:
        raise RuntimeError("Sollumz could not be enabled in this Blender. Select the Blender version and addon folder used for your imports.") from exc


def shader_signature():
    materials = {slot.material for obj in bpy.data.objects if obj.users for slot in obj.material_slots if slot.material}
    materials.update(material for material in bpy.data.materials if material.use_fake_user)
    nodes = sorted((material.name, sorted(node.bl_idname for node in material.node_tree.nodes))
                   for material in materials if material.use_nodes and material.node_tree)
    if any("NodeUndefined" in types for _, types in nodes):
        raise RuntimeError("Unregistered shader nodes: enable the same Sollumz version before opening the asset")
    return hashlib.sha256(json.dumps(nodes).encode("utf-8")).hexdigest()


def import_asset(args, module):
    # This is an isolated factory-startup process, never the user's open scene.
    bpy.data.batch_remove(tuple(bpy.data.objects))
    bpy.data.batch_remove(tuple(bpy.data.collections))
    bpy.context.view_layer.update()
    print("[Zone build] Importing " + args.input, flush=True)
    instances = module.import_package(args.input, args.originals, use_api=not bool(args.originals), api_endpoint=args.api)
    name = instances[0]["rq_zone_package"]
    catalog = str(uuid.UUID(args.catalog_id)) if args.catalog_id else str(uuid.uuid5(uuid.NAMESPACE_URL, "ragequit:zone-package:" + name))
    for instance in instances:
        instance.asset_mark()
        instance.asset_data.catalog_id = catalog
        instance.asset_data.description = f"CodeWalker {name}: {instance['rq_zone_role']}. Editable source collections share the local pivot."
        # Three instance assets in the browser. Their editable source collections
        # remain in the blend without duplicate asset-browser entries.
        instance.instance_collection.asset_clear()
    for obj in bpy.data.objects:
        if obj not in instances and obj.asset_data is not None:
            obj.asset_clear()
    print("[Zone build] Packing textures...", flush=True)
    bpy.ops.file.pack_all()
    unpacked = [image.name for image in bpy.data.images if image.source == "FILE" and not image.packed_file]
    if unpacked:
        raise RuntimeError("Some textures could not be packed: " + ", ".join(unpacked[:12]))
    warnings = json.loads(instances[0].get("rq_zone_warnings", "[]"))
    scene = bpy.context.scene
    scene.name = name
    scene["rq_zone_manifest"] = str(Path(args.input).resolve())
    scene["rq_zone_builder"] = 1
    scene["rq_zone_preview_status"] = "not_generated"
    scene["rq_zone_build_warnings"] = json.dumps(warnings, ensure_ascii=False)
    scene["rq_zone_shader_signature"] = shader_signature()
    mesh_points = [obj.matrix_world @ Vector(corner)
                   for obj in instances[0].instance_collection.all_objects if obj.type == "MESH" for corner in obj.bound_box]
    if mesh_points:
        low = Vector(tuple(min(p[i] for p in mesh_points) for i in range(3)))
        high = Vector(tuple(max(p[i] for p in mesh_points) for i in range(3)))
        for screen in bpy.data.screens:
            for area in screen.areas:
                if area.type == "VIEW_3D":
                    view = area.spaces.active
                    view.clip_end = 100000
                    view.region_3d.view_location = (low + high) / 2
                    view.region_3d.view_distance = max((high - low).length * 1.2, 2)
                    view.region_3d.view_rotation = Vector((1, -1, .75)).to_track_quat("Z", "Y")
    print("[Zone build] Saving asset before previews...", flush=True)
    save(args.output)
    return {"name": name, "catalog_id": catalog, "warnings": warnings, "instances": [obj.name for obj in instances],
            "objects": len(bpy.data.objects), "meshes": len(bpy.data.meshes), "images": len(bpy.data.images),
            "packed_images": sum(bool(image.packed_file) for image in bpy.data.images),
            "reused_hd": instances[0].get("rq_zone_template_reuses", 0)}


def previews(args, module):
    # Preserve the saved viewport and the asset browser when publishing previews.
    bpy.ops.wm.open_mainfile(filepath=str(Path(args.input).resolve()), load_ui=True, use_scripts=False)
    signature = shader_signature()
    if signature != bpy.context.scene.get("rq_zone_shader_signature", signature):
        raise RuntimeError("Shader node types changed while reopening the asset; original blend preserved")
    instances = [obj for obj in bpy.context.scene.objects if obj.get("rq_zone_manifest")
                 and obj.instance_type == "COLLECTION" and obj.get("rq_zone_role") in {"base", "collision", "lod"}]
    completed, warnings = [], []
    for instance in sorted(instances, key=lambda obj: obj.name):
        print("[Zone build] Preview: " + instance.name, flush=True)
        try:
            metrics = module.generate_zone_asset_preview(instance)
            completed.append({"name": instance.name, **metrics})
        except Exception as exc:
            warnings.append(f"{instance.name}: {exc}")
    if not completed:
        raise RuntimeError("No preview generated: " + "; ".join(warnings))
    bpy.context.scene["rq_zone_preview_status"] = "partial" if warnings else "complete"
    bpy.context.scene["rq_zone_preview_warnings"] = json.dumps(warnings, ensure_ascii=False)
    if shader_signature() != signature:
        raise RuntimeError("Preview changed the asset's shader nodes; original blend preserved")
    bpy.context.scene["rq_zone_shader_signature"] = signature
    save(args.output)
    return {"previews": completed, "warnings": warnings}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--phase", choices=("import", "previews"), required=True)
    parser.add_argument("--input", required=True)
    parser.add_argument("--output", required=True)
    parser.add_argument("--result", required=True)
    parser.add_argument("--addons", default="")
    parser.add_argument("--originals", default="")
    parser.add_argument("--catalog-id", default="")
    parser.add_argument("--api", default="127.0.0.1:5555")
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1:])
    started = time.monotonic()
    try:
        if args.phase == "import":
            # Blender initializes asset browser parameters when it draws the editor.
            # This empty template already has its Current File selection saved for headless builds.
            template = Path(__file__).with_name("zone_workspace.blend").resolve()
            bpy.ops.wm.open_mainfile(filepath=str(template), load_ui=True, use_scripts=False)
        enable_sollumz(args)
        if args.phase == "import" and importlib.util.find_spec("ragequit-blender") is not None:
            try:
                bpy.ops.preferences.addon_enable(module="ragequit-blender")
            except RuntimeError as exc:
                print(f"[Zone build] RageQuit unavailable: {exc}", flush=True)
        module = importer_module()
        data = import_asset(args, module) if args.phase == "import" else previews(args, module)
        write_result(args.result, {"success": True, "phase": args.phase, "seconds": round(time.monotonic() - started, 3),
                                   "blender": bpy.app.version_string, **data})
    except Exception as exc:
        write_result(args.result, {"success": False, "phase": args.phase, "error": str(exc), "traceback": traceback.format_exc()})
        traceback.print_exc()
        raise


if __name__ == "__main__":
    main()
