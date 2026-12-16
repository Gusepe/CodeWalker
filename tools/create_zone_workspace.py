"""Rebuild the bundled empty workspace once with Blender --factory-startup --python this.py -- OUTPUT.blend.

The regular builder reads the saved workspace in background mode. Its file browser
parameters are initialized by Blender's UI on the first draw while authoring this template.
"""
import sys
import time
import traceback
from pathlib import Path

import bpy

if bpy.app.background or "--factory-startup" not in sys.argv or "--" not in sys.argv:
    raise RuntimeError("Run in a separate factory-startup Blender process with an output path")
output = Path(sys.argv[sys.argv.index("--") + 1]).resolve()
if output.exists():
    raise FileExistsError(output)
window = bpy.context.window_manager.windows[0]
deadline = time.monotonic() + 35


def split(area, direction, factor):
    with bpy.context.temp_override(window=window, area=area):
        if 'FINISHED' not in bpy.ops.screen.area_split(direction=direction, factor=factor):
            raise RuntimeError(f"Could not split {area.type}")


def build():
    try:
        if time.monotonic() > deadline:
            raise RuntimeError("Timed out initializing the native workspace")
        screen = window.screen
        # First join the factory editors. Only start splitting after this step,
        # since the finished layout also contains an Outliner and Properties.
        if not any(a.ui_type == 'ASSETS' for a in screen.areas):
            area = next((a for kind in ('DOPESHEET_EDITOR', 'OUTLINER', 'PROPERTIES')
                         for a in screen.areas if a.type == kind), None)
            if area is not None:
                with bpy.context.temp_override(window=window, area=area):
                    if 'FINISHED' not in bpy.ops.screen.area_close():
                        raise RuntimeError(f"Could not close {area.type}")
                return 0.25
        areas = sorted(screen.areas, key=lambda a: (a.x, a.y))
        # Fractions measured on the saved house_05_int layout.
        if len(areas) == 1:
            split(areas[0], 'VERTICAL', 0.763)
            return 0.25
        if len(areas) == 2:
            split(areas[0], 'VERTICAL', 0.415)
            return 0.25
        if len(areas) == 3:
            split(areas[-1], 'HORIZONTAL', 0.275)
            return 0.25
        browser, viewport, properties, outliner = areas
        assert browser.x < viewport.x < properties.x == outliner.x and properties.y < outliner.y
        if browser.ui_type != 'ASSETS':
            properties.type = 'PROPERTIES'
            outliner.type = 'OUTLINER'
            browser.ui_type = 'ASSETS'
            return 0.25
        outliner.spaces.active.display_mode = 'VIEW_LAYER'
        properties.spaces.active.context = 'OBJECT'
        params = browser.spaces.active.params
        if params is None:
            return 0.25
        params.asset_library_reference = 'LOCAL'
        params.display_type = 'THUMBNAIL'
        params.display_size = 96
        bpy.data.batch_remove(tuple(bpy.data.objects) + tuple(bpy.data.collections))
        bpy.data.orphans_purge(do_recursive=True)
        bpy.context.preferences.filepaths.save_version = 0
        bpy.ops.wm.save_as_mainfile(filepath=str(output), compress=True, check_existing=False)
    except Exception:
        traceback.print_exc()
    bpy.ops.wm.quit_blender()
    return None


bpy.app.timers.register(build, first_interval=0.5)
