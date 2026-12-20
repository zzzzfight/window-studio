# -*- coding: utf-8 -*-
r"""make_preview.py — 38 件完整总装预览图（1920×1400，预览图.png）。
只依赖 numpy+Pillow，读各 STL 着色叠加，不启动 FreeCAD。
"""
import os, struct, math, json
import numpy as np
from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)   # 工程根 = 本目录上一级
OUT = os.path.join(HERE, "预览图.png")
VAL = json.load(open(os.path.join(HERE, "assembly_validation.json"), encoding="utf-8"))
SEC_DIR = os.path.join(ROOT, "frame-step3-secondary")
V3_DIR = os.path.join(ROOT, "frame-step3-main-braces-v3")
V3_ASM = os.path.join(ROOT, "frame-step3-complete-assembly-v3")

FONT_REG = r"C:\Windows\Fonts\msyh.ttc"
FONT_BOLD = r"C:\Windows\Fonts\msyhbd.ttc"

INK = (27, 40, 58)
MUTED = (91, 108, 128)
BG = (241, 245, 250)
CARD = (255, 255, 255)
BORDER = (208, 218, 231)
ACCENT = (239, 139, 52)
ACCENT_DEEP = (167, 82, 17)
GOLD = (214, 148, 18)
GREEN = (20, 126, 80)
TEAL = (18, 120, 102)
STEEL = (70, 96, 130)


def font(size, bold=False):
    return ImageFont.truetype(FONT_BOLD if bold else FONT_REG, int(round(size)))


def load_stl(path):
    data = open(path, "rb").read()
    n = struct.unpack_from("<I", data, 80)[0]
    dt = np.dtype([("normal", "<f4", (3,)), ("v", "<f4", (3, 3)), ("attr", "<u2")])
    arr = np.frombuffer(data, dtype=dt, count=n, offset=84)
    assert len(arr) == n
    return arr["v"].astype(np.float64)


def tri_normals(verts):
    e1 = verts[:, 1] - verts[:, 0]
    e2 = verts[:, 2] - verts[:, 0]
    nrm = np.cross(e1, e2)
    return nrm / np.linalg.norm(nrm, axis=1, keepdims=True)


def shade_colors(verts, base):
    n = tri_normals(verts)
    light = np.array([0.45, -0.45, 0.77])
    light = light / np.linalg.norm(light)
    diff = np.clip(n @ light, 0.0, None)
    s = 0.60 + 0.46 * diff
    c = np.clip(np.asarray(base, float)[None, :] * s[:, None], 0, 255).astype(np.uint8)
    return c


def render_scene(verts, cols, view, size, bg=(252, 253, 255), margin=10, ss=2):
    W, H = size
    Ws, Hs = W * ss, H * ss
    v = np.asarray(view, float)
    v = v / np.linalg.norm(v)
    right = np.cross([0.0, 0.0, 1.0], v)
    right = right / np.linalg.norm(right)
    up = np.cross(v, right)
    n = len(verts)
    gx = verts @ right
    gy = verts @ up
    gz = verts @ v
    minx, maxx = gx.min(), gx.max()
    miny, maxy = gy.min(), gy.max()
    m = margin * ss
    scale = min((Ws - 2 * m) / (maxx - minx), (Hs - 2 * m) / (maxy - miny))
    offx = Ws / 2.0 - 0.5 * (minx + maxx) * scale
    offy = Hs / 2.0 + 0.5 * (miny + maxy) * scale
    px = gx * scale + offx
    py = -gy * scale + offy
    zbuf = np.full((Hs, Ws), -1e30, np.float32)
    img = np.empty((Hs, Ws, 3), np.uint8)
    img[:] = bg
    for i in range(n):
        x0, x1, x2 = px[i]
        y0, y1, y2 = py[i]
        z0, z1, z2 = gz[i]
        ix0 = max(0, int(math.floor(min(x0, x1, x2))))
        ix1 = min(Ws - 1, int(math.ceil(max(x0, x1, x2))))
        iy0 = max(0, int(math.floor(min(y0, y1, y2))))
        iy1 = min(Hs - 1, int(math.ceil(max(y0, y1, y2))))
        if ix1 < ix0 or iy1 < iy0:
            continue
        den = (y1 - y2) * (x0 - x2) + (x2 - x1) * (y0 - y2)
        if abs(den) < 1e-12:
            continue
        xs = np.arange(ix0, ix1 + 1, dtype=np.float32) + 0.5
        ys = np.arange(iy0, iy1 + 1, dtype=np.float32) + 0.5
        X, Y = np.meshgrid(xs, ys)
        a = ((y1 - y2) * (X - x2) + (x2 - x1) * (Y - y2)) / den
        b = ((y2 - y0) * (X - x2) + (x0 - x2) * (Y - y2)) / den
        c = 1.0 - a - b
        mask = (a >= -1e-5) & (b >= -1e-5) & (c >= -1e-5)
        if not mask.any():
            continue
        z = a * z0 + b * z1 + c * z2
        zsub = zbuf[iy0:iy1 + 1, ix0:ix1 + 1]
        better = mask & (z > zsub)
        if not better.any():
            continue
        zsub[better] = z[better]
        sub = img[iy0:iy1 + 1, ix0:ix1 + 1]
        sub[better] = cols[i]

    out_img = Image.fromarray(img).resize((W, H), Image.LANCZOS)

    def project(points):
        P = np.asarray(points, float).reshape(-1, 3)
        fx = (P @ right) * (scale / ss) + offx / ss
        fy = -(P @ up) * (scale / ss) + offy / ss
        return list(zip(fx.tolist(), fy.tolist()))

    return out_img, project


