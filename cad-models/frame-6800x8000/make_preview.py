# -*- coding: utf-8 -*-
"""
make_preview.py — 从 FreeCAD 导出的 STL 生成 1920x1420 预览图（预览图.png）。

不依赖 OpenGL / GUI：一个简单的正交投影 + z-buffer 光栅器即可把
128 个三角面（4 根平面多面体方管）渲染成带明暗的轴测图；
俯视图与 45° 拼角截面详图直接用几何关系矢量绘制。
用法： python make_preview.py
"""
import os
import struct
import math
import json

import numpy as np
from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
STL = os.path.join(HERE, "方管框架_6800x8000.stl")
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
ACCENT_SOFT = (253, 232, 212)
STEEL_DARK = (72, 92, 116)
BORDER = (209, 218, 230)
BG = (243, 246, 250)
CARD = (255, 255, 255)
GREEN = (22, 128, 82)
GREEN_BG = (224, 244, 234)
STEEL_FILL = (184, 198, 214)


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
# 2) 正交投影 + z-buffer 光栅器（2x 超采样）
# ----------------------------------------------------------------------------
def render_mesh(verts, view, size, bg=(252, 253, 255), margin=16, ss=2):
    W, H = size
    Ws, Hs = W * ss, H * ss
    v = np.asarray(view, float)
    v = v / np.linalg.norm(v)
    right = np.cross([0.0, 0.0, 1.0], v)
    right = right / np.linalg.norm(right)
    up = np.cross(v, right)

    n = len(verts)

    # 每面法线、颜色
    e1 = verts[:, 1] - verts[:, 0]
    e2 = verts[:, 2] - verts[:, 0]
    nrm = np.cross(e1, e2)
    nrm = nrm / np.linalg.norm(nrm, axis=1, keepdims=True)

    L = v + 0.30 * right + 0.55 * up
    L = L / np.linalg.norm(L)
    diff = np.clip(nrm @ L, 0.0, None)
    shade = 0.62 + 0.42 * diff

    top = nrm[:, 2] > 0.9
    bottom = nrm[:, 2] < -0.9
    # 45° 拼角切面：法线水平、|nx|≈|ny|
    is_miter = (np.abs(nrm[:, 2]) < 1e-3) & (np.abs(np.abs(nrm[:, 0]) - np.abs(nrm[:, 1])) < 1e-3) & (np.abs(nrm[:, 0]) > 0.5)

    base = np.empty((n, 3), float)
    base[:] = (156, 176, 198)
    base[top] = (202, 216, 231)
    base[bottom] = (132, 150, 170)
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
        """世界坐标 -> 最终预览图的像素坐标（用于在轴测图上叠加接缝线）。"""
        P = np.asarray(points, float).reshape(-1, 3)
        fx = (P @ right) * (scale / ss) + offx / ss
        fy = -(P @ up) * (scale / ss) + offy / ss
        return list(zip(fx.tolist(), fy.tolist()))

    return out_img, project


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
    # 端部短斜线（建筑尺寸标注的 45° 短线）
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


# ----------------------------------------------------------------------------
# 4) 加载模型 & 校验数据
# ----------------------------------------------------------------------------
verts = load_stl(STL)
val = json.load(open(VAL, "r", encoding="utf-8"))
assert val["ok"] and not val["failed_checks"]

W, H = 1920, 1420
canvas = Image.new("RGB", (W, H), BG)
draw = ImageDraw.Draw(canvas)

# ----------------------------------------------------------------------------
# 页眉
# ----------------------------------------------------------------------------
text(draw, (56, 28), "方管外框 6800 × 8000 mm", 48, True, INK)
text(draw, (58, 92), "RHS 50×150×2 · 四角 45° 零间隙拼角 · 直角不圆角 · FreeCAD 26.3 B-rep", 22, False, MUTED)
# 右侧两个小标签
draw.rounded_rectangle((1392, 44, 1622, 92), radius=24, fill=(229, 237, 247), outline=None)
text(draw, (1507, 68), "4 根构件 · 整面斜切", 21, True, (44, 74, 106), "mm")
draw.rounded_rectangle((1640, 44, 1864, 92), radius=24, fill=GREEN_BG, outline=None)
text(draw, (1752, 68), "校验 37 / 37 通过", 21, True, GREEN, "mm")

