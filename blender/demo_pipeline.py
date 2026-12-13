"""End-to-end pipeline test on the Blender lane.

  blender.exe --background -noaudio --python blender/demo_pipeline.py

Chain: section profile -> chambers cut -> GLB -> rendered still.

Input is the JSON profile dump (window-studio/scripts/dump-profile.mjs output),
NOT a DXF: the installed AutoCAD-DXF extension registers its operator but the
operator is not callable here ("could not be found"), and the JSON is already
produced by the web-side parser whose numbers are pinned by tests. So Blender
consumes verified data instead of re-parsing CAD.

The run ends in a numeric verdict: volume and open-edge count of the mesh Blender
built must match what window-studio/scripts/test-model.mjs already pins down
(1,077,000 mm^3, 0 open edges) and what cad-plugin/tests/GeometrySmoke.cs got.
"""

import json
import os
import sys
import time

import bpy
import bmesh
import mathutils

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
OUT = os.path.join(HERE, "pipeline-out")
os.makedirs(OUT, exist_ok=True)
TMP = os.path.join(HERE, "tmp")
os.makedirs(TMP, exist_ok=True)
bpy.context.preferences.filepaths.temporary_directory = TMP

PROFILE = os.path.join(ROOT, "debug", "visual-profile.json")
LENGTH = 1500.0          # drawing units (mm in this profile)
EXPECT_AREA = 718.0      # net section area, mm^2
EXPECT_VOLUME = 1077000.0

print("=" * 62)
print("BLENDER %s   python %s" % (bpy.app.version_string, sys.version.split()[0]))

with open(PROFILE, "r", encoding="utf-8") as fh:
    prof = json.load(fh)
shape = prof["shapes"][0]
outer = shape["outer"]
holes = shape["holes"]
print("PROFILE %s -> outer %d pts, %d hole(s), bbox %s"
      % (os.path.basename(PROFILE), len(outer), len(holes), shape["bbox"]))


def ring_area(ring):
    a = 0.0
    n = len(ring)
    for i in range(n):
        x1, y1 = ring[i]
        x2, y2 = ring[(i + 1) % n]
        a += x1 * y2 - x2 * y1
    return a / 2.0


def prism(name, ring, z0, z1):
    """Closed solid from a polygon ring, spanning z0..z1."""
    me = bpy.data.meshes.new(name)
    bm = bmesh.new()
    verts = [bm.verts.new((p[0], p[1], z0)) for p in ring]
    bm.verts.ensure_lookup_table()
    bm.faces.new(verts)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    res = bmesh.ops.extrude_face_region(bm, geom=bm.faces[:])
    fresh = [g for g in res["geom"] if isinstance(g, bmesh.types.BMVert)]
    bmesh.ops.translate(bm, verts=fresh, vec=(0.0, 0.0, z1 - z0))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bm.to_mesh(me)
    bm.free()
    me.update()
    ob = bpy.data.objects.new(name, me)
    bpy.context.collection.objects.link(ob)
    return ob


bpy.ops.wm.read_factory_settings(use_empty=True)
body = prism("body", outer, 0.0, LENGTH)
print("BODY   %d verts %d faces" % (len(body.data.vertices), len(body.data.polygons)))

# Cut the chambers with the boolean modifier; extend past both ends so the cut
# is unambiguous rather than a coplanar-face coincidence.
for i, ring in enumerate(holes):
    cutter = prism("hole%d" % i, ring, -1.0, LENGTH + 1.0)
    mod = body.modifiers.new("cut%d" % i, "BOOLEAN")
    mod.operation = "DIFFERENCE"
    mod.object = cutter
    for solver in ("EXACT", "FLOAT", "FAST"):
        try:
            mod.solver = solver
            break
        except Exception:  # noqa: BLE001 - solver names vary by release
            continue
    bpy.context.view_layer.objects.active = body
    bpy.ops.object.modifier_apply(modifier=mod.name)
    bpy.data.objects.remove(cutter, do_unlink=True)
    print("CUT %d  -> %d verts %d faces" % (i, len(body.data.vertices), len(body.data.polygons)))

