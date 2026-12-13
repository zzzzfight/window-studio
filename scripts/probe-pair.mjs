import * as THREE from "three";
import { syncMemberTransform } from "../src/geometry.js";
import { rectTubeProfile, platformMembers } from "../src/platform.js";
const profile = rectTubeProfile();
const { members } = platformMembers(profile);
const hx = 25, hy = 50, TOL = 0.6;
const obbOf = (m) => {
  const obj = new THREE.Object3D(); syncMemberTransform(obj, m); obj.updateMatrixWorld(true);
  const m4 = obj.matrixWorld;
  const c = new THREE.Vector3().setFromMatrixPosition(m4).multiplyScalar(1000);
  return { m, c, u: [0,1,2].map(i=>new THREE.Vector3().setFromMatrixColumn(m4,i).normalize()), e:[hx,hy,m.length/2] };
};
const pen = (a,b) => {
  const axes=[...a.u,...b.u];
  for (const ua of a.u) for (const ub of b.u){const x=new THREE.Vector3().crossVectors(ua,ub); if(x.lengthSq()>1e-12) axes.push(x.normalize());}
  let best=Infinity, worst=null; const d=new THREE.Vector3().subVectors(b.c,a.c);
  for (const ax of axes){
    let ra=0,rb=0; for(let i=0;i<3;i++){ra+=a.e[i]*Math.abs(ax.dot(a.u[i])); rb+=b.e[i]*Math.abs(ax.dot(b.u[i]));}
    const dist=Math.abs(d.dot(ax));
    if (dist>ra+rb-TOL) return {pen:0};
    const p=ra+rb-dist; if(p<best){best=p;worst={ra,rb,dist};}
  }
  return {pen:best,worst};
};
const A=obbOf(members.find(m=>m.name==="横格栅 1000·左段"));
const B=obbOf(members.find(m=>m.name==="斜撑·右上"));
console.log("A c",A.c.toArray().map(v=>+v.toFixed(1)),"u",A.u.map(v=>v.toArray().map(x=>+x.toFixed(2))),"e",A.e);
console.log("B c",B.c.toArray().map(v=>+v.toFixed(1)),"u",B.u.map(v=>v.toArray().map(x=>+x.toFixed(2))),"e",B.e);
console.log("pen", pen(A,B));
