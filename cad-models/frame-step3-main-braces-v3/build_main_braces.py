# -*- coding: utf-8 -*-
r"""
build_main_braces.py — 第三步 v3：四根主斜撑（100×150×2 RHS，内三角 V 口贯穿上表面）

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
  * v2 节点（保留 v1 的下端外三角）：把加长斜管减 F2 外包厚环（Z 600..750），
    上端成为内凹 V 口、两翼贴 F2 相邻两外侧面；但 v2 还沿用了 v1 的
    “全局 Z≤750 水平顶切”，导致倾斜上表面在到达 F2 外角前就被截成直边，
    V 口只出现在底面和 Z=750 水平小平台上，上表面看起来不是 V 口。
  * v3 节点（本版，响应“上表面不是内凹V口”）：取消 Z≤750 的整体顶切，
    改为把 F2 外包厚环沿 Z 从 600 延伸到 1200（切穿上表面所需，1200/1500 同结果），
    用这个加高的 F2 外包体去切斜管，只保留与杆身连通的主 Solid。
    于是 F2 外角两条竖直外侧面把内凹 V 口从上到下切穿上表面：
    下表面、上表面、各水平截面的缺口轮廓一致（绕 F2 外角的 90° 内凹 V 口）。
    代价/结果：上表面自然延伸到 F2 外角，角点处约 Z=751.77，两翼外尖端最高
    Z=759.489（比 F2 顶面 750 高 9.489 mm）。两框几何保持不动，F1 端及 v1/v2
    已有的全部几何完整保留，只新增顶部两翼尖上方的一块材料（+6752.867 mm³/根）。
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
# v3：F1 端沿用 +260、F2 端沿用 +100 的轴向加长（同 v2；实测外延 100/150/200/260 主实体一致）。
BACK_EXT = 260.0
FRONT_EXT = 100.0
# v3：取消 Z≤750 的整体顶切——否则倾斜上表面会被水平面提前截成直边，V 口到不了上表面。
# KEEP_TOP_Z 只是布尔包围上限（远高于连接件）；F2 切除环沿 Z 从 600 延伸到 F2_CUT_TOP_Z=1200。
KEEP_TOP_Z = 2000.0
F2_CUT_TOP_Z = 1200.0
V3_ZMAX_MM = 759.488518        # 取消水平顶切后，上表面两翼外尖端的自然最高点 Z（mm）
V3_VOLUME_MM3 = 3872136.8984   # 每根 v3 实测体积（mm³），用于四根一致/回归
V3_ADDED_VS_V1_MM3 = 78223.989058
V3_ADDED_VS_V2_MM3 = 6752.867037

doc = App.newDocument(str(P["document_name"]))
doc.Label = str(P["name"])

members = []
shapes = []


def tube_prism(start, axis_t, lateral_b, upward_n, W_, H_, T_, length, back_ext, front_ext):
    """加长斜置 RHS 的空心实体；start=A 是底截面中心线起端，axis_t 指向 B。

    世界坐标 = start + s*axis_t + w*lateral_b + n*upward_n。
    外截面 w∈[-W/2,W/2], n∈[0,H]；内腔 w∈[-W/2+T,W/2-T], n∈[T,H-T]。
    两端为了布尔修剪分别向外加长：F1 端起于 s=-back_ext，F2 端止于
    s=length+front_ext。
    """
    base = start - axis_t * back_ext
    total = length + back_ext + front_ext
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


def envelope_ring(fr):
    """固定框四根框管的外包轴对齐盒并集（实心厚环）。

    ring = outer box - 向内偏移截面宽 sw 的开口；它正是四根框管各自
    BoundBox 的并集，也是 v2 上端内三角切口要减去的 F2 外包体积。
    仅用于切除连接件与接触/干涉校验，不加入交付的主斜撑文档。
    """
    ox0, ox1 = fr["outer_x_mm"]
    oy0, oy1 = fr["outer_y_mm"]
    z0, z1 = fr["z_mm"]
    sw = fr["section_width_mm"]
    outer = Part.makeBox(ox1 - ox0, oy1 - oy0, z1 - z0, App.Vector(ox0, oy0, z0))
    inner = Part.makeBox(ox1 - ox0 - 2 * sw, oy1 - oy0 - 2 * sw, z1 - z0, App.Vector(ox0 + sw, oy0 + sw, z0))
    return outer.cut(inner).removeSplitter()


F1 = P["reference_frames"][0]
F2 = P["reference_frames"][1]
F1ENV = envelope_ring(F1)
F2ENV = envelope_ring(F2)


def envelope_ring_raised(fr, z_top):
    """同平面轮廓的固定框外包厚环，但 Z 从框底延伸到 z_top。

    v3 用它把内凹 V 口切穿上表面：F2 外角的外侧面在 Z>750 处虽然真实框管已结束，
    但这两条竖直外棱面要继续向上延伸成为切面，才能把斜管上表面切成 V 口。
    """
    ox0, ox1 = fr["outer_x_mm"]
    oy0, oy1 = fr["outer_y_mm"]
    z0 = fr["z_mm"][0]
    sw = fr["section_width_mm"]
    outer = Part.makeBox(ox1 - ox0, oy1 - oy0, z_top - z0, App.Vector(ox0, oy0, z0))
    inner = Part.makeBox(ox1 - ox0 - 2 * sw, oy1 - oy0 - 2 * sw, z_top - z0, App.Vector(ox0 + sw, oy0 + sw, z0))
    return outer.cut(inner).removeSplitter()


F2ENV_CUT = envelope_ring_raised(F2, F2_CUT_TOP_Z)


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

    outer_raw, inner_raw, hollow_raw = tube_prism(
        A, axis_t, lateral_b, upward_n, W, H, T, L, BACK_EXT, FRONT_EXT)
    # 先按 F1 内侧半空间修剪（v3：Z 只保留 ≥0，不设 750 顶切）。这里必须向 F2 方向继续放开，
    # 不能先截到 B=(F2 外角)——上端两翼正是要越过 B 的平面后才被 F2 外包体切出。
    # 四个角按各自的 dx/dy 朝向决定开口方向；MARGIN=10000 远超所需，仅作布尔包围。
    MARGIN = 10000.0
    kx0, kx1 = (A.x, A.x + MARGIN) if dx > 0 else (A.x - MARGIN, A.x)
    ky0, ky1 = (A.y, A.y + MARGIN) if dy > 0 else (A.y - MARGIN, A.y)
    keep = Part.makeBox(kx1 - kx0, ky1 - ky0, KEEP_TOP_Z, App.Vector(kx0, ky0, 0.0))
    # v3：keep 只包围 F1 侧 + Z≥0；再用加高的 F2 外包厚环（Z 600..1200）切出贯穿上表面的 V 口。
    clipped = hollow_raw.common(keep).removeSplitter()
    notch_compound = clipped.cut(F2ENV_CUT).removeSplitter()
    notch_solids = sorted(notch_compound.Solids, key=lambda s: s.Volume, reverse=True)
    if len(notch_solids) != 1:
        raise RuntimeError("v3 expected one connected main Solid for %s, got %d: %s" % (
            key, len(notch_solids), [s.Volume for s in notch_solids]))
    brace = notch_solids[0].copy()
    res = brace.BoundBox
    print("V3|%s|clipped.vol=%.6f|notch_compound.vol=%.6f|notch_solids=%d|brace.vol=%.6f|"
          "brace.faces=%d|valid=%s|closed=%s|bbox=(%.6f,%.6f,%.6f)-(%.6f,%.6f,%.6f)" % (
              key, clipped.Volume, notch_compound.Volume, len(notch_solids), brace.Volume,
              len(brace.Faces), brace.isValid(), brace.isClosed(),
              res.XMin, res.YMin, res.ZMin, res.XMax, res.YMax, res.ZMax))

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
    obj.CornerPoints = "F1端保留外三角；F2端内凹V口贯穿上表面；取消Z≤750顶切；翼尖最高Z=759.489"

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
        "corner_keep_region_bounds_mm": [kx0, ky0, 0.0, kx1, ky1, KEEP_TOP_Z],
        "f2_envelope_bounds_mm": [F2["outer_x_mm"][0], F2["outer_y_mm"][0], F2["z_mm"][0],
                                   F2["outer_x_mm"][1], F2["outer_y_mm"][1], F2["z_mm"][1]],
        "f2_cut_envelope_bounds_mm": [F2["outer_x_mm"][0], F2["outer_y_mm"][0], F2["z_mm"][0],
                                      F2["outer_x_mm"][1], F2["outer_y_mm"][1], F2_CUT_TOP_Z],
        "clipped_bay_volume_mm3": clipped.Volume,
        "notch_components_total": len(notch_solids),
        "discarded_component_volume_mm3": notch_compound.Volume - brace.Volume,
        "top_rise_above_f2_top_mm": res.ZMax - Z_TOP_CUT,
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
        "back_extension_A_mm": BACK_EXT,
        "forward_extension_B_mm": FRONT_EXT,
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
    # v3 的四角包围盒：v1 的 F1 内角三坐标保持；朝 F2 外角外侧对称多出
    # W/sqrt(2) = 70.710678 mm；Z 上限不再是 750，而是上表面两翼外尖端的自然最高点
    # V3_ZMAX_MM=759.488518（取消水平顶切的结果）。
    R = W / math.sqrt(2.0)
    bx, by = rec["end_bottom_center_mm"][0], rec["end_bottom_center_mm"][1]
    rdx, rdy = rec["delta_mm"][0], rec["delta_mm"][1]
    exp = ([50.0, 50.0, 0.0, bx + R, by + R, V3_ZMAX_MM] if rdx > 0 and rdy > 0 else
           [bx - R, 50.0, 0.0, 7950.0, by + R, V3_ZMAX_MM] if rdx < 0 and rdy > 0 else
           [50.0, by - R, 0.0, bx + R, 6750.0, V3_ZMAX_MM] if rdx > 0 and rdy < 0 else
           [bx - R, by - R, 0.0, 7950.0, 6750.0, V3_ZMAX_MM])
    rec["v3_expected_bbox_mm"] = exp
    dif = max(abs(a - b) for a, b in zip(bb, exp))
    check(dif < 1e-4, "bboxEqualsV3Envelope[%s]" % key,
          "bbox=(%.4f,%.4f,%.4f)-(%.4f,%.4f,%.4f), maxdiff=%.3g" % tuple(bb + [dif]))
    # 独立对账加长空心管的体积：984 mm² × (底中线长 L + 两端轴向加长)。
    raw_expected = AREA * (rec["bottom_center_length_mm"] + BACK_EXT + FRONT_EXT)
    rec["raw_expected_volume_mm3"] = raw_expected
    rec["trimmed_volume_mm3"] = rec["hollow_raw_volume_mm3"] - sh.Volume
    check(abs(rec["hollow_raw_volume_mm3"] - raw_expected) < 1e-2, "rawSectionExtrusion[%s]" % key,
          "rawHollow=%.6f, expected area984*(L+260+100)=%.6f mm3" % (rec["hollow_raw_volume_mm3"], raw_expected))
    check(0.0 < sh.Volume < rec["hollow_raw_volume_mm3"] - 1.0, "materialTrimmedByV3[%s]" % key,
          "vol=%.6f, rawHollow=%.6f, removed by F1 bay + F2 envelope=%.6f mm3 (%.2f%%)" % (
              sh.Volume, rec["hollow_raw_volume_mm3"], rec["trimmed_volume_mm3"],
              100.0 * rec["trimmed_volume_mm3"] / rec["hollow_raw_volume_mm3"]))
    check(abs(sh.Volume - V3_VOLUME_MM3) < 0.05, "v3ReferenceVolume[%s]" % key,
          "vol=%.6f expected=%.6f mm3 (probe invariant for F2 cut ring z_top 1200..1500)" % (sh.Volume, V3_VOLUME_MM3))
    check(rec["bbox_mm"][5] > Z_TOP_CUT + 1.0, "topSurfaceRisesAboveF2Top[%s]" % key,
          "zmax=%.6f mm = F2 top 750 + %.6f mm (no Z<=750 cap)" % (rec["bbox_mm"][5], rec["bbox_mm"][5] - Z_TOP_CUT))
    check(abs(rec["section_area_mm2"] - 984.0) < 1e-9, "sectionArea[%s]" % key,
          "100x150 wall2 -> area=%.3f mm2" % rec["section_area_mm2"])
    check(sh.Volume > 0 and sh.Volume * DENSITY * 1e-9 > 0, "positiveMass[%s]" % key,
          "mass=%.6f kg" % rec["mass_kg_steel"])

vols = [r["volume_mm3"] for r in members]
check(max(vols) - min(vols) < 1e-5, "fourBraceVolumesEqual", "min=%.6f max=%.6f delta=%.3g" % (min(vols), max(vols), max(vols) - min(vols)))
check(len(shapes) == 4, "braceCount", "count=%d" % len(shapes))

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

# ---------------------------------------------------------------------------
# v3 专项校核 1：真实 F2 薄壁框件面接触 + 无穿入
# ---------------------------------------------------------------------------
FRAMES_DOC = os.path.join(os.path.dirname(HERE), "frame-step3-complete-assembly", "框架1_框架2_按第三步布置.FCStd")
frame_doc = App.openDocument(FRAMES_DOC)
f2_parts = {o.Name: o.Shape.copy() for o in frame_doc.Objects
            if o.TypeId == "Part::Feature" and o.Name.startswith("F2_")}
App.closeDocument(frame_doc.Name)
f2_actual = Part.makeCompound(list(f2_parts.values()))
print("REF|F2_PART_COUNT|%d|volume_sum=%.6f" % (len(f2_parts), sum(s.Volume for s in f2_parts.values())))

for rec, sh in zip(members, shapes):
    key = rec["corner"]
    common = sh.common(f2_actual)
    cv = common.Volume if not common.isNull() else 0.0
    check(abs(cv) < 1e-3, "noSolidOverlapActualF2[%s]" % key, "common volume=%.9g mm3" % cv)
    dist = sh.distToShape(f2_actual)[0]
    check(dist < 1e-4, "touchesActualF2[%s]" % key,
          "min distance=%.9g mm to real F2 mitered RHS parts" % dist)
    by_plane = {}
    by_plane_mating = {}
    face_details = []
    # F2 实体实际只占 Z 600..750。v3 的竖直贴合面（整面 704.024891 mm²）延伸到 Z=759.489，
    # 其中 Z≤750 的部分才真正与 F2 表面贴合（每面 540.537213 mm²，与 v2 完全相同）；
    # Z>750 的窄条（约 163.49 mm²/面）是 V 口贯穿上表面后自然形成的自由端面，不贴任何实体。
    mating_window = Part.makeBox(9000.0, 9000.0, F2["z_mm"][1] - F2["z_mm"][0],
                                 App.Vector(-500.0, -500.0, F2["z_mm"][0]))
    for fi, face in enumerate(sh.Faces):
        normal = face.normalAt(0, 0)
        fbb = face.BoundBox
        target = None
        if abs(abs(normal.x) - 1.0) < 1e-6:
            plane = 0.5 * (fbb.XMin + fbb.XMax)
            target = F2["outer_x_mm"][0] if normal.x > 0 else F2["outer_x_mm"][1]
            pname = "X=%.4f" % target
        elif abs(abs(normal.y) - 1.0) < 1e-6:
            plane = 0.5 * (fbb.YMin + fbb.YMax)
            target = F2["outer_y_mm"][0] if normal.y > 0 else F2["outer_y_mm"][1]
            pname = "Y=%.4f" % target
        else:
            continue
        if target is None or abs(plane - target) > 1e-5:
            continue
        # 该面是否真的贴在 F2 的实体表面（而不是只在包围平面上）？
        if face.distToShape(f2_actual)[0] > 1e-5:
            continue
        area = float(face.Area)
        mk = face.common(mating_window)
        mating = float(sum(f.Area for f in mk.Faces)) if (not mk.isNull() and len(mk.Faces) > 0) else 0.0
        by_plane[pname] = by_plane.get(pname, 0.0) + area
        by_plane_mating[pname] = by_plane_mating.get(pname, 0.0) + mating
        face_details.append({
            "face_index": fi,
            "plane": pname,
            "normal": [normal.x, normal.y, normal.z],
            "area_mm2": area,
            "mating_area_within_f2_height_mm2": mating,
            "free_area_above_f2_top_mm2": area - mating,
            "bbox_mm": [fbb.XMin, fbb.YMin, fbb.ZMin, fbb.XMax, fbb.YMax, fbb.ZMax],
        })
    plane_areas = dict(sorted(by_plane.items()))
    mating_areas = dict(sorted(by_plane_mating.items()))
    total_contact = sum(plane_areas.values())
    total_mating = sum(mating_areas.values())
    rec["f2_actual_contact_area_mm2"] = plane_areas
    rec["f2_actual_contact_area_total_mm2"] = total_contact
    rec["f2_actual_mating_area_mm2"] = mating_areas
    rec["f2_actual_mating_area_total_mm2"] = total_mating
    rec["f2_actual_contact_faces"] = face_details
    rec["f2_actual_free_area_above_f2_top_mm2"] = total_contact - total_mating
    print("CONTACT|%s|faces=%d|full_area=%.6f|mating_area=%.6f|free_above_750=%.6f|whole_by_plane=%s|mating_by_plane=%s" % (
        key, len(face_details), total_contact, total_mating, total_contact - total_mating,
        json.dumps(plane_areas, ensure_ascii=False), json.dumps(mating_areas, ensure_ascii=False)))
    check(len(plane_areas) == 2, "contactOnTwoAdjacentF2OuterFaces[%s]" % key,
          "planes=%s" % plane_areas)
    vals_whole = list(plane_areas.values())
    check(len(vals_whole) == 2 and abs(vals_whole[0] - vals_whole[1]) < 1e-3 and abs(total_contact - 1408.049782) < 0.05,
          "v3FullVerticalFaces[%s]" % key,
          "whole vertical contact faces=%.6f / %.6f mm2, total=%.6f mm2（贴 F2 外侧面 x/y=...，Z 600..759.489）" % (
              vals_whole[0], vals_whole[1], total_contact))
    vals = list(mating_areas.values())
    check(len(vals) == 2 and min(vals) > 500.0 and abs(vals[0] - vals[1]) < 1e-3,
          "substantialSymmetricWeldContact[%s]" % key,
          "mating areas=%.6f / %.6f mm2, total=%.6f mm2（仅 Z 600..750 真正贴着 F2）" % (vals[0], vals[1], total_mating))
    check(abs(total_mating - 1081.074426) < 0.05, "v3MatingAreaEqualsV2[%s]" % key,
          "mating area=%.6f mm2 vs v2 1081.074426 mm2：取消顶切没有减少真实贴合面积" % total_mating)

# ---------------------------------------------------------------------------
# v3 专项校核 2：与 v1、v2 四根主斜撑逐件对账
#   - 相对 v1：v1 的全部材料 100% 保留；新增的只是顶部贯穿 V 口的补料（含 v2 的两翼）
#   - 相对 v2：v2 的全部材料 100% 保留；只新增顶部 V 口楔形料 6752.867 mm³/根
# ---------------------------------------------------------------------------
V1_BRACES_DOC = os.path.join(os.path.dirname(HERE), "frame-step3-main-braces", "四根主斜撑_100x150x2.FCStd")
v1_doc = App.openDocument(V1_BRACES_DOC)
v1_parts = {o.Name: o.Shape.copy() for o in v1_doc.Objects
            if o.TypeId == "Part::Feature" and o.Name.startswith("Brace_Main_")}
App.closeDocument(v1_doc.Name)
print("REF|V1_BRACE_COUNT|%d|volume_sum=%.6f" % (len(v1_parts), sum(s.Volume for s in v1_parts.values())))

V2_BRACES_DOC = os.path.join(os.path.dirname(HERE), "frame-step3-main-braces-v2",
                             "四根主斜撑_内三角节点_100x150x2.FCStd")
v2_doc = App.openDocument(V2_BRACES_DOC)
v2_parts = {o.Name: o.Shape.copy() for o in v2_doc.Objects
            if o.TypeId == "Part::Feature" and o.Name.startswith("Brace_Main_")}
App.closeDocument(v2_doc.Name)
print("REF|V2_BRACE_COUNT|%d|volume_sum=%.6f" % (len(v2_parts), sum(s.Volume for s in v2_parts.values())))

total_added = 0.0
total_added_vs_v2 = 0.0
for rec, sh in zip(members, shapes):
    key = rec["corner"]
    old = v1_parts.get(rec["name"])
    if old is None:
        check(False, "v1BaselineExists[%s]" % key, "missing %s in v1" % rec["name"])
        continue
    common = sh.common(old)
    retained = common.Volume if not common.isNull() else 0.0
    removed_shape = old.cut(sh)
    removed = removed_shape.Volume if not removed_shape.isNull() else 0.0
    added_shape = sh.cut(old)
    added = added_shape.Volume if not added_shape.isNull() else 0.0
    added_solids = len(added_shape.Solids)
    total_added += added
    rec["v1_volume_mm3"] = old.Volume
    rec["v1_retained_volume_mm3"] = retained
    rec["v1_removed_volume_mm3"] = removed
    rec["v3_added_volume_vs_v1_mm3"] = added
    rec["v3_added_solids_vs_v1"] = added_solids
    check(abs(retained - old.Volume) < 1e-3, "v1ShapeFullyRetained[%s]" % key,
          "common=%.6f old=%.6f mm3" % (retained, old.Volume))
    check(abs(removed) < 1e-3, "noV1MaterialRemoved[%s]" % key, "old.cut(new)=%.9g mm3" % removed)
    check(abs(added - V3_ADDED_VS_V1_MM3) < 0.05 and added_solids == 1, "v3AddsThroughTopWingsVsV1[%s]" % key,
          "new.cut(old)=%.6f mm3 in %d solids (expected %.6f in 1 = v2 two wings + top V wedge)" % (
              added, added_solids, V3_ADDED_VS_V1_MM3))
    old2 = v2_parts.get(rec["name"])
    if old2 is None:
        check(False, "v2BaselineExists[%s]" % key, "missing %s in v2" % rec["name"])
        continue
    common2 = sh.common(old2)
    retained2 = common2.Volume if not common2.isNull() else 0.0
    removed2_shape = old2.cut(sh)
    removed2 = removed2_shape.Volume if not removed2_shape.isNull() else 0.0
    added2_shape = sh.cut(old2)
    added2 = added2_shape.Volume if not added2_shape.isNull() else 0.0
    added2_solids = len(added2_shape.Solids)
    total_added_vs_v2 += added2
    rec["v2_volume_mm3"] = old2.Volume
    rec["v2_retained_volume_mm3"] = retained2
    rec["v2_removed_volume_mm3"] = removed2
    rec["v3_added_volume_vs_v2_mm3"] = added2
    rec["v3_added_solids_vs_v2"] = added2_solids
    check(abs(retained2 - old2.Volume) < 1e-3, "v2ShapeFullyRetained[%s]" % key,
          "common=%.6f old=%.6f mm3" % (retained2, old2.Volume))
    check(abs(removed2) < 1e-3, "noV2MaterialRemoved[%s]" % key, "old2.cut(new)=%.9g mm3" % removed2)
    check(abs(added2 - V3_ADDED_VS_V2_MM3) < 0.05 and added2_solids == 1, "v3AddsTopVNotchWedge[%s]" % key,
          "new.cut(old2)=%.6f mm3 in %d solids (expected %.6f in 1)" % (added2, added2_solids, V3_ADDED_VS_V2_MM3))

for i in range(len(shapes)):
    for j in range(i + 1, len(shapes)):
        common = shapes[i].common(shapes[j])
        cv = common.Volume if not common.isNull() else 0.0
        check(abs(cv) < 1e-3, "noSolidOverlap[%s,%s]" % (members[i]["corner"], members[j]["corner"]), "common volume=%.9g mm3" % cv)

total_vol = sum(sh.Volume for sh in shapes)
total_mass = total_vol * DENSITY * 1e-9
v1_total_vol = sum(s.Volume for s in v1_parts.values())
v2_total_vol = sum(s.Volume for s in v2_parts.values())
v3_total_added_vol = sum(r["v3_added_volume_vs_v1_mm3"] for r in members)
v3_total_added_vs_v2 = sum(r["v3_added_volume_vs_v2_mm3"] for r in members)
contact_total_all = sum(r["f2_actual_contact_area_total_mm2"] for r in members)
mating_total_all = sum(r["f2_actual_mating_area_total_mm2"] for r in members)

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
    "design_version": "v3-inner-notch-through-top",
    "total_volume_mm3": total_vol,
    "total_mass_kg_steel": total_mass,
    "v1_total_volume_mm3": v1_total_vol,
    "v2_total_volume_mm3": v2_total_vol,
    "total_added_volume_vs_v1_mm3": v3_total_added_vol,
    "total_added_mass_vs_v1_kg_steel": v3_total_added_vol * DENSITY * 1e-9,
    "total_added_volume_vs_v2_mm3": v3_total_added_vs_v2,
    "total_added_mass_vs_v2_kg_steel": v3_total_added_vs_v2 * DENSITY * 1e-9,
    "f2_actual_contact_area_all_four_mm2": contact_total_all,
    "f2_actual_mating_area_all_four_mm2": mating_total_all,
    "f2_actual_free_area_above_f2_top_all_four_mm2": contact_total_all - mating_total_all,
    "max_z_mm": got_all[5],
    "top_rise_above_f2_top_mm": got_all[5] - Z_TOP_CUT,
    "v3_joint_note": "v3 取消 v1/v2 的 Z≤750 水平顶切，F2 外包切除环沿 Z 延伸到 1200，使内凹 V 口贯穿上表面：下表面、上表面与各水平截面的缺口形状一致。v1、v2 的全部几何完整保留（逐件布尔对账 old.cut(new)=0），仅新增顶部 V 口补料 6752.867 mm³/根。F2 端竖直贴合面整面 704.024891 mm²/面，其中真正贴真实 F2 外表面（Z 600..750）的仍是 540.537213 mm²/面、合计 1081.074426 mm²/根；Z>750 的自由窄条约 163.49 mm²/面不贴任何实体。最高点为上表面两翼外尖端 Z=759.489（比 F2 顶面高 9.489），角点约 751.77。",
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
                "包围盒Xmin", "包围盒Ymin", "包围盒Zmin", "包围盒Xmax", "包围盒Ymax", "包围盒Zmax",
                "F2贴合F2表面面积(mm²)", "F2竖直贴合面整面面积(mm²)", "节点说明"])
    for r in members:
        w.writerow([r["name"], r["label"], 1, r["asset_id"], "%.0f" % r["section_area_mm2"],
                    clean(r["plan_projection_length_mm"], 3), clean(r["bottom_center_length_mm"], 3),
                    clean(r["slope_angle_deg"], 4), clean(r["vertical_projection_height_mm"], 3),
                    ",".join(clean(x, 3) for x in r["start_bottom_center_mm"]),
                    ",".join(clean(x, 3) for x in r["end_bottom_center_mm"]),
                    "%.3f" % r["volume_mm3"], clean(r["mass_kg_steel"], 4)] +
                   [clean(x, 3) for x in r["bbox_mm"]] +
                   ["%.3f" % r["f2_actual_mating_area_total_mm2"], "%.3f" % r["f2_actual_contact_area_total_mm2"],
                    "v3内三角V口贯穿上表面：F1端保留原外三角；F2端V口贴F2相邻两外表面（Z600..750）；翼尖Z=759.489；不含次斜撑"])
    w.writerow(["合计", "四根主斜撑", 4, "RHS_100x150x2", "", "", "", "", "", "", "", "%.3f" % total_vol,
                clean(total_mass, 4)] + [clean(x, 3) for x in got_all] +
               ["%.3f" % mating_total_all, "%.3f" % contact_total_all,
                "四根均为v3内V口贯穿上表面；v1/v2原几何全部保留"])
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
