# -*- coding: utf-8 -*-
r"""
make_preview.py — 为“四根主斜撑 v3（V 口贯穿上表面）”生成 1920×1400 预览图（预览图.png）。

四张卡片：
  ① 轴测示意：橙色 = v3 四根主斜撑；蓝灰/青绿 = F1/F2 固定参考包络；
  ② SW 上端节点放大：v3 斜撑 + F2 参考包络，V 口咬入 F2 外角；
  ③ 同视角对照 v2 / v3 上端（只画斜撑、未画 F2）：v2 上表面是直边，v3 V 口贯穿上表面；
  ④ v3 体积、重量、接触面积、校验与边界。

只依赖 numpy+Pillow；不启动 FreeCAD。用法：python make_preview.py
"""
import os
import struct
import math
import json

import numpy as np
from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
VAL = os.path.join(HERE, "validation.json")
OUT = os.path.join(HERE, "预览图.png")
BRACE_STL = os.path.join(HERE, "四根主斜撑_100x150x2.stl")
REF1_STL = os.path.join(HERE, "_ref_envelope_F1.stl")
REF2_STL = os.path.join(HERE, "_ref_envelope_F2.stl")

FONT_REG = r"C:\Windows\Fonts\msyh.ttc"
FONT_BOLD = r"C:\Windows\Fonts\msyhbd.ttc"


def font(size, bold=False):
    return ImageFont.truetype(FONT_BOLD if bold else FONT_REG, int(round(size)))


INK = (27, 40, 58)
MUTED = (91, 108, 128)
BG = (241, 245, 250)
CARD = (255, 255, 255)
BORDER = (208, 218, 231)
ACCENT = (239, 139, 52)
ACCENT_DEEP = (167, 82, 17)
ACCENT_SOFT = (255, 239, 222)
STEEL_DARK = (69, 94, 124)
STEEL_FILL = (211, 223, 238)
TEAL_DARK = (24, 119, 99)
TEAL_DEEP = (15, 103, 85)
TEAL_FILL = (197, 234, 222)
GREEN = (20, 126, 80)
GREEN_BG = (224, 244, 234)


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


def render_scene(verts, bases, view, size, bg=(252, 253, 255), margin=10, ss=2):
    """正交投影 + z-buffer 光栅器，每个三角片可指定自己的基色。"""
    W, H = size
    Ws, Hs = W * ss, H * ss
    v = np.asarray(view, float)
    v = v / np.linalg.norm(v)
    right = np.cross([0.0, 0.0, 1.0], v)
    right = right / np.linalg.norm(right)
    up = np.cross(v, right)

    n = len(verts)
    nrm = tri_normals(verts)
    light = v + 0.30 * right + 0.55 * up
    light = light / np.linalg.norm(light)
    diff = np.clip(nrm @ light, 0.0, None)
    shade = 0.62 + 0.42 * diff
    cols = np.clip(np.asarray(bases, float) * shade[:, None], 0, 255).astype(np.uint8)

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


def arrowhead(draw, tip, ux, uy, size=11, half=4.5, fill=INK):
    bx = tip[0] - ux * size
    by = tip[1] - uy * size
    px_, py_ = -uy, ux
    draw.polygon([tip, (bx + px_ * half, by + py_ * half), (bx - px_ * half, by - py_ * half)], fill=fill)


def dim_line(draw, p1, p2, label, fnt, color=INK, offset_text=(0, 0), rot=False, img=None, tick=8):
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
    if rot:
        rotated_text(img, (cx, cy), label, fnt, color)
    else:
        draw.text((cx, cy), label, font=fnt, fill=color, anchor="mm")


def rotated_text(img, center, label, fnt, fill):
    bbox = fnt.getbbox(label)
    w, h = bbox[2] - bbox[0] + 8, bbox[3] - bbox[1] + 8
    tmp = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    ImageDraw.Draw(tmp).text((4, 4), label, font=fnt, fill=fill)
    tmp = tmp.rotate(90, expand=True)
    img.paste(tmp, (int(center[0] - tmp.width / 2), int(center[1] - tmp.height / 2)), tmp)


def card(draw, box, radius=18, fill=CARD, outline=BORDER):
    draw.rounded_rectangle(box, radius=radius, fill=fill, outline=outline, width=1)


