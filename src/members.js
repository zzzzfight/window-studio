/**
 * Pure member-model helpers: no DOM, no three.js.
 * Keeping this separate makes the multi-piece logic unit-testable and reusable
 * for the parametric window assembly that comes next.
 */

export const DEFAULT_LENGTH = 1500;
export const MIN_LENGTH = 10;
export const MAX_LENGTH = 60000;
/** Default finish for a freshly imported profile (a key of MATERIALS). */
export const DEFAULT_MATERIAL = 'aluminumStd';
/** Vertical gap (mm) inserted between auto-stacked members. */
export const STACK_GAP = 120;

export function clampLength(value) {
  // Number(null) and Number('') are 0, which would silently mean "10 mm".
  if (value === null || value === undefined || value === '') return DEFAULT_LENGTH;
  const n = Number(value);
  if (!Number.isFinite(n)) return DEFAULT_LENGTH;
  return Math.min(MAX_LENGTH, Math.max(MIN_LENGTH, Math.round(n)));
}

/** Section width/height in mm. */
export function sectionSize(profile) {
  const [minX, minY, maxX, maxY] = profile.bbox;
  return { w: maxX - minX, h: maxY - minY };
}

/** "框料" -> "框料", "框料" -> "框料 #2" when taken. */
export function uniqueName(members, base) {
  const used = new Set(members.map((m) => m.name));
  if (!used.has(base)) return base;
  let i = 2;
  while (used.has(`${base} #${i}`)) i++;
  return `${base} #${i}`;
}

/**
 * Build a member object. `offsetIndex > 0` stacks it above the existing ones so
 * freshly imported pieces never sit inside each other.
 */
export function makeMember({ id, name, profile, length = DEFAULT_LENGTH, material = DEFAULT_MATERIAL, offsetIndex = 0 }) {
  const { h } = sectionSize(profile);
  return {
    id,
    name,
    profile,
    length: clampLength(length),
    material,
    px: 0,
    py: offsetIndex > 0 ? offsetIndex * (h + STACK_GAP) : 0,
    pz: 0,
    rx: 0,
    ry: 0,
    rz: 0,
    visible: true,
  };
}

/** Copy a member (same section / length / material), stacked one row above it. */
export function duplicateMember(source, { id, name, members }) {
  const { h } = sectionSize(source.profile);
  return {
    ...source,
    id,
    name,
    py: source.py + h + STACK_GAP,
    profile: source.profile,
  };
}

/**
 * Remove a member and decide what stays selected.
 * Returns the new array plus the id that should be selected afterwards.
 */
export function removeMemberById(members, id) {
  const idx = members.findIndex((m) => m.id === id);
  if (idx < 0) return { members, selectedId: null, removed: null };
  const removed = members[idx];
  const next = members.filter((m) => m.id !== id);
  const selectedId = next.length ? next[Math.min(idx, next.length - 1)].id : null;
  return { members: next, selectedId, removed };
}

/**
 * Apply the same material to every member; returns how many actually changed.
 */
export function applyMaterialToAll(members, material) {
  let changed = 0;
  for (const m of members) {
    if (m.material !== material) {
      m.material = material;
      changed++;
    }
  }
  return changed;
}
