import * as THREE from 'three';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';
import { GLTFExporter } from 'three/addons/exporters/GLTFExporter.js';
import { STLExporter } from 'three/addons/exporters/STLExporter.js';
import { extractProfile } from './dxf.js';
import { dwgModelToDxf } from './dwg-model.js';
import { extrudeShape, syncMemberTransform, splitFacesByNormal } from './geometry.js';
import { parseAsset, assetToProfile, checkAsset, describeAsset } from './asset.js';
import { TransformGizmo } from './gizmo.js';
import { MATERIALS, FALLBACK_FINISH, resolveShapeColors } from './finish.js';
import {
  clampLength,
  uniqueName,
  makeMember,
  duplicateMember,
  removeMemberById,
  applyMaterialToAll,
  DEFAULT_MATERIAL,
} from './members.js';
import { platformMembers, SPEC } from './platform.js';

const $ = (sel) => document.querySelector(sel);

/* ------------------------------------------------------------------ */
/* state                                                               */
/* ------------------------------------------------------------------ */

/**
 * A "member" is one extruded profile instance.
 *   { id, name, profile, length, material, px, py, pz, rx, ry, rz, visible }
 * All lengths are mm, angles are degrees.
 */
const state = {
  members: [],
  selectedId: null,
  unitOverride: 0,
  edges: true,
  grid: true,
  nextId: 1,
};

/* Materials live in ./finish.js: presets, and the rule that decides which
 * surface of an imported part gets which colour. */

const selectedMember = () => state.members.find((m) => m.id === state.selectedId) ?? null;

/* ------------------------------------------------------------------ */
/* three.js scene                                                      */
/* ------------------------------------------------------------------ */

const viewport = $('#viewport');
const renderer = new THREE.WebGLRenderer({ antialias: true, preserveDrawingBuffer: true });
renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2));
renderer.outputColorSpace = THREE.SRGBColorSpace;
renderer.toneMapping = THREE.ACESFilmicToneMapping;
renderer.toneMappingExposure = 1.02;
renderer.shadowMap.enabled = true;
renderer.shadowMap.type = THREE.PCFSoftShadowMap;
viewport.appendChild(renderer.domElement);

const scene = new THREE.Scene();
scene.background = new THREE.Color(0x0a0d11);
scene.fog = new THREE.FogExp2(0x0a0d11, 0.012);

const camera = new THREE.PerspectiveCamera(38, 1, 0.005, 400);
const controls = new OrbitControls(camera, renderer.domElement);
controls.enableDamping = true;
controls.dampingFactor = 0.075;
controls.minDistance = 0.02;
controls.maxDistance = 90;
controls.maxPolarAngle = Math.PI * 0.92;
controls.enablePan = true;
controls.screenSpacePanning = true;

const pmrem = new THREE.PMREMGenerator(renderer);
scene.environment = pmrem.fromScene(new RoomEnvironment(), 0.04).texture;
scene.environmentIntensity = 0.55;

scene.add(new THREE.HemisphereLight(0xdfe9ff, 0x141a20, 1.1));

const key = new THREE.DirectionalLight(0xffffff, 3.2);
key.position.set(3, 6, 4);
key.castShadow = true;
key.shadow.mapSize.set(2048, 2048);
key.shadow.bias = -0.0004;
key.shadow.normalBias = 0.02;
scene.add(key);
scene.add(key.target);

const fill = new THREE.DirectionalLight(0x9fc4ff, 1.1);
fill.position.set(-4, 2, -3);
scene.add(fill);

const rim = new THREE.DirectionalLight(0xffffff, 1.8);
rim.position.set(0.5, 3.5, -5);
scene.add(rim);

const ground = new THREE.Mesh(
  new THREE.CircleGeometry(18, 72),
  new THREE.MeshStandardMaterial({ color: 0x0d1218, roughness: 0.96, metalness: 0 })
);
ground.rotation.x = -Math.PI / 2;
ground.receiveShadow = true;
scene.add(ground);

const grid = new THREE.GridHelper(20, 40, 0x2b3d50, 0x1a2530);
grid.material.transparent = true;
grid.material.opacity = 0.55;
scene.add(grid);

const modelRoot = new THREE.Group();
scene.add(modelRoot);

/* ---- transform gizmo ---- */
function onGizmoChange(member) {
  applyMemberTransform(member);
  refreshGlobalBounds();
  syncEditor();
}
const gizmo = new TransformGizmo(onGizmoChange);
scene.add(gizmo.root);

const groups = new Map(); // memberId -> THREE.Group
const SELECT_COLOR = new THREE.Color(0x4da3ff);
const UNSELECT_COLOR = new THREE.Color(0x0a0d10);

let viewInfo = { center: new THREE.Vector3(), dist: 1 };
let camTween = null;

/* ------------------------------------------------------------------ */
/* member rendering                                                    */
/* ------------------------------------------------------------------ */

function disposeObject(obj) {
  obj.traverse((o) => {
    o.geometry?.dispose();
    if (o.material) {
      for (const m of Array.isArray(o.material) ? o.material : [o.material]) m.dispose();
    }
  });
}

function materialDef(keyName) {
  const m = MATERIALS[keyName] ?? MATERIALS[FALLBACK_FINISH];
  return new THREE.MeshStandardMaterial({
    color: new THREE.Color(m.color),
    metalness: m.metalness,
    roughness: m.roughness,
    envMapIntensity: 1.15,
    side: THREE.DoubleSide,
  });
}

/**
 * A tinted material for one explicit colour. `def` carries the surface kind's
 * `{ metalness, roughness }`, so the elevation face of a coated profile and its
 * bare-alloy cross-section can differ in more than colour. Cached per build so a
 * profile with hundreds of loops doesn't create hundreds of materials.
 */
function tintedMaterial(cache, hex, def) {
  const key = `${hex}|${def.metalness}|${def.roughness}`;
  let m = cache.get(key);
  if (!m) {
    m = new THREE.MeshStandardMaterial({
      color: new THREE.Color(hex),
      metalness: def.metalness,
      roughness: def.roughness,
      envMapIntensity: 1.15,
      side: THREE.DoubleSide,
    });
    cache.set(key, m);
  }
  return m;
}

