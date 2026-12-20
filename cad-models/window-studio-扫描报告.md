# window-studio 仓库扫描报告

- 仓库：<https://github.com/zzzzfight/window-studio>（public，description: `for cad`）
- 扫描时间：2026-12-19（Asia/Shanghai）
- 扫描快照：`master` 最新提交 `53fcb350`（2026-12-14T17:55:18Z）
- 本地副本：`F:\cad-plugin\window-studio-master`（由 GitHub 的 master zip 解压，无 `.git` 历史）
- 扫描方式：下载源码后静态审阅 + 依赖审计 + 当前环境可运行的 Web 测试实测
- 未覆盖：git 提交历史密钥扫描；CAD 适配层编译；AutoCAD 真机验证；C# 测试套件（本机无 .NET SDK / VS / AutoCAD）

---

## 一句话结论

这是一个「Web 3D 型材预览/导出 + AutoCAD 插件」的双端原型：工程结构清晰、文档和离线测试投入不少，但仍是**个人开发快照**状态——CI 从未运行过、无许可证且含 GPL 依赖、版本口径多处不一致、干净克隆不能按 README 直接运行。建议先修下面的 P0 项，再谈对外发布或商用。

---

## 1. 仓库画像

| 项 | 值 |
| --- | --- |
| 默认分支 / 分支数 | `master` / 仅此一个 |
| 创建 / 最后推送 | 2026-12-13 / 2026-12-14 |
| 提交数 | 14（单一作者 `zhanghongfeng`） |
| Star / Fork / Releases / Tags | 0 / 0 / 0 / 0 |
| GitHub Actions 运行记录 | **0 次** |
| License | **无**（GitHub 返回 `license: null`） |
| 快照文件数 / 体积 | 129 个文件 / 约 1.9 MB（zip 790,879 B） |
| 主要语言 | C#（CAD 插件）+ JavaScript（Three.js Web 端） |

### 两个子产品

1. **Web 端「型材 3D 工坊」**：`src/*.js`（9 个文件，约 3,100 行）
   - 浏览器内读 DXF / DWG（LibreDWG WASM）→ 剖面拉伸成 3D 型材 → 多构件、材质、Gizmo 平移/绕端点旋转 → 导出 GLB / STL / JSON。
   - 依赖：three 0.187、dxf-parser、dxf-writer、@mlightcad/libredwg-web、@cadview/dwg、esbuild。
2. **AutoCAD 插件 WindowStudio**：`cad-plugin/`（61 个文件）
   - `src/Core/` 16 个纯 C# 文件（无 AutoCAD 引用，可离线编译测试）；`src/Cad/` 10 个适配层文件。
   - 命令共 **11 个**：`WS_EXTRUDE`、`WS_ASSET`、`WS_VOID`、`WS_SOLID`、`WS_LENGTH`、`WS_CUT`、`WS_INFO`、`WS_VIEW`、`WS_ROTATE`、`WS_VER`、`WS_COPY`。
   - 设计：块参照 XData 存「资产编号 + 料长 + 端部加工」，几何按参数重算；清单 `PackageContents.xml` 用 `ManifestCheck` 闸门校验命令是否注册。
3. 其他：`scripts/` 33 个测试/探针脚本；`samples/` 真实 DWG/DXF 与 `.wsasset.json`；`blender/` 是未接入链路的探针。

### 做得好的地方

- Core / Cad 分层明确，并有 `/langversion:7.3` 编译闸门与清单闸门。
- 文档量很大（README / STATUS / DEVELOPMENT / CONTRIBUTING / 功能清单 / 资产格式 / 试用说明），且如实写了已知限制和未验证项。
- 几何、构件、材质等拆成纯函数并有离线测试；Web 端 9 个测试脚本在工作目录补齐后可全过。
- 当前快照未发现硬编码的密钥/令牌；`pnpm audit` 对 37 个依赖报告 **0 个已知漏洞**；成员名称用 `textContent` 渲染，`innerHTML` 只用于静态材质文案，未发现明显 DOM XSS。

---

## 2. 发现的问题（按优先级）

### P0 — 对外发布/协作前应修

#### P0-1 CI 对默认分支根本不触发，实际运行记录为 0

