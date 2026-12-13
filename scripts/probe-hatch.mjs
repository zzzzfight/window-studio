/**
 * probe-hatch.mjs — HATCH entities carry their boundary paths. In real profile drawings the
 * solid areas are often hatched, and a hatch boundary is exactly the closed outline we need.
 * So: find every HATCH (model space + all named blocks) and see what boundary data survives.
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

const libredwg = await LibreDwg.create(path.resolve('node_modules/@mlightcad/libredwg-web/wasm/'));
const buf = fs.readFileSync(process.argv[2] || 'samples/85门下槛.dwg');
const ab = buf.buffer.slice(buf.byteOffset, buf.byteOffset + buf.byteLength);
const db = libredwg.convert(libredwg.dwg_read_data(ab, Dwg_File_Type.DWG));

const recs = Array.isArray(db.tables?.BLOCK_RECORD) ? db.tables.BLOCK_RECORD : (db.tables?.BLOCK_RECORD?.entries || []);
const sources = [['*model', db.entities || []]];
for (const r of recs) if (!r.name?.startsWith('*') && (r.entities || []).length) sources.push([r.name, r.entities]);

console.log('=== entity types per source ===');
for (const [name, list] of sources) {
  const t = {};
  for (const e of list) t[e.type] = (t[e.type] || 0) + 1;
  console.log(`  ${name.padEnd(22)} n=${String(list.length).padStart(4)}  ${JSON.stringify(t)}`);
}

console.log('\n=== HATCH entities ===');
let hatches = 0;
for (const [name, list] of sources) {
  for (const e of list) {
    if (e.type !== 'HATCH') continue;
    hatches++;
    console.log(`\nHATCH from "${name}" h=${e.handle} layer=${e.layer}`);
    console.log('  keys:', Object.keys(e).join(','));
    const paths = e.paths || e.boundaryPaths || e.boundary || e.loops;
    console.log('  path field:', e.paths ? 'paths' : e.boundaryPaths ? 'boundaryPaths' : e.boundary ? 'boundary' : e.loops ? 'loops' : 'NONE');
    if (paths) {
      console.log('  path count:', Array.isArray(paths) ? paths.length : typeof paths);
      if (Array.isArray(paths)) {
        for (const p of paths.slice(0, 6)) {
          console.log('    path keys:', Object.keys(p).join(','));
          const verts = p.vertices || p.polylineVertices || p.points;
          if (Array.isArray(verts) && verts.length) {
            const xs = verts.map((v) => v.x), ys = verts.map((v) => v.y);
            console.log(`    n=${verts.length} bbox=${Math.min(...xs).toFixed(2)},${Math.min(...ys).toFixed(2)} -> ${Math.max(...xs).toFixed(2)},${Math.max(...ys).toFixed(2)} closed=${p.closed ?? p.isClosed ?? p.flag ?? '?'}`);
          } else if (p.segs || p.edges) {
            console.log('    edge-based path, segs:', (p.segs || p.edges).length);
          } else {
            console.log('    ', JSON.stringify(p).slice(0, 220));
          }
        }
      }
    }
  }
}
console.log('\nhatches found =', hatches);

console.log('\n=== DIMENSION / MTEXT xdata (might carry outline text) ===');
for (const [name, list] of sources) {
  for (const e of list) {
    if (e.type === 'DIMENSION' && e.xdata) console.log(`  ${name} DIM h=${e.handle} xdata=${JSON.stringify(e.xdata).slice(0, 160)}`);
  }
}
console.log('done.');