/** Build one member's Object3D tree (profile extruded along local Z). */
function buildMemberGroup(member) {
  const group = new THREE.Group();
  group.userData.memberId = member.id;

  const p = member.profile;
  const [minX, minY, maxX, maxY] = p.bbox;
  const L = member.length;

  const mat = materialDef(member.material);
  const tintCache = new Map();
  const edgeMat = new THREE.LineBasicMaterial({ color: 0x0a0d10, transparent: true, opacity: 0.42 });

  const addMesh = (geometry, material) => {
    const mesh = new THREE.Mesh(geometry, material);
    mesh.userData.memberId = member.id;
    mesh.userData.pickable = true;
    mesh.castShadow = true;
    mesh.receiveShadow = true;
    group.add(mesh);
    return mesh;
  };

  const styles = member.shapeStyles;
  const shapeCount = Math.min(p.shapes.length, 150);

  for (let si = 0; si < shapeCount; si++) {
    const s = p.shapes[si];
    const geo = extrudeShape(s, p, L, member.cut ?? null, member.cutBot ?? null);
    // Which colour each surface gets: the finish preset owns the aluminium
    // profiles and paints their elevation face + bare-alloy cross-section;
    // every other part class keeps the colours the CAD side gave it. See
    // resolveShapeColors() in ./finish.js.
    const { face, section, faceDef, sectionDef } = resolveShapeColors(member.material, styles?.[si]);

    let kept = geo;
    if (face || section) {
      // Two-tone: elevation faces vs section (end/sawn) faces. Split by normal
      // rather than by geometry.groups because makeConforming() drops groups.
      const parts = splitFacesByNormal(geo);
      if (parts.walls) addMesh(parts.walls, tintedMaterial(tintCache, face ?? section, faceDef));
      if (parts.caps) addMesh(parts.caps, tintedMaterial(tintCache, section ?? face, sectionDef));
      if (parts.walls || parts.caps) kept = parts.walls ?? parts.caps;
      else addMesh(geo, mat);
    } else {
      addMesh(geo, mat);
    }

    const edges = new THREE.LineSegments(new THREE.EdgesGeometry(geo, 28), edgeMat);
    edges.renderOrder = 2;
    edges.visible = state.edges;
    edges.userData.kind = 'edges';
    group.add(edges);

    // EdgesGeometry copied what it needs, so the un-split source is free to go.
    if (kept !== geo) geo.dispose();
  }

  // local selection outline (rotates with the member)
  const w = Math.max(maxX - minX, 1);
  const h = Math.max(maxY - minY, 1);
  const outline = new THREE.LineSegments(
    new THREE.EdgesGeometry(new THREE.BoxGeometry(w * 1.02, h * 1.02, L * 1.002)),
    new THREE.LineBasicMaterial({ color: SELECT_COLOR, transparent: true, opacity: 0.95, depthTest: false })
  );
  outline.renderOrder = 999;
  outline.visible = false;
  outline.userData.kind = 'outline';
  group.add(outline);

  member.edgeMat = edgeMat;
  member.outline = outline;

  applyMemberTransform(member, group);
  group.visible = member.visible !== false;
  return group;
}

function applyMemberTransform(member, group = groups.get(member.id)) {
  if (!group) return;
  syncMemberTransform(group, member);
}

/** Rebuild a single member's geometry in place. */
function refreshMember(member) {
  const old = groups.get(member.id);
  const group = buildMemberGroup(member);
  groups.set(member.id, group);
  if (old) {
    modelRoot.remove(old);
    disposeObject(old);
  }
  modelRoot.add(group);
  syncSelectionVisuals();
  refreshGlobalBounds();
}

function removeMember(id) {
  const result = removeMemberById(state.members, id);
  if (!result.removed) return;
  state.members = result.members;

  const group = groups.get(id);
  if (group) {
    modelRoot.remove(group);
    disposeObject(group);
    groups.delete(id);
  }

  state.selectedId = result.selectedId;
  syncSelectionVisuals();
  renderMemberList();
  syncEditor();
  updateHud();
  updateHint();
  refreshGlobalBounds();
}

function clearMembers() {
  for (const m of state.members) {
    const g = groups.get(m.id);
    if (g) {
      modelRoot.remove(g);
      disposeObject(g);
      groups.delete(m.id);
    }
  }
  state.members = [];
  state.selectedId = null;
  renderMemberList();
  syncEditor();
  resetFraming();
}

function resetFraming() {
  viewInfo.center.set(0, 0, 0);
  viewInfo.dist = 1.5;
  setView('iso', true);
  updateHud();
}

/* ------------------------------------------------------------------ */
/* selection                                                           */
/* ------------------------------------------------------------------ */

function select(id, { frame = false } = {}) {
  state.selectedId = id;
  syncSelectionVisuals();
  renderMemberList();
  syncEditor();
  updateHud();
  updateHint();
  const m = selectedMember();
  if (m) gizmo.attach(m);
  else gizmo.detach();
  if (m) gizmo.update(camera);
  if (frame && id != null) focusMember(id);
}

function syncSelectionVisuals() {
  for (const member of state.members) {
    const on = member.id === state.selectedId;
    if (member.outline) member.outline.visible = on;
    if (member.edgeMat) {
      member.edgeMat.color.copy(on ? SELECT_COLOR : UNSELECT_COLOR);
      member.edgeMat.opacity = on ? 0.9 : 0.42;
    }
  }
}

function focusMember(id) {
  const group = groups.get(id);
  if (!group) return;
  const box = new THREE.Box3().setFromObject(group);
  if (box.isEmpty()) return;
  const center = box.getCenter(new THREE.Vector3());
  const maxDim = Math.max(...box.getSize(new THREE.Vector3()).toArray(), 0.05);
  const dist = (maxDim / (2 * Math.tan(THREE.MathUtils.degToRad(camera.fov) / 2))) * 2.1;
  const dir = camera.position.clone().sub(controls.target).normalize();
  if (!Number.isFinite(dir.x) || dir.lengthSq() < 1e-6) dir.set(0.62, 0.42, 0.72).normalize();
  camTween = {
    fromPos: camera.position.clone(),
    toPos: center.clone().addScaledVector(dir, dist),
    fromTarget: controls.target.clone(),
    toTarget: center,
    t0: performance.now(),
    dur: 420,
  };
}