- `.github/workflows/core-ci.yml:8-11` 只配了 `on.push.branches: [main]`，但仓库唯一分支是 `master`。
- GitHub API 查询 `actions/runs`：`total_count: 0`。
- `CONTRIBUTING.md` 里「`main` 受保护、CI 绿才能合」与现状不符。
- 影响：C# 内核的编译/测试闸门实际从未跑过。
- 修复：分支过滤改为 `master`（或把默认分支改名 `main`），并补一次手动 `workflow_dispatch` 验证。

#### P0-2 没有 LICENSE，且 Web 产物含 GPL-3.0 代码；真实图纸样例已公开

- GitHub 返回 `license: null`，仓库无 LICENSE 文件。
- 已安装依赖的许可证实测：
  - `@mlightcad/libredwg-web@0.9.10` → **GPL-3.0**（DWG 导入运行时动态 import，会打进 `web/bundle.js`）
  - `@cadview/dwg@0.2.0` → **GPL-3.0-only**（只被 `scripts/test-dwg-convert.mjs:17` 使用，产品链路未用）
  - 其余 dxf-parser / dxf-writer / three / esbuild 为 MIT。
- `README.md:153` 只提醒了 LibreDWG 的 GPL 风险；`@cadview/dwg` 同样是 GPL，且对产品并非必需。
- `samples/85门下槛.dwg`、`85门下槛.dxf` 等是疑似真实项目图纸；`STATUS.md:167` 自己也把「真实图纸、客户条款是否公开」列为待拍板。
- 建议：发布/商用前做许可证合规决定（开源整个仓库、或替换 GPL 依赖、或至少移除未使用的 `@cadview/dwg`）；确认样例图纸已获公开授权，否则从公开仓库移除并清理历史。

#### P0-3 版本号四处不一致

| 位置 | 值 |
| --- | --- |
| `package.json:4` | 0.1.0 |
| `cad-plugin/WindowStudio.bundle/PackageContents.xml:21-22,51` | **0.7.8**（清单/安装包口径） |
| `STATUS.md:11` | 0.11.0（文档口径） |
| `cad-plugin/README.md:30`、`cad-plugin/试用说明.md:17-18` | 0.12.0 |

- `STATUS.md` 已承认此问题，并指出 0.8.1–0.11.0 的功能从未进过安装包；最新提交还新增了 `WS_COPY`、`WS_VIEW` 立面档等。
- 建议：立即建立单一版本真源（如 `cad-plugin/version.txt` 或统一从 `PackageContents.xml` 读），让 `build.cmd` 自动写入清单，并同步文档；发版前实际在 AutoCAD 验证并出包。

#### P0-4 干净克隆的 Web 端按 README 一键启动打不开

- `.gitignore:6-10` 忽略了 `web/bundle.js`、`web/bundle.js.map`、`web/libredwg-web/`、`web/samples/`，仓库的 `web/` 里只有 `index.html` 和 `style.css`。
- `web/index.html:179` 依赖 `./bundle.js`；`start-windows.bat:4` / `start-wsl.sh` 只是静态服务器，不会构建。
- `README.md:67-69` 却写「不需要安装 Node、Python 或任何运行时——`web/` 里是构建好的静态文件」。
- 影响：新用户照 README 的「方式一/方式二」启动会得到缺 bundle 的坏页面；必须先 `pnpm install && 构建`。
- 修复：要么把可发布的构建产物随 release 提供（并在 README 写明先解压/先构建），要么修改启动脚本在缺失 `bundle.js` 时明确提示/自动构建。

### P1 — 应尽快修

#### P1-1 README 的 `pnpm install; node build.mjs` 在当前 Windows 环境实测失败