def text(draw, xy, s, size=22, bold=False, fill=INK, anchor="la"):
    draw.text(xy, s, font=font(size, bold), fill=fill, anchor=anchor)


def fit_font(draw, s, size, max_width, bold=False):
    for sz in range(int(size), 9, -1):
        if draw.textlength(s, font=font(sz, bold)) <= max_width:
            return font(sz, bold)
    raise AssertionError(("text too wide", s, max_width))


def dashed_hline(draw, x0, x1, y, fill=MUTED, width=1, dash=6, gap=5):
    x = x0
    while x < x1:
        draw.line([(x, y), (min(x + dash, x1), y)], fill=fill, width=width)
        x += dash + gap


def convex_hull(points):
    pts = sorted(set((round(float(x), 6), round(float(y), 6)) for x, y in points))
    if len(pts) <= 1:
        return pts

    def cross(o, a, b):
        return (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0])

    lower = []
    for p in pts:
        while len(lower) >= 2 and cross(lower[-2], lower[-1], p) <= 0:
            lower.pop()
        lower.append(p)
    upper = []
    for p in reversed(pts):
        while len(upper) >= 2 and cross(upper[-2], upper[-1], p) <= 0:
            upper.pop()
        upper.append(p)
    return lower[:-1] + upper[:-1]

# ----------------------------------------------------------------------------
# v3 helpers: world-box-fitted orthographic z-buffer rendering
# ----------------------------------------------------------------------------
VIEW_H = np.array([0.3, -0.5, 0.8])


def colorize(tris, kind="orange"):
    n = len(tris)
    nrm = tri_normals(tris)
    top = nrm[:, 2] > 0.9
    bottom = nrm[:, 2] < -0.9
    base = np.empty((n, 3), float)
    if kind == "orange":
        base[:] = (239, 130, 42)
        base[top] = (255, 181, 99)
        base[bottom] = (196, 98, 27)
    else:
        base[:] = (108, 181, 159)
        base[top] = (164, 223, 204)
        base[bottom] = (72, 153, 133)
    return base


def render_region(parts, view, lo, hi, size, bg=(255, 255, 255), margin=0.0, ss=3):
    """正交投影 + z-buffer，只看世界盒 lo..hi 内的画面（拟合到 size）。"""
    W, H = size
    Ws, Hs = W * ss, H * ss
    tris = np.concatenate([p[0] for p in parts], axis=0)
    bases = np.concatenate([colorize(p[0], p[1]) for p in parts], axis=0)
    v = np.asarray(view, float)
    v = v / np.linalg.norm(v)
    right = np.cross([0.0, 0.0, 1.0], v)
    right = right / np.linalg.norm(right)
    up = np.cross(v, right)
    nrm = tri_normals(tris)
    light = v + 0.30 * right + 0.55 * up
    light = light / np.linalg.norm(light)
    diff = np.clip(nrm @ light, 0.0, None)
    shade = 0.62 + 0.42 * diff
    cols = np.clip(bases * shade[:, None], 0, 255).astype(np.uint8)
    gx = tris @ right
    gy = tris @ up
    gz = tris @ v
    corners = [(x, y, z) for x in (lo[0], hi[0]) for y in (lo[1], hi[1]) for z in (lo[2], hi[2])]
    cc = np.asarray(corners, float)
    cx = cc @ right
    cy = cc @ up
    minx, maxx = cx.min(), cx.max()
    miny, maxy = cy.min(), cy.max()
    m = margin * ss
    scale = min((Ws - 2 * m) / (maxx - minx), (Hs - 2 * m) / (maxy - miny))
    offx = Ws / 2.0 - 0.5 * (minx + maxx) * scale
    offy = Hs / 2.0 + 0.5 * (miny + maxy) * scale
    px = gx * scale + offx
    py = -gy * scale + offy

    zbuf = np.full((Hs, Ws), -1e30, np.float32)
    img = np.empty((Hs, Ws, 3), np.uint8)
    img[:] = bg
    for i in range(len(tris)):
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

    return Image.fromarray(img).resize((W, H), Image.LANCZOS)


def fitted(draw, xy, s, size, max_width, bold=False, fill=INK, anchor="la"):
    f = fit_font(draw, s, size, max_width, bold)
    draw.text(xy, s, font=f, fill=fill, anchor=anchor)
    return f