# ----------------------------------------------------------------------------
# ① 整体轴测图
# ----------------------------------------------------------------------------
card(draw, (40, 140, 1320, 840))
text(draw, (70, 158), "① 整体轴测图", 28, True, INK)
text(draw, (252, 166), "（从东南上方看的真实 B-rep 几何；橙色 = 顶面的 45° 拼角接缝）", 19, False, MUTED)

view = np.array([1.0, -1.0, 1.02])
iso, proj = render_mesh(verts, view, (1240, 610), margin=10)
# 在顶面沿四角的 45° 拼缝叠加橙色线（外角 -> 净空内角，z = 150）
idraw = ImageDraw.Draw(iso)
for (x0, y0, x1, y1) in [
    (0, 0, 50, 50),
    (0, 8000, 50, 7950),
    (6800, 0, 6750, 50),
    (6800, 8000, 6750, 7950),
]:
    pts = proj([(x0, y0, 150.0), (x1, y1, 150.0)])
    idraw.line(pts, fill=ACCENT, width=3)
canvas.paste(iso, (60, 208))

# 右下角小图例
lx, ly = 1076, 762
draw.line([(lx, ly), (lx + 34, ly)], fill=ACCENT, width=6)
text(draw, (lx + 44, ly - 12), "45° 拼角接缝", 19, False, MUTED)

# ----------------------------------------------------------------------------
# ② 俯视图
# ----------------------------------------------------------------------------
cx0, cy0, cx1, cy1 = 1330, 140, 1890, 840
card(draw, (cx0, cy0, cx1, cy1))
text(draw, (1352, 158), "② 俯视图（平面）", 28, True, INK)
text(draw, (1352, 197), "外包 6800 × 8000 · 净空 6700 × 7900", 18, False, MUTED)

FX, FY, SW = 6800.0, 8000.0, 50.0
s = 0.058
ox, oy = 1450.0, 765.0            # 世界 (0,0) -> 像素


def w2p(x, y):
    return (ox + x * s, oy - y * s)


# 外轮廓矩形 + 内净空镂空
p_a = w2p(0, FY)
p_b = w2p(FX, 0)
draw.rectangle([p_a, p_b], fill=STEEL_FILL, outline=STEEL_DARK, width=2)
q_a = w2p(SW, FY - SW)
q_b = w2p(FX - SW, SW)
draw.rectangle([q_a, q_b], fill=CARD, outline=(110, 128, 150), width=1)

# 四个角的 45° 拼缝（外角 -> 内角）
for (x0, y0, x1, y1) in [
    (0, 0, SW, SW),
    (0, FY, SW, FY - SW),
    (FX, 0, FX - SW, SW),
    (FX, FY, FX - SW, FY - SW),
]:
    draw.line([w2p(x0, y0), w2p(x1, y1)], fill=ACCENT, width=3)
# 四角加橙色小圈，方便在 50mm 的细环带上找到拼缝标记
for (xw, yw) in [(0, 0), (0, FY), (FX, 0), (FX, FY)]:
    cxp, cyp = w2p(xw, yw)
    draw.ellipse((cxp - 5, cyp - 5, cxp + 5, cyp + 5), outline=ACCENT, width=2)

# 净空文字
mid = w2p(FX / 2, FY / 2)
text(draw, (mid[0], mid[1] - 16), "净 空", 23, True, (110, 126, 146), "mm")
text(draw, (mid[0], mid[1] + 20), "6700 × 7900", 27, True, (55, 74, 98), "mm")

# 顶部 6800 尺寸
y_top = w2p(0, FY)[1]          # 296
y_dim = y_top - 52
for xw in (0, FX):
    xp = w2p(xw, 0)[0]
    draw.line([(xp, y_dim - 8), (xp, y_top - 5)], fill=MUTED, width=1)
