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
# v2 data and layout (1920 x 1400)
# ----------------------------------------------------------------------------
HERE = os.path.dirname(os.path.abspath(__file__))
val = json.load(open(os.path.join(HERE, "validation.json"), "r", encoding="utf-8"))
assert val["ok"] and not val["failed_checks"]
members = val["members"]
assert len(members) == 4
N_CHECKS = len(val["checks"])
TOTAL_VOL = val["total_volume_mm3"]
TOTAL_MASS = val["total_mass_kg_steel"]
VOL_ONE = members[0]["volume_mm3"]
MASS_ONE = members[0]["mass_kg_steel"]
ADDED_VOL = val["total_added_volume_vs_v1_mm3"]
ADDED_MASS = val["total_added_mass_vs_v1_kg_steel"]
CONTACT_ONE = val["f2_actual_contact_area_all_four_mm2"] / 4.0
CONTACT_ALL = val["f2_actual_contact_area_all_four_mm2"]
CONTACT_SIDE = CONTACT_ONE / 2.0
BRACE_STL = os.path.join(HERE, "四根主斜撑_内三角节点_100x150x2.stl")
REF1_STL = os.path.join(HERE, "_ref_envelope_F1.stl")
REF2_STL = os.path.join(HERE, "_ref_envelope_F2.stl")
NODE_IMG = os.path.join(HERE, "上端节点放大_SW.png")
OLD_CLOSE = os.path.join(HERE, "上端节点对比_v1旧版.png")
NEW_CLOSE = os.path.join(HERE, "上端节点对比_v2新版.png")
OUT = os.path.join(HERE, "预览图.png")

W, H = 1920, 1400
canvas = Image.new("RGB", (W, H), BG)
draw = ImageDraw.Draw(canvas)

# ----------------------------------------------------------------------------
# Header
# ----------------------------------------------------------------------------
header_title = "第三步 · 四根主斜撑 v2（上端内三角焊接节点）"
header_sub = "下端外三角保持原样 ｜ F1 8000×6800、F2 2400×1200 不改 ｜ 四根斜撑上端改为内凹 V 口，包住 F2 外角"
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
text(draw, (68, 154), "① 总装轴测示意（橙色 = 新版四根主斜撑）", 28, True, INK)
text(draw, (68, 193), "从主斜撑一侧俯看，四个上端内三角节点清楚可见；F1 / F2 仅作固定位置参考", 17, False, MUTED)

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

view = np.array([-1.0, -1.0, 1.02])
iso, proj = render_scene(scene, base_col, view, (940, 520), margin=14, ss=2)
iso_left, iso_top = 70, 232
canvas.paste(iso, (iso_left, iso_top))
idraw = ImageDraw.Draw(canvas)

# Mark the southwest node whose close-up is shown in card (2).
sw = next(r for r in members if r["corner"] == "SW")
q = proj([(2800.0, 2800.0, 650.0)])[0]
qx, qy = q[0] + iso_left, q[1] + iso_top
idraw.ellipse((qx - 28, qy - 23, qx + 28, qy + 23), outline=ACCENT_DEEP, width=3)
lx, ly = qx + 62, qy - 72
idraw.rounded_rectangle((lx, ly, lx + 190, ly + 38), radius=17, fill=(255, 250, 244), outline=ACCENT_DEEP, width=2)
idraw.text((lx + 95, ly + 18), "② 上端内三角节点", font=font(17, True), fill=ACCENT_DEEP, anchor="mm")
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
# (2) Enlarged v2 upper joint (SW; other three are symmetric)
# ----------------------------------------------------------------------------
card(draw, (1040, 138, 1898, 838))
text(draw, (1064, 154), "② 上端节点放大 · SW（其余三角对称）", 28, True, INK)
text(draw, (1064, 193), "拆开看：F2 外角嵌入斜撑的内凹 V 口，两片外翼夹住相邻两条外侧面", 17, False, MUTED)
node_img = Image.open(NODE_IMG).convert("RGB")
node_img = node_img.resize((648, int(round(648 * node_img.height / node_img.width))), Image.LANCZOS)
canvas.paste(node_img, (1152, 226))
ny = 226 + node_img.height + 10
rows2 = [
    ("橙色", "斜撑 v2：两片外翼分别贴住 F2 相邻两根方管的外侧竖直面。"),
    ("青绿", "F2 外角被咬入 V 口；内凹口面与 F2 外表面实际贴合、没有穿入。"),
    ("实测", "外侧面接触 %.2f mm² / 根（每面 %.2f mm²）｜与 F1、F2 均零重叠。" % (CONTACT_ONE, CONTACT_SIDE)),
]
f2y = ny
for tag, line in rows2:
    fnt = fit_font(draw, line, 17.5, 1860 - 1142)
    text(draw, (1064, f2y + 1), tag, 17.5, True, ACCENT_DEEP if tag != "青绿" else TEAL_DEEP)
    text(draw, (1142, f2y), line, 17.5, False, INK)
    f2y += 29
assert f2y <= 807, ("card2 text overflow", f2y)
draw.rounded_rectangle((1064, f2y + 3, 1450, f2y + 41), radius=13, fill=ACCENT_SOFT)
text(draw, (1079, f2y + 22), "只改斜撑上端 · 下端外三角原样保留", 16, True, ACCENT_DEEP, "lm")
assert f2y + 41 <= 829