# ----------------------------------------------------------------------------
# v3 data and layout (1920 x 1400)
# ----------------------------------------------------------------------------
HERE = os.path.dirname(os.path.abspath(__file__))
PLUGIN_DIR = os.path.dirname(HERE)
VAL = os.path.join(HERE, "validation.json")
val = json.load(open(VAL, "r", encoding="utf-8"))
assert val["ok"] and not val["failed_checks"]
members = val["members"]
assert len(members) == 4
N_CHECKS = len(val["checks"])
TOTAL_VOL = val["total_volume_mm3"]
TOTAL_MASS = val["total_mass_kg_steel"]
VOL_ONE = members[0]["volume_mm3"]
MASS_ONE = members[0]["mass_kg_steel"]
V2_TOTAL_VOL = val["v2_total_volume_mm3"]
ADDED_V2 = val["total_added_volume_vs_v2_mm3"]
ADDED_V2_MASS = val["total_added_mass_vs_v2_kg_steel"]
ADDED_ONE = members[0]["v3_added_volume_vs_v2_mm3"]
CONTACT_ALL = val["f2_actual_contact_area_all_four_mm2"]      # whole vertical face (incl. above F2 top)
MATING_ALL = val["f2_actual_mating_area_all_four_mm2"]        # actually touching F2 (z <= 750)
CONTACT_ONE = MATING_ALL / 4.0
CONTACT_SIDE = CONTACT_ONE / 2.0
WHOLE_ONE = CONTACT_ALL / 4.0
MAX_Z = val["max_z_mm"]
TOP_RISE = val["top_rise_above_f2_top_mm"]
V2_VOL_ONE = members[0]["v2_volume_mm3"]
V2_FACES = 15
V3_FACES = members[0]["faces"]

ASM_VAL = os.path.join(PLUGIN_DIR, "frame-step3-complete-assembly-v3", "assembly_validation.json")
asm = json.load(open(ASM_VAL, "r", encoding="utf-8"))
assert asm["ok"]
N_ASM = len(asm["checks"])
ASM_VOL = asm["total_volume_mm3"]
ASM_MASS = asm["total_mass_kg"]
assert abs(ASM_VOL - (TOTAL_VOL + 29740800.0)) < 1e-3

BRACE_STL = os.path.join(HERE, "四根主斜撑_内V口贯穿上表面_100x150x2.stl")
REF1_STL = os.path.join(HERE, "_ref_envelope_F1.stl")
REF2_STL = os.path.join(HERE, "_ref_envelope_F2.stl")
V2_STL = os.path.join(PLUGIN_DIR, "frame-step3-main-braces-v2", "四根主斜撑_内三角节点_100x150x2.stl")
OUT = os.path.join(HERE, "预览图.png")

brace_tri = load_stl(BRACE_STL)
ref1_tri = load_stl(REF1_STL)
ref2_tri = load_stl(REF2_STL)
v2_tri = load_stl(V2_STL)
assert len(brace_tri) == 192 and len(v2_tri) == 240
sw3_tri = brace_tri[(brace_tri.mean(axis=1)[:, 0] < 4000) & (brace_tri.mean(axis=1)[:, 1] < 3400)]
sw2_tri = v2_tri[(v2_tri.mean(axis=1)[:, 0] < 4000) & (v2_tri.mean(axis=1)[:, 1] < 3400)]
assert len(sw3_tri) == 48 and len(sw2_tri) == 60

W, H = 1920, 1400
canvas = Image.new("RGB", (W, H), BG)
draw = ImageDraw.Draw(canvas)

# ----------------------------------------------------------------------------
# Header
# ----------------------------------------------------------------------------
header_title = "第三步 · 四根主斜撑 v3（V 口贯穿上表面）"
header_sub = "回应“上表面不是内凹 V 口”：去掉 v2 的 Z≤750 平切，V 口现在贯穿上表面 ｜ F1、F2 与下端外三角不变"
text(draw, (56, 22), header_title, 43, True, INK)
text(draw, (58, 88), header_sub, 19, False, MUTED)
assert 56 + draw.textlength(header_title, font=font(43, True)) <= 1390
assert 58 + draw.textlength(header_sub, font=font(19)) <= 1880
draw.rounded_rectangle((1432, 43, 1744, 92), radius=24, fill=ACCENT_SOFT)
text(draw, (1588, 68), "4 根 · RHS 100×150×2", 19, True, ACCENT_DEEP, "mm")
draw.rounded_rectangle((1754, 43, 1872, 92), radius=24, fill=GREEN_BG)
text(draw, (1813, 68), "校验 %d/%d" % (N_CHECKS, N_CHECKS), 18, True, GREEN, "mm")
assert 1432 > 56 + draw.textlength(header_title, font=font(43, True)) + 30

