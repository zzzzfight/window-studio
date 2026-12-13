import * as THREE from "three";
import { extrudeShape, syncMemberTransform } from "../src/geometry.js";
import { rectTubeProfile, eulerFromBasis } from "../src/platform.js";
const profile = rectTubeProfile();
const shape = profile.shapes[0];
const [rx,ry,rz] = eulerFromBasis([1,0,0],[0,1,0]);
for (const dir of [0,90,180,270]) {
  const m = { length: 1000, px: 500, py: -50, pz: 25, rx, ry, rz };
  const obj = new THREE.Object3D(); syncMemberTransform(obj, m); obj.updateMatrixWorld(true);
  const geo = extrudeShape(shape, profile, m.length, { angle: 45, dir });
  const pos = geo.attributes.position, v = new THREE.Vector3();
  let ax=-1e9, axAtZ0=-1e9, axAtZ50=-1e9, z0=1e9, z50=-1e9;
  const pts = [];
  for (let i=0;i<pos.count;i++){ v.fromBufferAttribute(pos,i).applyMatrix4(obj.matrixWorld); pts.push([v.x*1000, v.z*1000]); }
  for (const [x,z] of pts) {
    ax = Math.max(ax, x);
    if (Math.abs(z-0) < 0.01) axAtZ0 = Math.max(axAtZ0, x);
    if (Math.abs(z-50) < 0.01) axAtZ50 = Math.max(axAtZ50, x);
    z0 = Math.min(z0, z); z50 = Math.max(z50, z);
  }
  console.log(`dir=${String(dir).padStart(3)}  maxX=${ax.toFixed(1)}  x@z=0:${axAtZ0===-1e9?'-':axAtZ0.toFixed(1)}  x@z=50:${axAtZ50===-1e9?'-':axAtZ50.toFixed(1)}  z:[${z0.toFixed(1)},${z50.toFixed(1)}]`);
}
