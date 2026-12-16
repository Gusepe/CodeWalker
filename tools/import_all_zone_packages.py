"""Run this file in Blender's Text Editor. Imports packages below ROOT_DIRECTORY.

Keep import_zone_package.py beside this file. Sollumz must be enabled and the
RageQuit API running, unless an original HD XML library is selected in the dialog.
"""
import importlib.util
import json
import math
import os
import re
import time
import traceback
from pathlib import Path

import bpy
from bpy.props import BoolProperty, StringProperty
from mathutils import Vector

ROOT_DIRECTORY = r"C:\Users\Perrin\Desktop\Nouveau dossier"
REPORT_NAME = "Zone Batch Import Report"


def natural_key(value):
    return tuple((1, int(part)) if part.isdigit() else (0, part.casefold())
                 for part in re.split(r"(\d+)", str(value)))


def path_key(value):
    return os.path.normcase(str(Path(bpy.path.abspath(str(value))).resolve()))


def discover_packages(root):
    root = Path(bpy.path.abspath(str(root))).resolve()
    if not root.is_dir():
        raise ValueError(f"Package folder does not exist: {root}")
    packages, skipped = [], []

    def walk_error(exc):
        skipped.append({"path": str(exc.filename), "reason": str(exc)})

    for directory, dirs, files in os.walk(root, followlinks=False, onerror=walk_error):
        dirs.sort(key=natural_key)
        folder = Path(directory)
        filenames = {name.casefold(): name for name in files}
        if "failed.txt" in filenames:
            skipped.append({"path": str(folder), "reason": "FAILED.txt: incomplete export; export it again in CodeWalker"})
            dirs[:] = []
            continue
        if "manifest.json" not in filenames:
            if any(name.endswith("_occl.ymap.xml") for name in filenames):
                skipped.append({"path": str(folder), "reason": "Missing manifest.json"})
            continue
        path = folder / filenames["manifest.json"]
        try:
            manifest = json.loads(path.read_text(encoding="utf-8-sig"))
            if manifest.get("schema") != "ragequit.zone-package" or manifest.get("version") not in {1, 2, 3, 4}:
                raise ValueError("Unsupported zone package manifest")
            name = manifest["name"]
            if not isinstance(name, str) or not name.strip():
                raise ValueError("Missing package name")
            packages.append({"path": str(path), "name": name})
        except Exception as exc:
            skipped.append({"path": str(path), "reason": str(exc)})
    packages.sort(key=lambda item: (natural_key(item["name"]), natural_key(item["path"])))
    return root, packages, skipped


def load_importer(root):
    # The latest shared importer takes precedence over copies in older packages.
    candidates = [Path(__file__).resolve().with_name("import_zone_package.py"), root / "import_zone_package.py"]
    for source in dict.fromkeys(candidates):
        if source.is_file():
            spec = importlib.util.spec_from_file_location("rq_zone_batch_importer", source)
            module = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(module)
            module.register()
            return module
    raise ValueError("Keep import_zone_package.py beside import_all_zone_packages.py")


def package_bounds(instances):
    base = next(item for item in instances if item["rq_zone_role"] == "base")
    source = base.instance_collection
    points = [obj.matrix_world @ Vector(corner) - source.instance_offset
              for obj in source.all_objects if obj.type in {"MESH", "CURVE", "SURFACE", "FONT", "META", "VOLUME"}
              for corner in obj.bound_box]
    if not points:
        return Vector((-1, -1, -1)), Vector((1, 1, 1))
    return (Vector(tuple(min(p[axis] for p in points) for axis in range(3))),
            Vector(tuple(max(p[axis] for p in points) for axis in range(3))))


