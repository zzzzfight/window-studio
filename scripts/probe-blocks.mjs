/**
 * probe-blocks.mjs — test each DWG block *in isolation*.
 *
 * The model-space soup does not close (54 dangling ends), but the profile outlines in this
 * drawing may live in blocks that are not inserted into model space at all (block "SDA FA A"
 * alone holds 117 LINE + 32 ARC + 55 SPLINE + 4 ELLIPSE). Block geometry may also be a 3D
 * wireframe, which is why we test both the X/Y projection and see what closes.
 */
import fs from 'node:fs';
import path from 'node:path';
import { LibreDwg, Dwg_File_Type } from '@mlightcad/libredwg-web';

const OUT_FILE = process.argv[3];
if (OUT_FILE) {
  fs.writeFileSync(OUT_FILE, '');
  console.log = (...a) => {
    const line = a.map((x) => (typeof x === 'object' && x !== null ? JSON.stringify(x) : String(x))).join(' ');
    fs.appendFileSync(OUT_FILE, line + '\n');
  };
}

const TAU = Math.PI * 2;
const tol = 0.05;
const key = (x, y) => `${Math.round(x / tol)}:${Math.round(y / tol)}`;

function arcPoints(cx, cy, r, a0, a1, sag = 0.05) {
  let sw = a1 - a0;
  while (sw <= 0) sw += TAU;
  const step = Math.min(Math.PI / 12, Math.max(0.04, 2 * Math.acos(Math.max(-1, Math.min(1, 1 - sag / Math.max(r, 1e-6))))));
  const n = Math.max(4, Math.ceil(sw / step));
  const out = [];
  for (let i = 0; i <= n; i++) out.push([cx + r * Math.cos(a0 + (sw * i) / n), cy + r * Math.sin(a0 + (sw * i) / n)]);
  return out;
}

/** Hermite/Bezier evaluation for SPLINE control points (crude but fine for wireframe probing). */
function splinePoints(cps, degree = 3, segments = 24) {
  if (!cps || cps.length < 2) return [];
  const out = [];
  const n = Math.max(2, Math.min(segments, (cps.length - 1) * 4));
  for (let i = 0; i <= n; i++) {
    const t = i / n;
    // de Boor over a uniform clamped knot vector
    const p = cps.map((c) => ({ x: c.x, y: c.y }));
    const deg = Math.min(degree, p.length - 1);
    const kn = p.length + deg + 1;
    const knots = [];
    for (let k = 0; k < kn; k++) {
      if (k <= deg) knots.push(0);
      else if (k >= p.length) knots.push(1);
      else knots.push((k - deg) / (p.length - deg));
    }
    const u = t === 1 ? 1 - 1e-9 : t;
    let k = deg;
    while (k < p.length - 1 && u >= knots[k + 1]) k++;
    const d = [];
    for (let j = 0; j <= deg; j++) d.push({ ...p[k - deg + j] });
    for (let r = 1; r <= deg; r++) {
      for (let j = deg; j >= r; j--) {
        const a = (u - knots[k - deg + j]) / (knots[k + 1 + j - r] - knots[k - deg + j] || 1e-9);
        d[j].x = (1 - a) * d[j - 1].x + a * d[j].x;
        d[j].y = (1 - a) * d[j - 1].y + a * d[j].y;
      }
    }
    out.push([d[deg].x, d[deg].y]);
  }
  return out;
}

const ID = { a: 1, b: 0, c: 0, d: 1, e: 0, f: 0 };
const mm = (m, n) => ({
  a: m.a * n.a + m.c * n.b, b: m.b * n.a + m.d * n.b, c: m.a * n.c + m.c * n.d,
  d: m.b * n.c + m.d * n.d, e: m.a * n.e + m.c * n.f + m.e, f: m.b * n.e + m.d * n.f + m.f,
});
const ap = (m, p) => [m.a * p.x + m.c * p.y + m.e, m.b * p.x + m.d * p.y + m.f];

