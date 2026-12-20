# -*- coding: utf-8 -*-
r"""
make_preview.py — 从组合模型 STL 生成 1920x1420 预览图（预览图.png）。

四张卡片：
  ① 同一组合模型的整体轴测图（框架1 蓝灰，框架2 青绿，橙色 = 45° 拼角）；
  ② 俯视图（两框外包、净空、中心重合）；
  ③ X–Z 立面示意（框架2 底边比框架1 底边高 600，竖向净距 450）；
  ④ 关键参数、下料、体积与校验汇总。

只依赖 numpy + Pillow，不启动 FreeCAD / GUI。用法： python make_preview.py
"""
import os
import struct
import math
import json

import numpy as np
from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
STL = os.path.join(HERE, "双框架_6800x8000_2400x1200.stl")
OUT = os.path.join(HERE, "预览图.png")
VAL = os.path.join(HERE, "validation.json")

# ----------------------------------------------------------------------------
# 字体与配色
# ----------------------------------------------------------------------------
FONT_REG = r"C:\Windows\Fonts\msyh.ttc"
FONT_BOLD = r"C:\Windows\Fonts\msyhbd.ttc"


def font(size, bold=False):
    return ImageFont.truetype(FONT_BOLD if bold else FONT_REG, int(size))


INK = (27, 40, 58)
MUTED = (92, 108, 128)
ACCENT = (226, 122, 34)
ACCENT_DEEP = (162, 80, 16)
ACCENT_SOFT = (253, 232, 212)
STEEL_DARK = (72, 92, 116)
BORDER = (209, 218, 230)
BG = (243, 246, 250)
CARD = (255, 255, 255)
GREEN = (22, 128, 82)
GREEN_BG = (224, 244, 234)
STEEL_FILL = (184, 198, 214)
TEAL_DARK = (34, 122, 98)
TEAL_DEEP = (18, 104, 84)
TEAL_FILL = (122, 204, 178)
TEAL_TINT = (238, 249, 245)
TEAL_BORDER = (164, 212, 196)
BLUE_TINT = (243, 247, 253)
BLUE_BORDER = (208, 221, 237)
VERY_MUTED = (145, 160, 177)


# ----------------------------------------------------------------------------
# 1) 读 STL
# ----------------------------------------------------------------------------
def load_stl(path):
    data = open(path, "rb").read()
    n = struct.unpack_from("<I", data, 80)[0]
    dt = np.dtype([("normal", "<f4", (3,)), ("v", "<f4", (3, 3)), ("attr", "<u2")])
    arr = np.frombuffer(data, dtype=dt, count=n, offset=84)
    assert len(arr) == n
    return arr["v"].astype(np.float64)