/* ------------------------------------------------------------------ */
/* bounds / lighting / HUD                                             */
/* ------------------------------------------------------------------ */

function refreshGlobalBounds() {
  if (!state.members.length) {
    resetFraming();
    return;
  }
  const box = new THREE.Box3().setFromObject(modelRoot);
  if (box.isEmpty()) return;

  const size = box.getSize(new THREE.Vector3());
  const center = box.getCenter(new THREE.Vector3());
  const maxDim = Math.max(size.x, size.y, size.z, 0.05);
  viewInfo.center.copy(center);
  viewInfo.dist = (maxDim / (2 * Math.tan(THREE.MathUtils.degToRad(camera.fov) / 2))) * 1.9;

  ground.position.y = box.min.y - 0.002;
  grid.position.y = box.min.y - 0.001;
  grid.scale.setScalar(Math.max(1, maxDim / 2.2));

  const span = maxDim * 1.6;
  key.shadow.camera.left = -span;
  key.shadow.camera.right = span;
  key.shadow.camera.top = span;
  key.shadow.camera.bottom = -span;
  key.shadow.camera.near = 0.01;
  key.shadow.camera.far = maxDim * 8;
  key.shadow.camera.updateProjectionMatrix();
  key.position.set(center.x + maxDim * 0.7, box.max.y + maxDim * 0.9, center.z + maxDim * 0.6);
  key.target.position.copy(center);
  key.target.updateMatrixWorld();

  camera.near = Math.max(maxDim / 2000, 0.004);
  camera.far = maxDim * 25;
  camera.updateProjectionMatrix();

  updateHud();
}

function updateHud() {
  $('#hudCount').textContent = String(state.members.length);
  const m = selectedMember();
  if (!m) {
    $('#hudSection').textContent = '—';
    $('#hudLength').textContent = '—';
    $('#hudCavities').textContent = '—';
    return;
  }
  const w = m.profile.bbox[2] - m.profile.bbox[0];
  const h = m.profile.bbox[3] - m.profile.bbox[1];
  const holes = m.profile.shapes.reduce((n, s) => n + s.holes.length, 0);
  $('#hudSection').textContent = `${w.toFixed(1)} × ${h.toFixed(1)} mm`;
  $('#hudLength').textContent = m.length >= 1000 ? `${(m.length / 1000).toFixed(2)} m` : `${m.length} mm`;
  $('#hudCavities').textContent = String(holes);
}

/* ------------------------------------------------------------------ */
/* camera views                                                        */
/* ------------------------------------------------------------------ */

function setView(name, instant = false) {
  const c = viewInfo.center;
  const d = viewInfo.dist;
  const targets = {
    iso: new THREE.Vector3(c.x + d * 0.62, c.y + d * 0.42, c.z + d * 0.72),
    front: new THREE.Vector3(c.x, c.y + d * 0.02, c.z + d),
    side: new THREE.Vector3(c.x + d, c.y + d * 0.04, c.z),
    top: new THREE.Vector3(c.x, c.y + d, c.z + 0.001),
  };
  const to = targets[name] ?? targets.iso;
  document.querySelectorAll('.views button[data-view]').forEach((b) => b.classList.toggle('active', b.dataset.view === name));

  if (instant) {
    camera.position.copy(to);
    controls.target.copy(c);
    controls.update();
    camTween = null;
    return;
  }
  camTween = {
    fromPos: camera.position.clone(),
    toPos: to.clone(),
    fromTarget: controls.target.clone(),
    toTarget: c.clone(),
    t0: performance.now(),
    dur: 480,
  };
}

/* ------------------------------------------------------------------ */
/* UI: loading / toast                                                 */
/* ------------------------------------------------------------------ */

function showLoading(text) {
  $('#loadingText').textContent = text;
  $('#loading').classList.remove('hidden');
}
function hideLoading() {
  $('#loading').classList.add('hidden');
}

let toastTimer = null;
function toast(msg, kind = '') {
  const el = $('#toast');
  el.textContent = msg;
  el.className = kind;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => el.classList.add('hidden'), kind === 'err' ? 12000 : kind === 'warn' ? 9000 : 5200);
}

/* ------------------------------------------------------------------ */
/* members <-> UI                                                      */
/* ------------------------------------------------------------------ */

function baseNameOf(fileName) {
  return (fileName || 'profile').replace(/\.wsasset\.json$/i, '').replace(/\.(dxf|dwg|json)$/i, '');
}

/** Create a member from an extracted profile and add it to the scene. */
function addMember(profile, name, opts = {}) {
  const member = makeMember({
    id: state.nextId++,
    name: uniqueName(state.members, name),
    profile,
    length: opts.length,
    material: opts.material ?? selectedMember()?.material ?? DEFAULT_MATERIAL,
    offsetIndex: state.members.length,
  });
  // explicit placement overrides (used by duplicate)
  for (const k of ['px', 'py', 'pz', 'rx', 'ry', 'rz', 'cut', 'cutBot']) {
    if (opts[k] !== undefined) member[k] = opts[k];
  }
  // per-shape face/section colours (imported assets carry their own)
  if (opts.shapeStyles) member.shapeStyles = opts.shapeStyles;
  // the asset's own default length beats the app default, but an explicit
  // length from the caller still wins
  if (opts.length === undefined && profile?.asset?.defaultLength) {
    member.length = clampLength(profile.asset.defaultLength);
  }
  state.members.push(member);
  refreshMember(member);
  select(member.id);
  return member;
}

function duplicateSelected() {
  const m = selectedMember();
  if (!m) return toast('先选中一根构件', 'err');
  const copy = duplicateMember(m, {
    id: state.nextId++,
    name: uniqueName(state.members, m.name),
  });
  state.members.push(copy);
  refreshMember(copy);
  select(copy.id);
  toast(`已复制：${copy.name}`, 'ok');
  return copy;
}

