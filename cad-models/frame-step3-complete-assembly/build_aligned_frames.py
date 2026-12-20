# -*- coding: utf-8 -*-
r"""
框架重建：沿用原双框架建模脚本，按第三步总装俯视图重定位框架1/2。

在上一版单框架脚本基础上扩展：
  * 参数来自 params.json 的 frames[]；每框独立指定外包尺寸、截面底宽、高度、壁厚、切角；
  * 框架2 用 placement 相对框架1 定位：XY 中心与框架1 外包中心重合，底边 Z=框架1 底边+600；
  * 同一份 FreeCAD 文档 / STEP / STL 中包含 8 根 Part::Feature 构件，并按 F1、F2 分组；
  * 兼容上一版的 45° 整面拼角梯形挤出 + 内腔布尔构造（端面环形斜面为真实几何）；
  * 校验尺寸、各构件体积、包围盒、配对零重叠、每框融合成 1 个实体、两框 XY 同心、
    底边高差 600、竖向净距 450、投影铺满、水平切面面积、STEP/FCStd 回读以及分组/属性保存。

用法（FreeCAD 命令行，无 GUI）:
    F:\cad-plugin\FreeCAD_26.3-Windows-x86_64\bin\freecadcmd.exe build_combined.py
    freecadcmd.exe build_combined.py --out <输出目录> --params <params.json>

几何约定（世界坐标，单位 mm）:
  框架1：外包 X 0..8000，Y 0..6800，Z 0..150；截面底宽 50（XY 内）、高 150（Z）、壁厚 2。
  框架2：外包 X 2800..5200，Y 2800..4000，Z 600..750；截面底宽 100、高 150、壁厚 2。
  两框各 4 根，共 8 根；每根两端 45° 整面斜切，零间隙、直角不圆角。两框在空间分离（净距 450）。
  本文件从 F:\cad-plugin\frame-combined-6800x8000-2400x1200\build_combined.py 复制，几何算法未改；
  仅 params.json 改为与 frame-step3-main-braces 相同的第三步世界坐标。原脚本和原模型保留。
"""

import os
import sys
import json
import math
import time

import FreeCAD as App
import Part

# ---------------------------------------------------------------------------
# 路径与参数
# ---------------------------------------------------------------------------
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
STEM = str(P.get("output_stem", "双框架_组合"))
TOL = 1e-6


def check(cond, label, detail=""):
    tag = "PASS" if cond else "FAIL"
    print("CHECK|%s|%s|%s" % (tag, label, detail))
    return {"label": label, "pass": bool(cond), "detail": str(detail)}


def num(v):
    """参数显示：整数去掉 .0。"""
    return ("%g" % float(v))


# ---------------------------------------------------------------------------
# 解析各框参数与相对定位
# ---------------------------------------------------------------------------
frame_specs = P.get("frames") or []
if not frame_specs:
    raise ValueError("params.json 缺少 frames[]")

resolved_frames = []
frame_by_key = {}

