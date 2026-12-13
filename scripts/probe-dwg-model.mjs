// Probe: what does the LibreDWG *JS object model* actually contain for the user's real DWG?
// Goal: decide whether any entity can yield the profile outline (the app needs closed loops).
import fs from 'node:fs';
import path from 'node:path';
import { LibreDwg, Dwg_File_Type } from '@mlightcad/libredwg-web';

// pwsh mangles non-ASCII on the way through (ConstrainedLanguage blocks setting the encoding),
// so let node write the report itself when an output path is given.
const OUT_FILE = process.argv[3];
if (OUT_FILE) {
  fs.writeFileSync(OUT_FILE, '');
  console.log = (...a) => {
    const line = a.map((x) => (typeof x === 'object' && x !== null ? JSON.stringify(x) : String(x))).join(' ');
    fs.appendFileSync(OUT_FILE, line + '\n');
  };
}

const wasmDir = path.resolve('node_modules/@mlightcad/libredwg-web/wasm/');
const libredwg = await LibreDwg.create(wasmDir);
const file = process.argv[2] || 'samples/85门下槛.dwg';
const buf = fs.readFileSync(file);
const ab = buf.buffer.slice(buf.byteOffset, buf.byteOffset + buf.byteLength);
const dwg = libredwg.dwg_read_data(ab, Dwg_File_Type.DWG);
const db = libredwg.convert(dwg);

const f = (v, d = 3) => (typeof v === 'number' ? +v.toFixed(d) : v);
const P = (p) => (p ? `${f(p.x)},${f(p.y)}` : '-');

// ---------- header ----------
console.log('=== header ===');
const h = db.header || {};
for (const k of ['EXTMIN', 'EXTMAX', 'INSUNITS', 'DWGCODEPAGE', 'ACADVER']) {
  if (h[k] !== undefined) console.log(' ', k, JSON.stringify(h[k]));
}

// ---------- top-level entity census ----------
const ents = db.entities || [];
console.log('\n=== db.entities census ===  total =', ents.length);
const byType = {};
for (const e of ents) byType[e.type] = (byType[e.type] || 0) + 1;
console.log(byType);

// ---------- block definitions ----------
console.log('\n=== BLOCK_RECORD ===');
const brs = db.tables?.BLOCK_RECORD || [];
const recs = Array.isArray(brs) ? brs : (brs.entries || []);
console.log('records =', recs.length);
for (const r of recs) {
  const n = (r.entities || []).length;
  console.log(`  "${r.name}" h=${r.handle} flags=${r.flag ?? r.flags} entities=${n}`);
  for (const e of (r.entities || [])) {
    const extra = e.name ? ` name=${e.name}` : '';
    console.log(`      ${e.type} h=${e.handle} layer=${e.layer}${extra}`);
  }
}

// ---------- wireframe geometry in detail (everything that could carry an outline) ----------
console.log('\n=== geometry detail (non-REGION) ===');
for (const e of ents) {
  if (e.type === 'LWPOLYLINE' || e.type === 'POLYLINE') {
    const vs = (e.vertices || []);
    const xs = vs.map((v) => v.x), ys = vs.map((v) => v.y);
    console.log(`${e.type} h=${e.handle} layer=${e.layer} flags=${e.flag ?? e.flags} closed=${e.closed ?? e.shape ?? '?'} n=${vs.length} bbox=${f(Math.min(...xs))},${f(Math.min(...ys))} -> ${f(Math.max(...xs))},${f(Math.max(...ys))}`);
    console.log('   vertices:', vs.map((v) => `${f(v.x)},${f(v.y)}`).join(' | '));
  } else if (e.type === 'LINE') {
    const d = Math.hypot(e.endPoint.x - e.startPoint.x, e.endPoint.y - e.startPoint.y);
    console.log(`LINE h=${e.handle} layer=${e.layer} len=${f(d)}  ${P(e.startPoint)} -> ${P(e.endPoint)}`);
  } else if (e.type === 'ARC' || e.type === 'CIRCLE') {
    console.log(`${e.type} h=${e.handle} layer=${e.layer} c=${P(e.center)} r=${f(e.radius)} a=${f(e.startAngle, 5)}..${f(e.endAngle, 5)}`);
  } else if (e.type === 'SPLINE' || e.type === 'ELLIPSE') {
    console.log(`${e.type} h=${e.handle} layer=${e.layer} keys=${Object.keys(e).join(',')}`);
  }
}

// ---------- REGION: what is actually reachable? ----------
console.log('\n=== REGION reachability ===');
const regions = ents.filter((e) => e.type === 'REGION');
console.log('count =', regions.length);
if (regions.length) {
  const r0 = regions[0];
  console.log('own keys:', Object.keys(r0).join(','));
  for (const [k, v] of Object.entries(r0)) {
    let desc;
    if (v === null || v === undefined) desc = String(v);
    else if (typeof v === 'object') desc = Array.isArray(v) ? `Array(${v.length})` : `{${Object.keys(v).join(',')}}`;
    else desc = JSON.stringify(v);
    if (typeof desc === 'string' && desc.length > 160) desc = desc.slice(0, 160) + '…';
    console.log(`   ${k}: ${desc}`);
  }
  // bounding boxes, to see WHERE the regions sit and how big they are
  console.log('\nregion extents (from GeometricExtents / pts if present):');
  for (const r of regions) {
    const cand = r.extents || r.bbox || r.boundingBox || r.geometricExtents;
    console.log(`  h=${r.handle} layer=${r.layer} color=${r.colorIndex} ext=${cand ? JSON.stringify(cand).slice(0, 140) : 'n/a'}`);
  }
}

// ---------- does any entity carry raw ACIS text/binary? ----------
console.log('\n=== ACIS-ish payloads ===');
for (const e of ents) {
  for (const k of Object.keys(e)) {
    if (/sab|acis|sat|body|brep/i.test(k)) {
      const v = e[k];
      const len = typeof v === 'string' ? v.length : (v && v.length) || 0;
      console.log(`  ${e.type} h=${e.handle} ${k}: ${typeof v} len=${len}`);
    }
  }
}
console.log('done.');