/* ---- member list ---- */
function renderMemberList() {
  const list = $('#memberList');
  $('#memberCount').textContent = String(state.members.length);

  if (!state.members.length) {
    list.innerHTML = '<p class="empty">还没有构件，拖入图纸或点下方按钮</p>';
    return;
  }

  list.innerHTML = '';
  for (const m of state.members) {
    const row = document.createElement('div');
    row.className = 'member-item' + (m.id === state.selectedId ? ' active' : '');
    row.dataset.id = String(m.id);

    const dot = document.createElement('span');
    dot.className = 'dot';
    dot.style.setProperty('--swatch', MATERIALS[m.material]?.swatch ?? '#9aa6b4');

    const name = document.createElement('span');
    name.className = 'm-name';
    name.textContent = m.name;
    name.title = m.name;

    const len = document.createElement('span');
    len.className = 'm-len';
    len.textContent = m.length >= 1000 ? `${(m.length / 1000).toFixed(2)}m` : `${m.length}mm`;

    const del = document.createElement('button');
    del.className = 'm-del';
    del.textContent = '×';
    del.title = '删除';
    del.addEventListener('click', (e) => {
      e.stopPropagation();
      removeMember(m.id);
    });

    row.append(dot, name, len, del);
    row.addEventListener('click', () => select(m.id));
    row.addEventListener('dblclick', () => select(m.id, { frame: true }));
    list.appendChild(row);
  }
}

/* ---- editor panel ---- */
const transformInputs = [...document.querySelectorAll('[data-tkey]')];

function syncEditor() {
  const m = selectedMember();
  $('#editor').classList.toggle('locked', !m);
  $('#editTarget').textContent = m ? m.name : '未选中构件';

  if (!m) {
    $('#lenOut').textContent = '—';
    return;
  }

  $('#lengthNum').value = m.length;
  $('#length').value = Math.min(12000, m.length);
  $('#lenOut').textContent = m.length >= 1000 ? `${(m.length / 1000).toFixed(2)} m` : `${m.length} mm`;
  paintRange(m.length);
  syncPreset(m.length);

  for (const inp of transformInputs) inp.value = m[inp.dataset.tkey];

  document.querySelectorAll('.mat').forEach((b) => b.classList.toggle('active', b.dataset.key === m.material));
}

function syncPreset(len) {
  document.querySelectorAll('#presets button').forEach((b) => {
    b.classList.toggle('active', Number(b.dataset.len) === len);
  });
}

function paintRange(len) {
  const pct = ((Math.min(12000, len) - 300) / (12000 - 300)) * 100;
  $('#length').style.background = `linear-gradient(90deg, var(--accent) ${pct}%, #26303d ${pct}%)`;
}

let rebuildTimer = null;
function scheduleRebuild() {
  const m = selectedMember();
  if (!m) return;
  clearTimeout(rebuildTimer);
  rebuildTimer = setTimeout(() => refreshMember(m), 80);
}

function setLength(value, { rebuild = true } = {}) {
  const m = selectedMember();
  if (!m) return;
  const v = clampLength(value);
  m.length = v;
  $('#lengthNum').value = v;
  $('#length').value = Math.min(12000, v);
  $('#lenOut').textContent = v >= 1000 ? `${(v / 1000).toFixed(2)} m` : `${v} mm`;
  paintRange(v);
  syncPreset(v);
  if (rebuild) refreshMember(m);
  renderMemberList();
  updateHud();
}

/* ------------------------------------------------------------------ */
/* file loading                                                        */
/* ------------------------------------------------------------------ */

/**
 * DWG import.
 *
 * Two things used to go wrong here:
 *   1. @cadview/dwg wrapped libredwg's own DXF writer, which emits an EMPTY ENTITIES
 *      section for this kind of drawing — every DWG looked like it had no geometry.
 *   2. extractProfile silently dropped every LINE entity (dxf-parser stores a LINE as
 *      `vertices: [start, end]`), so even a correct DXF came back empty.
 * Now we read the object model ourselves with @mlightcad/libredwg-web, keep the named
 * blocks and INSERTs, and serialise that to DXF for the shared extractor.
 */
let _libredwgPromise = null;
function libredwgRuntime() {
  if (!_libredwgPromise) {
    _libredwgPromise = (async () => {
      const mod = await import('@mlightcad/libredwg-web');
      // LibreDwg.create(dir) resolves the wasm as `<dir>/libredwg-web.wasm` via locateFile.
      const libredwg = await mod.LibreDwg.create(new URL('libredwg-web', document.baseURI).href);
      return { libredwg, Dwg_File_Type: mod.Dwg_File_Type };
    })();
  }
  return _libredwgPromise;
}

async function convertDwgToDxf(file) {
  const { libredwg, Dwg_File_Type } = await libredwgRuntime();
  const dwg = libredwg.dwg_read_data(await file.arrayBuffer(), Dwg_File_Type.DWG);
  if (!dwg) throw new Error('libredwg 读不出这个 DWG（文件可能损坏，或版本高于其支持范围）');
  try {
    const db = libredwg.convert(dwg);
    const { dxf, dropped, blocks } = dwgModelToDxf(db);
    if (dropped) console.warn(`DWG 导入：${dropped} 个实体无法表达为 DXF，已跳过（命名块 ${blocks} 个）`);
    return dxf;
  } finally {
    // The DwgDatabase no longer references Dwg_Data after conversion, so release the
    // wasm heap — the ACIS copies inside Region entities can be tens of KB each.
    try {
      libredwg.dwg_free(dwg);
    } catch (err) {
      console.warn('dwg_free failed (harmless):', err);
    }
  }
}

function infoTypeOf(fileName) {
  if (/\.wsasset\.json$/i.test(fileName)) return 'ASSET';
  return /\.dwg$/i.test(fileName) ? 'DWG' : 'DXF';
}

function updateInfoEmpty(profile, fileName) {
  $('#info').classList.remove('hidden');
  $('#infoName').textContent = fileName;
  $('#infoType').textContent = infoTypeOf(fileName);
  $('#infoSection').textContent = '—';
  $('#infoLoops').textContent = String(profile.stats.loops ?? 0);
  $('#infoHoles').textContent = '—';
  $('#infoArea').textContent = '—';
}

