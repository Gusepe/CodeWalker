"""Run in Blender's Text Editor with Sollumz enabled, then select manifest.json.

A package directory is also accepted and resolves to its manifest.json.

Generated geometry is already in the package frame. Project overrides and interior
bounds load from the package. Other original HD models use the RageQuit API or a
user-selected XML library. Placements and source paths come from the manifest.
This script never saves preferences or the current file.
"""
import json
import importlib
import struct
from contextlib import contextmanager
import tempfile
import time
import uuid
import xml.etree.ElementTree as ET
from pathlib import Path
from urllib import request, error
import bpy
from bpy.props import StringProperty, BoolProperty
from bpy_extras.io_utils import ImportHelper
from mathutils import Matrix, Quaternion, Vector, geometry


def resolve_manifest_path(manifest_path):
    if not str(manifest_path).strip():
        raise ValueError("Select a package folder or its manifest.json file")
    path = Path(bpy.path.abspath(str(manifest_path))).resolve()
    if path.is_dir():
        path = path / "manifest.json"
    if not path.is_file():
        raise ValueError(f"Package manifest not found: {path}. Select the package folder or its manifest.json file")
    return path


def reference_names(ref):
    return list(dict.fromkeys(n.lower() for n in (ref.get("asset_name"), ref["archetype"]) if n))


# Same naming rules as rage.api_entities_auto_check. Read its live list when
# RageQuit is enabled without changing the user's API entity selection list.
PROP_KEYWORDS = ("prop_", "_prop", "csx_", "cs_x_", "v_res_", "v_club_", "v_corp_",
                 "v_serv_", "v_ret_", "v_ind_", "v_ilev_", "v_med_")


def is_prop_name(name):
    operator = getattr(bpy.types, "RAGE_OT_api_entities_auto_check", None)
    keywords = getattr(operator, "ASSET_KEYWORD", PROP_KEYWORDS)
    return any(keyword in name.lower() for keyword in keywords)


def asset_import_policy(source, name, role="base"):
    """Return (import_as_asset, reason), before embedded bounds are stripped."""
    if role in {"lod", "slod1", "slod2", "slod3", "slod4"}:
        return True, "lod"
    if is_prop_name(name):
        return True, "prop"
    root = ET.parse(source).getroot()
    reasons = []
    if any(bound.get("type", "").lower() not in {"", "none", "null"} or len(bound)
           for bound in root.iter("Bounds")):
        reasons.append("collisions")
    if any(len(lights.findall("Item")) for lights in root.iter("Lights")):
        reasons.append("lights")
    counts = [sum(len(group.findall("Item")) for group in root.iter(tag))
              for tag in ("DrawableModelsHigh", "DrawableModelsMedium", "DrawableModelsLow", "DrawableModelsVeryLow")]
    if max(counts) > 1:
        reasons.append("multiple_models")
    if not any(counts) or root.tag not in {"Drawable", "Fragment"}:
        reasons.append("unsupported_asset_layout")
    return False, ",".join(reasons) if reasons else "simple_drawable"


@contextmanager
def quiet_sollumz_asset_conversion(enabled, fragment=False, clipped=False):
    """Use Sollumz's asset conversion without its per-mesh GPU preview jobs.

    The override is local to this import call and restored on every exit. It
    leaves the installed addon and its normal operators unchanged afterwards.
    """
    if not enabled and not clipped:
        yield
        return
    operator = bpy.types.Operator.bl_rna_get_subclass_py("SOLLUMZ_OT_import_assets")
    package = operator.__module__.rsplit(".", 1)[0] if operator else "Sollumz"
    native = importlib.import_module(package + ".ydr.ydrimport")
    if clipped:
        # Keep a native Drawable with all embedded LODs. Buffer subdivisions with
        # identical model settings can share one Drawable Model per LOD.
        create = native.create_drawable_models

        def clipped_models(drawable, *args, **kwargs):
            levels = drawable.models
            for level, models in levels.items():
                groups = {}
                for model in models:
                    key = (model.bone_index, model.render_bucket_mask, model.has_skin, model.matrix_count, model.flags)
                    if key in groups:
                        groups[key].geometries.extend(model.geometries)
                    else:
                        groups[key] = model
                levels[level] = list(groups.values())
            drawable.models = levels
            return create(drawable, *args, **kwargs)

        native.create_drawable_models = clipped_models
        try:
            yield
        finally:
            native.create_drawable_models = create
        return
    original = native.convert_object_to_asset
    # A YFT's extra drawable represents a different damage state. Keep the
    # pristine drawable and its physical children in a reusable single mesh.
    fragments = importlib.import_module(package + ".yft.yftimport") if fragment else None
    if fragments:
        create_drawable = fragments.create_frag_drawable
        def pristine_drawable(*args, damaged=False, **kwargs):
            return None if damaged else create_drawable(*args, **kwargs)

    def convert(name, root):
        root_transform = root.matrix_world.copy()
        children = list(root.children_recursive)
        models = [obj for obj in children if str(getattr(obj, "sollum_type", "")) == "sollumz_drawable_model"]
        # Sollumz activates each object's best available LOD individually.
        # A fragment can assign HD to one bone and its medium proxy to a
        # different bone, leaving both objects visible before the mesh join.
        for level in native.LODLevel:
            at_level = [obj for obj in models if obj.sz_lods.get_lod(level).mesh is not None]
            if at_level:
                models = at_level
                for obj in models:
                    obj.sz_lods.active_lod_level = level
                break
        others = [obj for obj in children if obj not in models]
        if not models:
            raise RuntimeError(f"No HD mesh found for {name}")
        joined = models[0] if len(models) == 1 else native.join_objects(models)
        transform = joined.matrix_world.copy()
        joined.parent = None
        joined.data.transform(root_transform.inverted_safe() @ transform)
        for modifier in list(joined.modifiers):
            if modifier.type == "ARMATURE":
                joined.modifiers.remove(modifier)
        for constraint in list(joined.constraints):
            joined.constraints.remove(constraint)
        for collection in tuple(joined.users_collection):
            collection.objects.unlink(joined)
        armature = root.data
        bpy.data.objects.remove(root, do_unlink=True)
        if armature is not None:
            bpy.data.armatures.remove(armature)
        for obj in others:
            bpy.data.objects.remove(obj, do_unlink=True)
        joined.name = name
        joined.data.name = name + ".mesh"
        joined.asset_mark()
        # Deliberately no ID.asset_generate_preview(): its render jobs can
        # accumulate for thousands of props, including in background Blender.
        return joined

    native.convert_object_to_asset = convert
    try:
        if fragments:
            fragments.create_frag_drawable = pristine_drawable
        yield
    finally:
        native.convert_object_to_asset = original
        if fragments:
            fragments.create_frag_drawable = create_drawable


def resolve_xml_originals(references, library):
    library = Path(bpy.path.abspath(str(library))).resolve()
    if not library.is_dir():
        raise ValueError(f"Original HD XML folder does not exist: {library}")
    index = {}
    for source in library.rglob("*.xml"):
        if source.is_file() and source.name.lower().endswith((".ydr.xml", ".yft.xml")):
            index.setdefault(source.name.lower(), []).append(source)
    originals, missing = [], []
    for ref in references:
        matches = []
        extension = ".yft.xml" if ref.get("asset_type") == "fragment" else ".ydr.xml"
        for asset_name in reference_names(ref):
            matches = index.get(asset_name + extension, [])
            if matches:
                break
        if len(matches) > 1:
            raise ValueError(f"Multiple originals for {ref['archetype']}; choose a folder with one version per model")
        if not matches:
            missing.append(ref["archetype"])
        else:
            originals.append((matches[0], ref))
    if missing:
        names = sorted(set(missing))
        raise ValueError(f"Missing original HD XML models ({len(names)}): " + ", ".join(names[:12]))
    return originals


