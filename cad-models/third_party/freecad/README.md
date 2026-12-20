# FreeCAD（第三方依赖，不入库）

本工程所有几何由 **FreeCAD 26.3** 的 `freecadcmd`（无 GUI）生成。FreeCAD 解压后约 **1.79 GB / 28 399 个文件**，不适合放进 git，故仅在此固定版本信息，二进制请按下方方式自行获取。

## 版本信息

| 项 | 值 |
|---|---|
| 版本 | **26.3**（官方 GitHub Release tag `26.3`） |
| 实测 revision | `20261203 (Git shallow)`，`FreeCAD 26.3.0` |
| 平台 | Windows x86_64 |
| 发布页 | https://github.com/FreeCAD/FreeCAD/releases/tag/26.3 |
| 下载文件 | `FreeCAD_26.3-Windows-x86_64.7z` |
| 文件大小 | 361 281 290 B（≈ 344.6 MiB） |
| SHA256 | `097f7bb05e43770583599ed9f079ae3a70649be23a776fa7c426cb33c3413a5a` |
| 授权 | LGPL-2.1-or-later（随包 `LICENSE` / `doc/`） |
| 内置 Python | 3.13.18 |
| 本工程用到的模块 | `Part`（B-Rep 布尔 / 拉伸 / STEP 导出）、`Mesh` / `MeshPart`（STL）、`Import`（DXF 试验） |

## 获取与校验

```powershell
$url = 'https://github.com/FreeCAD/FreeCAD/releases/download/26.3/FreeCAD_26.3-Windows-x86_64.7z'
$out = 'F:\cad-plugin\FreeCAD_26.3-Windows-x86_64.7z'
Invoke-WebRequest -Uri $url -OutFile $out
(Get-FileHash $out -Algorithm SHA256).Hash
# 期望 097F7BB05E43770583599ED9F079AE3A70649BE23A776FA7C426CB33C3413A5A

# 解压（7-Zip 或 dsh 自带解压能力均可）
7z x $out -o'F:\cad-plugin'
& 'F:\cad-plugin\FreeCAD_26.3-Windows-x86_64\bin\freecadcmd.exe' --version
# FreeCAD 26.3.0 Revision: 20261203 (Git shallow)
```

## 本工程实际使用的可执行文件

| 路径 | 用途 |
|---|---|
| `bin\freecadcmd.exe` | **唯一入口**：无头跑 `build_*.py`、`make_preview` 之外的几何脚本、STEP/STL 导出 |
| `bin\freecad.exe` | 只在需要人工看模型时手动打开（脚本流程不启动 GUI） |

运行建模脚本的标准命令（PowerShell，日志重定向为 UTF-8 可读文件）：

```powershell
$dir = 'F:\cad-plugin\frame-step4-columns'
Start-Process -FilePath 'F:\cad-plugin\FreeCAD_26.3-Windows-x86_64\bin\freecadcmd.exe' `
  -ArgumentList @('build_columns.py') -WorkingDirectory $dir -Wait -PassThru `
  -RedirectStandardOutput "$dir\build_stdout.log" -RedirectStandardError "$dir\build_stderr.log" -WindowStyle Hidden
```

> 注意：`freecadcmd` 的 stdout 若不重定向/stdout 不 flush，脚本结束时会丢日志；本工程脚本已加 `sys.stdout.reconfigure(line_buffering=True)` 与 `flush=True`。另外脚本 print 的内容必须能 GBK 编码（控制台代码页原因），不要打印 `³`、`−` 等字符。

## 其它第三方组件（仅出现在生成物里，不单独入库）

- **FreeCAD 导出 STEP**：OCCT（Open CASCADE）AP214 `AUTOMOTIVE_DESIGN`，导出时可能打印 `Cannot find RI for TopoDS_TCompound` / `Cannot write color for Assembly` 颜色类警告，非致命。
- **预览图渲染**：numpy + Pillow（微软雅黑字体），纯软件光栅，不依赖 OpenGL。
- **AutoCAD 2025**：仅用于 `_.IMPORT` 导入 STEP 与三维复核截图，属商业软件，不在本仓库分发。