function updateInfo(profile, fileName) {
  const w = profile.bbox[2] - profile.bbox[0];
  const h = profile.bbox[3] - profile.bbox[1];
  const holes = profile.shapes.reduce((n, s) => n + s.holes.length, 0);
  // Imported assets carry the exact area (same formula as the CAD kernel, arcs
  // included); a DXF profile only has tessellated points, so fall back to those.
  const net =
    profile.exactNetArea ??
    profile.shapes.reduce((sum, s) => {
      let a = polyArea(s.outer);
      for (const hole of s.holes) a -= Math.abs(polyArea(hole));
      return sum + a;
    }, 0);

  $('#info').classList.remove('hidden');
  $('#infoName').textContent = fileName;
  $('#infoType').textContent = infoTypeOf(fileName);
  $('#infoSection').textContent = `${w.toFixed(1)} × ${h.toFixed(1)} mm`;
  $('#infoLoops').textContent = `${profile.loops.length} 个闭合环`;
  $('#infoHoles').textContent = `${holes} 个`;
  $('#infoArea').textContent = `${(net / 100).toFixed(2)} cm²`;
}

function polyArea(pts) {
  let a = 0;
  for (let i = 0; i < pts.length; i++) {
    const p = pts[i], q = pts[(i + 1) % pts.length];
    a += p[0] * q[1] - q[0] * p[1];
  }
  return a / 2;
}

/**
 * Parse `.wsasset.json` text and put it in the scene.
 *
 * The file carries its own areas, so after adding we recompute them with the
 * same closed-form formula (asset.js) and complain if they disagree -- that can
 * only mean the file was edited by hand. Returns the new member, or null when
 * the file is unusable.
 */
function addAssetFromText(text, fileName, { quiet = false } = {}) {
  const { asset, problems, warnings } = parseAsset(text);
  if (problems.length) {
    toast(`${fileName} 不是可用的资产文件：\n· ${problems.join('\n· ')}`, 'err');
    return null;
  }
  if (warnings.length) console.warn(`${fileName} 有 ${warnings.length} 处可疑：`, warnings);

  const profile = assetToProfile(asset);
  if (!profile.shapes.length) {
    updateInfoEmpty(profile, fileName);
    toast(`${fileName}：资产里没有一个非空腔的闭合环，建不出实体。`, 'err');
    return null;
  }

  updateInfo(profile, fileName);
  const member = addMember(profile, baseNameOf(fileName), { shapeStyles: profile.styles });

  const bad = checkAsset(asset).rows.filter((r) => !r.ok && !r.soft);
  const d = describeAsset(asset);
  if (bad.length) {
    toast(
      `${member.name}：已添加，但有 ${bad.length} 项面积和文件里写的对不上。\n` +
        `最可能是文件被手工改过。第一项：${bad[0].what} 文件 ${bad[0].file} / 实算 ${bad[0].mine}`,
      'err'
    );
  } else if (!quiet) {
    toast(
      `${member.name}：${d.parts} 个部件、${d.loops} 个环（${d.holes} 个空腔）→ ${profile.shapes.length} 个实体，面积核对通过。`,
      'ok'
    );
  }
  // 找不着宿主的空腔：减它是空操作，所以不影响面积，但说明图层标记和面域边界
  // 对不上，值得回 CAD 看一眼。宁可多说一句，也不要让空操作悄悄溜过去。
  if (d.orphanHoles > 0) {
    toast(
      `${member.name}：有 ${d.orphanHoles} 个空腔（共 ${d.orphanArea.toFixed(3)} mm²）不在任何材料里，` +
        `挖它等于没挖，已忽略。如果这块本来该是空的，回 CAD 看一下这 ${d.orphanHoles} 块面域的位置和图层。`,
      'warn'
    );
  }
  return member;
}

async function handleFiles(fileList) {
  const files = [...(fileList ?? [])];
  if (!files.length) return;

  let ok = 0;
  for (const file of files) {
    const isAsset = /\.wsasset\.json$/i.test(file.name);
    const isDwg = !isAsset && /\.dwg$/i.test(file.name);
    showLoading(
      files.length > 1
        ? `正在处理 ${file.name}（${ok + 1}/${files.length}）…`
        : isAsset
          ? '正在读取数字资产…'
          : isDwg
            ? `正在转换 DWG（${(file.size / 1024).toFixed(0)} KB）…`
            : '正在解析 DXF…'
    );
    try {
      if (isAsset) {
        if (addAssetFromText(await file.text(), file.name, { quiet: files.length > 1 })) ok++;
        continue;
      }

      const text = isDwg ? await convertDwgToDxf(file) : await file.text();
      const opts = state.unitOverride > 0 ? { unitScale: state.unitOverride } : {};
      const profile = extractProfile(text, opts);

      if (!profile.shapes.length) {
        updateInfoEmpty(profile, file.name);
        const types = Object.entries(profile.stats.types).map(([k, v]) => `${k} ${v}`).join('、');
        const seg = profile.stats.segments ?? 0;
        const dangling = profile.stats.dangling ?? 0;
        // A REGION / 3D solid stores its boundary only as an opaque ACIS blob, so the
        // outline genuinely is not in the file — no parser can recover it.
        const fragmented = seg > 0 && dangling > 0;
        toast(
          `${file.name}：没有找到闭合轮廓。\n` +
            `识别到：${types || '无实体'}；线段 ${seg} 段，其中 ${dangling} 处断口。\n` +
            (fragmented
              ? '轮廓被拆成了互不相连的碎片，拼不成一个闭合环。\n' +
                '请只选中这个型材的剖面对象 → EXPLODE 炸开 → 另存为 DXF 2018 后再导入。'
              : '这个截面很可能是 REGION / 3D 实体（边界以 ACIS 数据存放），文件里根本没有轮廓线。\n' +
                '浏览器端取不到它的边界：请在 AutoCAD 里 EXPLODE 后另存为 DXF 2018 导入。'),
          'err'
        );
        continue;
      }

      updateInfo(profile, file.name);
      const member = addMember(profile, baseNameOf(file.name));
      ok++;
      if (files.length === 1) toast(`已添加构件：${member.name}`, 'ok');
    } catch (err) {
      console.error(err);
      toast(`${file.name} 载入失败：${err?.message || err}`, 'err');
    }
  }
  hideLoading();
  if (ok > 1) toast(`已添加 ${ok} 个构件`, 'ok');
  if (ok) refreshGlobalBounds();
}