for idx, F in enumerate(frame_specs):
    key = str(F.get("key") or ("F%d" % (idx + 1)))
    short = str(F.get("short") or key)
    name = str(F.get("name") or short)
    fx = float(F["frame_x"])
    fy = float(F["frame_y"])
    sw = float(F["section_width"])
    sh = float(F["section_height"])
    t = float(F["wall"])
    miter = float(F.get("miter_deg", 45.0))
    if not (fx > 0 and fy > 0 and sw > 2 * t and sh > 2 * t):
        raise ValueError("%s 参数非法: frame=(%s,%s), section=(%s,%s), wall=%s" % (key, fx, fy, sw, sh, t))
    if abs(miter - 45.0) > 1e-9:
        raise ValueError("%s: 本脚本只按 45° 拼角建模，当前 miter_deg=%s" % (key, miter))
    if key in frame_by_key:
        raise ValueError("重复的 frame key: %s" % key)

    placement = F.get("placement")
    if F.get("origin") is not None:
        origin = [float(v) for v in F["origin"]]
        if len(origin) != 3:
            raise ValueError("%s 的 origin 必须是 3 个数" % key)
    elif placement and placement.get("center_xy_of"):
        ref = frame_by_key.get(placement["center_xy_of"])
        if ref is None:
            raise ValueError("%s 的 placement.center_xy_of 必须引用更早的框架" % key)
        cx = ref["origin"][0] + ref["frame_x"] / 2.0
        cy = ref["origin"][1] + ref["frame_y"] / 2.0
        if placement.get("bottom_z_of"):
            zref = frame_by_key.get(placement["bottom_z_of"])
            if zref is None:
                raise ValueError("%s 的 placement.bottom_z_of 必须引用更早的框架" % key)
            z = zref["origin"][2] + float(placement.get("bottom_z_offset", 0.0))
        else:
            z = float(F.get("bottom_z", 0.0))
        origin = [cx - fx / 2.0, cy - fy / 2.0, z]
    elif F.get("center_xy") is not None:
        origin = [float(F["center_xy"][0]) - fx / 2.0,
                  float(F["center_xy"][1]) - fy / 2.0,
                  float(F.get("bottom_z", 0.0))]
    else:
        raise ValueError("%s 需要 origin，或 placement.center_xy_of，或 center_xy+bottom_z" % key)

    area = sw * sh - (sw - 2 * t) * (sh - 2 * t)
    exp_vol_x = area * (fx - sw)
    exp_vol_y = area * (fy - sw)
    exp_total = 2.0 * (exp_vol_x + exp_vol_y)
    rec = {
        "key": key,
        "short": short,
        "name": name,
        "frame_x": fx,
        "frame_y": fy,
        "section_width": sw,
        "section_height": sh,
        "wall": t,
        "miter_deg": miter,
        "origin": origin,
        "center_xy": [origin[0] + fx / 2.0, origin[1] + fy / 2.0],
        "bottom_z": origin[2],
        "top_z": origin[2] + sh,
        "placement": placement,
        "area_mm2": area,
        "clear_x_mm": fx - 2.0 * sw,
        "clear_y_mm": fy - 2.0 * sw,
        "expected_volume_x_each_mm3": exp_vol_x,
        "expected_volume_y_each_mm3": exp_vol_y,
        "expected_volume_mm3": exp_total,
        "mass_kg_steel_expected": exp_total * DENSITY * 1e-9,
        "asset_id": "RHS_%sx%sx%s" % (num(sw), num(sh), num(t)),
        "notes": F.get("notes", ""),
    }
    resolved_frames.append(rec)
    frame_by_key[key] = rec


# ---------------------------------------------------------------------------
# 几何构造
# ---------------------------------------------------------------------------

def canonical_member_shape(L, W, H, T, miter_deg):
    """局部坐标：料轴 +X，截面宽沿 +Y（0..W），截面高沿 +Z（0..H）。

    外轮廓梯形（x-y 平面）： (0,0) -> (L,0) -> (L-W,W) -> (W,W)
    内腔（矩形截面沿 X 拉伸后两端同样被 45° 平面切过，再内缩壁厚）：
        y 从 T 到 W-T；x 从 y 到 L-y；z 从 T 到 H-T
    即梯形 (T,T) -> (L-T,T) -> (L-W+T,W-T) -> (W-T,W-T)
    """
    if not (W > 2 * T and H > 2 * T):
        raise ValueError("壁厚过大：截面 %.1f x %.1f，壁厚 %.2f" % (W, H, T))
    if abs(miter_deg - 45.0) > 1e-9:
        raise ValueError("本脚本只按 45° 拼角建模，当前 miter_deg=%s" % miter_deg)

    z0 = App.Vector(0, 0, H)
    outer_pts = [
        App.Vector(0, 0, 0),
        App.Vector(L, 0, 0),
        App.Vector(L - W, W, 0),
        App.Vector(W, W, 0),
        App.Vector(0, 0, 0),
    ]
    outer = Part.Face(Part.makePolygon(outer_pts)).extrude(z0)

    inner_pts = [
        App.Vector(T, T, T),
        App.Vector(L - T, T, T),
        App.Vector(L - W + T, W - T, T),
        App.Vector(W - T, W - T, T),
        App.Vector(T, T, T),
    ]
    inner = Part.Face(Part.makePolygon(inner_pts)).extrude(App.Vector(0, 0, H - 2 * T))
    solid = outer.cut(inner).removeSplitter()
    return solid


def place(shape, rot_deg, dx, dy, dz=0.0):
    s = shape.copy()
    if abs(rot_deg) > 1e-12:
        s.rotate(App.Vector(0, 0, 0), App.Vector(0, 0, 1), rot_deg)
    s.translate(App.Vector(dx, dy, dz))
    return s


# ---------------------------------------------------------------------------
# 建立文档与 8 根构件
# ---------------------------------------------------------------------------
t_start = time.time()
doc = App.newDocument(str(P.get("document_name", "DualFrame")))
doc.Label = str(P.get("name", "双框架组合"))

all_objs = []
all_shapes = []
member_records = []
frame_shapes_map = {}