def card(draw, box, radius=18, fill=CARD, outline=BORDER):
    draw.rounded_rectangle(box, radius=radius, fill=fill, outline=outline, width=1)


def text(draw, xy, s, size=22, bold=False, fill=INK, anchor="la"):
    draw.text(xy, s, font=font(size, bold), fill=fill, anchor=anchor)


def fit_font(draw, s, size, max_width, bold=False):
    for sz in range(int(size), 9, -1):
        if draw.textlength(s, font=font(sz, bold)) <= max_width:
            return font(sz, bold)
    raise AssertionError(("text too wide", s, max_width))


def arrowhead(draw, tip, ux, uy, size=11, half=4.5, fill=INK):
    bx = tip[0] - ux * size
    by = tip[1] - uy * size
    px_, py_ = -uy, ux
    draw.polygon([tip, (bx + px_ * half, by + py_ * half), (bx - px_ * half, by - py_ * half)], fill=fill)


def dim_line(draw, p1, p2, label, fnt, color=INK, offset_text=(0, 0), tick=7):
    x1, y1 = p1
    x2, y2 = p2
    draw.line([p1, p2], fill=color, width=2)
    dx, dy = x2 - x1, y2 - y1
    L = math.hypot(dx, dy)
    ux, uy = dx / L, dy / L
    arrowhead(draw, p1, -ux, -uy, fill=color)
    arrowhead(draw, p2, ux, uy, fill=color)
    for (qx, qy) in ((x1, y1), (x2, y2)):
        draw.line([(qx - tick, qy + tick), (qx + tick, qy - tick)], fill=color, width=1)
    cx, cy = (x1 + x2) / 2 + offset_text[0], (y1 + y2) / 2 + offset_text[1]
    draw.text((cx, cy), label, font=fnt, fill=color, anchor="mm")


# ---------------------------------------------------------------------------
# data
# ---------------------------------------------------------------------------
frm = load_stl(os.path.join(V3_ASM, "框架1_框架2_按第三步布置.stl"))
fr_c = frm.mean(axis=1)
f1 = frm[fr_c[:, 2] < 300]
f2 = frm[fr_c[:, 2] >= 300]
main = load_stl(os.path.join(V3_DIR, "四根主斜撑_内V口贯穿上表面_100x150x2.stl"))
a = load_stl(os.path.join(SEC_DIR, "次斜撑_A_16根_100x150x2.stl"))
b = load_stl(os.path.join(SEC_DIR, "次斜撑_B_10根_100x150x2.stl"))
print("tris F1=%d F2=%d main=%d A=%d B=%d" % (len(f1), len(f2), len(main), len(a), len(b)))
assert (len(f1), len(f2), len(main), len(a), len(b)) == (128, 128, 192, 640, 400)