/* ------------------------------------------------------------------ */
/* export                                                              */
/* ------------------------------------------------------------------ */

function download(blob, filename) {
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob);
  a.download = filename;
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 2000);
}

function exportRoot() {
  // export only visible members, without helper lines / selection outline
  const root = new THREE.Group();
  for (const m of state.members) {
    const g = groups.get(m.id);
    if (!g || m.visible === false) continue;
    const holder = new THREE.Group();
    holder.position.copy(g.position);
    holder.rotation.copy(g.rotation);
    holder.scale.copy(g.scale);
    for (const child of g.children) {
      if (child.userData?.pickable) holder.add(child.clone());
    }
    root.add(holder);
  }
  root.updateMatrixWorld(true);
  return root;
}

function sceneName() {
  if (state.members.length === 1) return state.members[0].name;
  return `assembly_${state.members.length}件`;
}

$('#exportGlb').addEventListener('click', () => {
  if (!state.members.length) return toast('还没有构件可以导出', 'err');
  const exporter = new GLTFExporter();
  exporter.parse(
    exportRoot(),
    (buf) => download(new Blob([buf], { type: 'model/gltf-binary' }), `${sceneName()}.glb`),
    (err) => toast(`GLB 导出失败：${err}`, 'err'),
    { binary: true }
  );
});

$('#exportStl').addEventListener('click', () => {
  if (!state.members.length) return toast('还没有构件可以导出', 'err');
  const data = new STLExporter().parse(exportRoot(), { binary: true });
  download(new Blob([data], { type: 'model/stl' }), `${sceneName()}.stl`);
});

$('#exportJson').addEventListener('click', () => {
  if (!state.members.length) return toast('还没有构件可以导出', 'err');
  const payload = {
    units: 'mm',
    members: state.members.map((m) => ({
      name: m.name,
      lengthMm: m.length,
      material: m.material,
      position: { x: m.px, y: m.py, z: m.pz },
      rotation: { x: m.rx, y: m.ry, z: m.rz },
      bbox: m.profile.bbox,
      shapes: m.profile.shapes.map((s) => ({ outer: s.outer, holes: s.holes })),
    })),
  };
  download(new Blob([JSON.stringify(payload)], { type: 'application/json' }), `${sceneName()}.json`);
});

/* ------------------------------------------------------------------ */
/* UI wiring                                                           */
/* ------------------------------------------------------------------ */

$('#length').addEventListener('input', (e) => {
  const m = selectedMember();
  if (!m) return;
  const v = Number(e.target.value);
  m.length = v;
  $('#lengthNum').value = v;
  $('#lenOut').textContent = v >= 1000 ? `${(v / 1000).toFixed(2)} m` : `${v} mm`;
  paintRange(v);
  syncPreset(v);
  scheduleRebuild();
});
$('#lengthNum').addEventListener('change', (e) => setLength(e.target.value));

$('#presets').addEventListener('click', (e) => {
  const btn = e.target.closest('button[data-len]');
  if (!btn) return;
  setLength(btn.dataset.len);
});

transformInputs.forEach((inp) => {
  inp.addEventListener('input', () => {
    const m = selectedMember();
    if (!m) return;
    m[inp.dataset.tkey] = Number(inp.value) || 0;
    applyMemberTransform(m);
    refreshGlobalBounds();
  });
});

document.querySelectorAll('[data-quick]').forEach((btn) => {
  btn.addEventListener('click', () => {
    const m = selectedMember();
    if (!m) return;
    const q = btn.dataset.quick;
    if (q === 'rotZ90') m.rz = (((m.rz + 90) % 360) + 360) % 360;
    else if (q === 'rotX90') m.rx = (((m.rx + 90) % 360) + 360) % 360;
    else if (q === 'flip') m.rx = (((m.rx + 180) % 360) + 360) % 360;
    syncEditor();
    applyMemberTransform(m);
    refreshGlobalBounds();
  });
});

$('#resetTransform').addEventListener('click', () => {
  const m = selectedMember();
  if (!m) return;
  Object.assign(m, { px: 0, py: 0, pz: 0, rx: 0, ry: 0, rz: 0 });
  syncEditor();
  applyMemberTransform(m);
  refreshGlobalBounds();
});

$('#delMember').addEventListener('click', () => {
  const m = selectedMember();
  if (!m) return toast('先选中一根构件', 'err');
  removeMember(m.id);
});

$('#dupMember').addEventListener('click', duplicateSelected);

$('#clearAll').addEventListener('click', () => {
  if (!state.members.length) return;
  clearMembers();
  toast('已清空全部构件', 'ok');
});

$('#unit').addEventListener('change', (e) => {
  state.unitOverride = Number(e.target.value) || 0;
  toast('单位已切换；重新导入图纸后生效');
});

$('#materials').addEventListener('click', (e) => {
  const btn = e.target.closest('.mat');
  if (!btn) return;
  const m = selectedMember();
  if (!m) return toast('先选中一根构件', 'err');
  m.material = btn.dataset.key;
  refreshMember(m);
  renderMemberList();
  syncEditor();
});

$('#applyAllMat').addEventListener('click', () => {
  const m = selectedMember();
  if (!m) return toast('先选中一根构件', 'err');
  const before = state.members.map((x) => x.material);
  applyMaterialToAll(state.members, m.material);
  state.members.forEach((x, i) => {
    if (before[i] !== x.material) refreshMember(x);
  });
  renderMemberList();
  syncEditor();
  toast(`已把「${MATERIALS[m.material].label}」应用到全部构件`, 'ok');
});

$('#edges').addEventListener('change', (e) => {
  state.edges = e.target.checked;
  for (const g of groups.values()) {
    g.traverse((o) => {
      if (o.userData?.kind === 'edges') o.visible = state.edges;
    });
  }
});
$('#grid').addEventListener('change', (e) => {
  state.grid = e.target.checked;
  grid.visible = state.grid;
  ground.visible = state.grid;
});
$('#spin').addEventListener('change', (e) => {
  controls.autoRotate = e.target.checked;
  controls.autoRotateSpeed = 0.9;
});

