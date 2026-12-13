# -*- coding: utf-8 -*-
"""WindowStudio CAD palette mockup generator.

Draws two palette design options side by side:
  A = single scrolling page
  B = tabbed
Output: design/panel-mockup.png  (relative to cad-plugin/ or absolute out dir)
Prints ASCII-only status so the sandbox log stays readable.
"""
import os
import sys

from PIL import Image, ImageDraw, ImageFont

FONT = "C:/Windows/Fonts/msyh.ttc"
FONTB = "C:/Windows/Fonts/msyhbd.ttc"

BG = (238, 240, 244)
PANEL = (255, 255, 255)
BORDER = (208, 213, 221)
HEAD = (43, 87, 154)
HEAD2 = (30, 64, 120)
TXT = (31, 41, 55)
MUTED = (122, 129, 140)
ACCENT = (232, 240, 254)
FIELD = (247, 248, 250)
BTN = (43, 87, 154)
BTN2 = (229, 233, 240)
OK = (22, 138, 91)

_fcache = {}


def font(size, bold=False):
    key = (size, bold)
    if key not in _fcache:
        _fcache[key] = ImageFont.truetype(FONTB if bold else FONT, size)
    return _fcache[key]


img = Image.new("RGB", (1020, 940), BG)
d = ImageDraw.Draw(img)


def text(xy, s, size=11, color=TXT, bold=False, anchor="la"):
    d.text(xy, s, font=font(size, bold), fill=color, anchor=anchor)


def tw(s, size=11, bold=False):
    return d.textlength(s, font=font(size, bold))


def rrect(box, r=6, fill=PANEL, outline=BORDER, width=1):
    d.rounded_rectangle(box, radius=r, fill=fill, outline=outline, width=width)


def chip(x, y, color, size=13, outline=(160, 166, 176)):
    d.rounded_rectangle((x, y, x + size, y + size), radius=3, fill=color, outline=outline, width=1)


def field(x, y, w, label, value, h=22, dd=False):
    """label above a field box"""
    text((x, y - 12), label, 9, MUTED)
    rrect((x, y, x + w, y + h), 4, FIELD, BORDER)
    text((x + 7, y + h / 2), value, 10)
    if dd:
        d.polygon([(x + w - 14, y + h / 2 - 2), (x + w - 7, y + h / 2 - 2), (x + w - 10.5, y + h / 2 + 3)],
                  fill=MUTED)


def section(x, y, w, title):
    d.rounded_rectangle((x, y, x + 3, y + 14), radius=1.5, fill=HEAD)
    text((x + 10, y + 7), title, 11, HEAD, True, anchor="lm")
    line_x = x + 10 + tw(title, 11, True) + 8
    d.line((line_x, y + 7, x + w, y + 7), fill=BORDER, width=1)


def header(x, y, w, subt):
    d.rounded_rectangle((x, y, x + w, y + 40), radius=6, fill=HEAD)
    d.rounded_rectangle((x, y + 22, x + w, y + 40), radius=0, fill=HEAD)
    text((x + 12, y + 14), "WindowStudio", 13, (255, 255, 255), True, anchor="lm")
    text((x + 12, y + 30), subt, 9, (198, 216, 240), anchor="lm")


def footer(x, y, w):
    rrect((x, y, x + w, y + 40), 6, (248, 249, 251), BORDER)
    bw = (w - 8 * 4) / 3.0
    labels = [("应用", BTN, (255, 255, 255)), ("预览", BTN2, TXT), ("导出资产", BTN2, TXT)]
    for i, (lab, bg, fg) in enumerate(labels):
        bx = x + 8 + i * (bw + 8)
        d.rounded_rectangle((bx, y + 9, bx + bw, y + 31), radius=4, fill=bg,
                            outline=BTN if bg == BTN else BORDER, width=1)
        text((bx + bw / 2, y + 20), lab, 10, fg, bold=(bg == BTN), anchor="mm")


# ---------------------------------------------------------------- panel A
AX, AY, AW, AH = 40, 30, 440, 880
rrect((AX, AY, AX + AW, AY + AH), 8, PANEL, BORDER)
header(AX, AY, AW, "门窗型材 · 数字资产")

px, pw = AX + 14, AW - 28
y = AY + 54
text((AX + AW / 2, AY + 46), "方案 A · 单页滚动（可停靠面板 PaletteSet）", 10, MUTED, anchor="mm")

