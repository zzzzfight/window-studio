# 钢框架参数化建模工程（FreeCAD 无头流水线）

用 **FreeCAD 26.3 + freecadcmd（无 GUI）** 逐版建立的方管框架 / 斜撑 / 立柱模型，每一步都带参数文件、建模脚本、校验、下料清单、预览图与中文报告；再用 AutoCAD 2025 导入 STEP 做三维复核并保存 DWG。

> 所有几何都由脚本从 `params.json` 生成，`FCStd / STEP / STL / CSV / validation.json / 预览图` 都是可复现产物。

## 1. 演进路线（每个目录 = 一版可独立复现的交付）

| # | 目录 | 内容 | 校验 |
|---|---|---|---|
| 1 | [`frame-6800x8000/`](frame-6800x8000) | 框架1：外包 6800×8000，RHS 50×150×2，四角 45° 整面斜拼 | 37/37 |
| 2 | [`frame-combined-6800x8000-2400x1200/`](frame-combined-6800x8000-2400x1200) | 框架1 + 居中内框 2400×1200（RHS 100×150×2，抬高 600） | 99/99 |
| 3 | [`frame-step3-main-braces/`](frame-step3-main-braces) | 第三步布局重排（F1 8000×6800、F2 2400×1200 同心）+ 4 根主斜撑 RHS 100×150×2 | 65/65 |
| 4 | [`frame-step3-main-braces-v2/`](frame-step3-main-braces-v2) | 主斜撑节点改进：F2 端由外凸尖 → **内凹 V 口**，贴合框架2 外角两面焊接 | 97/97 |
| 5 | [`frame-step3-main-braces-v3/`](frame-step3-main-braces-v3) | 再改进：V 口**贯穿上表面**（当前采用） | 121/121 |
| 6 | [`frame-step3-secondary/`](frame-step3-secondary) | 次斜撑 16(A) + 10(B) 根 RHS 100×150×2 | 196/196 |
| 7 | [`frame-step3-complete-assembly/`](frame-step3-complete-assembly) | 12 件总装（框架1 + 框架2 + 4 主斜撑 v1） | 8/8 |
| 8 | [`frame-step3-complete-assembly-v2/`](frame-step3-complete-assembly-v2) | 12 件总装（内三角焊接节点版） | 10/10 |
| 9 | [`frame-step3-complete-assembly-v3/`](frame-step3-complete-assembly-v3) | 12 件总装（V 口贯穿版） | 99 + 11 |
| 10 | [`frame-step3-complete-assembly-38/`](frame-step3-complete-assembly-38) | **38 件完整总装** + 逐根设计参数表（CSV/XLSX/三页图/PDF） | 50/50 |
| 11 | [`frame-step4-columns/`](frame-step4-columns) | 第四步：4 根 **200×200 实心立柱**，柱顶 Z=0 与框架1 底边同面，向下延伸 | 43/43 |

原始输入素材：[`50x150x2方管/`](50x150x2方管)、[`100x150x2方管/`](100x150x2方管)（用户 DWG 与早期预览）；上游仓库扫描报告：[`window-studio-扫描报告.md`](window-studio-扫描报告.md)。

**接手本工程请先看 [`docs/接手清单.md`](docs/接手清单.md)** —— 里面有环境安装、一键复现命令、14 个建模步骤的依赖顺序与期望校验数、坐标约定、已知坑、未决问题。

## 2. 环境依赖（不随仓库分发）

| 依赖 | 版本 | 说明 |
|---|---|---|
| FreeCAD | **26.3**（2026-12-03 revision 20261203） | 只用 `bin/freecadcmd.exe` 无头运行；版本与 SHA256 见 [`third_party/freecad/README.md`](third_party/freecad/README.md) |
| Python | 3.13（FreeCAD 内置）+ 独立 Python（numpy / Pillow） | 建模跑在 FreeCAD 内置 Python；预览图用 numpy+Pillow |
| AutoCAD | 2025（可选） | 只用于导入 STEP 出 DWG 与三维复核，不参与几何生成 |
| 字体 | 微软雅黑 `msyh.ttc` / `msyhbd.ttc` | 预览图文字 |

## 3. 复现方式

