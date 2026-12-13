"""Headless capability probe for the Blender lane.

Run with:
  blender.exe --background -noaudio --python blender/probe.py

Answers, with evidence rather than assertion:
  1. do bpy.ops checks report the truth? (hasattr on bpy.ops is lazy and always
     truthy, so this version resolves operators through get_rna_type instead)
  2. can this Blender read a CAD drawing (DXF) and write GLB / OBJ?
  3. can it render a still and a video headless in this sandbox?
  4. which render engines are actually registered?

Everything is ASCII; artifacts land in blender/probe-out so the run is auditable.
"""

import os
import sys
import time

import bpy
import bmesh

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "probe-out")
os.makedirs(OUT, exist_ok=True)

# Blender cannot create temp files in the sandbox temp directory
# ("Could not generate a temp file name ... falling back"), so keep scratch
# space inside the workspace where writes are permitted.
TMP = os.path.join(HERE, "tmp")
os.makedirs(TMP, exist_ok=True)
bpy.context.preferences.filepaths.temporary_directory = TMP

print("=" * 62)
print("BLENDER %s   python %s" % (bpy.app.version_string, sys.version.split()[0]))

# ---- 1. operator availability (trustworthy test) -----------------------
def op_exists(mod, name):
    """hasattr(bpy.ops.x, y) is always truthy, so resolve the operator's RNA."""
    try:
        rna = getattr(getattr(bpy.ops, mod), name).get_rna_type()
        return True, rna.identifier
    except Exception as exc:  # noqa: BLE001 - report whatever it was
        return False, "%s: %s" % (type(exc).__name__, exc)


print("-" * 62)
for mod, name, label in [
    ("mesh", "extrude_region", "extrude a section along length"),
    ("mesh", "bisect", "arbitrary-angle end cut"),
    ("mesh", "intersect", "boolean / trim"),
    ("import_scene", "dxf", "read a CAD drawing (DXF)"),
    ("export_scene", "gltf", "write GLB for the web"),
    ("import_scene", "gltf", "read GLB"),
    ("import_scene", "obj", "read OBJ"),
    ("export_scene", "obj", "write OBJ"),
    ("object", "modifier_add", "curve bevel / boolean via modifiers"),
]:
    ok, detail = op_exists(mod, name)
    print("OP  %-34s %-4s %s" % (label, "YES" if ok else "no", detail))

# ---- 2. what ships with this install -----------------------------------
print("-" * 62)
for base in bpy.utils.script_paths():
    for sub in ("addons_core", "addons"):
        d = os.path.join(base, sub)
        if not os.path.isdir(d):
            continue
        names = sorted(os.listdir(d))
        hits = [n for n in names
                if any(k in n.lower() for k in ("dxf", "dwg", "cad", "gltf", "obj"))]
        print("SCRIPTS %s/%s  (%d entries)  matches: %s"
              % (base.replace("\\", "/").rsplit("/", 1)[0], sub, len(names), hits))
print("ENABLED ADDONS %s" % sorted(bpy.context.preferences.addons.keys()))

# ---- 3. render engines -------------------------------------------------
print("-" * 62)
try:
    items = [i.identifier for i in
             bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items]
except Exception as exc:  # noqa: BLE001
    items = ["<%s>" % exc]
print("ENGINE ENUM        %s" % items)

# ---- 4. real still render ----------------------------------------------
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene

mesh = bpy.data.meshes.new("box")
obj = bpy.data.objects.new("box", mesh)
bpy.context.collection.objects.link(obj)
bm = bmesh.new()
bmesh.ops.create_cube(bm, size=1.0)
bm.to_mesh(mesh)
bm.free()

cam_data = bpy.data.cameras.new("cam")
cam = bpy.data.objects.new("cam", cam_data)
bpy.context.collection.objects.link(cam)
cam.location = (2.6, -2.6, 1.9)
cam.rotation_euler = (1.05, 0.0, 0.78)
scene.camera = cam

light_data = bpy.data.lights.new("key", type="AREA")
light_data.energy = 300.0
light = bpy.data.objects.new("key", light_data)
bpy.context.collection.objects.link(light)
light.location = (3.0, -3.0, 4.0)

world = bpy.data.worlds.new("w")
world.node_tree.nodes["Background"].inputs[0].default_value = (0.05, 0.06, 0.08, 1.0)
scene.world = world

for engine in ("CYCLES", "BLENDER_EEVEE"):
    try:
        scene.render.engine = engine
        print("ENGINE SET         %s -> scene.render.engine=%s"
              % (engine, scene.render.engine))
        break
    except Exception as exc:  # noqa: BLE001
        print("ENGINE SET         %s rejected: %s" % (engine, exc))

if scene.render.engine == "CYCLES":
    scene.cycles.device = "CPU"
    scene.cycles.samples = 32
scene.render.resolution_x = 640
scene.render.resolution_y = 480
scene.render.resolution_percentage = 100

png = os.path.join(OUT, "probe-still.png")
scene.render.image_settings.file_format = "PNG"
scene.render.filepath = png
t0 = time.time()
bpy.ops.render.render(write_still=True)
print("RENDER PNG         %s  %.2fs  %d bytes"
      % (os.path.exists(png), time.time() - t0,
         os.path.getsize(png) if os.path.exists(png) else 0))

# ---- 5. GLB export -----------------------------------------------------
glb = os.path.join(OUT, "probe-box.glb")
bpy.ops.export_scene.gltf(filepath=glb, export_format="GLB", use_selection=False)
print("EXPORT GLB         %s  %d bytes"
      % (os.path.exists(glb), os.path.getsize(glb) if os.path.exists(glb) else 0))

# ---- 6. video ----------------------------------------------------------
# Blender 5.x moved video off file_format: media_type must be VIDEO first.
mp4 = os.path.join(OUT, "probe-turntable.mp4")
try:
    scene.render.image_settings.media_type = "VIDEO"
    scene.render.image_settings.file_format = "FFMPEG"
    scene.render.ffmpeg.format = "MPEG4"
    scene.render.ffmpeg.codec = "H264"
    scene.render.ffmpeg.constant_rate_factor = "HIGH"
    scene.render.fps = 24
    scene.frame_start = 1
    scene.frame_end = 24
    scene.render.resolution_x = 256
    scene.render.resolution_y = 192
    if scene.render.engine == "CYCLES":
        scene.cycles.samples = 8
    cam.rotation_euler = (1.05, 0.0, 0.78)
    cam.keyframe_insert("rotation_euler", frame=1)
    cam.rotation_euler = (1.05, 0.0, 0.78 + 2.0)
    cam.keyframe_insert("rotation_euler", frame=24)
    scene.render.filepath = mp4
    t0 = time.time()
    bpy.ops.render.render(animation=True)
    print("RENDER MP4         %s  %.2fs  %d bytes"
          % (os.path.exists(mp4), time.time() - t0,
             os.path.getsize(mp4) if os.path.exists(mp4) else 0))
except Exception as exc:  # noqa: BLE001
    print("RENDER MP4         FAILED %s: %s" % (type(exc).__name__, exc))

print("PROBE done -> %s" % OUT)