function collect(list, blocks, m, depth, segs, loops) {
  for (const e of list) {
    switch (e.type) {
      case 'LINE': {
        if (!e.startPoint || !e.endPoint) break;
        const p = ap(m, e.startPoint), q = ap(m, e.endPoint);
        segs.push([p[0], p[1], q[0], q[1]]);
        break;
      }
      case 'ARC': {
        const c = ap(m, e.center);
        const sc = Math.hypot(m.a, m.b), rot = Math.atan2(m.b, m.a);
        const ps = arcPoints(c[0], c[1], e.radius * sc, e.startAngle + rot, e.endAngle + rot);
        for (let i = 0; i < ps.length - 1; i++) segs.push([...ps[i], ...ps[i + 1]]);
        break;
      }
      case 'CIRCLE': {
        const c = ap(m, e.center);
        const ps = arcPoints(c[0], c[1], e.radius * Math.hypot(m.a, m.b), 0, TAU);
        ps.pop();
        loops.push(ps);
        break;
      }
      case 'LWPOLYLINE':
      case 'POLYLINE': {
        const vs = e.vertices || [];
        if (vs.length >= 3 && ((e.flag ?? e.flags ?? 0) & 512 || (e.flag ?? 0) & 1 || e.closed === true)) {
          loops.push(vs.map((v) => ap(m, v)));
        }
        for (let i = 0; i < vs.length - 1; i++) {
          const p = ap(m, vs[i]), q = ap(m, vs[i + 1]);
          segs.push([p[0], p[1], q[0], q[1]]);
        }
        break;
      }
      case 'SPLINE': {
        const cps = e.controlPoints || e.fitPoints || [];
        const deg = e.degree ?? 3;
        const ps = splinePoints(cps, deg);
        for (let i = 0; i < ps.length - 1; i++) segs.push([...ps[i], ...ps[i + 1]]);
        break;
      }
      case 'HATCH': {
        for (const p of (e.boundaryPaths || [])) {
          const vs = p.vertices || [];
          if (vs.length >= 3) loops.push(vs.map((v) => ap(m, v)));
        }
        break;
      }
      case 'INSERT': {
        const b = blocks[e.name];
        if (!b || depth > 6) break;
        const p = e.insertionPoint || { x: 0, y: 0 };
        const rot = (e.rotation ?? 0);
        const base = b.basePoint || { x: 0, y: 0 };
        const local = mm({ a: 1, b: 0, c: 0, d: 1, e: p.x, f: p.y },
          mm({ a: Math.cos(rot), b: Math.sin(rot), c: -Math.sin(rot), d: Math.cos(rot), e: 0, f: 0 },
            mm({ a: e.xScale ?? 1, b: 0, c: 0, d: e.yScale ?? 1, e: 0, f: 0 }, { a: 1, b: 0, c: 0, d: 1, e: -base.x, f: -base.y })));
        collect(b.entities || [], blocks, mm(m, local), depth + 1, segs, loops);
        break;
      }
      default: break;
    }
  }
}

