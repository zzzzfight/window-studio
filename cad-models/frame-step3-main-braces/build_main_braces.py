# -*- coding: utf-8 -*-
r"""
build_main_braces.py — 第三步：四根主斜撑（100×150×2 RHS）

本版只建四个角各一根主斜撑，尚未建每根主斜撑上后续要接的四个次斜撑。
坐标与尺寸全部以 params.json 为准。

用法（无 GUI）：
    F:\cad-plugin\FreeCAD_26.3-Windows-x86_64\bin\freecadcmd.exe build_main_braces.py
可选参数：--out <目录> --params <params.json>

核心几何（假定，详见 params.json 的 assumptions）：
  * 俯视：F1 外 8000(X)×6800(Y)，内净 7900×6700；F2 外 2400(X)×1200(Y)。
    F2 中心与 F1 中心 (4000,3400) 重合；四个角部空档的平面投影均为 2750×2750。
  * 每根主斜撑：底截面中心线的起端 = F1 对应内角底点 (x1,y1,0)，
    末端 = F2 对应外角底点 (x2,y2,600)。因此平面投影是 2750×2750 的对角线，
    同时升高 600；RHS 是刚体绕水平横向轴倾斜，截面仍为 100×150 矩形、法向壁厚 2。
  * 方管先向两端加长，再与角部空档的直棱柱（X/Y 从 F1 内边到 F2 外边、
    Z=0..750）求交。这样端面沿固定框表面“自由切角”，连接件不进入/不切开两框。
    不加长端在修剪后不会有额外外露肢段；0..750 的 Z 修剪同时把刚体斜放后
    在 F2 角顶部逸出 750 的微小尖顶削平。
"""

import os
import sys
import json
import math
import time
import csv

import FreeCAD as App
import Part

HERE = os.path.dirname(os.path.abspath(__file__)) if "__file__" in globals() else os.getcwd()


def parse_args(argv):
    out = HERE
    params = os.path.join(HERE, "params.json")
    i = 0
    while i < len(argv):
        a = argv[i]
        if a == "--out" and i + 1 < len(argv):
            out = argv[i + 1]
            i += 2
        elif a == "--params" and i + 1 < len(argv):
            params = argv[i + 1]
            i += 2
        else:
            i += 1
    return os.path.abspath(out), os.path.abspath(params)


OUT_DIR, PARAMS_PATH = parse_args(sys.argv[1:])
os.makedirs(OUT_DIR, exist_ok=True)

with open(PARAMS_PATH, "r", encoding="utf-8") as f:
    P = json.load(f)

DENSITY = float(P.get("steel_density_kg_per_m3", 7850.0))
STEM = str(P["output_stem"])
TOL = 1e-6

checks = []


def check(cond, label, detail=""):
    tag = "PASS" if cond else "FAIL"
    print("CHECK|%s|%s|%s" % (tag, label, detail))
    checks.append({"label": label, "pass": bool(cond), "detail": str(detail)})
    return bool(cond)


def clean(v, nd=4):
    v = float(v)
    if abs(v) < 0.00005:
        v = 0.0
    s = ("%%.%df" % nd) % v
    return s.rstrip("0").rstrip(".") if "." in s else s


def bbox_tuple(sh):
    bb = sh.BoundBox
    return (bb.XMin, bb.YMin, bb.ZMin, bb.XMax, bb.YMax, bb.ZMax)


def props_bbox(bb):
    return [bb.XLength, bb.YLength, bb.ZLength]


t0 = time.time()
br = P["brace"]
W = float(br["section_width_mm"])
H = float(br["section_height_mm"])
T = float(br["wall_mm"])
AREA = W * H - (W - 2 * T) * (H - 2 * T)
Z_TOP_CUT = float(P["layout"]["f2_top_z_mm"])
EXT = 260.0

doc = App.newDocument(str(P["document_name"]))
doc.Label = str(P["name"])

