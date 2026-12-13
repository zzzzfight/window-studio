import assert from 'node:assert/strict';
import {
  clampLength,
  sectionSize,
  uniqueName,
  makeMember,
  duplicateMember,
  removeMemberById,
  applyMaterialToAll,
  DEFAULT_LENGTH,
  MAX_LENGTH,
  MIN_LENGTH,
  STACK_GAP,
} from '../src/members.js';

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

const profile = (w, h) => ({ bbox: [0, 0, w, h], shapes: [] });

console.log('members model');

test('clampLength clamps and rounds', () => {
  assert.equal(clampLength(1500), 1500);
  assert.equal(clampLength(5), MIN_LENGTH);
  assert.equal(clampLength(999999), MAX_LENGTH);
  assert.equal(clampLength(1500.6), 1501);
  assert.equal(clampLength('2400'), 2400);
  assert.equal(clampLength('abc'), DEFAULT_LENGTH);
  assert.equal(clampLength(null), DEFAULT_LENGTH);
});

test('sectionSize reads bbox', () => {
  assert.deepEqual(sectionSize(profile(85, 22)), { w: 85, h: 22 });
});

test('uniqueName avoids collisions', () => {
  const list = [{ name: '框料' }, { name: '框料 #2' }];
  assert.equal(uniqueName([], '框料'), '框料');
  assert.equal(uniqueName(list, '框料'), '框料 #3');
  assert.equal(uniqueName(list, '扇料'), '扇料');
});

test('first member sits on the ground, later ones stack', () => {
  const a = makeMember({ id: 1, name: 'A', profile: profile(85, 22), offsetIndex: 0 });
  const b = makeMember({ id: 2, name: 'B', profile: profile(85, 22), offsetIndex: 1 });
  assert.equal(a.py, 0);
  assert.equal(b.py, 22 + STACK_GAP);
  assert.equal(a.length, DEFAULT_LENGTH);
  assert.equal(a.visible, true);
  assert.deepEqual([a.px, a.pz, a.rx, a.ry, a.rz], [0, 0, 0, 0, 0]);
});

test('makeMember honours length + material and clamps length', () => {
  const m = makeMember({ id: 3, name: 'C', profile: profile(60, 40), length: 999999, material: 'wood' });
  assert.equal(m.length, MAX_LENGTH);
  assert.equal(m.material, 'wood');
});

test('duplicateMember copies section and material, stacks above source', () => {
  const src = makeMember({ id: 1, name: 'A', profile: profile(85, 22), length: 3000, material: 'champagne' });
  src.py = 500;
  src.rz = 45;
  const copy = duplicateMember(src, { id: 9, name: 'A #2', members: [src] });
  assert.equal(copy.id, 9);
  assert.equal(copy.length, 3000);
  assert.equal(copy.material, 'champagne');
  assert.equal(copy.rz, 45);
  assert.equal(copy.py, 500 + 22 + STACK_GAP);
  assert.equal(copy.profile, src.profile, 'shares the parsed section');
  assert.notEqual(copy, src);
});

test('removeMemberById picks a sensible neighbour', () => {
  const list = [1, 2, 3].map((i) => ({ id: i, name: `m${i}` }));
  const mid = removeMemberById(list, 2);
  assert.deepEqual(mid.members.map((m) => m.id), [1, 3]);
  assert.equal(mid.selectedId, 3);
  assert.equal(mid.removed.id, 2);

  const last = removeMemberById(list, 3);
  assert.equal(last.selectedId, 2);

  const only = removeMemberById([{ id: 7, name: 'x' }], 7);
  assert.equal(only.selectedId, null);
  assert.equal(only.members.length, 0);

  const missing = removeMemberById(list, 99);
  assert.equal(missing.removed, null);
  assert.equal(missing.members.length, 3, 'list untouched for unknown id');
});

test('applyMaterialToAll only touches what changed', () => {
  const list = [
    { id: 1, material: 'aluminum' },
    { id: 2, material: 'wood' },
    { id: 3, material: 'aluminum' },
  ];
  assert.equal(applyMaterialToAll(list, 'aluminum'), 1);
  assert.ok(list.every((m) => m.material === 'aluminum'));
  assert.equal(applyMaterialToAll(list, 'aluminum'), 0);
});

console.log(`\n${passed} passed${process.exitCode ? ' (with failures)' : ''}`);
