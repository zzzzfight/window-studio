import * as THREE from "three";
import { syncMemberTransform } from "../src/geometry.js";
import { rectTubeProfile, platformMembers } from "../src/platform.js";
const { members } = platformMembers(rectTubeProfile());
const pick = (n) => members.find(m => m.name === n);
for (const n of ["横格栅 1000·左段", "斜撑·右上", "外框·上"]) {
  const m = pick(n); if (!m) { console.log(n, "MISSING"); continue; }
  const o = new THREE.Object3D(); syncMemberTransform(o, m); o.updateMatrixWorld(true);
  const p = new THREE.Vector3().setFromMatrixPosition(o.matrixWorld).multiplyScalar(1000);
  console.log(n, "center", p.toArray().map(v=>+v.toFixed(1)), "len", m.length, "pos", [m.px,m.py,m.pz], "euler", [m.rx,m.ry,m.rz].map(v=>+v.toFixed(1)));
}
console.log("names sample:", members.slice(0,6).map(m=>m.name).join(" | "));
console.log("count", members.length, JSON.stringify(members.reduce((a,m)=>(a[m.kind]=(a[m.kind]||0)+1,a),{})));