document.querySelectorAll('.views button[data-view]').forEach((b) => b.addEventListener('click', () => setView(b.dataset.view)));

/* ---- rotate / pan navigation ---- */
let navMode = 'rotate';
function setNavMode(mode) {
  navMode = mode;
  controls.mouseButtons.LEFT = mode === 'pan' ? THREE.MOUSE.PAN : THREE.MOUSE.ROTATE;
  $('#modeRotate').classList.toggle('active', mode === 'rotate');
  $('#modePan').classList.toggle('active', mode === 'pan');
  renderer.domElement.style.cursor = mode === 'pan' ? 'grab' : 'default';
  updateHint();
}
$('#modeRotate').addEventListener('click', () => setNavMode('rotate'));
$('#modePan').addEventListener('click', () => setNavMode('pan'));

function updateHint() {
  const m = selectedMember();
  if (m) {
    $('#hint').textContent =
      '拖动箭头 = 沿世界 X/Y/Z 平移 · 拖动两端圆环 = 绕该端点旋转 · 按住 Alt 吸附(10mm/15°)';
    return;
  }
  const nav = navMode === 'pan' ? '拖动平移视角' : '拖动旋转视角';
  $('#hint').textContent = `左键点选构件 · ${nav} · 双击聚焦 · 右键平移 · 滚轮缩放`;
}

/* ---- click picking ---- */
const canvas = renderer.domElement;
const raycaster = new THREE.Raycaster();
raycaster.params.Line.threshold = 0; // never select via helper lines
const pointer = new THREE.Vector2();
let downPos = null;
/** Which member is under the given client coordinates? null for empty space. */
function setRayFromEvent(clientX, clientY) {
  const rect = canvas.getBoundingClientRect();
  pointer.x = ((clientX - rect.left) / rect.width) * 2 - 1;
  pointer.y = -((clientY - rect.top) / rect.height) * 2 + 1;
  raycaster.setFromCamera(pointer, camera);
}

function pickHandleAt(clientX, clientY) {
  setRayFromEvent(clientX, clientY);
  return gizmo.hitTest(raycaster);
}

function pickAt(clientX, clientY) {
  setRayFromEvent(clientX, clientY);
  const hits = raycaster.intersectObjects(modelRoot.children, true);
  const hit = hits.find((h) => h.object.userData?.pickable);
  return hit ? hit.object.userData.memberId : null;
}

canvas.addEventListener('pointerdown', (e) => {
  downPos = { x: e.clientX, y: e.clientY, button: e.button };

  // gizmo first: it owns the pointer while dragging a handle
  if (e.button === 0 && gizmo.member) {
    const handle = pickHandleAt(e.clientX, e.clientY);
    if (handle && gizmo.beginDrag(handle, raycaster)) {
      // OrbitControls already captured the pointer for this pointerdown and
      // ignores moves while disabled, so the camera stays put during a drag.
      controls.enabled = false;
      canvas.style.cursor = 'grabbing';
      return;
    }
  }

  if (e.shiftKey && navMode === 'rotate') {
    controls.mouseButtons.LEFT = THREE.MOUSE.PAN;
    canvas.style.cursor = 'grabbing';
  }
});

canvas.addEventListener('pointermove', (e) => {
  if (gizmo.isDragging) {
    setRayFromEvent(e.clientX, e.clientY);
    gizmo.dragTo(raycaster, { snap: e.altKey });
    return;
  }
  // hover feedback
  if (gizmo.member) {
    const handle = pickHandleAt(e.clientX, e.clientY);
    canvas.style.cursor = handle ? 'grab' : navMode === 'pan' ? 'grab' : 'default';
  }
});

canvas.addEventListener('pointerup', (e) => {
  const wasDown = downPos;
  downPos = null;

  if (gizmo.isDragging) {
    gizmo.endDrag();
    controls.enabled = true;
    canvas.style.cursor = 'default';
    renderMemberList();
    return;
  }

  if (navMode === 'rotate') controls.mouseButtons.LEFT = THREE.MOUSE.ROTATE;
  canvas.style.cursor = navMode === 'pan' ? 'grab' : 'default';
  if (!wasDown || wasDown.button !== 0 || e.shiftKey) return;
  if (Math.hypot(e.clientX - wasDown.x, e.clientY - wasDown.y) > 5) return; // it was a drag

  const id = pickAt(e.clientX, e.clientY);
  if (id !== state.selectedId) select(id);
});

canvas.addEventListener('dblclick', (e) => {
  const id = pickAt(e.clientX, e.clientY);
  if (id == null) {
    if (state.members.length) setView('iso');
    return;
  }
  if (id !== state.selectedId) select(id);
  focusMember(id);
});

/* ---- keyboard ---- */
window.addEventListener('keydown', (e) => {
  if (['INPUT', 'SELECT', 'TEXTAREA'].includes(e.target?.tagName)) return;

  if (e.key === 'Delete' || e.key === 'Backspace') {
    const m = selectedMember();
    if (m) {
      e.preventDefault();
      removeMember(m.id);
    }
    return;
  }
  if (e.key === 'Escape') {
    select(null);
    return;
  }
  if (e.key === 'd' && (e.ctrlKey || e.metaKey)) {
    e.preventDefault();
    duplicateSelected();
    return;
  }
  if (!state.members.length) return;

  const step = viewInfo.dist * 0.035;
  const right = new THREE.Vector3().setFromMatrixColumn(camera.matrixWorld, 0);
  const up = new THREE.Vector3().setFromMatrixColumn(camera.matrixWorld, 1);
  const delta = new THREE.Vector3();
  if (e.key === 'ArrowLeft') delta.addScaledVector(right, -step);
  else if (e.key === 'ArrowRight') delta.addScaledVector(right, step);
  else if (e.key === 'ArrowUp') delta.addScaledVector(up, step);
  else if (e.key === 'ArrowDown') delta.addScaledVector(up, -step);
  else if (e.key === '0') {
    setView('iso');
    return;
  } else return;
  e.preventDefault();
  camera.position.add(delta);
  controls.target.add(delta);
  controls.update();
});