BASE = {"F1": (150, 170, 194), "F2": (112, 180, 168), "main": (234, 124, 38), "A": (247, 195, 72), "B": (40, 140, 120)}
parts = [("F1", f1), ("F2", f2), ("main", main), ("A", a), ("B", b)]
ALLV = np.concatenate([p[1] for p in parts], axis=0)
ALLC = np.concatenate([shade_colors(p[1], BASE[p[0]]) for p in parts], axis=0)

# ---------------------------------------------------------------------------
# image + header
# ---------------------------------------------------------------------------
W, H = 1920, 1400
img = Image.new("RGB", (W, H), BG)
draw = ImageDraw.Draw(img)

text(draw, (40, 26), "第三步 · 完整总装 38 件", 42, True, INK)
sub = "框架1（4）+ 框架2（4）+ 四根主斜撑（4）+ 次斜撑 A（16）+ 次斜撑 B（10）· 方管 100×150×2（框架1 为 50×150×2）· 单位 mm"
fs = fit_font(draw, sub, 19, 1260)
draw.text((40, 86), sub, font=fs, fill=MUTED)
# badges
bx1, bx2 = 1440, 1640
for (x, s, fill, bgc) in ((1640, "38 件 · 5 组", INK, (232, 238, 246)), (1440, "总装校验 50/50", GREEN, (224, 244, 234))):
    fnt = font(20, True)
    tw = draw.textlength(s, font=fnt)
    draw.rounded_rectangle((x, 34, x + tw + 36, 76), radius=21, fill=bgc)
    draw.text((x + 18, 55), s, font=fnt, fill=fill, anchor="lm")
draw.line([(40, 120), (1880, 120)], fill=BORDER, width=1)

# ---------------------------------------------------------------------------
# card 1 : axonometric (40,138)-(1184,914)
# ---------------------------------------------------------------------------
card(draw, (40, 138, 1184, 914))
text(draw, (66, 154), "① 轴测总装（38 件同屏）", 25, True, INK)
iso_img, _ = render_scene(ALLV, ALLC, (0.46, -0.62, 0.66), (1100, 620), bg=(255, 255, 255), margin=8, ss=2)
img.paste(iso_img, (62, 196))
draw.rectangle((62, 196, 62 + 1100, 196 + 620), outline=(236, 240, 246), width=1)
# legend
lx = 70
ly = 838
items = [("F1", "框架1 · 4 件"), ("F2", "框架2 · 4 件"), ("main", "主斜撑 · 4 根"), ("A", "次斜撑 A · 16 根"), ("B", "次斜撑 B · 10 根")]
for key, label in items:
    draw.rounded_rectangle((lx, ly, lx + 18, ly + 18), radius=4, fill=BASE[key])
    draw.text((lx + 26, ly + 9), label, font=font(18), fill=INK, anchor="lm")
    lx += int(draw.textlength(label, font=font(18))) + 68
text(draw, (70, 878), "视角：从东南上方俯看（+X/−Y/+Z）。固定框架与四根主斜撑沿用 v3 几何，本次新增 26 根次斜撑。", 16, False, MUTED)

# ---------------------------------------------------------------------------
# card 2 : plan (1204,138)-(1898,914)
# ---------------------------------------------------------------------------
card(draw, (1204, 138, 1898, 914))
text(draw, (1228, 154), "② 俯视布置（XY 平面）", 25, True, INK)
plan_img, pj = render_scene(ALLV, ALLC, (0.0, -0.001, 1.0), (652, 520), bg=(255, 255, 255), margin=6, ss=2)
PX, PY = 1228, 200
img.paste(plan_img, (PX, PY))
draw.rectangle((PX, PY, PX + 652, PY + 520), outline=(236, 240, 246), width=1)
# find plan corners in pixel space by projecting known XY points
def to_px(x, y):
    p = pj([(x, y, 0.0)])[0]
    return (PX + p[0], PY + p[1])

