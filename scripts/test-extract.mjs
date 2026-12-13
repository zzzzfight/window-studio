import fs from 'node:fs';
import { extractProfile } from '../src/dxf.js';
const text = fs.readFileSync('samples/demo-85.dxf','utf8');
const p = extractProfile(text);
console.log('units', p.units, 'scale', p.unitScale, 'stats', p.stats);
console.log('bbox', p.bbox);
console.log('shapes', p.shapes.length);
for (const s of p.shapes) console.log(' outer pts', s.outer.length, 'holes', s.holes.length, 'area', s.area.toFixed(1), 'bbox', s.bbox.map(v=>v.toFixed(1)));
for (const l of p.loops) console.log(' loop depth', l.depth, 'parent', l.parent, 'area', l.area.toFixed(1), 'pts', l.points.length);
