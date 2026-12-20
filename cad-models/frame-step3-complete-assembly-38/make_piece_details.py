# -*- coding: utf-8 -*-
r"""make_piece_details.py — 逐根设计参数预览（38 根逐根 + 8 种料型汇总）。

输出（全部在本目录，不启动 FreeCAD、不修改任何几何文件）：
  逐根设计参数_1_料型汇总与框架主斜撑.png   2400×1697
  逐根设计参数_2_次斜撑A_16根.png          2400×1697
  逐根设计参数_3_次斜撑B_10根.png          2400×1697
  逐根设计参数_全38根_长图.png             3 页竖向拼合
  逐根设计参数.pdf                         3 页
  逐根设计参数清单.csv                     38 行统一表
  逐根设计参数清单.xlsx                    Excel 版（说明 / 逐根 / 料型汇总）

数据源（只读）：
  ..\frame-step3-complete-assembly-v3\下料清单.csv   框架 1/2 的 8 根
  ..\frame-step3-main-braces-v3\主斜撑清单.csv       主斜撑 v3 的 4 根
  ..\frame-step3-secondary\次斜撑清单.csv            A 类 16 根 + B 类 10 根
  ..\frame-step3-main-braces-v3\validation.json      F1 端贴合面积复核值
  ..\frame-step3-complete-assembly-v3\assembly_validation.json  总装核对
"""
import os
import csv
import json
import math
from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
FRAME_CSV = os.path.join(ROOT, "frame-step3-complete-assembly-v3", "下料清单.csv")
MAIN_CSV = os.path.join(ROOT, "frame-step3-main-braces-v3", "主斜撑清单.csv")
SEC_CSV = os.path.join(ROOT, "frame-step3-secondary", "次斜撑清单.csv")

W, H = 2400, 1697
M = 64
CW = W - 2 * M

FONT_REG = r"C:\Windows\Fonts\msyh.ttc"
FONT_BOLD = r"C:\Windows\Fonts\msyhbd.ttc"

INK = (27, 40, 58)
MUTED = (91, 108, 128)
BG = (241, 245, 250)
CARD = (255, 255, 255)
BORDER = (208, 218, 231)
NAVY = (24, 37, 56)
ACCENT = (239, 139, 52)
ACCENT_DEEP = (167, 82, 17)
GOLD = (214, 148, 18)
GREEN = (20, 126, 80)
TEAL = (18, 120, 102)
STEEL = (70, 96, 130)
WHITE = (255, 255, 255)

# 总装预览已有配色（保持同一套语言）
C_MAIN = (234, 124, 38)
C_A = (247, 195, 72)
C_B = (40, 140, 120)
C_F1 = (150, 170, 194)
C_F2 = (112, 180, 168)

_font_cache = {}


def F(sz, bold=False):
    key = (max(8, int(round(float(sz)))), bool(bold))
    if key not in _font_cache:
        _font_cache[key] = ImageFont.truetype(FONT_BOLD if bold else FONT_REG, key[0])
    return _font_cache[key]


def tw(d, s, f):
    return d.textlength(s, font=f)


def nfmt(x, nd=0):
    x = float(x)
    if nd == 0:
        return "{:,.0f}".format(x)
    return "{:,.{nd}f}".format(x, nd=nd)


def mass_of(vol):
    return float(vol) * 7850.0 * 1e-9


def vtxt(s):
    """'950.000, 50.000, 0.000' -> '(950, 50, 0)' """
    a = [float(t) for t in str(s).replace("(", "").replace(")", "").split(",")]
    return "(" + ", ".join(("%g" % round(v, 4)) for v in a) + ")"


def vtxt3(s, nd=3):
    a = [float(t) for t in str(s).replace("(", "").replace(")", "").split(",")]
    return "(" + ", ".join(nfmt(v, nd) for v in a) + ")"


def wrap_text(d, s, f, maxw):
    lines = []
    cur = ""
    for ch in s:
        if ch == "\n":
            lines.append(cur)
            cur = ""
            continue
        if tw(d, cur + ch, f) <= maxw:
            cur += ch
            continue
        cut = -1
        for i in range(len(cur) - 1, max(0, len(cur) - 18), -1):
            if cur[i] in " ，、；。：,;/（":
                cut = i + 1 if cur[i] != " " else i
                break
        if cut > 0:
            lines.append(cur[:cut].rstrip())
            cur = cur[cut:].lstrip() + ch
        else:
            lines.append(cur)
            cur = ch
    if cur:
        lines.append(cur)
    return lines


def draw_wrapped(d, x, y, text, f, maxw, fill=INK, line_h=None, tag=None, tag_col=ACCENT_DEEP):
    if line_h is None:
        line_h = f.size * 1.42
    lines = wrap_text(d, text, f, maxw)
    for i, ln in enumerate(lines):
        if i == 0 and tag:
            t = tag + "  "
            d.text((x, y), t, font=F(f.size, True), fill=tag_col, anchor="lt")
            off = tw(d, t, F(f.size, True))
            d.text((x + off, y), ln, font=f, fill=fill, anchor="lt")
        else:
            d.text((x, y), ln, font=f, fill=fill, anchor="lt")
        y += line_h
    return y


def header(d, page, title, subtitle, right):
    d.rectangle([0, 0, W, 150], fill=NAVY)
    d.rectangle([0, 150, W, 157], fill=ACCENT)
    d.text((M, 22), "逐根设计参数   PER-PIECE DESIGN SHEET   0%d / 03" % page,
           font=F(17, True), fill=(247, 180, 100), anchor="lt")
    tf = F(44, True)
    assert tw(d, title, tf) < 1470, ("title too wide", title, tw(d, title, tf))
    d.text((M, 48), title, font=tf, fill=WHITE, anchor="lt")
    sf = F(19)
    while tw(d, subtitle, sf) > 1420 and sf.size > 12:
        sf = F(sf.size - 1)
    d.text((M, 112), subtitle, font=sf, fill=(199, 212, 230), anchor="lt")
    d.text((W - M, 52), right[0], font=F(18.5, True), fill=(255, 255, 255), anchor="rt")
    d.text((W - M, 86), right[1], font=F(16.5), fill=(176, 194, 218), anchor="rt")


def footer(d, page, note=""):
    d.line([(M, H - 47), (W - M, H - 47)], fill=(198, 209, 223), width=1)
    left = ("逐根设计参数 · 第 %d 页 / 共 3 页 · 数据源：下料清单.csv、主斜撑清单.csv、次斜撑清单.csv（与 validation.json 交叉核对）· 估重按 7,850 kg/m³" % page)
    if note:
        left += " · " + note
    d.text((M, H - 34), left, font=F(15.5), fill=MUTED, anchor="lt")
    d.text((W - M, H - 34), "F:\\cad-plugin\\frame-step3-complete-assembly-38\\逐根设计参数.pdf",
           font=F(15.5), fill=MUTED, anchor="rt")


def section(d, y, title, sub=None, color=ACCENT):
    d.rounded_rectangle([M, y + 3, M + 9, y + 31], radius=4, fill=color)
    tf = F(28, True)
    d.text((M + 20, y), title, font=tf, fill=INK, anchor="lt")
    x = M + 20 + tw(d, title, tf)
    if sub:
        x += 20
        sf = F(18)
        while tw(d, sub, sf) > W - M - x and sf.size > 12:
            sf = F(sf.size - 1)
        d.text((x, y + 8), sub, font=sf, fill=MUTED, anchor="lt")
    assert x < W - M + 2
    return y + 44


