"""Offline preview sheet: draws the 2D section and the extruded 3D bar side by side.

No browser is available in this sandbox (headless Chrome dies on a blocked mojo channel),
so this is a software rasteriser: flat-shaded painter's algorithm, enough to judge shape
and proportions. Titles are ASCII because PIL's default bitmap font has no CJK glyphs.

  python scripts/render-sheet.py
"""
import json
import math
import sys

from PIL import Image, ImageDraw

PANEL_W, PANEL_H = 760, 820
SS = 2  # supersample factor
BG = (12, 15, 20)
FG = (150, 160, 172)
TITLE = (215, 222, 232)


def norm(v):
    n = math.sqrt(sum(c * c for c in v)) or 1.0
    return tuple(c / n for c in v)


def sub(a, b):
    return (a[0] - b[0], a[1] - b[1], a[2] - b[2])


def cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def dot(a, b):
    return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]


def camera(eye_dir):
    fwd = norm(tuple(-c for c in eye_dir))
    up = (0.0, 1.0, 0.0)
    right = norm(cross(fwd, up))
    tup = cross(right, fwd)
    return fwd, right, tup


def render_mesh(tris, eye_dir, base=(176, 188, 200)):
    fwd, right, tup = camera(eye_dir)
    pts = [p for t in tris for p in t]
    center = tuple(sum(p[i] for p in pts) / len(pts) for i in range(3))
    proj = []
    for t in tris:
        proj.append([(dot(sub(p, center), right), dot(sub(p, center), tup), dot(sub(p, center), fwd)) for p in t])

    xs = [p[0] for t in proj for p in t]
    ys = [p[1] for t in proj for p in t]
    minx, maxx, miny, maxy = min(xs), max(xs), min(ys), max(ys)
    scale = min((PANEL_W * SS - 120) / max(1e-6, maxx - minx), (PANEL_H * SS - 150) / max(1e-6, maxy - miny))
    cxm, cym = (minx + maxx) / 2, (miny + maxy) / 2

    light = norm((0.45, 0.8, 0.35))
    order = []
    for i, t in enumerate(proj):
        a, b, c = tris[i]
        nrm = norm(cross(sub(b, a), sub(c, a)))
        if dot(nrm, fwd) > 0:  # back face
            continue
        shade = 0.30 + 0.70 * max(0.0, dot(nrm, light))
        depth = sum(p[2] for p in t) / 3
        order.append((depth, t, shade))
    order.sort(key=lambda o: -o[0])

    out = []
    for _, t, shade in order:
        pts2 = [(((p[0] - cxm) * scale + PANEL_W * SS / 2), (PANEL_H * SS / 2 - (p[1] - cym) * scale)) for p in t]
        col = tuple(int(c * (0.55 + 0.45 * shade)) for c in base)
        out.append((pts2, col))
    return out


def main():
    mesh_short = json.load(open('debug/mesh-250.json', encoding='utf8'))['triangles']
    mesh_long = json.load(open('debug/mesh-1500.json', encoding='utf8'))['triangles']
    prof = json.load(open('debug/visual-profile.json', encoding='utf8'))

    sheet = Image.new('RGB', (PANEL_W * 3, PANEL_H), BG)
    draw = ImageDraw.Draw(sheet)

    # ---- panel 1: the 2D section, to scale ---- -----------------------------------
    bb = prof['bbox']
    w, h = bb[2] - bb[0], bb[3] - bb[1]
    pw, ph = PANEL_W * SS - 160, PANEL_H * SS - 220
    s = min(pw / max(w, 1e-6), ph / max(h, 1e-6))
    ox = 80 * SS + (pw - w * s) / 2
    oy = 150 * SS + (ph - h * s) / 2
    to2d = lambda p: (ox + (p[0] - bb[0]) * s, oy + (bb[3] - p[1]) * s)

    panel = Image.new('RGB', (PANEL_W * SS, PANEL_H * SS), BG)
    pd = ImageDraw.Draw(panel)
    for sh in prof['shapes']:
        pd.polygon([to2d(p) for p in sh['outer']], fill=FG)
        for hole in sh['holes']:
            pd.polygon([to2d(p) for p in hole], fill=BG)
    pd.line([to2d(p) for p in prof['shapes'][0]['outer']] + [to2d(prof['shapes'][0]['outer'][0])], fill=(70, 92, 120))
    panel = panel.resize((PANEL_W, PANEL_H), Image.LANCZOS)
    sheet.paste(panel, (0, 0))

    # ---- panels 2 and 3: the extrusion, two lengths ---- --------------------------
    for idx, (tris, eye, label) in enumerate(
        [(mesh_short, (0.55, 0.35, 0.76), '3D  250 mm'), (mesh_long, (0.9, 0.28, 0.34), '3D  1500 mm')],
        start=1,
    ):
        panel = Image.new('RGB', (PANEL_W * SS, PANEL_H * SS), BG)
        pd = ImageDraw.Draw(panel)
        for pts2, col in render_mesh(tris, eye):
            pd.polygon(pts2, fill=col)
        panel = panel.resize((PANEL_W, PANEL_H), Image.LANCZOS)
        sheet.paste(panel, (idx * PANEL_W, 0))

    d2 = ImageDraw.Draw(sheet)
    d2.text((24, 22), '1  SECTION  85 x 22 mm   (demo sample)', font=None, fill=TITLE)
    d2.text((PANEL_W + 24, 22), '2  EXTRUDED  250 mm', fill=TITLE)
    d2.text((PANEL_W * 2 + 24, 22), '3  EXTRUDED  1500 mm', fill=TITLE)
    d2.text((24, PANEL_H - 34), 'offline software rasteriser - not the WebGL view', fill=(120, 132, 148))

    sheet.save('debug/sheet.png')
    print(f'saved debug/sheet.png  {sheet.size[0]}x{sheet.size[1]}  '
          f'tris short={len(mesh_short)} long={len(mesh_long)}')


main()
