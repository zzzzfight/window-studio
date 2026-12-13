/**
 * test-splines.mjs — SPLINE and ELLIPSE must produce closed contours.
 *
 * This is the blocker that matters for real files: EXPLODE-ing a Region in AutoCAD turns its
 * curved runs into SPLINEs, and profile drawings are full of elliptical fillet arcs. Before
 * these were handled, extractProfile dropped them into stats.skipped and the outline stayed open.
 *
 * Each case runs alone first, then the combined case runs — a contour that only closes when it
 * is the sole geometry in the file points at the stitcher burning segments on failed walks.
 */
import { extractProfile } from '../src/dxf.js';

const g = (code, value) => `${code}\n${value}\n`;
const wrap = (...chunks) => g(0, 'SECTION') + g(2, 'ENTITIES') + chunks.join('') + g(0, 'ENDSEC') + g(0, 'EOF');

function line(x1, y1, x2, y2) {
  return g(0, 'LINE') + g(8, '0') + g(10, x1) + g(20, y1) + g(30, 0) + g(11, x2) + g(21, y2) + g(31, 0);
}
/** degree-2 spline through 3 control points; knots omitted unless supplied. */
function spline(cps, knots = null) {
  let s = g(0, 'SPLINE') + g(8, '0') + g(70, 8) + g(71, cps.length - 1) + g(73, cps.length) + g(74, 0);
  if (knots) { s += g(72, knots.length); for (const k of knots) s += g(40, k); }
  for (const [x, y] of cps) s += g(10, x) + g(20, y) + g(30, 0);
  return s;
}
function ellipse(cx, cy, mx, my, ratio, a0, a1) {
  return g(0, 'ELLIPSE') + g(8, '0') + g(10, cx) + g(20, cy) + g(30, 0)
    + g(11, mx) + g(21, my) + g(31, 0) + g(40, ratio) + g(41, a0) + g(42, a1);
}

const TAU = Math.PI * 2;
const CLAMPED = [0, 0, 0, 1, 1, 1]; // degree 2, 3 control points, one Bezier span

const boxParts = [
  line(0, 0, 100, 0),
  spline([[100, 0], [110, 20], [100, 40]], CLAMPED), // explicitly emitted knots
  line(100, 40, 0, 40),
  spline([[0, 40], [-10, 20], [0, 0]]),               // synthesized knots
];
const fullEllipse = ellipse(300, 300, 60, 0, 0.5, 0, TAU);
const halfEllipse = ellipse(500, 300, 40, 0, 0.5, 0, Math.PI) + line(460, 300, 540, 300);

const shoelace = (pts) => {
  let a = 0;
  for (let i = 0; i < pts.length; i++) { const q = pts[i], w = pts[(i + 1) % pts.length]; a += q[0] * w[1] - w[0] * q[1]; }
  return Math.abs(a / 2);
};
const near = (a, b, tol) => Math.abs(a - b) <= tol;
const results = [];
const check = (name, ok, detail) => results.push({ name, ok, detail });

function run(label, dxf) {
  const p = extractProfile(dxf);
  console.log(`--- ${label} ---  shapes=${p.shapes.length} stats=${JSON.stringify(p.stats)}`);
  for (const s of p.shapes) {
    console.log(`    pts=${s.outer.length} area=${s.area.toFixed(1)} size=${(s.bbox[2] - s.bbox[0]).toFixed(1)}x${(s.bbox[3] - s.bbox[1]).toFixed(1)} at ${s.bbox[0].toFixed(1)},${s.bbox[1].toFixed(1)}`);
  }
  return p;
}

// each contour alone
const pBox = run('box (2 lines + 2 splines)', wrap(...boxParts));
const pFull = run('full ellipse', wrap(fullEllipse));
const pHalf = run('half ellipse + chord', wrap(halfEllipse));
const pAll = run('all three', wrap(...boxParts, fullEllipse, halfEllipse));

check('nothing is skipped any more', [pBox, pFull, pHalf, pAll].every((p) => p.stats.skipped === 0), '');
check('box closes on its own', pBox.shapes.length === 1, `got ${pBox.shapes.length}`);
check('full ellipse closes on its own', pFull.shapes.length === 1, `got ${pFull.shapes.length}`);
check('half ellipse closes on its own', pHalf.shapes.length === 1, `got ${pHalf.shapes.length}`);
check('all three close together', pAll.shapes.length === 3, `got ${pAll.shapes.length}`);

const full = pAll.shapes.find((s) => near(s.area, Math.PI * 60 * 30, 200));
check('full ellipse area ~ pi*60*30', !!full, full ? `area=${full.area.toFixed(1)}` : 'not found');
const half = pAll.shapes.find((s) => near(s.area, Math.PI * 40 * 20 / 2, 200));
check('half ellipse area ~ pi*40*20/2', !!half, half ? `area=${half.area.toFixed(1)}` : 'not found');
const box = pAll.shapes.find((s) => s.bbox[0] < 0 && s.bbox[0] > -12 && s.bbox[3] > 35 && s.bbox[3] < 45);
check('spline-rounded box keeps its bulge', !!box && shoelace(box.outer) > 3900, box ? `area=${shoelace(box.outer).toFixed(1)}` : 'not found');

let failed = 0;
for (const r of results) { if (!r.ok) failed++; console.log(`${r.ok ? 'ok  ' : 'FAIL'}  ${r.name}${r.detail ? '  (' + r.detail + ')' : ''}`); }
console.log(failed ? `\n${results.length - failed}/${results.length} passed, ${failed} FAILED` : `\nall ${results.length} passed`);
process.exit(failed ? 1 : 0);
