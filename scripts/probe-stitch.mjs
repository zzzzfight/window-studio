/**
 * probe-stitch.mjs — is the DWG wireframe actually closable, and which stitching rule finds it?
 * Reads a DXF produced by src/dwg-model.js, rebuilds the open-segment soup, then stitches loops
 * two ways (greedy-first-match vs straightest-continuation) and reports what each finds.
 */
import fs from 'node:fs';
import DxfParser from 'dxf-parser';

const TAU = Math.PI * 2;

// pwsh re-encodes native stdout, so let node write the report itself when asked.
const OUT_FILE = process.argv[3];
if (OUT_FILE) {
  fs.writeFileSync(OUT_FILE, '');
  console.log = (...a) => {
    const line = a.map((x) => (typeof x === 'object' && x !== null ? JSON.stringify(x) : String(x))).join(' ');
    fs.appendFileSync(OUT_FILE, line + '\n');
  };
}

function arcToPoints(cx, cy, r, a0, a1, maxSagitta = 0.05) {
  let sweep = a1 - a0;
  while (sweep <= 0) sweep += TAU;
  const step = Math.min(Math.PI / 12, Math.max(0.04,
    2 * Math.acos(Math.max(-1, Math.min(1, 1 - maxSagitta / Math.max(r, 1e-6))))));
  const n = Math.max(4, Math.ceil(sweep / step));
  const pts = [];
  for (let i = 0; i <= n; i++) pts.push([cx + r * Math.cos(a0 + (sweep * i) / n), cy + r * Math.sin(a0 + (sweep * i) / n)]);
  return pts;
}

const dxf = new DxfParser().parseSync(fs.readFileSync(process.argv[2] || 'debug/model.dxf', 'utf8'));
const segs = [];
const blocks = dxf.blocks || {};
const ID = { a: 1, b: 0, c: 0, d: 1, e: 0, f: 0 };
const mm = (m, n) => ({
  a: m.a * n.a + m.c * n.b, b: m.b * n.a + m.d * n.b, c: m.a * n.c + m.c * n.d,
  d: m.b * n.c + m.d * n.d, e: m.a * n.e + m.c * n.f + m.e, f: m.b * n.e + m.d * n.f + m.f,
});
const pt = (m, p) => [m.a * p.x + m.c * p.y + m.e, m.b * p.x + m.d * p.y + m.f];

function visit(list, m, depth) {
  for (const e of list) {
    if (e.type === 'LINE' && e.start && e.end) {
      const p = pt(m, e.start), q = pt(m, e.end);
      segs.push([p[0], p[1], q[0], q[1]]);
    } else if (e.type === 'ARC') {
      const c = pt(m, e.center);
      const scale = Math.hypot(m.a, m.b), rot = Math.atan2(m.b, m.a);
      const ps = arcToPoints(c[0], c[1], e.radius * scale, e.startAngle + rot, e.endAngle + rot);
      for (let i = 0; i < ps.length - 1; i++) segs.push([...ps[i], ...ps[i + 1]]);
    } else if (e.type === 'INSERT') {
      const b = blocks[e.name];
      if (!b || depth > 6) continue;
      const p = e.position || { x: 0, y: 0 };
      const rot = (e.rotation || 0) * Math.PI / 180;
      const base = b.position || { x: 0, y: 0 };
      const local = mm({ a: 1, b: 0, c: 0, d: 1, e: p.x, f: p.y },
        mm({ a: Math.cos(rot), b: Math.sin(rot), c: -Math.sin(rot), d: Math.cos(rot), e: 0, f: 0 },
          mm({ a: e.xScale ?? 1, b: 0, c: 0, d: e.yScale ?? 1, e: 0, f: 0 }, { a: 1, b: 0, c: 0, d: 1, e: -base.x, f: -base.y })));
      visit(b.entities || [], mm(m, local), depth + 1);
    }
  }
}
visit(dxf.entities || [], ID, 0);

console.log('open segments =', segs.length);