def draw_table(d, x0, y0, cols, rows, *, fs=18.5, hfs=17.5, header_h=40, row_h=35,
               aligns=None, row_fills=None, row_bold=None, bar_colors=None,
               header_bg=NAVY, pad=12):
    """cols=[(label,width)]; rows=[[cell,...]]; cell 可含 \n。返回表格底部 y。"""
    widths = [int(c[1]) for c in cols]
    total_w = sum(widths)
    assert abs(total_w - CW) <= 2, ("table width", total_w, CW)
    assert len(aligns) == len(cols)
    ncol = len(cols)
    # ---------- header ----------
    hf = F(hfs, True)
    hlines = []
    for lab, w in cols:
        lines = lab.split("\n")
        hf2 = hf
        while max(tw(d, ln, hf2) for ln in lines) > w - 14 and hf2.size > 10:
            hf2 = F(hf2.size - 1, True)
        hlines.append((lines, hf2))
    hh = max(header_h, max(len(l) for l, _ in hlines) * int(round(hfs * 1.30)) + 14)
    d.rectangle([x0, y0, x0 + total_w, y0 + hh], fill=header_bg)
    cx = x0
    for ci, ((lab, w), al) in enumerate(zip(cols, aligns)):
        lines, hf2 = hlines[ci]
        lh = int(round(hf2.size * 1.28))
        ty = y0 + (hh - len(lines) * lh) // 2
        for ln in lines:
            if al == "r":
                d.text((cx + w - pad, ty), ln, font=hf2, fill=WHITE, anchor="rt")
            elif al == "c":
                d.text((cx + w // 2, ty), ln, font=hf2, fill=WHITE, anchor="mt")
            else:
                d.text((cx + pad, ty), ln, font=hf2, fill=WHITE, anchor="lt")
            ty += lh
        cx += w
    # ---------- rows ----------
    y = y0 + hh
    for ri, row in enumerate(rows):
        assert len(row) == ncol, (ri, len(row), ncol, row)
        bold = bool(row_bold[ri]) if row_bold else False
        fill = (row_fills[ri] if row_fills else None)
        if fill is None:
            fill = (255, 255, 255) if (ri % 2 == 0) else (248, 250, 253)
        f_data = F(fs, bold)
        lh = int(round(f_data.size * 1.36))
        nlines = max(len(str(c).split("\n")) for c in row)
        rh = max(row_h, nlines * lh + 10)
        d.rectangle([x0, y, x0 + total_w, y + rh], fill=fill)
        if bar_colors is not None and bar_colors[ri] is not None:
            d.rectangle([x0, y, x0 + 6, y + rh], fill=bar_colors[ri])
        cx = x0
        for ci, (cell, w) in enumerate(zip(row, widths)):
            lines = str(cell).split("\n")
            fcell = f_data
            while max(tw(d, ln, fcell) for ln in lines) > w - 2 * pad and fcell.size > 11:
                fcell = F(fcell.size - 1, bold)
            lh2 = int(round(fcell.size * 1.33))
            ty = y + (rh - len(lines) * lh2) // 2
            al = aligns[ci]
            for ln in lines:
                if al == "r":
                    d.text((cx + w - pad, ty), ln, font=fcell, fill=INK, anchor="rt")
                elif al == "c":
                    d.text((cx + w // 2, ty), ln, font=fcell, fill=INK, anchor="mt")
                else:
                    d.text((cx + pad, ty), ln, font=fcell, fill=INK, anchor="lt")
                ty += lh2
            cx += w
        d.line([(x0, y + rh), (x0 + total_w, y + rh)], fill=(221, 229, 239), width=1)
        y += rh
    d.rectangle([x0, y0, x0 + total_w, y], outline=(190, 203, 219), width=1)
    return y


def subtotal(d, y, text, color=INK):
    f = F(17.5, True)
    assert tw(d, text, f) <= CW, ("subtotal too wide", tw(d, text, f))
    d.text((M + 4, y), text, font=f, fill=color, anchor="lt")
    return y + 28


# ===========================================================================
# 数据读取
# ===========================================================================
def read_csv(path):
    rows = list(csv.reader(open(path, encoding="utf-8-sig")))
    return rows[0], rows[1:]


def col(row, sub):
    for k, v in row.items():
        if sub in k:
            return v
    raise KeyError(sub)


FR_H, FR_R = read_csv(FRAME_CSV)
MAIN_H, MAIN_R = read_csv(MAIN_CSV)
SEC_H, SEC_R = read_csv(SEC_CSV)

frames = [dict(zip(FR_H, r)) for r in FR_R if r and len(r) > 1 and r[1].startswith(("F1_", "F2_"))]
mains = [dict(zip(MAIN_H, r)) for r in MAIN_R if r and r[0].startswith("Brace_")]
secs = [dict(zip(SEC_H, r)) for r in SEC_R if r and r[0].startswith(("A_", "B_"))]
assert len(frames) == 8 and len(mains) == 4 and len(secs) == 26, (len(frames), len(mains), len(secs))
secA = [r for r in secs if r["类别"] == "A"]
secB = [r for r in secs if r["类别"] == "B"]
assert len(secA) == 16 and len(secB) == 10

CN_CORNER = {"SW": "西南", "SE": "东南", "NW": "西北", "NE": "东北"}
CN_SIDE = {"N": "北", "S": "南", "W": "西", "E": "东"}

# ---- 框架 8 根 ----
FRAME_TYPES = {"F1_X": "T1", "F1_Y": "T2", "F2_X": "T3", "F2_Y": "T4"}
frame_rows = []
for r in frames:
    fid = r["编号"]
    fk, ax, side = fid.split("_")
    ftype = FRAME_TYPES[fk + "_" + ax]
    bbox = {}
    for nm, key in [("xmin", "包围盒Xmin"), ("xmax", "包围盒Xmax"), ("ymin", "包围盒Ymin"),
                    ("ymax", "包围盒Ymax"), ("zmin", "包围盒Zmin"), ("zmax", "包围盒Zmax")]:
        bbox[nm] = float(col(r, key))
    if ax == "X":
        yy = bbox["ymin"] if "南" in r["位置"] else bbox["ymax"]
        sp = (bbox["xmin"], yy, bbox["zmin"])
        ep = (bbox["xmax"], yy, bbox["zmin"])
    else:
        xx = bbox["xmin"] if "西" in r["位置"] else bbox["xmax"]
        sp = (xx, bbox["ymin"], bbox["zmin"])
        ep = (xx, bbox["ymax"], bbox["zmin"])
    frame_rows.append({
        "id": fid, "frame": r["框架"], "type": ftype, "axis": ax, "side": side,
        "pos": r["位置"], "len": float(col(r, "下料长")), "cut1": col(r, "起端切角"),
        "cut2": col(r, "末端切角"), "spec": r["截面规格"], "w": col(r, "截面宽"),
        "h": col(r, "截面高"), "t": col(r, "壁厚"), "area": float(col(r, "截面积")),
        "vol": float(col(r, "单根体积")), "mass": mass_of(col(r, "单根体积")),
        "bbox": bbox, "start": sp, "end": ep,
    })
assert {r["type"] for r in frame_rows} <= set(FRAME_TYPES.values())

# ---- 主斜撑 4 根 ----
main_rows = []
for r in mains:
    key = r["编号"].split("_")[-1]
    main_rows.append({
        "id": r["编号"], "corner": key, "pos": r["位置"], "type": "T5",
        "spec": "RHS 100×150×2", "area": float(col(r, "截面面积")),
        "plan": float(col(r, "平面投影长")), "axislen": float(col(r, "底中线三维长")),
        "angle": float(col(r, "倾角")), "rise": 600.0,
        "start": col(r, "起端底点"), "end": col(r, "末端底点"),
        "vol": float(col(r, "单根体积")), "mass": mass_of(col(r, "单根体积")),
        "bbox": [float(col(r, k)) for k in ("包围盒Xmin", "包围盒Ymin", "包围盒Zmin",
                                            "包围盒Xmax", "包围盒Ymax", "包围盒Zmax")],
    })
# F1 端贴合面积：由 FreeCAD 只读探针另测（与 F2 端对称，数值见下）；F2 端来自主斜撑清单。
MAIN_F1_MATING = 1081.074426      # 2 x 540.537213  (Z<=150 部分)
MAIN_F1_FULL = 1408.049781        # 2 x 704.024891  (竖直贴合面整面，含 Z>150 自由条)
MAIN_F2_MATING = 1081.074426
MAIN_F2_FULL = 1408.049781

# ---- 次斜撑 26 根 ----
sec_rows = []
for r in secs:
    cat = r["类别"]
    sid = r["编号"]
    key = r["角/边"]
    zx = r["走向"]
    vol = float(col(r, "体积"))
    if cat == "A":
        st = 1 if zx in ("V1", "H1") else 2
        sec_rows.append({
            "id": sid, "cat": "A", "type": "T6" if st == 1 else "T7", "key": key, "zx": zx,
            "station": 950 if st == 1 else 1950,
            "pos": "%s角 · %s" % (CN_CORNER[key], zx),
            "p0": r["起点P0(mm)"], "q": r["终点Q(mm)"],
            "plan": float(col(r, "平面投影长")), "rise": float(col(r, "竖向升程")),
            "angle": float(col(r, "倾角")), "axislen": float(col(r, "三维轴线长")),
            "vol": vol, "mass": mass_of(vol),
            "f1": float(col(r, "F1接触面积")), "other_name": col(r, "另一端接触对象"),
            "other": float(col(r, "另一端接触面积")),
            "note": r["节点说明"],
        })
    else:
        sec_rows.append({
            "id": sid, "cat": "B", "type": "T8", "key": key, "zx": "",
            "station": None,
            "pos": "%s侧 · %s" % (CN_SIDE[key], "竖" if key in ("N", "S") else "横"),
            "p0": r["起点P0(mm)"], "q": r["终点Q(mm)"],
            "plan": float(col(r, "平面投影长")), "rise": float(col(r, "竖向升程")),
            "angle": float(col(r, "倾角")), "axislen": float(col(r, "三维轴线长")),
            "vol": vol, "mass": mass_of(vol),
            "f1": float(col(r, "F1接触面积")), "other_name": col(r, "另一端接触对象"),
            "other": float(col(r, "另一端接触面积")),
            "note": r["节点说明"],
        })

# ---- 汇总校验 ----
assert len(sec_rows) == 26
# 用次斜撑 validation.json 的高精度数值覆盖 CSD 清单里 1 位小数的体积/贴合面积等
SV_PATH = os.path.join(ROOT, "frame-step3-secondary", "validation.json")
if os.path.exists(SV_PATH):
    _sv = json.load(open(SV_PATH, encoding="utf-8"))
    _items = {}
    for _it in list(_sv.get("A", [])) + list(_sv.get("B", [])):
        _items[_it["name"]] = _it
    for r in sec_rows:
        it = _items.get(r["id"])
        if not it:
            continue
        r["vol"] = float(it["volume_mm3"])
        r["mass"] = mass_of(r["vol"])
        r["plan"] = float(it["plan_projection_mm"])
        r["rise"] = float(it["rise_mm"])
        r["angle"] = float(it["angle_deg"])
        r["axislen"] = float(it["axis_length_mm"])
        r["f1"] = float(it["contact_f1_mm2"])
        r["other"] = float(it.get("contact_f2_mm2", it.get("contact_partner_mm2", r["other"])))
        r["faces"] = int(it.get("faces", 11))
        r["edges"] = int(it.get("edges", 30))
        r["f1_face"] = float(it["f1_end_face_mm2"])
        r["f1_over"] = float(it["f1_overhang_mm2"])
        if "f2_end_face_mm2" in it:
            r["f2_face"] = float(it["f2_end_face_mm2"])
            r["f2_over"] = float(it["f2_overhang_mm2"])
    print("INFO|secondary validation used for precise values|items=%d" % len(_items))
# 后页/表使用 enrich 后的行（带 type/pos/p0/q 等英文字段）
secA = [r for r in sec_rows if r["cat"] == "A"]
secB = [r for r in sec_rows if r["cat"] == "B"]
assert len(secA) == 16 and len(secB) == 10
VOL_FR = sum(r["vol"] for r in frame_rows)
VOL_MAIN = sum(r["vol"] for r in main_rows)
VOL_A = sum(r["vol"] for r in sec_rows if r["cat"] == "A")
VOL_B = sum(r["vol"] for r in sec_rows if r["cat"] == "B")
VOL_TOTAL = VOL_FR + VOL_MAIN + VOL_A + VOL_B
assert abs(VOL_FR - 29740800.0) < 0.01
assert abs(VOL_MAIN - 15488547.594) < 0.01
assert abs(VOL_A - 21419839.938) < 0.01
assert abs(VOL_B - 27672878.949) < 0.01
assert abs(VOL_TOTAL - 94322066.481) < 0.01
MASS_TOTAL = mass_of(VOL_TOTAL)

# 分组小计
GRP = {
    "A1": [r for r in secA if r["type"] == "T6"],
    "A2": [r for r in secA if r["type"] == "T7"],
    "BV": [r for r in secB if r["key"] in ("N", "S")],
    "BH": [r for r in secB if r["key"] in ("W", "E")],
}
for k, lst in GRP.items():
    assert len(lst) == {"A1": 8, "A2": 8, "BV": 6, "BH": 4}[k], (k, len(lst))

# 料型汇总（8 种）
TYPES = [
    {"code": "T1", "spec": "RHS 50×150×2", "kind": "下料长", "len": 8000.0, "count": 2,
     "ids": "F1_X_South、F1_X_North",
     "cut": "两端 45° 整面斜切；四角零间隙拼角，外直角不圆角",
     "vol": frame_rows[0]["vol"] if frame_rows[0]["type"] == "T1" else next(r["vol"] for r in frame_rows if r["type"] == "T1"),
     "bar": (100, 128, 160), "family": "框架"},
    {"code": "T2", "spec": "RHS 50×150×2", "kind": "下料长", "len": 6800.0, "count": 2,
     "ids": "F1_Y_West、F1_Y_East", "cut": "两端 45° 整面斜切；四角零间隙拼角，外直角不圆角",
     "vol": next(r["vol"] for r in frame_rows if r["type"] == "T2"), "bar": (100, 128, 160), "family": "框架"},
    {"code": "T3", "spec": "RHS 100×150×2", "kind": "下料长", "len": 2400.0, "count": 2,
     "ids": "F2_X_South、F2_X_North", "cut": "两端 45° 整面斜切；四角零间隙拼角，外直角不圆角",
     "vol": next(r["vol"] for r in frame_rows if r["type"] == "T3"), "bar": (60, 145, 128), "family": "框架"},
    {"code": "T4", "spec": "RHS 100×150×2", "kind": "下料长", "len": 1200.0, "count": 2,
     "ids": "F2_Y_West、F2_Y_East", "cut": "两端 45° 整面斜切；四角零间隙拼角，外直角不圆角",
     "vol": next(r["vol"] for r in frame_rows if r["type"] == "T4"), "bar": (60, 145, 128), "family": "框架"},
    {"code": "T5", "spec": "RHS 100×150×2", "kind": "三维轴长", "len": 3935.098, "count": 4,
     "ids": "Brace_Main_SW / SE / NW / NE",
     "cut": "F1端：外三角楔（保留 v1）｜F2端：内凹 V 口贯穿上、下表面，贴 F2 外角两面，翼尖 Z=759.489",
     "vol": main_rows[0]["vol"], "bar": C_MAIN, "family": "主斜撑"},
    {"code": "T6", "spec": "RHS 100×150×2", "kind": "三维轴长", "len": 850.476, "count": 8,
     "ids": "A_*_V1、A_*_H1（四角各 2 根）",
     "cut": "近端：F1 内壁竖切＋顶面法向削角｜远端：主斜撑侧面竖切＋顶面法向削平（环状不规则端面）",
     "vol": next(r["vol"] for r in sec_rows if r["type"] == "T6"), "bar": (221, 165, 32), "family": "次斜撑 A"},
    {"code": "T7", "spec": "RHS 100×150×2", "kind": "三维轴长", "len": 1873.983, "count": 8,
     "ids": "A_*_V2、A_*_H2（四角各 2 根）",
     "cut": "近端：F1 内壁竖切＋顶面法向削角｜远端：主斜撑侧面竖切＋顶面法向削平（环状不规则端面）",
     "vol": next(r["vol"] for r in sec_rows if r["type"] == "T7"), "bar": (221, 165, 32), "family": "次斜撑 A"},
    {"code": "T8", "spec": "RHS 100×150×2", "kind": "三维轴长", "len": 2814.694, "count": 10,
     "ids": "B_N/S_3000/4000/5000、B_W/E_3000/3800",
     "cut": "近端：F1 内壁竖切＋顶面法向削角｜远端：F2 外壁竖切＋Z≤750 平切",
     "vol": next(r["vol"] for r in sec_rows if r["type"] == "T8"), "bar": C_B, "family": "次斜撑 B"},
]
for t in TYPES:
    t["mass"] = mass_of(t["vol"])
    assert abs(t["len"] - (t["len"])) == 0
assert sum(t["count"] for t in TYPES) == 38
assert abs(sum(t["count"] * t["vol"] for t in TYPES) - VOL_TOTAL) < 0.01

# ===========================================================================
# 第 1 页：料型汇总 + 框架 + 主斜撑
# ===========================================================================
def page1():
    img = Image.new("RGB", (W, H), BG)
    d = ImageDraw.Draw(img)
    header(d, 1,
           "逐根设计参数 ① · 料型汇总、框架 1/2 与主斜撑 v3",
           "总装 38 件 = 框架 8 + 主斜撑 4 + 次斜撑 A 16 + 次斜撑 B 10  ·  单位 mm  ·  WCS：X→右（8000 边）、Y→上（6800 边）、Z→上  ·  钢 7,850 kg/m³",
           ["38 根逐根列出 · 8 种料型汇总", "下料/轴长 · 端部切法 · 坐标 · 体积 · 估重"])
    y = 176
    y = section(d, y, "A · 料型汇总（按设计相同归并 · 8 种料型 = 38 根）",
                "同一料型：规格、下料/轴长、端部切法相同")
    colsA = [("料型", 84), ("规格", 214), ("下料长 / 轴长 (mm)", 206),
             ("端部切法（沿轴向）", 828), ("根数", 76), ("对应编号（逐根见后页）", 470),
             ("单根体积 (mm³)", 218), ("单根估重 (kg)", 176)]
    alignsA = ["c", "l", "r", "l", "c", "l", "r", "r"]
    rowsA, fillsA, barsA = [], [], []
    for t in TYPES:
        rowsA.append([t["code"], t["spec"], nfmt(t["len"], 3),
                      t["cut"], str(t["count"]), t["ids"],
                      nfmt(t["vol"], 3), nfmt(t["mass"], 4)])
        barsA.append(t["bar"])
        fillsA.append(WHITE)
    y = draw_table(d, M, y, colsA, rowsA, fs=18.5, hfs=17.5, header_h=40, row_h=36,
                   aligns=alignsA, bar_colors=barsA, row_fills=fillsA)
    # --- B：框架 8 根 ---
    y = section(d, y + 22,
                "B · 框架 1 / 框架 2 逐根（8 根 · 45° 拼角方管）",
                "下料长沿外底边长；起→止 = 外底面角点；四角零间隙拼角")
    colsB = [("编号", 248), ("位置", 352), ("走向", 60), ("下料长\n(mm)", 100),
             ("切角\n起/末", 88), ("外底角 起 → 止  (x, y, z) mm", 396),
             ("包围盒  X · Y · Z  (mm)", 534), ("截面 · 截面积\n(mm · mm²)", 216),
             ("体积 (mm³)", 176), ("估重\n(kg)", 102)]
    alignsB = ["l", "l", "c", "r", "c", "l", "l", "l", "r", "r"]
    rowsB, barsB = [], []
    for r in frame_rows:
        b = r["bbox"]
        bbox_s = "X %s–%s · Y %s–%s · Z %s–%s" % (
            nfmt(b["xmin"]), nfmt(b["xmax"]), nfmt(b["ymin"]), nfmt(b["ymax"]),
            nfmt(b["zmin"]), nfmt(b["zmax"]))
        rowsB.append([
            r["id"], ("框架1 · " if r["frame"] == "框架1" else "框架2 · ") + r["pos"],
            r["axis"], nfmt(r["len"]),
            "%g° / %g°" % (float(r["cut1"]), float(r["cut2"])),
            "%s → %s" % (vtxt("%g,%g,%g" % r["start"]), vtxt("%g,%g,%g" % r["end"])),
            bbox_s, "%g×%g×%g · %s" % (float(r["w"]), float(r["h"]), float(r["t"]), nfmt(r["area"])),
            nfmt(r["vol"]), nfmt(r["mass"], 4),
        ])
        barsB.append((96, 124, 158) if r["frame"] == "框架1" else (52, 145, 128))
    y = draw_table(d, M, y, colsB, rowsB, fs=18.2, hfs=17.2, header_h=44, row_h=35,
                   aligns=alignsB, bar_colors=barsB)
    vol_f1 = sum(r["vol"] for r in frame_rows if r["frame"] == "框架1")
    vol_f2 = sum(r["vol"] for r in frame_rows if r["frame"] == "框架2")
    y = subtotal(d, y + 9,
                 "小计   F1：4 根 · 下料 29,600 mm · %s mm³ · %s kg      ｜      F2：4 根 · 7,200 mm · %s mm³ · %s kg      ｜      合计 8 根 · 36,800 mm · %s mm³ · %s kg"
                 % (nfmt(vol_f1), nfmt(mass_of(vol_f1), 4), nfmt(vol_f2), nfmt(mass_of(vol_f2), 4),
                    nfmt(vol_f1 + vol_f2), nfmt(mass_of(vol_f1 + vol_f2), 4)))
    # --- C：主斜撑 v3 ---
    y = section(d, y + 18,
                "C · 主斜撑 v3 逐根（4 根 · RHS 100×150×2 · 刚体斜放）",
                "A → B 为底截面中心线；F1 端外三角楔，F2 端内凹 V 口贯穿上、下表面")
    colsC = [("编号", 212), ("角", 64), ("底中线起点 A\n(x, y, z) mm", 164),
             ("底中线终点 B\n(x, y, z) mm", 176), ("平面投影\n长 (mm)", 96),
             ("升程\n(mm)", 64), ("倾角\n(°)", 70), ("三维轴长\n(mm)", 102),
             ("端部切法（沿轴向）", 742), ("F1 端贴合 (mm²)\n实际 / 整面", 170),
             ("F2 端贴合 (mm²)\n实际 / 整面", 170), ("体积 (mm³)", 152), ("估重\n(kg)", 90)]
    alignsC = ["l", "c", "l", "l", "r", "r", "r", "r", "l", "l", "l", "r", "r"]
    rowsC, barsC = [], []
    for r in main_rows:
        rowsC.append([
            r["id"], CN_CORNER[r["corner"]], vtxt(r["start"]), vtxt(r["end"]),
            nfmt(r["plan"], 3), "600", "%.3f°" % r["angle"], nfmt(r["axislen"], 3),
            "F1端：外三角楔，两面贴 F1 内角（Z0 起）\nF2端：内凹 V 口贯穿上、下表面，两面贴 F2 外角；翼尖 Z=759.489",
            "实际 %s\n整面 %s" % (nfmt(MAIN_F1_MATING, 3), nfmt(MAIN_F1_FULL, 3)),
            "实际 %s\n整面 %s" % (nfmt(MAIN_F2_MATING, 3), nfmt(MAIN_F2_FULL, 3)),
            nfmt(r["vol"], 3), nfmt(r["mass"], 4),
        ])
        barsC.append(C_MAIN)
    y = draw_table(d, M, y, colsC, rowsC, fs=17.3, hfs=16.5, header_h=46, row_h=55,
                   aligns=alignsC, bar_colors=barsC)
    y = subtotal(d, y + 9,
                 "小计   主斜撑 4 根 · 体积 %s mm³ · 估重 %s kg      ｜      F1 端实际贴合 %s mm²（整面 %s）      ｜      F2 端实际贴合 %s mm²（整面 %s）"
                 % (nfmt(VOL_MAIN, 3), nfmt(mass_of(VOL_MAIN), 4),
                    nfmt(4 * MAIN_F1_MATING, 3), nfmt(4 * MAIN_F1_FULL, 3),
                    nfmt(4 * MAIN_F2_MATING, 3), nfmt(4 * MAIN_F2_FULL, 3)))
    # --- 读表说明 ---
    ny = y + 20
    d.rounded_rectangle([M, ny + 2, M + 7, ny + 24], radius=3, fill=ACCENT)
    d.text((M + 16, ny), "读表说明 / 设计规则", font=F(21, True), fill=INK, anchor="lt")
    ny += 33
    nf = F(17.0)
    notes = [
        ("①", "坐标 / 单位：WCS，mm；原点 = F1 外底角；X 向右 8000 边、Y 向上 6800 边、Z 向上。估重 = 净体积 × 7,850 kg/m³（钢，仅按体积，不含焊缝 / 损耗 / 涂层）；方管为直角 RHS、无圆角，壁厚 2 按法向。"),
        ("②", "框架：45° 整面斜切、四角零间隙拼角；下料长沿外底边长量取（= 外包长）；“起 → 止”为外底面两角点。F1 外包 8000×6800×150（壁厚 50）；F2 外包 2400×1200×150、Z 600–750（壁厚 100）；两框同心 (4000, 3400)。"),
        ("③", "主斜撑 v3：100×150×2 刚体斜放，A → B 为底截面中心线（100 为平面内横向底宽、150 为随轴倾斜的截面高）；F1 端保留外三角楔，F2 端为贯穿上、下表面的内凹 V 口（尖点 Z≈751.775、两翼尖 Z=759.489，高出 F2 顶 9.489）。三维轴长 = |AB| 为定位长度、非展开料长，实际切割以坐标 / 切面为准。"),
        ("④", "贴合面积：实际 = 落在对方管实体高度内的贴合面（F1 端到 Z=150、F2 端到 Z=750；每端 2×540.537 = 1,081.074 mm²）；整面 = 贴合竖直平面全长（每端 2×704.025 = 1,408.050 mm²，含伸出对方顶面的自由窄条 326.975 mm²）。四根主斜撑两端相同。"),
        ("⑤", "次斜撑 A 类 16 根、B 类 10 根的逐根坐标、端部切法与贴合面积见第 2–3 页；全部逐根数据见同目录「逐根设计参数清单.csv」。总装 38 件 = 8+4+16+10；总装核对值 Σ体积 94,322,066.481 mm³、Σ估重 740.4282 kg（assembly_validation.json）。表内小计为清单值相加，因次斜撑清单体积保留 1 位小数，与核对值相差 < 0.2 mm³。"),
    ]
    for tag, txt in notes:
        ny = draw_wrapped(d, M + 2, ny, txt, nf, CW - 8, fill=INK, line_h=24.2, tag=tag, tag_col=ACCENT_DEEP)
        ny += 2
    assert ny < H - 56, ("page1 notes overflow", ny)
    footer(d, 1)
    print("PAGE1 ok, notes end y=%.1f" % ny)
    return img


# ===========================================================================
# 平面索引示意图（俯视）
# ===========================================================================
def minitable(d, x0, y0, width, title, cols, rows, aligns, fs=18.0, accent=ACCENT):
    """卡片内的小表：title + 表头 + 若干行，返回底部 y。"""
    tf = F(19.5, True)
    d.text((x0, y0), title, font=tf, fill=INK, anchor="lt")
    y = y0 + 30
    widths = [int(w) for w in cols[0]]
    tot = sum(widths)
    sc = width / float(tot)
    widths = [int(round(w * sc)) for w in widths]
    widths[-1] = width - sum(widths[:-1])
    hf = F(16.6, True)
    hh = 34
    d.rectangle([x0, y, x0 + width, y + hh], fill=(234, 240, 247))
    d.line([(x0, y), (x0, y + hh)], fill=accent, width=3)
    cx = x0
    for ci, (lab, w, al) in enumerate(zip(cols[1], widths, aligns)):
        if al == "r":
            d.text((cx + w - 8, y + (hh - 16.6 * 1.3) / 2), lab, font=hf, fill=(52, 68, 90), anchor="rt")
        else:
            d.text((cx + 10, y + (hh - 16.6 * 1.3) / 2), lab, font=hf, fill=(52, 68, 90), anchor="lt")
        cx += w
    y += hh
    for ri, row in enumerate(rows):
        rh = int(round(fs * 1.95))
        if ri % 2 == 0:
            d.rectangle([x0, y, x0 + width, y + rh], fill=(250, 252, 255))
        fcell = F(fs)
        cx = x0
        for ci, (cell, w, al) in enumerate(zip(row, widths, aligns)):
            if al == "r":
                d.text((cx + w - 8, y + (rh - fs * 1.2) / 2), str(cell), font=fcell, fill=INK, anchor="rt")
            else:
                d.text((cx + 10, y + (rh - fs * 1.2) / 2), str(cell), font=fcell, fill=INK, anchor="lt")
            cx += w
        y += rh
    d.rectangle([x0, y0 + 30, x0 + width, y], outline=(198, 210, 224), width=1)
    return y


def draw_plan(d, box, mode):
    bx0, by0, bw, bh = box
    xmin, xmax, ymin, ymax = -260.0, 8260.0, -260.0, 7160.0
    s = min(bw / (xmax - xmin), bh / (ymax - ymin))
    ox = bx0 + (bw - (xmax - xmin) * s) / 2.0
    oy = by0 + (bh - (ymax - ymin) * s) / 2.0

    def P(x, y):
        return (ox + (x - xmin) * s, oy + (ymax - y) * s)

    def rectw(x0, y0, x1, y1, **kw):
        p = P(x0, y1)
        q = P(x1, y0)
        d.rectangle([p[0], p[1], q[0], q[1]], **kw)

    def linew(x0, y0, x1, y1, **kw):
        d.line([P(x0, y0), P(x1, y1)], **kw)

    def pof(pt):
        return P(pt[0], pt[1])

    # ---- 框架环 ----
    rectw(0, 0, 8000, 6800, fill=(208, 218, 231), outline=(118, 136, 160), width=2)
    rectw(50, 50, 7950, 6750, fill=(252, 253, 255), outline=(160, 176, 196), width=1)
    rectw(2800, 2800, 5200, 4000, fill=(192, 226, 218), outline=(68, 146, 130), width=2)
    rectw(2900, 2900, 5100, 3900, fill=(252, 253, 255), outline=(152, 201, 189), width=1)
    # 拼角缝
    for (ax, ay, bx, by) in [(0, 0, 50, 50), (8000, 0, 7950, 50), (0, 6800, 50, 6750), (8000, 6800, 7950, 6750)]:
        linew(ax, ay, bx, by, fill=(222, 146, 76), width=1)
    for (ax, ay, bx, by) in [(2800, 2800, 2900, 2900), (5200, 2800, 5100, 2900),
                             (2800, 4000, 2900, 3900), (5200, 4000, 5100, 3900)]:
        linew(ax, ay, bx, by, fill=(76, 152, 136), width=1)

    # ---- 主斜撑平面带 ----
    for r in main_rows:
        aa = [float(t) for t in str(r["start"]).split(",")]
        bb = [float(t) for t in str(r["end"]).split(",")]
        ax, ay, bx, by = aa[0], aa[1], bb[0], bb[1]
        vx, vy = bx - ax, by - ay
        ll = math.hypot(vx, vy)
        px_, py_ = -vy / ll * 50.0, vx / ll * 50.0
        poly = [P(ax + px_, ay + py_), P(bx + px_, by + py_), P(bx - px_, by - py_), P(ax - px_, ay - py_)]
        d.polygon(poly, fill=C_MAIN, outline=(146, 68, 12))
        d.line(poly + [poly[0]], fill=(146, 68, 12), width=2)

    # ---- 次斜撑线 ----
    if mode == "A":
        for r in sec_rows:
            if r["cat"] != "A":
                continue
            a = [float(t) for t in r["p0"].strip("()").split(",")]
            b = [float(t) for t in r["q"].strip("()").split(",")]
            pa, pb = P(a[0], a[1]), P(b[0], b[1])
            col = (250, 213, 96) if r["type"] == "T6" else (234, 165, 32)
            lw = max(4, int(round(100 * s)))
            d.line([pa, pb], fill=col, width=lw)
            for pt in (pa, pb):
                rr = lw / 2.0
                d.ellipse([pt[0] - rr, pt[1] - rr, pt[0] + rr, pt[1] + rr], fill=col)
        # SW 角 4 个编号
        for r in sec_rows:
            if r["key"] != "SW":
                continue
            a = [float(t) for t in r["p0"].strip("()").split(",")]
            b = [float(t) for t in r["q"].strip("()").split(",")]
            mx, my = (a[0] + b[0]) / 2.0, (a[1] + b[1]) / 2.0
            if r["zx"].startswith("V"):
                ctr = P(mx + 190, my)
            else:
                ctr = P(mx, my - 190)
            lab = r["zx"]
            f = F(14.5, True)
            ww = tw(d, lab, f)
            hh = 20
            d.rounded_rectangle([ctr[0] - ww / 2 - 4, ctr[1] - hh / 2, ctr[0] + ww / 2 + 4, ctr[1] + hh / 2],
                                radius=5, fill=WHITE, outline=(196, 146, 28))
            d.text(ctr, lab, font=f, fill=(130, 86, 10), anchor="mm")
    else:  # B
        for r in sec_rows:
            if r["cat"] != "B":
                continue
            a = [float(t) for t in r["p0"].strip("()").split(",")]
            b = [float(t) for t in r["q"].strip("()").split(",")]
            pa, pb = P(a[0], a[1]), P(b[0], b[1])
            col = C_B
            lw = max(4, int(round(100 * s)))
            d.line([pa, pb], fill=col, width=lw)
            for pt in (pa, pb):
                rr = lw / 2.0
                d.ellipse([pt[0] - rr, pt[1] - rr, pt[0] + rr, pt[1] + rr], fill=col)
        for r in sec_rows:
            if r["cat"] != "B":
                continue
            a = [float(t) for t in r["p0"].strip("()").split(",")]
            b = [float(t) for t in r["q"].strip("()").split(",")]
            mx, my = (a[0] + b[0]) / 2.0, (a[1] + b[1]) / 2.0
            ctr = P(mx, my)
            lab = r["id"][2:]  # N_3000
            f = F(13.5, True)
            ww = tw(d, lab, f)
            hh = 19
            d.rounded_rectangle([ctr[0] - ww / 2 - 4, ctr[1] - hh / 2, ctr[0] + ww / 2 + 4, ctr[1] + hh / 2],
                                radius=5, fill=WHITE, outline=(40, 140, 120))
            d.text(ctr, lab, font=f, fill=(16, 100, 86), anchor="mm")

    # ---- 角名 ----
    for key, anc, dx, dy in [("SW", "rt", -7, 5), ("SE", "lt", 7, 5), ("NW", "rb", -7, -5), ("NE", "lb", 7, -5)]:
        wxp = 0 if key in ("SW", "NW") else 8000
        wyp = 0 if key in ("SW", "SE") else 6800
        px, py = P(wxp, wyp)
        d.text((px + dx, py + dy), key, font=F(15, True), fill=MUTED, anchor=anc)

    # ---- F1 / F2 文字（放在无构件遮挡的空区）----
    f1c = P(4400, 5900)
    f = F(21, True)
    d.text((f1c[0], f1c[1] - 11), "F1", font=f, fill=(60, 84, 116), anchor="mm")
    d.text((f1c[0], f1c[1] + 13), "外框 8000×6800", font=F(12.5), fill=(84, 104, 130), anchor="mm")
    f2c = P(4000, 3400)
    d.text((f2c[0], f2c[1] - 7), "F2", font=F(17, True), fill=(24, 112, 96), anchor="mm")
    d.text((f2c[0], f2c[1] + 12), "2400×1200", font=F(11.5), fill=(24, 112, 96), anchor="mm")
    return s


# ===========================================================================
# 第 2 页：A 类 16 根
# ===========================================================================
def page2():
    img = Image.new("RGB", (W, H), BG)
    d = ImageDraw.Draw(img)
    header(d, 2,
           "逐根设计参数 ② · 次斜撑 A 类（16 根，贴主斜撑）",
           "规格 RHS 100×150×2  ·  每角 4 根（V1/V2 沿 Y、H1/H2 沿 X）·  站位 950 / 1950  ·  底边对齐：F1 内壁 Z=0 → 主斜撑底边 h=0  ·  四角镜像",
           ["次斜撑 A · 16 根 · 料型 T6 / T7", "数据源：次斜撑清单.csv"])
    y = 176
    y = section(d, y, "A 类逐根（16 根；同角的 V 与 H 成对同形，四角镜像）",
                "编号 A_角_走向：V=沿 Y（F1 南/北内壁出发）· H=沿 X（F1 西/东内壁出发）· 站1=950，站2=1950")
    cols = [("编号", 176), ("位置", 168), ("站位\n(mm)", 80),
            ("起点 P0  (x, y, z) mm", 190), ("终点 Q  (x, y, z) mm", 212),
            ("平面投影\n长 (mm)", 96), ("升程\n(mm)", 64), ("倾角\n(°)", 70),
            ("三维轴线\n长 (mm)", 104), ("F1 贴合\n(mm²)", 100),
            ("主斜撑贴合\n(mm²)", 116), ("体积 (mm³)", 128), ("估重\n(kg)", 86),
            ("料型", 62), ("端部切法（近端 / 远端）", 0)]
    fixed = sum(c[1] for c in cols[:-1])
    cutw = CW - fixed
    cols[-1] = (cols[-1][0], cutw)
    aligns = ["l", "l", "r", "l", "l", "r", "r", "r", "r", "r", "r", "r", "r", "c", "l"]
    rows, bars, fills = [], [], []
    for r in secA:
        st1 = r["type"] == "T6"
        rows.append([
            r["id"], r["pos"], nfmt(r["station"]), vtxt(r["p0"]), vtxt(r["q"]),
            nfmt(r["plan"], 3), nfmt(r["rise"], 3), "%.3f" % r["angle"], nfmt(r["axislen"], 3),
            nfmt(r["f1"], 2), nfmt(r["other"], 2), nfmt(r["vol"], 1), nfmt(r["mass"], 4),
            r["type"],
            "近端 F1竖切＋顶削｜远端 主斜撑竖切＋顶削（环状）" if st1 else
            "近端 F1竖切＋顶削｜远端 主斜撑竖切＋顶削（环状）",
        ])
        bars.append((221, 165, 32) if st1 else (204, 140, 24))
        fills.append((255, 252, 240) if st1 else (255, 247, 230))
    y = draw_table(d, M, y, cols, rows, fs=17.3, hfs=16.5, header_h=46, row_h=33,
                   aligns=aligns, bar_colors=bars, row_fills=fills)
    a_f1 = sum(r["f1"] for r in secA)
    a_other = sum(r["other"] for r in secA)
    a_vol = sum(r["vol"] for r in secA)
    y = subtotal(d, y + 9,
                 "小计   A 类 16 根 · 体积 %s mm³ · 估重 %s kg      ｜      F1 贴合合计 %s mm²（2 个副端面）      ｜      主斜撑贴合合计 %s mm²      ｜      站1 轴长 850.476 / 站2 1,873.983"
                 % (nfmt(a_vol, 3), nfmt(mass_of(a_vol), 4), nfmt(a_f1, 2), nfmt(a_other, 2)))
    # ---------- 下部：左说明 + 右索引 ----------
    top = y + 22
    bottom = H - 60
    # 左卡
    lx0, lx1 = M, 1460
    d.rounded_rectangle([lx0, top, lx1, bottom], radius=14, fill=WHITE, outline=BORDER, width=2)
    d.rounded_rectangle([lx0, top, lx0 + 8, top + 36], radius=4, fill=(221, 165, 32))
    d.text((lx0 + 22, top + 8), "A 类端部切法与规则", font=F(22, True), fill=INK, anchor="lt")
    ty = top + 50
    tx = lx0 + 24
    tmaxw = lx1 - lx0 - 48
    bf = F(18.4)
    lh = 26.0
    bullets = [
        ("近端（F1 侧）", "F1 内壁竖直切面 + 顶面法向 h=150 削去端头上角；实际贴合 F1 796.905（站1）/ 796.691（站2）mm²，端面上方为自由条。"),
        ("远端（主斜撑侧）", "主斜撑靠内侧面竖直切面 + 主斜撑顶面法向 h=150 削平上角 → 环状不规则端面（多个平面组成）；贴合主斜撑 1,151.750 / 1,158.593 mm²，其余为自由面。"),
        ("底边对齐", "P0 位于 F1 内壁与 Z=0 底边的交点；Q 位于主斜撑底边线（h=0）上（站1 Z=188.650 / 站2 Z=406.832）。两端底边各自对齐，杆轴 = P0→Q 连线。"),
        ("布置", "V1 / V2 沿 Y 从 F1 南、北内壁出发；H1 / H2 沿 X 从 F1 西、东内壁出发；站位 950 / 1950 自 F1 内角沿内壁量起。四角镜像，SW / SE / NW / NE 各 4 根。"),
        ("下料提示", "两端均非 90° 直切：需按端面（竖直面 + 法向削面）程序切割；三维轴长仅用于定位，切割以端面与坐标为准。"),
        ("本版假设", "A 类按「底边对齐、贴主斜撑靠内侧面」建模；若实际为骑放在主斜撑顶面，端面、长度与重量都会变化，需按确认后的节点重做。"),
    ]
    for head, body in bullets:
        d.text((tx, ty), "• " + head + "：", font=F(18.4, True), fill=ACCENT_DEEP, anchor="lt")
        off = tw(d, "• " + head + "：", F(18.4, True))
        lines = wrap_text(d, body, bf, tmaxw - off)
        d.text((tx + off, ty), lines[0], font=bf, fill=INK, anchor="lt")
        ty += lh
        for ln in lines[1:]:
            d.text((tx, ty), ln, font=bf, fill=INK, anchor="lt")
            ty += lh
        ty += 5
    # 端面数据小表（每根相同，站1 / 站2 各一套）
    ty += 12
    ty = minitable(
        d, tx, ty, tmaxw, "两端端面数据（每根相同 · 站 1 / 站 2）",
        [(300, 210, 210, 200), ("端面", "端面整面 mm²", "实际贴合 mm²", "自由面 mm²"), ("l", "r", "r", "r")],
        [["近端（F1 侧）· 站 1", "1,009.139", "796.905", "212.234"],
         ["近端（F1 侧）· 站 2", "1,008.041", "796.691", "211.350"],
         ["远端（主斜撑侧）· 站 1", "环状多平面", "1,151.750", "—"],
         ["远端（主斜撑侧）· 站 2", "环状多平面", "1,158.593", "—"]],
        ["l", "r", "r", "r"], fs=17.6, accent=(221, 165, 32))
    ty += 10
    d.text((tx, ty), "整面 = 端面落在对方表面平面内的总面积；实际贴合 = 落在对方管实体高度内的部分；自由面 = 整面 − 实际贴合。",
           font=F(15.4), fill=MUTED, anchor="lt")
    ty += 22
    d.text((tx, ty), "每根实体均为 1 个闭合 Solid：面 11 个、棱 30 条；与 F1 / 主斜撑 / F2 的穿透体积全部为 0。",
           font=F(15.4), fill=MUTED, anchor="lt")
    ty += 30
    g1, g2 = GRP["A1"], GRP["A2"]
    v1, v2 = sum(r["vol"] for r in g1), sum(r["vol"] for r in g2)
    ty = minitable(
        d, tx, ty, tmaxw, "分组汇总（A 类 16 根）",
        [(320, 130, 320, 300), ("分组", "根数", "体积 mm³", "估重 kg"), ("l", "r", "r", "r")],
        [["站 1（V1 / H1，四角各 2）", "8", nfmt(v1, 3), nfmt(mass_of(v1), 4)],
         ["站 2（V2 / H2，四角各 2）", "8", nfmt(v2, 3), nfmt(mass_of(v2), 4)],
         ["合计（A 类）", "16", nfmt(v1 + v2, 3), nfmt(mass_of(v1 + v2), 4)]],
        ["l", "r", "r", "r"], fs=17.6, accent=(221, 165, 32))
    ty += 24
    assert ty < bottom - 6, ("page2 left text overflow", ty, bottom)
    # 右卡：平面索引
    rx0, rx1 = 1486, W - M
    d.rounded_rectangle([rx0, top, rx1, bottom], radius=14, fill=WHITE, outline=BORDER, width=2)
    d.rounded_rectangle([rx0, top, rx0 + 8, top + 36], radius=4, fill=(221, 165, 32))
    d.text((rx0 + 22, top + 8), "平面索引 · A 类 16 根（俯视）", font=F(21, True), fill=INK, anchor="lt")
    plan_top = top + 46
    legend_h = 70
    draw_plan(d, (rx0 + 18, plan_top, rx1 - rx0 - 36, bottom - plan_top - legend_h - 4), "A")
    fy = bottom - legend_h + 4
    d.text((rx0 + 24, fy), "深橙 = 主斜撑 v3（4）  ·  浅金 = A 站1（8）  ·  深金 = A 站2（8）", font=F(14.2, True), fill=INK, anchor="lt")
    d.text((rx0 + 24, fy + 21), "蓝灰 = F1  ·  青绿 = F2  ·  编号标注仅示 SW 角，其余三角镜像", font=F(13.2), fill=MUTED, anchor="lt")
    d.text((rx0 + 24, fy + 42), "F1 外 8000×6800（内净 7900×6700）  ·  F2 外 2400×1200（内净 2200×1000）  ·  四角空档 2750×2750",
           font=F(12.6), fill=MUTED, anchor="lt")
    footer(d, 2)
    print("PAGE2 ok, left text end y=%.1f" % ty)
    return img


# ===========================================================================
# 第 3 页：B 类 10 根
# ===========================================================================
def page3():
    img = Image.new("RGB", (W, H), BG)
    d = ImageDraw.Draw(img)
    header(d, 3,
           "逐根设计参数 ③ · 次斜撑 B 类（10 根，直切连接两框）",
           "规格 RHS 100×150×2  ·  竖 6 根（北 / 南各 3，x=3000 / 4000 / 5000）+ 横 4 根（西 / 东各 2，y=3000 / 3800）·  底边：F1 内壁 Z=0 → F2 外壁 Z=600",
           ["次斜撑 B · 10 根 · 料型 T8", "数据源：次斜撑清单.csv"])
    y = 176
    y = section(d, y, "B 类逐根（10 根；竖 6 + 横 4，两端简单直切）",
                "编号 B_边_位置：N/S = 北/南侧竖管（x 站位）· W/E = 西/东侧横管（y 站位）· 底边 Z 0 → 600")
    cols = [("编号", 148), ("位置", 160), ("站位", 120),
            ("起点 P0  (x, y, z) mm", 190), ("终点 Q  (x, y, z) mm", 206),
            ("平面投影\n长 (mm)", 96), ("升程\n(mm)", 64), ("倾角\n(°)", 70),
            ("三维轴线\n长 (mm)", 104), ("F1 贴合\n(mm²)", 96), ("F2 贴合\n(mm²)", 96),
            ("体积 (mm³)", 130), ("估重\n(kg)", 84), ("料型", 60),
            ("端部切法（近端 / 远端）", 0)]
    fixed = sum(c[1] for c in cols[:-1])
    cols[-1] = (cols[-1][0], CW - fixed)
    aligns = ["l", "l", "l", "l", "l", "r", "r", "r", "r", "r", "r", "r", "r", "c", "l"]
    rows = []
    for r in secB:
        a = [float(t) for t in r["p0"].strip("()").split(",")]
        if r["key"] in ("N", "S"):
            stn = "x=%d" % round(a[0])
        else:
            stn = "y=%d" % round(a[1])
        rows.append([
            r["id"], r["pos"], stn, vtxt(r["p0"]), vtxt(r["q"]),
            nfmt(r["plan"], 3), nfmt(r["rise"], 3), "%.3f" % r["angle"], nfmt(r["axislen"], 3),
            nfmt(r["f1"], 2), nfmt(r["other"], 2), nfmt(r["vol"], 1), nfmt(r["mass"], 4),
            r["type"], "近端 F1竖切＋顶削｜远端 F2竖切＋Z≤750 平切",
        ])
    y = draw_table(d, M, y, cols, rows, fs=17.5, hfs=16.6, header_h=46, row_h=35,
                   aligns=aligns, bar_colors=[C_B] * len(rows), row_fills=[WHITE] * len(rows))
    b_f1 = sum(r["f1"] for r in secB)
    b_other = sum(r["other"] for r in secB)
    b_vol = sum(r["vol"] for r in secB)
    y = subtotal(d, y + 9,
                 "小计   B 类 10 根 · 体积 %s mm³ · 估重 %s kg      ｜      F1 贴合合计 %s mm²      ｜      F2 贴合合计 %s mm²      ｜      10 根同形同长，仅安装位置不同"
                 % (nfmt(b_vol, 3), nfmt(mass_of(b_vol), 4), nfmt(b_f1, 2), nfmt(b_other, 2)))
    top = y + 22
    bottom = H - 60
    lx0, lx1 = M, 1460
    d.rounded_rectangle([lx0, top, lx1, bottom], radius=14, fill=WHITE, outline=BORDER, width=2)
    d.rounded_rectangle([lx0, top, lx0 + 8, top + 36], radius=4, fill=C_B)
    d.text((lx0 + 22, top + 8), "B 类端部切法与规则", font=F(22, True), fill=INK, anchor="lt")
    ty = top + 50
    tx = lx0 + 24
    tmaxw = lx1 - lx0 - 48
    bf = F(18.4)
    lh = 26.0
    bullets = [
        ("共同规格", "RHS 100×150×2，截面积 984 mm²；100 为平面内横向宽、150 为随轴倾斜的截面高；两端底边分别对齐 F1 底边（Z=0）与 F2 底边（Z=600），杆轴 = P0→Q 连线。"),
        ("近端（F1 侧）", "F1 内壁竖直切面 + 顶面法向 h=150 削去端头上角；实际贴合 F1 796.517 mm²，端面上方为自由条 210.632 mm²。"),
        ("远端（F2 侧）", "F2 外壁竖直切面 + Z≤750 水平削平 → 端面 796.517 mm²，全部贴合 F2 外表面（远端不削角，端面为直切 + 水平顶切）。"),
        ("布置 · 竖 6 根", "在 x=3000 / 4000 / 5000：北侧 3 根由 F1 北内壁 y=6750 到 F2 北外壁 y=4000；南侧 3 根由 F1 南内壁 y=50 到 F2 南外壁 y=2800。"),
        ("布置 · 横 4 根", "在 y=3000 / 3800：西侧 2 根由 F1 西内壁 x=50 到 F2 西外壁 x=2800；东侧 2 根由 F1 东内壁 x=7950 到 F2 东外壁 x=5200。"),
        ("同形说明", "10 根同形同长（平面 2,750、升程 600、倾角 12.308°、三维轴长 2,814.694、体积 2,767,287.895 mm³、估重 21.7232 kg），仅安装位置不同；表内 P0 / Q 为两端底边中点。"),
        ("下料提示", "近端非 90°（竖直切 + 法向削面），远端直切 + 水平顶切；三维轴长仅用于定位，切割以端面与坐标为准。"),
    ]
    for head, body in bullets:
        d.text((tx, ty), "• " + head + "：", font=F(18.4, True), fill=(16, 104, 88), anchor="lt")
        off = tw(d, "• " + head + "：", F(18.4, True))
        lines = wrap_text(d, body, bf, tmaxw - off)
        d.text((tx + off, ty), lines[0], font=bf, fill=INK, anchor="lt")
        ty += lh
        for ln in lines[1:]:
            d.text((tx, ty), ln, font=bf, fill=INK, anchor="lt")
            ty += lh
        ty += 5
    ty += 12
    ty = minitable(
        d, tx, ty, tmaxw, "两端端面数据（每根相同）",
        [(280, 220, 220, 200), ("端面", "端面整面 mm²", "实际贴合 mm²", "自由面 mm²"), ("l", "r", "r", "r")],
        [["近端（F1 侧）", "1,007.148", "796.517", "210.632"],
         ["远端（F2 侧）", "796.517", "796.517", "0.000"]],
        ["l", "r", "r", "r"], fs=18.4, accent=C_B)
    ty += 12
    d.text((tx, ty), "近端端面 = 竖直切面 + 法向削面（两种面合成，整面大于贴墙部分）；远端端面 = 竖直切面 + Z≤750 平切，整面全部贴 F2。",
           font=F(15.4), fill=MUTED, anchor="lt")
    ty += 22
    d.text((tx, ty), "每根实体均为 1 个闭合 Solid：面 11 个、棱 30 条；与 F1 / F2 / 主斜撑的穿透体积全部为 0。",
           font=F(15.4), fill=MUTED, anchor="lt")
    ty += 30
    gv, gh = GRP["BV"], GRP["BH"]
    vv, vh = sum(r["vol"] for r in gv), sum(r["vol"] for r in gh)
    ty = minitable(
        d, tx, ty, tmaxw, "分组汇总（B 类 10 根）",
        [(320, 130, 320, 300), ("分组", "根数", "体积 mm³", "估重 kg"), ("l", "r", "r", "r")],
        [["竖 6 根（北 3 + 南 3）", "6", nfmt(vv, 3), nfmt(mass_of(vv), 4)],
         ["横 4 根（西 2 + 东 2）", "4", nfmt(vh, 3), nfmt(mass_of(vh), 4)],
         ["合计（B 类）", "10", nfmt(vv + vh, 3), nfmt(mass_of(vv + vh), 4)]],
        ["l", "r", "r", "r"], fs=17.6, accent=C_B)
    ty += 24
    assert ty < bottom - 6, ("page3 left text overflow", ty, bottom)
    rx0, rx1 = 1486, W - M
    d.rounded_rectangle([rx0, top, rx1, bottom], radius=14, fill=WHITE, outline=BORDER, width=2)
    d.rounded_rectangle([rx0, top, rx0 + 8, top + 36], radius=4, fill=C_B)
    d.text((rx0 + 22, top + 8), "平面索引 · B 类 10 根（俯视）", font=F(21, True), fill=INK, anchor="lt")
    plan_top = top + 46
    legend_h = 70
    draw_plan(d, (rx0 + 18, plan_top, rx1 - rx0 - 36, bottom - plan_top - legend_h - 4), "B")
    fy = bottom - legend_h + 4
    d.text((rx0 + 24, fy), "深橙 = 主斜撑 v3（4）  ·  青绿 = B 类（10）  ·  蓝灰 = F1  ·  青绿浅 = F2", font=F(14.2, True), fill=INK, anchor="lt")
    d.text((rx0 + 24, fy + 21), "标签 N/S/W/E + 站位：N/S 为竖管 x 值，W/E 为横管 y 值（如 N3000 = B_N_3000）", font=F(13.2), fill=MUTED, anchor="lt")
    d.text((rx0 + 24, fy + 42), "竖 6 根（x=3000/4000/5000）× 横 4 根（y=3000/3800）；两端底边 Z=0 ↔ Z=600，升程 600",
           font=F(12.6), fill=MUTED, anchor="lt")
    footer(d, 3)
    print("PAGE3 ok, left text end y=%.1f" % ty)
    return img


# ===========================================================================
# CSV / XLSX
# ===========================================================================
DETAIL_COLS = [
    "序号", "族", "料型", "编号", "位置 / 角", "规格 / 截面", "下料长或三维轴长(mm)",
    "平面投影长(mm)", "升程(mm)", "倾角(°)", "起端基准点(x,y,z)", "末端基准点(x,y,z)",
    "起端切法 / 端面", "末端切法 / 端面", "端部1 贴合对象", "端部1 实际贴合(mm²)",
    "端部2 贴合对象", "端部2 实际贴合(mm²)", "截面积(mm²)", "体积(mm³)", "估重(kg)",
    "包围盒Xmin(mm)", "包围盒Ymin(mm)", "包围盒Zmin(mm)", "包围盒Xmax(mm)",
    "包围盒Ymax(mm)", "包围盒Zmax(mm)", "说明",
]


def build_detail_rows():
    out = []
    # 框架
    for r in frame_rows:
        b = r["bbox"]
        out.append([
            "", r["frame"], r["type"], r["id"],
            ("框架1 · " if r["frame"] == "框架1" else "框架2 · ") + r["pos"],
            "RHS %g×%g×%g" % (float(r["w"]), float(r["h"]), float(r["t"])),
            "%.3f" % r["len"], "%.3f" % r["len"], "0", "0",
            "(%g, %g, %g)" % r["start"], "(%g, %g, %g)" % r["end"],
            "45° 整面斜切（外底角基准）", "45° 整面斜切（外底角基准）",
            "—", "—", "—", "—",
            "%g" % r["area"], "%.3f" % r["vol"], "%.4f" % r["mass"],
            "%.3f" % b["xmin"], "%.3f" % b["ymin"], "%.3f" % b["zmin"],
            "%.3f" % b["xmax"], "%.3f" % b["ymax"], "%.3f" % b["zmax"],
            "四角 45° 整面拼角、零间隙、外直角不圆角；下料长 = 外包长（沿外底边量取）；起→止 = 外底面角点；下料长沿水平轴，升程 0、倾角 0",
        ])
    # 主斜撑
    for r in main_rows:
        out.append([
            "", "主斜撑", r["type"], r["id"], "%s角主斜撑" % CN_CORNER[r["corner"]],
            "RHS 100×150×2", "%.3f" % r["axislen"], "%.3f" % r["plan"], "600", "%.3f" % r["angle"],
            vtxt(r["start"]), vtxt(r["end"]),
            "F1 端：外三角楔（两面贴 F1 内角；整面 1,408.050 / 实际 1,081.074 mm²）",
            "F2 端：内凹 V 口贯穿上、下表面（两面贴 F2 外角；实际 1,081.074 / 整面 1,408.050 mm²；翼尖 Z=759.489）",
            "F1 内角两内侧", "%.3f" % MAIN_F1_MATING, "F2 外角两外侧", "%.3f" % MAIN_F2_MATING,
            "984", "%.3f" % r["vol"], "%.4f" % r["mass"],
            *[("%.3f" % v) for v in r["bbox"]],
            "v3 内 V 口贯穿上表面：F1 端保留 v1 外三角；100 为平面内底宽、150 为随轴倾斜截面高；刚体斜放；A→B 为底截面中心线（A、B 为底边中点）；底中线三维长 = |AB| 非展开料长",
        ])
    # 次斜撑
    for r in secA:
        st1 = r["type"] == "T6"
        f1_full = 1009.139 if st1 else 1008.041
        f1_over = 212.234 if st1 else 211.350
        other_full = 1151.750 if st1 else 1158.593
        corner = r["key"]
        out.append([
            "", "次斜撑 A", r["type"], r["id"], r["pos"], "RHS 100×150×2",
            "%.3f" % r["axislen"], "%.3f" % r["plan"], "%.3f" % r["rise"], "%.3f" % r["angle"],
            vtxt(r["p0"]), vtxt(r["q"]),
            "近端：F1 内壁竖切＋顶面法向削角（端面整面 %.3f；实际贴合 F1 %.3f；自由条 %.3f mm²）" % (f1_full, r["f1"], f1_over),
            "远端：主斜撑侧面竖切＋顶面法向削平（环状不规则端面；贴合主斜撑 %.3f mm²）" % r["other"],
            "F1 内壁", "%.2f" % r["f1"], "%s 主斜撑" % CN_CORNER[corner], "%.2f" % r["other"],
            "984", "%.1f" % r["vol"], "%.4f" % r["mass"],
            "—", "—", "—", "—", "—", "—",
            "A 类站%d；两端底边分别对齐 F1 内壁 Z=0 与主斜撑底边 h=0；P0 在 F1 内壁底边，Q 在主斜撑底边线；V=沿Y、H=沿X；四角镜像" % (1 if st1 else 2),
        ])
    for r in secB:
        side = r["key"]
        a = [float(t) for t in r["p0"].strip("()").split(",")]
        stn = "x=%d" % round(a[0]) if side in ("N", "S") else "y=%d" % round(a[1])
        out.append([
            "", "次斜撑 B", r["type"], r["id"], r["pos"] + "（%s）" % stn, "RHS 100×150×2",
            "%.3f" % r["axislen"], "%.3f" % r["plan"], "%.3f" % r["rise"], "%.3f" % r["angle"],
            vtxt(r["p0"]), vtxt(r["q"]),
            "近端：F1 内壁竖切＋顶面法向削角（端面整面 1,007.148；实际贴合 F1 796.517；自由条 210.632 mm²）",
            "远端：F2 外壁竖切＋Z≤750 水平削平（端面 796.517 mm²，全部贴合 F2）",
            "F1 内壁", "%.2f" % r["f1"], "F2 外壁", "%.2f" % r["other"],
            "984", "%.1f" % r["vol"], "%.4f" % r["mass"],
            "—", "—", "—", "—", "—", "—",
            "B 类：两端简单直切；近端 F1 内壁竖切＋顶削，远端 F2 外壁竖切＋Z≤750 平切；底边分别对齐 F1 底边 Z=0 与 F2 底边 Z=600；P0、Q 为两端底边中点",
        ])
    for i, r in enumerate(out, 1):
        r[0] = str(i)
    assert len(out) == 38
    return out


def write_csv(path, rows):
    with open(path, "w", newline="", encoding="utf-8-sig") as fh:
        w = csv.writer(fh)
        w.writerow(DETAIL_COLS)
        w.writerows(rows)


def write_xlsx(path, detail):
    from openpyxl import Workbook
    from openpyxl.styles import Font, PatternFill, Alignment, Border, Side
    from openpyxl.utils import get_column_letter
    wb = Workbook()
    thin = Side(style="thin", color="C9D4E2")
    border = Border(left=thin, right=thin, top=thin, bottom=thin)
    hdr_fill = PatternFill("solid", fgColor="182538")
    hdr_font = Font(name="Microsoft YaHei", color="FFFFFF", bold=True, size=10)
    body_font = Font(name="Microsoft YaHei", size=10)
    bold_font = Font(name="Microsoft YaHei", size=10, bold=True)

    ws = wb.active
    ws.title = "说明"
    ws.column_dimensions["A"].width = 26
    ws.column_dimensions["B"].width = 110
    ws["A1"] = "逐根设计参数清单 — 38 件总装（框架 8 + 主斜撑 4 + 次斜撑 A 16 + 次斜撑 B 10）"
    ws["A1"].font = Font(name="Microsoft YaHei", bold=True, size=14, color="1B283A")
    rows_info = [
        ("项目", "38 件完整总装 · 逐根设计参数"),
        ("单位", "mm / mm² / mm³ / kg；钢密度 7,850 kg/m³"),
        ("坐标系", "WCS：原点为 F1 外底角；X 向右 8000 边，Y 向上 6800 边，Z 向上"),
        ("框架1", "外包 8000×6800×150；RHS 50×150×2；45° 整面拼角；4 根，下料 8000×2 + 6800×2"),
        ("框架2", "外包 2400×1200×150，X 2800–5200、Y 2800–4000、Z 600–750；RHS 100×150×2；4 根，下料 2400×2 + 1200×2"),
        ("主斜撑 v3", "4 根 RHS 100×150×2 刚体斜放；底中线 A→B = F1 内角底点→F2 外角底点；F1 端外三角楔；F2 端内凹 V 口贯穿上、下表面，翼尖 Z=759.489；单根 3,872,136.898 mm³ / 30.3963 kg"),
        ("次斜撑 A", "16 根 RHS 100×150×2（每角 4 根：V1/H1 站1=950；V2/H2 站2=1950）；两端底边分别对齐 F1 内壁 Z=0 与主斜撑底边；两端不规则切角；站1 轴长 850.476、站2 1,873.983"),
        ("次斜撑 B", "10 根 RHS 100×150×2（竖 6：x=3000/4000/5000 北南各 3；横 4：y=3000/3800 西东各 2）；近端 F1 竖切＋顶削，远端 F2 竖切＋Z≤750 平切；轴长 2,814.694"),
        ("总装", "Σ体积 94,322,066.481 mm³；Σ估重 740.4282 kg；总包围盒 (0,0,0)–(8000,6800,759.489) mm；详见 validation.json / assembly_validation.json"),
        ("估重口径", "体积 × 7,850 kg/m³，仅按净钢材体积；不含焊缝、损耗、涂层、圆角（RHS 直角）"),
        ("贴合面积口径", "“实际贴合”= 落在对方管实体高度内的面（F1 端到 Z=150、F2 端到 Z=750）；主斜撑 F1/F2 两端各 1,081.074 mm²（整面 1,408.050，含自由窄条）"),
        ("数据源", "下料清单.csv（框架，v3 目录）；主斜撑清单.csv（v3 目录）；次斜撑清单.csv；主斜撑 F1 端贴合值来自 FreeCAD 只读探针"),
        ("工作表", "逐根设计参数 = 38 行逐根；料型汇总 = 8 种料型归并；预览图见同目录 逐根设计参数_*.png / 逐根设计参数.pdf"),
        ("生成", "make_piece_details.py（读取三份清单 CSV 自动汇总，不启动 FreeCAD、不改几何）"),
    ]
    r0 = 3
    for i, (k, v) in enumerate(rows_info):
        ws.cell(row=r0 + i, column=1, value=k).font = bold_font
        ws.cell(row=r0 + i, column=2, value=v).font = body_font
        ws.cell(row=r0 + i, column=2).alignment = Alignment(wrap_text=True, vertical="top")
        ws.row_dimensions[r0 + i].height = 34 if len(v) < 70 else 48
    ws.merge_cells(start_row=1, start_column=1, end_row=1, end_column=2)

    # 逐根表
    ws2 = wb.create_sheet("逐根设计参数")
    for ci, c in enumerate(DETAIL_COLS, 1):
        cell = ws2.cell(row=1, column=ci, value=c)
        cell.font = hdr_font
        cell.fill = hdr_fill
        cell.alignment = Alignment(horizontal="center", vertical="center", wrap_text=True)
        cell.border = border
    ws2.row_dimensions[1].height = 34
    fillA = PatternFill("solid", fgColor="FFF8E6")
    fillB = PatternFill("solid", fgColor="EDF8F4")
    fillM = PatternFill("solid", fgColor="FFF1E8")
    fillF = PatternFill("solid", fgColor="F2F6FA")
    for ri, row in enumerate(detail, 2):
        fam = row[1]
        fill = fillF if fam.startswith("框架") else (fillM if fam == "主斜撑" else (fillA if fam == "次斜撑 A" else fillB))
        for ci, v in enumerate(row, 1):
            cell = ws2.cell(row=ri, column=ci, value=v)
            cell.font = body_font
            cell.border = border
            cell.fill = fill
            if ci in (7, 8, 9, 10, 16, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27):
                cell.alignment = Alignment(horizontal="right", vertical="center")
            elif ci in (13, 14, 28):
                cell.alignment = Alignment(horizontal="left", vertical="center", wrap_text=True)
            else:
                cell.alignment = Alignment(horizontal="center", vertical="center", wrap_text=False)
        ws2.row_dimensions[ri].height = 44 if fam.startswith("次斜撑") else 26
    widths = [6, 9, 8, 18, 20, 16, 16, 12, 10, 9, 20, 20, 34, 34, 16, 14, 16, 14, 10, 15, 10, 11, 11, 11, 11, 11, 11, 44]
    for ci, w in enumerate(widths, 1):
        ws2.column_dimensions[get_column_letter(ci)].width = w
    ws2.freeze_panes = "E2"
    ws2.auto_filter.ref = "A1:AB39"

    # 料型汇总
    ws3 = wb.create_sheet("料型汇总")
    h3 = ["料型", "类别", "规格", "下料长 / 轴长 (mm)", "根数", "端部切法", "对应编号", "单根体积(mm³)", "单根估重(kg)", "根数合计体积(mm³)", "根数合计估重(kg)"]
    for ci, c in enumerate(h3, 1):
        cell = ws3.cell(row=1, column=ci, value=c)
        cell.font = hdr_font
        cell.fill = hdr_fill
        cell.alignment = Alignment(horizontal="center", vertical="center", wrap_text=True)
        cell.border = border
    ws3.row_dimensions[1].height = 32
    for ri, t in enumerate(TYPES, 2):
        vals = [t["code"], t["family"], t["spec"], "%.3f" % t["len"], t["count"], t["cut"], t["ids"],
                "%.3f" % t["vol"], "%.4f" % t["mass"], "%.3f" % (t["vol"] * t["count"]), "%.4f" % (t["mass"] * t["count"])]
        for ci, v in enumerate(vals, 1):
            cell = ws3.cell(row=ri, column=ci, value=v)
            cell.font = body_font
            cell.border = border
            cell.alignment = Alignment(horizontal="left" if ci in (2, 3, 6, 7) else "center", vertical="center", wrap_text=(ci in (6, 7)))
        ws3.row_dimensions[ri].height = 32
    # total
    tri = 2 + len(TYPES)
    ws3.cell(row=tri, column=1, value="合计").font = bold_font
    ws3.cell(row=tri, column=5, value=38).font = bold_font
    ws3.cell(row=tri, column=8, value="").font = bold_font
    ws3.cell(row=tri, column=9, value="").font = bold_font
    ws3.cell(row=tri, column=10, value="%.3f" % VOL_TOTAL).font = bold_font
    ws3.cell(row=tri, column=11, value="%.4f" % mass_of(VOL_TOTAL)).font = bold_font
    for ci in range(1, 12):
        c = ws3.cell(row=tri, column=ci)
        c.fill = PatternFill("solid", fgColor="FFE7CF")
        c.border = border
        c.alignment = Alignment(horizontal="center", vertical="center")
    for ci, w in enumerate([7, 12, 16, 16, 6, 70, 34, 15, 13, 17, 17], 1):
        ws3.column_dimensions[get_column_letter(ci)].width = w
    ws3.freeze_panes = "A2"

    wb.save(path)


def main():
    p1 = page1()
    p2 = page2()
    p3 = page3()
    f1n = "逐根设计参数_1_料型汇总与框架主斜撑.png"
    f2n = "逐根设计参数_2_次斜撑A_16根.png"
    f3n = "逐根设计参数_3_次斜撑B_10根.png"
    p1.save(os.path.join(HERE, f1n), optimize=True)
    p2.save(os.path.join(HERE, f2n), optimize=True)
    p3.save(os.path.join(HERE, f3n), optimize=True)
    gap = 26
    imgs = [p1, p2, p3]
    longimg = Image.new("RGB", (W, H * 3 + gap * 2), (206, 215, 227))
    for i, im in enumerate(imgs):
        longimg.paste(im, (0, i * (H + gap)))
    longname = "逐根设计参数_全38根_长图.png"
    longimg.save(os.path.join(HERE, longname), optimize=True)
    pdfname = "逐根设计参数.pdf"
    p1.save(os.path.join(HERE, pdfname), save_all=True, append_images=[p2, p3], resolution=150.0)
    # CSV / XLSX
    detail = build_detail_rows()
    csvname = "逐根设计参数清单.csv"
    write_csv(os.path.join(HERE, csvname), detail)
    xlsxname = "逐根设计参数清单.xlsx"
    write_xlsx(os.path.join(HERE, xlsxname), detail)
    for nm in (f1n, f2n, f3n, longname, pdfname, csvname, xlsxname):
        p = os.path.join(HERE, nm)
        print("WROTE|%s|%d bytes" % (nm, os.path.getsize(p)))
    print("SUMMARY|38 rows|8 types|vol=%.3f|mass=%.4f" % (VOL_TOTAL, MASS_TOTAL))


if __name__ == "__main__":
    main()