members = []
shapes = []


def tube_prism(start, axis_t, lateral_b, upward_n, W_, H_, T_, length, ext):
    """加长斜置 RHS 的空心实体；start=A 是底截面中心线起端，axis_t 指向 B。

    世界坐标 = start + s*axis_t + w*lateral_b + n*upward_n。
    外截面 w∈[-W/2,W/2], n∈[0,H]；内腔 w∈[-W/2+T,W/2-T], n∈[T,H-T]。
    两端为了布尔修剪各向外加长 ext（沿杆轴），所以这里从 s=-ext 做到 s=length+ext。
    """
    base = start - axis_t * ext
    total = length + 2.0 * ext
    ext_vec = axis_t * total

    def make_prism(w_lo, w_hi, n_lo, n_hi):
        pts = [
            base + lateral_b * w_lo + upward_n * n_lo,
            base + lateral_b * w_hi + upward_n * n_lo,
            base + lateral_b * w_hi + upward_n * n_hi,
            base + lateral_b * w_lo + upward_n * n_hi,
            base + lateral_b * w_lo + upward_n * n_lo,
        ]
        face = Part.Face(Part.makePolygon([App.Vector(p.x, p.y, p.z) for p in pts]))
        return face.extrude(App.Vector(ext_vec.x, ext_vec.y, ext_vec.z))

    outer = make_prism(-W_ / 2.0, W_ / 2.0, 0.0, H_)
    inner = make_prism(-W_ / 2.0 + T_, W_ / 2.0 - T_, T_, H_ - T_)
    hollow = outer.cut(inner).removeSplitter()
    return outer, inner, hollow