```powershell
# 一键复现全部（14 个建模步骤，约 45 秒；详见 docs/接手清单.md）
powershell -NoProfile -ExecutionPolicy Bypass -File docs\rebuild_all.ps1 -FreeCADCmd '<FreeCAD>\bin\freecadcmd.exe'

# 建模（以第四步立柱为例）
cd frame-step4-columns
& '<FreeCAD>\bin\freecadcmd.exe' build_columns.py     # 生成 FCStd/STEP/STL/CSV/validation.json
& python make_preview.py                             # 生成 预览图.png

# 其余各版同理：build_*.py + make_preview.py，参数都在同目录 params.json
```

- 每个 `params.json` 是唯一输入：改尺寸（外包、截面、壁厚、标高、柱高…）后重跑即可，校验项会跟着变。
- 所有脚本用**相对于脚本自身/工程根**的路径定位依赖，整个目录搬到别的盘/别的电脑不用改代码（已在另一个路径下整链重跑验证：14/14 通过，总装体积与重量完全一致）。
- 步骤之间有依赖，顺序不能乱：v2/v3 主斜撑读总装 v1 的两框文件、次斜撑读主斜撑 v3、38 件总装读总装 v3 + 次斜撑、立柱读 38 件总装。`docs/rebuild_all.ps1` 里已固化了这个顺序。
- `validation.json` 结构：`ok` / `checks_total` / `checks_failed` / 逐条 `checks[{label,pass,detail}]`。
- `build.log` 是当次运行的完整日志；`RESULT|OK|checks=N failed=0|...` 是成功标记。

## 3.1 文档地图

| 想知道 | 看 |
|---|---|
| 换电脑怎么装、怎么一条命令重跑、踩过哪些坑 | [`docs/接手清单.md`](docs/接手清单.md) |
| 每一轮需求怎么理解、为什么这么改 | [`docs/agent-memory/01-需求演进与决策.md`](docs/agent-memory/01-需求演进与决策.md) |
| 几何是怎么构造出来的（V 口、A/B 类切法、立柱） | [`docs/agent-memory/03-几何规则与节点做法.md`](docs/agent-memory/03-几何规则与节点做法.md) |
| 所有实测数字台账 | [`docs/agent-memory/04-数值台账.md`](docs/agent-memory/04-数值台账.md) |
| 踩过的坑与已验证的绕法 | [`docs/agent-memory/05-踩坑与教训.md`](docs/agent-memory/05-踩坑与教训.md) |
| 哪些是假设、哪些等确认 | [`docs/agent-memory/06-假设与未决问题.md`](docs/agent-memory/06-假设与未决问题.md) |
| 用户原始布置图与读图标定 | [`docs/reference-plans/README.md`](docs/reference-plans/README.md) |

## 4. 建模约定

- 单位统一 mm，钢密度 7850 kg/m³（估重只算钢材体积，未计焊缝/坡口/涂层/圆角）。
- 方管端部按实际相接构件的**真实表面**切角（45° 整面斜拼、内凹 V 口、自由竖切），节点贴合面面积在校验里逐根量出。
- 模型为概念/加工参考几何：**接触面不等于焊缝**，未建焊脚、坡口、螺栓、柱脚底板。
- AutoCAD 侧只做导入与视图保存，原始用户图纸（`50x150x2方管/*.dwg` 等）保持不改。

## 5. 目录内文件命名

| 后缀 | 含义 |
|---|---|
| `*.FCStd` / `*.step` / `*.stl` | FreeCAD 原生 / 交换格式 / 网格（STL 只作预览） |
| `下料清单.csv`、`主斜撑清单.csv`、`次斜撑清单.csv`、`立柱清单.csv` | UTF-8 BOM，逐根料长/截面/体积/估重 |
| `validation.json`、`assembly_validation.json` | 逐条校验结果 |
| `预览图.png` | 1920 宽说明图（轴测 / 俯视 / 节点 / 参数校验） |
| `报告.md`、`总装说明.md` | 中文说明：需求理解、假设、数值、校验、边界 |
| `*_AutoCAD三维预览.dwg` + `AutoCAD*截图.png` | AutoCAD 2025 三轮导入复核产物 |
