# -*- coding: utf-8 -*-
r"""第四步（四根实心立柱 200×200）说明图：轴测 / 俯视 / 立面 / 参数校验。
只读 validation.json 与 立柱清单.csv，不启动 FreeCAD。
"""
import csv
import json
import math
import os

from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
FONT = r"C:\Windows\Fonts\msyh.ttc"
FONTB = r"C:\Windows\Fonts\msyhbd.ttc"

W, H = 1920, 1400
BG = (238, 242, 247)
CARD = (255, 255, 255)
INK = (26, 36, 50)
MUTED = (106, 120, 138)
GRID = (203, 213, 226)
STEEL = (96, 118, 146)
STEEL_L = (198, 210, 224)
AMBER = (206, 138, 30)
AMBER_D = (150, 96, 14)
PURP = (110, 110, 196)
TEAL = (30, 128, 104)
RED = (192, 58, 34)
GREEN = (28, 132, 96)

VAL = json.load(open(os.path.join(HERE, "validation.json"), encoding="utf-8"))
assert VAL["ok"], "validation.json 未通过"
ROWS = list(csv.reader(open(os.path.join(HERE, "立柱清单.csv"), encoding="utf-8-sig")))
DATA = [r for r in ROWS[1:] if r and r[0] in ("SW", "SE", "NW", "NE")]
assert len(DATA) == 4
COLS = VAL["columns"]
N_CHECKS = VAL["checks_total"]
VOL = VAL["totals"]["volume_mm3"]
MASS = VAL["totals"]["mass_kg"]
D_F1 = VAL["distances"]["to_frame1_mm"]
D_ASM = VAL["distances"]["to_assembly_min_mm"]
DEPTH = VAL["design"]["depth_down_mm"]
BB = VAL["totals"]["overall_bbox_mm"]
F1X, F1Y, F1Z = 8000.0, 6800.0, 150.0
RECT = VAL["design"]["layout_rect_mm"]
RX0, RY0, RX1, RY1 = RECT["x_min"], RECT["y_min"], RECT["x_max"], RECT["y_max"]

img = Image.new("RGB", (W, H), BG)
d = ImageDraw.Draw(img)


def F(sz, bold=False):
    return ImageFont.truetype(FONTB if bold else FONT, int(round(sz)))


def card(box, title=None, sub=None):
    d.rounded_rectangle(box, radius=18, fill=CARD, outline=GRID, width=2)
    if title:
        d.text((box[0] + 26, box[1] + 16), title, font=F(30, True), fill=INK)
    if sub:
        d.text((box[0] + 26, box[1] + 56), sub, font=F(19), fill=MUTED)


def arrowhead(p, ang, size=8, color=STEEL):
    x, y = p
    d.polygon([(x, y),
               (x - size * math.cos(ang - 0.42), y - size * math.sin(ang - 0.42)),
               (x - size * math.cos(ang + 0.42), y - size * math.sin(ang + 0.42))], fill=color)


def dim_h(x0, x1, y, text, color=STEEL, fs=21, above=True, tick=7):
    d.line([x0, y, x1, y], fill=color, width=2)
    for xx in (x0, x1):
        d.line([xx, y - tick, xx, y + tick], fill=color, width=2)
    d.text(((x0 + x1) / 2, y - 10 if above else y + 10), text, font=F(fs, True), fill=color,
           anchor="mb" if above else "mt")


def vtext(cx, cy, text, color, fs=20, bold=True):
    tmp = Image.new("RGBA", (220, 34), (0, 0, 0, 0))
    td = ImageDraw.Draw(tmp)
    td.text((110, 17), text, font=F(fs, bold), fill=color, anchor="mm")
    tmp = tmp.rotate(90, expand=True, resample=Image.BICUBIC)
    img.paste(tmp, (int(cx - tmp.width / 2), int(cy - tmp.height / 2)), tmp)


# ======================= 页眉 =======================
d.text((40, 26), "第四步 · 四根实心立柱 200 × 200", font=F(46, True), fill=INK)
d.text((42, 88), "只建立柱｜柱顶面 Z=0 与框架1 底边同一平面、柱向下延伸；定位矩形 6400×5200 与 8000×6800 同心内缩 800",
       font=F(21), fill=MUTED)
