/**
 * dwg-model.js — turn a LibreDWG (libredwg-web) object model into DXF text.
 *
 * Why this exists: LibreDWG's own DXF exporter drops every entity (its output has an
 * empty ENTITIES section), so a DWG read through `dwg_read_data` -> `to_dxf` yields no
 * geometry at all. The object model itself is complete, so we serialise it ourselves and
 * hand the text to the existing, already-tested `extractProfile` in dxf.js.
 *
 * Block definitions are preserved, because the profile outlines in real drawings often
 * live inside blocks that are INSERTed into the model space.
 */

const R2D = 180 / Math.PI;

/** LibreDWG flags an LWPOLYLINE as closed with bit 9 (512); plain DXF uses bit 0 (1). */
const LWPLINE_FLAG_CLOSED = 1 << 9;

function n(v, fallback = 0) {
  const x = Number(v);
  if (!Number.isFinite(x)) return fallback;
  const s = String(x);
  return s.includes('e') || s.includes('E') ? x.toFixed(12).replace(/\.?0+$/, '') : s;
}

/** Collect DXF group code / value pairs into an array of lines. */
function makeOut() {
  const lines = [];
  const add = (code, value) => {
    lines.push(String(code));
    lines.push(String(value ?? ''));
  };
  add.raw = (text) => lines.push(text);
  add.text = () => lines.join('\n');
  return add;
}

function putPoint(add, x, y, z = 0) {
  add(10, n(x));
  add(20, n(y));
  add(30, n(z));
}

function putEntity(add, e) {
  const layer = e.layer && e.layer.length ? e.layer : '0';
  switch (e.type) {
    case 'LINE': {
      const a = e.startPoint || e.start, b = e.endPoint || e.end;
      if (!a || !b) return false;
      add(0, 'LINE');
      add(8, layer);
      putPoint(add, a.x, a.y, a.z);
      putPoint(add, b.x, b.y, b.z);
      return true;
    }
    case 'ARC': {
      const c = e.center;
      if (!c) return false;
      add(0, 'ARC');
      add(8, layer);
      putPoint(add, c.x, c.y, c.z);
      add(40, n(e.radius));
      add(50, n((e.startAngle ?? 0) * R2D));
      add(51, n((e.endAngle ?? 0) * R2D));
      return true;
    }
    case 'CIRCLE': {
      const c = e.center;
      if (!c) return false;
      add(0, 'CIRCLE');
      add(8, layer);
      putPoint(add, c.x, c.y, c.z);
      add(40, n(e.radius));
      return true;
    }
    case 'LWPOLYLINE':
    case 'POLYLINE': {
      const verts = e.vertices || [];
      if (verts.length < 2) return false;
      const closed = ((e.flag ?? e.flags ?? 0) & LWPLINE_FLAG_CLOSED) !== 0
        || ((e.flag ?? e.flags ?? 0) & 1) !== 0
        || e.closed === true;
      add(0, 'LWPOLYLINE');
      add(8, layer);
      add(90, verts.length);
      add(70, closed ? 1 : 0);
      for (const v of verts) {
        add(10, n(v.x));
        add(20, n(v.y));
        if (v.bulge) add(42, n(v.bulge));
      }
      return true;
    }
    case 'INSERT': {
      const name = e.name || e.blockName;
      if (!name) return false;
      const p = e.insertionPoint || e.position || { x: 0, y: 0, z: 0 };
      const sx = e.xScale ?? e.scaleX ?? 1;
      const sy = e.yScale ?? e.scaleY ?? 1;
      const sz = e.zScale ?? e.scaleZ ?? 1;
      const rot = e.rotation ?? 0;
      add(0, 'INSERT');
      add(8, layer);
      add(2, name);
      putPoint(add, p.x, p.y, p.z);
      if (sx !== 1) add(41, n(sx));
      if (sy !== 1) add(42, n(sy));
      if (sz !== 1) add(43, n(sz));
      if (rot) add(50, n(rot * R2D));
      return true;
    }
    default:
      return false;
  }
}

/** @returns {{ dxf: string, emitted: number, dropped: number, blocks: number }} */
export function dwgModelToDxf(db) {
  const records = db?.tables?.BLOCK_RECORD;
  const blockRecords = Array.isArray(records) ? records : (records?.entries || []);
  const out = makeOut();
  let emitted = 0, dropped = 0, blockCount = 0;

  const header = db?.header || {};
  out(0, 'SECTION');
  out(2, 'HEADER');
  out(9, '$ACADVER');
  out(1, 'AC1027');
  out(9, '$INSUNITS');
  out(70, header.INSUNITS ?? 4);
  out(0, 'ENDSEC');

  out(0, 'SECTION');
  out(2, 'BLOCKS');
  for (const rec of blockRecords) {
    const name = rec?.name;
    // Skip *Model_Space / *Paper_Space and anonymous dimension blocks (*D12...):
    // we emit model space into ENTITIES, and we do not emit DIMENSION entities,
    // so an anonymous block would only add stray arrow/extension geometry.
    if (!name || name.startsWith('*')) continue;
    const list = rec.entities || [];
    if (!list.length) continue;
    const base = rec.basePoint || rec.position || rec.base_point || { x: 0, y: 0, z: 0 };
    out(0, 'BLOCK');
    out(8, '0');
    out(2, name);
    out(70, 0);
    putPoint(out, base.x, base.y, base.z);
    out(3, name);
    out(1, '');
    blockCount++;
    for (const e of list) {
      if (putEntity(out, e)) emitted++; else dropped++;
    }
    out(0, 'ENDBLK');
  }
  out(0, 'ENDSEC');

  out(0, 'SECTION');
  out(2, 'ENTITIES');
  for (const e of (db?.entities || [])) {
    if (putEntity(out, e)) emitted++; else dropped++;
  }
  out(0, 'ENDSEC');
  out(0, 'EOF');

  return { dxf: out.text(), emitted, dropped, blocks: blockCount };
}
