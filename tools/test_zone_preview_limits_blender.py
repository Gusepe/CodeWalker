"""Test preview bounds and repeated HD conversion with real Sollumz XMLs.

blender -b --factory-startup --python this.py -- PACKAGE ADDONS OUTPUT
"""
import copy
import importlib.util
import json
import shutil
import sys
import time
import uuid
from pathlib import Path

import bpy
from mathutils import Matrix, Quaternion, Vector

package, addons, output = map(Path, sys.argv[sys.argv.index("--") + 1:][:3])
output = output / uuid.uuid4().hex[:8]
output.mkdir(parents=True)
sys.path.insert(0, str(addons))
bpy.ops.preferences.addon_enable(module="Sollumz")
spec = importlib.util.spec_from_file_location("zone_preview_limits", Path(__file__).with_name("import_zone_package.py"))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
module.register()
native = importlib.import_module("Sollumz.ydr.ydrimport")
original_converter = native.convert_object_to_asset


def forbidden_native_converter(*args, **kwargs):
    raise AssertionError("Native conversion would generate uncontrolled mesh preview jobs")


native.convert_object_to_asset = forbidden_native_converter

target = output / "package"
shutil.copytree(package, target)
manifest_path = target / "manifest.json"
manifest = json.loads(manifest_path.read_text())
manifest["name"] = "template_test"
template = copy.deepcopy(manifest["references"][0])
template.update(archetype="prop_test_cube", asset_name="sollumz_cube", asset_type="drawable")
manifest["references"] = [{**template, "position": [i * 10, i * 2, i],
                           "rotation_xyzw": [0, 0, 0, 1] if i % 2 == 0 else [0, 0, .707106781, .707106781],
                           "scale": [1 + i * .2] * 3} for i in range(4)]
for ref, flags in zip(manifest["references"][:3], (68681740, 4, 0x80000004)):
    ref["entity_placement"] = {"flags": flags, "guid": "1784341602", "parentIndex": 69,
                               "numChildren": 0, "lodDist": 79, "lodLevel": "LODTYPES_DEPTH_HD",
                               "priorityLevel": "PRI_REQUIRED"}
manifest["references"][3].pop("entity_placement", None)
manifest_path.write_text(json.dumps(manifest))
instances = module.import_package(target, addons / "Sollumz/tests/assets")
assert native.convert_object_to_asset is forbidden_native_converter
native.convert_object_to_asset = original_converter
assert instances[0]["rq_zone_template_reuses"] == 3
props = sorted([obj for obj in instances[0].instance_collection.all_objects if obj.get("rq_zone_archetype") == "prop_test_cube"], key=lambda obj: obj.location.x)
assert len(props) == 4 and len({obj.data for obj in props}) == 4
for prop, ref in zip(props[:3], manifest["references"]):
    source = ref["entity_placement"]
    assert prop["rq_zone_source_guid"] == source["guid"]
    assert json.loads(prop["rq_zone_entity_placement"]) == {**source, "guid": "0", "parentIndex": -1}
assert "rq_zone_entity_placement" not in props[3], "A copy inherited another prop's placement"


def placement(ref):
    x, y, z, w = ref["rotation_xyzw"]
    return Matrix.LocRotScale(Vector(ref["position"]), Quaternion((w, x, y, z)), Vector(ref["scale"]))


canonical = placement(manifest["references"][0]).inverted() @ props[0].matrix_world
for obj, ref in zip(props, manifest["references"]):
    expected = placement(ref) @ canonical
    assert max(abs(obj.matrix_world[i][j] - expected[i][j]) for i in range(4) for j in range(4)) < 1e-5
before = [obj.data.vertices[0].co.copy() for obj in props]
props[0].data.vertices[0].co.x += 1
assert all(obj.data.vertices[0].co == point for obj, point in zip(props[1:], before[1:])), "Repeated prop meshes became linked"
print("PASS: repeated HD XML converted once; independent mesh data, rotations, scales and positions preserved", flush=True)