gtxt = "校验 %d/%d 通过" % (N_CHECKS, N_CHECKS)
gw = d.textlength(gtxt, font=F(21, True))
d.rounded_rectangle((W - 40 - gw - 34, 34, W - 40, 74), radius=20, fill=(226, 244, 236), outline=(186, 222, 206))
d.text((W - 40 - gw / 2 - 17, 54), gtxt, font=F(21, True), fill=GREEN, anchor="mm")
atxt = "4 根 · 200×200 实心"
aw = d.textlength(atxt, font=F(21, True))
ax1 = W - 40 - gw - 34 - 14
d.rounded_rectangle((ax1 - aw - 34, 34, ax1, 74), radius=20, fill=(250, 240, 222), outline=(226, 206, 172))
d.text((ax1 - aw / 2 - 17, 54), atxt, font=F(21, True), fill=AMBER_D, anchor="mm")

# ======================= ① 轴测 =======================
card((40, 132, 944, 872), "① 轴测：4 根立柱（位于框架1 下方）",
     "灰线 = 之前框架1 外包 8000×6800×150，仅作定位参考，本图不重建")

VIEW = (0.60, -0.60, 0.52)
_n = math.sqrt(sum(v * v for v in VIEW))
VIEW = tuple(v / _n for v in VIEW)


def _cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def _norm(a):
    n = math.sqrt(sum(v * v for v in a))
    return tuple(v / n for v in a)


RIGHT = _norm(_cross((0.0, 0.0, 1.0), VIEW))
UPV = _norm(_cross(VIEW, RIGHT))
FWD = tuple(-v for v in VIEW)


def proj(p):
    return (sum(p[i] * RIGHT[i] for i in range(3)), -sum(p[i] * UPV[i] for i in range(3)))


def depth_of(p):
    return sum(p[i] * FWD[i] for i in range(3))


pts = []
for x, y in [(0, 0), (F1X, 0), (F1X, F1Y), (0, F1Y)]:
    for z in (0.0, F1Z):
        pts.append(proj((x, y, z)))
for x, y in [(RX0, RY0), (RX1, RY1)]:
    pts.append(proj((x, y, -DEPTH)))
xs = [p[0] for p in pts]
ys = [p[1] for p in pts]
ISO_W, ISO_H = 800, 520
sc = min(ISO_W / (max(xs) - min(xs)), ISO_H / (max(ys) - min(ys)))
ox = 40 + (944 - 40 - (max(xs) - min(xs)) * sc) / 2 - min(xs) * sc
oy = 300 + (ISO_H - (max(ys) - min(ys)) * sc) / 2 - min(ys) * sc


def pp(p3):
    px, py = proj(p3)
    return (ox + px * sc, oy + py * sc)


for z in (0.0, F1Z):
    d.line([pp((0, 0, z)), pp((F1X, 0, z))], fill=STEEL_L, width=2)
    d.line([pp((F1X, 0, z)), pp((F1X, F1Y, z))], fill=STEEL_L, width=2)
    d.line([pp((F1X, F1Y, z)), pp((0, F1Y, z))], fill=STEEL_L, width=2)
    d.line([pp((0, F1Y, z)), pp((0, 0, z))], fill=STEEL_L, width=2)
for x, y in [(0, 0), (F1X, 0), (F1X, F1Y), (0, F1Y)]:
    d.line([pp((x, y, 0)), pp((x, y, F1Z))], fill=STEEL_L, width=2)


def dashed(p0, p1, color, width=2, dash=10, gap=7):
    x0, y0 = p0
    x1, y1 = p1
    dd = math.hypot(x1 - x0, y1 - y0)
    ux, uy = (x1 - x0) / dd, (y1 - y0) / dd
    t = 0.0
    while t < dd:
        e = min(t + dash, dd)
        d.line([x0 + ux * t, y0 + uy * t, x0 + ux * e, y0 + uy * e], fill=color, width=width)
        t = e + gap


for a, b in [((RX0, RY0), (RX1, RY0)), ((RX1, RY0), (RX1, RY1)),
             ((RX1, RY1), (RX0, RY1)), ((RX0, RY1), (RX0, RY0))]:
    dashed(pp((a[0], a[1], 0.0)), pp((b[0], b[1], 0.0)), PURP)

