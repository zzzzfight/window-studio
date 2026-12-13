import fs from 'node:fs';
import path from 'node:path';
import { LibreDwg, Dwg_File_Type } from '@mlightcad/libredwg-web';
import { dwgModelToDxf } from '../src/dwg-model.js';
import { extractProfile } from '../src/dxf.js';

const OUT = process.argv[3];
if (OUT) {
  fs.writeFileSync(OUT, '');
  console.log = (...a) => {
    const line = a.map((x) => (typeof x === 'object' && x !== null ? JSON.stringify(x) : String(x))).join(' ');
    fs.appendFileSync(OUT, line + '\n');
  };
}

const file = process.argv[2] || 'samples/85门下槛.dwg';
const wasmDir = path.resolve('node_modules/@mlightcad/libredwg-web/wasm/');
const libredwg = await LibreDwg.create(wasmDir);
const buf = fs.readFileSync(file);
const ab = buf.buffer.slice(buf.byteOffset, buf.byteOffset + buf.byteLength);
const dwg = libredwg.dwg_read_data(ab, Dwg_File_Type.DWG);
const db = libredwg.convert(dwg);

// --- what does an INSERT actually look like in this model? ---
const inserts = (db.entities || []).filter((e) => e.type === 'INSERT');
console.log('=== INSERT fields ===');
for (const e of inserts) {
  console.log('  keys:', Object.keys(e).join(','));
  console.log('  ', JSON.stringify({
    name: e.name, insertionPoint: e.insertionPoint, position: e.position,
    xScale: e.xScale, yScale: e.yScale, rotation: e.rotation,
  }));
  break;
}
for (const e of inserts) {
  const p = e.insertionPoint || e.position;
  console.log(`   h=${e.handle} name="${e.name}" p=${p ? `${p.x},${p.y}` : '-'} rot=${e.rotation} sx=${e.xScale} sy=${e.yScale}`);
}
const recs = Array.isArray(db.tables?.BLOCK_RECORD) ? db.tables.BLOCK_RECORD : (db.tables?.BLOCK_RECORD?.entries || []);
const named = recs.find((r) => r.name === (inserts[0]?.name || ''));
if (named) {
  console.log('\n=== block record fields (first inserted block) ===');
  console.log('  keys:', Object.keys(named).join(','));
  console.log('  ', JSON.stringify({ name: named.name, basePoint: named.basePoint, position: named.position, base_point: named.base_point }));
}

// --- convert + extract ---
const { dxf, emitted, dropped, blocks } = dwgModelToDxf(db);
fs.writeFileSync('debug/model.dxf', dxf);
console.log('\n=== conversion ===');
console.log(`  dxf chars = ${dxf.length}   entities emitted = ${emitted}   dropped = ${dropped}   named blocks = ${blocks}`);

let profile;
try {
  profile = extractProfile(dxf);
} catch (err) {
  console.log('  extractProfile threw:', err && err.message);
  process.exit(1);
}

console.log('\n=== extractProfile ===');
console.log('  units =', profile.units, ' unitScale =', profile.unitScale);
console.log('  stats =', JSON.stringify(profile.stats));
console.log('  raw loops =', profile.loops.length, ' shapes =', profile.shapes.length);
console.log('  bbox =', profile.bbox.map((v) => (Number.isFinite(v) ? +v.toFixed(2) : v)).join(', '));

const f = (v) => (Number.isFinite(v) ? +v.toFixed(2) : v);
profile.shapes.slice(0, 12).forEach((s, i) => {
  const w = f(s.bbox[2] - s.bbox[0]), h = f(s.bbox[3] - s.bbox[1]);
  console.log(`  #${i} size=${w} x ${h}  area=${f(s.area)}  pts=${s.outer.length}  holes=${s.holes.length}`);
  s.holes.forEach((hh, k) => {
    const xs = hh.map((p) => p[0]), ys = hh.map((p) => p[1]);
    console.log(`      hole${k}: ${f(Math.max(...xs) - Math.min(...xs))} x ${f(Math.max(...ys) - Math.min(...ys))}  pts=${hh.length}`);
  });
});

const big = profile.shapes.filter((s) => (s.bbox[2] - s.bbox[0]) > 40 && (s.bbox[3] - s.bbox[1]) > 10);
console.log('\n  profile-like shapes (>40 x >10 mm):', big.length);
big.slice(0, 8).forEach((s) => {
  console.log(`    size=${f(s.bbox[2] - s.bbox[0])} x ${f(s.bbox[3] - s.bbox[1])} area=${f(s.area)} holes=${s.holes.length} at ${f(s.bbox[0])},${f(s.bbox[1])}`);
});
console.log('done.');
