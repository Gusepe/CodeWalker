"""Exercise project overrides and MLO placements from the --project-sources integration fixture."""
import importlib.util
import json
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

import bpy
from mathutils import Vector

package, addons = map(Path, sys.argv[sys.argv.index("--") + 1:])
sys.path.insert(0, str(addons))
bpy.ops.preferences.addon_enable(module="Sollumz")
spec = importlib.util.spec_from_file_location("zone_import", Path(__file__).with_name("import_zone_package.py"))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


def reject_vanilla(*args, **kwargs):
    raise AssertionError("Blender attempted to resolve a packaged project asset externally")


module.resolve_xml_originals = module.resolve_api_originals = reject_vanilla
manifest = json.loads((package / "manifest.json").read_text())
legacy = {
    "pivot_world": [100, 200, 50], "min_z_world": 49, "max_z_world": 55,
    "polygon_world": [[100, 200], [104, 200], [104, 201], [101, 201], [101, 204], [100, 204]],
    "interiors": [
        {"archetype": "boundary", "position": [1, 3, 5]},
        {"archetype": "inside", "position": [.5, 3, -1]},
        {"archetype": "outside_concavity", "position": [2, 2, 0]},
        {"archetype": "above", "position": [.5, 3, 6]},
        {"archetype": "explicit", "position": [2, 2, 0], "selection": "manual"},
    ],
}
assert [e["archetype"] for e in module.selected_interiors(legacy)] == ["boundary", "inside", "explicit"]
instances = module.import_package(package)
base = next(obj.instance_collection for obj in instances if obj.get("rq_zone_role") == "base")
rooms = [obj for obj in base.objects if obj.get("rq_zone_interior")]
assert len(rooms) == 3 and all(obj.name.endswith(" [INT]") and obj.parent is None and tuple(obj.users_collection) == (base,) for obj in rooms)
empty, = [obj for obj in rooms if obj.type == "EMPTY"]
assert empty.name == "missing_interior [INT]" and empty.location == Vector((2, 3, 4))
original, rotated = sorted((obj for obj in rooms if obj.type == "MESH"), key=lambda obj: obj.location.x)
assert not original.material_slots and original.data == rotated.data
assert original.location == Vector((1, 2, 3)) and rotated.location == Vector((2, 3, 4))
assert original.name == "int_gn_mlo_test [INT]"
assert (rotated.matrix_world.to_3x3() @ Vector((1, 0, 1)) - Vector((0, 1.25, 2))).length < 1e-5
assert any(s.startswith("project: ") and s.endswith(".ybn") for s in json.loads(original["rq_zone_sources"]))
# The reference MLO contains one translated set of BVH triangles. Compare all
# local points against the original collision data, well beyond the zone border.
source = ET.parse(package / manifest["interiors"][0]["collision_xml"])
geometry = source.find(".//Item[@type='GeometryBVH']")
center = Vector(tuple(float(geometry.find("GeometryCenter").get(k)) for k in "xyz"))
points = [Vector(tuple(map(float, line.split(",")))) + center for line in geometry.findtext("Vertices").splitlines() if line.strip()]
actual = [v.co.copy() for v in original.data.vertices]
assert all(min((a - p).length for a in actual) < 1e-4 for p in points)
assert len(original.data.polygons) == len(geometry.findall("Polygons/Triangle"))
props = [obj for obj in base.objects if obj.get("rq_zone_archetype") == "prop_roadcone02a"]
assert len(props) == 2 and sorted(obj.location.x for obj in props) == [2, 4]
for prop in props:
    assert prop.parent.get("rq_zone_group") == "[PROPS]"
    assert len(prop.data.polygons) == 12 and prop["rq_zone_loaded_xml"].endswith("prop_roadcone02a.ydr.xml")
    assert any(s.startswith("project: ") and s.endswith("prop_roadcone02a.ydr") for s in json.loads(prop["rq_zone_sources"]))
    assert any(s.endswith("project_textures.ytd") for s in json.loads(prop["rq_zone_sources"]))
collision = next(obj for obj in instances if obj.get("rq_zone_role") == "collision")
assert any(s.startswith("project: ") and s.endswith("hw1_23_0.ybn") for s in json.loads(collision["rq_zone_sources"]))
print("PASS: project cube overrides vanilla, full merged material-free MLO, pivot, scale, rotation, hi-only Empty, no API lookup.")
