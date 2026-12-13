#!/usr/bin/env node
/**
 * 平台杆件「不搭接」检查：任意两根管子的实体不许互相穿插。
 *
 * 做法：把每根构件按 app 的真实摆放（geometry.js#syncMemberTransform）算成
 * 世界坐标下的 OBB（中心 + 三个半轴 + 半长），再两两做 SAT 分离轴测试。
 *
 * 判据分两档 —— 焊接不等于不接触：
 *   · 交叠 ≤ WELD（55mm）：角块 / 端面顶在别人身上，属于焊缝贴合，合格；
 *   · 交叠 >  WELD：两根管子的中段互插（就是"搭接"），不合格。
 * 原来那版是"任何交叠都算错"，结果把四角本来就该叠在一起的角块也判成错。
 *
 * 用法： node scripts/test-platform-joints.mjs
 */
import * as THREE from 'three';
import { syncMemberTransform } from '../src/geometry.js';
import { platformMembers } from '../src/platform.js';

const { spec, members } = platformMembers();

const TOL = 0.6;                                     // mm，小于这个的交叠当贴合毛刺
const WELD = 55;                                     // mm，角块 / 端头顶住的最大交叠
const BRACE_WELD = 220;                              // mm，斜撑外端按用户要求伸进外框里（设计允许的穿插）

function obbOf(m) {
  const obj = new THREE.Object3D();
  syncMemberTransform(obj, m);
  obj.updateMatrixWorld(true);
  const m4 = obj.matrixWorld;
  const c = new THREE.Vector3().setFromMatrixPosition(m4).multiplyScalar(1000);   // 场景单位 m → mm
  const ax = new THREE.Vector3().setFromMatrixColumn(m4, 0).normalize();   // 截面第一维
  const ay = new THREE.Vector3().setFromMatrixColumn(m4, 1).normalize();   // 截面第二维
  const az = new THREE.Vector3().setFromMatrixColumn(m4, 2).normalize();   // 轴线
  const bb = m.profile.bbox;                                              // 每根用自己的断面
  return { m, c, u: [ax, ay, az], e: [(bb[2] - bb[0]) / 2, (bb[3] - bb[1]) / 2, m.length / 2] };
}

/** 15 轴 SAT；返回相交深度（沿最小分离轴 <TOL 视为不相交）。 */
function penetration(a, b) {
  const axes = [...a.u, ...b.u];
  for (const ua of a.u) for (const ub of b.u) {
    const x = new THREE.Vector3().crossVectors(ua, ub);
    if (x.lengthSq() > 1e-12) axes.push(x.normalize());
  }
  let best = Infinity;
  const d = new THREE.Vector3().subVectors(b.c, a.c);
  for (const axis of axes) {
    let ra = 0, rb = 0;
    for (let i = 0; i < 3; i++) ra += a.e[i] * Math.abs(axis.dot(a.u[i]));
    for (let i = 0; i < 3; i++) rb += b.e[i] * Math.abs(axis.dot(b.u[i]));
    const dist = Math.abs(d.dot(axis));
    if (dist > ra + rb - TOL) return 0;          // 这条轴上已经分开
    best = Math.min(best, ra + rb - dist);       // 重叠深度
  }
  return best;
}

const boxes = members.map(obbOf);
const hits = [];
for (let i = 0; i < boxes.length; i++) {
  for (let j = i + 1; j < boxes.length; j++) {
    const p = penetration(boxes[i], boxes[j]);
    if (p > TOL) hits.push({ a: members[i], b: members[j], depth: p });
  }
}

const isBracePair = (h) => (h.a.kind === 'brace' && h.b.kind === 'frame') || (h.b.kind === 'brace' && h.a.kind === 'frame');
const weld = hits.filter((h) => h.depth <= (isBracePair(h) ? BRACE_WELD : WELD));
const crossing = hits.filter((h) => h.depth > (isBracePair(h) ? BRACE_WELD : WELD));

console.log(`构件 ${members.length} 根，两两 ${boxes.length * (boxes.length - 1) / 2} 对`);
console.log(`  焊缝贴合（≤${WELD}mm，角块 / 端面顶住）${weld.filter((h) => !isBracePair(h)).length} 对`);
console.log(`  斜撑 × 外框（≤${BRACE_WELD}mm，斜撑按用户要求伸进外框里）${weld.filter(isBracePair).length} 对`);

if (!crossing.length) {
  console.log(`OK 没有中段互插的杆件（${members.length} 根全部是端面顶住 / 分开 / 角块叠焊）`);
  process.exit(0);
}
console.log(`FAIL ${crossing.length} 对杆件中段互插（>${WELD}mm，属于搭接）：`);
for (const h of crossing.sort((x, y) => y.depth - x.depth).slice(0, 40)) {
  console.log(`  ${h.depth.toFixed(1).padStart(6)} mm  ${h.a.name}  ×  ${h.b.name}`);
}
if (crossing.length > 40) console.log(`  … 还有 ${crossing.length - 40} 对`);
process.exit(1);
