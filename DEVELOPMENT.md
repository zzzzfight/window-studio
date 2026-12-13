# 开发环境

> 本文只讲「从一台空机器把仓库跑起来」。**版本现状、功能进度、下一步**见 [STATUS.md](STATUS.md)；
> 协作规矩见 [CONTRIBUTING.md](CONTRIBUTING.md)。

## 1. 本机实测基线（2026-12-13 实测）

| 组件 | 实测值 | 说明 |
| --- | --- | --- |
| 操作系统 | Windows 11（`NT 10.0.26300`） | Win10 也行，只是没实测 |
| C# 编译器 | Roslyn `4.14.0-3.25359.3`（文件版 `4.1400.25.35903`） | VS 2022 Community 自带 |
| `csc.exe` 路径 | `C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe` | 换 VS 版本/盘符要同步改下文命令 |
| .NET Framework | 4.8.1（`Release = 534296`） | 插件目标运行时 |
| git | `2.49.0.windows.1` | |
| Node / pnpm / npm | **未安装** | 只影响「重建 web/bundle.js」，不影响 CAD 插件 |
| AutoCAD | **未安装**（`C:\Program Files\Autodesk` 下只有 `ApplicationPlugins`、`Autodesk AdSSO`） | 所以本机无法真机冒烟 |
| Python | 已装（版本未核实） | 只给 `scripts/render-mesh.py` 离线渲染用 |

**结论**：这台机器能编插件、能跑全部离线测试，**不能**在 AutoCAD 里点一遍（见 §7）。

## 2. 需要装什么

| 用途 | 组件 | 最低版本 | 备注 |
| --- | --- | --- | --- |
| 编 CAD 插件 / 跑测试 | **Visual Studio 2022**（C# 桌面开发工作负载） | 17.x | 只用它的 `csc.exe`，不依赖 MSBuild/msbuild 项目文件 |
| 同上 | **.NET Framework 4.8.1 Developer Pack** | 4.8 起 | 提供 `System.Drawing` 等引用程序集 |
| 真机运行插件 | **AutoCAD 2020–2024** | `SeriesMin="R23.1"` / `SeriesMax="R24.3"`（`PackageContents.xml`） | 2025+ 走 .NET 8，需要另一套构建，当前不支持 |
| 改 Web 端并重新打包 | **Node ≥ 20** + **pnpm** | — | 只改 `web/` 里已构建好的静态文件则不需要 |
| Blender（可选） | Blender 4.x | 4.0 | **只有**跑 `blender/probe.py`、`demo_pipeline.py` 这两个已归档的探针脚本时才需要；产品链路不用它 |

不需要：CMake、Python 虚拟环境、AutoCAD SDK NuGet 包（AF 的引用直接指向 AutoCAD 安装目录里的 dll）。

## 3. 环境自检（三条命令，贴进 PowerShell 直接跑）

```powershell
# ① 编译器在不在（换 VS 版本时先跑这条）
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe" /version
# 期望：4.14.0-3.25359.3 (6dbcfd2f)

# ② .NET Framework 4.8.1 在不在
(Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full").Release
# 期望：>= 533320（4.8.1）；528040 是 4.8

# ③ AutoCAD 引用程序集在不在（真机/CI 才需要）
Get-ChildItem "C:\Program Files\Autodesk" -Directory | Select-Object -ExpandProperty Name
# 期望：看到 AutoCAD 20xx
```

## 4. 构建

工作目录一律是 `window-studio\cad-plugin`。

```bat
build.cmd            :: → build\WindowStudio.dll（含「清单闸门」）
build.cmd deploy     :: 再装进 %APPDATA%\Autodesk\ApplicationPlugins\WindowStudio_<N>.bundle
```

产物：

| 文件 | 大小（当前） | 说明 |
| --- | --- | --- |
| `build\WindowStudio.dll` | 189,440 B | 插件本体，`WS_*` 命令都在这里 |
| `PackageContents.xml` | — | **每加一个 `[CommandMethod]` 必须同步改**，否则 Autoloader 不加载 |
| `build\*Tests.exe` | 96–123 KB | 四个离线测试套件 |

`build.cmd` 故意只用 ASCII：cmd.exe 按 OEM 代码页（GBK）读批处理，UTF-8 中文会把脚本读坏。中文文档都在 markdown 里。

### 4.1 仓库放 WSL、编译留在 Windows（可选）

代码主库可以放在 WSL 里（编辑和 `git` 都在 Linux 侧，快、权限正常），编译仍回 Windows 跑——
`csc.exe` 和插件硬依赖的 4 个 AutoCAD DLL（`acmgd` / `acdbmgd` / `accoremgd` / `acdbmgdbrep`）只在
Windows 上有。Windows 能直接读写 WSL 的文件系统，所以中间不需要 rsync，更不用双份仓库。

**一次性**（Windows 侧；发行版名以 `wsl -l -v` 为准，如 `Ubuntu-22.04`）：

```bat
net use W: \\wsl.localhost\Ubuntu-22.04\home\ubuntu2204 /persistent:yes
```

之后就在网络盘上编：

```bat
cd /d W:\myworkspace\window-studio\cad-plugin
build.cmd deploy
```

注意三点：

