import * as THREE from "three";
import { syncMemberTransform } from "../src/geometry.js";
import { rectTubeProfile, platformMembers } from "../src/platform.js";
const profile = rectTubeProfile();
const { members } = platformMembers(profile);
const hx=25, hy=50, TOL=0.6;
const obbOf = (m) => { const o=new THREE.Object3D(); syncMemberTransform(o,m); o.updateMatrixWorld(true); const m4=o.matrixWorld;
  const c=new THREE.Vector3().setFromMatrixPosition(m4).multiplyScalar(1000);
  return {m,c,u:[0,1,2].map(i=>new THREE.Vector3().setFromMatrixColumn(m4,i).normalize()),e:[hx,hy,m.length/2]}; };
function penetration(a,b){const axes=[...a.u,...b.u];
 for(const ua of a.u)for(const ub of b.u){const x=new THREE.Vector3().crossVectors(ua,ub); if(x.lengthSq()>1e-12)axes.push(x.normalize());}
 let best=Infinity; const d=new THREE.Vector3().subVectors(b.c,a.c);
 for(const axis of axes){let ra=0,rb=0;for(let i=0;i<3;i++){ra+=a.e[i]*Math.abs(axis.dot(a.u[i]));rb+=b.e[i]*Math.abs(axis.dot(b.u[i]));}
  const dist=Math.abs(d.dot(axis)); if(dist>ra+rb-TOL)return 0; best=Math.min(best,ra+rb-dist);} return best;}
const boxes=members.map(obbOf);
const hits=[];
for(let i=0;i<boxes.length;i++)for(let j=i+1;j<boxes.length;j++){const p=penetration(boxes[i],boxes[j]); if(p>TOL)hits.push({i,j,a:members[i],b:members[j],depth:p,ca:boxes[i].c.toArray().map(v=>+v.toFixed(0)),cb:boxes[j].c.toArray().map(v=>+v.toFixed(0))});}
for (const h of hits.slice(0,6)) console.log(h.depth.toFixed(1), h.i, h.a.name, h.ca, "|", h.j, h.b.name, h.cb);