dim_line(draw, (w2p(0, 0)[0], y_dim), (w2p(FX, 0)[0], y_dim), "6800 mm", font(22, True), color=INK, offset_text=(0, -17))

# 左侧 8000 尺寸
x_left = w2p(0, 0)[0]          # 1450
x_dim = x_left - 42
p_top = w2p(0, FY)[1]
p_bot = w2p(0, 0)[1]
for yp in (p_top, p_bot):
    draw.line([(x_dim - 8, yp), (x_left - 5, yp)], fill=MUTED, width=1)
dim_line(draw, (x_dim, p_bot), (x_dim, p_top), "8000 mm", font(22, True), color=INK, rot=True, img=canvas, offset_text=(-24, 0))

# 卡片底部图例 / 说明
ly2 = 792
draw.line([(1360, ly2), (1394, ly2)], fill=ACCENT, width=4)
text(draw, (1404, ly2 - 12), "45° 拼缝 × 4（零间隙）", 19, False, MUTED)
text(draw, (1660, ly2 - 12), "50×150×2", 19, True, (70, 90, 112))

# ----------------------------------------------------------------------------
# ③ 左下角拼角截面放大（Z = 75 mm 水平切片）
# ----------------------------------------------------------------------------
card(draw, (40, 860, 930, 1380))
text(draw, (64, 876), "③ 左下角拼角放大", 28, True, INK)
text(draw, (300, 885), "（Z = 75 mm 水平截面 · 橙色为两根方管的 45° 拼缝）", 19, False, MUTED)

S = 2.65
DX0, DY0 = 105.0, 1345.0        # 世界 (0,0) -> 像素
CLIP = 150.0


def s2p(x, y):
    return (DX0 + x * S, DY0 - y * S)


# 南侧 X 向方管：外包梯形（截到 x<=150）与内腔
south_outer = [(0, 0), (CLIP, 0), (CLIP, 50), (50, 50)]
south_cav = [(2, 2), (CLIP, 2), (CLIP, 48), (48, 48)]
west_outer = [(0, 0), (50, 50), (50, CLIP), (0, CLIP)]
west_cav = [(2, 2), (48, 48), (48, CLIP), (2, CLIP)]

draw.polygon([s2p(*p) for p in south_outer], fill=STEEL_FILL)
draw.polygon([s2p(*p) for p in west_outer], fill=STEEL_FILL)
# 外轮廓
for poly in (south_outer, west_outer):
    draw.line([s2p(*p) for p in poly] + [s2p(*poly[0])], fill=STEEL_DARK, width=2)
# 内腔镂空
draw.polygon([s2p(*p) for p in south_cav], fill=CARD)
draw.polygon([s2p(*p) for p in west_cav], fill=CARD)
for poly in (south_cav, west_cav):
    draw.line([s2p(*p) for p in poly] + [s2p(*poly[0])], fill=(120, 138, 160), width=1)
# 45° 拼缝（两根管的切面重合处）
draw.line([s2p(0, 0), s2p(50, 50)], fill=ACCENT, width=4)

# 标注
# 拼缝引线
px_seam = s2p(28, 28)
draw.line([px_seam, (555, 1006)], fill=ACCENT, width=2)
draw.ellipse((px_seam[0] - 4, px_seam[1] - 4, px_seam[0] + 4, px_seam[1] + 4), fill=ACCENT)
text(draw, (565, 994), "45° 拼缝，零间隙", 21, True, ACCENT)

# 壁厚引线（西侧方管外侧壁，2mm 宽）
px_wall = s2p(1.0, 108.0)
draw.line([px_wall, (555, 1064)], fill=INK, width=2)
draw.ellipse((px_wall[0] - 3, px_wall[1] - 3, px_wall[0] + 3, px_wall[1] + 3), fill=INK)
text(draw, (565, 1052), "外侧壁厚 2 mm（中空内腔）", 21, False, INK)

# 内腔标注
px_cav = s2p(100.0, 25.0)
text(draw, (px_cav[0], px_cav[1]), "南侧方管内腔（中空）", 19, False, (120, 134, 150), "mm")