def api_post(endpoint, route, payload, timeout):
    endpoint = endpoint.strip().rstrip("/")
    if not endpoint.startswith(("http://", "https://")):
        endpoint = "http://" + endpoint
    endpoint = endpoint.replace("localhost:", "127.0.0.1:")
    if not endpoint.endswith("/api"):
        endpoint += "/api"
    req = request.Request(endpoint + route, data=json.dumps(payload).encode("utf-8"),
                          headers={"Content-Type": "application/json"})
    try:
        # Match RageQuit's direct connection: do not send local requests to an OS proxy.
        with request.build_opener(request.ProxyHandler({})).open(req, timeout=timeout) as response:
            return json.load(response)
    except error.HTTPError as exc:
        raise RuntimeError(f"RageQuit API {route}: HTTP {exc.code}. Check the API game configuration.") from exc
    except (error.URLError, TimeoutError, OSError) as exc:
        raise RuntimeError(f"Cannot reach RageQuit API at {endpoint}. Start the API service used by RageQuit, "
                           "or select Original HD XML folder.") from exc


def resolve_api_originals(references, endpoint=None, cache_parent=None):
    scene = bpy.context.scene
    endpoint = endpoint or getattr(scene, "api_endpoint", "127.0.0.1:5555")
    names = sorted({name for ref in references for name in reference_names(ref)})
    settings = {
        "CustomPaths": [bpy.path.abspath(item.path) for item in getattr(scene, "api_custom_paths", []) if item.path.strip()],
        "ExcludeGameFiles": bool(getattr(scene, "api_exclude_game_files", False)),
    }
    if all(ref.get("model_source", "").startswith("game: ") for ref in references):
        settings = {"CustomPaths": [], "ExcludeGameFiles": False}
    print(f"[Zone package] Searching original HD models ({len(names)} names)...", flush=True)
    paths = api_post(endpoint, "/search-files", {
        "Filenames": names, "Filters": [".ydr", ".yft"], "MatchWholeWord": True, **settings,
    }, 60)
    if not isinstance(paths, list) or any(not isinstance(p, str) for p in paths):
        raise ValueError("Unexpected RageQuit search response; expected a list of file paths")
    index = {}
    for source in dict.fromkeys(paths):
        filename = source.replace("\\", "/").rsplit("/", 1)[-1].lower()
        index.setdefault(filename, []).append(source)
    selected, warnings, missing = {}, [], []
    for ref in references:
        extension = ".yft" if ref.get("asset_type") == "fragment" else ".ydr"
        matches = []
        for asset_name in reference_names(ref):
            matches = index.get(asset_name + extension, [])
            if matches:
                break
        origin = ref.get("model_source", "")
        if origin.startswith("game: "):
            recorded = origin[6:].replace("\\", "/").lower()
            if "/" in recorded:
                exact = [p for p in matches if p.replace("\\", "/").lower() == recorded]
                if not exact:
                    exact = [p for p in matches if Path(p).is_absolute()
                             and p.replace("\\", "/").lower().endswith("/" + recorded)]
                if len(exact) != 1:
                    raise ValueError(f"RageQuit could not identify the scanned game file {recorded} for {ref['archetype']}")
                matches = exact
        if not matches:
            missing.append(ref["archetype"])
            continue
        # Same search-order selection as the existing RageQuit bridge. Report
        # ambiguity explicitly: older manifests do not record the source archive.
        if len(matches) > 1:
            warning = f"Multiple HD sources for {ref['archetype']}; RageQuit search order selected: {matches[0]}"
            if warning not in warnings:
                warnings.append(warning)
                print("[Zone package] " + warning, flush=True)
        selected[matches[0]] = None
    if missing:
        raise ValueError("HD models not found by RageQuit: " + ", ".join(sorted(set(missing))[:12])
                         + ". Check API search paths, or use an Original HD XML folder (YDD entries need individual YDR XMLs).")
    # Keep the cache so external texture paths remain valid after saving/reopening Blender.
    cache_root = Path(cache_parent) if cache_parent else Path(tempfile.gettempdir()) / "ragequit-blender" / "zone-hd"
    cache_root.mkdir(parents=True, exist_ok=True)
    cache = cache_root / uuid.uuid4().hex
    # Inherit normal folder permissions. Windows mkdtemp uses owner-only access;
    # files created by an elevated API service would then be unreadable by Blender.
    cache.mkdir()
    print(f"[Zone package] Extracting {len(selected)} unique HD files with textures to {cache}", flush=True)
    response = api_post(endpoint, "/download-files", {
        "FullPaths": list(selected), "Output": str(cache), "Xml": True, "Textures": True,
        "ExcludeGameFiles": settings["ExcludeGameFiles"],
    }, 300)
    def check_errors(value):
        if isinstance(value, list):
            for item in value:
                check_errors(item)
        elif isinstance(value, dict):
            if value.get("error"):
                raise RuntimeError(f"RageQuit extraction failed: {value['error']}")
            check_errors(value.get("results", []))
    if not isinstance(response, list):
        raise ValueError("Unexpected RageQuit extraction response; expected a list")
    check_errors(response)
    originals = resolve_xml_originals(references, cache)
    (cache / "sources.json").write_text(json.dumps({"sources": list(selected), "warnings": warnings}, indent=2), encoding="utf-8")
    return originals, warnings, cache


def find_layer_collection(layer, collection):
    if layer.collection == collection:
        return layer
    for child in layer.children:
        found = find_layer_collection(child, collection)
        if found is not None:
            return found
    return None


def link_zone_sources(scene, collections, name, hide_sources=True):
    """Link the actual instance definitions, never copies of their objects."""
    collections = list(dict.fromkeys(collections))
    group = next((coll for coll in scene.collection.children if coll.get("rq_zone_source_group")
                  and any(source in tuple(coll.children) for source in collections)), None)
    new_group = group is None
    if new_group:
        group = bpy.data.collections.new(name + "_sources")
        group["rq_zone_source_group"] = True
        scene.collection.children.link(group)
    # Only the enclosing folder is disabled for rendering. Its child asset
    # collections stay renderable through their collection instances.
    group.hide_render = True
    added = []
    for source in collections:
        if source not in tuple(group.children):
            group.children.link(source)
            added.append(source)
        if source in tuple(scene.collection.children):
            scene.collection.children.unlink(source)
    for view_layer in scene.view_layers:
        view_layer.update()
        layer = find_layer_collection(view_layer.layer_collection, group)
        if layer is not None and (new_group or hide_sources):
            # Hide only this scene occurrence, not the underlying collections.
            layer.hide_viewport = True
        for source in added:
            if source.get("rq_zone_role") in {"collision", "lod"}:
                source_layer = find_layer_collection(view_layer.layer_collection, source)
                if source_layer is not None:
                    source_layer.hide_viewport = True
    return group


def selected_zone_instances(obj, selection=()):
    if obj is None:
        return []
    control = obj if obj.get("rq_zone_control") else obj.parent
    # Older imports use a shared control; new imports and Asset Browser drops
    # are independent instances directly in the scene collection.
    candidates = control.children if control and control.get("rq_zone_control") else dict.fromkeys([obj, *selection])
    return [item for item in candidates if item.instance_type == "COLLECTION" and item.instance_collection
            and item.instance_collection.get("rq_zone_role") in {"base", "collision", "lod"}]


