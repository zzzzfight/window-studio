# -*- coding: utf-8 -*-
r"""第三步 · 次斜撑 A(16) + B(10) —— 100×150×2 方管，平面切角。

规则（与 _probe_ab2 定稿一致）：
  A 类 16 根：F1 内侧面 -> 四根主斜撑近侧面（w=±50 竖直平面），远端再按主斜撑顶面平面 h=150 削平；
  B 类 10 根：F1 内侧面 -> F2 外侧面，两端均竖直平面截断，F2 端 z>750 的尖条切平。
所有件为展开前的“外包长”沿轴线刚体倾斜的直方管，100 沿水平横向，150 沿自身法向，壁厚 2。
只建几何、接触面积；不建焊缝/坡口/连接板。
输出：FCStd / STEP / STL / 次斜撑清单.csv / validation.json
"""
import os, sys, json, math, time, csv

import FreeCAD as App
import Part
import Mesh
from FreeCAD import Vector as V

T0 = time.time()
HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)   # 工程根 = 本目录上一级；整个工程搬路径后无需改代码
OUT = HERE
PARAMS = os.path.join(HERE, "params.json")
PARAMS_MAIN = os.path.join(ROOT, "frame-step3-main-braces-v3", "params.json")
ASM_V3 = os.path.join(ROOT, "frame-step3-complete-assembly-v3",
                      "完整总装_v3_内V口贯穿上表面.FCStd")
STEM = "次斜撑_16A_10B_100x150x2"
W, H, T = 100.0, 150.0, 2.0
AREA = W * H - (W - 2 * T) * (H - 2 * T)
DENSITY = 7850.0

P = json.load(open(PARAMS, encoding="utf-8"))
PM = json.load(open(PARAMS_MAIN, encoding="utf-8"))

# 独立标定的各件包围盒（来自 _probe_ab2 定稿几何，用于回归核对）
BB_EXPECT = {
    "A_SW_V1": [900.0, 50.0, 0.0, 1000.0, 929.289, 351.333],
    "A_SW_H1": [50.0, 900.0, 0.0, 929.289, 1000.0, 351.333],
    "A_SW_V2": [1900.0, 50.0, 0.0, 2000.0, 1929.289, 569.515],
    "A_SW_H2": [50.0, 1900.0, 0.0, 1929.289, 2000.0, 569.515],
    "A_SE_V1": [7000.0, 50.0, 0.0, 7100.0, 929.289, 351.333],
    "A_SE_H1": [7070.711, 900.0, 0.0, 7950.0, 1000.0, 351.333],
    "A_SE_V2": [6000.0, 50.0, 0.0, 6100.0, 1929.289, 569.515],
    "A_SE_H2": [6070.711, 1900.0, 0.0, 7950.0, 2000.0, 569.515],
    "A_NW_V1": [900.0, 5870.711, 0.0, 1000.0, 6750.0, 351.333],
    "A_NW_H1": [50.0, 5800.0, 0.0, 929.289, 5900.0, 351.333],
    "A_NW_V2": [1900.0, 4870.711, 0.0, 2000.0, 6750.0, 569.515],
    "A_NW_H2": [50.0, 4800.0, 0.0, 1929.289, 4900.0, 569.515],
    "A_NE_V1": [7000.0, 5870.711, 0.0, 7100.0, 6750.0, 351.333],
    "A_NE_H1": [7070.711, 5800.0, 0.0, 7950.0, 5900.0, 351.333],
    "A_NE_V2": [6000.0, 4870.711, 0.0, 6100.0, 6750.0, 569.515],
    "A_NE_H2": [6070.711, 4800.0, 0.0, 7950.0, 4900.0, 569.515],
    "B_N_3000": [2950.0, 4000.0, 0.0, 3050.0, 6750.0, 750.0],
    "B_N_4000": [3950.0, 4000.0, 0.0, 4050.0, 6750.0, 750.0],
    "B_N_5000": [4950.0, 4000.0, 0.0, 5050.0, 6750.0, 750.0],
    "B_S_3000": [2950.0, 50.0, 0.0, 3050.0, 2800.0, 750.0],
    "B_S_4000": [3950.0, 50.0, 0.0, 4050.0, 2800.0, 750.0],
    "B_S_5000": [4950.0, 50.0, 0.0, 5050.0, 2800.0, 750.0],
    "B_W_3000": [50.0, 2950.0, 0.0, 2800.0, 3050.0, 750.0],
    "B_W_3800": [50.0, 3750.0, 0.0, 2800.0, 3850.0, 750.0],
    "B_E_3000": [5200.0, 2950.0, 0.0, 7950.0, 3050.0, 750.0],
    "B_E_3800": [5200.0, 3750.0, 0.0, 7950.0, 3850.0, 750.0],
}