# ----------------------------------------------------------------------------
# 2) 正交投影 + z-buffer 光栅器（2x 超采样），按高度区分两个框架的配色
# ----------------------------------------------------------------------------
def render_mesh(verts, view, size, bg=(252, 253, 255), margin=12, ss=2):
    W, H = size
    Ws, Hs = W * ss, H * ss
    v = np.asarray(view, float)
    v = v / np.linalg.norm(v)
    right = np.cross([0.0, 0.0, 1.0], v)
    right = right / np.linalg.norm(right)
    up = np.cross(v, right)

    n = len(verts)

    # 每面法线
    e1 = verts[:, 1] - verts[:, 0]
    e2 = verts[:, 2] - verts[:, 0]
    nrm = np.cross(e1, e2)
    nrm = nrm / np.linalg.norm(nrm, axis=1, keepdims=True)

    L = v + 0.30 * right + 0.55 * up
    L = L / np.linalg.norm(L)
    diff = np.clip(nrm @ L, 0.0, None)
    shade = 0.62 + 0.42 * diff

    centroid = verts.mean(axis=1)
    is_f2 = centroid[:, 2] > 500.0
    top = nrm[:, 2] > 0.9
    bottom = nrm[:, 2] < -0.9
    # 45° 拼角切面：法线水平、|nx|≈|ny|
    is_miter = (
        (np.abs(nrm[:, 2]) < 1e-3)
        & (np.abs(np.abs(nrm[:, 0]) - np.abs(nrm[:, 1])) < 1e-3)
        & (np.abs(nrm[:, 0]) > 0.5)
    )

    base = np.empty((n, 3), float)
    # 框架1（原有）：蓝灰
    base[~is_f2] = (156, 176, 198)
    base[(~is_f2) & top] = (202, 216, 231)
    base[(~is_f2) & bottom] = (132, 150, 170)
    # 框架2（新增）：青绿
    base[is_f2] = (88, 172, 146)
    base[is_f2 & top] = (158, 222, 198)
    base[is_f2 & bottom] = (52, 132, 110)
    # 两框的 45° 切面都用橙色强调
    base[is_miter] = (242, 150, 72)
    cols = np.clip(base * shade[:, None], 0, 255).astype(np.uint8)

    # 投影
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
        """世界坐标 -> 最终预览图的像素坐标（用于在轴测图上叠加拼缝线）。"""
        P = np.asarray(points, float).reshape(-1, 3)
        fx = (P @ right) * (scale / ss) + offx / ss
        fy = -(P @ up) * (scale / ss) + offy / ss
        return list(zip(fx.tolist(), fy.tolist()))

    info = {
        "tri_f1": int((~is_f2).sum()),
        "tri_f2": int(is_f2.sum()),
        "miter_f1": int(((~is_f2) & is_miter).sum()),
        "miter_f2": int((is_f2 & is_miter).sum()),
    }
    return out_img, project, info


# ----------------------------------------------------------------------------
# 3) 绘图小工具
# ----------------------------------------------------------------------------
def arrowhead(draw, tip, ux, uy, size=11, half=4.5, fill=INK):
    bx = tip[0] - ux * size
    by = tip[1] - uy * size
    px_, py_ = -uy, ux
    draw.polygon([tip, (bx + px_ * half, by + py_ * half), (bx - px_ * half, by - py_ * half)], fill=fill)


def dim_line(draw, p1, p2, text, fnt, color=INK, offset_text=(0, 0), rot=False, img=None, text_fill=None, tick=8):
    """p1,p2 为尺寸线两端像素坐标；两端画实心箭头；文字放在中点 + offset_text。"""
    x1, y1 = p1
    x2, y2 = p2
    draw.line([p1, p2], fill=color, width=2)
    dx, dy = x2 - x1, y2 - y1
    L = math.hypot(dx, dy)
    ux, uy = dx / L, dy / L
    arrowhead(draw, p1, -ux, -uy, fill=color)
    arrowhead(draw, p2, ux, uy, fill=color)
    for (px_, py_) in ((x1, y1), (x2, y2)):
        draw.line([(px_ - tick, py_ + tick), (px_ + tick, py_ - tick)], fill=color, width=2)
    cx, cy = (x1 + x2) / 2 + offset_text[0], (y1 + y2) / 2 + offset_text[1]
    fill = text_fill or color
    if rot:
        rotated_text(img, (cx, cy), text, fnt, fill)
    else:
        draw.text((cx, cy), text, font=fnt, fill=fill, anchor="mm")


def rotated_text(img, center, text, fnt, fill):
    bbox = fnt.getbbox(text)
    w, h = bbox[2] - bbox[0] + 8, bbox[3] - bbox[1] + 8
    tmp = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    ImageDraw.Draw(tmp).text((4, 4), text, font=fnt, fill=fill)
    tmp = tmp.rotate(90, expand=True)
    img.paste(tmp, (int(center[0] - tmp.width / 2), int(center[1] - tmp.height / 2)), tmp)


def card(draw, box, radius=18, fill=CARD, outline=BORDER):
    draw.rounded_rectangle(box, radius=radius, fill=fill, outline=outline, width=1)


def text(draw, xy, s, size=22, bold=False, fill=INK, anchor="la"):
    draw.text(xy, s, font=font(size, bold), fill=fill, anchor=anchor)


def dashed_vline(draw, x, y0, y1, fill=MUTED, width=1, dash=5, gap=4):
    y = y0
    while y < y1:
        draw.line([(x, y), (x, min(y + dash, y1))], fill=fill, width=width)
        y += dash + gap