- 环境：Node v24.22.3 + pnpm 11.28.5（工作区副本内实测）。
- `build.mjs:12-19` 只查找 npm 扁平布局的 `node_modules/@esbuild/win32-x64/esbuild.exe`（以及 Linux/macOS 对应路径），找不到就 fallback 到 `'esbuild'`；`build.mjs:22` 用 `execFileSync('esbuild', …)`。
- pnpm 把二进制放在 `node_modules/.pnpm/@esbuild+win32-x64@0.28.2/node_modules/@esbuild/win32-x64/esbuild.exe`，根目录 `node_modules/@esbuild/` 不存在；fallback 的 `'esbuild'` 在 Windows 上也不是可直接 `execFileSync` 的 exe（`.bin/esbuild` 是 shell 脚本，只有 `.CMD` shim）。
- 实测 `node build.mjs` → `Error: spawnSync esbuild ENOENT`；直接把上面那个 `.pnpm` 里的 exe 按相同参数调用则成功，产出 `web/bundle.js` 2,061,379 B + map。
- 另外 pnpm 11 默认拦截了 esbuild 的 install 脚本（`ERR_PNPM_IGNORED_BUILDS`），需要 `pnpm approve-builds` 或 `pnpm rebuild esbuild`（本机实测 rebuild 后 exe 已在 `.pnpm` 内，但 `build.mjs` 仍找不到）。
- 修复：`build.mjs` 用 `import.meta.resolve('esbuild')` / `createRequire('esbuild')` 定位包，或搜索 `.pnpm` 下对应平台包；或通过 `pnpm exec esbuild` 调用；README 同步补 `pnpm approve-builds`。

#### P1-2 `pnpm test` 在干净克隆上 9 个脚本里有 2 个会失败（且 CI 完全不跑 Web 测试）

- `scripts/test-model.mjs:63` 写 `debug/mesh.json`，但 `debug/` 被 `.gitignore:16` 忽略、干净克隆不存在 → 所有断言跑完后 `ENOENT`，退出码 1。
- `scripts/test-platform.mjs:274-275` 默认写 `../platform3d/platform_boxes.json`（相对仓库根，落到仓库外的父目录），目录不存在 → 断言全部通过后 `ENOENT`，退出码 1。
- 实测干净副本：7/9 通过；执行 `mkdir debug` 后 `test-model` 通过；给 `test-platform` 传显式输出路径（或建目录）后通过，合计 **9/9 通过**。说明是测试脚本输出目录不自洽，不是几何断言失败。
- 修复：测试内 `fs.mkdirSync(dirname(out), {recursive:true})`；`test-platform` 默认输出改为仓库内（如 `debug/` 或 `tests/out/`）；CI 增加 `pnpm test` 的 Web 任务（目前 `core-ci.yml` 只有 C# 内核）。
- 补充：`pnpm test` 的 `node` 命令需要 PATH 中有 Node；本机测试是直接用绝对路径 Node 逐项跑的。

#### P1-3 `build.ps1` 与 `build.cmd` 已经分叉，`build.ps1` 静态看会编不过

- `build.cmd:51` 引用 4 个 AutoCAD DLL（含 `acdbmgdbrep.dll`）；`build.ps1:35-39,50-51` 只引用 3 个，缺 `acdbmgdbrep.dll`，而 `src/Cad/FacePainter.cs:26-29` 使用了 `Autodesk.AutoCAD.BoundaryRepresentation.Brep/Face/Edge/...`。在 AutoCAD 2020 上大概率 CS0246/CS0234 编译失败（本机无 AutoCAD，未实编）。
- `build.ps1` 也没有 `build.cmd` 里的 `ManifestCheck` 命令清单闸门。
- 部署策略不一致：`build.cmd:126-168` 部署到新的 `WindowStudio_<N>.bundle` 并禁用旧 bundle（规避 DLL 被 AutoCAD 锁住）；`build.ps1:62-73` 直接覆盖 `WindowStudio.bundle`，且不处理已加载锁文件/旧 bundle。
- 修复：保留一个入口；`build.ps1` 补 `acdbmgdbrep.dll`、清单闸门与同样的部署逻辑，或直接删除并在文档说明只用 `build.cmd`。

#### P1-4 本地静态服务器路径校验不严（本地工具，风险有限但建议修）

- `start-windows.ps1:19` 绑定 `127.0.0.1`（好），但 `start-windows.ps1:44-51` 把 URL 解码后直接 `Join-Path $root $relative`，没有做根目录包含校验，`..` 可逃出 `web/` 读取本机任意可读文件。仅本机回环可达，风险受限于本机/浏览器侧攻击面，但仍应修。
- `server.mjs:22-27` 用 `file.startsWith(root)` 判断，未带路径分隔符，理论上 `web-xxx` 这样的兄弟目录可绕过；`server.mjs:43` `listen(port)` 默认绑定所有网卡，`start-wsl.sh:6,13` 更是显式 `0.0.0.0`，同局域网可访问。
- `server.mjs:22` 的 `decodeURIComponent` 遇非法 `%` 会抛 `URIError`，请求处理函数内未捕获，可能让开发服务器进程退出。
- 修复：`path.resolve` + 校验 `file === root || file.startsWith(root + path.sep)`；`start-windows.ps1` 同样 `[IO.Path]::GetFullPath` 后做前缀校验；默认只绑定 `127.0.0.1`；解码放 try/catch。