function stitch(segs) {
  const nodes = new Map();
  segs.forEach((s, i) => {
    for (const [x, y] of [[s[0], s[1]], [s[2], s[3]]]) {
      const k = key(x, y);
      if (!nodes.has(k)) nodes.set(k, []);
      if (!nodes.get(k).includes(i)) nodes.get(k).push(i);
    }
  });
  let dangling = 0;
  for (const [, v] of nodes) if (v.length === 1) dangling++;
  const used = new Array(segs.length).fill(false);
  const out = [];
  let closed = 0;
  for (let i = 0; i < segs.length; i++) {
    if (used[i]) continue;
    used[i] = true;
    const s0 = segs[i];
    const pts = [[s0[0], s0[1]], [s0[2], s0[3]]];
    const startKey = key(s0[0], s0[1]);
    let endKey = key(s0[2], s0[3]), guard = 0;
    while (endKey !== startKey && guard++ < segs.length) {
      const cand = (nodes.get(endKey) || []).filter((j) => !used[j]);
      if (!cand.length) break;
      let j = cand[0];
      const last = pts[pts.length - 1], prev = pts[pts.length - 2];
      const ix = last[0] - prev[0], iy = last[1] - prev[1], il = Math.hypot(ix, iy) || 1;
      let bestCos = -Infinity, found = false;
      for (const c of cand) {
        const s = segs[c];
        const fromStart = key(s[0], s[1]) === endKey;
        const ox = fromStart ? s[2] - s[0] : s[0] - s[2];
        const oy = fromStart ? s[3] - s[1] : s[1] - s[3];
        const ol = Math.hypot(ox, oy) || 1;
        const cos = (ix * ox + iy * oy) / (il * ol);
        if (cos < -0.999) continue;
        if (cos > bestCos) { bestCos = cos; j = c; found = true; }
      }
      if (!found) j = cand[0];
      used[j] = true;
      const s = segs[j];
      if (key(s[0], s[1]) === endKey) { pts.push([s[2], s[3]]); endKey = key(s[2], s[3]); }
      else { pts.push([s[0], s[1]]); endKey = key(s[0], s[1]); }
    }
    if (endKey === startKey && pts.length >= 3) {
      closed++;
      let a = 0;
      for (let k = 0; k < pts.length; k++) { const p = pts[k], q = pts[(k + 1) % pts.length]; a += p[0] * q[1] - q[0] * p[1]; }
      a = Math.abs(a / 2);
      if (a >= 0.2) {
        const xs = pts.map((p) => p[0]), ys = pts.map((p) => p[1]);
        out.push({ pts: pts.length, area: a, w: Math.max(...xs) - Math.min(...xs), h: Math.max(...ys) - Math.min(...ys), x: Math.min(...xs), y: Math.min(...ys) });
      }
    }
  }
  return { dangling, closed, loops: out };
}

// ---------- run ----------
const libredwg = await LibreDwg.create(path.resolve('node_modules/@mlightcad/libredwg-web/wasm/'));
const buf = fs.readFileSync(process.argv[2] || 'samples/85门下槛.dwg');
const ab = buf.buffer.slice(buf.byteOffset, buf.byteOffset + buf.byteLength);
const db = libredwg.convert(libredwg.dwg_read_data(ab, Dwg_File_Type.DWG));

const recs = Array.isArray(db.tables?.BLOCK_RECORD) ? db.tables.BLOCK_RECORD : (db.tables?.BLOCK_RECORD?.entries || []);
const blocks = {};
for (const r of recs) blocks[r.name] = { basePoint: r.basePoint || { x: 0, y: 0 }, entities: r.entities || [] };

const sources = [['*model', db.entities || []]];
for (const r of recs) if (!r.name?.startsWith('*') && (r.entities || []).length) sources.push([r.name, r.entities]);

console.log('block | entities | segments | dangling ends | closed loops (area>=0.2) | biggest loop');
for (const [name, list] of sources) {
  const segs = [], loops = [];
  collect(list, blocks, ID, 0, segs, loops);
  const r = stitch(segs);
  const all = [...loops.map((p) => {
    let a = 0;
    for (let k = 0; k < p.length; k++) { const q = p[k], w2 = p[(k + 1) % p.length]; a += q[0] * w2[1] - w2[0] * q[1]; }
    const xs = p.map((v) => v[0]), ys = p.map((v) => v[1]);
    return { pts: p.length, area: Math.abs(a / 2), w: Math.max(...xs) - Math.min(...xs), h: Math.max(...ys) - Math.min(...ys), x: Math.min(...xs), y: Math.min(...ys) };
  }).filter((s) => s.area >= 0.2), ...r.loops];
  const big = all.filter((s) => s.w > 30 && s.h > 10).sort((a, b2) => b2.area - a.area);
  console.log(`\n=== "${name}" ===  entities=${list.length} segs=${segs.length} dangling=${r.dangling} stitchClosed=${r.closed} loopish=${all.length} profileLike=${big.length}`);
  all.sort((a, b2) => b2.area - a.area).slice(0, 4).forEach((s) => {
    console.log(`    pts=${String(s.pts).padStart(4)} area=${s.area.toFixed(1).padStart(9)}  ${s.w.toFixed(2)} x ${s.h.toFixed(2)}  at ${s.x.toFixed(1)},${s.y.toFixed(1)}`);
  });
}
console.log('\ndone.');