def arrange_grid(groups, existing):
    if not groups:
        return
    bounds = [package_bounds(instances) for instances in groups]
    # A common cell envelope accounts for buildings with an off-center pivot.
    min_x, min_y = min(a.x for a, _ in bounds), min(a.y for a, _ in bounds)
    max_x, max_y = max(b.x for _, b in bounds), max(b.y for _, b in bounds)
    step_x, step_y = max_x - min_x + 20, max_y - min_y + 20
    columns = math.ceil(math.sqrt(len(groups)))
    start_x = 0
    if existing:
        # Existing source coordinates are in the instance's local package frame.
        # Include placements when choosing the space to the right of old batches.
        right_edge = max(((instance.matrix_world @ (obj.matrix_world @ Vector(corner) - instance.instance_collection.instance_offset)).x
                          for instance in existing
                          for obj in instance.instance_collection.all_objects if obj.type == "MESH"
                          for corner in obj.bound_box), default=0)
        start_x = max(0, right_edge + 20 - min_x)
    for index, instances in enumerate(groups):
        location = (start_x + (index % columns) * step_x, -(index // columns) * step_y, 0)
        for instance in instances:
            instance.location = location
    bpy.context.view_layer.update()


def run_batch(directory, *, originals_directory="", use_api=True, api_endpoint="", generate_previews=True,
              skip_existing=True, grid=True, importer=None):
    root, packages, skipped = discover_packages(directory)
    importer = importer or load_importer(root)
    scene = bpy.context.scene
    previous_selection = list(bpy.context.selected_objects)
    previous_active = bpy.context.view_layer.objects.active
    existing = [obj for obj in scene.objects if obj.get("rq_zone_role") == "base"
                and obj.instance_type == "COLLECTION" and obj.instance_collection]
    seen = {path_key(obj["rq_zone_manifest"]) for obj in scene.objects if obj.get("rq_zone_manifest")}
    report = {"root": str(root), "imported": [], "skipped": skipped, "failed": []}
    groups = []
    manager = bpy.context.window_manager
    manager.progress_begin(0, max(1, len(packages)))
    try:
        for index, package in enumerate(packages):
            manager.progress_update(index)
            path = package["path"]
            if skip_existing and path_key(path) in seen:
                report["skipped"].append({**package, "reason": "Already imported in this scene"})
                continue
            print(f"[Zone batch {index + 1}/{len(packages)}] {package['name']}", flush=True)
            started = time.monotonic()
            try:
                instances = importer.import_package(path, originals_directory, use_api=use_api, api_endpoint=api_endpoint)
            except Exception as exc:
                report["failed"].append({**package, "error": str(exc), "traceback": traceback.format_exc()})
                print(f"[Zone batch] FAILED: {package['name']}: {exc}", flush=True)
                continue
            groups.append(instances)
            seen.add(path_key(path))
            warnings = json.loads(instances[0].get("rq_zone_warnings", "[]"))
            if generate_previews:
                for instance in instances:
                    try:
                        importer.generate_zone_asset_preview(instance)
                    except Exception as exc:
                        warnings.append(f"Preview for {instance.name}: {exc}")
                for instance in instances:
                    instance["rq_zone_warnings"] = json.dumps(warnings, ensure_ascii=False)
            report["imported"].append({**package, "seconds": round(time.monotonic() - started, 1), "warnings": warnings,
                                       "instances": [instance.name for instance in instances]})
        if grid:
            arrange_grid(groups, existing)
        for obj in bpy.context.selected_objects:
            obj.select_set(False)
        if groups:
            for instances in groups:
                next(obj for obj in instances if obj["rq_zone_role"] == "base").select_set(True)
            bpy.context.view_layer.objects.active = next(obj for obj in groups[0] if obj["rq_zone_role"] == "base")
        else:
            for obj in previous_selection:
                if obj.name in bpy.context.view_layer.objects:
                    obj.select_set(True)
            bpy.context.view_layer.objects.active = previous_active
    finally:
        manager.progress_end()
        text = bpy.data.texts.get(REPORT_NAME) or bpy.data.texts.new(REPORT_NAME)
        text.clear()
        text.write(json.dumps(report, ensure_ascii=False, indent=2))
    print(f"[Zone batch] {len(report['imported'])} imported, {len(report['skipped'])} skipped, {len(report['failed'])} failed. Report: {REPORT_NAME}", flush=True)
    return report


class RQ_OT_import_all_zone_packages(bpy.types.Operator):
    bl_idname = "ragequit.import_all_zone_packages"
    bl_label = "Import All CodeWalker Zone Packages"
    bl_description = "Recursively import zone packages, sorted by name, with editable sources and collection instances"
    bl_options = {"REGISTER", "UNDO"}

    directory: StringProperty(name="Export folder", subtype="DIR_PATH", default=ROOT_DIRECTORY)
    originals_directory: StringProperty(name="Original HD XML folder", subtype="DIR_PATH",
        description="Optional XML library; leave empty to use the RageQuit API")
    use_api: BoolProperty(name="Fetch HD via RageQuit API", default=True)
    api_endpoint: StringProperty(name="RageQuit API address", description="Empty: use the RageQuit scene setting")
    generate_previews: BoolProperty(name="Generate asset previews", default=True)
    skip_existing: BoolProperty(name="Skip packages already imported", default=True)
    grid: BoolProperty(name="Arrange instances in a grid", default=True,
        description="Place each building's three instances together; source geometry keeps its original local pivot")

    def invoke(self, context, event):
        return context.window_manager.invoke_props_dialog(self, width=560)

    def draw(self, context):
        layout = self.layout
        for prop in ("directory", "originals_directory", "use_api", "api_endpoint", "generate_previews", "skip_existing", "grid"):
            layout.prop(self, prop)
        layout.label(text="Sources grouped per building; instances directly in Scene Collection.")
        layout.label(text="Failures are skipped. Details: Text Editor > Zone Batch Import Report.")

    def execute(self, context):
        try:
            report = run_batch(self.directory, originals_directory=self.originals_directory, use_api=self.use_api,
                               api_endpoint=self.api_endpoint, generate_previews=self.generate_previews,
                               skip_existing=self.skip_existing, grid=self.grid)
        except Exception as exc:
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}
        self.report({"WARNING"} if report["failed"] else {"INFO"},
                    f"{len(report['imported'])} imported, {len(report['skipped'])} skipped, {len(report['failed'])} failed. See {REPORT_NAME}. Save your blend file when finished.")
        return {"FINISHED"}


def register():
    old = bpy.types.Operator.bl_rna_get_subclass_py("RAGEQUIT_OT_import_all_zone_packages")
    if old is not None:
        bpy.utils.unregister_class(old)
    bpy.utils.register_class(RQ_OT_import_all_zone_packages)


if __name__ == "__main__":
    register()
    bpy.ops.ragequit.import_all_zone_packages("INVOKE_DEFAULT")
