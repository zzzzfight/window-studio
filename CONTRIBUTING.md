# 参与开发

这个仓库是「型材 3D 工坊」的整体工程：Web 端（Three.js 预览/导出）+ AutoCAD 插件（C#）。
`blender/` 里是 2026-12-12 的一次可行性探针（只验证了「Blender 能读 DXF、能出 GLB」），
**没有接入产品链路**，不要把它当组成部分。
改代码之前先读这一页，尤其是**铁律**那一节。

- 装环境、构建、跑测试：见 [DEVELOPMENT.md](DEVELOPMENT.md)
- 当前版本、做到哪一步、下一步：见 [STATUS.md](STATUS.md)

## 目录

```
src/                  Web 前端源码（原生 ESM，esbuild 打包）
web/                  前端静态壳 + 构建产物（bundle.js、wasm 都是生成的，不提交）
cad-plugin/           AutoCAD 插件
  src/Core/           内核层：纯 C#，**不允许引用任何 AutoCAD 程序集**
  src/Cad/            适配层：只有这里能 using Autodesk.*
  tests/              离线测试（/target:exe，自己打印 PASS/FAIL）
  build.cmd           一键编译插件（需要本机装 AutoCAD）
  deploy-*/           历史发布包（不提交，改走 GitHub Releases）
scripts/              Web 端的自测脚本（node scripts/test-*.mjs）
blender/              已归档的 Blender 探针（2026-12-12，未接入产品）
samples/              示例图纸与示例资产
```

## 环境

| 用途 | 需要 |
| --- | --- |
| 内核层 / 测试 | VS2022（或 Build Tools）自带的 Roslyn `csc.exe`；Windows 上无需 AutoCAD |
| CAD 适配层 / `build.cmd` | AutoCAD（`acmgd.dll`、`acdbmgd.dll`、`accoremgd.dll` 在本机安装目录里，**不随仓库分发**） |
| Web 端 | Node ≥ 20 + pnpm |

`build.cmd` 里的 `%ACAD%` 指向本机 AutoCAD 目录，每人机器不同，不要提交你本地的改动。

## 铁律

1. **`src/Core/` 不许引用 AutoCAD**。整个内核层必须能只用 `src/Core/*.cs` 编成 dll：

   ```bat
   csc /nologo /target:library /langversion:7.3 /codepage:65001 /out:build\_corecheck.dll src\Core\*.cs
   ```

   这条也是 CI 的第一道闸门。想在内核里用 `Autodesk.*` 的东西，说明它该放到 `src/Cad/`。

2. **C# 7.3**。不能用 `record`、可空引用类型、switch 表达式、`init`、文件范围的 namespace 等。
   内核要同时兼容 .NET Framework 4.8（AutoCAD 宿主）和以后的 .NET 8 工具链。
   用 `/langversion:7.3` 编译能提前拦住这类问题。

3. **源码是 UTF-8 带 BOM、LF 行尾、中文注释**。`.editorconfig` 已经配好，别让编辑器把它改成 CRLF 或去掉 BOM。
   新文件请照抄现有文件的风格：每个"为什么这么写"讲清楚，尤其是兜底分支为什么必须有。

4. **不改历史、不动别人的文件**。新增能力优先"加新文件 + 在调用点接线"，不要顺手重排格式、重命名，
   否则 PR 全是噪音，评审没法看。

5. **不提交生成物和本地环境**：`node_modules/`、`web/bundle.js*`、`web/libredwg-web/`、`*.exe`、`*.dll`、
   `cad-plugin/build/`、`cad-plugin/deploy-*/`、`debug/`。
   其中 `debug/` 是浏览器的真实用户配置目录（含 Cookies / Login Data / History），提交它等于泄露凭据。

## 编译与测试（内核层）

在 `cad-plugin/` 下执行。测试程序把报告写到**当前目录**，所以建议先切到一个临时目录再跑，
免得仓库里堆一堆 `*-report.txt`。

```bat
set CSC="C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe"
mkdir tests\out 2>nul

%CSC% /nologo /target:exe /langversion:7.3 /codepage:65001 /preferreduilang:en-US ^
  /out:tests\out\ProfileSimplifyTests.exe tests\ProfileSimplifyTests.cs src\Core\*.cs
tests\out\ProfileSimplifyTests.exe
```

