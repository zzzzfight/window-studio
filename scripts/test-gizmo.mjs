/**
 * Gizmo maths tests: axis-constrained translation and endpoint-pivoted rotation.
 * Uses synthetic rays, so no DOM / renderer is involved.
 */
import assert from 'node:assert/strict';
import * as THREE from 'three';
import { TransformGizmo } from '../src/gizmo.js';
import { makeMember } from '../src/members.js';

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

const profile = { bbox: [0, 0, 85, 22], shapes: [] };
const ray = (ox, oy, oz, dx, dy, dz) =>
  new THREE.Ray(new THREE.Vector3(ox, oy, oz), new THREE.Vector3(dx, dy, dz).normalize());

/** Local +Z axis of a member, in world space. */
function localZ(member) {
  return new THREE.Vector3(0, 0, 1).applyMatrix4(TransformGizmo.frameOf(member).rotation);
}

console.log('gizmo maths');

test('frameOf converts mm to metres and degrees to radians', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 1000 });
  m.px = 100;
  m.py = -250;
  m.pz = 30;
  const { origin } = TransformGizmo.frameOf(m);
  assert.ok(Math.abs(origin.x - 0.1) < 1e-12);
  assert.ok(Math.abs(origin.y + 0.25) < 1e-12);
  assert.ok(Math.abs(origin.z - 0.03) < 1e-12);
});

test('endpointOf finds both ends of the bar', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 2000 });
  const a = TransformGizmo.endpointOf(m, -1);
  const b = TransformGizmo.endpointOf(m, 1);
  assert.ok(Math.abs(a.z + 1) < 1e-9, `start z=${a.z}`);
  assert.ok(Math.abs(b.z - 1) < 1e-9, `end z=${b.z}`);
  assert.ok(a.distanceTo(b) - 2 < 1e-9, 'length preserved');
});

test('endpointOf follows the member rotation', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 2000 });
  m.rz = 90; // local +Z now points along world... (Z-rotation does not move local Z)
  assert.deepEqual(TransformGizmo.endpointOf(m, 1).toArray().map((v) => Math.round(v * 1e6) / 1e6), [0, 0, 1]);
  m.rz = 0;
  m.ry = 90; // local +Z -> world +X
  const e = TransformGizmo.endpointOf(m, 1);
  assert.ok(Math.abs(e.x - 1) < 1e-9, `x=${e.x}`);
  assert.ok(Math.abs(e.z) < 1e-9, `z=${e.z}`);
});

test('translation drag moves along the grabbed axis only', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 1500 });
  const g = new TransformGizmo();
  g.attach(m);

  // grab the +X arrow: a ray straight down through x = 0.4
  assert.ok(g.beginDrag({ kind: 'translate', axis: 'x' }, { ray: ray(0.4, 1, 0, 0, -1, 0) }));
  g.dragTo({ ray: ray(1.1, 1, 0, 0, -1, 0) });

  assert.ok(Math.abs(m.px - 700) < 1e-6, `px=${m.px}, expected 700 mm`);
  assert.equal(m.py, 0, 'Y untouched');
  assert.equal(m.pz, 0, 'Z untouched');
  assert.equal(m.rx + m.ry + m.rz, 0, 'rotation untouched');
});

test('translation drag on Y and Z axes', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 1500 });
  const g = new TransformGizmo();
  g.attach(m);

  g.beginDrag({ kind: 'translate', axis: 'y' }, { ray: ray(0, 0.3, 3, 0, 0, -1) });
  g.dragTo({ ray: ray(0, 0.8, 3, 0, 0, -1) });
  assert.ok(Math.abs(m.py - 500) < 1e-6, `py=${m.py}`);
  assert.equal(m.px, 0);
  g.endDrag();

  g.beginDrag({ kind: 'translate', axis: 'z' }, { ray: ray(3, 0, -0.2, -1, 0, 0) });
  g.dragTo({ ray: ray(3, 0, 0.6, -1, 0, 0) });
  assert.ok(Math.abs(m.pz - 800) < 1e-6, `pz=${m.pz}`);
  assert.equal(m.px, 0);
});