# ----------------------------------------------------------------------------
# (1) Whole assembly isometric illustration
# ----------------------------------------------------------------------------
card(draw, (40, 138, 1020, 838))
text(draw, (68, 154), "① 总装轴测示意（橙色 = v3 四根主斜撑）", 28, True, INK)
text(draw, (68, 193), "四个上端 V 口均贯穿上表面；F1 / F2 仅作固定位置参考，两框完整不动", 17, False, MUTED)

scene = np.concatenate([brace_tri, ref1_tri, ref2_tri], axis=0)
nb, nr1, nr2 = len(brace_tri), len(ref1_tri), len(ref2_tri)
base_col = np.empty((len(scene), 3), float)
nrm = tri_normals(scene)
top = nrm[:, 2] > 0.9
bottom = nrm[:, 2] < -0.9
bcol = np.full((nb, 3), (239, 130, 42), float)
bcol[top[:nb]] = (255, 181, 99)
bcol[bottom[:nb]] = (196, 98, 27)
base_col[:nb] = bcol
c1 = np.full((nr1, 3), (171, 189, 211), float)
c1[top[nb:nb + nr1]] = (215, 227, 241)
c1[bottom[nb:nb + nr1]] = (148, 166, 188)
base_col[nb:nb + nr1] = c1
c2 = np.full((nr2, 3), (108, 181, 159), float)
c2[top[nb + nr1:]] = (164, 223, 204)
c2[bottom[nb + nr1:]] = (72, 153, 133)
base_col[nb + nr1:] = c2

view = np.array([-1.0, -1.0, 1.02])
iso, proj = render_scene(scene, base_col, view, (940, 520), margin=14, ss=2)
iso_left, iso_top = 70, 232
canvas.paste(iso, (iso_left, iso_top))
idraw = ImageDraw.Draw(canvas)

# Mark the southwest node whose close-up is shown in card (2).
q = proj([(2800.0, 2800.0, 660.0)])[0]
qx, qy = q[0] + iso_left, q[1] + iso_top
idraw.ellipse((qx - 28, qy - 23, qx + 28, qy + 23), outline=ACCENT_DEEP, width=3)
lx, ly = qx + 62, qy - 72
idraw.rounded_rectangle((lx, ly, lx + 204, ly + 38), radius=17, fill=(255, 250, 244), outline=ACCENT_DEEP, width=2)
idraw.text((lx + 102, ly + 18), "② V 口贯穿上表面", font=font(17, True), fill=ACCENT_DEEP, anchor="mm")
idraw.line([(qx + 22, qy - 11), (lx + 6, ly + 22)], fill=ACCENT_DEEP, width=2)

# Legend row.
text(draw, (68, 788), "本版 4 根 · RHS 100×150×2", 18, True, ACCENT_DEEP)
draw.rounded_rectangle((391, 794, 417, 813), radius=4, fill=STEEL_FILL, outline=STEEL_DARK, width=1)
text(draw, (424, 788), "F1 参考（蓝灰）", 18, False, STEEL_DARK)
draw.rounded_rectangle((631, 794, 657, 813), radius=4, fill=TEAL_FILL, outline=TEAL_DARK, width=1)
text(draw, (664, 788), "F2 参考（青绿）", 18, False, TEAL_DEEP)
text(draw, (854, 788), "两框均保持不动", 17, False, MUTED)
assert 854 + draw.textlength("两框均保持不动", font=font(17)) <= 1008

