# -*- coding: utf-8 -*-
r"""
第四步：四根实心立柱 200×200（框架1 下方，柱顶面 Z=0 与框架1 底边同面）

- 只建 4 根实心柱；图上白色边框/隔断不建（仅预览里虚线示意）
- 定位矩形 6400×5200 与框架1 8000×6800 同心（四周内缩 800）
- 柱外表面贴定位矩形角部外表面，柱心距矩形两边各 100
- 柱顶 Z=0，向下延伸 depth_down_mm（暂定 150，可改 params 重跑）

输出：FCStd / STEP / STL / 立柱清单.csv / validation.json
运行：freecadcmd build_columns.py
"""
import json
import os
import sys
import time

import FreeCAD as App
import Part

try:
    sys.stdout.reconfigure(line_buffering=True)
except Exception:
    pass

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)   # 工程根 = 本目录上一级；工程整体搬路径后无需改代码
CHECKS = []
T0 = time.time()


def check(cond, label, detail=""):
    CHECKS.append({"label": label, "pass": bool(cond), "detail": detail})
    print("CHECK|%s|%s|%s" % ("PASS" if cond else "FAIL", label, detail), flush=True)
    return bool(cond)


def bbox_tuple(shape):
    bb = shape.BoundBox
    return (bb.XMin, bb.YMin, bb.ZMin, bb.XMax, bb.YMax, bb.ZMax)


def close_tuple(a, b, tol=1e-6):
    return all(abs(x - y) <= tol for x, y in zip(a, b))


def volume_of(obj_or_shape):
    sh = obj_or_shape.Shape if hasattr(obj_or_shape, "Shape") else obj_or_shape
    return float(sh.Volume)


def read_params():
    with open(os.path.join(HERE, "params.json"), "r", encoding="utf-8") as fh:
        return json.load(fh)


