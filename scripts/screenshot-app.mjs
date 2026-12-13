#!/usr/bin/env node
/**
 * 真·浏览器验证：连无头 Edge/Chrome 的 CDP，点一下「生成两层平台」，截整个前端的图。
 * 截图里能同时看到左侧面板的按钮、构件数和 three.js 画面，所以它证明的是 app 真的渲染出来了。
 *
 * 用法： node scripts/screenshot-app.mjs [输出png] [调试端口]
 *   前置： 先起 server.mjs（8765），再起 msedge --headless=new --remote-debugging-port=9223 ...
 */
import fs from 'node:fs';
import path from 'node:path';

const out = process.argv[2] ?? path.join('..', 'platform3d', 'app_platform.png');
const port = Number(process.argv[3] ?? 9223);
const base = `http://127.0.0.1:${port}`;
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function pageTarget() {
  for (let i = 0; i < 60; i++) {
    try {
      const list = await (await fetch(`${base}/json`)).json();
      const p = list.find((t) => t.type === 'page' && t.url.includes('8765'));
      if (p?.webSocketDebuggerUrl) return p;
    } catch { /* 还没起来 */ }
    await sleep(500);
  }
  throw new Error('CDP 页面目标没出现（Edge 起来了吗？端口对吗？）');
}

const page = await pageTarget();
const ws = new WebSocket(page.webSocketDebuggerUrl);
const pending = new Map();
let id = 0;
ws.addEventListener('message', (ev) => {
  const msg = JSON.parse(ev.data);
  if (msg.id && pending.has(msg.id)) { pending.get(msg.id)(msg); pending.delete(msg.id); }
});
await new Promise((res, rej) => {
  ws.addEventListener('open', res);
  ws.addEventListener('error', rej);
});
const send = (method, params = {}) => new Promise((res) => {
  const i = ++id; pending.set(i, res);
  ws.send(JSON.stringify({ id: i, method, params }));
});
const evalJs = async (expression) => {
  const r = await send('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: false });
  if (r.result?.exceptionDetails) return `异常: ${r.result.exceptionDetails.text}`;
  return r.result?.result?.value;
};

console.log('已连上:', (await evalJs('document.title')) , '|', await evalJs('location.href'));
await sleep(3500);                                   // 等 app boot（120ms 后 loadSample）
console.log('点击前 构件数 =', await evalJs(`document.querySelector('#hudCount')?.textContent`));
console.log('点击 #platform =', await evalJs(`(() => { const b = document.querySelector('#platform'); if (!b) return '找不到按钮'; b.click(); return 'ok'; })()`));
await sleep(2500);                                   // 等 42 根建完 + 相机归位
console.log('点击后 构件数 =', await evalJs(`document.querySelector('#hudCount')?.textContent`));
console.log('canvas  =', await evalJs(`(() => { const c = document.querySelector('canvas'); return c ? c.width + 'x' + c.height : '没有 canvas'; })()`));
console.log('面板提示 =', await evalJs(`document.querySelector('.toast')?.textContent ?? document.body.innerText.split('\\n').slice(0,3).join(' / ')`));

const shot = await send('Page.captureScreenshot', { format: 'png' });
const b64 = shot.result?.data;
if (!b64) throw new Error('截图失败：' + JSON.stringify(shot).slice(0, 400));
fs.writeFileSync(out, Buffer.from(b64, 'base64'));
console.log('截图 →', path.resolve(out), fs.statSync(out).size, 'bytes');
ws.close();