section(px, y, pw, "资产库")
y += 20
assets = [("85门下槛", "8 部件 · 3 分类", (106, 168, 79)),
          ("85门中梃", "6 部件 · 2 分类", (79, 129, 189)),
          ("85门边封", "4 部件 · 2 分类", (191, 143, 86))]
for i, (nm, sub, col) in enumerate(assets):
    yy = y + i * 30
    rrect((px, yy, px + pw, yy + 26), 4, ACCENT if i == 0 else FIELD, BORDER)
    chip(px + 7, yy + 6, col)
    text((px + 26, yy + 13), nm, 10, TXT, bold=(i == 0), anchor="lm")
    text((px + pw - 7, yy + 13), sub, 9, MUTED, anchor="rm")
y += 3 * 30 + 14

section(px, y, pw, "当前构件")
y += 20
field(px, y, pw * 0.55 - 5, "资产", "85门下槛", dd=True)
field(px + pw * 0.55 + 5, y, pw * 0.45 - 5, "长度 (mm)", "1500")
y += 40
text((px, y), "部件 8  ·  分类 3  ·  米重 1.842 kg/m", 9, MUTED)
y += 18

section(px, y, pw, "端部加工")
y += 20
field(px, y, pw / 2 - 5, "左端", "无", dd=True)
field(px + pw / 2 + 5, y, pw / 2 - 5, "右端", "45° 切角", dd=True)
y += 40
field(px, y, pw / 3 - 6, "角度 (°)", "45")
field(px + pw / 3 + 1, y, pw / 3 - 6, "切深 (mm)", "16.5")
field(px + 2 * pw / 3 + 8, y, pw / 3 - 8, "基准边", "外侧面", dd=True)
y += 40
rrect((px, y, px + 13, y + 13), 3, PANEL, BORDER)
d.line((px + 3, y + 7, px + 6, y + 10), fill=OK, width=2)
d.line((px + 6, y + 10, px + 11, y + 3), fill=OK, width=2)
text((px + 20, y + 6), "只切铝材（胶条/五金不切）", 10, TXT, anchor="lm")
y += 30

section(px, y, pw, "外观（按材料分类）")
y += 20
rows = [("M-ALU", "铝 · 框料", (150, 158, 168), (108, 117, 130)),
        ("M-GASKET", "EPDM 胶条", (44, 44, 48), (44, 44, 48)),
        ("M-WOOL", "隔音棉（不出实体）", (222, 205, 135), (222, 205, 135))]
text((px + 2, y - 6), "分类", 9, MUTED)
text((px + pw * 0.52, y - 6), "立面", 9, MUTED)
text((px + pw * 0.72, y - 6), "截面", 9, MUTED)
y += 6
for i, (code, desc, c1, c2) in enumerate(rows):
    yy = y + i * 24
    if i % 2 == 1:
        rrect((px, yy, px + pw, yy + 21), 3, FIELD, FIELD)
    text((px + 2, yy + 10), code, 10, TXT, bold=True, anchor="lm")
    text((px + 74, yy + 10), desc, 9, MUTED, anchor="lm")
    chip(px + pw * 0.52, yy + 4, c1)
    chip(px + pw * 0.72, yy + 4, c2)
y += 3 * 24 + 12

section(px, y, pw, "位姿")
y += 20
field(px, y, pw / 4 - 6, "X", "0")
field(px + pw / 4 + 1, y, pw / 4 - 6, "Y", "0")
field(px + pw / 2 + 4, y, pw / 4 - 6, "Z", "0")
field(px + 3 * pw / 4 + 9, y, pw / 4 - 9, "绕Z (°)", "0")
y += 40
text((px, y), "移动 / 旋转 / 端点捕获：用 CAD 原生 MOVE · 3DROTATE · 对象捕捉", 9, MUTED)

footer(AX + 14, AY + AH - 52, pw)

# ---------------------------------------------------------------- panel B
BX, BY, BW, BH = 540, 30, 440, 880
rrect((BX, BY, BX + BW, BY + BH), 8, PANEL, BORDER)
header(BX, BY, BW, "门窗型材 · 数字资产")
qx, qw = BX + 14, BW - 28
text((BX + BW / 2, BY + 46), "方案 B · 多标签（按任务分区，改参数时更聚焦）", 10, MUTED, anchor="mm")