LIGHT = _norm((0.40, -0.34, 0.86))
faces = []
for c in COLS:
    x0, y0, z0, x1, y1, z1 = c["bbox_mm"]
    corner = {(0, 0, 0): (x0, y0, z0), (1, 0, 0): (x1, y0, z0), (1, 1, 0): (x1, y1, z0),
              (0, 1, 0): (x0, y1, z0), (0, 0, 1): (x0, y0, z1), (1, 0, 1): (x1, y0, z1),
              (1, 1, 1): (x1, y1, z1), (0, 1, 1): (x0, y1, z1)}
    quads = [((0, 0, 0), (1, 0, 0), (1, 1, 0), (0, 1, 0)),
             ((0, 0, 1), (0, 1, 1), (1, 1, 1), (1, 0, 1)),
             ((0, 0, 0), (0, 0, 1), (1, 0, 1), (1, 0, 0)),
             ((1, 0, 0), (1, 0, 1), (1, 1, 1), (1, 1, 0)),
             ((1, 1, 0), (1, 1, 1), (0, 1, 1), (0, 1, 0)),
             ((0, 1, 0), (0, 1, 1), (0, 0, 1), (0, 0, 0))]
    for q in quads:
        p = [corner[k] for k in q]
        nrm = _norm(_cross((p[1][0] - p[0][0], p[1][1] - p[0][1], p[1][2] - p[0][2]),
                           (p[2][0] - p[0][0], p[2][1] - p[0][1], p[2][2] - p[0][2])))
        if sum(nrm[i] * VIEW[i] for i in range(3)) <= 0:
            continue
        cen = tuple(sum(v[i] for v in p) / 4.0 for i in range(3))
        faces.append({"pts": p, "depth": depth_of(cen),
                      "lum": 0.50 + 0.50 * max(0.0, sum(nrm[i] * LIGHT[i] for i in range(3)))})
faces.sort(key=lambda f: -f["depth"])
for f in faces:
    lum = f["lum"]
    col = (int(AMBER[0] * lum + 26 * (1 - lum)), int(AMBER[1] * lum + 30 * (1 - lum)),
           int(AMBER[2] * lum + 22 * (1 - lum)))
    d.polygon([pp(p) for p in f["pts"]], fill=col, outline=AMBER_D)
for c in COLS:
    x0, y0, z0, x1, y1, z1 = c["bbox_mm"]
    cxy = ((x0 + x1) / 2, (y0 + y1) / 2)
    top = pp((cxy[0], cxy[1], z1))
    bot = pp((cxy[0], cxy[1], z0))
    lab = "%s 柱" % c["key"]
    tw = d.textlength(lab, font=F(19, True))
    lx = bot[0] + (bot[0] - top[0]) * 0.35
    ly = bot[1] + 24
    d.rounded_rectangle((lx - tw / 2 - 9, ly - 16, lx + tw / 2 + 9, ly + 12),
                        radius=9, fill=CARD, outline=(228, 206, 176))
    d.text((lx, ly - 2), lab, font=F(19, True), fill=AMBER_D, anchor="mm")

d.text((66, 232), "柱顶面 Z=0（与框架1 底边同面）", font=F(19, True), fill=AMBER_D)
d.rounded_rectangle((66, 806, 918, 856), radius=10, fill=(250, 246, 238), outline=(230, 216, 192))
d.text((80, 818), "柱整体在 Z ≤ 0（向下 %.0f mm）；与框架1 平面净距 %.0f mm；四柱两两、及与之前 38 件总装的穿透体积均为 0"
       % (DEPTH, D_F1), font=F(16), fill=(120, 96, 60))

# ======================= ② 俯视 =======================
card((960, 132, 1880, 872), "② 俯视：定位矩形 6400×5200 与框架1 同心",
     "框架1 8000×6800 外包；四周各内缩 800；柱 200×200 贴定位矩形四角外表面")
s2 = 0.068
ox2 = 1090 + (700 - F1X * s2) / 2
oy2 = 700


def P(x, y):
    return (ox2 + x * s2, oy2 - y * s2)