# dims: top 8000, left 6800
pL = to_px(0, 6800); pR = to_px(8000, 6800)
dim_line(draw, pL, pR, "8000", font(17, True), color=INK, offset_text=(0, -20))
pL = to_px(0, 0); pR = to_px(0, 6800)
dim_line(draw, pL, pR, "", font(17, True), color=INK)
mx, my = (pL[0] + pR[0]) / 2, (pL[1] + pR[1]) / 2
tmp = Image.new("RGBA", (60, 28), (0, 0, 0, 0))
ImageDraw.Draw(tmp).text((4, 2), "6800", font=font(17, True), fill=INK)
tmp = tmp.rotate(90, expand=True)
img.paste(tmp, (int(mx - 46), int(my - tmp.height / 2)), tmp)

# captions
cy = 738
text(draw, (1228, cy), "金色 A 类（16 根）：每角 4 根，两条邻边各 2 个站位 950 / 1950 mm", 16, True, (150, 100, 8))
text(draw, (1228, cy + 27), "青绿 B 类（10 根）：南/北各 3 根 x=3000/4000/5000；西/东各 2 根 y=3000/3800", 16, True, TEAL)
text(draw, (1228, cy + 57), "F1 8000×6800、F2 2400×1200 同心居中（F2 外缘 X 2800–5200，Y 2800–4000）", 15, False, MUTED)
text(draw, (1228, cy + 80), "四根主斜撑（橙）：SW/SE/NW/NE 四角对角线，底边 F1 内角 Z=0 → F2 外角 Z=600", 15, False, MUTED)

# ---------------------------------------------------------------------------
# card 3 : rules (40,934)-(940,1364)
# ---------------------------------------------------------------------------
card(draw, (40, 934, 940, 1364))
text(draw, (64, 948), "③ 次斜撑规则（26 根 · RHS 100×150×2 · 截面积 984 mm²）", 22, True, INK)
y = 992
draw.rounded_rectangle((64, y, 70, y + 130), radius=3, fill=(247, 195, 72))
text(draw, (82, y - 2), "A 类 · 16 根：F1 内壁 → 四根主斜撑近侧面（每角 V1/V2 沿 Y、H1/H2 沿 X）", 17, True, (130, 88, 8))
linesA = [
    "P0：F1 内壁底边（底截面中心 Z=0），各距角点 950 / 1950 mm；Q：主斜撑侧面 w=±50 的底边线上",
    "Q 的 Z=188.650 / 406.832；平面投影 829.289 / 1829.289；升程 188.650 / 406.832；倾角 12.816° / 12.538°",
    "三维轴线长 850.476 / 1873.983；远端=主斜撑侧面竖切 + 顶面 h≤150 削平（不规则环状端面贴主斜撑侧面）",
    "近端=F1 内壁竖切；端面顶部自然高出 F1 顶约 3.5 mm（约 212 mm² 自由条），保留（同主斜撑 F1 端做法）",
]
for ln in linesA:
    f = fit_font(draw, ln, 15.2, 846)
    draw.text((82, y + 27 + linesA.index(ln) * 23), ln, font=f, fill=INK)
y2 = y + 27 + len(linesA) * 23 + 16
draw.rounded_rectangle((64, y2, 70, y2 + 130), radius=3, fill=(40, 140, 120))
text(draw, (82, y2 - 2), "B 类 · 10 根：F1 内壁 → F2 外壁（竖 6 根 + 横 4 根）", 17, True, TEAL)
linesB = [
    "竖 6 根：x=3000 / 4000 / 5000，F1 南、北内壁 → F2 南、北外壁；横 4 根：y=3000 / 3800，西、东内壁 → 东、西外壁",
    "P0 Z=0 → Q Z=600；平面投影 2750；升程 600；倾角 12.308°；三维轴线长 2814.694；两端竖直平面截断",
    "F2 端 z≤750 切平；F1 端同样自然高出 F1 顶约 3.5 mm（约 211 mm² 自由条）保留；两端端面中心对齐底边基准",
]
for i, ln in enumerate(linesB):
    f = fit_font(draw, ln, 15.2, 846)
    draw.text((82, y2 + 27 + i * 23), ln, font=f, fill=INK)