/* ---- drag & drop ---- */
const drop = $('#drop');
const fileInput = $('#file');
drop.addEventListener('click', () => fileInput.click());
fileInput.addEventListener('change', (e) => {
  handleFiles(e.target.files);
  fileInput.value = '';
});

['dragenter', 'dragover'].forEach((ev) =>
  window.addEventListener(ev, (e) => {
    e.preventDefault();
    drop.classList.add('over');
  })
);
['dragleave', 'drop'].forEach((ev) =>
  window.addEventListener(ev, (e) => {
    e.preventDefault();
    if (ev === 'dragleave' && e.target !== window) return;
    drop.classList.remove('over');
  })
);
window.addEventListener('drop', (e) => {
  const files = e.dataTransfer?.files;
  if (files?.length) handleFiles(files);
});

async function loadSample() {
  showLoading('正在载入示例型材…');
  try {
    const res = await fetch('./samples/demo-85.dxf');
    const text = await res.text();
    const profile = extractProfile(text, state.unitOverride > 0 ? { unitScale: state.unitOverride } : {});
    updateInfo(profile, '85门下槛_示例.dxf');
    addMember(profile, '85门下槛_示例');
  } catch (err) {
    toast(`示例载入失败：${err}`, 'err');
  } finally {
    hideLoading();
  }
}

/* ------------------------------------------------------------------ */
/* 两层平台：图1/图2 的实测尺寸，48 根 50×100×2 方管                      */
/* ------------------------------------------------------------------ */

/**
 * 外层平台（8000 × 6800）+ 中央平台（外包 2400 × 1200 / 净空 2200 × 1000）。
 * 两种断面：其余全部 50 × 100 × 2，中央平台 100 × 150 × 2（用户 2026-12-13 口述）；
 * 斜撑外端伸进外框、在「过外框外角的竖直平分面」上切一刀（cut，只作用在 +Z 端）。
 * 每根的长度 / 位置 / 姿态由 src/platform.js 的 platformMembers() 算出来。
 * 那个模块是纯数据、不碰 three 场景，所以 scripts/test-platform.mjs
 * 能在 node 里把整套几何断言跑绿（42 根、净空、外沿、世界包围盒、欧拉姿态、斜撑下落差、切角）。
 */
function addPlatforms() {
  clearMembers();
  const { members } = platformMembers();
  for (const m of members) {
    addMember(m.profile, m.name, {
      length: m.length,
      px: m.px, py: m.py, pz: m.pz,                    // mm，构件局部 +Z 轴线
      rx: m.rx, ry: m.ry, rz: m.rz,                    // 度，Euler XYZ
      cut: m.cut ?? null,                              // 斜撑外端的截面切角 {angle, dir}
      material: DEFAULT_MATERIAL,
      shapeStyles: m.profile.styles,
    });
  }
  refreshGlobalBounds();
  setView('iso');
  const total = members.reduce((s, m) => s + m.length, 0);
  toast(`已生成 ${members.length} 根方管（下料合计 ${(total / 1000).toFixed(2)} m）：外层平台 8000 × 6800，中央平台方管 100×150、下边沿抬高 ${SPEC.ringBottom}（上下平台底面差 ${SPEC.ringBottom + 100}）`);
}

$('#platform').addEventListener('click', addPlatforms);

$('#sample').addEventListener('click', loadSample);

// The same one-click path for real digital assets — both of these are files the CAD
// plugin actually wrote with WS_ASSET on 85门下槛, nothing hand-edited:
//   85___TMP         one material loop + 2 cavities, a single 402-line part
//   85门下槛tmp      the whole threshold section: 18 loops (9 材料 + 9 空腔), 658 segments
async function loadAssetSample(url, label) {
  showLoading('正在载入数字资产…');
  try {
    const res = await fetch(url);
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    addAssetFromText(await res.text(), label);
  } catch (err) {
    toast(`数字资产载入失败：${err}`, 'err');
  } finally {
    hideLoading();
  }
}

$('#sampleAsset').addEventListener('click', () =>
  loadAssetSample('./samples/85___TMP.wsasset.json', '85门下槛_单件.wsasset.json')
);
$('#sampleAssetFull').addEventListener('click', () =>
  loadAssetSample('./samples/85门下槛tmp.wsasset.json', '85门下槛_整樘断面.wsasset.json')
);

/* ------------------------------------------------------------------ */
/* materials UI                                                        */
/* ------------------------------------------------------------------ */

for (const [k, m] of Object.entries(MATERIALS)) {
  const b = document.createElement('button');
  b.className = 'mat';
  b.dataset.key = k;
  b.style.setProperty('--swatch', m.swatch);
  b.title = m.hint ? `${m.label} — ${m.hint}` : m.label;
  b.innerHTML = `<span>${m.label}</span>`;
  $('#materials').appendChild(b);
}

/* ------------------------------------------------------------------ */
/* resize + render loop                                                */
/* ------------------------------------------------------------------ */

function resize() {
  const w = viewport.clientWidth || 1;
  const h = viewport.clientHeight || 1;
  renderer.setSize(w, h, false);
  camera.aspect = w / h;
  camera.updateProjectionMatrix();
}
new ResizeObserver(resize).observe(viewport);
resize();

const clock = new THREE.Clock();
function animate() {
  requestAnimationFrame(animate);
  const dt = clock.getDelta();

  if (camTween) {
    const t = Math.min(1, (performance.now() - camTween.t0) / camTween.dur);
    const e = 1 - Math.pow(1 - t, 3);
    camera.position.lerpVectors(camTween.fromPos, camTween.toPos, e);
    controls.target.lerpVectors(camTween.fromTarget, camTween.toTarget, e);
    if (t >= 1) camTween = null;
  }

  controls.update(dt);
  gizmo.update(camera);
  renderer.render(scene, camera);
}
animate();

/* ------------------------------------------------------------------ */
/* boot                                                                */
/* ------------------------------------------------------------------ */

renderMemberList();
syncEditor();
setNavMode('rotate');
updateHint();
resetFraming();

setTimeout(() => {
  loadSample().then(() => {
    if (state.members.length) {
      const first = state.members[0];
      select(first.id, { frame: true });
      updateHint();
    }
  });
}, 120);