# ----------------------------------------------------------------------------
# (2) Enlarged v3 upper joint (SW; other three are symmetric), with F2 reference
# ----------------------------------------------------------------------------
card(draw, (1040, 138, 1898, 838))
text(draw, (1064, 154), "② 上端节点放大 · SW（其余三角对称）", 28, True, INK)
sub2 = "青绿 = F2 参考包络；橙色 = v3 斜撑。V 口把 F2 外角咬入，两片外翼贴住相邻两条外侧面"
text(draw, (1064, 193), sub2, 17, False, MUTED)
assert 1064 + draw.textlength(sub2, font=font(17)) <= 1884
node_img = render_region([(sw3_tri, "orange"), (ref2_tri, "teal")], VIEW_H,
                         (2460.0, 2460.0, 545.0), (3060.0, 3060.0, 790.0), (640, 440), margin=0.012, ss=3)
canvas.paste(node_img, (1149, 226))
ny = 226 + 440 + 10
rows2 = [
    ("橙色", "v3 斜撑：V 口贯穿上表面，两片外翼包住 F2 外角。"),
    ("青绿", "F2 外包环（示意）：真实 F2 为壁厚 2 mm 薄壁管；外角嵌入 V 口、不穿入。"),
    ("实测", "贴合真实 F2 外表面 1,081.07 mm²/根（每面 540.54）；整面 1,408.05 mm²/根。"),
    ("标高", "V 口尖端约 Z=751.77；两翼最高 Z=759.49，高出 F2 顶面 9.49 mm。"),
]
f2y = ny
for tag, line in rows2:
    fnt = fit_font(draw, line, 17.0, 1860 - 1142)
    text(draw, (1064, f2y + 1), tag, 17.0, True, TEAL_DEEP if tag == "青绿" else ACCENT_DEEP)
    text(draw, (1142, f2y), line, 17.0, False, INK)
    assert 1142 + draw.textlength(line, font=fnt) <= 1862
    f2y += 28.5
assert f2y <= 808, ("card2 text overflow", f2y)
draw.rounded_rectangle((1064, f2y + 2, 1500, f2y + 38), radius=13, fill=ACCENT_SOFT)
text(draw, (1079, f2y + 20), "只改斜撑：V 口贯穿上表面 · 其余与 v2 相同", 16, True, ACCENT_DEEP, "lm")
assert f2y + 38 <= 836

# ----------------------------------------------------------------------------
# (3) v2 vs v3 upper joint close-ups, same camera, same zoom, no F2
# ----------------------------------------------------------------------------
card(draw, (40, 852, 960, 1366))
text(draw, (64, 866), "③ v2 → v3：上表面从“平切”变为“V 口贯穿”", 27, True, INK)
sub3 = "同一视角、同一放大比例，只画 SW 斜撑（未画 F2）：左 v2 上表面止于直边；右 v3 的 V 口一直开到上表面"
text(draw, (64, 906), sub3, 16.5, False, MUTED)
assert 64 + draw.textlength(sub3, font=font(16.5)) <= 940
old_lbl = "v2（上一版）：Z≤750 平切，上表面是直边"
new_lbl = "v3（本版）：取消平切，V 口贯穿上表面"
text(draw, (64, 936), old_lbl, 16.5, True, MUTED)
text(draw, (506, 936), new_lbl, 16.5, True, ACCENT_DEEP)
assert 506 + draw.textlength(new_lbl, font=font(16.5, True)) <= 940

LO3 = (2680.0, 2680.0, 575.0)
HI3 = (2940.0, 2940.0, 780.0)
img_old = render_region([(sw2_tri, "orange")], VIEW_H, LO3, HI3, (430, 300), ss=3)
img_new = render_region([(sw3_tri, "orange")], VIEW_H, LO3, HI3, (430, 300), ss=3)
canvas.paste(img_old, (64, 961))
canvas.paste(img_new, (506, 961))
draw.rectangle((64, 961, 64 + 430, 961 + 300), outline=(214, 223, 235), width=1)
draw.rectangle((506, 961, 506 + 430, 961 + 300), outline=(214, 223, 235), width=1)

ln1 = "相对 v2：每根只在 F2 端上表面增加 V 形楔体 +6,752.87 mm³（+0.053 kg/根）；v2 旧几何完整保留"
fitted(draw, (64, 1268), ln1, 16.5, 872, True, ACCENT_DEEP)
ln2 = "v2 为 15 面（顶部 Z=750 平切出一个小三角顶面）；v3 为 12 面。两图同为世界范围 [2680,2940]² × Z[575,780] 的正交渲染。"
fitted(draw, (64, 1300), ln2, 15.5, 872, False, INK)
ln3 = "V 口两翼顶面最高 Z=759.49（高出 F2 顶面 9.49 mm）—— 去掉平切后的自然结果，详见 ④。"
fitted(draw, (64, 1332), ln3, 15.5, 872, False, MUTED)