tabs = ["资产", "构件", "加工", "外观", "位姿"]
ty = BY + 54
twid = qw / len(tabs)
for i, t in enumerate(tabs):
    tx = qx + i * twid
    active = i == 2
    d.rectangle((tx, ty, tx + twid, ty + 30), fill=PANEL if not active else (255, 255, 255))
    text((tx + twid / 2, ty + 15), t, 10, HEAD if active else MUTED, bold=active, anchor="mm")
    if active:
        d.line((tx, ty + 29, tx + twid, ty + 29), fill=HEAD, width=2)
d.line((qx, ty + 30, qx + qw, ty + 30), fill=BORDER)

y = ty + 48
section(qx, y, qw, "端部加工 · 右端")
y += 22
rrect((qx, y, qx + qw, y + 26), 4, ACCENT, BORDER)
text((qx + 10, y + 13), "作用于整支构件（编组内 8 个部件）", 10, HEAD, bold=True, anchor="lm")
y += 38

rrect((qx, y, qx + qw, y + 92), 5, FIELD, BORDER)
text((qx + 10, y + 14), "模式", 9, MUTED)
modes = [("角度", True), ("平面", False), ("形状", False)]
mx = qx + 10
for lab, on in modes:
    wlab = tw(lab, 10, True) + 18
    d.rounded_rectangle((mx, y + 24, mx + wlab, y + 46), radius=4,
                        fill=HEAD if on else PANEL, outline=HEAD if on else BORDER, width=1)
    text((mx + wlab / 2, y + 35), lab, 10, (255, 255, 255) if on else TXT, bold=on, anchor="mm")
    mx += wlab + 6
text((qx + 10, y + 60), "选剖面一条边为基准 → 输角度 → 输切掉多少", 9, MUTED)
text((qx + 10, y + 76), "切刀 = 半空间刀体，逐个部件布尔减", 9, MUTED)
y += 104

field(qx, y, qw / 2 - 6, "角度 (°)", "45")
field(qx + qw / 2 + 6, y, qw / 2 - 6, "切深 (mm)", "16.5")
y += 40
field(qx, y, qw / 2 - 6, "基准边", "外侧面", dd=True)
field(qx + qw / 2 + 6, y, qw / 2 - 6, "切哪一端", "右端（另一端留 0.5mm 余量）", dd=True)
y += 40
rrect((qx, y, qx + 13, y + 13), 3, PANEL, BORDER)
d.line((qx + 3, y + 7, qx + 6, y + 10), fill=OK, width=2)
d.line((qx + 6, y + 10, qx + 11, y + 3), fill=OK, width=2)
text((qx + 20, y + 6), "只切铝材（按分类表的「是否参与切角」）", 10, TXT, anchor="lm")
y += 32

section(qx, y, qw, "预期结果")
y += 22
for s in ["→ 8 个部件中 5 个被切，3 个保留原长",
          "→ XY 投影不变（段数 12、面积 718.0 mm²）",
          "→ 实际净重 1.736 kg/m（自动重算）"]:
    text((qx + 6, y), s, 10, TXT)
    y += 18
y += 12
rrect((qx, y, qx + qw, y + 96), 5, (244, 246, 250), BORDER)
text((qx + qw / 2, y + 14), "预览（等轴测缩略图）", 9, MUTED, anchor="mm")
d.rectangle((qx + qw / 2 - 62, y + 26, qx + qw / 2 + 62, y + 86), fill=(255, 255, 255), outline=BORDER)
d.line((qx + qw / 2 - 62, y + 86, qx + qw / 2 + 20, y + 50), fill=BORDER)
d.line((qx + qw / 2 + 62, y + 86, qx + qw / 2 + 20, y + 50), fill=BORDER)
d.line((qx + qw / 2 + 20, y + 50, qx + qw / 2 + 20, y + 40), fill=BORDER)
text((qx + qw / 2, y + 70), "依赖渲染端，非插件职责", 9, MUTED, anchor="mm")

footer(BX + 14, BY + BH - 52, qw)

# ---------------------------------------------------------------- notes
text((40, 926), "WindowStudio · 面板设计草图 v0.1（两个方案供选择；实际控件拟用 WinForms UserControl + PaletteSet）",
     10, MUTED)

out_dir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)))
os.makedirs(out_dir, exist_ok=True)
out = os.path.join(out_dir, "panel-mockup.png")
img.save(out)
print("MOCKUP_SAVED", out, img.size[0], img.size[1])
