// Structural sanity check for the compiled AutoCAD plugin DLL.
//
// This cannot prove the plugin RUNS (that needs AutoCAD, which the sandbox
// cannot launch). It only proves what was actually compiled: the file is
// current, the managed names are all present, and which assemblies it binds to.
//
//   node scripts/inspect-dll.mjs
import fs from 'node:fs';
import path from 'node:path';

const root = path.resolve(import.meta.dirname, '..');
const dll = path.join(root, 'cad-plugin', 'build', 'WindowStudio.dll');

if (!fs.existsSync(dll)) {
  console.error(`MISSING ${dll} — run the csc build first`);
  process.exit(1);
}

const st = fs.statSync(dll);
const bytes = fs.readFileSync(dll);
// Managed metadata stores names as UTF-8 in the #Strings heap; latin1 is a
// superset for the ASCII names we are looking for.
const hay = bytes.toString('latin1');
// Metadata stores assembly simple names from the referenced file itself, and the
// AutoCAD managed assemblies are shipped as lowercase files (acmgd.dll, ...),
// so their identities are lowercase too. Match case-insensitively and report
// what was actually found, otherwise this tool invents missing references.
const hayLower = hay.toLowerCase();

const report = (title, items) => {
  console.log(title);
  for (const name of items) {
    const found = hayLower.includes(name.toLowerCase());
    console.log(`  ${found ? 'YES' : 'no '}  ${name}`);
  }
};

console.log(`file      ${path.relative(root, dll)}`);
console.log(`size      ${st.size} bytes`);
console.log(`modified  ${st.mtime.toISOString()}`);

report('managed symbols:', [
  'WindowStudio',
  'Commands',
  'CommandMethod',
  'CreateExtrudedSolid',
  'Matrix3d',
]);

report('command names:', [
  'WS_EXTRUDE',
  'WS_MOVE_AXIS',
  'WS_ROTATE_END',
  'WS_LIST',
]);

report('assembly references:', [
  'AcMgd',
  'AcDbMgd',
  'AcCoreMgd',
  'mscorlib',
  'System.Runtime',
  'netstandard',
]);

const versions = Array.from(new Set((hay.match(/\d+\.\d+\.\d+\.\d+/g) ?? [])));
console.log(`version strings: ${versions.slice(0, 12).join('  ')}`);

console.log('bundle files:');
for (const rel of [
  'cad-plugin/WindowStudio.bundle/PackageContents.xml',
  'cad-plugin/WindowStudio.bundle/Contents/Windows/WindowStudio.dll',
  'cad-plugin/load-test.lsp',
]) {
  const abs = path.join(root, rel);
  const ok = fs.existsSync(abs);
  console.log(`  ${ok ? 'ok  ' : 'MISS'}  ${rel}${ok ? `  ${fs.statSync(abs).size}` : ''}`);
}