albedo_mesh = bpy.data.meshes.new("textured quad")
albedo_mesh.from_pydata([(-1,-1,0), (1,-1,0), (1,1,0), (-1,1,0)], [], [(0,1,2,3)])
uvs = albedo_mesh.uv_layers.new()
for loop, uv in zip(uvs.data, [(0,0), (1,0), (1,1), (0,1)]):
    loop.uv = uv
mat = bpy.data.materials.new("two-color material")
mat.use_nodes = True
tex = mat.node_tree.nodes.new("ShaderNodeTexImage")
tex.name = "DiffuseSampler"
tex.image = bpy.data.images.new("albedo test", 2, 1)
tex.image.pixels[:] = (1,0,0,1, 0,1,0,1)
albedo_mesh.materials.append(mat)
albedo_source = bpy.data.collections.new("albedo")
albedo_source["rq_zone_role"] = "base"
bpy.context.scene.collection.children.link(albedo_source)
albedo_source.objects.link(bpy.data.objects.new("albedo quad", albedo_mesh))
albedo_instance = bpy.data.objects.new("albedo", None)
albedo_instance.instance_type = "COLLECTION"
albedo_instance.instance_collection = albedo_source
bpy.context.scene.collection.objects.link(albedo_instance)
bpy.context.view_layer.update()
metrics = module.generate_zone_asset_preview(albedo_instance)
import numpy as np
pixels = np.array(albedo_instance.preview.image_pixels_float[:]).reshape(-1,4)
assert np.count_nonzero((pixels[:,0] > .5) & (pixels[:,1] < .05)) > 500
assert np.count_nonzero((pixels[:,1] > .5) & (pixels[:,0] < .05)) > 500
assert metrics["albedo_images"] == 1 and metrics["textured_fragments"] > 1000
print("PASS: base thumbnail samples both colors from the albedo image using face-corner UVs", flush=True)

source = bpy.data.collections.new("heavy_collision")
source["rq_zone_role"] = "collision"
bpy.context.scene.collection.children.link(source)
mesh = bpy.data.meshes.new("shared_test_cube")
mesh.from_pydata([(-1, -1, -1), (-1, -1, 1), (-1, 1, -1), (-1, 1, 1), (1, -1, -1), (1, -1, 1), (1, 1, -1), (1, 1, 1)], [],
                 [(0, 4, 6, 2), (1, 3, 7, 5), (0, 1, 5, 4), (2, 6, 7, 3), (0, 2, 3, 1), (4, 5, 7, 6)])
for i in range(20000):
    obj = bpy.data.objects.new(f"collision_{i:05}", mesh)
    source.objects.link(obj)
    obj.location = (i % 150 * 3, i // 150 * 3, 0)
instance = bpy.data.objects.new("heavy_collision_instance", None)
instance.instance_type = "COLLECTION"
instance.instance_collection = source
bpy.context.scene.collection.objects.link(instance)
bpy.context.view_layer.update()
before = (set(bpy.data.objects), set(bpy.data.meshes), set(bpy.data.scenes), set(bpy.data.cameras))
started = time.monotonic()
metrics = module.generate_zone_asset_preview(instance, object_budget=512, triangle_budget=4000, time_budget=12)
assert metrics["objects"] <= 512 and metrics["triangles"] <= 4000
assert time.monotonic() - started < 12
assert before == (set(bpy.data.objects), set(bpy.data.meshes), set(bpy.data.scenes), set(bpy.data.cameras))
pixels = tuple(instance.preview.image_pixels)
timed_out = False
try:
    module.generate_zone_asset_preview(instance, time_budget=1e-9)
except TimeoutError:
    timed_out = True
assert timed_out and tuple(instance.preview.image_pixels) == pixels
print(f"PASS: 20,000-object collection preview bounded to 512 objects/4,000 triangles, no scene or mesh copies; {metrics}", flush=True)
print("PASS: preview timeout preserves the existing image and asset", flush=True)
