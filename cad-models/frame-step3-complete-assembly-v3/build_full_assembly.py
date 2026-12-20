# -*- coding: utf-8 -*-
"""v3 总装：框架1/2保持不动，与内三角 V 口贯穿上表面版四根主斜撑合成并核对导出。

框架1/2来自 frame-step3-complete-assembly 的未改模型副本；主斜撑来自
frame-step3-main-braces-v3。只做装配核对/导出，不改动来源模型。
"""
import json
import os
import time

import FreeCAD as App
import Import
import Part

HERE = os.path.dirname(os.path.abspath(__file__))
BRACES_DIR = os.path.join(os.path.dirname(HERE), "frame-step3-main-braces-v3")
FRAMES_DOC = os.path.join(HERE, "框架1_框架2_按第三步布置.FCStd")
BRACES_DOC = os.path.join(BRACES_DIR, "四根主斜撑_内V口贯穿上表面_100x150x2.FCStd")
OUT_DOC = os.path.join(HERE, "完整总装_v3_内V口贯穿上表面.FCStd")
OUT_STEP = os.path.join(HERE, "完整总装_v3_内V口贯穿上表面.step")
OUT_JSON = os.path.join(HERE, "assembly_validation.json")

t0 = time.time()

doc = App.newDocument("FullAssembly_F1F2_4MainBraces")
doc.Label = "完整总装 v3 · 框架1 + 框架2 + 四根主斜撑（内三角V口贯穿上表面）"

src_frames = App.openDocument(FRAMES_DOC)
src_braces = App.openDocument(BRACES_DOC)


def copy_member(obj, group_key):
    new = doc.addObject("Part::Feature", obj.Name)
    new.Label = obj.Label
    new.Shape = obj.Shape.copy()
    for prop in ("PartRole", "CornerKey", "AssetId", "AxisDirection", "ProfileWidth", "ProfileHeight",
                 "WallThickness", "BottomCenterlineLength", "SlopeAngle"):
        if hasattr(obj, prop) and not hasattr(new, prop):
            try:
                new.addProperty("App::PropertyString", prop, "WS", prop)
            except Exception:
                pass
        if hasattr(obj, prop):
            try:
                setattr(new, prop, getattr(obj, prop))
            except Exception:
                pass
    return new


objects = []
by_group = {"F1": [], "F2": [], "Braces": []}
for src in (src_frames, src_braces):
    for obj in src.Objects:
        if obj.TypeId != "Part::Feature":
            continue
        if obj.Name.startswith("F1"):
            group_key = "F1"
        elif obj.Name.startswith("F2"):
            group_key = "F2"
        else:
            group_key = "Braces"
        new = copy_member(obj, group_key)
        objects.append(new)
        by_group[group_key].append(new)

for group_key, group_objs in by_group.items():
    group = doc.addObject("App::DocumentObjectGroup", group_key)
    group.Label = {"F1": "框架1 · 8000×6800", "F2": "框架2 · 2400×1200", "Braces": "四根主斜撑 · v3 内V口贯穿上表面"}[group_key]
    group.addObjects(group_objs)

doc.recompute()

records = []
for o in objects:
    records.append({
        "name": o.Name,
        "label": o.Label,
        "volume_mm3": float(o.Shape.Volume),
        "solids": len(o.Shape.Solids),
        "valid": bool(o.Shape.isValid()),
        "bbox": [o.Shape.BoundBox.XMin, o.Shape.BoundBox.YMin, o.Shape.BoundBox.ZMin,
                 o.Shape.BoundBox.XMax, o.Shape.BoundBox.YMax, o.Shape.BoundBox.ZMax],
    })

vol_frames = sum(o.Shape.Volume for k in ("F1", "F2") for o in by_group[k])
vol_f1 = sum(o.Shape.Volume for o in by_group["F1"])
vol_f2 = sum(o.Shape.Volume for o in by_group["F2"])
vol_braces = sum(o.Shape.Volume for o in by_group["Braces"])
vol_total = vol_frames + vol_braces

checks = []


def check(cond, label, detail=""):
    tag = "PASS" if cond else "FAIL"
    print("CHECK|%s|%s|%s" % (tag, label, detail))
    checks.append({"label": label, "pass": bool(cond), "detail": str(detail)})
    return bool(cond)