def vdim(draw, x, y_top, y_bottom, color=INK):
    """竖向双箭头尺寸线（y_top < y_bottom），不含文字。"""
    draw.line([(x, y_top), (x, y_bottom)], fill=color, width=2)
    arrowhead(draw, (x, y_top), 0, -1, fill=color)
    arrowhead(draw, (x, y_bottom), 0, 1, fill=color)
    for yy in (y_top, y_bottom):
        draw.line([(x - 6, yy), (x + 6, yy)], fill=color, width=2)


def fit_font(draw, s, size, max_width, bold=False):
    """从 size 向下找能放进 max_width 的字号；找不到则断言失败。"""
    for sz in range(int(size), 9, -1):
        if draw.textlength(s, font=font(sz, bold)) <= max_width:
            return font(sz, bold)
    raise AssertionError(("text too wide for card", s, max_width))


# ----------------------------------------------------------------------------
# 4) 加载模型 & 校验数据
# ----------------------------------------------------------------------------
verts = load_stl(STL)
val = json.load(open(VAL, "r", encoding="utf-8"))
assert val["ok"] and not val["failed_checks"]
F1, F2 = val["frames"]
assert F1["key"] == "F1" and F2["key"] == "F2"
assert len(val["members"]) == 8
N_CHECKS = len(val["checks"])
TOTAL_VOL = val["measured_total_volume_mm3"]
TOTAL_MASS = val["mass_kg_steel_total"]
TOTAL_BLANK = sum(m["blank_length_mm"] for m in val["members"])

W, H = 1920, 1420
canvas = Image.new("RGB", (W, H), BG)
draw = ImageDraw.Draw(canvas)

# ----------------------------------------------------------------------------
# 页眉
# ----------------------------------------------------------------------------
header_title = "双框架组合 · 6800×8000 + 2400×1200 mm"
header_sub = "框架1 原有 RHS 50×150×2  ＋  框架2 新增 RHS 100×150×2 · 四角 45° 零间隙拼角 · FreeCAD 26.3 B-rep"
text(draw, (56, 24), header_title, 46, True, INK)
text(draw, (58, 91), header_sub, 21, False, MUTED)
htw = draw.textlength(header_title, font=font(46, True))
hsw = draw.textlength(header_sub, font=font(21))
print("header widths: title=%.1f subtitle=%.1f" % (htw, hsw))
assert 56 + htw <= 1370, ("header title too wide", htw)
assert 58 + hsw <= 1880, ("header subtitle too wide", hsw)

# 右侧两个标签
draw.rounded_rectangle((1404, 44, 1632, 92), radius=24, fill=(229, 237, 247), outline=None)
text(draw, (1518, 68), "8 根构件 · 两套外框", 21, True, (44, 74, 106), "mm")
draw.rounded_rectangle((1646, 44, 1864, 92), radius=24, fill=GREEN_BG, outline=None)
text(draw, (1755, 68), "校验 %d / %d 通过" % (N_CHECKS, N_CHECKS), 21, True, GREEN, "mm")

# ----------------------------------------------------------------------------
# ① 整体轴测图
# ----------------------------------------------------------------------------
card(draw, (40, 138, 1280, 882))
text(draw, (68, 156), "① 整体轴测图（同一组合模型）", 28, True, INK)
title1_w = draw.textlength("① 整体轴测图（同一组合模型）", font=font(28, True))
sub1 = "框架1 蓝灰（原有） ｜ 框架2 青绿（新增） ｜ 橙色 = 顶面 45° 拼角接缝"
sub1_x = 68 + title1_w + 22
sub1_size = 19
if sub1_x + draw.textlength(sub1, font=font(sub1_size)) > 1262:
    sub1_size = 18
    assert sub1_x + draw.textlength(sub1, font=font(sub1_size)) <= 1262, "iso subtitle too wide"
text(draw, (sub1_x, 164), sub1, sub1_size, False, MUTED)