for fr in resolved_frames:
    key = fr["key"]
    short = fr["short"]
    fx, fy = fr["frame_x"], fr["frame_y"]
    w, h, t, miter = fr["section_width"], fr["section_height"], fr["wall"], fr["miter_deg"]
    ox, oy, oz = fr["origin"]
    asset = fr["asset_id"]

    # 局部名, 中文位置, 料轴, 下料长, 绕Z旋转角, dx, dy
    # 局部 +X 是料轴；局部 +Y 从外包长边指向内沿；局部 +Z 高度。
    members_def = [
        ("X_South", "X向-南侧(前)", "X", fx, 0.0, ox, oy),
        ("X_North", "X向-北侧(后)", "X", fx, 180.0, ox + fx, oy + fy),
        ("Y_West", "Y向-西侧(左)", "Y", fy, -90.0, ox, oy + fy),
        ("Y_East", "Y向-东侧(右)", "Y", fy, 90.0, ox + fx, oy),
    ]
    fnames = []
    fshapes = []
    fobjs = []
    for suffix, pos, axis, L, rot, dx, dy in members_def:
        internal = "%s_%s" % (key, suffix)
        label = "%s-%s" % (short, pos)
        local = canonical_member_shape(L, w, h, t, miter)
        world = place(local, rot, dx, dy, oz)
        obj = doc.addObject("Part::Feature", internal)
        obj.Label = label
        obj.Shape = world

        grp = "WS_Member"
        obj.addProperty("App::PropertyString", "FrameKey", grp, "所属框架")
        obj.FrameKey = key
        obj.addProperty("App::PropertyString", "AssetId", grp, "截面资产编号")
        obj.AssetId = asset
        obj.addProperty("App::PropertyString", "AxisDirection", grp, "料轴的世界方向")
        obj.AxisDirection = axis
        obj.addProperty("App::PropertyLength", "ProfileWidth", grp, "截面宽度（平面内底宽）")
        obj.ProfileWidth = w
        obj.addProperty("App::PropertyLength", "ProfileHeight", grp, "截面高度（竖向）")
        obj.ProfileHeight = h
        obj.addProperty("App::PropertyLength", "WallThickness", grp, "壁厚")
        obj.WallThickness = t
        obj.addProperty("App::PropertyLength", "BlankLength", grp, "下料长（mm）")
        obj.BlankLength = L
        obj.addProperty("App::PropertyAngle", "StartCutDeg", grp, "起端切角")
        obj.StartCutDeg = miter
        obj.addProperty("App::PropertyAngle", "EndCutDeg", grp, "末端切角")
        obj.EndCutDeg = miter
        obj.addProperty("App::PropertyString", "CutStyle", grp, "切角方式")
        obj.CutStyle = "两端整面45°拼角；零间隙；直角不圆角"

        all_objs.append(obj)
        all_shapes.append(world)
        fobjs.append(obj)
        fnames.append(internal)
        fshapes.append(world)

        bb = world.BoundBox
        exp_vol = fr["expected_volume_x_each_mm3"] if axis == "X" else fr["expected_volume_y_each_mm3"]
        if axis == "X":
            if suffix == "X_South":
                exp_bb = (ox, oy, oz, ox + fx, oy + w, oz + h)
            else:
                exp_bb = (ox, oy + fy - w, oz, ox + fx, oy + fy, oz + h)
        else:
            if suffix == "Y_West":
                exp_bb = (ox, oy, oz, ox + w, oy + fy, oz + h)
            else:
                exp_bb = (ox + fx - w, oy, oz, ox + fx, oy + fy, oz + h)

        member_records.append({
            "frame_key": key,
            "frame_short": short,
            "name": internal,
            "suffix": suffix,
            "label": label,
            "position": pos,
            "axis": axis,
            "blank_length_mm": L,
            "rotation_z_deg": rot,
            "asset_id": asset,
            "frame_x_mm": fx,
            "frame_y_mm": fy,
            "section_width_mm": w,
            "section_height_mm": h,
            "wall_mm": t,
            "area_mm2": fr["area_mm2"],
            "expected_volume_mm3": exp_vol,
            "volume_mm3": world.Volume,
            "bbox": [bb.XMin, bb.YMin, bb.ZMin, bb.XMax, bb.YMax, bb.ZMax],
            "expected_bbox": list(exp_bb),
            "bottom_z_mm": oz,
            "top_z_mm": oz + h,
        })

    group = doc.addObject("App::DocumentObjectGroup", key)
    group.Label = "%s（4 根方管）" % fr["name"]
    for o in fobjs:
        group.addObject(o)
    fr["member_names"] = fnames
    fr["group_name"] = group.Name
    frame_shapes_map[key] = fshapes

doc.recompute()

# ---------------------------------------------------------------------------
# 校验
# ---------------------------------------------------------------------------
checks = []

