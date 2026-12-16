"""blender -b --factory-startup --python this.py -- PACKAGE ADDONS OUTPUT"""
import importlib.util
import json
import shutil
import sys
import uuid
from pathlib import Path

import bpy

package, addons, output = map(Path, sys.argv[sys.argv.index("--") + 1:][:3])
output = output / uuid.uuid4().hex[:8]
output.mkdir(parents=True)
root = output / "exports"
sys.path.insert(0, str(addons))
bpy.ops.preferences.addon_enable(module="Sollumz")


def load(name):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(name + ".py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


batch = load("import_all_zone_packages")
batch.register()
batch.register()
driver = batch.load_importer(root)
driver = batch.load_importer(root)
driver.tempfile.tempdir = str(output)


def make_package(folder, name):
    shutil.copytree(package, folder)
    path = folder / "manifest.json"
    manifest = json.loads(path.read_text(encoding="utf-8-sig"))
    manifest["name"] = name
    path.write_text(json.dumps(manifest), encoding="utf-8")
    return path


# Reverse folder order and add nesting to verify manifest names determine the order.
make_package(root / "a" / "nested", "building_10")
make_package(root / "z", "building_2")
failed = root / "failed.partial"
failed.mkdir()
(failed / "FAILED.txt").write_text("Export interrupted", encoding="utf-8")
invalid = root / "invalid"
invalid.mkdir()
(invalid / "manifest.json").write_text("not json", encoding="utf-8")
broken_path = make_package(root / "broken", "building_5")
broken = json.loads(broken_path.read_text())
broken["assets"][0]["xml"] = "missing.ydr.xml"
broken_path.write_text(json.dumps(broken))

_, candidates, skipped = batch.discover_packages(root)
assert [p["name"] for p in candidates] == ["building_2", "building_5", "building_10"]
assert len(skipped) == 2
# Verify the user's current directory without modifying it or importing its models.
_, user_packages, user_skipped = batch.discover_packages(batch.ROOT_DIRECTORY)
assert all(Path(item["path"]).is_file() and not (Path(item["path"]).parent / "FAILED.txt").exists() for item in user_packages)
print(f"PASS: {len(user_packages)} user packages discovered, {len(user_skipped)} invalid exports skipped; natural ordering and nested discovery", flush=True)

report = batch.run_batch(root, originals_directory=str(addons / "Sollumz/tests/assets"), generate_previews=True, importer=driver)
assert [p["name"] for p in report["imported"]] == ["building_2", "building_10"]
assert len(report["skipped"]) == 2 and len(report["failed"]) == 1
assert report["failed"][0]["name"] == "building_5"
assert "missing.ydr.xml" in report["failed"][0]["error"]
instances = [obj for obj in bpy.context.scene.objects if obj.get("rq_zone_manifest")]
assert len(instances) == 6
assert all(obj.parent is None and tuple(obj.users_collection) == (bpy.context.scene.collection,) for obj in instances)
assert {obj["rq_zone_package"] for obj in instances} == {"building_2", "building_10"}
groups = [coll for coll in bpy.context.scene.collection.children if coll.get("rq_zone_source_group")]
assert len(groups) == 2
for group in groups:
    assert len(group.children) == 3 and group.hide_render
    assert driver.find_layer_collection(bpy.context.view_layer.layer_collection, group).hide_viewport
    for source in group.children:
        assert source.instance_offset.length == 0
        assert source.preview and source.preview.is_image_custom
for name in ("building_2", "building_10"):
    items = [obj for obj in instances if obj["rq_zone_package"] == name]
    assert len({tuple(obj.location) for obj in items}) == 1
    for obj in items:
        assert obj.preview and obj.preview.is_image_custom
        assert obj.hide_get() == (obj["rq_zone_role"] != "base")
base = sorted([obj for obj in instances if obj["rq_zone_role"] == "base"], key=lambda obj: batch.natural_key(obj["rq_zone_package"]))
assert base[0].location.length == 0 and base[1].location.x > 0
assert set(bpy.context.selected_objects) == set(base)
assert bpy.context.active_object == base[0]
assert len(json.loads(bpy.data.texts[batch.REPORT_NAME].as_string())["imported"]) == 2
print("PASS: two real Sollumz package imports, failure continuation, previews, editable source groups, flat root instances, matching layer placements", flush=True)

before_objects = set(bpy.data.objects)
before_collections = set(bpy.data.collections)
before_selection = tuple(bpy.context.selected_objects)
before_locations = {obj: tuple(obj.location) for obj in instances}
again = batch.run_batch(root, originals_directory=str(addons / "Sollumz/tests/assets"), generate_previews=False, importer=driver)
assert not again["imported"] and len(again["failed"]) == 1 and len(again["skipped"]) == 4
assert before_objects == set(bpy.data.objects) and before_collections == set(bpy.data.collections)
assert before_selection == tuple(bpy.context.selected_objects)
assert all(tuple(obj.location) == location for obj, location in before_locations.items())
# New batches go to the right of previously imported, placed instances.
make_package(root / "new", "building_20")
third = batch.run_batch(root, originals_directory=str(addons / "Sollumz/tests/assets"), generate_previews=False, importer=driver)
assert [p["name"] for p in third["imported"]] == ["building_20"]
third_base = next(obj for obj in bpy.context.scene.objects if obj.get("rq_zone_package") == "building_20" and obj["rq_zone_role"] == "base")
assert third_base.location.x > base[1].location.x
assert all(tuple(obj.location) == location for obj, location in before_locations.items())
print("PASS: rerun skips duplicates and preserves prior placements/selection; added packages occupy a new grid block", flush=True)
make_package(root / "origin", "building_30")
at_origin = batch.run_batch(root, originals_directory=str(addons / "Sollumz/tests/assets"), generate_previews=False, grid=False, importer=driver)
assert [p["name"] for p in at_origin["imported"]] == ["building_30"]
assert all(obj.location.length == 0 for obj in bpy.context.scene.objects if obj.get("rq_zone_package") == "building_30")
print("PASS: grid can be disabled to keep all three instances at their local origin", flush=True)
# Collection-only asset data in a scene must also be handled by grid placement.
empty_collection = bpy.data.collections.new("empty_source")
empty = bpy.data.objects.new("empty_instance", None)
empty.instance_type = "COLLECTION"
empty.instance_collection = empty_collection
batch.arrange_grid([[third_base]], [empty])
bpy.data.objects.remove(empty)
bpy.data.collections.remove(empty_collection)
bpy.ops.wm.save_as_mainfile(filepath=str(output / "batch.blend"), check_existing=False)
print("PASS: batch report and imported scene saved to " + str(output / "batch.blend"), flush=True)
