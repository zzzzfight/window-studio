import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

// Node's fetch does not handle file:// URLs; serve local WASM files ourselves.
const realFetch = globalThis.fetch;
globalThis.fetch = async (input, init) => {
  const url = typeof input === 'string' ? input : input.url;
  if (url.startsWith('file:')) {
    const p = fileURLToPath(url);
    const data = fs.readFileSync(p);
    return new Response(data, { headers: { 'Content-Type': 'application/wasm' } });
  }
  return realFetch(input, init);
};

const { convertDwgToDxf, getDwgVersion, getDwgReleaseName } = await import('@cadview/dwg');

const file = path.resolve('samples/85门下槛.dwg');
const buf = fs.readFileSync(file);
const ab = buf.buffer.slice(buf.byteOffset, buf.byteOffset + buf.byteLength);
console.log('version:', getDwgVersion(ab), getDwgReleaseName(getDwgVersion(ab)));

const wasmUrl = new URL('../node_modules/@cadview/dwg/dist/libredwg.wasm', import.meta.url);
console.log('wasm:', fileURLToPath(wasmUrl));
const t0 = Date.now();
const dxf = await convertDwgToDxf(ab, { wasmUrl: wasmUrl.href, timeout: 120000 });
console.log('converted in', Date.now() - t0, 'ms; chars:', dxf.length);
fs.writeFileSync('samples/85门下槛.dxf', dxf);
console.log('written samples/85门下槛.dxf');
