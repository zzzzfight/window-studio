# 项目版本与进展

> 快照日期：**2026-12-13**。环境怎么装见 [DEVELOPMENT.md](DEVELOPMENT.md)，协作规矩见 [CONTRIBUTING.md](CONTRIBUTING.md)，
> 产品规格（不变式、A/B/C/D 编号）见 [cad-plugin/功能清单.md](cad-plugin/功能清单.md)。

## 1. 版本口径（先说清楚：现在没有单一版本真源）

| 部分 | 版本 | 来源（唯一真源） | 备注 |
| --- | --- | --- | --- |
| Web 端 | **0.1.0** | `package.json` 的 `version` | 还没随 CAD 插件一起编号 |
| CAD 插件（文档口径） | **0.11.0** | `cad-plugin/README.md`、`cad-plugin/功能清单.md` 的「0.11.0 又加了平面切法」 | 只是文档里写的数字，代码里没有常量 |
| CAD 插件（安装包口径） | **0.7.8** | `cad-plugin/deploy-0.7.8/PackageContents.xml` 的 `AppVersion` / `FriendlyVersion` | 最后一次真实打进 bundle 的版本 |
| 构件数据格式 | **WSM v3** | `MemberModel.cs:35` `public const int FormatVersion = 3`；块名 = `"WSM" + FormatVersion`（`MemberModel.cs:138`） | 改它会让老图纸里的构件「定义对不上」 |
| 资产文件格式 | **无版本字段** | `.wsasset.json` 没有 `version` 键 | 兼容靠「缺省值」：如 `0.7.0` 加的 `normalX/Y/Z` 缺失时按 `(0,0,1)` 读（`README.md`「资产文件」） |
| Blender 侧 | **未接入** | `blender/` 只有 `demo_pipeline.py`(165 行) 与 `probe.py`(150 行) | 2026-12-12 的一次可行性探针（验证「Blender 能读 DXF、能出 GLB」），**不参与** Web 端与插件的任何链路；产物 `blender/*-out/` 已 gitignore |

**已知不一致（建议下次推进时收口，本次未改代码）**：

- `deploy-*` 停在 **0.7.8**，而文档已经写到 **0.11.0** —— 中间 0.8.1 起的所有功能（面级上色、中部剖切、平面切法）**都还没进过安装包**。
  证据：最后一次发布的 DLL `deploy-0.7.8/WindowStudio.dll` = 145,920 B；当前源码产物 `build/WindowStudio.dll` = 189,440 B（+43.5 KB）。
- README 的命令表列了 8 条，实际 `[CommandMethod]` 有 **10 条**：README 漏了 `WS_ROTATE` 与 `WS_VER`。
- 建议的做法（**未实施**，因为要改 `build.cmd`）：加一个 `cad-plugin/version.txt` 做单一真源，`build.cmd` 读它写进 `PackageContents.xml` 的 `AppVersion`，README 引用同一数字。在那之前，**以「安装包里实际是多少」为准去对客户**。

## 2. 版本线

| 版本 | 变更 | 证据 |
| --- | --- | --- |
| 0.6.3 → 0.7.8 | 7 个历史安装包快照（`deploy-0.6.3/0.6.4/0.7.0/0.7.5/0.7.6/0.7.7/0.7.8`） | 目录 |
| **0.7.0** | 模型重构：产物从「一堆散 Solid3d」变成**一个块参照 + XData 参数**，长度/切角可重算；资产加 `normalX/Y/Z` | README「跟早期 PoC 的区别」 |
| 0.8.1 前 | 内置色 `#B8BEC6`/`#8C949E` → 实拍色 `#75757F`/`#E9ECEF`（读取时自动升级，不用重跑 `WS_ASSET`） | README「外观颜色」 |
| **0.9.0** | 面级三色：端面/切面银、空腔壁银、Z 向侧壁取来源色 | README、`FacePaint.cs` |
| **0.9.1** | 逐环取色（`loops[].color`）：同图层里灰铝/黑胶条能分开 | README、`AssetJson.cs` |
| **0.10.0** | `WS_CUT` 换成「中部剖切」：两点定铰边 → 过铰边平面切 → **两段都保留** | README、`SliceMath.cs` |
| **0.10.1** | 端头切法（`A`/`P`/`Q`）与 `QuadFaceUi` **命令入口下线**，内核留在 `Member.ApplyCut` | README、功能清单 B2/B4b |
| **0.11.0** | `WS_CUT` 加第二种「平面切法」（选 `P`，拖拽出角度） | README、`QuadCutMath.cs`、`SliceCutUi.PlaneAngleJig` |
| 未发布 | `ProfileSimplify`（剖面简化/LOD，963 行）+ `ProfileSimplifyTests`（54 项） | 工作区新增，未进任何安装包 |

## 3. 现在到了什么程度