view = np.array([1.0, -1.0, 1.02])
ISO_BOX = (66, 210)
iso_w, iso_h = 1184, 622
iso, proj, iso_info = render_mesh(verts, view, (iso_w, iso_h), margin=10)
print("iso mesh info:", iso_info)
assert iso_info["tri_f1"] + iso_info["tri_f2"] == len(verts) == 256
assert iso_info["tri_f2"] > 0 and iso_info["miter_f2"] > 0
idraw = ImageDraw.Draw(iso)

# 框架1 的顶面 45° 拼缝（z=150，底宽 50）
for (x0, y0, x1, y1) in [
    (0, 0, 50, 50),
    (0, 8000, 50, 7950),
    (6800, 0, 6750, 50),
    (6800, 8000, 6750, 7950),
]:
    pts = proj([(x0, y0, 150.0), (x1, y1, 150.0)])
    idraw.line(pts, fill=ACCENT, width=3)

# 框架2 的顶面 45° 拼缝（z=750，底宽 100）
for (x0, y0, x1, y1) in [
    (2200, 3400, 2300, 3500),
    (2200, 4600, 2300, 4500),
    (4600, 3400, 4500, 3500),
    (4600, 4600, 4500, 4500),
]:
    pts = proj([(x0, y0, 750.0), (x1, y1, 750.0)])
    idraw.line(pts, fill=ACCENT, width=3)

canvas.paste(iso, ISO_BOX)

# 轴测图下方图例
leg_y = 849
lx = 86
draw.rounded_rectangle((lx, leg_y + 1, lx + 24, leg_y + 19), radius=4, fill=STEEL_FILL, outline=STEEL_DARK, width=1)
text(draw, (lx + 33, leg_y - 3), "框架1（原有）· 6800×8000 · Z 0–150", 18, False, STEEL_DARK)
lx2 = 470
draw.rounded_rectangle((lx2, leg_y + 1, lx2 + 24, leg_y + 19), radius=4, fill=TEAL_FILL, outline=TEAL_DARK, width=1)
text(draw, (lx2 + 33, leg_y - 3), "框架2（新增）· 2400×1200 · Z 600–750", 18, True, TEAL_DEEP)
lx3 = 930
draw.line([(lx3, leg_y + 10), (lx3 + 36, leg_y + 10)], fill=ACCENT, width=5)
text(draw, (lx3 + 46, leg_y - 3), "45° 拼角接缝（顶面）", 18, False, MUTED)
assert lx3 + 46 + draw.textlength("45° 拼角接缝（顶面）", font=font(18)) <= 1262

# ----------------------------------------------------------------------------
# ② 俯视图（XY 平面，两框同比例、同中心）
# ----------------------------------------------------------------------------
card(draw, (1300, 138, 1890, 882))
text(draw, (1322, 156), "② 俯视图（XY 投影）", 28, True, INK)
text(draw, (1322, 194), "外包、内净空与标高一览 · 同比例 · 两框中心重合", 18, False, MUTED)

FX, FY, SW, SH, T = 6800.0, 8000.0, 50.0, 150.0, 2.0
F2FX, F2FY, F2W, F2H = 2400.0, 1200.0, 100.0, 150.0
F2OX, F2OY, F2OZ = 2200.0, 3400.0, 600.0
s = 0.056
ox, oy = 1430.0, 812.0


def w2p(x, y):
    return (ox + x * s, oy - y * s)


# 框架1：外轮廓 + 内净空
draw.rectangle([w2p(0, FY), w2p(FX, 0)], fill=STEEL_FILL, outline=STEEL_DARK, width=2)
draw.rectangle([w2p(SW, FY - SW), w2p(FX - SW, SW)], fill=CARD, outline=(110, 128, 150), width=1)
for (x0, y0, x1, y1) in [
    (0, 0, SW, SW),
    (0, FY, SW, FY - SW),
    (FX, 0, FX - SW, SW),
    (FX, FY, FX - SW, FY - SW),
]:
    draw.line([w2p(x0, y0), w2p(x1, y1)], fill=ACCENT, width=3)