def rect(x0, y0, x1, y1, **kw):
    a = P(x0, y0)
    b = P(x1, y1)
    d.rectangle([min(a[0], b[0]), min(a[1], b[1]), max(a[0], b[0]), max(a[1], b[1])], **kw)


rect(0, 0, F1X, F1Y, outline=STEEL, width=3)
rect(50, 50, F1X - 50, F1Y - 50, outline=STEEL_L, width=1)
rect(RX0, RY0, RX1, RY1, outline=PURP, width=2)
for c in COLS:
    b = c["bbox_mm"]
    rect(b[0], b[1], b[3], b[4], fill=(247, 206, 40), outline=(158, 126, 10), width=2)

dim_h(P(0, 0)[0], P(F1X, 0)[0], oy2 + 30, "8000", fs=21)
vtext(P(0, 0)[0] - 34, (P(0, 0)[1] + P(0, F1Y)[1]) / 2, "6800", STEEL, 21)
dim_h(P(RX0, 0)[0], P(RX1, 0)[0], oy2 + 76, "6400", color=PURP, fs=19)
vtext(P(RX1, 0)[0] + 27, (P(RX0, RY0)[1] + P(RX0, RY1)[1]) / 2 + 12, "5200", PURP, 19)
# 内缩 800（左上角，横向）
xa = P(0, 0)[0]
ytop = P(0, F1Y)[1]
y2 = ytop + 16
d.line([xa, y2, P(RX0, RY1)[0], y2], fill=RED, width=2)
arrowhead((xa, y2), math.pi, 7, RED)
arrowhead((P(RX0, RY1)[0], y2), 0.0, 7, RED)
d.text(((xa + P(RX0, RY1)[0]) / 2, y2 - 8), "800", font=F(17, True), fill=RED, anchor="mb")
cx0, cy0 = P(4000, 3400)
d.line([cx0 - 13, cy0, cx0 + 13, cy0], fill=RED, width=2)
d.line([cx0, cy0 - 13, cx0, cy0 + 13], fill=RED, width=2)
d.text((cx0 + 16, cy0 + 4), "中心 (4000,3400)", font=F(16, True), fill=RED, anchor="lm")
d.text((ox2 - 34, oy2 + 96), "柱心：(900,900) (7100,900) (900,5900) (7100,5900)",
       font=F(16, True), fill=(120, 60, 10))
d.rounded_rectangle((984, 812, 1856, 860), radius=10, fill=(250, 246, 238), outline=(230, 216, 192))
d.text((998, 824), "黄色 = 4 根实心柱（本步唯一建模对象）；紫线 = 定位矩形；白色边框 / 隔断本步不建",
       font=F(15), fill=(120, 96, 60))

# ======================= ③ 立面 =======================
card((40, 892, 944, 1360), "③ 立面：柱顶面 Z=0 与框架1 底边同一平面",
     "X–Z 方向；竖向比例放大，仅示意标高关系")
sx = 690.0 / F1X
zx = 0.30
ox3, oz = 126, 1180


def E(x, z):
    return (ox3 + x * sx, oz - z * zx)


def EBox(x0, z0, x1, z1):
    a = E(x0, z0)
    b = E(x1, z1)
    return [min(a[0], b[0]), min(a[1], b[1]), max(a[0], b[0]), max(a[1], b[1])]


for (x0, x1) in [(0.0, 50.0), (F1X - 50, F1X)]:
    d.rectangle(EBox(x0, 0, x1, F1Z), fill=(219, 228, 238), outline=STEEL, width=2)
d.rectangle(EBox(2800, 600, 5200, 750), outline=TEAL, width=2)
d.text((E(5200, 0)[0] + 12, E(4000, 675)[1]), "框架2\nZ 600–750", font=F(15), fill=TEAL, anchor="lm")
for c in COLS:
    b = c["bbox_mm"]
    solid = c["key"] in ("SW", "SE")
    if solid:
        d.rectangle(EBox(b[0], b[2], b[3], b[5]), fill=(247, 206, 40), outline=(150, 118, 8), width=2)
    else:
        d.rectangle(EBox(b[0], b[2], b[3], b[5]), outline=(190, 170, 136), width=2)