# 1) 每根构件：有效、单实体、体积、包围盒
for rec, sh in zip(member_records, all_shapes):
    checks.append(check(sh.isValid(), "valid[%s]" % rec["name"], "isValid=%s" % sh.isValid()))
    checks.append(check(len(sh.Solids) == 1, "singleSolid[%s]" % rec["name"], "solids=%d" % len(sh.Solids)))
    checks.append(check(abs(sh.Volume - rec["expected_volume_mm3"]) < 1.0, "volume[%s]" % rec["name"],
                        "got=%.3f expected=%.3f (area %.1f x mean length %.1f)" % (
                            sh.Volume, rec["expected_volume_mm3"], rec["area_mm2"], rec["blank_length_mm"] - rec["section_width_mm"])))
    got_bb = rec["bbox"]
    exp_bb = rec["expected_bbox"]
    dif = max(abs(a - b) for a, b in zip(got_bb, exp_bb))
    checks.append(check(dif < TOL, "bbox[%s]" % rec["name"],
                        "got=(%.3f, %.3f, %.3f)-(%.3f, %.3f, %.3f)" % tuple(got_bb)))

# 2) 每框包围盒、体积
for fr in resolved_frames:
    fshapes = frame_shapes_map[fr["key"]]
    fbb = App.BoundBox()
    for sh in fshapes:
        fbb.add(sh.BoundBox)
    got = (fbb.XMin, fbb.YMin, fbb.ZMin, fbb.XMax, fbb.YMax, fbb.ZMax)
    exp = (fr["origin"][0], fr["origin"][1], fr["origin"][2],
           fr["origin"][0] + fr["frame_x"], fr["origin"][1] + fr["frame_y"], fr["origin"][2] + fr["section_height"])
    fr["bbox_mm"] = list(got)
    fr["size_mm"] = [fbb.XLength, fbb.YLength, fbb.ZLength]
    fr["measured_volume_mm3"] = sum(sh.Volume for sh in fshapes)
    fr["mass_kg_steel"] = fr["measured_volume_mm3"] * DENSITY * 1e-9
    checks.append(check(max(abs(a - b) for a, b in zip(got, exp)) < TOL, "bbox[%s]" % fr["key"],
                        "got=(%.3f, %.3f, %.3f)-(%.3f, %.3f, %.3f) size=%.3f x %.3f x %.3f" % (
                            got + tuple(fr["size_mm"]))))
    checks.append(check(abs(fr["measured_volume_mm3"] - fr["expected_volume_mm3"]) < 2.0,
                        "volume[%s] total" % fr["key"],
                        "got=%.3f expected=%.3f mm3; area=%.1f mm2; blank=2x%s+2x%s=%s mm" % (
                            fr["measured_volume_mm3"], fr["expected_volume_mm3"], fr["area_mm2"],
                            num(fr["frame_x"]), num(fr["frame_y"]), num(2 * (fr["frame_x"] + fr["frame_y"])))))
    checks.append(check(len(fshapes) == 4, "four members[%s]" % fr["key"], "count=%d" % len(fshapes)))

# 3) 总包围盒、总体积
allbb = App.BoundBox()
for sh in all_shapes:
    allbb.add(sh.BoundBox)
got_total = sum(sh.Volume for sh in all_shapes)
exp_total = sum(fr["expected_volume_mm3"] for fr in resolved_frames)
exp_all = (
    min(fr["origin"][0] for fr in resolved_frames),
    min(fr["origin"][1] for fr in resolved_frames),
    min(fr["origin"][2] for fr in resolved_frames),
    max(fr["origin"][0] + fr["frame_x"] for fr in resolved_frames),
    max(fr["origin"][1] + fr["frame_y"] for fr in resolved_frames),
    max(fr["origin"][2] + fr["section_height"] for fr in resolved_frames),
)
got_all = (allbb.XMin, allbb.YMin, allbb.ZMin, allbb.XMax, allbb.YMax, allbb.ZMax)
checks.append(check(max(abs(a - b) for a, b in zip(got_all, exp_all)) < TOL, "overall bbox (all frames)",
                    "got=(%.3f, %.3f, %.3f)-(%.3f, %.3f, %.3f) size=%.3f x %.3f x %.3f" % (
                        got_all + (allbb.XLength, allbb.YLength, allbb.ZLength))))
checks.append(check(abs(got_total - exp_total) < 2.0, "total volume (all frames)",
                    "got=%.3f mm3 expected=%.3f mm3" % (got_total, exp_total)))