for (xw, yw) in [(0, 0), (0, FY), (FX, 0), (FX, FY)]:
    cxp, cyp = w2p(xw, yw)
    draw.ellipse((cxp - 5, cyp - 5, cxp + 5, cyp + 5), outline=ACCENT, width=2)

# 框架2：外轮廓 + 内净空（居中，位于框架1 的净空投影内）
draw.rectangle([w2p(F2OX, F2OY + F2FY), w2p(F2OX + F2FX, F2OY)], fill=TEAL_FILL, outline=TEAL_DARK, width=2)
draw.rectangle([w2p(F2OX + F2W, F2OY + F2FY - F2W), w2p(F2OX + F2FX - F2W, F2OY + F2W)], fill=CARD, outline=(80, 146, 128), width=1)
for (x0, y0, x1, y1) in [
    (F2OX, F2OY, F2OX + F2W, F2OY + F2W),
    (F2OX, F2OY + F2FY, F2OX + F2W, F2OY + F2FY - F2W),
    (F2OX + F2FX, F2OY, F2OX + F2FX - F2W, F2OY + F2W),
    (F2OX + F2FX, F2OY + F2FY, F2OX + F2FX - F2W, F2OY + F2FY - F2W),
]:
    draw.line([w2p(x0, y0), w2p(x1, y1)], fill=ACCENT, width=3)
for (xw, yw) in [
    (F2OX, F2OY),
    (F2OX, F2OY + F2FY),
    (F2OX + F2FX, F2OY),
    (F2OX + F2FX, F2OY + F2FY),
]:
    cxp, cyp = w2p(xw, yw)
    draw.ellipse((cxp - 4, cyp - 4, cxp + 4, cyp + 4), outline=ACCENT, width=2)

# 两框中心：F2 的内净空中心
cxw, cyw = (F2OX + F2FX / 2.0, F2OY + F2FY / 2.0)
cpx, cpy = w2p(cxw, cyw)
text(draw, (cpx, cpy - 9), "中心重合", 18, True, (55, 74, 98), "mm")
text(draw, (cpx, cpy + 12), "(3400, 4000)", 16, False, (55, 74, 98), "mm")

# 顶部 6800 尺寸
y_top = w2p(0, FY)[1]
y_dim = y_top - 42
for xw in (0, FX):
    xp = w2p(xw, 0)[0]
    draw.line([(xp, y_dim - 8), (xp, y_top - 5)], fill=MUTED, width=1)
dim_line(draw, (w2p(0, 0)[0], y_dim), (w2p(FX, 0)[0], y_dim), "6800 mm", font(21, True), color=INK, offset_text=(0, -18))

# 左侧 8000 尺寸
x_left = w2p(0, 0)[0]
x_dim = x_left - 42
p_top = w2p(0, FY)[1]
p_bot = w2p(0, 0)[1]
for yp in (p_top, p_bot):
    draw.line([(x_dim - 8, yp), (x_left - 5, yp)], fill=MUTED, width=1)
dim_line(draw, (x_dim, p_bot), (x_dim, p_top), "8000 mm", font(21, True), color=INK, rot=True, img=canvas, offset_text=(-24, 0))

# 框架2 的 2400 / 1200 尺寸
f2_left, f2_top = w2p(F2OX, F2OY + F2FY)
f2_right, f2_bottom = w2p(F2OX + F2FX, F2OY)
f2_dim_y = f2_top - 30
for xp in (f2_left, f2_right):
    draw.line([(xp, f2_dim_y - 6), (xp, f2_top - 3)], fill=TEAL_DARK, width=1)
dim_line(draw, (f2_left, f2_dim_y), (f2_right, f2_dim_y), "2400 mm", font(18, True), color=TEAL_DEEP, offset_text=(0, -15), tick=6)
f2_dim_x = f2_right + 27
for yp in (f2_top, f2_bottom):
    draw.line([(f2_right + 3, yp), (f2_dim_x + 6, yp)], fill=TEAL_DARK, width=1)
dim_line(draw, (f2_dim_x, f2_bottom), (f2_dim_x, f2_top), "1200 mm", font(18, True), color=TEAL_DEEP, rot=True, img=canvas, offset_text=(24, 0), tick=6)

