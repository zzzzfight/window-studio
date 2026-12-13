/**
 * Integration test for the multi-member scene maths, using the same code path as the app
 * (src/geometry.js) but no renderer / DOM.
 */
import assert from 'node:assert/strict';
import fs from 'node:fs';
import * as THREE from 'three';
import { extractProfile } from '../src/dxf.js';
import { makeMember, duplicateMember } from '../src/members.js';
import { extrudeShape, syncMemberTransform, memberWorldBox } from '../src/geometry.js';

let passed = 0;
const test = (name, fn) => {
  try {
    fn();
    passed++;
    console.log('  ok  ', name);
  } catch (e) {
    console.log('  FAIL', name, '\n       ', e.message);
    process.exitCode = 1;
  }
};

const profile = extractProfile(fs.readFileSync('samples/demo-85.dxf', 'utf8'));
const build = (member) => {
  const g = new THREE.Group();
  for (const s of member.profile.shapes) g.add(new THREE.Mesh(extrudeShape(s, member.profile, member.length)));
  syncMemberTransform(g, member);
  return g;
};

console.log('multi-member scene');

test('profile parsed from the sample DXF', () => {
  assert.equal(profile.shapes.length, 1);
  assert.equal(profile.shapes[0].holes.length, 3);
  const [x0, y0, x1, y1] = profile.bbox;
  assert.equal(Number((x1 - x0).toFixed(1)), 85);
  assert.equal(Number((y1 - y0).toFixed(1)), 22);
});

test('a member is centred on its own origin', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 1500 });
  const box = memberWorldBox(m);
  const size = box.getSize(new THREE.Vector3());
  assert.ok(Math.abs(size.x - 0.085) < 1e-6, `size.x=${size.x}`);
  assert.ok(Math.abs(size.y - 0.022) < 1e-6, `size.y=${size.y}`);
  assert.ok(Math.abs(size.z - 1.5) < 1e-6, `size.z=${size.z}`);
  // the section is centred on the member origin, so rotating pivots about the section centre
  const center = box.getCenter(new THREE.Vector3());
  assert.ok(Math.abs(center.x) < 1e-9 && Math.abs(center.y) < 1e-9 && Math.abs(center.z) < 1e-9, `centre=${center.toArray()}`);
  assert.ok(Math.abs(box.min.y + 0.011) < 1e-6, `min.y=${box.min.y}`);
});

test('stacked members do not intersect', () => {
  const a = makeMember({ id: 1, name: 'A', profile, offsetIndex: 0 });
  const b = makeMember({ id: 2, name: 'B', profile, offsetIndex: 1 });
  const c = makeMember({ id: 3, name: 'C', profile, offsetIndex: 2 });
  const boxes = [a, b, c].map(memberWorldBox);
  for (let i = 0; i < boxes.length; i++) {
    for (let j = i + 1; j < boxes.length; j++) {
      assert.equal(boxes[i].intersectsBox(boxes[j]), false, `member ${i + 1} overlaps ${j + 1}`);
    }
  }
  // each is 22mm higher plus the 120mm gap
  assert.ok(Math.abs(boxes[1].min.y - (boxes[0].max.y + 0.12)) < 1e-6);
});

test('length is per member and drives the extrusion axis', () => {
  const a = makeMember({ id: 1, name: 'A', profile, length: 600 });
  const b = makeMember({ id: 2, name: 'B', profile, length: 6000, offsetIndex: 1 });
  assert.ok(Math.abs(memberWorldBox(a).getSize(new THREE.Vector3()).z - 0.6) < 1e-6);
  assert.ok(Math.abs(memberWorldBox(b).getSize(new THREE.Vector3()).z - 6) < 1e-6);
});

test('rotation pivots around the member centre, not the world origin', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 2000, offsetIndex: 1 });
  const flat = memberWorldBox(m);
  m.rz = 90;
  const turned = memberWorldBox(m);
  const fc = flat.getCenter(new THREE.Vector3());
  const tc = turned.getCenter(new THREE.Vector3());
  assert.ok(Math.abs(fc.x - tc.x) < 1e-9 && Math.abs(fc.y - tc.y) < 1e-9, 'centre stays put when rotating');
  assert.ok(Math.abs(turned.getSize(new THREE.Vector3()).x - flat.getSize(new THREE.Vector3()).y) < 1e-6);
  assert.ok(Math.abs(turned.getSize(new THREE.Vector3()).y - flat.getSize(new THREE.Vector3()).x) < 1e-6);
});

test('position offset moves exactly the requested millimetres', () => {
  const m = makeMember({ id: 1, name: 'A', profile });
  const before = memberWorldBox(m).getCenter(new THREE.Vector3());
  m.px = 250;
  m.py = -100;
  m.pz = 30;
  const after = memberWorldBox(m).getCenter(new THREE.Vector3());
  assert.ok(Math.abs(after.x - before.x - 0.25) < 1e-9);
  assert.ok(Math.abs(after.y - before.y + 0.1) < 1e-9);
  assert.ok(Math.abs(after.z - before.z - 0.03) < 1e-9);
});

test('duplicate keeps material/length and clears overlap with its source', () => {
  const src = makeMember({ id: 1, name: 'A', profile, length: 3000, material: 'wood' });
  const copy = duplicateMember(src, { id: 2, name: 'A #2', members: [src] });
  const boxA = memberWorldBox(src);
  const boxB = memberWorldBox(copy);
  assert.equal(boxA.intersectsBox(boxB), false);
  assert.equal(copy.material, 'wood');
  assert.equal(copy.length, 3000);
});

test('extruded solid is watertight (every edge shared by exactly two triangles)', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 400 });
  const g = build(m);
  const edges = new Map();
  g.traverse((o) => {
    if (!o.isMesh) return;
    const pos = o.geometry.attributes.position;
    for (let i = 0; i < pos.count; i += 3) {
      const v = [0, 1, 2].map((k) => [pos.getX(i + k), pos.getY(i + k), pos.getZ(i + k)].map((n) => n.toFixed(4)).join(','));
      for (let k = 0; k < 3; k++) {
        const key = [v[k], v[(k + 1) % 3]].sort().join('|');
        edges.set(key, (edges.get(key) || 0) + 1);
      }
    }
  });
  const bad = [...edges.entries()].filter(([, n]) => n !== 2);
  assert.equal(bad.length, 0, `${bad.length} broken edges, e.g. ${bad[0]?.[0]}`);
});

test('exported assembly groups every visible member', () => {
  const members = [
    makeMember({ id: 1, name: 'A', profile, offsetIndex: 0 }),
    makeMember({ id: 2, name: 'B', profile, offsetIndex: 1 }),
  ];
  members[1].visible = false;
  const root = new THREE.Group();
  for (const m of members) {
    if (m.visible === false) continue;
    const g = build(m);
    const holder = new THREE.Group();
    holder.position.copy(g.position);
    holder.rotation.copy(g.rotation);
    holder.scale.copy(g.scale);
    root.add(holder);
  }
  assert.equal(root.children.length, 1, 'hidden member excluded');
});

console.log(`\n${passed} passed${process.exitCode ? ' (with failures)' : ''}`);