for c in br["corners"]:
    key = c["key"]
    name = "Brace_Main_%s" % key
    label = c["label"]
    A = App.Vector(*[float(v) for v in c["f1_inner_corner_mm"]])
    B = App.Vector(*[float(v) for v in c["f2_outer_corner_mm"]])
    d = B - A
    dx, dy, dz = d.x, d.y, d.z
    plan = math.hypot(dx, dy)
    L = math.sqrt(dx * dx + dy * dy + dz * dz)
    tx, ty, tz = dx / L, dy / L, dz / L
    axis_t = App.Vector(tx, ty, tz)
    # 水平横向，垂直于平面投影方向；选这个正负号让 t × b 的 Z 分量为正。
    lateral_b = App.Vector(-dy / plan, dx / plan, 0.0)
    upward_n = axis_t.cross(lateral_b)
    # 归一化，防止 CAD 浮点误差累积。
    upward_n.normalize()
    # 对四个角对称得到同一倾角：tanθ=dz/plan。
    theta = math.atan2(dz, plan)

    print("BRACE|%s|A=(%.3f,%.3f,%.3f)|B=(%.3f,%.3f,%.3f)|d=(%.3f,%.3f,%.3f)|plan=%.6f|L=%.6f|theta_deg=%.6f" % (
        key, A.x, A.y, A.z, B.x, B.y, B.z, dx, dy, dz, plan, L, math.degrees(theta)))
    print("BASIS|%s|t=(%.9f,%.9f,%.9f)|b=(%.9f,%.9f,%.9f)|n=(%.9f,%.9f,%.9f)" % (
        key, axis_t.x, axis_t.y, axis_t.z, lateral_b.x, lateral_b.y, lateral_b.z,
        upward_n.x, upward_n.y, upward_n.z))

    outer_raw, inner_raw, hollow_raw = tube_prism(A, axis_t, lateral_b, upward_n, W, H, T, L, EXT)
    # 角部空档直棱柱（自由切角边界）：X/Y 取 F1 内角至 F2 外角，Z 取 0..F2 顶。
    xlo, xhi = min(A.x, B.x), max(A.x, B.x)
    ylo, yhi = min(A.y, B.y), max(A.y, B.y)
    bay = Part.makeBox(xhi - xlo, yhi - ylo, Z_TOP_CUT, App.Vector(xlo, ylo, 0.0))
    # 先修剪空心管，再 removeSplitter 合并共面碎面。
    brace = hollow_raw.common(bay).removeSplitter()

    # 布尔额外诊断：外/内原语与角部空档的体积，用于独立说明切除了多少。
    print("DIAG|%s|hollow_raw.vol=%.6f|brace.vol=%.6f|solids=%d|faces=%d|edges=%d|valid=%s|closed=%s" % (
        key, hollow_raw.Volume, brace.Volume, len(brace.Solids), len(brace.Faces), len(brace.Edges),
        brace.isValid(), brace.isClosed()))

    obj = doc.addObject("Part::Feature", name)
    obj.Label = label
    obj.Shape = brace
    grp = "WS_MainBrace"
    obj.addProperty("App::PropertyString", "PartRole", grp, "构件角色")
    obj.PartRole = "main_diagonal_brace"
    obj.addProperty("App::PropertyString", "CornerKey", grp, "角位编号")
    obj.CornerKey = key
    obj.addProperty("App::PropertyString", "AssetId", grp, "截面资产编号")
    obj.AssetId = "RHS_%sx%sx%s" % (clean(W), clean(H), clean(T))
    obj.addProperty("App::PropertyLength", "ProfileWidth", grp, "平面内横向截面宽")
    obj.ProfileWidth = W
    obj.addProperty("App::PropertyLength", "ProfileHeight", grp, "与斜轴垂直的截面高")
    obj.ProfileHeight = H
    obj.addProperty("App::PropertyLength", "WallThickness", grp, "法向壁厚")
    obj.WallThickness = T
    obj.addProperty("App::PropertyLength", "BottomCenterlineLength", grp, "底截面中心线起末点距离")
    obj.BottomCenterlineLength = L
    obj.addProperty("App::PropertyLength", "PlanProjectionLength", grp, "平面投影长度")
    obj.PlanProjectionLength = plan
    obj.addProperty("App::PropertyAngle", "SlopeAngle", grp, "相对水平面的倾角")
    # App::PropertyAngle 的浮点赋值单位是“度”，而 theta 是弧度；必须转换后存入。
    obj.SlopeAngle = math.degrees(theta)
    obj.addProperty("App::PropertyVector", "StartPoint", grp, "底中线起端(F1内角底点)")
    obj.StartPoint = A
    obj.addProperty("App::PropertyVector", "EndPoint", grp, "底中线末端(F2外角底点)")
    obj.EndPoint = B
    obj.addProperty("App::PropertyString", "CornerPoints", grp, "切角说明")
    obj.CornerPoints = "F1内角底点→F2外角底点；四角空档棱柱求交自由切角；Z≤750平切"

    bb = bbox_tuple(brace)
    rec = {
        "name": name,
        "label": label,
        "corner": key,
        "role": "main_diagonal_brace",
        "asset_id": "RHS_%dx%dx%d" % (W, H, T),
        "section_width_mm": W,
        "section_height_mm": H,
        "wall_mm": T,
        "section_area_mm2": AREA,
        "start_bottom_center_mm": [A.x, A.y, A.z],
        "end_bottom_center_mm": [B.x, B.y, B.z],
        "delta_mm": [dx, dy, dz],
        "plan_projection_length_mm": plan,
        "bottom_center_length_mm": L,
        "slope_angle_deg": math.degrees(theta),
        "vertical_projection_height_mm": H * math.cos(theta),
        "vertical_projection_width_mm": W,
        "axis_unit": [axis_t.x, axis_t.y, axis_t.z],
        "lateral_unit": [lateral_b.x, lateral_b.y, lateral_b.z],
        "up_normal_unit": [upward_n.x, upward_n.y, upward_n.z],
        "bay_bounds_mm": [xlo, ylo, 0.0, xhi, yhi, Z_TOP_CUT],
        "bbox_mm": list(bb),
        "bbox_size_mm": props_bbox(brace.BoundBox),
        "volume_mm3": brace.Volume,
        "mass_kg_steel": brace.Volume * DENSITY * 1e-9,
        "valid": bool(brace.isValid()),
        "closed": bool(brace.isClosed()),
        "solids": len(brace.Solids),
        "shells": len(brace.Shells),
        "faces": len(brace.Faces),
        "edges": len(brace.Edges),
        "hollow_raw_volume_mm3": hollow_raw.Volume,
        "raw_outer_volume_mm3": outer_raw.Volume,
        "raw_inner_volume_mm3": inner_raw.Volume,
    }
    members.append(rec)
    shapes.append(brace)