# 两框文字标注（均写在框架1 的白色内净空区）
text(draw, (cpx, f2_bottom + 28), "框架2（新增）", 19, True, TEAL_DEEP, "mm")
text(draw, (cpx, f2_bottom + 53), "RHS 100×150×2 · Z 600–750", 17, False, TEAL_DEEP, "mm")
text(draw, (cpx, f2_bottom + 94), "框架1（原有）", 19, True, STEEL_DARK, "mm")
text(draw, (cpx, f2_bottom + 119), "RHS 50×150×2 · Z 0–150", 17, False, STEEL_DARK, "mm")

# 卡片底部图例
leg2_y = 846
draw.rounded_rectangle((1322, leg2_y, 1343, leg2_y + 18), radius=3, fill=STEEL_FILL, outline=STEEL_DARK, width=1)
text(draw, (1351, leg2_y - 3), "框架1（原有）", 18, False, STEEL_DARK)
draw.rounded_rectangle((1487, leg2_y, 1508, leg2_y + 18), radius=3, fill=TEAL_FILL, outline=TEAL_DARK, width=1)
text(draw, (1516, leg2_y - 3), "框架2（新增）", 18, True, TEAL_DEEP)
draw.line([(1668, leg2_y + 9), (1702, leg2_y + 9)], fill=ACCENT, width=5)
text(draw, (1712, leg2_y - 3), "45° 拼缝", 18, False, MUTED)
assert 1712 + draw.textlength("45° 拼缝", font=font(18)) <= 1872

# ----------------------------------------------------------------------------
# ③ 竖向定位：X–Z 立面示意（Z 向按示意放大）
# ----------------------------------------------------------------------------
card(draw, (40, 902, 930, 1388))
text(draw, (64, 916), "③ 竖向定位（X–Z 立面示意）", 28, True, INK)
text(draw, (64, 954), "X–Z 示意（Z 向放大）· 橙色标示底边高差 600 mm", 18, False, MUTED)

# X 向比例 0.094，Z 向比例 0.30
x0, yz0 = 95.0, 1270.0
sx, sz = 0.094, 0.30
x_right = x0 + FX * sx
y_f1_bot = yz0
y_f1_top = yz0 - 150.0 * sz
y_f2_bot = yz0 - 600.0 * sz
y_f2_top = yz0 - 750.0 * sz
f2x0 = x0 + F2OX * sx
f2x1 = x0 + (F2OX + F2FX) * sx
cx3 = x0 + (FX / 2.0) * sx

# 框架2 标题（在条形上方）
text(draw, (cx3, 994), "框架2（新增）· 外包 2400×1200×150 mm", 21, True, TEAL_DEEP, "mm")
text(draw, (cx3, 1019), "底宽 100 × 高 150 × 壁厚 2 · Z 600 → 750", 17, False, TEAL_DARK, "mm")

# 两根方管的 X–Z 投影
draw.rectangle([x0, y_f1_top, x_right, y_f1_bot], fill=STEEL_FILL, outline=STEEL_DARK, width=2)
draw.rectangle([f2x0, y_f2_top, f2x1, y_f2_bot], fill=TEAL_FILL, outline=TEAL_DARK, width=2)
text(draw, (cx3, (y_f1_top + y_f1_bot) / 2 + 1), "框架1（原有）· RHS 50×150×2 · Z 0 → 150", 18, True, (39, 59, 84), "mm")
text(draw, ((f2x0 + f2x1) / 2, (y_f2_top + y_f2_bot) / 2 + 1), "RHS 100×150×2", 18, True, (22, 82, 67), "mm")

# 竖向净距 450（框架1 顶 Z=150 → 框架2 底 Z=600）
x450 = 560.0
draw.line([(f2x1, y_f2_bot), (x450 + 8, y_f2_bot)], fill=VERY_MUTED, width=1)
vdim(draw, x450, y_f2_bot, y_f1_top, color=INK)
# 标签略向上移，避开右侧「底边高差 600」橙色标签
label450_y = 1132
text(draw, (x450 + 15, label450_y), "竖向净距 450 mm", 19, True, INK, "lm")
bbox450 = draw.textbbox((x450 + 15, label450_y), "竖向净距 450 mm", font=font(19, True), anchor="lm")