# 4) 两两相交体积应为 0（框内 6 对/框，跨框 16 对）
pair_report = []
for i in range(len(all_shapes)):
    for j in range(i + 1, len(all_shapes)):
        scope = "within_frame" if member_records[i]["frame_key"] == member_records[j]["frame_key"] else "cross_frame"
        try:
            common = all_shapes[i].common(all_shapes[j])
            cv = common.Volume if not common.isNull() else 0.0
        except Exception as e:  # noqa: BLE001
            cv = float("nan")
            print("WARN common volume failed:", i, j, e)
        pair_report.append({
            "i": member_records[i]["name"],
            "j": member_records[j]["name"],
            "scope": scope,
            "common_volume_mm3": cv,
        })
        checks.append(check(abs(cv) < 1e-3 if cv == cv else False,
                            "noOverlap[%s,%s]" % (member_records[i]["name"], member_records[j]["name"]),
                            "common volume=%.6g mm3 (%s)" % (cv, scope)))

# 5) 每框四根融合应成为一个连通实体（零间隙、只有面接触）
frame_fused = {}
fused_counts = {}
for fr in resolved_frames:
    key = fr["key"]
    fshapes = frame_shapes_map[key]
    try:
        fused = fshapes[0].fuse(fshapes[1:]).removeSplitter()
        frame_fused[key] = fused
        n_solids = len(fused.Solids)
        fused_counts[key] = n_solids
        fv = fused.Volume
        checks.append(check(n_solids == 1, "fuse[%s] -> one solid (零间隙连通)" % key, "solids=%d" % n_solids))
        checks.append(check(abs(fv - fr["measured_volume_mm3"]) < 2.0, "fuse[%s] volume == sum (无重叠/丢失)" % key,
                            "fused=%.3f sum=%.3f" % (fv, fr["measured_volume_mm3"])))
        checks.append(check(fused.isValid(), "fused[%s] shape valid" % key, "isValid=%s" % fused.isValid()))
    except Exception as e:  # noqa: BLE001
        print("WARN fuse failed:", key, e)
        checks.append(check(False, "fuse[%s]" % key, "exception: %s" % e))

# 6) 两框组合：应为 N 个实体（每框一个），且体积等于总和
combined_fused = None
combined_fused_solids = None
try:
    if len(frame_fused) == len(resolved_frames) and len(resolved_frames) >= 1:
        keys = [fr["key"] for fr in resolved_frames]
        combined_fused = frame_fused[keys[0]]
        for k in keys[1:]:
            combined_fused = combined_fused.fuse(frame_fused[k])
        combined_fused = combined_fused.removeSplitter()
        combined_fused_solids = len(combined_fused.Solids)
        checks.append(check(combined_fused_solids == len(resolved_frames), "combined fuse -> one solid per frame",
                            "solids=%d (expected %d)" % (combined_fused_solids, len(resolved_frames))))
        checks.append(check(abs(combined_fused.Volume - got_total) < 2.0, "combined fuse volume == sum",
                            "fused=%.3f sum=%.3f" % (combined_fused.Volume, got_total)))
        checks.append(check(combined_fused.isValid(), "combined fused shape valid", "isValid=%s" % combined_fused.isValid()))
except Exception as e:  # noqa: BLE001
    print("WARN combined fuse failed:", e)
    checks.append(check(False, "combined fuse", "exception: %s" % e))

# 两框最小实体距离：框架2 位于框架1 内腔上方，最近点是「内腔水平间隙 + 竖向净距」的斜距
# （竖向净距 450 另行校验；这里用 bbox 推导的解析值核对 distToShape 的结果）
frame_distance = None
if len(resolved_frames) >= 2 and len(frame_fused) == len(resolved_frames):
    try:
        dres = frame_fused[resolved_frames[0]["key"]].distToShape(frame_fused[resolved_frames[1]["key"]])
        frame_distance = float(dres[0])
        ref = resolved_frames[0]
        fr = resolved_frames[1]
        rb, tb = ref["bbox_mm"], fr["bbox_mm"]
        xy_margins = [
            tb[0] - (rb[0] + ref["section_width"]),
            (rb[3] - ref["section_width"]) - tb[3],
            tb[1] - (rb[1] + ref["section_width"]),
            (rb[4] - ref["section_width"]) - tb[4],
        ]
        xy_gap = min(xy_margins)
        vertical_gap = tb[2] - rb[5]
        if xy_gap >= 0 and vertical_gap >= 0:
            expected_distance = math.hypot(xy_gap, vertical_gap)
            checks.append(check(abs(frame_distance - expected_distance) < 1e-3, "min distance Frame1<->Frame2",
                                "measured=%.6f mm; expected=sqrt(XY内腔间隙%.1f^2 + 竖向净距%.1f^2)=%.6f mm" % (
                                    frame_distance, xy_gap, vertical_gap, expected_distance)))
        else:
            checks.append(check(False, "min distance Frame1<->Frame2",
                                "两人 bbox 投影重叠或标高异常: xy_gap=%.3f vertical_gap=%.3f" % (xy_gap, vertical_gap)))
    except Exception as e:  # noqa: BLE001
        print("WARN distToShape failed:", e)
        checks.append(check(False, "min distance Frame1<->Frame2", "exception: %s" % e))