doc.recompute()

# 一个组里放四根主斜撑。
group = doc.addObject("App::DocumentObjectGroup", "MainBraces_4")
group.Label = "主斜撑（4 根 · 100×150×2）"
for o in doc.Objects:
    if o.TypeId == "Part::Feature":
        group.addObject(o)

# ---------------------------------------------------------------------------
# 校验
# ---------------------------------------------------------------------------
for rec, sh in zip(members, shapes):
    key = rec["corner"]
    check(sh.isValid(), "valid[%s]" % key, "isValid=%s" % sh.isValid())
    check(sh.isClosed(), "closed[%s]" % key, "isClosed=%s" % sh.isClosed())
    check(len(sh.Solids) == 1, "singleSolid[%s]" % key, "solids=%d" % len(sh.Solids))
    bb = rec["bbox_mm"]
    exp = rec["bay_bounds_mm"]
    dif = max(abs(a - b) for a, b in zip(bb, exp))
    check(dif < 1e-4, "bboxEqualsCornerBay[%s]" % key,
          "bbox=(%.4f,%.4f,%.4f)-(%.4f,%.4f,%.4f), maxdiff=%.3g" % tuple(bb + [dif]))
    # 独立对账加长空心管的体积：984 mm² × (底中线长 L + 两端各 EXT 的轴向加长)。
    raw_expected = AREA * (rec["bottom_center_length_mm"] + 2.0 * EXT)
    rec["raw_expected_volume_mm3"] = raw_expected
    rec["trimmed_volume_mm3"] = rec["hollow_raw_volume_mm3"] - sh.Volume
    check(abs(rec["hollow_raw_volume_mm3"] - raw_expected) < 1e-2, "rawSectionExtrusion[%s]" % key,
          "rawHollow=%.6f, expected area984*(L+2ext)=%.6f mm3" % (rec["hollow_raw_volume_mm3"], raw_expected))
    check(0.0 < sh.Volume < rec["hollow_raw_volume_mm3"] - 1.0, "materialTrimmedByBay[%s]" % key,
          "vol=%.6f, rawHollow=%.6f, removed by free-cut+cap=%.6f mm3 (%.2f%%)" % (
              sh.Volume, rec["hollow_raw_volume_mm3"], rec["trimmed_volume_mm3"],
              100.0 * rec["trimmed_volume_mm3"] / rec["hollow_raw_volume_mm3"]))
    check(abs(rec["section_area_mm2"] - 984.0) < 1e-9, "sectionArea[%s]" % key,
          "100x150 wall2 -> area=%.3f mm2" % rec["section_area_mm2"])
    check(sh.Volume > 0 and sh.Volume * DENSITY * 1e-9 > 0, "positiveMass[%s]" % key,
          "mass=%.6f kg" % rec["mass_kg_steel"])

vols = [r["volume_mm3"] for r in members]
check(max(vols) - min(vols) < 1e-5, "fourBraceVolumesEqual", "min=%.6f max=%.6f delta=%.3g" % (min(vols), max(vols), max(vols) - min(vols)))
check(len(shapes) == 4, "braceCount", "count=%d" % len(shapes))