# ---- numeric verdict on the mesh Blender produced ----------------------
me = body.data
bm = bmesh.new()
bm.from_mesh(me)
bmesh.ops.triangulate(bm, faces=bm.faces[:])
bm.normal_update()
volume = 0.0
for f in bm.faces:
    a, b, c = [v.co for v in f.verts]
    volume += a.dot(b.cross(c)) / 6.0
volume = abs(volume)
open_edges = sum(1 for e in bm.edges if len(e.link_faces) == 1)
nonmanifold = sum(1 for e in bm.edges if len(e.link_faces) > 2)
bm.free()

gross = abs(ring_area(outer))
cut = sum(abs(ring_area(h)) for h in holes)
net = gross - cut
print("-" * 62)
print("SECTION gross %.4f  holes %.4f  net %.4f mm^2  (expected net %.1f)"
      % (gross, cut, net, EXPECT_AREA))
print("MESH    volume %.4f mm^3 (expected %.1f)   open edges %d  non-manifold %d"
      % (volume, EXPECT_VOLUME, open_edges, nonmanifold))
ok = (abs(net - EXPECT_AREA) < 1e-9
      and abs(volume - EXPECT_VOLUME) < 1e-6
      and open_edges == 0
      and nonmanifold == 0)
print("VERDICT %s" % ("ok: matches the web/C# test vector" if ok else "MISMATCH"))

# ---- GLB export ---------------------------------------------------------
glb = os.path.join(OUT, "demo-profile.glb")
for ob in bpy.context.scene.objects:
    ob.select_set(True)
bpy.context.view_layer.objects.active = body
bpy.ops.export_scene.gltf(filepath=glb, export_format="GLB", use_selection=False)
print("EXPORT GLB  %s  %d bytes"
      % (os.path.exists(glb), os.path.getsize(glb) if os.path.exists(glb) else 0))

# ---- render -------------------------------------------------------------
scene = bpy.context.scene
scene.render.engine = "CYCLES"
scene.cycles.device = "CPU"
scene.cycles.samples = 48
scene.render.resolution_x = 900
scene.render.resolution_y = 640

bb = [body.matrix_world @ mathutils.Vector(c) for c in body.bound_box]
lo = [min(v[i] for v in bb) for i in range(3)]
hi = [max(v[i] for v in bb) for i in range(3)]
mid = [(lo[i] + hi[i]) / 2.0 for i in range(3)]
diag = max(hi[i] - lo[i] for i in range(3))

cam_data = bpy.data.cameras.new("cam")
cam = bpy.data.objects.new("cam", cam_data)
scene.collection.objects.link(cam)
scene.camera = cam
cam.location = (mid[0] + diag * 0.45, mid[1] - diag * 0.55, mid[2] + diag * 0.40)
direction = mathutils.Vector(mid) - cam.location
cam.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()

light_data = bpy.data.lights.new("key", type="AREA")
light_data.energy = max(500.0, diag * diag * 1.6)
light_data.size = diag * 0.7
light = bpy.data.objects.new("key", light_data)
scene.collection.objects.link(light)
light.location = (mid[0] + diag * 0.35, mid[1] - diag * 0.45, mid[2] + diag * 0.9)
light.rotation_euler = (0.55, 0.0, 0.6)

world = bpy.data.worlds.new("w")
world.node_tree.nodes["Background"].inputs[0].default_value = (0.06, 0.07, 0.09, 1.0)
scene.world = world

mat = bpy.data.materials.new("profile-metal")
mat.use_nodes = True
bsdf = mat.node_tree.nodes["Principled BSDF"]
bsdf.inputs["Base Color"].default_value = (0.62, 0.66, 0.70, 1.0)
bsdf.inputs["Metallic"].default_value = 0.85
bsdf.inputs["Roughness"].default_value = 0.35
me.materials.append(mat)

png = os.path.join(OUT, "demo-profile.png")
scene.render.image_settings.file_format = "PNG"
scene.render.filepath = png
t0 = time.time()
bpy.ops.render.render(write_still=True)
print("RENDER PNG  %s  %.2fs  %d bytes"
      % (os.path.exists(png), time.time() - t0,
         os.path.getsize(png) if os.path.exists(png) else 0))
print("PIPELINE done -> %s" % OUT)
