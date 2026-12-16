"""Inspect a generated asset: blender -b --python this.py -- BLEND OUTPUT"""
import importlib.util
import json
import sys
from pathlib import Path

import bpy
from mathutils import Vector

blend, output = map(Path, sys.argv[sys.argv.index("--") + 1:][:2])
output.mkdir(parents=True, exist_ok=True)
bpy.ops.preferences.addon_enable(module="Sollumz")
if importlib.util.find_spec("ragequit-blender") is not None:
    bpy.ops.preferences.addon_enable(module="ragequit-blender")
bpy.ops.wm.open_mainfile(filepath=str(blend), load_ui=True)
window, = bpy.context.window_manager.windows
browser, viewport, properties, outliner = sorted(window.screen.areas, key=lambda a: (a.x, a.y))
assert [a.ui_type for a in (browser, viewport, properties, outliner)] == ["ASSETS", "VIEW_3D", "PROPERTIES", "OUTLINER"]
assert browser.x < viewport.x < outliner.x == properties.x and properties.y < outliner.y
assert abs(browser.y - viewport.y) <= 2 and abs(viewport.y - properties.y) <= 2
assert abs(browser.height - viewport.height) <= 2 and abs(viewport.y + viewport.height - outliner.y - outliner.height) <= 2
width = outliner.x + outliner.width - browser.x
assert abs(browser.width / width - .315) < .02 and abs(viewport.width / width - .445) < .02
assert abs(properties.height / viewport.height - .275) < .02
assert browser.spaces.active.params.asset_library_reference == "LOCAL"
assert not browser.spaces.active.params.filter_search
instances = [obj for obj in bpy.context.scene.objects if obj.instance_type == "COLLECTION" and obj.get("rq_zone_manifest")]
assert len(instances) == 3
for obj in instances:
    suffix = "assets" if obj["rq_zone_role"] == "base" else obj["rq_zone_role"]
    assert obj.name == f"{obj['rq_zone_package']}_{suffix}"
assert {obj for obj in bpy.data.objects if obj.asset_data is not None} == set(instances), "Source meshes leaked into the Asset Browser"
assert {obj["rq_zone_role"] for obj in instances} == {"base", "collision", "lod"}
assert all(obj.parent is None and tuple(obj.users_collection) == (bpy.context.scene.collection,) for obj in instances)
assert all(obj.asset_data and obj.asset_data.catalog_id != "00000000-0000-0000-0000-000000000000" for obj in instances)
assert len({obj.asset_data.catalog_id for obj in instances}) == 1
assert all(obj.instance_collection.asset_data is None for obj in instances), "Duplicate source collection assets"
groups = [collection for collection in bpy.context.scene.collection.children if collection.get("rq_zone_source_group")]
assert len(groups) == 1 and len(groups[0].children) == 3 and groups[0].hide_render
assert all(obj.instance_collection.instance_offset.length == 0 and obj.location.length == 0 for obj in instances)
assert all(image.packed_file for image in bpy.data.images if image.source == "FILE"), "Unpacked textures"
assert all(node.bl_idname != "NodeUndefined" for material in bpy.data.materials if material.use_nodes and material.node_tree for node in material.node_tree.nodes)
assert bpy.context.scene["rq_zone_preview_status"] in {"complete", "partial"}
manifest = json.loads(Path(bpy.context.scene["rq_zone_manifest"]).read_text(encoding="utf-8-sig"))
pivot = manifest["pivot_world"]
ring = [Vector((x - pivot[0], y - pivot[1])) for x, y in manifest["polygon_world"]]


def in_volume(p):
    if not manifest["min_z_world"] - .002 <= p.z + pivot[2] <= manifest["max_z_world"] + .002:
        return False
    crossings = 0
    for a, b in zip(ring, ring[1:] + ring[:1]):
        delta = b - a
        parameter = min(1., max(0., (p.xy - a).dot(delta) / delta.length_squared))
        if (p.xy - (a + parameter * delta)).length <= .002:
            return True
        if (a.y > p.y) != (b.y > p.y) and p.x < a.x + delta.x * (p.y - a.y) / delta.y:
            crossings += 1
    return crossings % 2 == 1


base = next(obj.instance_collection for obj in instances if obj["rq_zone_role"] == "base")
interiors = [obj for obj in base.objects if obj.get("rq_zone_interior")]
assert all(obj.parent is None and tuple(obj.users_collection) == (base,) for obj in interiors)
assert base.name == manifest["name"] + "__assets"
assets, = base.children
assert assets.name == "asset" and not assets.children
if hasattr(bpy.types.Collection, "ragequit_type"):
    assert base.ragequit_type == "ytyp" and assets.ragequit_type == "assets"
props, = [obj for obj in base.objects if obj.parent is None and not obj.get("rq_zone_interior")]
assert props.get("rq_zone_group") == "[PROPS]" and props.type == "EMPTY"
assert all(obj.get("rq_zone_import_reason") == "prop" for obj in props.children)
assert all(obj.get("rq_zone_group") != "[ASSETS]" for obj in base.all_objects)
assert all(tuple(obj.users_collection) == (assets,) and obj.get("rq_zone_import_reason") != "prop"
           and (obj.parent is None or obj.parent.name in assets.objects) for obj in assets.objects)
assert {obj for obj in base.all_objects if obj.get("rq_zone_archetype") and not obj.get("rq_zone_interior")
        and obj.get("rq_zone_import_reason") != "prop"} == {obj for obj in assets.objects if obj.parent is None}
for asset in manifest["assets"]:
    if asset["role"] != "base" or "_hd_" not in asset["file"]:
        continue
    imported = [obj for obj in base.all_objects if obj.get("rq_zone_source") == asset["xml"]]
    assert imported, f"Missing clipped HD: {asset['source']}"
    points = [obj.matrix_world @ v.co for obj in imported if obj.type == "MESH" for v in obj.data.vertices]
    assert all(in_volume(p) for p in points), f"HD extends past zone after import: {asset['source']}"
    print(f"PASS: {asset['source']} — {len(points)} Blender vertices inside the source zone")
for instance in instances:
    assert instance.preview and instance.preview.is_image_custom and tuple(instance.preview.image_size) == (256, 256)
    assert tuple(instance.preview.image_pixels) == tuple(instance.instance_collection.preview.image_pixels)
    image = bpy.data.images.new("inspect_preview", width=256, height=256, alpha=True)
    image.pixels[:] = instance.preview.image_pixels_float[:]
    image.file_format = "PNG"
    image.filepath_raw = str(output / (instance["rq_zone_role"] + ".png"))
    image.save()
    bpy.data.images.remove(image)
print("PASS: saved blend reopened; three instance assets/catalog, editable sources, packed textures, persisted thumbnails and local pivots", flush=True)
print(json.dumps({"objects": len(bpy.data.objects), "meshes": len(bpy.data.meshes), "images": len(bpy.data.images)}), flush=True)