- **只在一侧 `git`**（推荐 WSL 侧）。两边同时 commit / 切分支，9p 的文件锁和索引缓存会打架。
- 先在 WSL 里 `git config core.filemode false`。drvfs 上所有文件都像 777，不关掉这一项 git 会把整棵树误报成改动。
- 网络盘上 `csc` 比本地慢不少；嫌慢就换回「仓库放 NTFS，WSL 用 `/mnt/c/...` 访问」——编译最快，代价是 `/mnt/c` 上的 `git` 慢且要一直关着 `core.filemode`。
- WSL 里 `git push` 需要 SSH key：`cp -r /mnt/c/Users/<你>/.ssh ~/.ssh && chmod 600 ~/.ssh/id_*`。

## 5. 测试（离线，不需要 AutoCAD）

每个套件都是 `/target:exe` 的独立程序，退出码 0 = 全过。以 `CoreTests` 为例：

```powershell
cd window-studio\cad-plugin
$csc = "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe"
& $csc /nologo /target:exe /langversion:latest /codepage:65001 /preferreduilang:en-US `
  /out:"tests\CoreTests.exe" "tests\CoreTests.cs" "src\Core\*.cs"
.\tests\CoreTests.exe
```

四个套件的源文件与覆盖范围：

| 套件 | 源文件 | 检查项 | 覆盖 |
| --- | --- | --- | --- |
| `CoreTests` | `tests\CoreTests.cs` | 142 | JSON、资产模型、分类、颜色、构件模型与切角内核 |
| `ContourTests` | `tests\ContourTests.cs` | 76 | 轮廓环、嵌套、面积、剖切数学 |
| `ProfileSimplifyTests` | `tests\ProfileSimplifyTests.cs` | 54 | 剖面简化（LOD）与环守恒 |
| `MemberTests` | `tests\MemberTests.cs` | 59 | 构件重算、切刀自检、块定义复用 |

只编内核（不含 AutoCAD 引用）的编译闸门：

```powershell
& $csc /nologo /target:library /langversion:7.3 /codepage:65001 /out:"build\_corecheck.dll" src\Core\*.cs
# 期望 exit 0。这条同时被 .github\workflows\core-ci.yml 当 CI 闸门跑
```

**注意**：`/langversion:latest` 让本地更宽松，CI 用 `7.3` 兜底 —— 两处都能过才算真的没用到新语法。

## 6. 写代码的约定

| 约定 | 原因 |
| --- | --- |
| `src\Core\**` **绝对不许** `using Autodesk.*` | 内核要能在无 AutoCAD 的机器上编译+测试；这是唯一能离线验证的部分 |
| AutoCAD 专有类型只能出现在 `src\Cad\**` | 同上 |
| C# **7.3**（不用 record / 可空引用 / switch 表达式） | 目标运行时是 .NET Framework 4.8.1 + 老 Roslyn 兼容 |
| `.cs` 文件 **UTF-8 with BOM**，行尾 LF | 源码里有中文字面量；`/codepage:65001` 是兜底，不是借口 |
| `*.cmd` / `*.bat` / `*.ps1` **CRLF 且 ASCII** | cmd.exe 的 OEM 代码页问题 |
| 注释写「为什么」，中文 | 兜底检查、坐标系约定这类如果只写「做了什么」，下一个人会顺手删掉 |

## 7. 常见坑（都是真机踩出来的）

1. **`NETLOAD` 工作区里的 DLL 会失败**：.NET Framework 把 `Documents` 当网络位置，`loadFromRemoteSources` 直接拒绝。要么把 dll 拷到 `%APPDATA%` 的 bundle 目录，要么在 `app.config` 里放开。
2. **DLL 被 AutoCAD 载入后锁死**：覆盖报「正被另一个进程使用」。所以 deploy 每次进**新编号**的 bundle 目录，旧的口令改名停用。
3. **每加一个命令必须同步 `PackageContents.xml`**：否则敲下去只有「未知命令」，`build.cmd` 的闸门就是挡这个。
4. **`Brep` 不在 `acdbmgd.dll`**：在 `acdbmgdbrep.dll`（`Autodesk.AutoCAD.BoundaryRepresentation`），编译要额外引用。
5. **`Editor` / `Prompt*Options` / `SelectionFilter` 在 `accoremgd.dll`**，不在 acmgd。
6. **`Colors.Color.FromColorIndex()` 在宿主外抛 `eInvalidInput`**：索引色→RGB 只能运行时做，且要 try/catch 退回资产色。
7. **`Solid3d.CreateExtrudedSolid` 没有 `(Region, height, taper)` 重载**；`Vector3d.Zero` 也不存在。
8. **测试编译通不过时先看是不是 `tests\_support\*.cs` 不存在**：按通配符写会报「没有与指定文件匹配的源文件」；改成显式列文件。
9. **`"R"` 格式跨 .NET 运行时可能不同**（.NET Framework vs .NET Core 3.0+ 的最短往返表示）：本地通过、CI 失败时先怀疑它。
10. **不要把 `WS_*` 命令的交互逻辑塞进 `src\Core`**：内核函数不许碰 `Editor`、不许进命令行提示、必须同步返回结果结构体，否则就没法离线测。

## 8. 版本号与发布

见 [STATUS.md](STATUS.md) §1 的「版本口径」表 —— 当前仓库里**没有单一版本真源**，
`package.json`（Web）与 `PackageContents.xml` 的 `AppVersion`（插件安装包）各说各话。
发布流程：`build.cmd deploy` → 用 `deploy-<版本>` 目录打 GitHub Release，**不要把 `deploy-*` 提交进仓库**
（已在 `.gitignore`）。