def main():
    P = read_params()
    COL = P["column"]
    W, H = COL["profile_mm"]
    DEPTH = float(COL["depth_down_mm"])
    TOPZ = float(COL["top_z_mm"])
    BOTZ = TOPZ - DEPTH
    DENS = float(P["density_kg_m3"])
    REF = P["reference_frame"]

    check(abs(COL["layout_rect_mm"]["width"] - 6400.0) < 1e-9, "定位矩形宽 6400")
    check(abs(COL["layout_rect_mm"]["height"] - 5200.0) < 1e-9, "定位矩形高 5200")
    check(abs(COL["layout_rect_mm"]["inset_from_frame1_outer_mm"] - 800.0) < 1e-9,
          "四周内缩 800", "8000-6400=1600, 6800-5200=1600")
    check(abs(REF["outer_x_mm"] - 2.0 * COL["layout_rect_mm"]["inset_from_frame1_outer_mm"]
              - COL["layout_rect_mm"]["width"]) < 1e-9, "内缩量与框架1 宽度自洽")
    check(abs(REF["outer_y_mm"] - 2.0 * COL["layout_rect_mm"]["inset_from_frame1_outer_mm"]
              - COL["layout_rect_mm"]["height"]) < 1e-9, "内缩量与框架1 高度自洽")

    doc = App.newDocument(P["document_name"])
    made = []
    recs = []
    for c in COL["corners"]:
        key = c["key"]
        cx, cy = c["center_xy"]
        x0, y0 = cx - W / 2.0, cy - H / 2.0
        sh = Part.makeBox(W, H, DEPTH, App.Vector(x0, y0, BOTZ))
        sh = sh.removeSplitter()
        obj = doc.addObject("Part::Feature", "Column_%s" % key)
        obj.Label = "%s柱（实心 200×200）" % c["name"]
        obj.Shape = sh
        obj.addProperty("App::PropertyString", "PartRole", "WS", "构件角色")
        obj.PartRole = "solid_column"
        obj.addProperty("App::PropertyString", "CornerKey", "WS", "角位")
        obj.CornerKey = key
        obj.addProperty("App::PropertyString", "AssetId", "WS", "资产编号")
        obj.AssetId = "SOLID_COLUMN_200x200"
        obj.addProperty("App::PropertyLength", "ProfileWidth", "WS", "柱截面宽")
        obj.ProfileWidth = W
        obj.addProperty("App::PropertyLength", "ProfileHeight", "WS", "柱截面高")
        obj.ProfileHeight = H
        obj.addProperty("App::PropertyLength", "ColumnHeight", "WS", "柱高")
        obj.ColumnHeight = DEPTH
        obj.addProperty("App::PropertyLength", "TopZ", "WS", "柱顶标高")
        obj.TopZ = TOPZ
        obj.addProperty("App::PropertyLength", "BottomZ", "WS", "柱底标高")
        obj.BottomZ = BOTZ
        obj.addProperty("App::PropertyString", "CenterXY", "WS", "柱心平面坐标")
        obj.CenterXY = "(%g, %g)" % (cx, cy)
        obj.addProperty("App::PropertyString", "DesignNote", "WS", "说明")
        obj.DesignNote = "实心柱；顶面与框架1底边同面（Z=0）；定位矩形 6400×5200 与框架1同心内缩800"
        made.append(obj)
        recs.append({"key": key, "name": c["name"], "center": (cx, cy),
                     "bbox": bbox_tuple(sh), "obj": obj})

    grp = doc.addObject("App::DocumentObjectGroup", "Columns_4x200")
    grp.Label = "实心立柱（4 根 · 200×200）"
    for o in made:
        grp.addObject(o)
    doc.recompute()

    # ---- 单根校验 ----
    vol_one = W * H * DEPTH
    for r in recs:
        obj = r["obj"]
        sh = obj.Shape
        check(sh.isValid(), "%s 有效形状" % r["key"], "")
        check(sh.isClosed(), "%s 闭合" % r["key"], "")
        check(len(sh.Solids) == 1, "%s 单实体" % r["key"], "solids=%d" % len(sh.Solids))
        check(abs(volume_of(sh) - vol_one) < 1e-6, "%s 体积 = 200×200×%.0f" % (r["key"], DEPTH),
              "V=%.6f (期望 %.6f)" % (volume_of(sh), vol_one))
        check(close_tuple(bbox_tuple(sh), r["bbox"]), "%s 包围盒" % r["key"],
              "bbox=%s" % (bbox_tuple(sh),))
        check(len(sh.Faces) == 6 and len(sh.Edges) == 12, "%s 面/棱数" % r["key"],
              "faces=%d edges=%d" % (len(sh.Faces), len(sh.Edges)))

    # ---- 四根之间 ----
    tot = sum(volume_of(r["obj"].Shape) for r in recs)
    check(abs(tot - 4.0 * vol_one) < 1e-6, "四根总体积", "V=%.6f" % tot)
    pair_max = 0.0
    for i in range(len(recs)):
        for j in range(i + 1, len(recs)):
            a, b = recs[i]["obj"].Shape, recs[j]["obj"].Shape
            com = a.common(b)
            v = sum(s.Volume for s in com.Solids)
            pair_max = max(pair_max, v)
    check(pair_max < 1e-6, "四根两两无重叠", "max=%.9f mm3" % pair_max)

    allsh = [r["obj"].Shape for r in recs]
    overall = bbox_tuple(Part.makeCompound(allsh))
    check(close_tuple(overall, (800.0, 800.0, BOTZ, 7200.0, 6000.0, 0.0)),
          "整体包围盒", "bbox=%s" % (overall,))

    # 对称性
    cxs = sorted(round(r["center"][0], 6) for r in recs)
    cys = sorted(round(r["center"][1], 6) for r in recs)
    check(cxs == [900.0, 900.0, 7100.0, 7100.0] and cys == [900.0, 900.0, 5900.0, 5900.0],
          "四柱中心对称", "x=%s y=%s" % (cxs, cys))
    check(abs((800.0 + 7200.0) / 2.0 - REF["center_xy_mm"][0]) < 1e-9
          and abs((800.0 + 6000.0) / 2.0 - REF["center_xy_mm"][1]) < 1e-9,
          "定位矩形与框架1 同心", "center=(4000,3400)")

    # ---- 与之前 38 件总装的关系（只读） ----
    ref_path = REF["source_fcstd"]
    if not os.path.isabs(ref_path):
        ref_path = os.path.normpath(os.path.join(HERE, ref_path))
    ref_doc = None
    ref_shapes = []
    if os.path.exists(ref_path):
        ref_doc = App.openDocument(ref_path)
        for ob in ref_doc.Objects:
            if ob.TypeId != "Part::Feature":
                continue
            if hasattr(ob, "Shape") and ob.Shape is not None and not ob.Shape.isNull():
                ref_shapes.append(ob.Shape)
        check(len(ref_shapes) == 38, "读到之前总装 38 件", "count=%d" % len(ref_shapes))
        ref_comp = Part.makeCompound(ref_shapes)
        common_max = 0.0
        dist_min = 1e30
        for r in recs:
            sh = r["obj"].Shape
            com = sh.common(ref_comp)
            cv = sum(s.Volume for s in com.Solids) if com.ShapeType != "Compound" else sum(
                s.Volume for s in com.Solids)
            common_max = max(common_max, cv)
            d = sh.distToShape(ref_comp)
            dist_min = min(dist_min, float(d[0]))
        check(common_max < 1e-6, "四柱与之前 38 件无穿透", "max common=%.9f mm3" % common_max)
        global DIST38
        DIST38 = dist_min
        check(dist_min > 100.0, "四柱与之前 38 件至少留净距",
              "min=%.3f mm（最近为上方主斜撑下端，柱整体在 Z<=0）" % dist_min)
        # 与框架1 四件单独量
        f1 = [ob for ob in ref_doc.Objects if getattr(ob, "Name", "").startswith("F1_")]
        if len(f1) == 4:
            f1c = Part.makeCompound([ob.Shape for ob in f1])
            d1 = min(r["obj"].Shape.distToShape(f1c)[0] for r in recs)
            c1 = max(sum(s.Volume for s in r["obj"].Shape.common(f1c).Solids) for r in recs)
            check(abs(c1) < 1e-6, "四柱与框架1 无穿透", "common=%.9f" % c1)
            global DISTF1
            DISTF1 = float(d1)
            check(abs(d1 - 750.0) < 1e-6, "四柱到框架1 平面净距 = 750",
                  "min=%.6f mm（柱边 800 - 框架1 内壁 50）" % d1)
        App.closeDocument(ref_doc.Name)
        ref_doc = None

    # ---- 导出 ----
    stem = P["output_stem"]
    fcstd = os.path.join(HERE, stem + ".FCStd")
    step = os.path.join(HERE, stem + ".step")
    stl = os.path.join(HERE, stem + ".stl")
    doc.saveAs(fcstd)
    check(os.path.exists(fcstd), "保存 FCStd", "%d B" % os.path.getsize(fcstd))
    Part.export(made, step)
    check(os.path.exists(step), "导出 STEP", "%d B" % os.path.getsize(step))
    import Mesh  # noqa: F401  (FreeCAD 内置)
    Mesh.export(made, stl)
    check(os.path.exists(stl), "导出 STL", "%d B" % os.path.getsize(stl))

    mass_one = vol_one * 1e-9 * DENS
    mass_tot = tot * 1e-9 * DENS
    print("COLUMN|vol_one=%.6f|vol_total=%.6f|mass_one=%.6f|mass_total=%.6f"
          % (vol_one, tot, mass_one, mass_tot))

    # ---- CSV ----
    csv_path = os.path.join(HERE, "立柱清单.csv")
    rows = [["编号", "位置", "柱心X(mm)", "柱心Y(mm)", "截面(mm×mm)", "柱高(mm)",
             "柱顶Z(mm)", "柱底Z(mm)", "包围盒 X×Y×Z(mm)", "体积(mm3)", "估重(kg)", "说明"]]
    for r in recs:
        b = r["bbox"]
        rows.append([r["key"], r["name"], "%.3f" % r["center"][0], "%.3f" % r["center"][1],
                     "200×200", "%.3f" % DEPTH, "%.3f" % TOPZ, "%.3f" % BOTZ,
                     "%.1f–%.1f × %.1f–%.1f × %.1f–%.1f" % (b[0], b[3], b[1], b[4], b[2], b[5]),
                     "%.3f" % vol_one, "%.6f" % mass_one,
                     "实心钢柱；顶面与框架1底边同面；定位矩形6400×5200同心内缩800"])
    rows.append(["合计", "4 根", "", "", "", "", "", "", "", "%.3f" % tot, "%.6f" % mass_tot,
                 "柱长 %.0f 为暂定，可改 params.column.depth_down_mm" % DEPTH])
    with open(csv_path, "w", encoding="utf-8-sig", newline="") as fh:
        import csv as _csv
        _csv.writer(fh).writerows(rows)
    check(os.path.exists(csv_path), "写 立柱清单.csv", "%d B" % os.path.getsize(csv_path))

    # ---- validation.json ----
    failed = [c["label"] for c in CHECKS if not c["pass"]]
    DIST38 = globals().get("DIST38")
    DISTF1 = globals().get("DISTF1")
    data = {
        "ok": not failed,
        "checks_total": len(CHECKS),
        "checks_failed": failed,
        "design": {
            "profile_mm": [W, H], "solid": True, "count": 4,
            "top_z_mm": TOPZ, "depth_down_mm": DEPTH, "bottom_z_mm": BOTZ,
            "layout_rect_mm": COL["layout_rect_mm"],
            "inset_from_frame1_outer_mm": COL["layout_rect_mm"]["inset_from_frame1_outer_mm"],
            "frame1_center_xy_mm": REF["center_xy_mm"],
        },
        "columns": [{"key": r["key"], "name": r["name"],
                     "center_xy_mm": list(r["center"]),
                     "bbox_mm": list(r["bbox"]),
                     "volume_mm3": volume_of(r["obj"].Shape),
                     "mass_kg": volume_of(r["obj"].Shape) * 1e-9 * DENS,
                     "faces": len(r["obj"].Shape.Faces),
                     "edges": len(r["obj"].Shape.Edges)} for r in recs],
        "distances": {"to_frame1_mm": DISTF1, "to_assembly_min_mm": DIST38,
                      "note": "柱全部在 Z<=0；与框架1 共面不相接（平面净距 750）；与上方主斜撑下端最近"},
        "totals": {"volume_mm3": tot, "mass_kg": mass_tot,
                   "overall_bbox_mm": list(overall),
                   "pairwise_max_overlap_mm3": pair_max},
        "checks": CHECKS,
        "files": {"fcstd": os.path.basename(fcstd), "step": os.path.basename(step),
                  "stl": os.path.basename(stl), "csv": os.path.basename(csv_path)},
        "elapsed_s": round(time.time() - T0, 2),
    }
    val_path = os.path.join(HERE, "validation.json")
    with open(val_path, "w", encoding="utf-8") as fh:
        json.dump(data, fh, ensure_ascii=False, indent=1)
    print("WROTE|%s|%d B" % (os.path.basename(val_path), os.path.getsize(val_path)))

    print("RESULT|%s|checks=%d failed=%d|columns=%d|volume=%.3f|mass=%.3f kg|elapsed=%.1fs"
          % ("OK" if not failed else "FAIL", len(CHECKS), len(failed), len(recs), tot, mass_tot,
             time.time() - T0))
    if failed:
        print("FAILED|" + ";".join(failed))
        sys.exit(1)


main()
