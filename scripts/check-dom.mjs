/**
 * Static contract check: every id / selector main.js reaches for must exist in web/index.html.
 * Catches typos that would otherwise only show up as a runtime crash in the browser.
 */
import fs from 'node:fs';

const html = fs.readFileSync('web/index.html', 'utf8');
const js = fs.readFileSync('src/main.js', 'utf8');

const htmlIds = new Set([...html.matchAll(/\bid="([^"]+)"/g)].map((m) => m[1]));
const htmlClasses = new Set();
for (const m of html.matchAll(/\bclass="([^"]+)"/g)) {
  for (const c of m[1].split(/\s+/)) if (c) htmlClasses.add(c);
}
const htmlAttrs = new Set([...html.matchAll(/\b(data-[a-z-]+)=/g)].map((m) => m[1]));
const dynamicAttrs = new Set();

// classes the app creates at runtime are legitimately absent from the static HTML
const dynamicClasses = new Set();
for (const m of js.matchAll(/className\s*=\s*'([^']+)'/g)) {
  for (const c of m[1].split(/\s+/)) if (c) dynamicClasses.add(c);
}
for (const m of js.matchAll(/classList\.add\('([^']+)'/g)) dynamicClasses.add(m[1]);

// data attributes the app assigns at runtime are equally legitimate
for (const m of js.matchAll(/dataset\.([A-Za-z]+)\s*=[^=]/g)) {
  dynamicAttrs.add('data-' + m[1].replace(/[A-Z]/g, (c) => '-' + c.toLowerCase()));
}

const problems = [];

// $('#id')
for (const m of js.matchAll(/\$\('#([A-Za-z0-9_-]+)'\)/g)) {
  if (!htmlIds.has(m[1])) problems.push(`missing id: #${m[1]}`);
}

// querySelectorAll('.class ...')
for (const m of js.matchAll(/querySelectorAll\(\s*'([^']+)'/g)) {
  const sel = m[1];
  for (const idm of sel.matchAll(/#([A-Za-z0-9_-]+)/g)) {
    if (!htmlIds.has(idm[1])) problems.push(`missing id in querySelectorAll: #${idm[1]} (${sel})`);
  }
  for (const clm of sel.matchAll(/\.([A-Za-z0-9_-]+)/g)) {
    if (!htmlClasses.has(clm[1]) && !dynamicClasses.has(clm[1])) {
      problems.push(`missing class in querySelectorAll: .${clm[1]} (${sel})`);
    }
  }
}

// [data-x] selectors
for (const m of js.matchAll(/querySelectorAll\(\s*'\[(data-[a-z-]+)\]'/g)) {
  if (!htmlAttrs.has(m[1])) problems.push(`missing attribute in HTML: [${m[1]}]`);
}

// dataset reads only (writes like `el.dataset.foo = x` need no HTML attribute)
for (const m of js.matchAll(/dataset\.([A-Za-z]+)(\s*=[^=])?/g)) {
  if (m[2]) continue; // assignment
  const kebab = 'data-' + m[1].replace(/[A-Z]/g, (c) => '-' + c.toLowerCase());
  if (!htmlAttrs.has(kebab) && !dynamicAttrs.has(kebab)) {
    problems.push(`dataset.${m[1]} read -> no [${kebab}] in HTML`);
  }
}

// ids referenced in HTML but never used (informational only)
const usedIds = new Set([...js.matchAll(/#([A-Za-z0-9_-]+)/g)].map((m) => m[1]));

const unique = [...new Set(problems)];
if (unique.length) {
  console.log('DOM CONTRACT PROBLEMS:');
  for (const p of unique) console.log('  -', p);
  process.exit(1);
}
console.log(`DOM contract OK (${htmlIds.size} ids, ${htmlAttrs.size} data attrs, ${usedIds.size} referenced)`);
