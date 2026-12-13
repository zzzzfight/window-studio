import fs from 'node:fs';
import path from 'node:path';
import { LibreDwg, Dwg_File_Type } from '@mlightcad/libredwg-web';

const wasmDir = path.resolve('node_modules/@mlightcad/libredwg-web/wasm/');
const libredwg = await LibreDwg.create(wasmDir);
const buf = fs.readFileSync('samples/85门下槛.dwg');
const ab = buf.buffer.slice(buf.byteOffset, buf.byteOffset + buf.byteLength);
const dwg = libredwg.dwg_read_data(ab, Dwg_File_Type.DWG);
const db = libredwg.convert(dwg);

console.log('header keys:', Object.keys(db.header || {}));
console.log('header:', JSON.stringify(db.header).slice(0, 800));
console.log('tables keys:', Object.keys(db.tables || {}));
for (const [k, v] of Object.entries(db.tables || {})) {
  console.log('  table', k, Array.isArray(v) ? v.length : typeof v);
}

const ents = db.entities || [];
const sample = {};
for (const e of ents) {
  if (!sample[e.type]) sample[e.type] = e;
}
for (const [type, e] of Object.entries(sample)) {
  const keys = Object.keys(e);
  console.log('\n===', type, 'keys:', keys.join(', '));
  const small = {};
  for (const [k, v] of Object.entries(e)) {
    if (typeof v === 'object' && v !== null) {
      const s = JSON.stringify(v);
      small[k] = s.length > 300 ? s.slice(0, 300) + '...' : v;
    } else small[k] = v;
  }
  console.log(JSON.stringify(small, null, 1).slice(0, 2000));
}