# 固定框的“外部包络”只用于不干涉/接触检查与示意，不是本版交付的框几何。
F1 = P["reference_frames"][0]
F2 = P["reference_frames"][1]


def envelope_ring(fr):
    ox0, ox1 = fr["outer_x_mm"]
    oy0, oy1 = fr["outer_y_mm"]
    z0, z1 = fr["z_mm"]
    sw = fr["section_width_mm"]
    outer = Part.makeBox(ox1 - ox0, oy1 - oy0, z1 - z0, App.Vector(ox0, oy0, z0))
    inner = Part.makeBox(ox1 - ox0 - 2 * sw, oy1 - oy0 - 2 * sw, z1 - z0, App.Vector(ox0 + sw, oy0 + sw, z0))
    return outer.cut(inner).removeSplitter()


F1ENV = envelope_ring(F1)
F2ENV = envelope_ring(F2)

all_common = []
contacts = []
for rec, sh in zip(members, shapes):
    key = rec["corner"]
    rec["frame_contact_distance_mm"] = {}
    for fk, env in [("F1", F1ENV), ("F2", F2ENV)]:
        common = sh.common(env)
        cv = common.Volume if not common.isNull() else 0.0
        all_common.append({"brace": rec["name"], "frame_envelope": fk, "common_volume_mm3": cv})
        check(abs(cv) < 1e-3, "noSolidOverlap[%s,%s]" % (key, fk), "common volume=%.9g mm3" % cv)
        dist = sh.distToShape(env)[0]
        rec["frame_contact_distance_mm"][fk] = dist
        contacts.append({"brace": rec["name"], "frame_envelope": fk, "distance_mm": dist})
        check(dist < 1e-4, "touchesFrameEnvelope[%s,%s]" % (key, fk),
              "min distance=%.9g mm (0 means the brace meets the frame envelope)" % dist)

for i in range(len(shapes)):
    for j in range(i + 1, len(shapes)):
        common = shapes[i].common(shapes[j])
        cv = common.Volume if not common.isNull() else 0.0
        check(abs(cv) < 1e-3, "noSolidOverlap[%s,%s]" % (members[i]["corner"], members[j]["corner"]), "common volume=%.9g mm3" % cv)

total_vol = sum(sh.Volume for sh in shapes)
total_mass = total_vol * DENSITY * 1e-9

# 可视化/参考用包络导出为 STL（不入主 FCStd）：用于预览中画固定双框。
# 主模型只导出四根主斜撑。
allbb = App.BoundBox()
for sh in shapes:
    allbb.add(sh.BoundBox)
got_all = (allbb.XMin, allbb.YMin, allbb.ZMin, allbb.XMax, allbb.YMax, allbb.ZMax)

# ---------------------------------------------------------------------------
# 导出 FCStd / STEP / STL
# ---------------------------------------------------------------------------
paths = {
    "fcstd": os.path.join(OUT_DIR, STEM + ".FCStd"),
    "step": os.path.join(OUT_DIR, STEM + ".step"),
    "stl": os.path.join(OUT_DIR, STEM + ".stl"),
}
for p in paths.values():
    if os.path.exists(p):
        os.remove(p)

doc.saveAs(paths["fcstd"])
print("SAVED|FCStd|%s|%d bytes" % (paths["fcstd"], os.path.getsize(paths["fcstd"])))

import Import  # noqa: E402
import Mesh  # noqa: E402

objs = [o for o in doc.Objects if o.TypeId == "Part::Feature"]
Import.export(objs, paths["step"])
print("SAVED|STEP|%s|%d bytes" % (paths["step"], os.path.getsize(paths["step"])))
Mesh.export(objs, paths["stl"])
print("SAVED|STL|%s|%d bytes" % (paths["stl"], os.path.getsize(paths["stl"])))

