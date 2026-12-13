import fs from 'node:fs';
import path from 'node:path';
import { LibreDwg, Dwg_File_Type } from '@mlightcad/libredwg-web';

const wasmDir = path.resolve('node_modules/@mlightcad/libredwg-web/wasm/');
const libredwg = await LibreDwg.create(wasmDir);
const buf = fs.readFileSync('samples/85门下槛.dwg');
const ab = buf.buffer.slice(buf.byteOffset, buf.byteOffset + buf.byteLength);

const dwg = libredwg.dwg_read_data(ab, Dwg_File_Type.DWG);
if (!dwg) { console.log('read failed'); process.exit(1); }
const db = libredwg.convert(dwg);

console.log('db keys:', Object.keys(db));
console.log('header:', db.header && {
  version: db.header.version,
  insUnits: db.header.insUnits,
  extMin: db.header.extMin,
  extMax: db.header.extMax,
});
const ents = db.entities || [];
console.log('entities:', ents.length);
const counts = {};
for (const e of ents) counts[e.type] = (counts[e.type] || 0) + 1;
console.log(counts);
for (const e of ents.slice(0, 12)) {
  console.log(e.type, e.layer, e.handle, e.start, e.end, e.vertices?.length);
}
