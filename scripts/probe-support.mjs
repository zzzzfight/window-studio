import { rectTubeProfile, platformMembers } from "../src/platform.js";
import { memberWorldBox } from "../src/geometry.js";
const p = rectTubeProfile();
const { members } = platformMembers(p);
const sup = members.filter(m => m.kind === "post");
let bad = 0;
for (const m of sup) {
  const b = memberWorldBox({ ...m, profile: p });
  const y0 = b.min.y * 1000, y1 = b.max.y * 1000;
  const okTop = Math.abs(y1 - 650) < 1, okBot = y0 <= 0.5;
  if (!(okTop && okBot)) { bad++; console.log("BAD", m.name, y0.toFixed(1), y1.toFixed(1)); }
}
console.log(`平台支撑 ${sup.length} 根：底到格栅顶面(≤0)，顶到平台底面(650) —— 不合格 ${bad} 根`);
console.log(sup.map(m => `${m.name}@(${m.px.toFixed(0)},${m.pz.toFixed(0)})`).join("  "));
const ring = members.filter(m => m.kind === "ring");
console.log("平台四沿条数", ring.length, "顶面 y =", (memberWorldBox({...ring[0], profile:p}).max.y*1000).toFixed(0));