test('translation snapping quantises to 10 mm (Alt)', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 1500 });
  const g = new TransformGizmo();
  g.attach(m);
  g.beginDrag({ kind: 'translate', axis: 'x' }, { ray: ray(0, 1, 0, 0, -1, 0) });
  g.dragTo({ ray: ray(0.4372, 1, 0, 0, -1, 0) }, { snap: true });
  assert.ok(Math.abs(m.px - 440) < 1e-6, `px=${m.px}, expected 440`);
});

test('rotation pivots about the grabbed endpoint (pivot stays put)', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 1500 });
  const g = new TransformGizmo();
  g.attach(m);

  const pivotBefore = TransformGizmo.endpointOf(m, 1); // (0, 0, 0.75)
  const otherBefore = TransformGizmo.endpointOf(m, -1);

  // rotate -90 deg about world Y through that endpoint
  assert.ok(
    g.beginDrag({ kind: 'rotate', axis: 'y', end: 1 }, { ray: ray(1, 5, 0.75, 0, -1, 0) }),
    'drag should start'
  );
  g.dragTo({ ray: ray(0, 5, 1.75, 0, -1, 0) });

  const pivotAfter = TransformGizmo.endpointOf(m, 1);
  const otherAfter = TransformGizmo.endpointOf(m, -1);

  assert.ok(pivotAfter.distanceTo(pivotBefore) < 1e-9, `pivot moved: ${pivotAfter.toArray()}`);
  assert.ok(Math.abs(m.px - 750) < 1e-6, `px=${m.px}`);
  assert.ok(Math.abs(m.pz - 750) < 1e-6, `pz=${m.pz}`);

  // the bar now lies along +X: from (0,0,0.75) to (1.5,0,0.75)
  assert.ok(otherAfter.distanceTo(new THREE.Vector3(1.5, 0, 0.75)) < 1e-6, `other end=${otherAfter.toArray()}`);
  assert.ok(Math.abs(pivotAfter.distanceTo(otherAfter) - 1.5) < 1e-9, 'length unchanged');
  assert.ok(Math.abs(localZ(m).x + 1) < 1e-9, `local Z should be -X, got ${localZ(m).toArray()}`);
});

test('rotation pivots about the other endpoint too', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 1500 });
  const g = new TransformGizmo();
  g.attach(m);
  const pivotBefore = TransformGizmo.endpointOf(m, -1); // (0,0,-0.75)

  g.beginDrag({ kind: 'rotate', axis: 'y', end: -1 }, { ray: ray(1, 5, -0.75, 0, -1, 0) });
  g.dragTo({ ray: ray(0, 5, 0.25, 0, -1, 0) }); // -90 deg about Y in the plane z=-0.75

  const pivotAfter = TransformGizmo.endpointOf(m, -1);
  assert.ok(pivotAfter.distanceTo(pivotBefore) < 1e-9, `pivot moved: ${pivotAfter.toArray()}`);
  assert.ok(Math.abs(TransformGizmo.endpointOf(m, 1).distanceTo(pivotAfter) - 1.5) < 1e-9);
});

test('rotation snapping quantises to 15 degrees (Alt)', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 1000 });
  const g = new TransformGizmo();
  g.attach(m);
  // start on +X in the plane y=0 through the end at z=+0.5
  g.beginDrag({ kind: 'rotate', axis: 'y', end: 1 }, { ray: ray(1, 5, 0.5, 0, -1, 0) });
  // 40 degrees towards +Z, snapped to 45
  const a = THREE.MathUtils.degToRad(40);
  g.dragTo({ ray: ray(10 * Math.cos(a), 5, 0.5 + 10 * Math.sin(a), 0, -1, 0) }, { snap: true });
  const turned = localZ(m);
  const angle = Math.atan2(turned.x, turned.z); // rotation of local +Z in the XZ plane
  assert.ok(Math.abs(Math.abs(THREE.MathUtils.radToDeg(angle)) - 45) < 1e-6, `angle=${THREE.MathUtils.radToDeg(angle)}`);
});

