#!/usr/bin/env node
/**
 * 把 platform.js 的 42 根方管，按 **app 的真实几何路径** 导出成三角形 JSON：
 *   extrudeShape(shape, profile, length)   —— src/geometry.js，app 造构件用的同一支
 *   syncMemberTransform(object3D, member)  —— src/geometry.js:498，app 摆放构件用的同一支
 * 于是 render_mesh.py 渲出来的图 = 浏览器里 bundle.js 该渲出来的东西（只少了材质分面）。
 *
 * 用法： node scripts/export-platform-mesh.mjs [输出路径]
 * 默认写 ../platform3d/platform_mesh.json（世界坐标，单位 m，与 app 场景一致）。
 */
import fs from 'node:fs';
import path from 'node:path';
import * as THREE from 'three';
import { extrudeShape, syncMemberTransform } from '../src/geometry.js';
import { rectTubeProfile, platformMembers } from '../src/platform.js';

const out = process.argv[2] ?? path.join('..', 'platform3d', 'platform_mesh.json');

const profile = rectTubeProfile();
const { spec, derived, members } = platformMembers(profile);

const tris = [];
const v = new THREE.Vector3();

for (const m of members) {
  const obj = new THREE.Object3D();
  syncMemberTransform(obj, m);            // 与 bundle 里 addMember → refreshMember 完全一致
  obj.updateMatrixWorld(true);
  for (const shape of profile.shapes) {
    const geo = extrudeShape(shape, profile, m.length, null);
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
}

const total = members.reduce((s, m) => s + m.length, 0);
fs.writeFileSync(out, JSON.stringify({
  meta: {
    unit: 'm (three.js 场景单位，= mm / 1000)',
    section: `${profile.bbox[2] - profile.bbox[0]}×${profile.bbox[3] - profile.bbox[1]}×${spec.wall} 方管`,
    outer: derived.outer, stepHeight: derived.stepHeight, ringOuter: derived.ringOuter,
    ringOpening: derived.ringOpening, heightRange: derived.heightRange,
    members: members.length, totalLength: total, triangles: tris.length,
  },
  members: members.map((m) => ({ name: m.name, kind: m.kind, length: m.length })),
  tris,
}, null, 0));

console.log(`构件 ${members.length} 根，下料合计 ${(total / 1000).toFixed(2)} m，三角形 ${tris.length} 个`);
console.log(`平面 ${derived.outer[0]}×${derived.outer[1]}，中央平台抬高 ${derived.stepHeight}，净空 ${derived.ringOpening.join('×')}`);
console.log(`→ ${path.resolve(out)}`);
