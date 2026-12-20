# -*- coding: utf-8 -*-
"""
build_frame.py — 6800 x 8000 方管外框（50 x 150 x 2，四角 45° 拼角）

用法（用 FreeCAD 自带的命令行解释器，无需打开 GUI）:
    freecadcmd.exe build_frame.py
    freecadcmd.exe build_frame.py --out <输出目录> --params <params.json>

设计参照 F:/cad-plugin/window-studio-master 仓库的成员模型：
  * 「截面资产参数 + 构件参数」是真实数据，几何由它们重算；
  * 45° 拼角规则：下料长 = 外包尺寸，端面整面斜切 45°
    （见 src/platform.js 第 171-191 行）。

几何约定（世界坐标，单位 mm）:
  * 外框外包：X 0..6800，Y 0..8000，Z 0..150（西南外角在原点，底面 Z=0）
  * 方管立放：截面宽 50 在 XY 平面内，截面高 150 沿 Z
  * X 向 2 根：下料长 6800；Y 向 2 根：下料长 8000
  * 每根两端 45° 拼角（切面是竖直面，贯穿整个 150 高度）
  * 壁厚 2，内腔 46 x 146，直角不圆角，拼缝零间隙

建模方法（避免对中空管做 3D 布尔斜切）:
  在构件局部坐标里，用平面上的梯形轮廓沿 Z 拉伸：
    外轮廓：下边长 L、上边长 L-2W、宽 W 的等腰梯形，拉伸高度 H；
    内腔  ：把外梯形按「矩形截面沿料长拉伸再切 45° 端面」的口径算出
            （y=t..W-t，x 从 y 到 L-y），拉伸高度 H-2t，从 z=t 起；
  外轮廓实体减去内腔实体 -> 一根两端 45° 拼角的中空构件。
  这样得到的端面是真实的方管被 45° 平面切过的环形面（壁厚在斜面上
  的表观宽度 = t / sin45° = 2.828 mm），不会把壁厚搞错。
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

FX = float(P["frame_x"])
FY = float(P["frame_y"])
W = float(P["section_width"])
H = float(P["section_height"])
T = float(P["wall"])
MITER = float(P.get("miter_deg", 45.0))
OX, OY, OZ = [float(v) for v in P.get("origin", [0, 0, 0])]


def ok(cond, label, detail=""):
    tag = "PASS" if cond else "FAIL"
    print("CHECK|%s|%s|%s" % (tag, label, detail))
    return {"label": label, "pass": bool(cond), "detail": str(detail)}


# ---------------------------------------------------------------------------
# 几何构造
# ---------------------------------------------------------------------------

def canonical_member_shape(L, W, H, T):
    """局部坐标：料轴 +X，截面宽沿 +Y（0..W），截面高沿 +Z（0..H）。

    外轮廓梯形（x-y 平面）： (0,0) -> (L,0) -> (L-W,W) -> (W,W)
    内腔（矩形截面沿 X 拉伸后两端同样被 45° 平面切过，再内缩壁厚）：
        y 从 T 到 W-T；x 从 y 到 L-y；z 从 T 到 H-T
    即梯形 (T,T) -> (L-T,T) -> (L-W+T,W-T) -> (W-T,W-T)
    """
    if not (W > 2 * T and H > 2 * T):
        raise ValueError("壁厚过大：截面 %.1f x %.1f，壁厚 %.2f" % (W, H, T))
    if abs(MITER - 45.0) > 1e-9:
        raise ValueError("本脚本只按 45° 拼角建模，当前 miter_deg=%s" % MITER)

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


# 四根构件： (内部名, 中文标签, 轴向, 下料长, 绕Z旋转角, 平移dx, 平移dy)
# 局部 +X 是料轴；局部 +Y 从外包长边指向内沿；局部 +Z 高度。
# 旋转角/平移经过手算验证（见文件末尾自检中的包围盒检查）。
MEMBERS = [
    ("Member_X_South", "X向-南侧(前)", "X", FX, 0.0, OX, OY),
    ("Member_X_North", "X向-北侧(后)", "X", FX, 180.0, OX + FX, OY + FY),
    ("Member_Y_West", "Y向-西侧(左)", "Y", FY, -90.0, OX, OY + FY),
    ("Member_Y_East", "Y向-东侧(右)", "Y", FY, 90.0, OX + FX, OY),
]

t_start = time.time()
doc = App.newDocument("Frame_6800x8000")
doc.Label = str(P.get("name", "方管外框 6800x8000"))

assets = "RHS_50x150x2"
objs = []
shapes = []
member_records = []

for internal, label, axis, L, rot, dx, dy in MEMBERS:
    shape = canonical_member_shape(L, W, H, T)
    world = place(shape, rot, dx, dy, OZ)
    obj = doc.addObject("Part::Feature", internal)
    obj.Label = label
    obj.Shape = world

    # ---- 与仓库「构件参数」对应的自定义属性（便于在 FreeCAD 里查看）----
    grp = "WS_Member"
    obj.addProperty("App::PropertyString", "AssetId", grp, "截面资产编号")
    obj.AssetId = assets
    obj.addProperty("App::PropertyString", "AxisDirection", grp, "料轴的世界方向")
    obj.AxisDirection = axis
    obj.addProperty("App::PropertyLength", "ProfileWidth", grp, "截面宽度（平面内）")
    obj.ProfileWidth = W
    obj.addProperty("App::PropertyLength", "ProfileHeight", grp, "截面高度（竖向）")
    obj.ProfileHeight = H
    obj.addProperty("App::PropertyLength", "WallThickness", grp, "壁厚")
    obj.WallThickness = T
    obj.addProperty("App::PropertyLength", "BlankLength", grp, "下料长（mm）")
    obj.BlankLength = L
    obj.addProperty("App::PropertyAngle", "StartCutDeg", grp, "起端切角")
    obj.StartCutDeg = MITER
    obj.addProperty("App::PropertyAngle", "EndCutDeg", grp, "末端切角")
    obj.EndCutDeg = MITER
    obj.addProperty("App::PropertyString", "CutStyle", grp, "切角方式")
    obj.CutStyle = "两端整面45°拼角；零间隙；直角不圆角"

    objs.append(obj)
    shapes.append(world)
    bb = world.BoundBox
    member_records.append({
        "name": internal,
        "label": label,
        "axis": axis,
        "blank_length_mm": L,
        "rotation_z_deg": rot,
        "volume_mm3": world.Volume,
        "bbox": [bb.XMin, bb.YMin, bb.ZMin, bb.XMax, bb.YMax, bb.ZMax],
    })

group = doc.addObject("App::DocumentObjectGroup", "Frame")
group.Label = "外框（4 根方管）"
for o in objs:
    group.addObject(o)

doc.recompute()

# ---------------------------------------------------------------------------
# 校验
# ---------------------------------------------------------------------------
area = W * H - (W - 2 * T) * (H - 2 * T)
exp_vol_x = area * (FX - W)
exp_vol_y = area * (FY - W)
exp_total = 2 * exp_vol_x + 2 * exp_vol_y
checks = []

for rec, sh in zip(member_records, shapes):
    exp = exp_vol_x if rec["axis"] == "X" else exp_vol_y
    checks.append(ok(sh.isValid(), "valid[%s]" % rec["name"], "isValid=%s" % sh.isValid()))
    checks.append(ok(len(sh.Solids) == 1, "singleSolid[%s]" % rec["name"], "solids=%d" % len(sh.Solids)))
    checks.append(ok(abs(sh.Volume - exp) < 1.0, "volume[%s]" % rec["name"],
                     "got=%.3f expected=%.3f (area %.1f x mean length %.1f)" % (sh.Volume, exp, area, rec["blank_length_mm"] - W)))

# 包围盒（整体）
allbb = App.BoundBox()
for sh in shapes:
    allbb.add(sh.BoundBox)

# 每根构件的世界包围盒（用于确认方向/朝向）
EXPECT_BBOX = {
    "Member_X_South": (OX, OY, OZ, OX + FX, OY + W, OZ + H),
    "Member_X_North": (OX, OY + FY - W, OZ, OX + FX, OY + FY, OZ + H),
    "Member_Y_West": (OX, OY, OZ, OX + W, OY + FY, OZ + H),
    "Member_Y_East": (OX + FX - W, OY, OZ, OX + FX, OY + FY, OZ + H),
}
for rec, sh in zip(member_records, shapes):
    eb = EXPECT_BBOX[rec["name"]]
    gb = sh.BoundBox
    got = (gb.XMin, gb.YMin, gb.ZMin, gb.XMax, gb.YMax, gb.ZMax)
    dif = max(abs(a - b) for a, b in zip(got, eb))
    checks.append(ok(dif < 1e-6, "bbox[%s]" % rec["name"],
                     "got=(%.3f, %.3f, %.3f)-(%.3f, %.3f, %.3f)" % got))

overall_w = allbb.XLength
overall_d = allbb.YLength
overall_h = allbb.ZLength
checks.append(ok(abs(overall_w - FX) < 1e-6 and abs(overall_d - FY) < 1e-6 and abs(overall_h - H) < 1e-6,
                 "overall bbox", "%.3f x %.3f x %.3f mm (expected %.1f x %.1f x %.1f)" % (overall_w, overall_d, overall_h, FX, FY, H)))
checks.append(ok(abs(allbb.XMin - OX) < 1e-6 and abs(allbb.YMin - OY) < 1e-6 and abs(allbb.ZMin - OZ) < 1e-6,
                 "bbox origin", "min=(%.3f, %.3f, %.3f)" % (allbb.XMin, allbb.YMin, allbb.ZMin)))

# 体积总和
got_total = sum(sh.Volume for sh in shapes)
checks.append(ok(abs(got_total - exp_total) < 2.0, "total volume",
                 "got=%.3f mm3 expected=%.3f mm3; area=%.1f mm2; blank=2x%.0f+2x%.0f=%.0f mm" % (
                     got_total, exp_total, area, FX, FY, 2 * FX + 2 * FY)))

# 配对相交体积应为 0
pair_report = []
for i in range(len(shapes)):
    for j in range(i + 1, len(shapes)):
        try:
            common = shapes[i].common(shapes[j])
            cv = common.Volume if not common.isNull() else 0.0
        except Exception as e:  # noqa: BLE001
            cv = float("nan")
            print("WARN common volume failed:", i, j, e)
        pair_report.append({"i": member_records[i]["name"], "j": member_records[j]["name"], "common_volume_mm3": cv})
        checks.append(ok(abs(cv) < 1e-3 if cv == cv else False, "noOverlap[%s,%s]" % (member_records[i]["name"], member_records[j]["name"]), "common volume=%.6g mm3" % cv))

# 四根融合应成为一个连通实体（零间隙、只有面接触）
fused = None
try:
    fused = shapes[0].fuse(shapes[1:]).removeSplitter()
    n_solids = len(fused.Solids)
    fv = fused.Volume
    checks.append(ok(n_solids == 1, "fuse->one solid (零间隙连通)", "solids=%d" % n_solids))
    checks.append(ok(abs(fv - got_total) < 2.0, "fuse volume == sum (无重叠/丢失)", "fused=%.3f sum=%.3f" % (fv, got_total)))
    checks.append(ok(fused.isValid(), "fused shape valid", "isValid=%s" % fused.isValid()))
except Exception as e:  # noqa: BLE001
    print("WARN fuse failed:", e)
    checks.append(ok(False, "fuse", "exception: %s" % e))

# 俯视投影面积（外轮廓梯形）铺满矩形环带，验证 45° 角无缺口无重叠
plan_area_ring = FX * FY - (FX - 2 * W) * (FY - 2 * W)
plan_area_members = 2 * (FX - W) * W + 2 * (FY - W) * W
checks.append(ok(abs(plan_area_members - plan_area_ring) < 1e-6, "plan footprint tiles ring exactly",
                 "members=%.1f mm2 ring=%.1f mm2; clear opening %.1f x %.1f" % (plan_area_members, plan_area_ring, FX - 2 * W, FY - 2 * W)))
checks.append(ok((FX - 2 * W) > 0 and (FY - 2 * W) > 0, "clear opening", "%.1f x %.1f mm" % (FX - 2 * W, FY - 2 * W)))

# 每根 45° 拼角端面的几何自检：顶端（y=W-0.01）处的轴向量测长度应收窄到 L-2W+0.02
# 用切面截面积也可：在 z=H/2 处截面积 = 外侧梯形面积 - 内腔梯形面积
#   外侧梯形面积 = (L-W)*W；内腔面积 = (L-2W)* (W-2T) + ... 直接用数值截面校验
for rec, sh in zip(member_records, shapes):
    try:
        wires = sh.slice(App.Vector(0, 0, 1), OZ + H / 2.0)
        # slice 返回 Wire 列表；拼成 faces 求面积
        sec_area = 0.0
        for w in wires:
            try:
                sec_area += Part.Face(w).Area
            except Exception:
                pass
        # 注意：不管截出几个环，面积总是外梯形 - 内腔梯形
        L = rec["blank_length_mm"]
        outer_plan = (L - W) * W
        inner_plan = (L - 2 * W) * (W - 2 * T)  # 内腔：下底 (L-2W)? 用解析式核对
        # 内腔梯形：高 W-2T，上底 L-2(W-T)-2T? 用精确顶点算面积
        inner_area_exact = 0.5 * ((L - 2 * T - 2 * T) + ((L - W + T) - (W - T))) * (W - 2 * T)
        # 上式第一项 = L - 4T? 不对，改为按顶点数值算
        pts_inner = [(T, T), (L - T, T), (L - W + T, W - T), (W - T, W - T)]
        a = 0.0
        for k in range(len(pts_inner)):
            x1, y1 = pts_inner[k]
            x2, y2 = pts_inner[(k + 1) % len(pts_inner)]
            a += x1 * y2 - x2 * y1
        inner_area_exact = abs(a) / 2.0
        exp_sec = outer_plan - inner_area_exact
        checks.append(ok(abs(sec_area - exp_sec) < 1.0, "midHeightSection[%s]" % rec["name"],
                         "slice area=%.3f expected=%.3f" % (sec_area, exp_sec)))
    except Exception as e:  # noqa: BLE001
        print("WARN slice failed for", rec["name"], e)

# ---------------------------------------------------------------------------
# 导出 / 保存
# ---------------------------------------------------------------------------
paths = {
    "fcstd": os.path.join(OUT_DIR, "方管框架_6800x8000.FCStd"),
    "step": os.path.join(OUT_DIR, "方管框架_6800x8000.step"),
    "stl": os.path.join(OUT_DIR, "方管框架_6800x8000.stl"),
}

# 删除同名旧输出（若有）
for p in paths.values():
    if os.path.exists(p):
        os.remove(p)

doc.saveAs(paths["fcstd"])
print("SAVED|FCStd|%s|%d bytes" % (paths["fcstd"], os.path.getsize(paths["fcstd"])))

import Import  # noqa: E402
import Mesh  # noqa: E402

Import.export(objs, paths["step"])
print("SAVED|STEP|%s|%s bytes" % (paths["step"], os.path.getsize(paths["step"])))

Mesh.export(objs, paths["stl"])
print("SAVED|STL|%s|%s bytes" % (paths["stl"], os.path.getsize(paths["stl"])))

# 回读 STEP 的体积校验
try:
    step_shape = Part.read(paths["step"])
    step_vol = step_shape.Volume
    checks.append(ok(abs(step_vol - got_total) < 2.0, "STEP round-trip volume",
                     "read back volume=%.3f mm3 expected=%.3f" % (step_vol, got_total)))
    checks.append(ok(len(step_shape.Solids) == 4, "STEP solids count", "solids=%d" % len(step_shape.Solids)))
except Exception as e:  # noqa: BLE001
    print("WARN STEP round-trip failed:", e)
    checks.append(ok(False, "STEP round-trip", str(e)))

# 回读 FCStd（重新打开刚保存的文件）校验
try:
    doc_name = doc.Name
    App.closeDocument(doc_name)          # 先关掉内存里的文档，确保下面是从磁盘重新读的
    reopened = App.openDocument(paths["fcstd"])
    found = {o.Name: o for o in reopened.Objects if o.TypeId == "Part::Feature"}
    rv = sum(o.Shape.Volume for o in found.values())
    checks.append(ok(len(found) == 4 and abs(rv - got_total) < 2.0, "FCStd reopen",
                     "Part::Feature objects=%d total volume=%.3f" % (len(found), rv)))
    App.closeDocument(reopened.Name)
except Exception as e:  # noqa: BLE001
    print("WARN FCStd reopen failed:", e)
    checks.append(ok(False, "FCStd reopen", str(e)))

# 报告数据
all_ok = all(c["pass"] for c in checks)
report = {
    "ok": all_ok,
    "params": P,
    "area_mm2": area,
    "expected_volume_mm3": {
        "X_member_each": exp_vol_x,
        "Y_member_each": exp_vol_y,
        "total": exp_total,
    },
    "measured_total_volume_mm3": got_total,
    "overall_bbox_mm": [allbb.XMin, allbb.YMin, allbb.ZMin, allbb.XMax, allbb.YMax, allbb.ZMax],
    "overall_size_mm": [overall_w, overall_d, overall_h],
    "members": member_records,
    "pair_intersections": pair_report,
    "fused_solids": (len(fused.Solids) if fused is not None else None),
    "checks": checks,
    "failed_checks": [c for c in checks if not c["pass"]],
    "files": {k: {"path": v, "bytes": os.path.getsize(v)} for k, v in paths.items()},
    "mass_kg_steel_7850": got_total * 7850e-9,
    "elapsed_s": time.time() - t_start,
}
with open(os.path.join(OUT_DIR, "validation.json"), "w", encoding="utf-8") as f:
    json.dump(report, f, ensure_ascii=False, indent=2)

print("RESULT|%s|checks=%d failed=%d|elapsed=%.1fs" % ("OK" if all_ok else "FAILED", len(checks), len(report["failed_checks"]), report["elapsed_s"]))
# 不在这里再 closeDocument：文档已经在 FCStd 回读前关闭；避免对已删除对象取属性。