# 参考包络 STL 只用于预览：固定框外部包络，不是本版模型组成。
ref_stl = {}
refdoc = App.newDocument("PreviewReferenceOnly")
try:
    for fk, env in [("F1", F1ENV), ("F2", F2ENV)]:
        ro = refdoc.addObject("Part::Feature", "Envelope_" + fk)
        ro.Shape = env
    refdoc.recompute()
    for fk in ["F1", "F2"]:
        rp = os.path.join(OUT_DIR, "_ref_envelope_%s.stl" % fk)
        Mesh.export([refdoc.getObject("Envelope_" + fk)], rp)
        ref_stl[fk] = rp
        print("SAVED|REF_STL|%s|%d bytes" % (rp, os.path.getsize(rp)))
finally:
    App.closeDocument(refdoc.Name)

# STEP 回读
step_solids = None
try:
    step_shape = Part.read(paths["step"])
    step_vol = step_shape.Volume
    step_solids = len(step_shape.Solids)
    check(abs(step_vol - total_vol) < 1.0, "STEP round-trip volume", "read back=%.4f expected=%.4f mm3" % (step_vol, total_vol))
    check(step_solids == 4, "STEP solids count", "solids=%d expected=4" % step_solids)
except Exception as e:  # noqa: BLE001
    print("WARN STEP round-trip failed:", e)
    check(False, "STEP round-trip", str(e))

# FCStd 回读
try:
    App.closeDocument(doc.Name)
    reopened = App.openDocument(paths["fcstd"])
    found = {o.Name: o for o in reopened.Objects if o.TypeId == "Part::Feature"}
    rv = sum(o.Shape.Volume for o in found.values())
    check(len(found) == 4 and abs(rv - total_vol) < 1.0, "FCStd reopen",
          "Part::Feature objects=%d, total volume=%.4f" % (len(found), rv))
    gr = [o for o in reopened.Objects if o.TypeId == "App::DocumentObjectGroup"]
    gok = len(gr) == 1 and len(gr[0].Group) == 4
    check(gok, "FCStd group", "groups=%d, first group objects=%s" % (len(gr), [o.Name for o in gr[0].Group] if gr else []))
    p_ok = all(
        abs(float(o.ProfileWidth) - 100.0) < 1e-9 and abs(float(o.ProfileHeight) - 150.0) < 1e-9
        and abs(float(o.WallThickness) - 2.0) < 1e-9 and o.AssetId == "RHS_100x150x2"
        and abs(float(o.SlopeAngle) - members[0]["slope_angle_deg"]) < 1e-6
        for o in found.values())
    check(p_ok, "FCStd saved parameters", "W=100 H=150 T=2 asset=RHS_100x150x2, SlopeAngle=%.6f deg" % members[0]["slope_angle_deg"])
    for o in found.values():
        check(o.Shape.isValid() and len(o.Shape.Solids) == 1, "FCStd reopened valid[%s]" % o.Name, "valid=True solids=1")
    App.closeDocument(reopened.Name)
except Exception as e:  # noqa: BLE001
    print("WARN FCStd reopen failed:", e)
    check(False, "FCStd reopen", str(e))