# 文字说明（每行都控制在卡片右侧边界 930px 以内）
notes = [
    "截面：50（宽）× 150（高），壁厚 2",
    "南侧（下）：X 向，下料长 6800 mm",
    "西侧（左）：Y 向，下料长 8000 mm",
    "拼角：两端整面 45° 斜切",
    "拼缝：零间隙，四根无重叠",
    "结果：融合后为 1 个有效连通实体",
]
ny = 1112
for i, line in enumerate(notes):
    fnt = font(18)
    tw = draw.textlength(line, font=fnt)
    assert 552 + tw <= 920, ("section note too wide", line, tw)
    text(draw, (552, ny), line, 18, i == len(notes) - 1, GREEN if i == len(notes) - 1 else INK)
    ny += 31
print("section notes bottom y =", ny)

# ----------------------------------------------------------------------------
# ④ 关键参数
# ----------------------------------------------------------------------------
card(draw, (950, 860, 1890, 1380))
text(draw, (976, 876), "④ 关键参数与校验", 28, True, INK)

# 截面小图（不按比例画壁厚更易看清）
ix, iy, iw, ih = 992, 960, 70, 210
wt = 3
draw.rectangle([ix, iy, ix + iw, iy + ih], fill=STEEL_FILL, outline=STEEL_DARK, width=2)
draw.rectangle([ix + wt, iy + wt, ix + iw - wt, iy + ih - wt], fill=CARD, outline=(120, 138, 160), width=1)
text(draw, (ix + iw / 2, iy - 18), "50", 19, True, MUTED, "mm")
# 150 竖排
rotated_text(canvas, (ix + iw + 26, iy + ih / 2), "150", font(19, True), MUTED)
text(draw, (ix + iw / 2, iy + ih + 24), "壁厚 2", 19, False, MUTED, "mm")
text(draw, (ix + iw / 2, iy + ih + 52), "RHS 50×150×2", 18, True, (70, 90, 112), "mm")

rows = [
    ("外包尺寸", "6800 × 8000 × 150 mm"),
    ("内净空", "6700 × 7900 mm"),
    ("X 向下料", "2 × 6800 mm ＝ 13.6 m"),
    ("Y 向下料", "2 × 8000 mm ＝ 16.0 m"),
    ("截面积", "784 mm²（内腔 46 × 146）"),
    ("实体体积", "23,049,600 mm³ ≈ 180.9 kg（钢）"),
    ("校验", "37 / 37 通过：尺寸、体积、无重叠、融合 1 实体"),
]
rx0, ry0, rh = 1128, 928, 40
for i, (k, v) in enumerate(rows):
    y = ry0 + i * rh
    col = GREEN if k == "校验" else INK
    text(draw, (rx0, y), k, 19, True, GREEN if k == "校验" else MUTED)
    text(draw, (rx0 + 130, y - 2), v, 22 if k != "校验" else 20, k == "校验", col)
    tw = draw.textlength(v, font=font(22 if k != "校验" else 20, k == "校验"))
    assert rx0 + 130 + tw <= 1876, ("summary row too wide", v, tw)

# 下料规则说明
text(draw, (976, 1272), "拼角规则：下料长 = 外包尺寸；6800 / 8000 mm 整根料两端各切 45°（下料共 29.6 m）。", 19, False, MUTED)
text(draw, (976, 1306), "参考 window-studio 的 ring()：立放截面 50×150，45° 整面斜切；零间隙；直角不圆角。", 19, False, MUTED)
text(draw, (976, 1344), "坐标：西南外角 = (0,0,0)，底面 Z=0；单位 mm；钢重按 ρ = 7.85 g/cm³ 估算。", 18, False, MUTED)

# 页脚
text(draw, (56, 1390), "FreeCAD 26.3.0 · 2026-12-20 · 参数化：改 params.json → freecadcmd build_frame.py 重算", 18, False, MUTED)
text(draw, (1864, 1390), "FCStd ｜ STEP ｜ STL ｜ 预览图 ｜ validation.json", 18, False, MUTED, "ra")

canvas.save(OUT, format="PNG", optimize=True)
print("saved", OUT, canvas.size, os.path.getsize(OUT), "bytes")