# ----------------------------------------------------------------------------
# (4) Numbers, validation and boundaries
# ----------------------------------------------------------------------------
card(draw, (980, 852, 1898, 1366))
text(draw, (1004, 866), "④ v3 结果、校验与边界", 27, True, INK)
text(draw, (1004, 906), "上表面改成 V 口后，两翼顶部到 759.49 mm（+9.49）；其余与 v2 相同", 17, True, ACCENT_DEEP)
rows = [
    ("单根 v3", "3,872,136.90 mm³ · 30.396 kg（RHS 100×150×2，12 面）"),
    ("四根合计", "15,488,547.59 mm³ · 121.585 kg（较 v2 +27,011.47 mm³ · +0.212 kg）"),
    ("较 v2 新增", "每根 +6,752.87 mm³：只在 F2 端上表面多一块 V 形楔体，v2 原几何完整保留"),
    ("顶部标高", "V 口尖端约 Z=751.77；两翼最高 Z=759.49（比 F2 顶面 750 高 9.49 mm）"),
    ("面接触", "贴合 F2 表面 1,081.07 mm²/根（每面 540.54）｜整面 1,408.05 mm²/根"),
    ("贴合情况", "到 F1、F2 表面最小距离均为 0，重叠体积均为 0；F2 完整不动"),
    ("实体质量", "每根单一有效闭合 Solid（12 面）；121/121 项检查通过，STEP 回读一致"),
    ("总装 12 件", "45,229,347.59 mm³ · 355.050 kg（F1+F2+4 根 v3 斜撑），zmax 759.49"),
]
ry = 944
for key_, v_ in rows:
    text(draw, (1004, ry), key_, 16.5, True, MUTED)
    fnt = fit_font(draw, v_, 16.8, 1878 - 1098)
    text(draw, (1098, ry - 1), v_, 16.8, False, INK)
    assert 1098 + draw.textlength(v_, font=fnt) <= 1882
    ry += 31
assert ry <= 1196, ("card4 rows overflow", ry)
draw.line([(1004, ry + 2), (1874, ry + 2)], fill=(224, 232, 242), width=1)
by = ry + 12
bullets = [
    "• 作用范围：F1、F2 共 8 根框件完整不动；F1 端外三角保留；只放开 F2 端的上表面。",
    "• 上端底边仍对齐 Z=600；V 口由 F2 外角实际外表面切出，不穿入 F2。",
    "• 高度代价：两翼顶部到 Z=759.49（高出 F2 顶面 9.49 mm），不再限制 Z≤750。",
    "• 仍只做 4 根主斜撑：无次斜撑 / 焊缝 / 坡口 / 圆角；估重不含损耗涂层；几何概念方案。",
]
for ln in bullets:
    fnt = fit_font(draw, ln, 15.8, 1872 - 1004)
    text(draw, (1004, by), ln, 15.8, False, INK)
    by += 26
assert by <= 1322, ("card4 bullets overflow", by)
draw.rounded_rectangle((1004, 1331, 1510, 1357), radius=10, fill=GREEN_BG)
text(draw, (1021, 1344), "已去掉 Z≤750 平切 · V 口贯穿上表面 · 121/121 通过", 15, True, GREEN, "lm")

footer = "FreeCAD 26.3 B-rep + AutoCAD 2025 · 单位 mm · 钢密度 7.85 g/cm³ · 本版仅 4 根主斜撑，F1/F2 为固定参考、不计入本版重量"
text(draw, (960, 1381), footer, 15, False, MUTED, "mm")
canvas.save(OUT, "PNG", optimize=True)
print("SAVED", OUT, os.path.getsize(OUT), "bytes", canvas.size)
print("v3 checks=%d volume=%.3f mass=%.3f mating=%.3f whole=%.3f top=%.3f" % (
    N_CHECKS, TOTAL_VOL, TOTAL_MASS, CONTACT_ONE, WHOLE_ONE, MAX_Z))