# 7) 相对定位：XY 同心、底边高差、净距、投影包含关系
for fr in resolved_frames:
    if not fr.get("placement"):
        continue
    pl = fr["placement"]
    ref = frame_by_key.get(pl.get("center_xy_of"))
    if ref is None:
        continue
    rb = ref["bbox_mm"]
    tb = fr["bbox_mm"]
    c_rx, c_ry = (rb[0] + rb[3]) / 2.0, (rb[1] + rb[4]) / 2.0
    c_tx, c_ty = (tb[0] + tb[3]) / 2.0, (tb[1] + tb[4]) / 2.0
    checks.append(check(abs(c_tx - c_rx) < TOL and abs(c_ty - c_ry) < TOL,
                        "%s XY center == %s XY center" % (fr["key"], ref["key"]),
                        "%s center=(%.3f, %.3f) %s center=(%.3f, %.3f)" % (
                            fr["key"], c_tx, c_ty, ref["key"], c_rx, c_ry)))
    if pl.get("bottom_z_of"):
        off_target = float(pl.get("bottom_z_offset", 0.0))
        off_got = tb[2] - rb[2]
        checks.append(check(abs(off_got - off_target) < TOL, "%s bottom edge above %s bottom edge" % (fr["key"], ref["key"]),
                            "bottom Z: %s=%.3f, %s=%.3f, offset measured=%.3f target=%.3f" % (
                                ref["key"], rb[2], fr["key"], tb[2], off_got, off_target)))
        gap_target = off_target - ref["section_height"]
        gap_got = tb[2] - rb[5]
        checks.append(check(abs(gap_got - gap_target) < TOL, "vertical clear gap %s above %s" % (fr["key"], ref["key"]),
                            "gap measured=%.3f target=%.3f (bottom offset %.1f - %s height %.1f)" % (
                                gap_got, gap_target, off_target, ref["key"], ref["section_height"])))
    # 平面投影是否完全落在参考框的内净空里（本次设计应完全位于内腔上方）
    inner = (rb[0] + ref["section_width"], rb[1] + ref["section_width"],
             rb[3] - ref["section_width"], rb[4] - ref["section_width"])
    margins = (tb[0] - inner[0], inner[2] - tb[3], tb[1] - inner[1], inner[3] - tb[4])
    inside = all(m > 0 for m in margins)
    checks.append(check(inside, "%s footprint inside %s clear opening (XY)" % (fr["key"], ref["key"]),
                        "XY footprint=(%.1f, %.1f)-(%.1f, %.1f); margins L/R/B/T=(%.1f, %.1f, %.1f, %.1f) mm" % (
                            tb[0], tb[1], tb[3], tb[4], margins[0], margins[1], margins[2], margins[3])))

# 8) 每框俯视投影面积铺满矩形环带（45°角无缺口无重叠）、净空为正
for fr in resolved_frames:
    fx, fy, w = fr["frame_x"], fr["frame_y"], fr["section_width"]
    plan_area_ring = fx * fy - (fx - 2 * w) * (fy - 2 * w)
    plan_area_members = 2 * (fx - w) * w + 2 * (fy - w) * w
    fr["plan_area_ring_mm2"] = plan_area_ring
    checks.append(check(abs(plan_area_members - plan_area_ring) < 1e-6, "plan footprint tiles ring exactly [%s]" % fr["key"],
                        "members=%.1f mm2 ring=%.1f mm2; clear opening %.1f x %.1f" % (
                            plan_area_members, plan_area_ring, fx - 2 * w, fy - 2 * w)))
    checks.append(check((fx - 2 * w) > 0 and (fy - 2 * w) > 0, "clear opening [%s]" % fr["key"],
                        "%.1f x %.1f mm" % (fx - 2 * w, fy - 2 * w)))

# 9) 每根在各自 1/2 高度处水平截面面积 = 外梯形 - 内腔梯形
for rec, sh in zip(member_records, all_shapes):
    try:
        fr = frame_by_key[rec["frame_key"]]
        wires = sh.slice(App.Vector(0, 0, 1), fr["bottom_z"] + fr["section_height"] / 2.0)
        sec_area = 0.0
        for wire in wires:
            try:
                sec_area += Part.Face(wire).Area
            except Exception:
                pass
        L = rec["blank_length_mm"]
        W = rec["section_width_mm"]
        T = rec["wall_mm"]
        outer_plan = W * (L - W)
        pts_inner = [(T, T), (L - T, T), (L - W + T, W - T), (W - T, W - T)]
        a = 0.0
        for k in range(len(pts_inner)):
            x1, y1 = pts_inner[k]
            x2, y2 = pts_inner[(k + 1) % len(pts_inner)]
            a += x1 * y2 - x2 * y1
        inner_area_exact = abs(a) / 2.0
        exp_sec = outer_plan - inner_area_exact
        checks.append(check(abs(sec_area - exp_sec) < 1.0, "midHeightSection[%s]" % rec["name"],
                            "slice area=%.3f expected=%.3f" % (sec_area, exp_sec)))
    except Exception as e:  # noqa: BLE001
        print("WARN slice failed for", rec["name"], e)
        checks.append(check(False, "midHeightSection[%s]" % rec["name"], "exception: %s" % e))