d.line([E(0, 0), E(F1X, 0)], fill=RED, width=2)
d.text((E(F1X, 0)[0] - 2, E(F1X, 0)[1] - 10), "Z=0（框架1 底边 = 柱顶面）", font=F(17, True),
       fill=RED, anchor="rb")
pxc = E(900, 0)[0]
dx_col = E(1000, 0)[0] + 10
d.line([dx_col, E(1000, 0)[1], dx_col, E(1000, -DEPTH)[1]], fill=AMBER_D, width=2)
d.text((dx_col + 10, (E(1000, 0)[1] + E(1000, -DEPTH)[1]) / 2), "柱高 %.0f（暂定）· 200×200 实心" % DEPTH,
       font=F(15, True), fill=AMBER_D, anchor="lm")
d.text((ox3, 1248), "柱全部在 Z ≤ 0；柱顶面与框架1 底边共面，但平面方向净距 %.0f mm（柱外边 800 − 框架1 内壁 50）"
       % D_F1, font=F(15), fill=MUTED)
d.text((ox3, 1276), "注：竖向比例放大仅示意标高；柱长 %.0f mm 为暂定值，改 params 后重跑即可" % DEPTH,
       font=F(15), fill=MUTED)

# ======================= ④ 参数与校验 =======================
card((960, 892, 1880, 1360), "④ 参数 / 数量 / 校验", "四根完全相同，仅角位不同")
tx = 992
rows = [
    ("截面（实心）", "200 × 200 mm（实心矩形，非方管、非空心）"),
    ("柱长 / 标高", "%.0f mm：顶面 Z=0 → 底面 Z=%.0f（暂定）" % (DEPTH, -DEPTH)),
    ("平面定位", "6400×5200 矩形外角；柱心 (900,900) (7100,900) (900,5900) (7100,5900)"),
    ("与框架1", "同心内缩 800；柱边到框架1 内壁 750"),
    ("单根", "%.0f mm³ · %.3f kg" % (VOL / 4.0, MASS / 4.0)),
    ("四根合计", "%.0f mm³（%.2f L）· %.3f kg" % (VOL, VOL / 1e6, MASS)),
    ("整体包围盒", "X %.0f–%.0f  Y %.0f–%.0f  Z %.0f–%.0f" % (BB[0], BB[3], BB[1], BB[4], BB[2], BB[5])),
    ("干涉 / 净距", "38 件穿透 0 · 到框架1 %.0f · 到总装最近 %.1f mm" % (D_F1, D_ASM)),
]
y = 976
for k, v in rows:
    d.text((tx, y), k, font=F(17, True), fill=INK, anchor="lt")
    d.text((tx + 168, y), v, font=F(17), fill=(58, 72, 92), anchor="lt")
    y += 31
d.line([tx, y + 4, 1852, y + 4], fill=GRID, width=1)
y += 18
for line in ["校验：%d/%d 全通过 —— 单根有效 / 闭合 / 单实体 / 体积 / 包围盒 / 面棱数；" % (N_CHECKS, N_CHECKS),
             "四根两两无重叠；与之前 38 件无穿透、留净距；FCStd / STEP / STL / CSV 均导出成功。"]:
    d.text((tx, y), line, font=F(15), fill=MUTED, anchor="lt")
    y += 23
y += 6
d.text((tx, y), "本步边界（请确认 / 可改）", font=F(18, True), fill=RED)
y += 26
for t in ["① 柱长 %.0f 暂定（未给总长，给数值即改）；② 只建 4 根柱，白色边框/隔断未建；" % DEPTH,
          "③ 实心件按体积×7850 估重，未计柱脚底板 / 锚栓 / 焊缝 / 涂层 / 倒角。"]:
    d.text((tx, y), t, font=F(14), fill=MUTED, anchor="lt")
    y += 22

d.text((40, 1372), "第四步 · 四根实心立柱 200×200 ｜ 数据来源 validation.json / 立柱清单.csv ｜ 旧交付（框架1、框架2、主斜撑、次斜撑、38 件总装）均未改动",
       font=F(14), fill=MUTED)

out = os.path.join(HERE, "预览图.png")
img.save(out)
print("WROTE|%s|%d B" % (os.path.basename(out), os.path.getsize(out)))