# ---------------------------------------------------------------------------
# card 4 : numbers (960,934)-(1898,1364)
# ---------------------------------------------------------------------------
card(draw, (960, 934, 1898, 1364))
text(draw, (984, 948), "④ 数量 · 体积 · 重量 · 校验", 22, True, INK)
V = VAL["volumes_mm3"]; M = VAL["masses_kg"]
rows = [
    ("框架1 · F1", "4", "23,049,600.0", "180.94"),
    ("框架2 · F2", "4", "6,691,200.0", "52.53"),
    ("主斜撑（v3）", "4", "15,488,547.6", "121.59"),
    ("次斜撑 A", "16", "21,419,839.9", "168.15"),
    ("次斜撑 B", "10", "27,672,878.9", "217.23"),
    ("合计（38 件）", "38", "94,322,066.5", "740.43"),
]
X_NM, X_N, X_V, X_M = 988, 1310, 1556, 1822
text(draw, (X_NM, 986), "分组", 13, True, MUTED)
text(draw, (X_N, 986), "根数", 13, True, MUTED, anchor="ra")
text(draw, (X_V, 986), "体积（mm³）", 13, True, MUTED, anchor="ra")
text(draw, (X_M, 986), "估重（kg）", 13, True, MUTED, anchor="ra")
ty = 1010
for i, (nm, n, v, m) in enumerate(rows):
    yy = ty + i * 26
    bold = i == len(rows) - 1
    if bold:
        draw.rounded_rectangle((976, yy - 3, 1874, yy + 22), radius=8, fill=(232, 242, 253))
    text(draw, (X_NM, yy), nm, 16, bold, INK)
    text(draw, (X_N, yy), n, 16, bold, INK, anchor="ra")
    text(draw, (X_V, yy), v, 16, bold, INK, anchor="ra")
    text(draw, (X_M, yy), m, 16, bold, INK, anchor="ra")
yy = 1188
draw.line([(984, yy - 6), (1876, yy - 6)], fill=BORDER, width=1)
text(draw, (984, yy), "校验：50 / 50 通过 · 38 个有效闭合单实体 · 两两无重叠（bbox 相交 84 对全部布尔核对，最大 0.0 mm³）", 14.6, True, GREEN)
text(draw, (984, yy + 23), "STEP 回读：38 实体，体积 94,322,066.48 mm³（与 B-rep 一致）；FCStd 重开 38 件、5 组 4/4/4/16/10 保留", 14.2, False, INK)
text(draw, (984, yy + 46), "整体包围盒 (0,0,0)–(8000,6800,759.489)；Z 上界 759.489 来自 v3 主斜撑上端翼尖，其余件 ≤750", 14.2, False, INK)
# boundary notes
draw.rounded_rectangle((976, 1252, 1876, 1360), radius=10, fill=(255, 248, 238), outline=(248, 222, 190), width=1)
text(draw, (990, 1257), "边界与待确认", 14, True, ACCENT_DEEP)
notes = [
    "• 26 根次斜撑为按平面示意图“直方管 + 竖直平面切角”的 v1 概念几何：端面贴合处仅几何接触，未建焊缝/坡口/焊脚、连接板或圆角。",
    "• A 类两端“底边对齐”：下端落在 F1 内壁底边，远端落在主斜撑底边线（不是立放骑在主斜撑顶面）；若实际为立放在主斜撑顶面需重做。",
    "• B 类位置、A 类站位（950 / 1950）均按图读取；B 的 y=3000 / 3800、x=3000 / 4000 / 5000 为设计取整值，可调整。",
    "• 估重按体积×7850 kg/m³，未计损耗、焊缝、涂层；全部为精确 B-rep 实体，STL 仅用于本预览。",
]
for i, ln in enumerate(notes):
    f = fit_font(draw, ln, 13.4, 870)
    draw.text((988, 1280 + i * 19), ln, font=f, fill=(95, 74, 48))

# footer
draw.line([(40, 1376), (1880, 1376)], fill=BORDER, width=1)
text(draw, (40, 1380), "frame-step3-complete-assembly-38\\完整总装_38件_框架1_框架2_四主斜撑_16A_10B.FCStd / .step", 13, False, MUTED)
text(draw, (1880, 1380), "FCStd｜STEP｜STL｜预览图｜总装说明.md", 13, False, MUTED, anchor="ra")

img.save(OUT, "PNG", optimize=True)
print("saved", OUT, os.path.getsize(OUT))