with open(os.path.join(HERE, "build_stdout.log"), "w", encoding="utf-8") as _log:
    _orig = sys.stdout
    sys.stdout = _log
    try:
        print("START", time.strftime("%Y-%m-%d %H:%M:%S"))
        doc = App.openDocument(ASM_V3)
        shapes = {o.Name: o.Shape.copy() for o in doc.Objects if o.TypeId == "Part::Feature"}
        App.closeDocument(doc.Name)
        F1L = [shapes[n] for n in sorted(shapes) if n.startswith("F1_")]
        F2L = [shapes[n] for n in sorted(shapes) if n.startswith("F2_")]
        F1S = Part.makeCompound(F1L)
        F2S = Part.makeCompound(F2L)
        MAIN_SH = {k: shapes["Brace_Main_" + k] for k in ("SW", "SE", "NW", "NE")}
        MAINS_ALL = Part.makeCompound(list(MAIN_SH.values()))
        print("refs: F1", len(F1L), "F2", len(F2L), "mains", len(MAIN_SH))

        def prism_raw(start, u, b, n, w_lo, w_hi, h_lo, h_hi, back, front):
            base = start - u * back
            total = back + front
            pts = [base + b * w_lo + n * h_lo, base + b * w_hi + n * h_lo,
                   base + b * w_hi + n * h_hi, base + b * w_lo + n * h_hi,
                   base + b * w_lo + n * h_lo]
            face = Part.Face(Part.makePolygon([V(p.x, p.y, p.z) for p in pts]))
            return face.extrude(V(u.x * total, u.y * total, u.z * total))

        def hollow(start, u, b, n, back, front):
            o = prism_raw(start, u, b, n, -W / 2, W / 2, 0.0, H, back, front)
            i = prism_raw(start, u, b, n, -W / 2 + T, W / 2 - T, T, H - T, back, front)
            return o.cut(i).removeSplitter()

        def local_prism(A0, t, b, n, s_lo, s_hi, w_lo, w_hi, h_lo, h_hi):
            cs = [(s_lo, w_lo), (s_hi, w_lo), (s_hi, w_hi), (s_lo, w_hi)]
            pts = [A0 + t * s + b * w + n * h_lo for s, w in cs]
            pts.append(pts[0])
            face = Part.Face(Part.makePolygon([V(p.x, p.y, p.z) for p in pts]))
            return face.extrude(n * (h_hi - h_lo))

        def basis(A0, B):
            d = B - A0
            plan = math.hypot(d.x, d.y)
            L = d.Length
            t = V(d.x / L, d.y / L, d.z / L)
            b = V(-d.y / plan, d.x / plan, 0.0)
            n = t.cross(b)
            n.normalize()
            return t, b, n, plan, L

        # ---- main brace reference basis (same as params of v3) ----
        MC = {}
        for c in PM["brace"]["corners"]:
            key = c["key"]
            A0m = V(*[float(x) for x in c["f1_inner_corner_mm"]])
            Bm = V(*[float(x) for x in c["f2_outer_corner_mm"]])
            t, b, n, plan, L = basis(A0m, Bm)
            MC[key] = {"A0": A0m, "B": Bm, "t": t, "b": b, "n": n, "plan": plan, "L": L}

        KEEP = Part.makeBox(7900.0, 6700.0, 2000.0, V(50.0, 50.0, 0.0))

        # ---- contact windows (thin boxes on mating planes) ----
        WIN_F1 = {
            "S": Part.makeBox(7900.0, 0.04, 150.0, V(50.0, 49.98, 0.0)),
            "N": Part.makeBox(7900.0, 0.04, 150.0, V(50.0, 6749.98, 0.0)),
            "W": Part.makeBox(0.04, 6700.0, 150.0, V(49.98, 50.0, 0.0)),
            "E": Part.makeBox(0.04, 6700.0, 150.0, V(7949.98, 50.0, 0.0)),
        }
        WIN_F2 = {
            "S": Part.makeBox(2400.0, 0.04, 150.0, V(2800.0, 2799.98, 600.0)),
            "N": Part.makeBox(2400.0, 0.04, 150.0, V(2800.0, 3999.98, 600.0)),
            "W": Part.makeBox(0.04, 1200.0, 150.0, V(2799.98, 2800.0, 600.0)),
            "E": Part.makeBox(0.04, 1200.0, 150.0, V(5199.98, 2800.0, 600.0)),
        }

        def contact_area(sh, win):
            best = 0.0
            for f in sh.Faces:
                bb = f.BoundBox
                wb = win.BoundBox
                if bb.XMax < wb.XMin or bb.XMin > wb.XMax:
                    continue
                if bb.YMax < wb.YMin or bb.YMin > wb.YMax:
                    continue
                if bb.ZMax < wb.ZMin or bb.ZMin > wb.ZMax:
                    continue
                try:
                    c = f.common(win)
                except Exception:
                    continue
                if c.isNull():
                    continue
                a = sum(x.Area for x in c.Faces)
                if a > best:
                    best = a
            return best

        def plane_end_area(sh, axis, value, tol=1e-4):
            best = 0.0
            for f in sh.Faces:
                bb = f.BoundBox
                if axis == "X" and abs(bb.XMin - value) < tol and abs(bb.XMax - value) < tol:
                    best = max(best, f.Area)
                elif axis == "Y" and abs(bb.YMin - value) < tol and abs(bb.YMax - value) < tol:
                    best = max(best, f.Area)
            return best

        def dmin(a, refs):
            try:
                return min(a.distToShape(r)[0] for r in refs)
            except Exception:
                return 1e9

        checks = []
        def check(cond, label, detail=""):
            checks.append({"label": label, "pass": bool(cond), "detail": detail})
            if not cond:
                print("CHECK FAIL |", label, "|", detail)

        def clean(v, nd=4):
            return round(float(v), nd)

        # =====================================================================
        # 1) build A braces (16)
        # =====================================================================
        A_RECS = []
        B_RECS = []
        doc = App.newDocument("SecondaryBraces_16A_10B")
        grpA = doc.addObject("App::DocumentObjectGroup", "Secondary_A")
        grpA.Label = "次斜撑 A（16 根 · F1 → 主斜撑）"
        grpB = doc.addObject("App::DocumentObjectGroup", "Secondary_B")
        grpB.Label = "次斜撑 B（10 根 · F1 → F2）"

        BACK_A, FRONT_A = 100.0, 260.0
        for ent in P["A"]["entries"]:
            name = ent["name"]
            key = ent["corner"]
            kind = ent["kind"]
            station = int(ent["station"])
            m = MC[key]
            A0m, t, b, n, planm, Lm = m["A0"], m["t"], m["b"], m["n"], m["plan"], m["L"]
            west = A0m.x < 4000.0
            south = A0m.y < 3400.0
            x_in = 50.0 if west else 7950.0
            y_in = 50.0 if south else 6750.0
            off = 900.0 if station == 1 else 1900.0
            if kind == "V":
                xc = x_in + off if west else x_in - off
                P0 = V(xc, y_in, 0.0)
            else:
                yc = y_in + off if south else y_in - off
                P0 = V(x_in, yc, 0.0)
            wsign = 1.0 if b.dot(P0 - A0m) > 0 else -1.0
            if kind == "V":
                s = (xc - A0m.x - wsign * 50.0 * b.x) / t.x
            else:
                s = (yc - A0m.y - wsign * 50.0 * b.y) / t.y
            Q = A0m + t * s + b * (wsign * 50.0)
            vec = Q - P0
            plan_a = math.hypot(vec.x, vec.y)
            LA = vec.Length
            u = V(vec.x / LA, vec.y / LA, vec.z / LA)
            bA = V(-vec.y / plan_a, vec.x / plan_a, 0.0)
            nA = u.cross(bA)
            nA.normalize()
            if nA.z < 0:
                bA = bA * -1.0
                nA = u.cross(bA)
                nA.normalize()
            raw = hollow(P0, u, bA, nA, BACK_A, LA + FRONT_A)
            if wsign > 0:
                kp = local_prism(A0m, t, b, n, -2000.0, 5000.0, 50.0, 5000.0, -600.0, 150.0)
            else:
                kp = local_prism(A0m, t, b, n, -2000.0, 5000.0, -5000.0, -50.0, -600.0, 150.0)
            r = raw.common(KEEP).common(kp).removeSplitter()
            sols = sorted(r.Solids, key=lambda z: z.Volume, reverse=True)
            sh = sols[0].copy()
            env = MAIN_SH[key]
            f1wall = ent["f1_wall"]
            cf1 = contact_area(sh, WIN_F1[f1wall])
            wwin = local_prism(A0m, t, b, n, s - 150.0, s + 150.0,
                               wsign * 50.0 - 0.02, wsign * 50.0 + 0.02, -0.5, 150.5)
            cmain = contact_area(sh, wwin)
            # full end face at F1 wall plane
            if f1wall == "S":
                endf1 = plane_end_area(sh, "Y", 50.0)
            elif f1wall == "N":
                endf1 = plane_end_area(sh, "Y", 6750.0)
            elif f1wall == "W":
                endf1 = plane_end_area(sh, "X", 50.0)
            else:
                endf1 = plane_end_area(sh, "X", 7950.0)
            ov_f1 = sh.common(F1S).Volume
            ov_f2 = sh.common(F2S).Volume
            ov_main = sh.common(MAINS_ALL).Volume
            df1 = dmin(sh, F1L)
            dmain = dmin(sh, [env])
            rec = {
                "name": name, "category": "A", "corner": key, "kind": kind, "station": station,
                "P0": [clean(v, 4) for v in (P0.x, P0.y, P0.z)],
                "Q": [clean(v, 4) for v in (Q.x, Q.y, Q.z)],
                "plan_projection_mm": clean(plan_a, 4),
                "rise_mm": clean(Q.z - P0.z, 4),
                "angle_deg": clean(math.degrees(math.atan2(Q.z - P0.z, plan_a)), 4),
                "axis_length_mm": clean(LA, 4),
                "valid": bool(sh.isValid()), "closed": bool(sh.isClosed()),
                "solids": len(sh.Solids), "faces": len(sh.Faces), "edges": len(sh.Edges),
                "volume_mm3": clean(sh.Volume, 4),
                "bbox": [clean(v, 5) for v in (sh.BoundBox.XMin, sh.BoundBox.YMin, sh.BoundBox.ZMin,
                                                sh.BoundBox.XMax, sh.BoundBox.YMax, sh.BoundBox.ZMax)],
                "contact_f1_mm2": clean(cf1, 4),
                "contact_partner": "Brace_Main_" + key,
                "contact_partner_mm2": clean(cmain, 4),
                "f1_end_face_mm2": clean(endf1, 4),
                "f1_overhang_mm2": clean(endf1 - cf1, 4),
                "overlap_f1_mm3": clean(ov_f1, 9), "overlap_f2_mm3": clean(ov_f2, 9),
                "overlap_main_mm3": clean(ov_main, 9),
                "distance_f1_mm": round(df1, 6), "distance_main_mm": round(dmain, 6),
                "shape": sh,
            }
            A_RECS.append(rec)
            print("A|%s|P0=%s Q=%s plan=%.3f rise=%.3f ang=%.3f L=%.3f|solids=%s faces=%d edges=%d vol=%.4f|bbox=%s|c_f1=%.4f c_main=%.4f end_f1=%.4f over=%.4f|ov=%.3g/%.3g/%.3g|d=%.4g/%.4g" % (
                name, rec["P0"], rec["Q"], plan_a, Q.z - P0.z, rec["angle_deg"], LA,
                rec["solids"], rec["faces"], rec["edges"], sh.Volume, rec["bbox"],
                cf1, cmain, endf1, endf1 - cf1, ov_f1, ov_f2, ov_main, df1, dmain))

        # =====================================================================
        # 2) build B braces (10)
        # =====================================================================
        BACK_B, FRONT_B = 120.0, 260.0
        for ent in P["B"]["entries"]:
            name = ent["name"]
            kind = ent["kind"]
            side = ent["side"]
            P0 = V(*[float(x) for x in ent["P0"]])
            Q = V(*[float(x) for x in ent["Q"]])
            vec = Q - P0
            plan_b = math.hypot(vec.x, vec.y)
            LB = vec.Length
            u = V(vec.x / LB, vec.y / LB, vec.z / LB)
            bB = V(-vec.y / plan_b, vec.x / plan_b, 0.0)
            nB = u.cross(bB)
            nB.normalize()
            if nB.z < 0:
                bB = bB * -1.0
                nB = u.cross(bB)
                nB.normalize()
            raw = hollow(P0, u, bB, nB, BACK_B, LB + FRONT_B)
            if side == "N":
                bay = Part.makeBox(12000.0, 6000.0, 2000.0, V(-1000.0, 4000.0, 0.0))
            elif side == "S":
                bay = Part.makeBox(12000.0, 3800.0, 2000.0, V(-1000.0, -1000.0, 0.0))
            elif side == "W":
                bay = Part.makeBox(3800.0, 12000.0, 2000.0, V(-1000.0, -1000.0, 0.0))
            else:
                bay = Part.makeBox(5000.0, 12000.0, 2000.0, V(5200.0, -1000.0, 0.0))
            topcut = Part.makeBox(12000.0, 12000.0, 500.0, V(-1000.0, -1000.0, 750.0))
            r = raw.common(KEEP).common(bay).cut(topcut).removeSplitter()
            sols = sorted(r.Solids, key=lambda z: z.Volume, reverse=True)
            sh = sols[0].copy()
            cf1 = contact_area(sh, WIN_F1[side])
            cf2 = contact_area(sh, WIN_F2[side])
            if side == "N":
                endf1 = plane_end_area(sh, "Y", 6750.0); endf2 = plane_end_area(sh, "Y", 4000.0)
            elif side == "S":
                endf1 = plane_end_area(sh, "Y", 50.0); endf2 = plane_end_area(sh, "Y", 2800.0)
            elif side == "W":
                endf1 = plane_end_area(sh, "X", 50.0); endf2 = plane_end_area(sh, "X", 2800.0)
            else:
                endf1 = plane_end_area(sh, "X", 7950.0); endf2 = plane_end_area(sh, "X", 5200.0)
            ov_f1 = sh.common(F1S).Volume
            ov_f2 = sh.common(F2S).Volume
            ov_main = sh.common(MAINS_ALL).Volume
            df1 = dmin(sh, F1L)
            df2 = dmin(sh, F2L)
            rec = {
                "name": name, "category": "B", "kind": kind, "side": side,
                "P0": [clean(v, 4) for v in (P0.x, P0.y, P0.z)],
                "Q": [clean(v, 4) for v in (Q.x, Q.y, Q.z)],
                "plan_projection_mm": clean(plan_b, 4),
                "rise_mm": clean(Q.z - P0.z, 4),
                "angle_deg": clean(math.degrees(math.atan2(Q.z - P0.z, plan_b)), 4),
                "axis_length_mm": clean(LB, 4),
                "valid": bool(sh.isValid()), "closed": bool(sh.isClosed()),
                "solids": len(sh.Solids), "faces": len(sh.Faces), "edges": len(sh.Edges),
                "volume_mm3": clean(sh.Volume, 4),
                "bbox": [clean(v, 5) for v in (sh.BoundBox.XMin, sh.BoundBox.YMin, sh.BoundBox.ZMin,
                                                sh.BoundBox.XMax, sh.BoundBox.YMax, sh.BoundBox.ZMax)],
                "contact_f1_mm2": clean(cf1, 4),
                "contact_f2_mm2": clean(cf2, 4),
                "f1_end_face_mm2": clean(endf1, 4), "f1_overhang_mm2": clean(endf1 - cf1, 4),
                "f2_end_face_mm2": clean(endf2, 4), "f2_overhang_mm2": clean(endf2 - cf2, 4),
                "overlap_f1_mm3": clean(ov_f1, 9), "overlap_f2_mm3": clean(ov_f2, 9),
                "overlap_main_mm3": clean(ov_main, 9),
                "distance_f1_mm": round(df1, 6), "distance_f2_mm": round(df2, 6),
                "shape": sh,
            }
            B_RECS.append(rec)
            print("B|%s|P0=%s Q=%s plan=%.3f rise=%.3f ang=%.3f L=%.3f|solids=%s faces=%d edges=%d vol=%.4f|bbox=%s|c_f1=%.4f c_f2=%.4f end1=%.4f end2=%.4f|ov=%.3g/%.3g/%.3g|d=%.4g/%.4g" % (
                name, rec["P0"], rec["Q"], plan_b, Q.z - P0.z, rec["angle_deg"], LB,
                rec["solids"], rec["faces"], rec["edges"], sh.Volume, rec["bbox"],
                cf1, cf2, endf1, endf2, ov_f1, ov_f2, ov_main, df1, df2))

        ALL_RECS = A_RECS + B_RECS
        print("built", len(A_RECS), "A +", len(B_RECS), "B =", len(ALL_RECS))

        # =====================================================================
        # 3) add objects + properties
        # =====================================================================
        OBJS = []
        for rec in ALL_RECS:
            obj = doc.addObject("Part::Feature", rec["name"])
            obj.Label = rec["name"]
            obj.Shape = rec["shape"]
            obj.addProperty("App::PropertyString", "PartRole", "WS_Secondary", "role")
            obj.PartRole = "secondary_brace_A" if rec["category"] == "A" else "secondary_brace_B"
            obj.addProperty("App::PropertyString", "AssetId", "WS_Secondary", "asset")
            obj.AssetId = "RHS_100x150x2"
            obj.addProperty("App::PropertyString", "Category", "WS_Secondary", "")
            obj.Category = rec["category"]
            if rec["category"] == "A":
                obj.addProperty("App::PropertyString", "Corner", "WS_Secondary", "")
                obj.Corner = rec["corner"]
                obj.addProperty("App::PropertyString", "SideOrKind", "WS_Secondary", "")
                obj.SideOrKind = rec["kind"] + str(rec["station"])
            else:
                obj.addProperty("App::PropertyString", "Corner", "WS_Secondary", "")
                obj.Corner = rec["side"]
                obj.addProperty("App::PropertyString", "SideOrKind", "WS_Secondary", "")
                obj.SideOrKind = rec["kind"]
            obj.addProperty("App::PropertyFloat", "ProfileWidth", "WS_Secondary", "mm")
            obj.ProfileWidth = W
            obj.addProperty("App::PropertyFloat", "ProfileHeight", "WS_Secondary", "mm")
            obj.ProfileHeight = H
            obj.addProperty("App::PropertyFloat", "WallThickness", "WS_Secondary", "mm")
            obj.WallThickness = T
            obj.addProperty("App::PropertyFloat", "PlanProjectionLength", "WS_Secondary", "mm")
            obj.PlanProjectionLength = rec["plan_projection_mm"]
            obj.addProperty("App::PropertyFloat", "Rise", "WS_Secondary", "mm")
            obj.Rise = rec["rise_mm"]
            obj.addProperty("App::PropertyAngle", "SlopeAngle", "WS_Secondary", "deg")
            obj.SlopeAngle = rec["angle_deg"]
            obj.addProperty("App::PropertyFloat", "AxisLength3D", "WS_Secondary", "mm")
            obj.AxisLength3D = rec["axis_length_mm"]
            obj.addProperty("App::PropertyString", "StartPoint", "WS_Secondary", "P0 mm")
            obj.StartPoint = "(%g, %g, %g)" % tuple(rec["P0"])
            obj.addProperty("App::PropertyString", "EndPoint", "WS_Secondary", "Q mm")
            obj.EndPoint = "(%g, %g, %g)" % tuple(rec["Q"])
            obj.addProperty("App::PropertyFloat", "ContactF1Area", "WS_Secondary", "mm2")
            obj.ContactF1Area = rec["contact_f1_mm2"]
            if rec["category"] == "A":
                obj.addProperty("App::PropertyString", "ContactPartner", "WS_Secondary", "")
                obj.ContactPartner = rec["contact_partner"]
                obj.addProperty("App::PropertyFloat", "ContactPartnerArea", "WS_Secondary", "mm2")
                obj.ContactPartnerArea = rec["contact_partner_mm2"]
            else:
                obj.addProperty("App::PropertyString", "ContactPartner", "WS_Secondary", "")
                obj.ContactPartner = "F2"
                obj.addProperty("App::PropertyFloat", "ContactPartnerArea", "WS_Secondary", "mm2")
                obj.ContactPartnerArea = rec["contact_f2_mm2"]
            obj.addProperty("App::PropertyString", "NodeNote", "WS_Secondary", "")
            if rec["category"] == "A":
                obj.NodeNote = "F1内壁竖切；主斜撑侧面w=±50竖切；h<=150削平；拼角不规则环面贴合主斜撑侧面"
            else:
                obj.NodeNote = "两端竖切；F2端z<=750切平；下端F1内壁、上端F2外壁"
            (grpA if rec["category"] == "A" else grpB).addObject(obj)
            OBJS.append(obj)
            rec["object_name"] = obj.Name

        doc.recompute()
        print("objects:", len(OBJS), "grpA:", len(grpA.Group), "grpB:", len(grpB.Group))

        # =====================================================================
        # 4) checks per brace
        # =====================================================================
        EXP_VOL = {"A1": 835064.0801, "A2": 1842415.9121, "B": 2767287.8949}
        for rec in ALL_RECS:
            name = rec["name"]
            exp_vol = EXP_VOL["B"] if rec["category"] == "B" else EXP_VOL["A%d" % rec["station"]]
            check(rec["valid"] and rec["closed"] and rec["solids"] == 1,
                  name + " · 有效闭合单实体",
                  "valid=%s closed=%s solids=%d faces=%d edges=%d" % (rec["valid"], rec["closed"], rec["solids"], rec["faces"], rec["edges"]))
            check(abs(rec["volume_mm3"] - exp_vol) < 0.05, name + " · 体积与标定一致",
                  "%.4f vs %.4f" % (rec["volume_mm3"], exp_vol))
            exp_bb = BB_EXPECT[name]
            okbb = all(abs(a - b) < 0.01 for a, b in zip(rec["bbox"], exp_bb))
            check(okbb, name + " · 包围盒", str(rec["bbox"]))
            check(rec["overlap_f1_mm3"] < 1e-6 and rec["overlap_f2_mm3"] < 1e-6 and rec["overlap_main_mm3"] < 1e-6,
                  name + " · 与 F1/F2/主斜撑 无体积重叠",
                  "f1=%.3g f2=%.3g main=%.3g" % (rec["overlap_f1_mm3"], rec["overlap_f2_mm3"], rec["overlap_main_mm3"]))
            check(rec["contact_f1_mm2"] > 1.0, name + " · 与 F1 内壁有面接触", "%.3f mm2" % rec["contact_f1_mm2"])
            if rec["category"] == "A":
                check(rec["contact_partner_mm2"] > 1.0, name + " · 与主斜撑侧面有面接触", "%.3f mm2" % rec["contact_partner_mm2"])
                check(abs(rec["distance_f1_mm"] - 0.0) < 0.01 and abs(rec["distance_main_mm"] - 0.0) < 0.01,
                      name + " · 到 F1/主斜撑 距离 0", "%.5g / %.5g" % (rec["distance_f1_mm"], rec["distance_main_mm"]))
            else:
                check(rec["contact_f2_mm2"] > 1.0, name + " · 与 F2 外壁有面接触", "%.3f mm2" % rec["contact_f2_mm2"])
                check(abs(rec["distance_f1_mm"] - 0.0) < 0.01 and abs(rec["distance_f2_mm"] - 0.0) < 0.01,
                      name + " · 到 F1/F2 距离 0", "%.5g / %.5g" % (rec["distance_f1_mm"], rec["distance_f2_mm"]))

        # =====================================================================
        # 5) global pairwise overlap (bbox prefilter) among 26, and vs 12 existing
        # =====================================================================
        def bbox_overlap(a, b, pad=1e-4):
            return not (a[3] < b[0] - pad or b[3] < a[0] - pad or a[4] < b[1] - pad or
                        b[4] < a[1] - pad or a[5] < b[2] - pad or b[5] < a[2] - pad)

        bad_pairs = []
        tested = 0
        for i in range(len(ALL_RECS)):
            for j in range(i + 1, len(ALL_RECS)):
                a = ALL_RECS[i]; b = ALL_RECS[j]
                if not bbox_overlap(a["bbox"], b["bbox"]):
                    continue
                tested += 1
                ov = a["shape"].common(b["shape"]).Volume
                if ov > 1e-6:
                    bad_pairs.append((a["name"], b["name"], ov))
        print("pairwise secondary: tested", tested, "bad", bad_pairs)
        check(not bad_pairs, "26 根次斜撑两两无体积重叠（bbox 相交的 %d 对均布尔验证）" % tested, str(bad_pairs))

        # vs existing 12 (frames + mains) using bbox of existing
        existing = []
        for nm, shp in shapes.items():
            bb = shp.BoundBox
            existing.append((nm, shp, [bb.XMin, bb.YMin, bb.ZMin, bb.XMax, bb.YMax, bb.ZMax]))
        bad2 = []
        tested2 = 0
        for rec in ALL_RECS:
            for nm, shp, bb in existing:
                if not bbox_overlap(rec["bbox"], bb):
                    continue
                tested2 += 1
                ov = rec["shape"].common(shp).Volume
                if ov > 1e-6:
                    bad2.append((rec["name"], nm, ov))
        print("pairwise vs existing: tested", tested2, "bad", bad2)
        check(not bad2, "次斜撑与已有 12 件（F1/F2/四主斜撑）无体积重叠", "bbox 相交 %d 对均布尔验证" % tested2)

        # overall bbox
        def total_bbox(shs):
            bb = [min(s.BoundBox.XMin for s in shs), min(s.BoundBox.YMin for s in shs), min(s.BoundBox.ZMin for s in shs),
                  max(s.BoundBox.XMax for s in shs), max(s.BoundBox.YMax for s in shs), max(s.BoundBox.ZMax for s in shs)]
            return [clean(v, 4) for v in bb]

        sec_bbox = total_bbox([r["shape"] for r in ALL_RECS] + F1L + F2L + list(MAIN_SH.values()))
        print("secondary overall bbox", sec_bbox)

        # totals
        volA1 = sum(r["volume_mm3"] for r in A_RECS if r["station"] == 1)
        volA2 = sum(r["volume_mm3"] for r in A_RECS if r["station"] == 2)
        volA = volA1 + volA2
        volB = sum(r["volume_mm3"] for r in B_RECS)
        volAll = volA + volB
        print("TOTALS A1=%.4f A2=%.4f A=%.4f B=%.4f ALL=%.4f mass=%.4f" % (volA1, volA2, volA, volB, volAll, volAll * DENSITY * 1e-9))
        check(len(A_RECS) == 16 and len(B_RECS) == 10, "数量 16 A + 10 B = 26 根", "A=%d B=%d" % (len(A_RECS), len(B_RECS)))
        check(abs(volA1 - 8 * EXP_VOL["A1"]) < 0.1 and abs(volA2 - 8 * EXP_VOL["A2"]) < 0.1 and abs(volB - 10 * EXP_VOL["B"]) < 0.1,
              "A1/A2/B 分组体积合计", "A1=%.4f A2=%.4f B=%.4f" % (volA1, volA2, volB))

        # contact symmetry
        cf1A = [r["contact_f1_mm2"] for r in A_RECS]
        cmA = [r["contact_partner_mm2"] for r in A_RECS]
        cf1B = [r["contact_f1_mm2"] for r in B_RECS]
        cf2B = [r["contact_f2_mm2"] for r in B_RECS]
        for _st, _label in ((1, "A 类站1（V1/H1，8 根）"), (2, "A 类站2（V2/H2，8 根）")):
            _c1 = [r["contact_f1_mm2"] for r in A_RECS if r["station"] == _st]
            _cm = [r["contact_partner_mm2"] for r in A_RECS if r["station"] == _st]
            check(max(_c1) - min(_c1) < 0.05, _label + " · F1 接触面积一致", "min=%.4f max=%.4f" % (min(_c1), max(_c1)))
            check(max(_cm) - min(_cm) < 0.05, _label + " · 主斜撑接触面积一致", "min=%.4f max=%.4f" % (min(_cm), max(_cm)))
        check(max(cf1B) - min(cf1B) < 0.05, "B 类 10 根 F1 接触面积一致", "min=%.4f max=%.4f" % (min(cf1B), max(cf1B)))
        check(max(cf2B) - min(cf2B) < 0.05, "B 类 10 根 F2 接触面积一致", "min=%.4f max=%.4f" % (min(cf2B), max(cf2B)))
        total_contact = sum(cf1A) + sum(cmA) + sum(cf1B) + sum(cf2B)
        print("contacts: A_F1 total=%.4f A_main total=%.4f B_F1 total=%.4f B_F2 total=%.4f | grand=%.4f" % (
            sum(cf1A), sum(cmA), sum(cf1B), sum(cf2B), total_contact))

        # =====================================================================
        # 6) export
        # =====================================================================
        fcstd = os.path.join(OUT, STEM + ".FCStd")
        step = os.path.join(OUT, STEM + ".step")
        stl = os.path.join(OUT, STEM + ".stl")
        doc.saveAs(fcstd)
        Part.export(OBJS, step)
        try:
            Mesh.export(OBJS, stl)
        except Exception as e:
            print("STL export retry:", repr(e))
            Mesh.export([o for o in OBJS], stl)
        print("exported:", os.path.getsize(fcstd), os.path.getsize(step), os.path.getsize(stl))

        # STEP readback
        st = Part.read(step)
        sols = st.Solids
        step_vol = sum(s.Volume for s in sols)
        step_ok = len(sols) == 26 and abs(step_vol - volAll) < 1.0
        check(step_ok, "STEP 回读：26 个实体、总体积一致", "solids=%d vol=%.4f d=%.4f" % (len(sols), step_vol, step_vol - volAll))

        # FCStd reopen
        dname = doc.Name
        App.closeDocument(dname)
        doc2 = App.openDocument(fcstd)
        pf = [o for o in doc2.Objects if o.TypeId == "Part::Feature"]
        rc_vol = sum(o.Shape.Volume for o in pf)
        groups = [o for o in doc2.Objects if o.TypeId == "App::DocumentObjectGroup"]
        gobj = [o for o in pf if o.Name == "A_SW_V2"]
        prop_ok = False
        if gobj:
            o = gobj[0]
            prop_ok = (abs(float(o.PlanProjectionLength) - 1829.2887) < 0.01 and abs(float(o.SlopeAngle) - 12.538) < 0.01
                       and o.AssetId == "RHS_100x150x2" and abs(float(o.ProfileWidth) - 100.0) < 1e-9
                       and abs(float(o.WallThickness) - 2.0) < 1e-9)
        check(len(pf) == 26 and abs(rc_vol - volAll) < 1.0, "FCStd 重开：26 个 Part::Feature、体积一致", "n=%d vol=%.4f" % (len(pf), rc_vol))
        check(len(groups) == 2 and len(groups[0].Group) == 16 and len(groups[1].Group) == 10, "FCStd 分组 A16/B10 保留",
              str([(g.Name, len(g.Group)) for g in groups]))
        check(prop_ok, "FCStd 自定义属性保留（A_SW_V2 抽查）", str(prop_ok))
        App.closeDocument(doc2.Name)

        # =====================================================================
        # 7) validation.json + CSV
        # =====================================================================
        failed = [c["label"] for c in checks if not c["pass"]]
        val = {
            "ok": len(failed) == 0,
            "checks_total": len(checks),
            "checks_failed": len(failed),
            "failed_checks": failed,
            "checks": checks,
            "counts": {"A": len(A_RECS), "B": len(B_RECS), "total": len(ALL_RECS)},
            "volumes_mm3": {"A_station1_8": round(volA1, 4), "A_station2_8": round(volA2, 4), "A_total": round(volA, 4),
                             "B_total": round(volB, 4), "secondary_total": round(volAll, 4)},
            "masses_kg": {"A": round(volA * DENSITY * 1e-9, 6), "B": round(volB * DENSITY * 1e-9, 6),
                          "secondary_total": round(volAll * DENSITY * 1e-9, 6)},
            "contact_areas_mm2": {"A_F1_each": cf1A[0], "A_main_each": cmA[0], "B_F1_each": cf1B[0], "B_F2_each": cf2B[0],
                                   "A_F1_total": round(sum(cf1A), 4), "A_main_total": round(sum(cmA), 4),
                                   "B_F1_total": round(sum(cf1B), 4), "B_F2_total": round(sum(cf2B), 4),
                                   "grand_total": round(total_contact, 4)},
            "overall_bbox_with_existing_mm": sec_bbox,
            "A": [{k: v for k, v in r.items() if k != "shape"} for r in A_RECS],
            "B": [{k: v for k, v in r.items() if k != "shape"} for r in B_RECS],
        }
        with open(os.path.join(OUT, "validation.json"), "w", encoding="utf-8") as f:
            json.dump(val, f, ensure_ascii=False, indent=1)

        header = ["编号", "类别", "角/边", "走向", "起点P0(mm)", "终点Q(mm)", "平面投影长(mm)", "竖向升程(mm)",
                  "倾角(deg)", "三维轴线长(mm)", "截面规格", "宽(mm)", "高(mm)", "壁厚(mm)", "截面积(mm²)",
                  "体积(mm³)", "估重(kg)", "F1接触面积(mm²)", "另一端接触对象", "另一端接触面积(mm²)", "节点说明"]
        with open(os.path.join(OUT, "次斜撑清单.csv"), "w", encoding="utf-8-sig", newline="") as f:
            w = csv.writer(f)
            w.writerow(header)
            for r in ALL_RECS:
                if r["category"] == "A":
                    partner = "主斜撑 " + r["corner"]
                    note = "F1内壁竖切；主斜撑侧面竖切；h≤150削平；环状不规则端面贴合主斜撑侧面"
                else:
                    partner = "F2 " + {"N": "北", "S": "南", "W": "西", "E": "东"}[r["side"]] + "侧"
                    note = "两端竖切；F2端z≤750切平"
                w.writerow([r["name"], r["category"], r["corner"] if r["category"] == "A" else r["side"],
                            r["kind"] + (str(r["station"]) if r["category"] == "A" else ""),
                            "(%.3f, %.3f, %.3f)" % tuple(r["P0"]), "(%.3f, %.3f, %.3f)" % tuple(r["Q"]),
                            "%.3f" % r["plan_projection_mm"], "%.3f" % r["rise_mm"], "%.3f" % r["angle_deg"],
                            "%.3f" % r["axis_length_mm"], "RHS 100×150×2", "100", "150", "2", "984",
                            "%.1f" % r["volume_mm3"], "%.4f" % (r["volume_mm3"] * DENSITY * 1e-9),
                            "%.2f" % r["contact_f1_mm2"], partner, "%.2f" % r["contact_partner_mm2"] if r["category"] == "A" else "%.2f" % r["contact_f2_mm2"], note])
            w.writerow(["A类小计", "A", "", "", "", "", "", "", "", "", "16 根", "", "", "", "984", "%.1f" % volA, "%.3f" % (volA * DENSITY * 1e-9), "%.2f" % sum(cf1A), "主斜撑", "%.2f" % sum(cmA), "8 根 V1/H1 + 8 根 V2/H2"])
            w.writerow(["B类小计", "B", "", "", "", "", "", "", "", "", "10 根", "", "", "", "984", "%.1f" % volB, "%.3f" % (volB * DENSITY * 1e-9), "%.2f" % sum(cf1B), "F2", "%.2f" % sum(cf2B), "6 竖 + 4 横"])
            w.writerow(["合计", "A+B", "", "", "", "", "", "", "", "", "26 根", "", "", "", "984", "%.1f" % volAll, "%.3f" % (volAll * DENSITY * 1e-9), "%.2f" % (sum(cf1A) + sum(cf1B)), "", "%.2f" % (sum(cmA) + sum(cf2B)), ""])

        print("RESULT|%s|checks=%d failed=%d|A=16 B=10 volume=%.4f mass=%.3f|elapsed=%.1fs" % (
            "OK" if not failed else "FAIL", len(checks), len(failed), volAll, volAll * DENSITY * 1e-9, time.time() - T0))
    finally:
        sys.stdout = _orig