四个套件分别是 `CoreTests`、`ContourTests`、`MemberTests`、`ProfileSimplifyTests`，
都自带中文断言输出，退出码 0 表示全过。**四个都要绿**才算改完。

已知坑：

- 测试源码依赖整个 `src/Core/*.cs`（例如 `Contour.cs` 用 `Report.Fmt`），只编单个文件会报 `CS0103`。
- `tests/_support/*.cs` 这个目录历史上不存在，别照抄旧命令里的通配符。
- 内核里的 `double.ToString("R")` 在 .NET Framework 和 .NET Core 3.0+ 上输出不同（最短往返 vs 17 位），
  **不要拿 WSL/Linux 上生成的文件当 Windows 侧的 golden**。

## 在 Linux / macOS 上开发

**内核层可以，CAD 适配层不行。** 原因是硬约束，不是没适配：

| 部分 | Linux | 说明 |
| --- | --- | --- |
| `src/Core/**`（算法、几何、JSON、分类） | ✅ | 纯 BCL，零 Windows 依赖；用 .NET 8 SDK 就能编能测 |
| `src/Cad/**`（AutoCAD 适配） | ❌ | `acmgd.dll` / `acdbmgd.dll` / `accoremgd.dll` 在 AutoCAD 安装目录里，Windows x64，不能分发 |
| `build.cmd` / 打包 / `NETLOAD` 冒烟 | ❌ | 同上，只能在装了 AutoCAD 的 Windows 上做 |
| Web 端 | ✅ | Node ≥ 20 + pnpm，`build.mjs` 里已经带了 `@esbuild/linux-x64` 的分支 |

内核层在 Linux 上跑测试（等价于 Windows 那条 `csc` 命令）：

```bash
dotnet --version                 # 需要 .NET 8 SDK
cd cad-plugin/tests/_dev
./run-all.sh                     # 四个套件全跑，退出码 0 = 全过
```

细节和两个跨平台差异（`double.ToString("R")` 的输出、报告文件换行）见
`cad-plugin/tests/_dev/README.md`。一句话：**Linux 上生成的 `.wsasset.json` / `.member.json`
不要当 Windows 侧的 golden 文件**。

所以推荐分工：Linux 上写算法、跑测试、审 PR；Windows 上打包、在 AutoCAD 里点一遍。
CI 目前只在 `windows-latest` 上跑，因为 `csc` 那条路径和 AutoCAD 宿主最接近；
Linux 的 dotnet 任务等有人实际跑绿了再加。

## Web 端

```bash
pnpm install
pnpm build     # 产出 web/bundle.js 与 web/libredwg-web/
pnpm test      # scripts/test-*.mjs 一串自测
pnpm dev       # 本地起静态服务
```

## 提交与 PR

- 分支：`main` 受保护，改动走 `feat/xxx`、`fix/xxx`、`docs/xxx`。
- 提交信息用 Conventional Commits：`fix(core): 碎边合并保留起点，避免角点漂移`，
  中文正文没问题，一行标题说清"改了什么 + 为什么"。
- 一个 PR 只做一件事；带行为变化要附测试（内核层加进对应 `*Tests.cs`，Web 端加进 `scripts/test-*.mjs`）。
- PR 描述里写清：动机、影响面（Core / Cad / Web / 资产格式）、怎么验证的、截图（涉及 UI 或几何必须给）。
- CI 绿 + 至少一位 reviewer 通过才能合。

## 发布

版本号以 [STATUS.md](STATUS.md) §1 的「版本口径」表为准。目前文档口径是 `0.11.0`、最后一次安装包是 `0.7.8`
（`deploy-0.7.8/PackageContents.xml` 的 `AppVersion`），**下次发布前先把这两个数字对齐再打包**。

1. 在 `main` 上打 tag（`git tag v0.7.9 && git push --tags`）；
2. 本地 `build.cmd` 出插件包，压成 zip；
3. GitHub Releases 里挂 zip，写清对应 AutoCAD 版本和变更点。

**不要再提交 `deploy-x.y.z/` 目录**——二进制进 git 只会让仓库越来越重。