| 能力 | 状态 | 证据 |
| --- | --- | --- |
| 编译 | ✅ | `build.cmd` → `build\WindowStudio.dll`（189,440 B，2026-12-13 构建） |
| 清单闸门（命令 ↔ `PackageContents.xml`） | ✅ | `build.cmd` 里的 `ManifestCheck` |
| 内核隔离（不引用 AutoCAD） | ✅ | `csc /target:library src\Core\*.cs` 可单独编过；CI 闸门 `core-ci.yml` |
| 离线测试 | ✅ **4 套件 / 331 项** 全绿 | `CoreTests` 142、`ContourTests` 76、`ProfileSimplifyTests` 54、`MemberTests` 59 |
| 真机运行（AutoCAD 内点击） | ⚠ **未验证** | 这台机器没装 AutoCAD；`accoreconsole.exe` 在本沙箱内以 `0xC06D007E` 退出 |
| 客户安装包 | ⚠ 停在 0.7.8 | `deploy-0.7.8/` |

## 4. 功能进度

图例：✅ 已实现（有命令或有测试）／🟡 内核有、命令入口没有／⬜ 未做。

### A 资产层

| 编号 | 功能 | 状态 | 说明 |
| --- | --- | --- | --- |
| A1 | `WS_ASSET` 剖面 → 资产 + 构件 | ✅ | 选 Region → 自动建议分类 → 导出 `.wsasset.json` → 生成块参照 |
| A2 | 分类指定 | ✅ | `Classify.cs`，按图层建议 + 支持单件改判 |
| A3 | 属性表（材料/颜色/是否切角/重量） | 🟡 | `Materials.cs` 有材料与默认颜色、`Report.cs:80` 有 `WeightPerMetre`；**单价**字段未见 |
| A4 | 导出资产文件 | ✅ | `AssetJson.cs`（281 行） |
| A5 | 回读资产文件 | ✅ | `WS_LENGTH`/`WS_CUT` 重算时都从资产读回 |
| A6 | 资产校验（几何 vs 资产一致性） | ⬜ | 没找到对应命令/函数 |
| A7 | 同系列更新（替换定义后全体重算） | ⬜ | 未实现 |

### B 构件层

| 编号 | 功能 | 状态 | 说明 |
| --- | --- | --- | --- |
| B1 | `WS_LENGTH` 改料长 | ✅ | 重算块定义、锚定端补偿、删旧定义 |
| B2 | 角度切角 | 🟡 | 内核 `Member.ApplyCut` 在，命令入口 0.10.1 起下线 |
| B3 | 平面切角 | ✅ | 0.11.0：`WS_CUT` 第一步选 `P` |
| B4 | 形状切角（闭合多段线沿 Z 拉成刀） | ⬜ | 数据模型留了字段，交互没做 |
| B4b | 四边形切角 | 🟡 | 内核 + `QuadFaceUi` 在，入口下线 |
| B4c | 中部剖切（两点定铰边） | ✅ | 0.10.0 起 `WS_CUT` 主路径 |
| B5 | 挖槽 / 不贯穿开孔 | ⬜ | P2 |
| B6 | 面级外观（三色 + 逐环） | ✅ | 0.9.0 / 0.9.1；`FacePaint.cs`（纯几何、离线可测） |
| B6+ | 材质库 / PBR | ⬜ | 现在只用 `SetSubentityColor` 刷面，没有材质对象 |
| B7 | 按材料选择性加工 | ⬜ | P2 |
| B8 | 清单 / 重量（含 XY 投影段数与面积） | 🟡 | `Report.cs`（304 行）有重量；**没有 `WS_LIST` 命令** |

### C 位姿层

| 编号 | 功能 | 状态 | 说明 |
| --- | --- | --- | --- |
| C1/C2 | 移动 / 旋转 | ✅ | 原生 `MOVE` / `3DROTATE` + `WS_ROTATE`；几何不动 |
| C3 | 端点/角度捕获 | ✅ | 用原生对象捕捉 + 极轴追踪 |
| C4 | 只许沿 Z 拉伸 | ✅ | 文档级约束（见功能清单不变式），无强制锁 |

### 附加能力（不在 A/B/C 编号里）

| 命令 | 作用 | 状态 |
| --- | --- | --- |
| `WS_INFO` | 查构件参数、块定义是否还在、资产文件找不找得到 | ✅ |
| `WS_VIEW` | 一键切三维视角（轴测/端面/顶视/侧视）+ 真实着色 + 取景 | ✅ |
| `WS_VOID` / `WS_SOLID` | 标记空心 / 实心 | ✅ |
| `WS_EXTRUDE` | 最小可用拉伸（只选 Region），单独验证链路用 | ✅ |
| `WS_VER` | 打印版本/构建信息 | ✅（README 未记录） |
| 剖面简化 LOD | `ProfileSimplify` + `WS_LENGTH` 里按 `L` 切档 | ✅ 内核+测试，未进安装包 |

### D 流程层（明确不在插件里做）

WorkBuddy 侧：项目管理、资产库、参数化整窗、算料报价、出图、agent 辅助 —— 全部 ⬜，且按功能清单的边界声明应留在 WorkBuddy。