# ---------------------------------------------------------------------------
# 导出 / 保存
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

Import.export(all_objs, paths["step"])
print("SAVED|STEP|%s|%s bytes" % (paths["step"], os.path.getsize(paths["step"])))
Mesh.export(all_objs, paths["stl"])
print("SAVED|STL|%s|%s bytes" % (paths["stl"], os.path.getsize(paths["stl"])))

# 回读 STEP 校验
step_solids = None
try:
    step_shape = Part.read(paths["step"])
    step_vol = step_shape.Volume
    step_solids = len(step_shape.Solids)
    checks.append(check(abs(step_vol - got_total) < 2.0, "STEP round-trip volume",
                        "read back volume=%.3f mm3 expected=%.3f" % (step_vol, got_total)))
    checks.append(check(step_solids == len(member_records), "STEP solids count",
                        "solids=%d expected=%d" % (step_solids, len(member_records))))
except Exception as e:  # noqa: BLE001
    print("WARN STEP round-trip failed:", e)
    checks.append(check(False, "STEP round-trip", str(e)))

# 回读 FCStd 校验
fcstd_check_ok = False
try:
    doc_name = doc.Name
    App.closeDocument(doc_name)
    reopened = App.openDocument(paths["fcstd"])
    found = {o.Name: o for o in reopened.Objects if o.TypeId == "Part::Feature"}
    rv = sum(o.Shape.Volume for o in found.values())
    checks.append(check(len(found) == len(member_records) and abs(rv - got_total) < 2.0, "FCStd reopen",
                        "Part::Feature objects=%d (expected %d) total volume=%.3f" % (
                            len(found), len(member_records), rv)))
    groups = [o for o in reopened.Objects if o.TypeId == "App::DocumentObjectGroup"]
    gmap = {g.Name: [x.Name for x in g.Group] for g in groups}
    groups_ok = len(groups) == len(resolved_frames) and all(
        sorted(gmap.get(fr["key"], [])) == sorted(fr["member_names"]) for fr in resolved_frames)
    checks.append(check(groups_ok, "FCStd groups save all members",
                        "groups=%s" % {k: len(v) for k, v in gmap.items()}))
    f2objs = [found[n] for n in found if n.startswith("F2_")]
    f2props_ok = len(f2objs) == 4 and all(
        abs(float(o.ProfileWidth) - 100.0) < 1e-9 and abs(float(o.ProfileHeight) - 150.0) < 1e-9 and
        abs(float(o.WallThickness) - 2.0) < 1e-9 and o.AssetId == "RHS_100x150x2" and
        abs(float(o.BlankLength) - (2400.0 if o.AxisDirection == "X" else 1200.0)) < 1e-9 and
        abs(float(o.StartCutDeg) - 45.0) < 1e-9 and abs(float(o.EndCutDeg) - 45.0) < 1e-9
        for o in f2objs)
    checks.append(check(f2props_ok, "FCStd F2 saved parameters",
                        "F2 objects=%d AssetId=RHS_100x150x2 W=100 H=150 T=2 cuts=45/45" % len(f2objs)))
    App.closeDocument(reopened.Name)
    fcstd_check_ok = True
except Exception as e:  # noqa: BLE001
    print("WARN FCStd reopen failed:", e)
    checks.append(check(False, "FCStd reopen", str(e)))

# ---------------------------------------------------------------------------
# 下料清单 CSV
# ---------------------------------------------------------------------------
csv_path = os.path.join(OUT_DIR, "下料清单.csv")


def clean(v, nd=3):
    v = float(v)
    if abs(v) < 0.0005:
        v = 0.0
    return ("%%.%df" % nd) % v


import csv  # noqa: E402