def generate_zone_asset_preview(instance, *, triangle_budget=None, object_budget=2048, time_budget=12):
    """Bounded CPU thumbnail: no render scene, GPU, modifiers or geometry copies."""
    import numpy as np

    started = time.monotonic()
    deadline = started + time_budget

    def check_time():
        if time.monotonic() > deadline:
            raise TimeoutError(f"Preview exceeded {time_budget:g}s; the imported asset is intact")

    if not instance.is_editable:
        raise ValueError("Open the asset's source blend file to change its preview")
    source = instance.instance_collection
    if source is None:
        raise ValueError("Select a zone collection instance")
    if triangle_budget is None:
        triangle_budget = 60000 if source.get("rq_zone_role") == "base" else 24000
    if triangle_budget < 1 or object_budget < 1 or time_budget <= 0:
        raise ValueError("Preview budgets must be positive")
    originals = [obj for obj in source.all_objects if obj.type == "MESH" and len(obj.data.polygons)]
    preview_level = None

    def lod_geometry(objects):
        levels = {obj.get("rq_zone_lod_level") for obj in objects} - {None}
        order = {name: i for i, name in enumerate(("lod", "slod1", "slod2", "slod3", "slod4"))}
        candidates = []
        for level in sorted(levels, key=lambda name: order.get(name, 99)):
            candidates = [obj for obj in objects if obj.get("rq_zone_lod_level") == level]
            if sum(len(obj.data.polygons) for obj in candidates) <= triangle_budget:
                return candidates, level
        return candidates, level if levels else None

    if source.get("rq_zone_role") == "lod":
        chosen, preview_level = lod_geometry(originals)
        if chosen:
            originals = chosen
    elif source.get("rq_zone_role") == "base":
        # Respect individual Sollumz model visibility; the source folder's eye
        # and render exclusion must not prevent rendering the asset itself.
        originals = [obj for obj in originals if not obj.hide_get() and not obj.hide_render]
        if sum(len(obj.data.polygons) for obj in originals) > triangle_budget:
            peer = next((collection for collection in bpy.data.collections if collection.get("rq_zone_role") == "lod"
                         and collection.get("rq_zone_package") == source.get("rq_zone_package")), None)
            if peer is not None:
                chosen, preview_level = lod_geometry([obj for obj in peer.all_objects if obj.type == "MESH" and len(obj.data.polygons)])
                if chosen:
                    originals = chosen
    if not originals:
        raise ValueError(f"No geometry to preview in {source.name}")
    originals.sort(key=lambda obj: obj.name)
    if len(originals) > object_budget:
        # Spread samples across the collection and retain the largest meshes.
        largest = sorted(originals, key=lambda obj: len(obj.data.polygons), reverse=True)[:16]
        step = max(1, (len(originals) + object_budget - 1) // object_budget)
        originals = list(dict.fromkeys([*largest, *originals[::step]]))[:object_budget]
    check_time()
    direction = np.array((1., -1., .75)); direction /= np.linalg.norm(direction)
    right = np.cross((0., 0., 1.), direction); right /= np.linalg.norm(right)
    up = np.cross(direction, right)
    basis = np.column_stack((right, up, direction))
    bounds = np.array([tuple(obj.matrix_world @ Vector(corner)) for obj in originals for corner in obj.bound_box]) @ basis
    low, high = bounds.min(axis=0), bounds.max(axis=0)
    center = (low + high) / 2
    zoom = 222. / max(float((high - low)[:2].max()), .001)
    polygon_count = sum(len(obj.data.polygons) for obj in originals)
    stride = max(1, (polygon_count + triangle_budget - 1) // triangle_budget)
    pixels = np.zeros((256, 256, 4), dtype=np.float32)
    depth = np.full((256, 256), -np.inf)
    light = np.array((-.3, -.4, 1.)); light /= np.linalg.norm(light)
    textured = source.get("rq_zone_role") == "base"
    tint = np.array((.50, .65, .82) if source.get("rq_zone_role") == "collision" else (.72, .74, .77))
    materials, tiles = {}, {}
    texture_pixels = 0
    textured_fragments = 0

    def albedo(material):
        nonlocal texture_pixels
        if material in materials:
            return materials[material]
        nodes = material.node_tree.nodes if material.node_tree else ()
        images = {n.name: n for n in nodes if n.type == 'TEX_IMAGE' and n.image}
        node = next((images[key] for key in ("DiffuseSampler", "TextureSampler_layer0", "PlateBgSampler",
                                             "DiffuseSampler2", "TextureSampler") if key in images), None)
        bsdf = next((n for n in nodes if n.type == 'BSDF_PRINCIPLED'), None)
        base = bsdf.inputs["Base Color"] if bsdf else None
        if node is None and base and base.is_linked:
            linked = base.links[0].from_node
            if linked.type == 'TEX_IMAGE' and linked.image:
                node = linked
        color = np.array((base.default_value if base and not base.is_linked else material.diffuse_color)[:3])
        tile, uv_name = None, ""
        if node is not None:
            image = node.image
            if image not in tiles:
                width, height = image.size
                tile = None
                if width and height and image.channels == 4 and width * height <= 4096**2 and texture_pixels + width * height <= 64 * 1024**2:
                    texture_pixels += width * height
                    # Only the small tile stays cached. Scale unusually large images
                    # on a temporary datablock to bound the float transfer to Python.
                    small = None
                    try:
                        if width * height > 2048**2:
                            small = image.copy()
                            small.scale(min(width, 256), min(height, 256))
                        sampled = small or image
                        width, height = sampled.size
                        rgba = np.empty((height, width, 4), dtype=np.float32)
                        sampled.pixels.foreach_get(rgba.ravel())
                        # DDS albedos frequently tile many times across one terrain triangle.
                        # Average into small mip levels so one thumbnail pixel can cover many texels.
                        while max(rgba.shape[:2]) > 128:
                            h, w = rgba.shape[:2]
                            dy, dx = 1 + (h > 128), 1 + (w > 128)
                            rgba = rgba[:h // dy * dy, :w // dx * dx].reshape(h // dy, dy, w // dx, dx, 4).mean(axis=(1, 3))
                        tile = [rgba]
                        while min(rgba.shape[:2]) >= 2:
                            h, w = rgba.shape[:2]
                            rgba = rgba[:h // 2 * 2, :w // 2 * 2].reshape(h // 2, 2, w // 2, 2, 4).mean(axis=(1, 3))
                            tile.append(rgba)
                    finally:
                        if small is not None:
                            bpy.data.images.remove(small)
                tiles[image] = tile
            tile = tiles[image]
            vector = node.inputs.get("Vector")
            if vector and vector.is_linked and vector.links[0].from_node.type == 'UVMAP':
                uv_name = vector.links[0].from_node.uv_map
        alpha = bool(bsdf and bsdf.inputs["Alpha"].is_linked)
        if getattr(material, "sollum_type", "") == "sollumz_material_shader":
            alpha = material.shader_properties.renderbucket in {"ALPHA", "CUTOUT", "DECAL", "DISPLACEMENT_ALPHA"}
        materials[material] = tile, uv_name, color, alpha
        return materials[material]

    offset, triangles, fragments = 0, 0, 0
    for obj in originals:
        check_time()
        mesh = obj.data
        indices = range((-offset) % stride, len(mesh.polygons), stride)
        offset += len(mesh.polygons)
        transformed = {}
        slots = {}

        def vertex(index):
            if index not in transformed:
                transformed[index] = np.array(tuple(obj.matrix_world @ mesh.vertices[index].co))
            return transformed[index]

        for polygon_index in indices:
            check_time()
            polygon = mesh.polygons[polygon_index]
            vertices = polygon.vertices
            # GTA meshes are triangles. Fan larger faces within the same budget.
            for k in range(1, min(len(vertices) - 1, 128)):
                if triangles >= triangle_budget or fragments >= 12000000:
                    break
                points = np.array([vertex(vertices[i]) for i in (0, k, k + 1)])
                projected = (points @ basis - center)
                projected[:, :2] = projected[:, :2] * zoom + 127.5
                a, b, c = projected
                area = (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0])
                triangles += 1
                if abs(area) < .05:
                    continue
                minimum = np.maximum(np.floor(projected[:, :2].min(axis=0)).astype(int), 0)
                maximum = np.minimum(np.ceil(projected[:, :2].max(axis=0)).astype(int), 255)
                if np.any(maximum < minimum):
                    continue
                x0, y0 = minimum; x1, y1 = maximum
                yy, xx = np.mgrid[y0:y1 + 1, x0:x1 + 1]
                fragments += xx.size
                u = ((b[0] - xx) * (c[1] - yy) - (b[1] - yy) * (c[0] - xx)) / area
                v = ((c[0] - xx) * (a[1] - yy) - (c[1] - yy) * (a[0] - xx)) / area
                w = 1 - u - v
                z = u * a[2] + v * b[2] + w * c[2]
                buffer = depth[y0:y1 + 1, x0:x1 + 1]
                mask = (u >= -1e-6) & (v >= -1e-6) & (w >= -1e-6) & (z > buffer)
                if not mask.any():
                    continue
                normal = np.cross(points[1] - points[0], points[2] - points[0])
                normal /= max(np.linalg.norm(normal), 1e-12)
                if normal @ direction < 0:
                    normal = -normal
                shade = .32 + .68 * max(0., float(normal @ light))
                tile, uv, color, alpha = None, None, tint, False
                if textured and polygon.material_index < len(obj.material_slots):
                    slot = polygon.material_index
                    if slot not in slots:
                        material = obj.material_slots[slot].material
                        if material:
                            tile, uv_name, color, alpha = albedo(material)
                            uv = mesh.uv_layers.get(uv_name) or mesh.uv_layers.active
                        slots[slot] = tile, uv, color, alpha
                    tile, uv, color, alpha = slots[slot]
                patch = pixels[y0:y1 + 1, x0:x1 + 1]
                if tile is not None and uv is not None:
                    uv0, uv1, uv2 = (uv.data[polygon.loop_start + i].uv for i in (0, k, k + 1))
                    sy, sx = np.nonzero(mask)
                    v1, v2 = v[sy, sx], w[sy, sx]
                    tx = uv0.x + v1 * (uv1.x - uv0.x) + v2 * (uv2.x - uv0.x)
                    ty = uv0.y + v1 * (uv1.y - uv0.y) + v2 * (uv2.y - uv0.y)
                    du, dv = uv1 - uv0, uv2 - uv0
                    h, width = tile[0].shape[:2]
                    grad_x = (du * (c[1]-a[1]) - dv * (b[1]-a[1])) / area
                    grad_y = (dv * (b[0]-a[0]) - du * (c[0]-a[0])) / area
                    footprint = max(abs(grad_x.x)*width, abs(grad_y.x)*width, abs(grad_x.y)*h, abs(grad_y.y)*h)
                    level = tile[min(len(tile) - 1, max(0, int(footprint).bit_length() - 1))]
                    samples = level[((ty % 1) * level.shape[0]).astype(int) % level.shape[0],
                                    ((tx % 1) * level.shape[1]).astype(int) % level.shape[1]]
                    if alpha:
                        opaque = samples[:, 3] >= .35
                        sy, sx, samples = sy[opaque], sx[opaque], samples[opaque]
                    patch[sy, sx, :3] = np.clip(samples[:, :3] * (.65 + .35 * shade), 0, 1)
                    patch[sy, sx, 3] = 1
                    buffer[sy, sx] = z[sy, sx]
                    textured_fragments += len(sy)
                    continue
                patch[mask] = (*np.clip(color * shade, 0, 1), 1)
                buffer[mask] = z[mask]
        if triangles >= triangle_budget or fragments >= 12000000:
            break
    check_time()
    if not np.any(pixels[:, :, 3]):
        raise RuntimeError("Preview is empty; use Capture Screenshot Preview in the Asset Browser")
    icon = pixels.reshape(32, 8, 32, 8, 4).mean(axis=(1, 3))
    for target in [instance] + ([source] if source.is_editable else []):
        preview = target.preview_ensure()
        preview.image_size = (256, 256)
        preview.image_pixels_float[:] = pixels.ravel()
        preview.is_image_custom = True
        preview.icon_size = (32, 32)
        preview.icon_pixels_float[:] = icon.ravel()
        preview.is_icon_custom = True
    metrics = {"triangles": triangles, "objects": len(originals), "proxy_lod": preview_level,
               "albedo_images": sum(tile is not None for tile in tiles.values()), "textured_fragments": textured_fragments,
               "seconds": round(time.monotonic() - started, 3)}
    print(f"[Zone preview] {instance.name}: {metrics}", flush=True)
    return metrics


def placement_matrix(record):
    x, y, z, w = record["rotation_xyzw"]
    return Matrix.LocRotScale(Vector(record["position"]), Quaternion((w, x, y, z)), Vector(record["scale"]))


def interior_mesh(path, name):
    """Build a material-free mesh in the YBN's local frame, including nested composites and BVH primitives."""
    from szio import VPath
    from szio.gta5 import try_load_asset
    operator = bpy.types.Operator.bl_rna_get_subclass_py("SOLLUMZ_OT_import_assets")
    package = operator.__module__.rsplit(".", 1)[0]
    native = importlib.import_module(package + ".ybn.ybnimport")
    bound = try_load_asset(VPath(path))
    if bound is None:
        raise ValueError(f"Could not read the MLO collision: {path}")
    before = set(bpy.data.objects)
    old_meshes, old_materials = set(bpy.data.meshes), set(bpy.data.materials)
    vertices, faces = [], []

    def visit(part, parent, root=False):
        # The root of a YBN always lives in the MLO's own coordinate system.
        local = Matrix.Identity(4) if root else part.composite_transform.transposed()
        transform = parent @ local
        kind = part.bound_type.name
        if kind == "COMPOSITE":
            for child in part.children:
                if child is not None:
                    visit(child, transform)
            return
        obj = native.create_bound_object(part)
        if kind in {"BOX", "SPHERE", "CAPSULE", "CYLINDER", "DISC"}:
            transform = transform @ Matrix.Translation(part.centroid)
        elif kind == "PLANE":
            transform = transform @ obj.matrix_world
        obj.matrix_world = transform

    try:
        visit(bound, Matrix.Identity(4), root=True)
        bpy.context.view_layer.update()
        for obj in sorted(set(bpy.data.objects) - before, key=lambda item: item.name):
            if obj.type != "MESH":
                continue
            offset = len(vertices)
            matrix = obj.matrix_world
            vertices.extend(matrix @ v.co for v in obj.data.vertices)
            mirror = matrix.to_3x3().determinant() < 0
            for polygon in obj.data.polygons:
                face = [offset + i for i in polygon.vertices]
                faces.append(face[::-1] if mirror else face)
    finally:
        bpy.data.batch_remove(set(bpy.data.objects) - before)
        bpy.data.batch_remove([m for m in set(bpy.data.meshes) - old_meshes if not m.users])
        bpy.data.batch_remove([m for m in set(bpy.data.materials) - old_materials if not m.users])
    if not faces:
        raise ValueError(f"MLO collision contains no mesh faces: {path}")
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata(vertices, [], faces)
    mesh.update()
    return mesh


def preferred_references(references):
    # Older packages include coincident placements from both the game's YMAP
    # and a differently named project YMAP. A project YDR alone is not a placement override.
    def map_origin(ref):
        return next((s.split(":", 1)[0] for s in ref.get("sources", ()) if s.lower().endswith(".ymap")), "")

    def placement(ref):
        q = tuple(ref["rotation_xyzw"])
        return (ref["archetype"], tuple(ref["position"]), min(q, tuple(-v for v in q)), tuple(ref["scale"]))

    authored = {placement(ref) for ref in references if map_origin(ref) == "project"}
    if not authored:
        return references
    return [ref for ref in references if map_origin(ref) != "game" or placement(ref) not in authored]


def selected_interiors(manifest):
    entries = manifest.get("interiors", [])
    if all("selection" in entry for entry in entries):
        return entries

    # Before 1.4.2 the scan included nearby MLOs using their streaming bounds.
    # Placements in the manifest are local, but the outline and heights are world coordinates.
    px, py, pz = manifest["pivot_world"]
    ring = [Vector((x - px, y - py)) for x, y in manifest["polygon_world"]]
    triangles = [tuple(ring[i] for i in indices) for indices in geometry.tessellate_polygon([ring])]
    low, high = manifest["min_z_world"] - pz, manifest["max_z_world"] - pz
    selected = []
    for entry in entries:
        position = Vector(entry["position"])
        if "selection" in entry or (low - 1e-5 <= position.z <= high + 1e-5 and
                any(geometry.intersect_point_tri_2d(position.xy, *triangle) for triangle in triangles)):
            selected.append(entry)
        else:
            print(f"[Zone package] Skipping legacy MLO outside zone: {entry['archetype']}", flush=True)
    return selected


def recover_prop_placements(references, ymap, warnings):
    """Read placement extensions and fill scalar fields only for legacy references."""
    if not references or not ymap or not ymap.is_file():
        return
    if any("entity_placement" not in ref for ref in references):
        warnings.append("Legacy package: using its local YMAP for missing placements. "
                        "The original external LOD flag (8) requires the source YMAP.")
    candidates = {}
    items = ET.parse(ymap).findall("./entities/Item")
    for item in items:
        name = (item.findtext("archetypeName") or "").lower()
        pos = item.find("position")
        if pos is not None:
            key = (name, tuple(float(pos.get(axis)) for axis in "xyz"))
            candidates.setdefault(key, []).append(item)
    for ref in references:
        key = (ref["archetype"].lower(), tuple(ref["position"]))
        guid = ref.get("entity_placement", {}).get("guid")
        matches = []
        for item in candidates.get(key, ()):
            guid_node = item.find("guid")
            if guid is not None and (guid_node is None or guid_node.get("value") != str(guid)):
                continue
            rot = item.find("rotation")
            q = Quaternion((float(rot.get("w")), *(-float(rot.get(axis)) for axis in "xyz"))).normalized()
            source_q = ref["rotation_xyzw"]
            other = Quaternion((source_q[3], *source_q[:3])).normalized()
            if abs(q.dot(other)) < 0.999999 or any(abs(float(item.find(tag).get("value"))-scale) > 1e-6
                    for tag, scale in zip(("scaleXY","scaleZ"), (ref["scale"][0],ref["scale"][2]))):
                continue
            matches.append(item)
        index = ref.get("ymap_entity_index")
        if isinstance(index, int) and 0 <= index < len(items) and items[index] in matches:
            matches = [items[index]]
        if len(matches) != 1:
            warnings.append(f"Could not identify a unique YMAP placement for {key[0]} at {key[1]}")
            continue
        extensions = matches[0].find("extensions")
        if extensions is not None and len(extensions):
            ref["entity_extensions_xml"] = ET.tostring(extensions, encoding="unicode").strip()
        if "entity_placement" in ref:
            continue
        placement = {}
        for field, convert in (("guid", str), ("flags", int), ("parentIndex", int), ("numChildren", int),
                               ("lodDist", float), ("childLodDist", float), ("lodLevel", str), ("priorityLevel", str),
                               ("ambientOcclusionMultiplier", float), ("artificialAmbientOcclusion", float), ("tintValue", int)):
            node = matches[0].find(field)
            if node is not None:
                placement[field] = convert(node.get("value", node.text))
        ref["entity_placement"] = placement


def apply_prop_placement(obj, placement, warnings, extensions_xml=None):
    if "guid" in placement:
        obj["rq_zone_source_guid"] = str(placement["guid"])
    if extensions_xml:
        obj["rq_zone_entity_extensions"] = extensions_xml
    # Asset Browser placements are reusable. Keep the same effective record
    # for immediate application and for RageQuit's deferred load handler.
    placement = {**placement, "guid": "0", "parentIndex": -1, "numChildren": 0}
    obj["rq_zone_entity_placement"] = json.dumps(placement)
    entity = getattr(obj, "ragequit_entity", None)
    if entity is None:
        obj["rq_zone_placement_pending"] = True
        return
    for field, value in placement.items():
        if field in entity.bl_rna.properties:
            try:
                if field == "flags" and hasattr(entity, "set_unsigned_flags"):
                    entity.set_unsigned_flags(value)
                    if entity.flags & 0xffffffff == value:
                        continue
                setattr(entity, field, value)
                expected = struct.unpack("f", struct.pack("f", value))[0] if entity.bl_rna.properties[field].type == "FLOAT" else value
                if getattr(entity, field) == expected:
                    continue
            except (ValueError, TypeError, OverflowError):
                pass
            warnings.append(f"{obj.name}: RageQuit cannot represent {field}={value}. Original stored in rq_zone_entity_placement.")
    obj.ragequit_entity_tab = "ENTITY"
    if "rq_zone_placement_pending" in obj:
        del obj["rq_zone_placement_pending"]


def repair_occlusion_map_links(objects):
    """Keep the original Sollumz map/container links valid across Blender BYTE_STRING versions."""
    container = getattr(bpy.context.scene, "sz_maps_container", None)
    if not container:
        return 0
    objects = set(objects)
    repaired = 0
    for group in container.sz_maps.groups:
        for occluder in group.occluders:
            if not any(obj in objects for obj in occluder.linked_objects()):
                continue
            # Blender 5.0.0 can return a terminating NUL when reading a UUID.
            # Sollumz copies that UUID into a second BYTE_STRING, lengthening it
            # again. The exporter then silently drops this otherwise linked mesh.
            maps = [m for m in group.maps if m.uuid[:16] == occluder.map_data_uuid[:16]]
            if len(maps) != 1:
                raise ValueError(f"{occluder.name}: could not resolve the source occlusion map")
            for item, field, target in ((occluder, "map_data_uuid", maps[0].uuid),
                                        (occluder, "map_group_uuid", group.uuid),
                                        (maps[0], "map_group_uuid", group.uuid)):
                if getattr(item, field) != target:
                    setattr(item, field, target)
                    if getattr(item, field) != target and target[16:] == b"\x00":
                        setattr(item, field, target[:16])
                    if getattr(item, field) != target:
                        raise ValueError(f"{occluder.name}: could not restore {field}")
                    repaired += 1
    return repaired


def register_realized_occlusion(objects, package, created_groups):
    """Collection instances carry object data, while Sollumz stores YMAP ownership on the scene."""
    occlusion = [obj for obj in objects if obj.type == "MESH" and obj.get("rq_zone_role") == "occlusion"]
    if not occlusion:
        return
    operator = bpy.types.Operator.bl_rna_get_subclass_py("SOLLUMZ_OT_export_ymap")
    if operator is None:
        raise RuntimeError("Enable Sollumz with YMAP support to make this zone's occlusion editable")
    addon = operator.__module__.partition(".ymap_next")[0]
    maps = importlib.import_module(addon + ".ymap_next.properties.map").get_maps(create_if_missing=True)
    used = {m.name.lower() for group in maps.groups for m in group.maps}
    stem = package + "_occl"
    name = stem
    number = 1
    while name.lower() in used:
        name = f"{stem}_{number:03}"
        number += 1
    group = maps.new_group()
    created_groups.append((maps, group.uuid))
    group.name = name
    container = group.new_map()
    container.name = name
    occluder = group.new_occluder()
    occluder.name = name
    occluder.map_data_uuid = container.uuid
    occluder.linked_object = occlusion[0]
    for obj in occlusion[1:]:
        occluder.add_extra_linked_object(obj)
    # A placed source box can tilt or shear. Let Sollumz fall back to a
    # model if the transformed mesh no longer represents a native YMAP box.
    for obj in occlusion:
        if obj.sz_occluder_export_mode == "BOXES_ONLY":
            obj.sz_occluder_export_mode = "AUTO"
    repair_occlusion_map_links(occlusion)
    group.refresh_ui()


def apply_archetype_definition(obj, item, source, derived=False):
    """Keep the original YTYP item available even when RageQuit is disabled."""
    obj["rq_zone_archetype_xml"] = ET.tostring(item, encoding="unicode").strip()
    obj["rq_zone_ytyp_source"] = source
    obj["rq_zone_derived_archetype"] = derived
    arch = getattr(obj, "ragequit_archetype", None)
    obj["rq_zone_initial_export_name"] = obj.name
    if arch is None or not hasattr(arch, "load_zone_definition"):
        obj["rq_zone_archetype_pending"] = True
        return
    arch.load_zone_definition(item, derived)


def create_asset_collection(base):
    assets = bpy.data.collections.new("asset")
    base.children.link(assets)
    assets["rq_zone_asset_collection"] = True
    # Standalone Sollumz imports can run before RageQuit is enabled. Persist
    # its enum values in Blender's RNA storage so the add-on reads them later.
    temporary_type = not hasattr(bpy.types.Collection, "ragequit_type")
    if temporary_type:
        bpy.types.Collection.ragequit_type = bpy.props.EnumProperty(items=[
            ("none", "None", "", 0), ("ytyp", "YTYP", "", 1), ("assets", "Assets", "", 9),
        ])
    try:
        base.ragequit_type = "ytyp"
        assets.ragequit_type = "assets"
    finally:
        if temporary_type:
            del bpy.types.Collection.ragequit_type
    return assets


def import_package(manifest_path, originals_directory=None, *, use_api=True, api_endpoint=None, cache_parent=None):
    path = resolve_manifest_path(manifest_path)
    manifest = json.loads(path.read_text(encoding="utf-8-sig"))
    if manifest.get("schema") != "ragequit.zone-package" or manifest.get("version") not in {1, 2, 3, 4}:
        raise ValueError("Unsupported zone package manifest")
    if not hasattr(bpy.ops.sollumz, "import_assets"):
        raise RuntimeError("Enable Sollumz before importing a zone package")
    directory = path.parent
    name = manifest["name"]

    def source_file(filename):
        source = (directory / filename).resolve()
        if (source.parent != directory and directory / "zone_sources" not in source.parents) or not source.is_file():
            raise ValueError(f"Missing or invalid package file: {filename}")
        return source

    # Check files before touching the scene. XML works without native szio.
    table = []
    if manifest.get("archetype_definitions"):
        table = ET.parse(source_file(manifest["archetype_definitions"])).getroot().findall("definition")
    generated_types = {}
    local_ytyp = directory / (name + ".ytyp.xml")
    if local_ytyp.is_file():
        generated_types = {item.findtext("name"): item for item in ET.parse(local_ytyp).findall("./archetypes/Item")}
    archetype_jobs = []
    assets = [(source_file(a["xml"]), a) for a in manifest["assets"]]
    references = preferred_references(manifest.get("references", []))
    originals = []
    pinned = {}
    for i, ref in enumerate(references):
        if ref.get("package_xml"):
            pinned[i] = (source_file(ref["package_xml"]), ref)
        elif ref.get("model_source", "").startswith("project:"):
            raise ValueError(f"Missing packaged project model: {ref['archetype']}")
    interiors = [(entry, source_file(entry["collision_xml"]) if entry.get("collision_xml") else None)
                 for entry in selected_interiors(manifest)]
    import_warnings, hd_cache = [], None
    if manifest.get("entities") and references:
        entity_xml = manifest["entities"] + ".xml"
        if (directory / entity_xml).is_file():
            recover_prop_placements(references, source_file(entity_xml), import_warnings)
        else:
            import_warnings.append("The entities YMAP XML is missing. Placement extensions and legacy fields could not be recovered.")
    if not hasattr(bpy.types.Object, "ragequit_entity") and any(r.get("entity_placement") for r in references):
        import_warnings.append("Entity placements stored on the objects for activation with RageQuit.")
    collision_entries = manifest.get("collisions")
    if collision_entries is None:
        collision_entries = [{"xml": manifest["collision"] + ".xml", "role": "standard"}] if manifest.get("collision") else []
    collisions = [(source_file(entry["xml"]), entry["role"]) for entry in collision_entries]
    if len({source for source, _ in collisions}) != len(collisions):
        raise ValueError("Duplicate collision file in manifest")
    occlusion = source_file(manifest["occlusion"] + ".xml")
    external = [ref for i, ref in enumerate(references) if i not in pinned]
    if external:
        if originals_directory:
            originals = resolve_xml_originals(external, originals_directory)
        elif use_api:
            originals, api_warnings, hd_cache = resolve_api_originals(external, api_endpoint, cache_parent)
            import_warnings.extend(api_warnings)
        else:
            raise ValueError("Select Original HD XML folder or enable Fetch HD via RageQuit API")
    resolved = iter(originals)
    originals = [pinned[i] if i in pinned else next(resolved) for i in range(len(references))]
    scene = bpy.context.scene
    before_objects = set(bpy.data.objects)
    before_collections = set(bpy.data.collections)
    before_images = set(bpy.data.images)
    previous_active = bpy.context.view_layer.objects.active
    previous_active_layer = bpy.context.view_layer.active_layer_collection
    previous_selection = list(bpy.context.selected_objects)
    definitions = {}
    policies = {}

    def policy(source, name, role):
        key = (source, name, role)
        if key not in policies:
            policies[key] = asset_import_policy(source, name, role)
        return policies[key]

    try:
        # Asset conversion joins objects in the active collection. A source
        # folder edited earlier may now be hidden, so use the visible scene root.
        bpy.context.view_layer.active_layer_collection = bpy.context.view_layer.layer_collection
        placements = {}
        for role in ("base", "collision", "lod"):
            coll = bpy.data.collections.new(f"{name}__assets" if role == "base" else f"{name}_{role}")
            coll["rq_zone_role"] = role
            coll["rq_zone_package"] = name
            coll.instance_offset = (0, 0, 0)
            scene.collection.children.link(coll)
            definitions[role] = coll
            # Reserve the public asset names before Sollumz creates meshes such as <name>_lod.
            placements[role] = bpy.data.objects.new(f"{name}_assets" if role == "base" else coll.name, None)
        base = definitions["base"]
        asset_collection = create_asset_collection(base)

        def load(source, target, role, as_asset=False, reason="", origins=(), clipped=False):
            before = set(bpy.data.objects)
            with quiet_sollumz_asset_conversion(as_asset, source.name.lower().endswith(".yft.xml"), clipped):
                result = bpy.ops.sollumz.import_assets(
                    directory=str(source.parent), files=[{"name": source.name}],
                    use_custom_settings=True, import_as_asset=as_asset,
                )
            if "FINISHED" not in result:
                raise RuntimeError(f"Sollumz could not import {source.name}")
            created = set(bpy.data.objects) - before
            for obj in created:
                for collection in list(obj.users_collection):
                    collection.objects.unlink(obj)
                target.objects.link(obj)
                obj["rq_zone_role"] = role
                obj["rq_zone_source"] = source.name
                obj["rq_zone_loaded_xml"] = str(source)
                obj["rq_zone_sources"] = json.dumps(origins, ensure_ascii=False)
                if role in {"base", "lod"}:
                    obj["rq_zone_import_mode"] = "asset" if as_asset else "hierarchy"
                    obj["rq_zone_import_reason"] = reason
                if role in {"collision", "occlusion"}:
                    obj.hide_render = True
                    obj.display_type = "TEXTURED" if role == "collision" else "WIRE"
                    if role == "collision":
                        obj.show_wire = False
                        obj.show_all_edges = False
            return created

        placements_to_apply = []
        for source, asset in assets:
            print(f"[Zone package] Generated model: {source.name}", flush=True)
            role = asset["role"]
            archetype = asset.get("source") if role == "base" else None
            as_asset, reason = policy(source, archetype or source.name.removesuffix(".ydr.xml"), role)
            target = definitions["lod"] if role != "base" else asset_collection
            if reason == "prop":
                target = base
            cut = role == "base" and "source_placement" in asset
            if cut:
                as_asset = False
            created = load(source, target, "base" if role == "base" else "lod", as_asset, reason,
                           asset.get("sources", []), clipped=cut)
            if not created:
                raise RuntimeError(f"No objects imported from {source.name}")
            for obj in created:
                if role == "base" and archetype and obj.parent not in created:
                    obj["rq_zone_archetype"] = archetype
                    if cut:
                        # The package stores clipped vertices in zone space. Restore the source frame
                        # so local archetype extensions follow the asset when it is placed again.
                        matrix = placement_matrix(asset["source_placement"])
                        bpy.context.view_layer.update()
                        for child in obj.children:
                            local = matrix.inverted() @ child.matrix_world
                            if child.type == "MESH":
                                meshes = {child.data}
                                for level in ("sollumz_high", "sollumz_medium", "sollumz_low", "sollumz_verylow"):
                                    mesh = child.sz_lods.get_lod(level).mesh
                                    if mesh is not None:
                                        meshes.add(mesh)
                                for mesh in meshes:
                                    mesh.transform(local)
                                child.matrix_basis = Matrix.Identity(4)
                            else:
                                child.matrix_parent_inverse = matrix.inverted() @ obj.matrix_world @ child.matrix_parent_inverse
                        obj.matrix_world = matrix
                        suffix = "_" + source.name.removesuffix(".ydr.xml")
                        obj.name = archetype.encode()[:max(0, 63 - len(suffix.encode()))].decode(errors="ignore") + suffix
                if obj.parent not in created:
                    if cut and asset.get("entity_placement"):
                        placements_to_apply.append((obj, asset))
                    if "archetype_def" in asset and cut:
                        entry = table[asset["archetype_def"]]
                        archetype_jobs.append((obj, entry.find("Item"), entry.get("source"), True))
                    elif source.name.removesuffix(".ydr.xml") in generated_types:
                        archetype_jobs.append((obj, generated_types[source.name.removesuffix(".ydr.xml")], str(local_ytyp), True))
                if role != "base":
                    obj["rq_zone_lod_level"] = role
        templates, template_reuses = {}, 0
        for reference_index, (source, ref) in enumerate(originals, 1):
            if reference_index == 1 or reference_index % 25 == 0 or reference_index == len(originals):
                print(f"[Zone package] HD {reference_index}/{len(originals)}: {ref['archetype']}", flush=True)
            as_asset, reason = policy(source, ref["archetype"], "base")
            target = base if reason == "prop" else asset_collection
            key = (source, as_asset, reason)
            reused = key in templates
            if reused:
                original, initial_matrix = templates[key]
                copied = original.copy()
                copied.data = original.data.copy()
                target.objects.link(copied)
                copied.matrix_world = initial_matrix.copy()
                created = {copied}
                template_reuses += 1
            else:
                created = load(source, target, "base", as_asset, reason)
            if not created:
                raise RuntimeError(f"No objects imported from original {source.name}")
            # Collision comes from the clipped package YBN. Do not duplicate uncut
            # embedded bounds from external HD models in the base collection.
            bounds = {obj for obj in created if str(getattr(obj, "sollum_type", "")).startswith("sollumz_bound_")}
            for bound in list(bounds):
                bounds.update(child for child in bound.children_recursive if child in created)
            created.difference_update(bounds)
            for bound in bounds:
                bpy.data.objects.remove(bound, do_unlink=True)
            placement = placement_matrix(ref)
            for obj in created:
                obj["rq_zone_sources"] = json.dumps(ref.get("sources", []), ensure_ascii=False)
            if not reused:
                bpy.context.view_layer.update()
                # Repeated simple props need no XML/Sollumz conversion. Keep
                # separate editable mesh data and apply each original placement.
                if as_asset and len(created) == 1:
                    obj = next(iter(created))
                    if obj.type == "MESH" and obj.parent is None:
                        templates[key] = (obj, obj.matrix_world.copy())
            roots = [obj for obj in created if obj.parent not in created]
            for obj in roots:
                obj.matrix_world = placement @ obj.matrix_world
                obj["rq_zone_archetype"] = ref["archetype"]
                if "archetype_def" in ref:
                    entry = table[ref["archetype_def"]]
                    archetype_jobs.append((obj, entry.find("Item"), entry.get("source"), False))
                if ref.get("entity_placement"):
                    placements_to_apply.append((obj, ref))
        # Object.copy() also copies its RageQuit settings. Apply per-instance
        # values after all copies exist, including legacy imports with gaps.
        for obj, ref in placements_to_apply:
            apply_prop_placement(obj, ref["entity_placement"], import_warnings, ref.get("entity_extensions_xml"))
        for obj, item, origin, derived in archetype_jobs:
            apply_archetype_definition(obj, item, origin, derived)
        meshes = {}
        for record, source in interiors:
            # Reserve the suffix even when Blender truncates long UTF-8 ID names.
            stem = record["archetype"].encode("utf-8")
            number = 0
            while True:
                number += 1
                suffix = " [INT]" if number == 1 else f".{number:03d} [INT]"
                label = stem[:63 - len(suffix)].decode("utf-8", errors="ignore") + suffix
                if label not in bpy.data.objects:
                    break
            if source is not None and source not in meshes:
                meshes[source] = interior_mesh(source, label)
            obj = bpy.data.objects.new(label, meshes.get(source))
            definitions["base"].objects.link(obj)
            obj.matrix_world = placement_matrix(record)
            obj["rq_zone_archetype"] = record["archetype"]
            obj["rq_zone_role"] = "base"
            obj["rq_zone_interior"] = True
            obj["rq_zone_loaded_xml"] = str(source) if source else ""
            obj["rq_zone_sources"] = json.dumps(record.get("sources", []), ensure_ascii=False)
        props = bpy.data.objects.new("[PROPS]", None)
        props.empty_display_size = 0.25
        props["rq_zone_group"] = "[PROPS]"
        base.objects.link(props)
        for obj in base.objects:
            if obj.parent is None and obj.get("rq_zone_import_reason") == "prop":
                obj.parent = props
                obj.matrix_parent_inverse = Matrix.Identity(4)
        for (source, layer_role), entry in zip(collisions, collision_entries):
            print(f"[Zone package] Collision ({layer_role}): {source.name}", flush=True)
            created = load(source, definitions["collision"], "collision", origins=entry.get("sources", []))
            if not created:
                raise RuntimeError(f"No collisions imported from {source.name}")
            for obj in created:
                obj["rq_zone_collision_layer"] = layer_role
        print(f"[Zone package] Occlusion: {occlusion.name}", flush=True)
        occlusion_objects = load(occlusion, definitions["collision"], "occlusion", origins=manifest.get("occlusion_sources", []))
        repair_occlusion_map_links(occlusion_objects)

        if hd_cache is not None:
            for texture in set(bpy.data.images) - before_images:
                if texture.source == "FILE" and texture.filepath and not texture.packed_file:
                    texture_path = Path(bpy.path.abspath(texture.filepath)).resolve()
                    if hd_cache in texture_path.parents:
                        texture.pack()

        instances = []
        warnings = json.dumps(manifest.get("warnings", []) + import_warnings, ensure_ascii=False)
        for role, collection in definitions.items():
            collection.asset_mark()
            collection.asset_data.description = f"Zone package {name}: {role}. Shared origin."
            collection.use_fake_user = True
            instance = placements[role]
            scene.collection.objects.link(instance)
            instance.instance_type = "COLLECTION"
            instance.instance_collection = collection
            instance.matrix_basis = Matrix.Identity(4)
            instance["rq_zone_role"] = role
            instance["rq_zone_package"] = name
            instance["rq_zone_manifest"] = str(path)
            instance["rq_zone_warnings"] = warnings
            if manifest.get("version", 0) >= 4:
                origins = {origin for member in collection.all_objects
                           for origin in json.loads(member.get("rq_zone_sources", "[]"))}
                instance["rq_zone_sources"] = json.dumps(sorted(origins), ensure_ascii=False)
            instance["rq_zone_source_pivot"] = manifest["pivot_world"]
            instance["rq_zone_template_reuses"] = template_reuses
            if hd_cache is not None:
                instance["rq_zone_hd_cache"] = str(hd_cache)
            instances.append(instance)
            if role != "base":
                instance.hide_set(True)
                instance.hide_render = True

        print(f"[Zone package] Reused {template_reuses} simple HD conversions; mesh data stays independent.", flush=True)

        source_group = link_zone_sources(scene, definitions.values(), name)

        # Only clean empty containers created by these imports.
        keep = set(definitions.values()) | {source_group, asset_collection}
        for collection in list(set(bpy.data.collections) - before_collections - keep):
            if not collection.objects and not collection.children:
                bpy.data.collections.remove(collection)
        for obj in bpy.context.selected_objects:
            obj.select_set(False)
        instances[0].select_set(True)
        bpy.context.view_layer.objects.active = instances[0]
        return instances
    except Exception:
        # Roll back only datablocks introduced by this import. Existing scene data stays intact.
        for obj in set(bpy.data.objects) - before_objects:
            bpy.data.objects.remove(obj, do_unlink=True)
        for collection in set(bpy.data.collections) - before_collections:
            bpy.data.collections.remove(collection)
        for obj in previous_selection:
            if obj.name in bpy.context.view_layer.objects:
                obj.select_set(True)
        bpy.context.view_layer.objects.active = previous_active
        raise
    finally:
        bpy.context.view_layer.active_layer_collection = previous_active_layer


class RQ_OT_import_zone_package(bpy.types.Operator, ImportHelper):
    bl_idname = "ragequit.import_zone_package"
    bl_label = "Import CodeWalker Zone Package"
    bl_options = {"REGISTER", "UNDO"}
    filename_ext = ".json"
    filter_glob: StringProperty(default="manifest.json;*.json", options={"HIDDEN"})
    originals_directory: StringProperty(name="Original HD XML folder", subtype="DIR_PATH",
        description="Optional folder of original YDR/YFT XML and textures; leave empty to fetch through the RageQuit API")
    use_api: BoolProperty(name="Fetch HD via RageQuit API", default=True,
        description="When no XML folder is selected, fetch referenced models and textures through the API used by RageQuit")
    api_endpoint: StringProperty(name="RageQuit API address",
        description="Leave empty to use the RageQuit scene setting, or 127.0.0.1:5555 if RageQuit is not enabled")
    generate_previews: BoolProperty(name="Generate asset previews", default=True,
        description="Render thumbnails for the source collections and their instances")

    def execute(self, context):
        try:
            instances = import_package(self.filepath, self.originals_directory, use_api=self.use_api, api_endpoint=self.api_endpoint)
            warnings = json.loads(instances[0]["rq_zone_warnings"])
            if self.generate_previews:
                for instance in instances:
                    try:
                        generate_zone_asset_preview(instance)
                    except Exception as exc:
                        # A thumbnail failure must not roll back a valid import.
                        warnings.append(f"Preview for {instance.name}: {exc}")
                for instance in instances:
                    instance["rq_zone_warnings"] = json.dumps(warnings, ensure_ascii=False)
            self.report({"WARNING"} if warnings else {"INFO"},
                        f"Imported {instances[0]['rq_zone_package']}. {len(warnings)} warning(s); see instance custom property rq_zone_warnings and REPORT.txt. Collision/LOD instances are initially hidden.")
            return {"FINISHED"}
        except Exception as exc:
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}


class RQ_OT_generate_zone_asset_preview(bpy.types.Operator):
    bl_idname = "ragequit.generate_zone_asset_preview"
    bl_label = "Generate Zone Asset Preview"
    bl_description = "Render thumbnails for selected zone instances and their editable source collections"
    bl_options = {"REGISTER", "UNDO"}

    @classmethod
    def poll(cls, context):
        return bool(selected_zone_instances(context.active_object))

    def execute(self, context):
        count, errors = 0, []
        for instance in selected_zone_instances(context.active_object, context.selected_objects):
            try:
                generate_zone_asset_preview(instance)
                count += 1
            except Exception as exc:
                errors.append(f"{instance.name}: {exc}")
        for area in context.screen.areas if context.screen else []:
            area.tag_redraw()
        if errors:
            self.report({"WARNING"}, "; ".join(errors))
        if count:
            self.report({"INFO"}, f"{count} preview(s) generated. Save the blend file to update your asset library.")
        return {"FINISHED"} if count else {"CANCELLED"}


class RQ_OT_show_zone_sources(bpy.types.Operator):
    bl_idname = "ragequit.show_zone_sources"
    bl_label = "Show Zone Package Sources"
    bl_description = "Show editable source collections; edits update all instances. Also works with older imports"
    bl_options = {"REGISTER", "UNDO"}

    @classmethod
    def poll(cls, context):
        return bool(selected_zone_instances(context.active_object))

    def execute(self, context):
        active = context.active_object
        instances = selected_zone_instances(active)
        sources = [item.instance_collection for item in instances]
        name = sources[0].get("rq_zone_package", sources[0].name)
        group = link_zone_sources(context.scene, sources, name, hide_sources=False)
        layer = find_layer_collection(context.view_layer.layer_collection, group)
        layer.exclude = False
        layer.hide_viewport = False
        # Selecting a collision/LOD instance exposes that source for editing.
        source = active.instance_collection if active.instance_type == "COLLECTION" else next(
            (coll for coll in sources if coll.get("rq_zone_role") == "base"), sources[0])
        target_layer = find_layer_collection(context.view_layer.layer_collection, source)
        target_layer.exclude = False
        target_layer.hide_viewport = False
        context.view_layer.active_layer_collection = target_layer
        self.report({"INFO"}, f"Source collection: {source.name}. Edit its objects in the Outliner; all instances update. Hide {group.name} with its eye icon when finished.")
        return {"FINISHED"}


class RQ_OT_make_zone_editable(bpy.types.Operator):
    bl_idname = "ragequit.make_zone_editable"
    bl_label = "Make Zone Package Editable"
    bl_description = "Realize selected zone instances, preserving their placement and source collections"
    bl_options = {"REGISTER", "UNDO"}
    independent_meshes: BoolProperty(name="Independent meshes", default=False)

    @classmethod
    def poll(cls, context):
        return bool(selected_zone_instances(context.active_object))

    def execute(self, context):
        instances = selected_zone_instances(context.active_object, context.selected_objects)
        if not instances:
            self.report({"WARNING"}, "No collection instances remain")
            return {"CANCELLED"}
        created_objects, created_collections, created_map_groups = [], [], []
        try:
            for instance in instances:
                source = instance.instance_collection
                target = bpy.data.collections.new(source.name + "_editable")
                created_collections.append(target)
                instance.users_collection[0].children.link(target)
                destinations = {}
                for child in source.children:
                    if child.get("rq_zone_asset_collection"):
                        assets = create_asset_collection(target)
                        created_collections.append(assets)
                        destinations.update(dict.fromkeys(child.objects, assets))
                transform = instance.matrix_world @ Matrix.Translation(-source.instance_offset)
                parent = instance.parent
                parent_inverse = parent.matrix_world.inverted_safe() if parent else Matrix.Identity(4)
                mapping = {}
                for original in source.all_objects:
                    if original.instance_type == "COLLECTION":
                        raise RuntimeError("Nested object instances require separate realization")
                    copied = original.copy()
                    created_objects.append(copied)
                    if self.independent_meshes and original.data is not None:
                        copied.data = original.data.copy()
                    destinations.get(original, target).objects.link(copied)
                    mapping[original] = copied
                for original, copied in mapping.items():
                    copied.parent = mapping.get(original.parent, parent)
                    copied.matrix_parent_inverse = Matrix.Identity(4)
                    if original.parent in mapping:
                        copied.matrix_basis = original.parent.matrix_world.inverted_safe() @ original.matrix_world
                    else:
                        copied.matrix_basis = parent_inverse @ transform @ original.matrix_world
                    for constraint in copied.constraints:
                        if hasattr(constraint, "target") and constraint.target in mapping:
                            constraint.target = mapping[constraint.target]
                    for modifier in copied.modifiers:
                        if hasattr(modifier, "object") and modifier.object in mapping:
                            modifier.object = mapping[modifier.object]
                    if original.get("rq_zone_role") in {"collision", "occlusion", "lod"}:
                        copied.hide_set(True)
                        copied.hide_render = True
                register_realized_occlusion(mapping.values(), source.get("rq_zone_package", source.name), created_map_groups)
            for instance in instances:
                bpy.data.objects.remove(instance, do_unlink=True)
        except Exception as exc:
            for maps, uuid in reversed(created_map_groups):
                index = maps.find_group_index(uuid)
                if index is not None:
                    maps.groups.remove(index)
            for obj in created_objects:
                bpy.data.objects.remove(obj, do_unlink=True)
            for collection in created_collections:
                bpy.data.collections.remove(collection)
            self.report({"ERROR"}, str(exc))
            return {"CANCELLED"}
        self.report({"INFO"}, "Package made editable. Technical objects remain hidden until enabled in the Outliner.")
        return {"FINISHED"}


def register():
    for cls in (RQ_OT_import_zone_package, RQ_OT_generate_zone_asset_preview, RQ_OT_show_zone_sources, RQ_OT_make_zone_editable):
        namespace, _, operator = cls.bl_idname.partition(".")
        old = bpy.types.Operator.bl_rna_get_subclass_py(f"{namespace.upper()}_OT_{operator}")
        if old is not None:
            bpy.utils.unregister_class(old)
        bpy.utils.register_class(cls)


if __name__ == "__main__":
    register()
    bpy.ops.ragequit.import_zone_package("INVOKE_DEFAULT")
