#!/usr/bin/env node
/**
 * 把 platform.js 的 48 根方管，按 **app 的真实几何路径** 导出成 JSON：
 *   extrudeShape(shape, profile, length, cut)  —— src/geometry.js，app 造构件用的同一支
 *   syncMemberTransform(object3D, member)      —— src/geometry.js:498，app 摆放构件用的同一支
 * 于是渲出来的图 = 浏览器里 bundle.js 该渲出来的东西（只少了材质分面）。
 *
 * 每根构件同时给出：全局三角形区间 triStart/triCount（供 3D DXF 分层）、
 * 平面投影凸包 plan（供 2D 排版图）、断面标签 section、切角 cut（供下料清单）。
 *
 * 用法： node scripts/export-platform-mesh.mjs [输出路径]
 * 默认写 ../platform3d/platform_mesh.json（世界坐标，单位 m，与 app 场景一致）。
 */
import fs from 'node:fs';
import path from 'node:path';
import * as THREE from 'three';
import { extrudeShape, syncMemberTransform } from '../src/geometry.js';
import { platformMembers } from '../src/platform.js';

const out = process.argv[2] ?? path.join('..', 'platform3d', 'platform_mesh.json');

const { spec, derived, members } = platformMembers();

const tris = [];
const v = new THREE.Vector3();

/** 平面 (x,z) 凸包（单调链），点已按米给入，返回毫米、逆时针。 */
function hullXZ(pts) {
  const p = pts.map((q) => [q[0], q[1]]).sort((a, b) => a[0] - b[0] || a[1] - b[1]);
  const cross = (o, a, b) => (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]);
  const lower = [], upper = [];
  for (const q of p) { while (lower.length >= 2 && cross(lower[lower.length - 2], lower[lower.length - 1], q) <= 0) lower.pop(); lower.push(q); }
  for (const q of p) { while (upper.length >= 2 && cross(upper[upper.length - 2], upper[upper.length - 1], q) <= 0) upper.pop(); upper.push(q); }
  const h = lower.concat(upper.slice(1, -1));
  return h.map((q) => [+(q[0] * 1000).toFixed(3), +(q[1] * 1000).toFixed(3)]);   // mm
}

const parts = members.map((m) => {
  const obj = new THREE.Object3D();
  syncMemberTransform(obj, m);            // 与 bundle 里 addMember → refreshMember 完全一致
  obj.updateMatrixWorld(true);
  const triStart = tris.length;
  for (const shape of m.profile.shapes) {
    const geo = extrudeShape(shape, m.profile, m.length, m.cut ?? null, m.cutBot ?? null);
    const pos = geo.attributes.position;
    const idx = geo.index;
    const count = idx ? idx.count : pos.count;
    for (let i = 0; i < count; i += 3) {
      const tri = [];
      for (let k = 0; k < 3; k++) {
        const vi = idx ? idx.getX(i + k) : i + k;
        v.fromBufferAttribute(pos, vi).applyMatrix4(obj.matrixWorld);
        tri.push([+v.x.toFixed(9), +v.y.toFixed(9), +v.z.toFixed(9)]);   // m
      }
      tris.push(tri);
    }
    geo.dispose?.();
  }

  // 平面投影：两端各 4 个断面对角点（局部 mm）→ 世界 m → (x,z) 凸包
  const bb = m.profile.bbox;
  const hx = (bb[2] - bb[0]) / 2, hy = (bb[3] - bb[1]) / 2, hz = m.length / 2;
  const local = [];
  for (const sz of [hz, -hz]) for (const sx of [hx, -hx]) for (const sy of [hy, -hy]) local.push([sx, sy, sz]);
  const world = local.map((q) => v.set(q[0], q[1], q[2]).applyMatrix4(obj.matrixWorld).clone());
  const plan = hullXZ(world.map((q) => [q.x, q.z]));

  return {
    name: m.name, kind: m.kind, length: +m.length.toFixed(3),
    section: `${bb[2] - bb[0]}×${bb[3] - bb[1]}×${spec.wall}`,
    plane: [bb[2] - bb[0], bb[3] - bb[1]],
    cut: m.cut ? { angle: +m.cut.angle.toFixed(3), dir: +m.cut.dir.toFixed(3) } : null,
    triStart, triCount: tris.length - triStart, plan,
  };
});

const total = members.reduce((s, m) => s + m.length, 0);
fs.writeFileSync(out, JSON.stringify({
  meta: {
    unit: 'm (three.js 场景单位，= mm / 1000)',
    section: `中央平台 ${spec.ringSecW}×${spec.ringSecH}×${spec.wall}，其余 ${spec.perW}×${spec.perH}×${spec.wall}`,
    outer: derived.outer, stepHeight: derived.stepHeight, ringOuter: derived.ringOuter,
    ringOpening: derived.ringOpening, heightRange: derived.heightRange,
    members: members.length, totalLength: total, triangles: tris.length,
  },
  members: parts,
  tris,
}, null, 0));

console.log(`构件 ${members.length} 根，下料合计 ${(total / 1000).toFixed(2)} m，三角形 ${tris.length} 个`);
console.log(`平面 ${derived.outer[0]}×${derived.outer[1]}，中央平台抬高 ${derived.stepHeight}，净空 ${derived.ringOpening.join('×')}`);
console.log(`→ ${path.resolve(out)}`);
