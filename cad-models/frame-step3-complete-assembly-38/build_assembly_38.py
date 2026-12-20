# -*- coding: utf-8 -*-
r"""完整总装 v4：框架1（4）+ 框架2（4）+ 四根主斜撑（4）+ 次斜撑 A（16）+ 次斜撑 B（10）= 38 件。

只读打开 v3 总装（12 件）与次斜撑 FCStd（26 件），按原始坐标复制成新文档；
不移动、不旋转、不切任何已有件。输出 FCStd / STEP / STL / assembly_validation.json。
"""
import os, sys, json, math, time

import FreeCAD as App
import Part
import Mesh

T0 = time.time()
HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)   # 工程根 = 本目录上一级；整个工程搬路径后无需改代码
OUT = HERE
V3 = os.path.join(ROOT, "frame-step3-complete-assembly-v3",
                  "完整总装_v3_内V口贯穿上表面.FCStd")
SEC = os.path.join(ROOT, "frame-step3-secondary", "次斜撑_16A_10B_100x150x2.FCStd")
STEM = "完整总装_38件_框架1_框架2_四主斜撑_16A_10B"
DENSITY = 7850.0

with open(os.path.join(HERE, "assembly_stdout.log"), "w", encoding="utf-8") as _log:
    _orig = sys.stdout
    sys.stdout = _log
    try:
        print("START", time.strftime("%Y-%m-%d %H:%M:%S"))
        checks = []
        def check(cond, label, detail=""):
            checks.append({"label": label, "pass": bool(cond), "detail": detail})
            if not cond:
                print("CHECK FAIL |", label, "|", detail)

        doc_src = App.openDocument(V3)
        src_objs = [(o.Name, o.Label, o.Shape.copy()) for o in doc_src.Objects if o.TypeId == "Part::Feature"]
        App.closeDocument(doc_src.Name)
        print("v3 objects:", len(src_objs))
        doc_sec = App.openDocument(SEC)
        sec_objs = [(o.Name, o.Label, o.Shape.copy()) for o in doc_sec.Objects if o.TypeId == "Part::Feature"]
        App.closeDocument(doc_sec.Name)
        print("secondary objects:", len(sec_objs))
        check(len(src_objs) == 12 and len(sec_objs) == 26, "源文档件数：v3 12 件 + 次斜撑 26 件", "v3=%d sec=%d" % (len(src_objs), len(sec_objs)))

        doc = App.newDocument("FrameAssembly38")
        groups = {}
        for gname, glabel in (("Frame1_4", "框架1（4 件 · RHS 50×150×2）"),
                              ("Frame2_4", "框架2（4 件 · RHS 100×150×2）"),
                              ("MainBraces_4", "主斜撑（4 根 · 100×150×2 · v3 内V口贯穿上表面）"),
                              ("Secondary_A_16", "次斜撑 A（16 根 · F1 → 主斜撑）"),
                              ("Secondary_B_10", "次斜撑 B（10 根 · F1 → F2）")):
            g = doc.addObject("App::DocumentObjectGroup", gname)
            g.Label = glabel
            groups[gname] = g

        items = []   # (name, label, shape, group, category)
        for nm, lb, sh in src_objs:
            if nm.startswith("F1_"):
                g = "Frame1_4"; cat = "F1"
            elif nm.startswith("F2_"):
                g = "Frame2_4"; cat = "F2"
            else:
                g = "MainBraces_4"; cat = "main"
            items.append((nm, lb, sh, g, cat))
        for nm, lb, sh in sec_objs:
            items.append((nm, lb, sh, "Secondary_A_16" if nm.startswith("A_") else "Secondary_B_10",
                          "A" if nm.startswith("A_") else "B"))

        OBJS = []
        for nm, lb, sh, g, cat in items:
            if doc.getObject(nm) is not None:
                nm = nm + "_38"
            obj = doc.addObject("Part::Feature", nm)
            obj.Label = lb
            obj.Shape = sh
            groups[g].addObject(obj)
            OBJS.append(obj)

        # 附加来源/类别属性，便于识别
        for obj, (nm, lb, sh, g, cat) in zip(OBJS, items):
            obj.addProperty("App::PropertyString", "AssemblyCategory", "WS_Assembly", "")
            obj.AssemblyCategory = cat

        doc.recompute()
        print("objects:", len(OBJS), {k: len(v.Group) for k, v in groups.items()})

        # ---------- checks ----------
        for obj in OBJS:
            sh = obj.Shape
            check(sh.isValid() and sh.isClosed() and len(sh.Solids) == 1,
                  obj.Name + " · 有效闭合单实体", "valid=%s closed=%s solids=%d faces=%d" % (sh.isValid(), sh.isClosed(), len(sh.Solids), len(sh.Faces)))

        tot = sum(o.Shape.Volume for o in OBJS)
        f1v = sum(o.Shape.Volume for o in OBJS if o.Name.startswith("F1_"))
        f2v = sum(o.Shape.Volume for o in OBJS if o.Name.startswith("F2_"))
        mv = sum(o.Shape.Volume for o in OBJS if o.Name.startswith("Brace_Main_"))
        av = sum(o.Shape.Volume for o in OBJS if o.Name.startswith("A_"))
        bv = sum(o.Shape.Volume for o in OBJS if o.Name.startswith("B_"))
        print("volumes F1=%.4f F2=%.4f main=%.4f A=%.4f B=%.4f total=%.4f mass=%.4f" % (f1v, f2v, mv, av, bv, tot, tot * DENSITY * 1e-9))
        check(abs(f1v - 23049600.0) < 0.1, "框架1 体积 23,049,600 mm³", "%.4f" % f1v)
        check(abs(f2v - 6691200.0) < 0.1, "框架2 体积 6,691,200 mm³", "%.4f" % f2v)
        check(abs(mv - 15488547.5936) < 0.1, "四根主斜撑（v3）体积 15,488,547.5936 mm³", "%.4f" % mv)
        check(abs(av - 21419839.9376) < 0.5, "A 类 16 根体积 21,419,839.9376 mm³", "%.4f" % av)
        check(abs(bv - 27672878.9490) < 0.5, "B 类 10 根体积 27,672,878.9490 mm³", "%.4f" % bv)
        check(abs(tot - 94322066.4807) < 1.5, "38 件总体积 94,322,066.481 mm³", "%.4f" % tot)

        # pairwise overlap all 38 (bbox prefilter)
        bbs = []
        for o in OBJS:
            bb = o.Shape.BoundBox
            bbs.append((bb.XMin, bb.YMin, bb.ZMin, bb.XMax, bb.YMax, bb.ZMax))
        def bbo(a, b, pad=1e-4):
            return not (a[3] < b[0] - pad or b[3] < a[0] - pad or a[4] < b[1] - pad or b[4] < a[1] - pad or a[5] < b[2] - pad or b[5] < a[2] - pad)
        bad = []; tested = 0; pairs = []
        for i in range(len(OBJS)):
            for j in range(i + 1, len(OBJS)):
                if not bbo(bbs[i], bbs[j]):
                    continue
                tested += 1
                ov = OBJS[i].Shape.common(OBJS[j].Shape).Volume
                pairs.append((OBJS[i].Name, OBJS[j].Name, round(ov, 6)))
                if ov > 1e-6:
                    bad.append((OBJS[i].Name, OBJS[j].Name, ov))
        maxov = max([p[2] for p in pairs], default=0.0)
        print("pairwise: bbox-overlap tested", tested, "bad", bad, "max", maxov)
        check(not bad, "38 件两两无体积重叠（bbox 相交的 %d 对逐一布尔验证，最大 %.4g mm³）" % (tested, maxov), str(bad))

        # overall bbox
        bb = [min(b[0] for b in bbs), min(b[1] for b in bbs), min(b[2] for b in bbs),
              max(b[3] for b in bbs), max(b[4] for b in bbs), max(b[5] for b in bbs)]
        print("overall bbox", bb)
        exp_bb = [0.0, 0.0, 0.0, 8000.0, 6800.0, 759.4885]
        check(all(abs(a - b) < 0.01 for a, b in zip(bb, exp_bb)), "整体包围盒 (0,0,0)–(8000,6800,759.4885) mm", str([round(v, 4) for v in bb]))

        # ---------- export ----------
        fcstd = os.path.join(OUT, STEM + ".FCStd")
        step = os.path.join(OUT, STEM + ".step")
        stl = os.path.join(OUT, STEM + ".stl")
        doc.saveAs(fcstd)
        Part.export(OBJS, step)
        Mesh.export(OBJS, stl)
        print("exported:", os.path.getsize(fcstd), os.path.getsize(step), os.path.getsize(stl))

        st = Part.read(step)
        st_vol = sum(s.Volume for s in st.Solids)
        check(len(st.Solids) == 38 and abs(st_vol - tot) < 1.5, "STEP 回读：38 个实体、总体积一致",
              "solids=%d vol=%.4f diff=%.4f" % (len(st.Solids), st_vol, st_vol - tot))

        dname = doc.Name
        App.closeDocument(dname)
        doc2 = App.openDocument(fcstd)
        pf = [o for o in doc2.Objects if o.TypeId == "Part::Feature"]
        rc_vol = sum(o.Shape.Volume for o in pf)
        grps = [o for o in doc2.Objects if o.TypeId == "App::DocumentObjectGroup"]
        gcounts = {g.Name: len(g.Group) for g in grps}
        print("reopen:", len(pf), rc_vol, gcounts)
        check(len(pf) == 38 and abs(rc_vol - tot) < 1.5, "FCStd 重开：38 个 Part::Feature、体积一致", "n=%d vol=%.4f" % (len(pf), rc_vol))
        exp_gc = {"Frame1_4": 4, "Frame2_4": 4, "MainBraces_4": 4, "Secondary_A_16": 16, "Secondary_B_10": 10}
        check(gcounts == exp_gc, "FCStd 分组 4/4/4/16/10 保留", str(gcounts))
        App.closeDocument(doc2.Name)

        failed = [c["label"] for c in checks if not c["pass"]]
        val = {
            "ok": len(failed) == 0,
            "checks_total": len(checks),
            "checks_failed": len(failed),
            "failed_checks": failed,
            "checks": checks,
            "objects": 38,
            "object_counts": {"F1": 4, "F2": 4, "main_braces": 4, "A": 16, "B": 10},
            "volumes_mm3": {"F1": round(f1v, 4), "F2": round(f2v, 4), "main_braces": round(mv, 4),
                            "A": round(av, 4), "B": round(bv, 4), "total": round(tot, 4)},
            "masses_kg": {"F1": round(f1v * DENSITY * 1e-9, 4), "F2": round(f2v * DENSITY * 1e-9, 4),
                          "main_braces": round(mv * DENSITY * 1e-9, 4), "A": round(av * DENSITY * 1e-9, 4),
                          "B": round(bv * DENSITY * 1e-9, 4), "total": round(tot * DENSITY * 1e-9, 4)},
            "overall_bbox_mm": [round(v, 4) for v in bb],
            "pairwise_bbox_overlap_tested": tested,
            "pairwise_max_overlap_mm3": maxov,
            "pairwise_overlaps": pairs,
            "source_documents": {"v3_assembly": V3, "secondary": SEC},
        }
        with open(os.path.join(OUT, "assembly_validation.json"), "w", encoding="utf-8") as f:
            json.dump(val, f, ensure_ascii=False, indent=1)
        print("RESULT|%s|checks=%d failed=%d|objects=38|volume=%.4f|mass=%.3f|elapsed=%.1fs" % (
            "OK" if not failed else "FAIL", len(checks), len(failed), tot, tot * DENSITY * 1e-9, time.time() - T0))
    finally:
        sys.stdout = _orig
