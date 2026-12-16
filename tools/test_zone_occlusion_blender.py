"""Run in Blender with Sollumz enabled: --python this.py -- MIXED_OCCLUSION.ymap.xml WORK_DIR.

Exercises package import and Asset Browser append followed by Make Zone Package Editable.
The supplied fixture must contain at least one solid box and at least one model occluder.
"""
from collections import Counter
import importlib.util
import json
import math
from pathlib import Path
import struct
import sys
import tempfile
import xml.etree.ElementTree as ET

import bpy

source, work = map(Path, sys.argv[sys.argv.index("--") + 1:])
spec = importlib.util.spec_from_file_location("zone_import", Path(__file__).with_name("import_zone_package.py"))
zone = importlib.util.module_from_spec(spec)
spec.loader.exec_module(zone)
zone.register()


def geometry(xml, dz=0):
    root = ET.parse(xml)
    triangles = Counter()
    for model in root.findall("occludeModels/Item"):
        buf = bytes.fromhex(model.findtext("verts"))
        split = int(model.find("numVertsInBytes").get("value"))
        vertices = [(x, y, struct.unpack("f", struct.pack("f", z + dz))[0])
                    for x, y, z in struct.iter_unpack("<fff", buf[:split])]
        for indices in struct.iter_unpack("BBB", buf[split:]):
            tri = tuple(vertices[i] for i in indices)
            oriented = min(tri, tri[1:] + tri[:1], tri[2:] + tri[:2])
            triangles[(model.find("flags").get("value"), oriented)] += 1
    boxes = []
    for box in root.findall("boxOccluders/Item"):
        def get(tag):
            return int(box.find(tag).get("value"))
        cos, sin = get("iCosZ"), get("iSinZ")
        length = math.hypot(cos, sin)
        cos, sin = cos / length, sin / length
        boxes.append(sorted((round(get("iCenterX") / 4 + x * sin - y * cos, 4),
                             round(get("iCenterY") / 4 + x * cos + y * sin, 4),
                             get("iCenterZ") / 4 + z + dz)
                            for x in (-get("iLength") / 8, get("iLength") / 8)
                            for y in (-get("iWidth") / 8, get("iWidth") / 8)
                            for z in (-get("iHeight") / 8, get("iHeight") / 8)))
    return sorted(boxes), triangles


def export(directory, name):
    directory.mkdir()
    assert bpy.ops.sollumz.export_ymap(
        directory=str(directory), direct_export=True, use_custom_settings=True,
        export_ymaps_include="ALL", target_formats={"CWXML"}, target_versions={"GEN8"},
    ) == {"FINISHED"}
    return directory / (name + ".ymap.xml")


with tempfile.TemporaryDirectory(dir=work) as temporary:
    temp = Path(temporary)
    ymap = ET.parse(source)
    ymap.find("name").text = "fixture_occl"
    local = temp / "fixture_occl.ymap.xml"
    ymap.write(local)
    (temp / "manifest.json").write_text(json.dumps({
        "name": "fixture", "schema": "ragequit.zone-package", "version": 4,
        "assets": [], "references": [], "pivot_world": [0, 0, 0], "occlusion": "fixture_occl.ymap",
    }))
    instances = zone.import_package(temp, use_api=False)
    instance = next(obj for obj in instances if obj.get("rq_zone_role") == "collision")
    objects = list(instance.instance_collection.objects)
    assert {obj.sz_occluder_export_mode for obj in objects} == {"BOXES_ONLY", "MODELS_ONLY"}
    assert zone.repair_occlusion_map_links(objects) == 0
    expected = geometry(local)
    assert all(expected)
    assert geometry(export(temp / "original", "fixture_occl")) == expected

    # Appending only the instance simulates the asset browser. Scene-level map
    # entries do not come across, even when both source meshes are available.
    library = temp / "browser.blend"
    bpy.data.libraries.write(str(library), {instance})
    bpy.context.window.scene = bpy.data.scenes.new("City")
    with bpy.data.libraries.load(str(library), link=False) as (available, appended):
        appended.objects = [instance.name]
    drop = appended.objects[0]
    bpy.context.scene.collection.objects.link(drop)
    drop.hide_set(False)
    drop.location.z = 7
    drop.select_set(True)
    bpy.context.view_layer.objects.active = drop
    assert bpy.ops.ragequit.make_zone_editable() == {"FINISHED"}
    assert geometry(export(temp / "placed", "fixture_occl")) == geometry(local, dz=7)
    print("PASS: mixed occlusion preserved in the package and after a translated Asset Browser append.")