test('a second rotation composes instead of replacing', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 1500 });
  const g = new TransformGizmo();
  g.attach(m);

  g.beginDrag({ kind: 'rotate', axis: 'y', end: 1 }, { ray: ray(1, 5, 0.75, 0, -1, 0) });
  g.dragTo({ ray: ray(0, 5, 1.75, 0, -1, 0) }); // -90 about Y
  g.endDrag();
  const afterFirst = localZ(m).clone();

  g.beginDrag({ kind: 'rotate', axis: 'y', end: 1 }, { ray: ray(1, 5, 0.75, 0, -1, 0) });
  g.dragTo({ ray: ray(0, 5, 1.75, 0, -1, 0) }); // another -90 about Y
  const afterSecond = localZ(m);

  assert.ok(afterFirst.distanceTo(new THREE.Vector3(-1, 0, 0)) < 1e-6);
  assert.ok(afterSecond.distanceTo(new THREE.Vector3(0, 0, -1)) < 1e-6, `got ${afterSecond.toArray()}`);
  assert.ok(Math.abs(TransformGizmo.endpointOf(m, 1).distanceTo(TransformGizmo.endpointOf(m, -1)) - 1.5) < 1e-9);
});

test('dragTo without beginDrag is a no-op', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 1500 });
  const g = new TransformGizmo();
  g.attach(m);
  assert.equal(g.dragTo({ ray: ray(1, 1, 0, 0, -1, 0) }), false);
  assert.deepEqual([m.px, m.py, m.pz], [0, 0, 0]);
});

test('a ray parallel to the axis cannot start a translate drag', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 1500 });
  const g = new TransformGizmo();
  g.attach(m);
  assert.equal(g.beginDrag({ kind: 'translate', axis: 'x' }, { ray: ray(0, 1, 0, 1, 0, 0) }), false);
});

test('gizmo scales with camera distance (constant apparent size)', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 1500 });
  const g = new TransformGizmo();
  g.attach(m);
  const cam = new THREE.PerspectiveCamera(38, 1, 0.01, 100);

  cam.position.set(0, 0, 5);
  g.update(cam);
  const near = g.root.scale.x;
  cam.position.set(0, 0, 10);
  g.update(cam);
  const far = g.root.scale.x;

  assert.ok(far > near * 1.9, `expected ~2x, got ${far / near}`);
  assert.ok(Math.abs(g.root.position.length()) < 1e-9, 'gizmo sits on the member origin');
});

test('ring sets follow the bar orientation', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 2000 });
  const g = new TransformGizmo();
  g.attach(m);
  const cam = new THREE.PerspectiveCamera(38, 1, 0.01, 100);
  cam.position.set(0, 0, 5);
  g.update(cam);

  const s = g.root.scale.x;
  const [, setEnd] = g.ringSets;
  assert.ok(Math.abs(setEnd.group.position.z * s - 1) < 1e-9, 'ring set at +1 m');

  m.ry = 90; // bar along +X
  g.update(cam);
  const rot = new THREE.Matrix4().makeRotationY(Math.PI / 2);
  const expected = new THREE.Vector3(0, 0, 1).applyMatrix4(rot);
  const actual = setEnd.group.position.clone().multiplyScalar(g.root.scale.x);
  assert.ok(actual.distanceTo(expected) < 1e-9, `ring set at ${actual.toArray()}`);
});

test('detach hides the gizmo and blocks drags', () => {
  const m = makeMember({ id: 1, name: 'A', profile, length: 1500 });
  const g = new TransformGizmo();
  g.attach(m);
  assert.equal(g.root.visible, true);
  g.detach();
  assert.equal(g.root.visible, false);
  assert.equal(g.beginDrag({ kind: 'translate', axis: 'x' }, { ray: ray(0.4, 1, 0, 0, -1, 0) }), false);
});

console.log(`\n${passed} passed${process.exitCode ? ' (with failures)' : ''}`);
