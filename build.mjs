import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
process.chdir(here);

fs.mkdirSync('web/samples', { recursive: true });

/** esbuild's JS API needs to spawn its binary, which the DSH sandbox blocks; use the CLI. */
function esbuildBin() {
  const candidates = [
    'node_modules/@esbuild/win32-x64/esbuild.exe',
    'node_modules/@esbuild/linux-x64/bin/esbuild',
    'node_modules/@esbuild/darwin-arm64/bin/esbuild',
  ];
  for (const c of candidates) if (fs.existsSync(c)) return c;
  return 'esbuild';
}

execFileSync(
  esbuildBin(),
  [
    'src/main.js',
    '--bundle',
    '--format=esm',
    '--target=es2020',
    '--outfile=web/bundle.js',
    '--sourcemap',
    '--external:module',
    '--external:fs',
    '--external:path',
    '--external:url',
    // Emscripten's glue (libredwg-web.wasm's companion .js) does `await import("node:module")`
    // inside an `ENVIRONMENT_IS_NODE` guard. It never runs in a browser, but esbuild still
    // has to be told not to resolve it.
    '--external:node:module',
    '--external:node:fs',
    '--external:node:path',
    '--external:node:url',
  ],
  { stdio: 'inherit' }
);

// DWG import runs on @mlightcad/libredwg-web: it exposes the full object model
// (entities, named blocks, Region sabBytes), while @cadview/dwg's DXF export silently
// dropped every entity. LibreDwg.create(dir) resolves the wasm as `<dir>/libredwg-web.wasm`.
fs.mkdirSync('web/libredwg-web', { recursive: true });
fs.copyFileSync('node_modules/@mlightcad/libredwg-web/wasm/libredwg-web.wasm', 'web/libredwg-web/libredwg-web.wasm');
fs.copyFileSync('samples/demo-85.dxf', 'web/samples/demo-85.dxf');
// Every digital asset the CAD plugin has produced so far, so the page's sample buttons
// keep working without a second place to update when a new WS_ASSET run lands.
const assets = fs.readdirSync('samples').filter((f) => f.endsWith('.wsasset.json'));
for (const f of assets) fs.copyFileSync(`samples/${f}`, `web/samples/${f}`);
console.log(`assets copied: libredwg-web/libredwg-web.wasm, samples/demo-85.dxf, ${assets.length} .wsasset.json (${assets.join(', ')})`);