check(len(objects) == 12, "总装对象/实体数 = 12", "objects=%d solids=%d" % (len(objects), sum(len(o.Shape.Solids) for o in objects)))
check(all(o.Shape.isValid() and len(o.Shape.Solids) == 1 for o in objects), "每个构件有效且为单一实体")
check(abs(vol_f1 - 23049600.0) < 2.0, "框架1体积=23,049,600 mm3", "%.3f" % vol_f1)
check(abs(vol_f2 - 6691200.0) < 2.0, "框架2体积=6,691,200 mm3", "%.3f" % vol_f2)
check(abs(vol_braces - 15488547.593625) < 0.01, "四根主斜撑 v3 体积=15,488,547.593625 mm3", "%.6f" % vol_braces)

# 实际框架实体与主斜撑的布尔交集：只允许面/边贴合，不允许穿入体积。
frame_shapes = [o.Shape for k in ("F1", "F2") for o in by_group[k]]
overlaps = []
distances = []
for br in by_group["Braces"]:
    vmax = 0.0
    for fr in frame_shapes:
        common = br.Shape.common(fr)
        if common is not None and common.Volume > vmax:
            vmax = common.Volume
    overlaps.append(vmax)
    distances.append([br.Shape.distToShape(fr)[0] for fr in frame_shapes])
check(max(overlaps) < 1e-3, "四根主斜撑与8根框件无体积重叠", "max common volume=%.9f mm3" % max(overlaps))

# 与真实 F2 薄壁的面接触面积：取主斜撑上法向水平、位于 F2 外轮廓平面且贴着实体的面。
#   * 竖直贴合面整面（v3 的 V 口面，Z 600..759.489）：704.024891 mm2/面，共 1408.049782 mm2/根；
#   * 其中真正落在 F2 实体高度范围 Z 600..750 内、贴着 F2 外表面的面积：
#     540.537213 mm2/面，共 1081.074426 mm2/根（与 v2 相同）。
F2_SHAPES = [o.Shape for o in by_group["F2"]]
F2_COMPOUND = Part.makeCompound(F2_SHAPES)
mating_box = Part.makeBox(9000.0, 9000.0, 750.0 - 600.0, App.Vector(-500.0, -500.0, 600.0))
contact_records = []
for br in by_group["Braces"]:
    by_plane = {}
    by_plane_mating = {}
    for face in br.Shape.Faces:
        n = face.normalAt(0, 0)
        fb = face.BoundBox
        if abs(abs(n.x) - 1.0) < 1e-6:
            plane, target, name = 0.5 * (fb.XMin + fb.XMax), (2800.0 if n.x > 0 else 5200.0), None
            name = "X=%.4f" % target
        elif abs(abs(n.y) - 1.0) < 1e-6:
            plane, target, name = 0.5 * (fb.YMin + fb.YMax), (2800.0 if n.y > 0 else 4000.0), None
            name = "Y=%.4f" % target
        else:
            continue
        if abs(plane - target) < 1e-5 and face.distToShape(F2_COMPOUND)[0] < 1e-5:
            area = float(face.Area)
            mk = face.common(mating_box)
            mating = float(sum(f.Area for f in mk.Faces)) if (not mk.isNull() and len(mk.Faces) > 0) else 0.0
            by_plane[name] = by_plane.get(name, 0.0) + area
            by_plane_mating[name] = by_plane_mating.get(name, 0.0) + mating
    contact_records.append({"brace": br.Name, "area_by_plane_mm2": dict(sorted(by_plane.items())),
                            "total_area_mm2": sum(by_plane.values()),
                            "mating_area_by_plane_mm2": dict(sorted(by_plane_mating.items())),
                            "mating_area_mm2": sum(by_plane_mating.values())})
def _whole_face_ok(c):
    v = list(c["area_by_plane_mm2"].values())
    return (len(v) == 2 and min(v) > 700.0 and abs(v[0] - v[1]) < 1e-3
            and abs(c["total_area_mm2"] - 1408.049782) < 0.01)


check(all(_whole_face_ok(c) for c in contact_records),
      "四根主斜撑与真实 F2 各有两个相邻外表面的竖直贴合面整面 704.025 mm2/面（V口贯穿到Z=759.489）",
      "; ".join("%s=%.6f mm2" % (c["brace"], c["total_area_mm2"]) for c in contact_records))