### Web 端

| 能力 | 状态 |
| --- | --- |
| DWG/DXF 导入 → 拉伸 → 3D 预览 | ✅ |
| 多构件、选中、gizmo（单轴平移 + 绕端点旋转）、复制删除 | ✅ |
| 材质预设（铝/铝常规/香槟/白/石墨/木）与横截面自动判色 | ✅ |
| 导出 GLB / STL / 构件 JSON | ✅ |
| 水密化（T 型接点修复，边流形） | ✅ `makeConforming()` |
| 型材库 + 参数化整窗 | ⬜ 下一步 |
| REGION/ACIS 截面直接导入 | ⬜ 需先 `EXPLODE` 成 DXF |

## 5. 体量（实测）

| 部分 | 文件数 | 行数 |
| --- | --- | --- |
| `cad-plugin/src/Core` | 16 | 4,857 |
| `cad-plugin/src/Cad` | 10 | 6,037 |
| `cad-plugin/tests` | 27 | 8,422 |
| `src/*.js`（Web） | 8 | 3,093 |
| `scripts/`（示例/单测/渲染） | — | 2,764 |
| Blender 探针（已归档） | 2 个 py | 315 |
| **合计（不含 node_modules / web 构建产物）** | **90 源文件** | **约 25,500 行** |

内核里最大的三个文件：`ProfileSimplify.cs`（963 行）、`CutPlanner.cs`（636）、`Contour.cs`（473）。

## 6. 已知限制

1. **没有停靠面板**：`WS_CUT` 用 `Editor.GetPoint` + `DrawJig` + `DrawVector` 在命令行和视口里做，其余命令全走命令行。
2. **端头切法入口下线**（0.10.1）：角度/四边形切角的内核还在，要恢复得自己接一个命令。
3. **侧壁色只在重建块定义时算**：改图层颜色要跑一次 `WS_LENGTH`/`WS_CUT` 才生效；`WS_ASSET` 现场拉伸那条路（没有轮廓数据）只有整体色。
4. **材质库没接**：金属感/粗糙度比 Web 端少，只有面颜色。
5. **只认 XY 平面上的剖面**（法向 +Z）：资产里记了法向，反了会给提示而不是静默镜像。
6. **旧块定义不会在关图时自动清理**：只在当次 `WS_LENGTH`/`WS_CUT` 顺手删。
7. **AutoCAD 2025+（.NET 8）不支持**；中望/浩辰没装没验证。
8. **DWG 解析依赖 LibreDWG（GPL-3.0）**：自用没问题，闭源商业化发布需要换 ODA 授权。
9. **真机运行未验证**：所有「跑起来对不对」的结论目前只到「离线测试绿 + 编译过」。

## 7. 下一步（建议优先级）

按「用户能立刻感知的收益 / 风险」排序：

| 优先级 | 事项 | 为什么 |
| --- | --- | --- |
| P0 | 把 **0.8.1–0.11.0** 的改动打一次 0.12.0 安装包并在 AutoCAD 里验证 | 功能都在源码里，客户手里还是 0.7.8 |
| P0 | 收口版本真源（`version.txt` + `build.cmd` 读取） | 现在三个数字各说各话 |
| P1 | **B5 挖槽/开孔**（不贯穿、沿 Z 柱状） | 功能清单把它列为 P2 里最常用的一项，且不变式允许 |
| P1 | **B8 清单/重量** 接成 `WS_LIST` 命令（`Report.cs` 已有 80%） | 报价前置条件；同时能自动校验 XY 投影不变式 |
| P2 | 材质库 / PBR（B6 下一步） | 视觉真实度，非阻塞 |
| P2 | 恢复端头切法入口（`WS_CUT` 加回 `A`/`P`/`Q`）或删掉内核 | 现在是「死代码 + 文档两张皮」 |
| P2 | 停靠面板（`PaletteSet`） | 命令行交互已够用，但新用户门槛高 |
| P3 | AutoCAD 2025+ .NET 8 构建轨 | 等到有客户用 2025 再说 |
| P3 | Web 端型材库 + 参数化整窗 | 产品级功能，工作量最大 |

## 8. 待拍板（阻塞在上面某些项后面）

来自功能清单的 5 条原始问题，加上仓库化之后新出现的：

1. 分类表：先出 Excel 模板，还是直接给清单？
2. 第一版是否含「分类交互」，还是先「按图层自动分类 + 全部出实体」？
3. 切角旋转轴：选剖面某条边为基准（推荐）／自动取剖面宽向轴？
4. 约束力度：软约束（校验+标记）／硬约束（程序化锁图层，需实测）？
5. WorkBuddy ↔ CAD 第一步通道：文件交换（推荐）／插件内本地服务？
6. 开源许可：MIT / Apache-2.0 / 暂不写？（`samples/85门下槛.dwg` 真实图纸、`cad-plugin/试用说明.md` 客户条款是否公开，需一并定）
7. 仓库名统一：目录 `window-studio` vs `package.json` 的 `profile-extruder`。
