# -*- coding: utf-8 -*-
r"""
make_preview.py — 为“四根主斜撑”生成 1920×1400 预览图（预览图.png）。

四张卡片：
  ① 轴测示意：橙色=本版四根主斜撑；蓝灰/青绿=固定框外部包络（仅作位置参考）；
  ② 俯视定位：F1/F2 与新坐标、四角橙色对角带；
  ③ SW 角沿对角面的示意投影：底边中线 A→B、升程600、倾斜角、Z=750 顶切；
  ④ 规格/重量/校验与本版暂定边界。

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
# 数据
# ----------------------------------------------------------------------------
val = json.load(open(VAL, "r", encoding="utf-8"))
assert val["ok"] and not val["failed_checks"]
members = val["members"]
assert len(members) == 4
N_CHECKS = len(val["checks"])
TOTAL_VOL = val["total_volume_mm3"]
TOTAL_MASS = val["total_mass_kg_steel"]
VOL_ONE = members[0]["volume_mm3"]
MASS_ONE = members[0]["mass_kg_steel"]
L3 = members[0]["bottom_center_length_mm"]
PLAN_L = members[0]["plan_projection_length_mm"]
ANGLE = members[0]["slope_angle_deg"]
PROJ_H = members[0]["vertical_projection_height_mm"]

W, H = 1920, 1400
canvas = Image.new("RGB", (W, H), BG)
draw = ImageDraw.Draw(canvas)

# ----------------------------------------------------------------------------
# 页眉
# ----------------------------------------------------------------------------
header_title = "第三步 · 四根主斜撑（100×150×2 方管）"
header_sub = "按新俯视布置：F1 8000(X)×6800(Y) · F2 2400×1200 同心 · 本版只建四根主斜撑，次斜撑暂未建"
text(draw, (56, 22), header_title, 45, True, INK)
text(draw, (58, 88), header_sub, 20, False, MUTED)
assert 56 + draw.textlength(header_title, font=font(45, True)) <= 1410
assert 58 + draw.textlength(header_sub, font=font(20)) <= 1880

draw.rounded_rectangle((1446, 43, 1640, 92), radius=24, fill=ACCENT_SOFT, outline=None)
text(draw, (1543, 68), "4 根主斜撑 · 橙色", 20, True, ACCENT_DEEP, "mm")
draw.rounded_rectangle((1652, 43, 1872, 92), radius=24, fill=GREEN_BG, outline=None)
text(draw, (1762, 68), "校验 %d / %d 通过" % (N_CHECKS, N_CHECKS), 20, True, GREEN, "mm")
assert 1446 > 56 + draw.textlength(header_title, font=font(45, True)) + 30

# ----------------------------------------------------------------------------
# ① 轴测示意
# ----------------------------------------------------------------------------
card(draw, (40, 138, 1264, 914))
text(draw, (68, 154), "① 轴测示意（橙色 = 本版四根主斜撑）", 28, True, INK)
text(draw, (68, 193), "F1 蓝灰、F2 青绿仅作固定位置参考（外部包络示意，不随本版导出）", 18, False, MUTED)

ref1_tri = load_stl(REF1_STL)
ref2_tri = load_stl(REF2_STL)
brace_tri = load_stl(BRACE_STL)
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

view = np.array([1.0, -1.0, 1.02])
ISO_BOX = (66, 226)
iso_w, iso_h = 1172, 630
iso, proj = render_scene(scene, base_col, view, (iso_w, iso_h), margin=10, ss=2)
idraw = ImageDraw.Draw(iso)

# 四个角位标签（贴在主斜撑中段上方，白底橙字小胶囊）
for rec in members:
    A = np.array(rec["start_bottom_center_mm"], float)
    B = np.array(rec["end_bottom_center_mm"], float)
    nup = np.array(rec["up_normal_unit"], float)
    M = 0.5 * (A + B) + nup * 150.0
    qx, qy = proj([M])[0]
    tag = rec["corner"]
    bw, bh = 38, 24
    bx0, by0 = qx - bw / 2.0, qy - bh - 5
    idraw.rounded_rectangle((bx0, by0, bx0 + bw, by0 + bh), radius=10, fill=(255, 255, 255), outline=ACCENT_DEEP, width=2)
    idraw.text((qx, by0 + bh / 2.0 - 1), tag, font=font(15, True), fill=ACCENT_DEEP, anchor="mm")

canvas.paste(iso, ISO_BOX)
text(draw, (68, 865), "本版主斜撑 ×4 · RHS 100×150×2", 18, True, ACCENT_DEEP)
draw.rounded_rectangle((437, 871, 463, 890), radius=4, fill=STEEL_FILL, outline=STEEL_DARK, width=1)
text(draw, (470, 865), "F1 固定参考（蓝灰）", 18, False, STEEL_DARK)
draw.rounded_rectangle((689, 871, 715, 890), radius=4, fill=TEAL_FILL, outline=TEAL_DARK, width=1)
text(draw, (722, 865), "F2 固定参考（青绿）", 18, False, TEAL_DEEP)
text(draw, (932, 865), "仅示意位置，框不在本版范围", 17, False, MUTED)
assert 932 + draw.textlength("仅示意位置，框不在本版范围", font=font(17)) <= 1245

# ----------------------------------------------------------------------------
# ② 俯视定位
# ----------------------------------------------------------------------------
BX0, BY0, BX1, BY1 = 1282, 138, 1898, 914
card(draw, (BX0, BY0, BX1, BY1))
text(draw, (1304, 154), "② 俯视定位（XY 投影）", 28, True, INK)
text(draw, (1304, 193), "四角各 1 根：100 宽对角带，平面投影 2750×2750", 17, False, MUTED)
assert 1304 + draw.textlength("四角各 1 根：100 宽对角带，平面投影 2750×2750", font=font(17)) <= 1875

s = 0.063
cx_plan = 1590.0
ox = cx_plan - 4000.0 * s
top_px = 290.0
oy = top_px + 6800.0 * s


def w2p(x, y):
    return (ox + x * s, oy - y * s)


FX, FY = 8000.0, 6800.0
draw.rectangle([w2p(0, FY), w2p(FX, 0)], fill=(204, 217, 232), outline=STEEL_DARK, width=2)
draw.rectangle([w2p(50, 6750), w2p(7950, 50)], fill=(253, 254, 255), outline=(124, 143, 166), width=1)
draw.rectangle([w2p(2800, 4000), w2p(5200, 2800)], fill=(178, 222, 207), outline=TEAL_DARK, width=2)
draw.rectangle([w2p(2900, 3900), w2p(5100, 2900)], fill=(243, 251, 248), outline=(103, 166, 146), width=1)

# 四根主斜撑的实际 XY 投影凸包（取各根 STL 顶点）
flat = brace_tri.reshape(-1, 3)
for rec in members:
    bb = rec["bbox_mm"]
    mask = (
        (flat[:, 0] >= bb[0] - 0.01) & (flat[:, 0] <= bb[3] + 0.01)
        & (flat[:, 1] >= bb[1] - 0.01) & (flat[:, 1] <= bb[4] + 0.01)
    )
    pts = flat[mask][:, :2]
    assert len(pts) > 3
    hull = convex_hull(pts.tolist())
    poly = [w2p(x, y) for x, y in hull]
    draw.polygon(poly, fill=(243, 145, 60))
    draw.line(poly + [poly[0]], fill=ACCENT_DEEP, width=2)
    pA = np.array(rec["start_bottom_center_mm"][:2], float)
    pB = np.array(rec["end_bottom_center_mm"][:2], float)
    nseg = 12
    for k in range(nseg):
        if k % 2 == 0:
            q0 = pA + (pB - pA) * (k / nseg)
            q1 = pA + (pB - pA) * ((k + 0.62) / nseg)
            draw.line([w2p(*q0), w2p(*q1)], fill=ACCENT_DEEP, width=1)

# 尺寸：顶部 8000；左侧 6800
y_top = top_px
dim_y = y_top - 30.0
for xw in (0.0, FX):
    xp = w2p(xw, 0)[0]
    draw.line([(xp, dim_y - 7), (xp, y_top - 5)], fill=MUTED, width=1)
dim_line(draw, (w2p(0, 0)[0], dim_y), (w2p(FX, 0)[0], dim_y), "8000 mm", font(21, True), color=INK, offset_text=(0, -18))

x_left = w2p(0, 0)[0]
x_dim = x_left - 23.0
dim_line(draw, (x_dim, w2p(0, 0)[1]), (x_dim, w2p(0, FY)[1]), "6800 mm", font(18, True), color=INK, rot=True, img=canvas, offset_text=(-20, 0), tick=6)

# 框架标注：文字放在白底圆角标签上，避免橙色对角带穿过文字。
f2_y1 = w2p(0, 3420)[1]
f2_y2 = f2_y1 + 21
f2_t1, f2_t2 = "F2 内框（固定参考）", "2400×1200 · Z 600–750"
f2_w = max(draw.textlength(f2_t1, font=font(16, True)), draw.textlength(f2_t2, font=font(13)))
draw.rounded_rectangle(
    (cx_plan - f2_w / 2 - 12, f2_y1 - 15, cx_plan + f2_w / 2 + 12, f2_y2 + 13),
    radius=9, fill=(247, 252, 250), outline=(143, 199, 183), width=1,
)
text(draw, (cx_plan, f2_y1), f2_t1, 16, True, TEAL_DEEP, "mm")
text(draw, (cx_plan, f2_y2), f2_t2, 13, False, TEAL_DEEP, "mm")

f1_y1 = w2p(0, 2080)[1] - 2
f1_y2 = f1_y1 + 29
f1_t1, f1_t2 = "F1 外框（固定参考）", "8000×6800 · RHS 50×150×2 · Z 0–150"
f1_w = max(draw.textlength(f1_t1, font=font(19, True)), draw.textlength(f1_t2, font=font(16)))
draw.rounded_rectangle(
    (cx_plan - f1_w / 2 - 14, f1_y1 - 17, cx_plan + f1_w / 2 + 14, f1_y2 + 15),
    radius=10, fill=(250, 252, 255), outline=(181, 198, 218), width=1,
)
text(draw, (cx_plan, f1_y1), f1_t1, 19, True, STEEL_DARK, "mm")
text(draw, (cx_plan, f1_y2), f1_t2, 16, False, STEEL_DARK, "mm")

# 底部图例/说明
ly = 738
draw.rounded_rectangle((1306, ly + 4, 1330, ly + 22), radius=4, fill=(243, 145, 60), outline=ACCENT_DEEP, width=1)
text(draw, (1339, ly), "橙色 = 主斜撑平面投影（100 宽对角带）", 17, True, ACCENT_DEEP)
assert 1339 + draw.textlength("橙色 = 主斜撑平面投影（100 宽对角带）", font=font(17, True)) <= 1875
ly += 33
text(draw, (1306, ly), "每角空档平面 2750×2750；四角完全对称。", 17, False, INK)
ly += 31
text(draw, (1306, ly), "F1：外包 8000×6800，壁厚 50；", 17, False, STEEL_DARK)
ly += 29
text(draw, (1306, ly), "F2：外包 2400×1200，壁厚 100；两框同心。", 17, False, TEAL_DEEP)
assert ly + 24 <= BY1

# ----------------------------------------------------------------------------
# ③ 底边定位与升程示意（左下）
# ----------------------------------------------------------------------------
card(draw, (40, 934, 936, 1366))
text(draw, (64, 948), "③ 底边定位与升程（SW 角沿对角面的示意）", 27, True, INK)
text(draw, (64, 988), "Z 向放大、非等比例；仅说明底边中线锚定、升程 600 与 Z=750 顶切", 17, False, MUTED)

sw = next(r for r in members if r["corner"] == "SW")
bb = sw["bbox_mm"]
mask = (
    (flat[:, 0] >= bb[0] - 0.01) & (flat[:, 0] <= bb[3] + 0.01)
    & (flat[:, 1] >= bb[1] - 0.01) & (flat[:, 1] <= bb[4] + 0.01)
)
sw_pts = flat[mask]
u_vals = (sw_pts[:, 0] + sw_pts[:, 1]) / math.sqrt(2.0)
uz_hull = convex_hull(list(zip(u_vals.tolist(), sw_pts[:, 2].tolist())))
uB = (2800.0 + 2800.0) / math.sqrt(2.0)
sx = (852.0 - 118.0) / uB
y_zero = 1284.0
sz = 0.27


def uz2p(u, z):
    return (118.0 + u * sx, y_zero - z * sz)


f1_box = (80.0, uz2p(0, 150)[1], uz2p(70.710678, 0)[0], y_zero)
f2_box = (uz2p(uB, 0)[0], uz2p(uB, 750)[1], 902.0, uz2p(uB, 0)[1])
draw.rounded_rectangle(f1_box, radius=4, fill=(198, 214, 232), outline=STEEL_DARK, width=2)
draw.rounded_rectangle(f2_box, radius=4, fill=(174, 223, 207), outline=TEAL_DARK, width=2)

poly = [uz2p(u, z) for u, z in uz_hull]
draw.polygon(poly, fill=(245, 147, 61))
draw.line(poly + [poly[0]], fill=ACCENT_DEEP, width=2)

xA = uz2p(70.710678, 0)[0]
xB = uz2p(uB, 0)[0]
dashed_hline(draw, xA, xB - 5, y_zero, fill=MUTED, width=1, dash=6, gap=5)
dim_x = xB - 34.0
draw.line([(dim_x, y_zero), (dim_x, y_zero - 600.0 * sz)], fill=ACCENT_DEEP, width=2)
arrowhead(draw, (dim_x, y_zero), 0, 1, size=10, half=4.5, fill=ACCENT_DEEP)
arrowhead(draw, (dim_x, y_zero - 600.0 * sz), 0, -1, size=10, half=4.5, fill=ACCENT_DEEP)
for yy in (y_zero, y_zero - 600.0 * sz):
    draw.line([(dim_x - 6, yy), (dim_x + 6, yy)], fill=ACCENT_DEEP, width=1)
text(draw, (dim_x - 15, (y_zero + y_zero - 600.0 * sz) / 2.0), "升程", 17, True, ACCENT_DEEP, "rm")
text(draw, (dim_x - 15, (y_zero + y_zero - 600.0 * sz) / 2.0 + 22), "600 mm", 19, True, ACCENT_DEEP, "rm")

text(draw, (104, f1_box[1] - 26), "F1", 17, True, STEEL_DARK, "mm")
text(draw, (878, f2_box[1] - 26), "F2", 17, True, TEAL_DARK, "mm")
text(draw, (292, 1174), "倾角 θ = %.3f°" % ANGLE, 18, True, ACCENT_DEEP)
text(draw, (652, 1092), "顶部 Z=750 削平", 16, True, ACCENT_DEEP)
draw.line([(760, 1104), (804, 1122)], fill=ACCENT_DEEP, width=1)

note = "底中线：F1 内角底点 (50,50,0) → F2 外角底点 (2800,2800,600) ｜ 截面刚体斜放、法向壁厚 2 mm"
assert 64 + draw.textlength(note, font=font(16)) <= 915
text(draw, (64, 1318), note, 16, False, INK)

# ----------------------------------------------------------------------------
# ④ 本版结果与边界（右下）
# ----------------------------------------------------------------------------
card(draw, (958, 934, 1898, 1366))
text(draw, (984, 948), "④ 本版结果与暂定边界", 27, True, INK)
text(draw, (984, 988), "四根主斜撑已建成；每根主斜撑后续各接四个次斜撑，本版尚未建", 17, True, ACCENT_DEEP)
assert 984 + draw.textlength("四根主斜撑已建成；每根主斜撑后续各接四个次斜撑，本版尚未建", font=font(17, True)) <= 1870

text(draw, (984, 1027), "几何与重量（按体积估重）", 17, True, STEEL_DARK)
rows = [
    ("规格", "RHS 100×150×2 · 4 根"),
    ("截面面积", "984 mm² / 根（壁厚 2）"),
    ("平面投影长", "3,889.087 mm（2750×2750）"),
    ("底中线三维长", "3,935.098 mm · 倾角 %.3f°" % ANGLE),
    ("单根", "3,793,912.91 mm³ · %.3f kg" % MASS_ONE),
    ("合计", "15,175,651.64 mm³ · %.3f kg" % TOTAL_MASS),
    ("校验", "%d / %d 通过 · FCStd / STEP 回读" % (N_CHECKS, N_CHECKS)),
]
ry = 1060
for key_, v_ in rows:
    assert draw.textlength(key_, font=font(16, True)) <= 116
    text(draw, (984, ry), key_, 16, True, MUTED)
    fnt = fit_font(draw, v_, 17, 1380 - 1105)
    text(draw, (1105, ry - 1), v_, 17, False, INK)
    assert 1105 + draw.textlength(v_, font=fnt) <= 1382
    ry += 32

draw.line([(1404, 1028), (1404, 1304)], fill=(224, 232, 242), width=1)

text(draw, (1430, 1027), "暂定假设 / 本版边界", 17, True, ACCENT_DEEP)
bullets = [
    "• 按新俯视图重排：F1 8000 沿 X、6800 沿 Y；",
    "  F2 2400×1200 同心；旧两版文件没有改动。",
    "• 底截面中心线：F1 内角底点 → F2 外角底点；",
    "  RHS 是刚体斜放，不是竖向剪切的歪方管。",
    "• 只对连接件自由切角，两框保持完整；",
    "  高于 Z=750 的微尖顶（自然 751.775）平切。",
    "• 仅按体积估重（7850 kg/m³），未计焊缝、",
    "  坡口、加工余量及损耗；角部为尖角。",
    "• 本版仅四根主斜撑；次斜撑及其余撑未建。",
]
by = 1060
for ln in bullets:
    fnt = fit_font(draw, ln, 16.5, 1870 - 1430)
    text(draw, (1430, by), ln, 16.5, False, INK)
    by += 27
assert by <= 1310, ("right bullets overflow", by)

draw.rounded_rectangle((984, 1295, 1380, 1335), radius=12, fill=ACCENT_SOFT, outline=None)
text(draw, (1000, 1315), "下一步：在每根主斜撑上各接 4 个次斜撑", 16, True, ACCENT_DEEP, "lm")

footer = "FreeCAD 26.3 B-rep · 单位 mm · 钢密度 7.85 g/cm³ · 本版仅 4 根主斜撑；框体为参考包络示意，不计入本版重量"
text(draw, (960, 1381), footer, 15, False, MUTED, "mm")

canvas.save(OUT, "PNG", optimize=True)
print("SAVED", OUT, os.path.getsize(OUT), "bytes", canvas.size)
print("PLAN_L3=%.6f ANGLE=%.6f PROJ_H=%.6f" % (PLAN_L, ANGLE, PROJ_H))