check(all(len(c["mating_area_by_plane_mm2"]) == 2 and
          min(c["mating_area_by_plane_mm2"].values()) > 500.0 and
          abs(c["mating_area_mm2"] - 1081.074426) < 0.01 for c in contact_records),
      "其中真正贴合 F2 实体表面（Z 600..750）的面积逐角一致：1081.074426 mm2/根（与 v2 相同）",
      "; ".join("%s=%.6f mm2" % (c["brace"], c["mating_area_mm2"]) for c in contact_records))
check(all(min(d[:4]) < 1e-4 and min(d[4:]) < 1e-4 for d in distances),
      "四根主斜撑分别同时接触框架1和框架2",
      "每根到F1最小距离=" + ", ".join("%.3g" % min(d[:4]) for d in distances) +
      " mm；到F2最小距离=" + ", ".join("%.3g" % min(d[4:]) for d in distances) + " mm")

bb = App.BoundBox()
for o in objects:
    bb.add(o.Shape.BoundBox)
check(abs(bb.XMin) < 1e-6 and abs(bb.YMin) < 1e-6 and abs(bb.ZMin) < 1e-6 and
      abs(bb.XMax - 8000.0) < 1e-6 and abs(bb.YMax - 6800.0) < 1e-6 and abs(bb.ZMax - 759.488518) < 1e-4,
      "总装包围盒 = (0,0,0) - (8000,6800,759.488518) mm；最高点为V口两翼尖端（比F2顶面750高9.488518）",
      "(%.6f,%.6f,%.6f)-(%.6f,%.6f,%.6f)" % (bb.XMin, bb.YMin, bb.ZMin, bb.XMax, bb.YMax, bb.ZMax))

doc.saveAs(OUT_DOC)
Import.export(objects, OUT_STEP)
step_shape = Part.read(OUT_STEP)
check(len(step_shape.Solids) == 12 and abs(step_shape.Volume - vol_total) < 5.0,
      "STEP 回读 = 12 个实体且体积一致",
      "solids=%d volume=%.6f" % (len(step_shape.Solids), step_shape.Volume))

density = 7850.0
report = {
    "ok": all(c["pass"] for c in checks),
    "units": "mm",
    "steel_density_kg_per_m3": density,
    "total_objects": len(objects),
    "total_volume_mm3": vol_total,
    "total_mass_kg": vol_total * density * 1e-9,
    "frame_volume_mm3": vol_frames,
    "frame_mass_kg": vol_frames * density * 1e-9,
    "braces_volume_mm3": vol_braces,
    "braces_mass_kg": vol_braces * density * 1e-9,
    "design_version": "v3-inner-notch-through-top",
    "brace_f2_contact_records": contact_records,
    "brace_f2_full_vertical_face_area_mm2": 1408.049782,
    "brace_f2_mating_area_mm2": 1081.074426,
    "max_z_mm": bb.ZMax,
    "top_rise_above_f2_top_mm": bb.ZMax - 750.0,
    "brace_frame_distances_mm": distances,
    "bbox_mm": [bb.XMin, bb.YMin, bb.ZMin, bb.XMax, bb.YMax, bb.ZMax],
    "max_brace_frame_common_volume_mm3": max(overlaps),
    "members": records,
    "checks": checks,
    "elapsed_s": time.time() - t0,
    "files": {
        "fcstd": {"path": OUT_DOC, "bytes": os.path.getsize(OUT_DOC)},
        "step": {"path": OUT_STEP, "bytes": os.path.getsize(OUT_STEP)},
    },
}
with open(OUT_JSON, "w", encoding="utf-8") as f:
    json.dump(report, f, ensure_ascii=False, indent=2)

print("RESULT|%s|checks=%d failed=%d|objects=%d|volume=%.3f|mass=%.3f kg|elapsed=%.1fs" % (
    "OK" if report["ok"] else "FAILED", len(checks), sum(1 for c in checks if not c["pass"]),
    len(objects), vol_total, report["total_mass_kg"], report["elapsed_s"]))
print("TOTAL|frames_vol=%.3f|braces_vol=%.3f|total_mass=%.4f kg|zmax=%.6f" % (vol_frames, vol_braces, report["total_mass_kg"], bb.ZMax))