# 底边高差 600（框架1 底 Z=0 → 框架2 底 Z=600）
x600 = 902.0
draw.line([(f2x1, y_f2_bot), (x600 + 8, y_f2_bot)], fill=VERY_MUTED, width=1)
draw.line([(x_right, y_f1_bot), (x600 + 8, y_f1_bot)], fill=VERY_MUTED, width=1)
vdim(draw, x600, y_f2_bot, y_f1_bot, color=ACCENT_DEEP)
label600 = "底边高差 600 mm"
tw600 = draw.textlength(label600, font=font(20, True))
pill_top, pill_bottom = 1157, 1196
pill_right = 884
draw.rounded_rectangle((pill_right - tw600 - 26, pill_top, pill_right, pill_bottom), radius=10, fill=ACCENT_SOFT, outline=(229, 177, 124), width=1)
text(draw, (pill_right - 13, (pill_top + pill_bottom) / 2), label600, 20, True, ACCENT_DEEP, "rm")
if not (bbox450[2] < pill_right - tw600 - 26 or bbox450[3] < pill_top):
    raise AssertionError(("450 label collides with 600 pill", bbox450, (pill_right - tw600 - 26, pill_top)))

# 底部 6800 尺寸
y_bot_dim = 1320.0
for xp in (x0, x_right):
    draw.line([(xp, y_f1_bot + 3), (xp, y_bot_dim + 10)], fill=MUTED, width=1)
dim_line(draw, (x0, y_bot_dim), (x_right, y_bot_dim), "6800 mm", font(22, True), color=INK, offset_text=(0, -18))

note3 = "注：600 = 框架2 底 Z600 − 框架1 底 Z0；450 = 框架2 底 − 框架1 顶。Z 向按示意放大。"
fnt_note3 = fit_font(draw, note3, 17, 852, bold=False)
draw.text((64, 1361), note3, font=fnt_note3, fill=MUTED, anchor="la")
print("card3 note font:", fnt_note3.size, "pill width:", tw600)
assert pill_right - tw600 - 26 >= 500, "600 pill too far left"

# ----------------------------------------------------------------------------
# ④ 关键参数与校验
# ----------------------------------------------------------------------------
card(draw, (950, 902, 1890, 1388))
text(draw, (976, 916), "④ 关键参数与校验", 28, True, INK)
text(draw, (1866, 933), "框架2 按 2400 沿 X、1200 沿 Y 建模", 18, False, MUTED, "rm")
assert 976 + draw.textlength("④ 关键参数与校验", font=font(28, True)) + 20 <= 1500


def spec_subcard(x0, y0, x1, y1, title, spec, rows, tint, outline_col, title_col, accent_bg, accent_fg):
    draw.rounded_rectangle((x0, y0, x1, y1), radius=14, fill=tint, outline=outline_col, width=1)
    # 标题左侧的彩色小色块
    draw.rounded_rectangle((x0 + 16, y0 + 17, x0 + 22, y0 + 39), radius=3, fill=accent_fg)
    text(draw, (x0 + 30, y0 + 12), title, 22, True, title_col)
    text(draw, (x1 - 16, y0 + 17), spec, 18, True, title_col, "ra")
    ry = y0 + 50
    for i, (k, v) in enumerate(rows):
        label_fnt = font(17, True)
        value_fnt = font(18, False)
        text(draw, (x0 + 18, ry), k, 17, True, MUTED)
        vx = x0 + 88
        maxw = x1 - 14 - vx
        vw = draw.textlength(v, font=value_fnt)
        if vw > maxw:
            # 当前版本的字号已校准；若将来改文案，则自动降 1 号并告警
            value_fnt = font(17, False)
            vw = draw.textlength(v, font=value_fnt)
            print("WARN shrink value font:", v)
        assert vx + vw <= x1 - 10, ("spec row too wide", v, vw, maxw)
        text(draw, (vx, ry - 1), v, value_fnt.size, False, accent_fg if i == 0 else INK)
        ry += 29