# ---------------------------------------------------------------------------
# 报告数据
# ---------------------------------------------------------------------------
all_ok = all(c["pass"] for c in checks)
report = {
    "ok": all_ok,
    "params": P,
    "units": "mm",
    "date": P.get("slide_date", "2026-12-20"),
    "steel_density_kg_per_m3": DENSITY,
    "members": members,
    "member_count": len(members),
    "brace_section_area_mm2": AREA,
    "brace_slope_angle_deg": members[0]["slope_angle_deg"],
    "brace_vertical_projection_height_mm": members[0]["vertical_projection_height_mm"],
    "total_volume_mm3": total_vol,
    "total_mass_kg_steel": total_mass,
    "overall_bbox_mm": list(got_all),
    "overall_size_mm": [allbb.XLength, allbb.YLength, allbb.ZLength],
    "frame_envelope_overlap_checks": all_common,
    "frame_envelope_contact_checks": contacts,
    "reference_frame_envelopes_for_preview_only": {
        "note": "示意/干涉检查用固定框外部包络（实心厚框），不是本版交付的框管几何，也不计入本版体积重量。",
        "F1": P["reference_frames"][0],
        "F2": P["reference_frames"][1],
    },
    "step_solids": step_solids,
    "checks": checks,
    "failed_checks": [c for c in checks if not c["pass"]],
    "files": {k: {"path": v, "bytes": os.path.getsize(v)} for k, v in paths.items()},
    "preview_reference_stls": ref_stl,
    "elapsed_s": time.time() - t0,
}
with open(os.path.join(OUT_DIR, "validation.json"), "w", encoding="utf-8") as f:
    json.dump(report, f, ensure_ascii=False, indent=2)

# 下料/几何摘要 CSV
csv_path = os.path.join(OUT_DIR, "主斜撑清单.csv")
with open(csv_path, "w", newline="", encoding="utf-8-sig") as f:
    w = csv.writer(f)
    w.writerow(["编号", "位置", "数量", "规格", "截面面积(mm²)", "平面投影长(mm)", "底中线三维长(mm)", "倾角(°)",
                "竖向投影高(mm)", "起端底点(x,y,z mm)", "末端底点(x,y,z mm)", "单根体积(mm³)", "单根估重(kg)",
                "包围盒Xmin", "包围盒Ymin", "包围盒Zmin", "包围盒Xmax", "包围盒Ymax", "包围盒Zmax", "切角说明"])
    for r in members:
        w.writerow([r["name"], r["label"], 1, r["asset_id"], "%.0f" % r["section_area_mm2"],
                    clean(r["plan_projection_length_mm"], 3), clean(r["bottom_center_length_mm"], 3),
                    clean(r["slope_angle_deg"], 4), clean(r["vertical_projection_height_mm"], 3),
                    ",".join(clean(x, 3) for x in r["start_bottom_center_mm"]),
                    ",".join(clean(x, 3) for x in r["end_bottom_center_mm"]),
                    "%.3f" % r["volume_mm3"], clean(r["mass_kg_steel"], 4)] +
                   [clean(x, 3) for x in r["bbox_mm"]] +
                   ["四角空档自由竖向切角；超出Z=750的尖端平切；不含次斜撑"])
    w.writerow(["合计", "四根主斜撑", 4, "RHS_100x150x2", "", "", "", "", "", "", "", "%.3f" % total_vol,
                clean(total_mass, 4)] + [clean(x, 3) for x in got_all] + [""])
print("SAVED|CSV|%s|%d bytes" % (csv_path, os.path.getsize(csv_path)))

print("RESULT|%s|checks=%d failed=%d|members=%d|elapsed=%.1fs" % (
    "OK" if all_ok else "FAILED", len(checks), len(report["failed_checks"]), len(members), report["elapsed_s"]))
for r in members:
    print("MAINBRACE|%s|vol=%.4f mm3|mass=%.5f kg|bbox=(%.3f,%.3f,%.3f)-(%.3f,%.3f,%.3f)" % (
        r["corner"], r["volume_mm3"], r["mass_kg_steel"], *r["bbox_mm"]))
print("TOTAL|count=4|vol=%.4f mm3|mass=%.5f kg|bbox=(%.3f,%.3f,%.3f)-(%.3f,%.3f,%.3f)|area=%.1f|L3=%.6f|theta=%.6f|projH=%.6f" % (
    total_vol, total_mass, *got_all, AREA, members[0]["bottom_center_length_mm"], members[0]["slope_angle_deg"], members[0]["vertical_projection_height_mm"]))
for c in report["failed_checks"]:
    print("FAILED|%s|%s" % (c["label"], c["detail"]))
