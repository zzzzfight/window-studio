import fs from 'node:fs';
import path from 'node:path';
import { LibreDwg, Dwg_File_Type } from '@mlightcad/libredwg-web';

const wasmDir = path.resolve('node_modules/@mlightcad/libredwg-web/wasm/');
const libredwg = await LibreDwg.create(wasmDir);
const buf = fs.readFileSync('samples/85门下槛.dwg');
const ab = buf.buffer.slice(buf.byteOffset, buf.byteOffset + buf.byteLength);
const dwg = libredwg.dwg_read_data(ab, Dwg_File_Type.DWG);
const db = libredwg.convert(dwg);

const br = db.tables.BLOCK_RECORD;
console.log('BLOCK_RECORD type', typeof br, Array.isArray(br) ? br.length : Object.keys(br).slice(0, 5));
console.log(JSON.stringify(br).slice(0, 500));

const lines = [];
for (const e of db.entities || []) {
  let b = null;
  if (e.type === 'LINE') {
    const s = e.startPoint, t = e.endPoint;
    b = [Math.min(s.x, t.x), Math.min(s.y, t.y), Math.max(s.x, t.x), Math.max(s.y, t.y)];
  } else if (e.type === 'ARC') {
    b = [e.center.x - e.radius, e.center.y - e.radius, e.center.x + e.radius, e.center.y + e.radius];
  } else if (e.type === 'LWPOLYLINE') {
    const xs = e.vertices.map(v => v.x), ys = e.vertices.map(v => v.y);
    b = [Math.min(...xs), Math.min(...ys), Math.max(...xs), Math.max(...ys)];
  } else if (e.type === 'INSERT') {
    const p = e.insertionPoint || e.position;
    b = p ? [p.x, p.y, p.x, p.y] : null;
  }
  lines.push({ type: e.type, handle: e.handle, layer: e.layer, color: e.colorIndex, bbox: b, name: e.name });
}
lines.sort((a, b) => (a.bbox?.[0] ?? 1e9) - (b.bbox?.[0] ?? 1e9));
for (const l of lines) {
  console.log(l.type.padEnd(11), 'h=' + l.handle, 'layer=' + l.layer, 'c=' + l.color, l.bbox ? l.bbox.map(v => v.toFixed(1)).join(',') : '', l.name || '');
}