### P2 — 文档/体验漂移

#### P2-1 文档与代码不一致的具体点

- `cad-plugin/README.md:26-35` 命令表只有 8 条，代码 `[CommandMethod]` 与清单实际 11 条，漏了 `WS_ROTATE`、`WS_VER`、`WS_COPY`；`STATUS.md:21` 还停留在「实际 10 条，漏 2 条」。
- 根 `README.md:125` 列的自检命令 `node debug/probe-two-tone.mjs` 在仓库中不存在（`debug/` 被忽略）。
- 根 `README.md:96` 目录树写 `web/libredwg.wasm`，`build.mjs:49-50` 实际产物是 `web/libredwg-web/libredwg-web.wasm`。
- `STATUS.md` 多处引用 `cad-plugin/deploy-0.7.8/` 和 `build/WindowStudio.dll` 的实际体积，但这些都被 `.gitignore` 排除、不在快照里，外部读者无法复核。
- 建议：合并前跑一次文档校对；把「已知限制/未验证」保持更新，但把过期数字和路径改成可复现的命令或当前值。

#### P2-2 C# 内核测试/AutoCAD 真机验证本次无法独立复核

- 项目自称 4 个套件 331 项全绿、真机运行未验证（`STATUS.md:45-46`）。
- 本机只有 .NET 8.0.0 runtime，`dotnet --list-sdks` 为空，无 VS2022/`csc.exe`，也无 AutoCAD；因此未运行 C# 测试、未编译 `src/Cad/`。
- `core-ci.yml` 只编内核并跑 4 个 C# 套件，不覆盖 `src/Cad/**`（注释里已说明），也不覆盖 Web；建议补 Web CI，并在有 AutoCAD 的机器上补冒烟验证记录。

---

## 3. 实测记录

| 项目 | 结果 |
| --- | --- |
| 下载/解压 master zip | 成功；`F:\cad-plugin\window-studio-master`，129 个文件 |
| `pnpm install --frozen-lockfile` | 依赖装好（12 个包），但 exit 1：`ERR_PNPM_IGNORED_BUILDS esbuild@0.28.2`（pnpm 11 策略） |
| `node build.mjs`（按 README） | **失败**：`spawnSync esbuild ENOENT`（见 P1-1） |
| 直接调用 `.pnpm` 内 esbuild exe | 成功：`web/bundle.js` 2,061,379 B、`web/bundle.js.map` 4.1 MB |
| `pnpm audit` | 37 个依赖，0 个已知漏洞 |
| 9 个 Web 测试脚本（直接 Node） | 干净目录 7/9；`test-model`、`test-platform` 因缺输出目录 ENOENT；补目录/传输出路径后 **9/9 通过** |
| C# 4 套件 | 未运行（无 SDK/VS/AutoCAD） |
| 密钥正则扫描（当前快照） | 未发现常见 API key / token / 私钥模式；**未扫 git 历史** |

---

## 4. 建议修复顺序

1. **修 CI 分支过滤**，让 `master` push 真跑起来；顺手加 Web 测试任务。
2. **定许可证与样例图纸授权**：处理 GPL 依赖（尤其未使用的 `@cadview/dwg`）；确认公开样例不侵权。
3. **统一版本真源**并重新打包/真机验证一次（当前源码领先安装包 0.7.8 很多）。
4. **修干净克隆的构建与启动**：`build.mjs` 适配 pnpm 布局；README 写明先构建或提供预构建 release。
5. **修两个测试的输出目录**，确保 `pnpm test` 干净可过。
6. **统一 build.ps1 / build.cmd**（补 `acdbmgdbrep.dll`、清单闸门、部署逻辑）。
7. **加固本地服务器**（路径包含校验、默认回环绑定、decode try/catch）。
8. 最后清理文档漂移（命令表、失效路径、版本号）。

---

*报告由自动扫描 + 人工审阅生成；C# 适配层与 AutoCAD 运行行为未在本机验证，相关结论为静态判断。*
