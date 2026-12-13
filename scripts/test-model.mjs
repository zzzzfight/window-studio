import fs from 'node:fs';
import * as THREE from 'three';
import { extractProfile } from '../src/dxf.js';
import { extrudeShape, syncMemberTransform } from '../src/geometry.js';

const text = fs.readFileSync('samples/demo-85.dxf', 'utf8');
const p = extractProfile(text);
const L = Number(process.argv[2] || 1500);

const group = new THREE.Group();
for (const s of p.shapes) {
  group.add(new THREE.Mesh(extrudeShape(s, p, L)));
}
syncMemberTransform(group, { px: 0, py: 0, pz: 0, rx: 0, ry: 0, rz: 0 });

const box = new THREE.Box3().setFromObject(group);
console.log('shapes', p.shapes.length, 'holes', p.shapes.reduce((n, s) => n + s.holes.length, 0));
console.log('bbox m', box.min.toArray().map((v) => v.toFixed(3)), box.max.toArray().map((v) => v.toFixed(3)));

const tris = [];
group.traverse((o) => {
  if (!o.isMesh) return;
  const pos = o.geometry.attributes.position;
  for (let i = 0; i < pos.count; i += 3) {
    tris.push([0, 1, 2].map((k) => [pos.getX(i + k), pos.getY(i + k), pos.getZ(i + k)]));
  }
});

const edgeCount = new Map();
let volume = 0;
for (const tri of tris) {
  const v = tri.map((p2) => p2.map((n) => n.toFixed(5)).join(','));
  for (let i = 0; i < 3; i++) {
    const key = [v[i], v[(i + 1) % 3]].sort().join('|');
    edgeCount.set(key, (edgeCount.get(key) || 0) + 1);
  }
  const [a, b, c] = tri;
  volume += (a[0] * (b[1] * c[2] - b[2] * c[1]) - a[1] * (b[0] * c[2] - b[2] * c[0]) + a[2] * (b[0] * c[1] - b[1] * c[0])) / 6;
}

let open = 0, nonManifold = 0;
for (const c of edgeCount.values()) {
  if (c === 1) open++;
  else if (c > 2) nonManifold++;
}

const netArea = p.shapes.reduce((sum, s) => {
  const area = (pts) => Math.abs(pts.reduce((a, q, i) => {
    const r = pts[(i + 1) % pts.length];
    return a + q[0] * r[1] - r[0] * q[1];
  }, 0) / 2);
  return sum + area(s.outer) - s.holes.reduce((h, hole) => h + area(hole), 0);
}, 0);

console.log('triangles', tris.length, 'volume mm3', Math.round(volume), 'expected', Math.round(netArea * L));
console.log('edge check: open', open, 'nonManifold', nonManifold);
if (open || nonManifold) process.exitCode = 1;
if (Math.abs(volume - netArea * L) > netArea * L * 1e-6) {
  console.log('VOLUME MISMATCH');
  process.exitCode = 1;
}

fs.writeFileSync('debug/mesh.json', JSON.stringify({ triangles: tris }));