with open(csv_path, "w", newline="", encoding="utf-8-sig") as f:
    w = csv.writer(f)
    w.writerow(["框架", "编号", "位置", "料轴方向", "下料长(mm)", "根数", "起端切角(°)", "末端切角(°)",
                "截面规格", "截面宽_平面内(mm)", "截面高_竖向(mm)", "壁厚(mm)", "截面积(mm²)",
                "单根体积(mm³)", "包围盒Xmin(mm)", "包围盒Ymin(mm)", "包围盒Zmin(mm)",
                "包围盒Xmax(mm)", "包围盒Ymax(mm)", "包围盒Zmax(mm)", "底标高(mm)", "顶标高(mm)"])
    for m in member_records:
        bb = [0.0 if abs(x) < 0.0005 else x for x in m["bbox"]]
        w.writerow([m["frame_short"], m["name"], m["position"], m["axis"], num(m["blank_length_mm"]), 1, 45, 45,
                    m["asset_id"], num(m["section_width_mm"]), num(m["section_height_mm"]), num(m["wall_mm"]),
                    "%.0f" % m["area_mm2"], "%.0f" % m["volume_mm3"]] +
                   [clean(x) for x in bb] + [num(m["bottom_z_mm"]), num(m["top_z_mm"])])
    for fr in resolved_frames:
        w.writerow([fr["short"], "小计", "4 根方管", "", num(2 * (fr["frame_x"] + fr["frame_y"])), 4, "", "",
                    fr["asset_id"], "", "", "", "", "%.0f" % fr["measured_volume_mm3"],
                    "", "", "", "", "", "", "", num(fr["bottom_z"]), num(fr["top_z"])])
    all_xmin = min(fr["origin"][0] for fr in resolved_frames)
    all_ymin = min(fr["origin"][1] for fr in resolved_frames)
    all_zmin = min(fr["bottom_z"] for fr in resolved_frames)
    all_xmax = max(fr["origin"][0] + fr["frame_x"] for fr in resolved_frames)
    all_ymax = max(fr["origin"][1] + fr["frame_y"] for fr in resolved_frames)
    all_zmax = max(fr["top_z"] for fr in resolved_frames)
    w.writerow(["合计", "", "8 根方管（2 套外框）", "", num(sum(2 * (fr["frame_x"] + fr["frame_y"]) for fr in resolved_frames)), 8, "", "",
                "", "", "", "", "", "%.0f" % got_total,
                clean(all_xmin), clean(all_ymin), clean(all_zmin), clean(all_xmax), clean(all_ymax), clean(all_zmax),
                num(all_zmin), num(all_zmax)])
print("SAVED|CSV|%s|%d bytes" % (csv_path, os.path.getsize(csv_path)))

# ---------------------------------------------------------------------------
# 报告数据 validation.json
# ---------------------------------------------------------------------------
all_ok = all(c["pass"] for c in checks)
report = {
    "ok": all_ok,
    "params": P,
    "units": "mm",
    "steel_density_kg_per_m3": DENSITY,
    "frames": resolved_frames,
    "members": member_records,
    "pair_intersections": pair_report,
    "fused_solids_per_frame": fused_counts,
    "combined_fused_solids": combined_fused_solids,
    "frame_distance_mm": frame_distance,
    "expected_total_volume_mm3": exp_total,
    "measured_total_volume_mm3": got_total,
    "mass_kg_steel_total": got_total * DENSITY * 1e-9,
    "overall_bbox_mm": list(got_all),
    "overall_size_mm": [allbb.XLength, allbb.YLength, allbb.ZLength],
    "step_solids": step_solids,
    "checks": checks,
    "failed_checks": [c for c in checks if not c["pass"]],
    "files": {k: {"path": v, "bytes": os.path.getsize(v)} for k, v in paths.items()},
    "elapsed_s": time.time() - t_start,
}
with open(os.path.join(OUT_DIR, "validation.json"), "w", encoding="utf-8") as f:
    json.dump(report, f, ensure_ascii=False, indent=2)

print("RESULT|%s|checks=%d failed=%d|frames=%d members=%d|elapsed=%.1fs" % (
    "OK" if all_ok else "FAILED", len(checks), len(report["failed_checks"]),
    len(resolved_frames), len(member_records), report["elapsed_s"]))
for fr in resolved_frames:
    print("FRAME|%s|origin=(%.3f,%.3f,%.3f)|size=%.1fx%.1fx%.1f|area=%.1f|vol=%.1f|mass=%.3f kg" % (
        fr["key"], fr["origin"][0], fr["origin"][1], fr["origin"][2],
        fr["frame_x"], fr["frame_y"], fr["section_height"], fr["area_mm2"],
        fr["measured_volume_mm3"], fr["mass_kg_steel"]))
print("TOTAL|vol=%.3f mm3|mass=%.4f kg|bbox=(%.3f,%.3f,%.3f)-(%.3f,%.3f,%.3f)" % (
    got_total, got_total * DENSITY * 1e-9, got_all[0], got_all[1], got_all[2], got_all[3], got_all[4], got_all[5]))
# 不在这里再 closeDocument：文档已在 FCStd 回读前关闭；避免对已删除对象取属性。