const tol = 0.05;
const key = (x, y) => `${Math.round(x / tol)}:${Math.round(y / tol)}`;
const nodes = new Map();
segs.forEach((s, i) => {
  for (const [x, y] of [[s[0], s[1]], [s[2], s[3]]]) {
    const k = key(x, y);
    if (!nodes.has(k)) nodes.set(k, []);
    if (!nodes.get(k).includes(i)) nodes.get(k).push(i);
  }
});
const deg = { 1: 0, 2: 0, 3: 0, 4: 0, other: 0 };
for (const [, v] of nodes) { if (v.length >= 4) deg.other++; else deg[v.length]++; }
console.log('node degrees:', JSON.stringify(deg), ' endpoints =', nodes.size);

const area = (pts) => { let a = 0; for (let i = 0; i < pts.length; i++) { const p = pts[i], q = pts[(i + 1) % pts.length]; a += p[0] * q[1] - q[0] * p[1]; } return a / 2; };

function stitch(rule) {
  const used = new Array(segs.length).fill(false);
  const found = [];
  let closed = 0, rejectedShort = 0, rejectedTiny = 0;
  for (let i = 0; i < segs.length; i++) {
    if (used[i]) continue;
    used[i] = true;
    const s0 = segs[i];
    const pts = [[s0[0], s0[1]], [s0[2], s0[3]]];
    const startKey = key(s0[0], s0[1]);
    let endKey = key(s0[2], s0[3]);
    let guard = 0;
    while (endKey !== startKey && guard++ < segs.length) {
      const cand = (nodes.get(endKey) || []).filter((j) => !used[j]);
      if (!cand.length) break;
      let j = cand[0];
      if (rule === 'turn') {
        const last = pts[pts.length - 1], prev = pts[pts.length - 2];
        const ix = last[0] - prev[0], iy = last[1] - prev[1];
        const il = Math.hypot(ix, iy) || 1;
        let bestCos = -Infinity, found = false;
        for (const c of cand) {
          const s = segs[c];
          const fromStart = key(s[0], s[1]) === endKey;
          const ox = fromStart ? s[2] - s[0] : s[0] - s[2];
          const oy = fromStart ? s[3] - s[1] : s[1] - s[3];
          const ol = Math.hypot(ox, oy) || 1;
          const cos = (ix * ox + iy * oy) / (il * ol);
          if (cos < -0.999) continue;           // exact backtrack is never a continuation
          if (cos > bestCos) { bestCos = cos; j = c; found = true; }
        }
        if (!found) j = cand[0];
      }
      used[j] = true;
      const s = segs[j];
      if (key(s[0], s[1]) === endKey) { pts.push([s[2], s[3]]); endKey = key(s[2], s[3]); }
      else { pts.push([s[0], s[1]]); endKey = key(s[0], s[1]); }
    }
    if (endKey === startKey && pts.length >= 3) {
      closed++;
      const a = Math.abs(area(pts));
      if (a < 0.2) { rejectedTiny++; continue; }
      const xs = pts.map((p) => p[0]), ys = pts.map((p) => p[1]);
      found.push({ pts: pts.length, area: a, w: Math.max(...xs) - Math.min(...xs), h: Math.max(...ys) - Math.min(...ys), x: Math.min(...xs), y: Math.min(...ys) });
    } else rejectedShort++;
  }
  return { rule, closed, rejectedShort, rejectedTiny, found };
}

for (const rule of ['greedy', 'turn']) {
  const r = stitch(rule);
  console.log(`\n--- rule=${rule} ---  closed walks=${r.closed}  kept=${r.found.length}  (rejected tiny=${r.rejectedTiny}, unclosed=${r.rejectedShort})`);
  r.found.sort((a, b) => b.area - a.area).slice(0, 14).forEach((s) => {
    console.log(`   pts=${String(s.pts).padStart(4)} area=${s.area.toFixed(1).padStart(10)}  ${s.w.toFixed(2)} x ${s.h.toFixed(2)}  at ${s.x.toFixed(1)},${s.y.toFixed(1)}`);
  });
}
