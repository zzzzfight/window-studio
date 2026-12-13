import json, math
from PIL import Image, ImageDraw

data = json.load(open('debug/mesh.json', encoding='utf8'))
tris = data['triangles']

# camera
eye_dir = (0.75, 0.5, 0.55)
n = math.sqrt(sum(c * c for c in eye_dir))
fwd = tuple(-c / n for c in eye_dir)  # from eye towards scene
up = (0.0, 1.0, 0.0)
right = (fwd[1] * up[2] - fwd[2] * up[1], fwd[2] * up[0] - fwd[0] * up[2], fwd[0] * up[1] - fwd[1] * up[0])
rn = math.sqrt(sum(c * c for c in right)); right = tuple(c / rn for c in right)
tup = (right[1] * fwd[2] - right[2] * fwd[1], right[2] * fwd[0] - right[0] * fwd[2], right[0] * fwd[1] - right[1] * fwd[0])

def dot(a, b): return a[0]*b[0] + a[1]*b[1] + a[2]*b[2]
def sub(a, b): return (a[0]-b[0], a[1]-b[1], a[2]-b[2])

allpts = [p for t in tris for p in t]
center = tuple(sum(p[i] for p in allpts) / len(allpts) for i in range(3))

proj = []
for t in tris:
    ps = []
    for p in t:
        d = sub(p, center)
        ps.append((dot(d, right), dot(d, tup), dot(d, fwd)))
    proj.append(ps)

xs = [p[0] for t in proj for p in t]; ys = [p[1] for t in proj for p in t]
minx, maxx, miny, maxy = min(xs), max(xs), min(ys), max(ys)
W, H = 1600, 1000
S = 2
scale = min((W - 120) / (maxx - minx), (H - 120) / (maxy - miny))

img = Image.new('RGB', (W * S, H * S), (10, 13, 17))
d = ImageDraw.Draw(img)

light = (0.45, 0.8, 0.35)
ln = math.sqrt(sum(c*c for c in light)); light = tuple(c/ln for c in light)

def to_screen(p):
    x = (p[0] - (minx + maxx) / 2) * scale + W / 2
    y = H / 2 - (p[1] - (miny + maxy) / 2) * scale
    return x * S, y * S

order = []
for i, t in enumerate(proj):
    a, b, c = tris[i]
    e1 = sub(b, a); e2 = sub(c, a)
    nrm = (e1[1]*e2[2]-e1[2]*e2[1], e1[2]*e2[0]-e1[0]*e2[2], e1[0]*e2[1]-e1[1]*e2[0])
    nn = math.sqrt(sum(v*v for v in nrm)) or 1
    nrm = tuple(v/nn for v in nrm)
    if dot(nrm, fwd) > 0:  # back face (fwd points away from eye)
        continue
    shade = 0.30 + 0.70 * max(0.0, dot(nrm, light))
    depth = sum(p[2] for p in t) / 3
    order.append((depth, t, shade, nrm[1]))

order.sort(key=lambda o: -o[0])

base = (176, 188, 200)
for depth, t, shade, ny in order:
    pts = [to_screen(p) for p in t]
    col = tuple(int(c * (0.55 + 0.45 * shade)) for c in base)
    d.polygon(pts, fill=col)

img = img.resize((W, H), Image.LANCZOS)
img.save('debug/model.png')
print('saved debug/model.png, tris drawn', len(order))