# ----------------------------------------------------------------------------
# (3) Old vs new upper joint top views, same camera and frame
# ----------------------------------------------------------------------------
card(draw, (40, 852, 960, 1366))
text(draw, (64, 866), "③ 新旧上端节点对照（SW 局部俯视放大）", 27, True, INK)
text(draw, (64, 906), "旧版是外凸尖，只碰 F2 外角竖线；新版把外角咬掉一个内三角，才有两翼面接触", 17, False, MUTED)
text(draw, (64, 938), "v1 旧版：外凸尖，仅棱线相碰", 17, True, MUTED)
text(draw, (490, 938), "v2 本版：内凹 V 口，两翼贴面", 17, True, ACCENT_DEEP)
for pth, dest in [(OLD_CLOSE, (64, 961)), (NEW_CLOSE, (490, 961))]:
    im = Image.open(pth).convert("RGB")
    im = im.resize((400, int(round(400 * im.height / im.width))), Image.LANCZOS)
    canvas.paste(im, dest)
_old_end = 961 + int(round(400 * Image.open(OLD_CLOSE).height / Image.open(OLD_CLOSE).width))
_new_end = 961 + int(round(400 * Image.open(NEW_CLOSE).height / Image.open(NEW_CLOSE).width))
text(draw, (64, _old_end + 6), "橙色进入 F2 外角内侧的部分不贴合", 16, False, INK)
text(draw, (490, _new_end + 6), "橙色沿 F2 两条外侧面包住外角（橙色为 v2）", 16, False, INK)
assert max(_old_end, _new_end) + 30 <= 1298
text(draw, (64, 1304), "相对 v1：每根在 F2 端仅新增橙色两片外翼（2 个实体），原杆身与 F1 端保留", 16.5, True, ACCENT_DEEP)
assert 64 + draw.textlength("相对 v1：每根在 F2 端仅新增橙色两片外翼（2 个实体），原杆身与 F1 端保留", font=font(16.5, True)) <= 935
text(draw, (64, 1336), "两图同视角、同放大比例；青绿为 F2 外包环示意（真实 F2 为壁厚 2 的薄壁管）。", 15, False, MUTED)

# ----------------------------------------------------------------------------
# (4) Numbers, validation and boundaries
# ----------------------------------------------------------------------------
card(draw, (980, 852, 1898, 1366))
text(draw, (1004, 866), "④ v2 结果、校验与边界", 27, True, INK)
text(draw, (1004, 906), "每根上端都有两翼贴合 F2；接触 ≠ 焊缝强度，本模型仍为几何方案", 17, True, ACCENT_DEEP)
rows = [
    ("单根 v2", "3,865,384.03 mm³ · 30.343 kg（RHS 100×150×2）"),
    ("四根合计", "15,461,536.13 mm³ · 121.373 kg（按 7,850 kg/m³）"),
    ("较 v1 新增", "+285,884.49 mm³ · +2.244 kg；只增 F2 端两翼，旧几何未削"),
    ("面接触", "%.2f mm²/根 · 四根合计 %.2f mm²（每面 %.2f mm²）" % (CONTACT_ONE, CONTACT_ALL, CONTACT_SIDE)),
    ("贴合情况", "每根同时接触 F1、F2；到两框表面最小距离均为 0，重叠体积均为 0"),
    ("实体质量", "每根单一有效闭合 Solid（15 面）；97 / 97 项检查通过，STEP 回读一致"),
    ("总装 12 件", "45,202,336.125 mm³ · 354.838 kg（F1+F2+4根v2斜撑）"),
]
ry = 944
for key_, v_ in rows:
    text(draw, (1004, ry), key_, 16.5, True, MUTED)
    fnt = fit_font(draw, v_, 17, 1878 - 1098)
    text(draw, (1098, ry - 1), v_, 17, False, INK)
    assert 1098 + draw.textlength(v_, font=fnt) <= 1882
    ry += 32
assert ry <= 1180
draw.line([(1004, ry + 2), (1874, ry + 2)], fill=(224, 232, 242), width=1)
by = ry + 12
bullets = [
    "• 作用范围：F1、F2 共 8 根框件完整不动，只对四根主斜撑的 F2 端自由切角。",
    "• 两端锚定沿用：F1 内角底点 → F2 外角底点 (Z=600)，Z=750 以上平切；底端不动。",
    "• 本版只做 4 根主斜撑：无次斜撑、无焊缝/坡口/余高/圆角/间隙，估重不含损耗涂层。",
    "• 出处：FreeCAD 26.3 B-rep，单位 mm；所有坐标、体积、接触面积以 validation.json 为准。",
]
for ln in bullets:
    fnt = fit_font(draw, ln, 15.8, 1872 - 1004)
    text(draw, (1004, by), ln, 15.8, False, INK)
    by += 26
assert by <= 1332, ("card4 bullets overflow", by)
draw.rounded_rectangle((1004, 1331, 1458, 1357), radius=10, fill=GREEN_BG)
text(draw, (1021, 1344), "两框完整 · 仅上端改形 · 四角面接触已实测", 15, True, GREEN, "lm")

footer = "FreeCAD 26.3 B-rep + AutoCAD 2025 · 单位 mm · 钢密度 7.85 g/cm³ · 本版仅 4 根主斜撑，F1/F2 为固定参考、不计入本版重量"
text(draw, (960, 1381), footer, 15, False, MUTED, "mm")
canvas.save(OUT, "PNG", optimize=True)
print("SAVED", OUT, os.path.getsize(OUT), "bytes", canvas.size)
print("v2 checks=%d volume=%.3f mass=%.3f contact=%.3f" % (N_CHECKS, TOTAL_VOL, TOTAL_MASS, CONTACT_ONE))