rows_f1 = [
    ("截面", "底宽 50 × 高 150 × 壁厚 2 mm"),
    ("外包", "6800 × 8000 × 150 mm"),
    ("标高", "底 Z 0 / 顶 Z 150 mm"),
    ("中心", "(3400, 4000) mm"),
    ("下料", "2×6800 + 2×8000 = 29.6 m"),
    ("体积·重", "23,049,600 mm³ · 180.94 kg"),
]
rows_f2 = [
    ("截面", "底宽 100 × 高 150 × 壁厚 2 mm"),
    ("外包", "2400 × 1200 × 150 mm"),
    ("标高", "底 Z 600 / 顶 Z 750 mm"),
    ("中心", "(3400, 4000) mm · 与框架1 重合"),
    ("下料", "2×2400 + 2×1200 = 7.2 m"),
    ("体积·重", "6,691,200 mm³ · 52.53 kg"),
]
spec_subcard(972, 960, 1402, 1208, "框架1（原有）", "RHS 50×150×2", rows_f1,
             BLUE_TINT, BLUE_BORDER, (44, 74, 106), BLUE_TINT, (44, 74, 106))
spec_subcard(1420, 960, 1868, 1208, "框架2（新增）", "RHS 100×150×2", rows_f2,
             TEAL_TINT, TEAL_BORDER, TEAL_DEEP, TEAL_TINT, TEAL_DEEP)

# 合计条
summary = "合计  8 根 · 下料 36.8 m · 体积 29,740,800 mm³（29.74 L）· 估重 233.47 kg（钢）"
draw.rounded_rectangle((972, 1220, 1868, 1272), radius=12, fill=(233, 241, 250), outline=(186, 205, 224), width=1)
sum_w = draw.textlength(summary, font=font(20, True))
assert sum_w <= 866, ("summary too wide", sum_w)
text(draw, (1420, 1246), summary, 20, True, INK, "mm")

notes4 = [
    ("拼角：8 根构件两端均 45° 整面斜切，零间隙；每框融合成 1 个有效连通实体，两框为 2 个分离实体。", MUTED, False),
    ("定位：两框 XY 中心重合 (3400, 4000)；底边高差 600 mm；竖向净距 450 mm；最小实体距离 ≈ 2196.59 mm。", MUTED, False),
    ("校验 99/99 通过：尺寸、体积、零相交、STEP/FCStd 回读一致；估重按钢 7850 kg/m³，未含焊缝、支撑。", GREEN, True),
]
ny4 = 1280
for i, (line, col, bold) in enumerate(notes4):
    fnt4 = fit_font(draw, line, 17, 874, bold=bold)
    text(draw, (972, ny4), line, fnt4.size, bold, col)
    print("card4 note %d font=%d width=%.1f" % (i + 1, fnt4.size, draw.textlength(line, font=fnt4)))
    ny4 += 28

# 页脚
text(draw, (56, 1392), "FreeCAD 26.3.0 · 2026-12-20 · 参数化：改 params.json → freecadcmd build_combined.py 重算", 18, False, MUTED)
foot_right = "FCStd ｜ STEP ｜ STL ｜ 下料清单.csv ｜ validation.json"
text(draw, (1864, 1392), foot_right, 18, False, MUTED, "ra")
assert 56 + draw.textlength("FreeCAD 26.3.0 · 2026-12-20 · 参数化：改 params.json → freecadcmd build_combined.py 重算", font=font(18)) + 20 < 1864 - draw.textlength(foot_right, font=font(18)), "footer collides"

canvas.save(OUT, format="PNG", optimize=True)
print("saved", OUT, canvas.size, os.path.getsize(OUT), "bytes")
print("checks=%d total_vol=%s total_mass=%.2f total_blank=%.1f" % (N_CHECKS, "{:,.0f}".format(TOTAL_VOL), TOTAL_MASS, TOTAL_BLANK))
