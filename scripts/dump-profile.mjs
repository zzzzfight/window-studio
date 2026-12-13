/* Dumps the 2D section geometry of a DXF so the offline renderer can draw it.
 * Usage: node scripts/dump-profile.mjs <dxf> <out.json> */
import fs from 'node:fs';
import { extractProfile } from '../src/dxf.js';

const src = process.argv[2] || 'samples/demo-85.dxf';
const out = process.argv[3] || 'debug/visual-profile.json';

const p = extractProfile(fs.readFileSync(src, 'utf8'));
const shapes = p.shapes.map((s) => ({
  outer: s.outer,
  holes: s.holes,
  bbox: s.bbox,
  area: s.area,
}));

fs.writeFileSync(out, JSON.stringify({ src, bbox: p.bbox, units: p.units, stats: p.stats, shapes }));
console.log(`${out}: ${shapes.length} shape(s), ${p.stats.loops} loop(s), segments ${p.stats.segments}, dangling ${p.stats.dangling}`);
