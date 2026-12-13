# 面板 UI 设计（初版）

> 目标读者：接手 CAD 插件的人。本文只写**能站住**的东西 —— 每条 API 都有本机反射探针证据，
> 没查实的一律标「未验证」，不猜。
> 证据文件：`tests/out/UiProbe.txt`（1128 行，本机反射 AutoCAD 2020 程序集 + AdWindows/AcWindows 所得）、
> `tests/out/ApiProbe.txt`、`tests/out/ViewProbe.txt`、`tests/out/PanelDraft.txt`（本次原型的离线自检输出）。
> 可运行原型：`tests/ui-prototype/PanelDraft.cs`（编译通过 + 离线自检全绿）。

---

## 0. 一句话结论

**面板用 `Autodesk.AutoCAD.Windows.PaletteSet` + WinForms `UserControl`；面板只收集参数和显示，
真正的图纸改动由面板发一条落点命令（`WS_PANEL_APPLY`）在文档上下文里执行；视图/抓图用已查实的
`DocumentExtension.CapturePreviewImage` 与 `VSCURRENT` 两条路。**
接进插件需要动 3 处**硬编码禁区**文件（`src/` 新增文件、`build.cmd` 的源码清单、`PackageContents.xml`），
见 §7 —— 这是本设计唯一的「必须破的闸」，请 lead 决策后再落。

---

## 1. 设计目标与三条硬约束

约束来自 `功能清单.md`（产品/内核分界）与 `README.md`（盲写现实）：

| # | 约束 | 对 UI 的直接后果 |
|---|---|---|
| C1 | **内核纪律**：`src/Core/*` 不许碰 `Editor`、不许弹提示、不许依赖当前文档的交互状态（`功能清单.md` 的「命令 ↔ 内核映射表」一节） | 内核函数可以被面板直接调；因此面板的「预期结果」可以离线算出来 |
| C2 | **几何不变式**：任何加工之后，XY 投影必须与资产剖面逐段一致（铁律，`功能清单.md` 开头） | UI 必须在**按「应用」之前**把「段数 / 面积 / 米重」摆给用户看 —— 这是 UI 层对铁律的唯一表达方式 |
| C3 | **盲写**：本机跑不起 AutoCAD（`accoreconsole` 崩 0xC06D007E） | UI 要能**离线自检**到「面板上每一行的数据」这一层；只有「面板长什么样、点了按钮之后 AutoCAD 的反应」必须留给人工在真机验证 |

---

## 2. 总体结构

```
        ┌─────────────────────────── AutoCAD 2020 (R23.1) ───────────────────────────┐
        │                                                                            │
        │   PaletteSet（停靠面板，acmgd）                                             │
        │     └─ TabControl × 5 页签 ── WinForms UserControl                          │
        │          资产 / 构件 / 加工 / 外观 / 位姿                                    │
        │              │  只做三件事：显示行、收集参数、发命令                         │
        │              │                                                             │
        │         PanelBus（静态请求对象）                                             │
        │              │  SendStringToExecute("WS_PANEL_APPLY ")                      │
        │              ▼                                                             │
        │   [命令接缝层]  WS_PANEL / WS_PANEL_APPLY / WS_ASSET / WS_CUT …（文档上下文）│
        │              │  doc.LockDocument() + Transaction                            │
        │              ▼                                                             │
        │   [内核] WindowStudio.Core：AssetDef / Classify / Materials / MemberModel /  │
        │          CutPlanner / SliceMath / Report / AssetJson（纯逻辑，可离线跑）      │
        │   [CAD 适配] src/Cad/*：ContourExtract / PartBuilder / MemberStore /        │
        │              FacePainter（几何与文档对象打交道）                             │
        └────────────────────────────────────────────────────────────────────────────┘
```

四层职责，一句话各自表述：

- **面板层**：控件的值与字符串。不认识 `Transaction`，不碰 `Database`。
- **接缝层**：命令方法。负责文档锁、事务、选中集、报错写法（`ed.WriteMessage`）。
- **内核层**：`WindowStudio.Core`。面板直接引用（已验证可离线调用，见 §6）。
- **适配层**：`src/Cad/*`。现在多数入口是**命令方法**而不是 `internal` 辅助函数，这是面板化要补的接缝。

---

## 3. 关键决策（含理由）

### D1 · 宿主：`PaletteSet` + WinForms，不上 WPF

- 已查实的三种构造：`PaletteSet(String name)`、`PaletteSet(String name, Guid toolID)`、
  `PaletteSet(String name, String cmd, Guid toolID)`（`UiProbe.txt` U1 段）。
- 两条挂载内容的路都查到了：`Palette Add(String name, System.Windows.Forms.Control control)`（WinForms）
  与 `Palette AddVisual(String name, System.Windows.Media.Visual control)`（WPF，
  参数类型解析到 `PresentationCore`）→ **两条路都能走**，选 WinForms 因为：
  1. 插件现在零 WPF 基建（`grep` 全 `src/` 无 `System.Windows.*` 引用）；
  2. `Add(Control)` 直接塞 `UserControl`，不用管 WPF 的 `ElementHost` / DPI 缩放；
  3. 这个面板本质是「表单 + 表格 + 几个按钮」，WinForms 够用。
- 不用模态对话框当主界面：主界面要能**边看图边改参数**，模态会挡住绘图区。
- ⚠ **静态字段持有 `PaletteSet`**：面板对象不能让局部变量持有，否则 GC 后标题在、内容空白。
  （AutoCAD WinForms 面板的经典坑；本条是社区经验，**未在本机验证** —— 本机没有宿主可验。）

### D2 · 面板不直接改图纸：`PanelBus` + 落点命令

面板的事件处理器里**没有**文档上下文、也不持有文档锁；而内核的几何入口（`WS_ASSET`/`WS_CUT` 那套）
现在是命令方法，参数来自命令行提示。所以：

```
[点「应用」] → 把参数写进 PanelBus.Pending* → doc.SendStringToExecute("WS_PANEL_APPLY ", true, false, false)
                                                          ↓（AutoCAD 在正确的时机调用）
                       WS_PANEL_APPLY：doc.LockDocument() → Transaction → 调内核 → Commit
```

- 为什么不是「按钮里直接开 `Transaction`」：写模型空间必须在文档上下文，且要处理文档锁；
  用命令接缝能把这件事交给 AutoCAD 自己调度（这也是 `src/Cad/AssetCommands.cs:12` 注释里
  「将来面板（PaletteSet）要复用同一条路径，只是换成控件收集参数」所指的方向）。
- `SendStringToExecute` 已查实存在（`Document.SendStringToExecute(String, Boolean, Boolean, Boolean)`）。
  **命令串必须带尾随空格**，否则 AutoCAD 会把后一个字符吞进命令名（原型里已按此写）。
- 面板 → 内核的通道刻意做成「一个静态请求对象 + 一条命令」，而不是「面板持有内核回调」：
  这样面板可以被丢掉/重建，内核与命令层不需要知道面板存在。

### D3 · 五个页签，加工页底部固定「预期结果」

沿用 `design/panel-mockup.png` 的 **B 方案（页签）**，放弃 A 方案的「一屏长滚动」：

| 页签 | 内容 | 对应功能清单 |
|---|---|---|
| 资产 | 资产列表 + 载入/导出 JSON + 分类属性表（材料/立面色/截面色/切角/出实体/单价） | A2 A3 A4 A5 |
| 构件 | 资产下拉 + 长度 + 应用/信息/重算 | B1 |
| 加工 | 端部（左/右）方式 + 角度/切深/基准边 + 只切铝材 + **预期结果** | B2 B3 B4b B4c B7 |
| 外观 | 真实着色 / VSEDGES / 透视 / 视角（轴测·端面·顶·侧） | 0.8 的 WS_VIEW |
| 位姿 | X/Y/Z/绕Z + 视角 + 抓图 + 原生命令兜底 | C1–C4 |

理由：加工页控件数最多（方式×3 组参数 + 复选框 + 两个按钮 + 一个多行结果框），
塞进长滚动页会把「预期结果」推到屏幕外 —— 而 C2 要求它在点「应用」前可见。

### D4 · 不变式进 UI：预期结果只调 `Report.*`，不算几何

「预期结果」框的每一行都来自现成的纯函数（签名见 §5），面板自己不做任何几何计算：

```
XY 投影：段数 0，净面积 910.7 mm²（任何 Z 向加工都不该改变它）
米重 1.750 kg/m；整根 2.100 kg；成本 39.52 元/m
左端受影响部件 2/3（只切「参与切角」的分类）
XY 投影：段数 0、面积 910.70 mm² —— 不变式成立 ✓
```

（上面是原型离线跑出来的真数字，见 `tests/out/PanelDraft.txt` 第 ④ 段。）
`allOk=false` 时按钮描红 / 结果框变色 —— 面板要能**拦住**明显破坏不变式的一刀。

### D5 · 颜色与材质：现在只到「面级颜色」，面板先别宣称「材质」

现状（`README.md` 未做清单 + 内核 API）：插件给每个面设的是**颜色**（`Solid3d.SetSubentityColor` 那套），
**没有**接材质对象（`Material` / 材质库）。所以面板上写「外观（按材料分类）」+ 两个色块，
不要写成「材质」。等真的接 `Material` 之后再改字。
色值换算统一走 `ColorHex.ToHex / Normalize` 与 `Materials.Appearance(材料名, 旧色, section)`：
- `Materials.Appearance("铝","",false)` = `#75757F`（立面）
- `Materials.Appearance("铝","",true)` = `#E9ECEF`（截面）
（两个值都是原型离线跑出来的，与 web 端 `src/finish.js` 的 aluminumStd 一致。）

### D6 · 对话框与文件选择用 WinForms 原生，不用 `Application.ShowModalDialog`

**坑**：`Autodesk.AutoCAD.ApplicationServices.Core.Application` 上**没有** `ShowModalDialog` /
`ShowModelessDialog`（探针 `METHOD-NOT-FOUND`）。真名是：

```
[static] Nullable<Boolean> Application.ShowModalWindow(Autodesk.AutoCAD.Windows.Window formToShow)
[static] Void              Application.ShowModelessWindow(Autodesk.AutoCAD.Windows.Window)
[static] Void              Application.ShowAlertDialog(String message)
```

注意参数是 `Autodesk.AutoCAD.Windows.Window`（本机包装类），**不是** WinForms `Form`
（`Autodesk.AutoCAD.Windows.Window` 的基类是 `DisposableWrapper`，构造器不可用，
只有 `Handle`/`Text`/`Visible`/`WindowState`/`Focus()`/`Close()`/`FromHandle(IntPtr)` 等成员）。
所以我们的 WinForms 对话框直接 `form.ShowDialog()`。
想把 AutoCAD 主窗口当 owner：`Application.MainWindow` 返回 `Autodesk.AutoCAD.Windows.Window`，
它有 `IntPtr Handle { get; }` —— 用 WinForms `NativeWindow.AssignHandle(hwnd)` 包一层即可
（`Handle` 已查实；`NativeWindow` 那一步是框架常识，**未在探针里核实**）。

---

## 4. 面板 × 内核 适配表（哪一行能直接落、哪一行缺接缝）

| 面板动作 | 现在可直接调的入口（精确签名，已验证） | 缺的接缝 |
|---|---|---|
| 资产列表 / 资产行 | `Report.AssetReport(AssetDef a): List<String>`；`AssetDef.Code/Name/Series/DefaultLength/SpanU/SpanV`；`AssetDef.RecountProjectedSegments()` | 从文档枚举已有资产（A1 的落点在 `AssetCommands`，需一个 `internal static List<AssetDef> LoadAll(Database)`） |
| 分类属性表（A3） | `Classify.DefaultProps(): List<ClassProp>`；`Materials.Appearance(String material, String legacyHex, Boolean section): String`；`Report.Pad(String, Int32): String`；`Report.Fmt(Double, Int32): String` | 写回：`ClassProp.FaceColor/SectionColor` 可改，但要把表写回资产（现无 public 入口） |
| 分类建议（A2） | `Classify.GuessTable(Dictionary<String,Int32> layers, List<ClassProp> classes)`；`Classify.LayerType(String): String`；`Classify.TypeName(String): String` | 取「当前图形里的图层名 + 实体数」→ 一个 `internal` 扫描函数 |
| 长度 / 构件信息 | `MemberStore.Read(Entity): MemberParams`；`MemberParams.ToSpec(CutMode, Double, Double, Double, Double): CutSpec`；`MemberParams.Describe(...)`/`CutText(...)`/`OffsetMm(...)` | `MemberStore.EnsureDefinition` / `BuildDefinitionFromSolids` / `BuildSplitDefinitions` / `Merge` 目前是 **private** → 面板化必须把它们提成 public（或加一个 public 门面） |
| 加工页「预期结果」 | `Report.MemberReport(...)`；`Report.AllOk(...)`；`Report.WeightPerMetre(AssetDef): Double`；`Report.TotalWeight(...)`；`Report.CostPerMetre(...)`；`Report.CutTargets(AssetDef, CutSpec)`；`Report.CheckAngleCut(...)`；`CutPlanner.Plan(...)` | 无（纯函数，已离线跑通） |
| 颜色编辑 | `ColorHex.TryParse/Normalize/ToHex`；`Materials.UpgradeLegacy(String material, String hex): String` | 面级刷色：`FacePainter` 的入口现在由命令驱动；面板只需触发「重算」 |
| 导出 / 载入 | `AssetJson.ToJson(AssetDef): String`；`AssetJson.FromJson(String): AssetDef` | 文件名/目录对话框（WinForms `OpenFileDialog`/`SaveFileDialog`，注意 §8 的同名坑） |
| 视角 / 着色 | `Editor.GetCurrentView(): ViewTableRecord`、`Editor.SetCurrentView(ViewTableRecord)`（`ViewCommands.cs` 已在用）；`Application.SetSystemVariable(String, Object)` / `GetSystemVariable(String): Object`；`Editor.Command(...)` → `_.VSCURRENT _Realistic`、`VSEDGES 2`、`PERSPECTIVE 0` | 选中集为空时用 `db.Extmin/Extmax` 兜底（原型已实现） |
| 抓图 | `[static] Bitmap DocumentExtension.CapturePreviewImage(Document doc, UInt32 w, UInt32 h)` | 无（已在原型里调用；真机效果待验） |

> 也就是说：**「只读显示 + 预期结果」现在就能落（纯 `Core` 调用）；「写回图纸」需要 3~5 个
> `internal`/`private` 提权**（`MemberStore` 那组、资产枚举/写回）。这就是 P1 与 P2 的分界线。

---

## 5. 已验证 API 清单（面板会用到的全部）

证据列指向 `tests/out/*.txt` 的行号或段落。

### 5.1 面板宿主（`UiProbe.txt` U1 / U7-4，程序集 `Acmgd`）

```
Autodesk.AutoCAD.Windows.PaletteSet
  ctor  PaletteSet(String name)
  ctor  PaletteSet(String name, Guid toolID)
  ctor  PaletteSet(String name, String cmd, Guid toolID)
  Palette Add(String name, System.Windows.Forms.Control control)
  Palette Add(String name, Uri htmlPage)
  Palette AddVisual(String name, System.Windows.Media.Visual control)
  Palette AddVisual(String name, System.Windows.Media.Visual control, Boolean bResizeContentToPaletteSize)
  Void    Activate(Int32 index)          Void Remove(Int32 index)      Int32 Count {get;}
  Palette Item {get;}                    Boolean Visible {get;set;}    Boolean KeepFocus {get;set;}
  DockSides Dock {get;set;}              DockSides DockEnabled {get;set;}
  PaletteSetStyles Style {get;set;}      PaletteSetTitleBarLocation TitleBarLocation {get;set;}
  Int32 Opacity {get;set;}               Boolean RolledUp/AutoRollUp {get;set;}
  Size MinimumSize {get;set;}  Size DeviceIndependentMinimumSize/DeviceIndependentSize
  Point Location {get;set;}    Point DeviceIndependentLocation
  Icon Icon {get;set;}  Icon LightThemedIcon/DarkThemedIcon/LargeLightThemedIcon/LargeDarkThemedIcon {get;set;}
  Boolean EnableTransparency(Boolean)    Icon GetThemedIcon(Boolean)
  Void InitializeFloatingPosition(Rectangle)   Void FloatControl(Rectangle|Point)
  Void RecalculateDockSiteLayout()
  event PaletteActivated(PaletteActivatedEventHandler)
  event StateChanged(PaletteSetStateEventHandler)      // 显隐状态变化
  event SizeChanged / Focused / Save / Saving / Load / Help / PaletteAddContextMenu
  event PaletteSetShowDockBar / PaletteSetDestroy / PaletteSetMoved
  event PaletteSetEnterSizeMove / PaletteSetHostMoved / PaletteSetTitleBarLocationChange
  base Autodesk.AutoCAD.Windows.Window (: DisposableWrapper, accoremgd)
       String Text; Boolean Visible; IntPtr Handle {get;}; IntPtr UnmanagedWindow {get;}
       Autodesk.AutoCAD.Windows.State WindowState {get;set;}
       Boolean Focus(); Void Close(); [static] Window FromHandle(IntPtr)
enum DockSides : Left=4096, Top=8192, Right=16384, Bottom=32768, None=0     // flags
PaletteSetStyles / PaletteSetTitleBarLocation / PaletteSetDockSite / Palette  // 都存在
不存在：PaletteSetStyle（单数）· PaletteSetStates · PaletteSetStateChangedReason · Theme
```

### 5.2 应用 / 文档 / 编辑器

```
[static] Void   Autodesk.AutoCAD.ApplicationServices.Core.Application.SetSystemVariable(String, Object)   UiProbe.txt:1075
[static] Object Autodesk.AutoCAD.ApplicationServices.Core.Application.GetSystemVariable(String)           UiProbe.txt:1076
[static] Object Application.TryGetSystemVariable(String)
[static] Void   Application.UpdateScreen()
[static] Autodesk.AutoCAD.Windows.Window Application.MainWindow { get; }
[static] Nullable<Boolean> Application.ShowModalWindow(Window) / (Window owner, Window) /
                          (IntPtr owner, Window) / (… , Boolean persistSizeAndPosition)
[static] Void   Application.ShowModelessWindow(Window …)      // 同样 5 个重载
[static] Void   Application.ShowAlertDialog(String)
         events  Idle / SystemVariableChanging / SystemVariableChanged / BeginQuit / QuitWillStart …
Document:  LockDocument() · SendStringToExecute(String, Boolean, Boolean, Boolean) · Editor · Database
Editor:    GetCurrentView() · SetCurrentView(ViewTableRecord) · UpdateScreen() ·
           UpdateTiledViewportsFromDatabase() · SwitchToModelSpace() ·
           DrawVector(Point3d, Point3d, Int32, Boolean) · WriteMessage(String) · Command (多个重载) ·
           SetImpliedSelection(SelectionSet | ObjectId[])
Editor 上名含 Capture / Preview / Image 的成员：NOT-FOUND（截图必须走 5.3）
```

### 5.3 出图 / 预览（`UiProbe.txt` U7-1 = 行 1057–1064，全程序集扫出来的）

```
[static] Bitmap DocumentExtension.CapturePreviewImage(Document doc, UInt32 width, UInt32 height)   :1064  ← 主用
         Bitmap Autodesk.AutoCAD.GraphicsSystem.View.GetSnapshot(Rectangle rectangle)             :1059
         Bitmap Autodesk.AutoCAD.GraphicsSystem.View.RenderToImage()                               :1060
         Bitmap Autodesk.AutoCAD.GraphicsSystem.View.RenderToImage(Drawable settings, Rectangle rectScreen)  :1061
         Bitmap Autodesk.AutoCAD.GraphicsSystem.View.RenderToImage(Drawable settings, Rectangle, Boolean flipImage) :1062
         Bitmap Autodesk.AutoCAD.GraphicsSystem.Device.GetSnapshot(Rectangle rectangle)            :1063
另外（不是截图，是存档缩略图）：
         Bitmap BlockTableRecord.PreviewIcon { get; set;}   :1069
         Bitmap ViewTableRecord.Thumbnail    { get; set;}   :1070
```

`View`/`Device` 的实例怎么拿：**没查**（`GraphicsManager` 那一层没探）。所以第一版抓图只走
`CapturePreviewImage` —— 它只要一个 `Document`，最稳。原生命令兜底：`_.RENDER`（真机上试，
命令名未在探针里核实）。

### 5.4 视图 / 视觉样式

```
PROP ObjectId AbstractViewTableRecord.VisualStyleId { get; set;}          UiProbe.txt:1077
[static] Void Application.SetSystemVariable("VSCURRENT", "Realistic" | "真实")   // 先试英文，失败再中文
Editor.SetCurrentView(ViewTableRecord)（`src/Cad/ViewCommands.cs` 的 WS_VIEW 已实现一套相机逻辑）
系统变量：VSCURRENT（真实/概念）· VSEDGES 2 · PERSPECTIVE 0 · CULLONG / VSBACKGROUNDS（未逐个核实取值）
```

写视觉样式有两条路，**都能用**：属性路（`ViewTableRecord.VisualStyleId`）与变量路（`VSCURRENT`）。
第一版走变量路：`VSCURRENT` 是 AutoCAD 自己的开关，兼容性最好；属性路等需要「只改当前视口不改全局」时再上。

---

## 6. 原型与离线自检（本次交付的可运行部分）

| 文件 | 说明 |
|---|---|
| `tests/ui-prototype/PanelDraft.cs` | ~1200 行，`/target:exe`。7 段：`PanelData`（纯内核绑定）· `PanelBus` · `PanelCommands`(WS_PANEL_APPLY) · `ViewService` · `PanelUi`(PaletteSet + 5 页签) · `PanelEntry`(WS_PANEL) · `Program`(自检) |
| `tests/ui-prototype/out/PanelDraft.exe` | 用 `build.cmd` 同款 Roslyn csc 编译，`exit=0`，38912 字节 |
| `tests/out/PanelDraft.txt` | 离线自检输出，6320 字节，7 段全绿 |

编译（与 `build.cmd` 同一套 csc；WinForms/System.Drawing 由 `csc.rsp` 自动带，无需显式 `/r:`）：

```powershell
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe" `
  /nologo /target:exe /langversion:latest /codepage:65001 /preferreduilang:en-US `
  /out:"tests\ui-prototype\out\PanelDraft.exe" `
  /r:"D:\program\CAD_PROGREAM\AutoCAD 2020\acmgd.dll" `
  /r:"D:\program\CAD_PROGREAM\AutoCAD 2020\acdbmgd.dll" `
  /r:"D:\program\CAD_PROGREAM\AutoCAD 2020\accoremgd.dll" `
  /r:"build\WindowStudio.dll" `
  tests\ui-prototype\PanelDraft.cs
```

跑自检（不开 AutoCAD）：

```powershell
tests\ui-prototype\out\PanelDraft.exe --selftest --acad "D:\program\CAD_PROGREAM\AutoCAD 2020" `
  --out tests\out\PanelDraft.txt
# exit=0；输出「全部通过 —— 面板的数据/算料/JSON 那一半可以离线验证。」
```

自检证明了 4 件事：
1. **面板要显示的每一行都能离线算出来**（资产行 / 10 行分类表 / 图层建议 / 预期结果 / 资产报告 / JSON 往返一致）；
2. 编译期**直接引用 `build\WindowStudio.dll`** 是可行的（不需要全反射）；
3. 算料数字自洽：3 部件 → `910.7 mm²`、`1.7502 kg/m`、`39.52 元/m`，JSON 往返后米重完全一致；
4. `Materials.Appearance` 的立面色/截面色与 web 端一致（`#75757F` / `#E9ECEF`）。

⚠ **本机跑不了的那一半**（必须人工在真 AutoCAD 2020 里过一遍，逐项打勾）：
PaletteSet 真的能建出来并停靠右侧 · 五个页签的布局与中文字体 · 双击色块弹 `ColorDialog` ·
`SendStringToExecute("WS_PANEL_APPLY ")` 确实被当成一条命令执行 · 视角按钮的相机是否如预期 ·
`CapturePreviewImage` 抓出来的图是否包含着色效果 · `_.VSCURRENT _Realistic` 是否成功切到真实样式 ·
`_.RENDER` 兜底命令名。

---

## 7. 接进插件需要动的 3 处硬编码禁区（本设计唯一需要「破闸」的地方）

现在原型是**独立 exe**（为了离线证明）。要变成插件的一部分，必须改这些「源码清单硬编码」文件：

| # | 文件 | 改动 | 为什么必须 |
|---|---|---|---|
| 1 | `src/Panel/*.cs`（**新增 2~3 个文件**） | 把 `PanelData/PanelBus/PanelCommands/ViewService/PanelUi/PanelEntry` 搬进来（去掉 `Program` 自检部分，或留 `WS_PANEL_SELFTEST` 命令） | 面板必须在插件程序集里才被 AutoCAD 加载 |
| 2 | `build.cmd` | 源码清单**逐行硬编码**，每个新 `.cs` 加一行 `"%ROOT%src\Panel\Xxx.cs"` | 不加 → 编译闸门直接漏掉新文件（不报错，就是不进 dll） |
| 3 | `WindowStudio.bundle/PackageContents.xml` | `<Commands>` 里加 `WS_PANEL`、`WS_PANEL_APPLY` | Autoloader 的 `LoadOnCommandInvocation` 只为清单里声明过的命令加载 dll —— 漏写就会出现「未知命令」（2026-12-12 被 `WS_VOID` 咬过一次，`ManifestCheck.cs` 头注释） |

**好消息**：`/r:` 一条都不用加。`build.cmd` 只有一行 `/r:`（4 个 acad dll，`build.cmd:51`）
且**没有** `/noconfig`，所以 csc 会自动读编译器自带的 `csc.rsp`，
`System.dll` / `System.Drawing.dll` / `System.Windows.Forms.dll` 本来就在里面 ——
本次原型只给了「3 个 acad dll + WindowStudio.dll」就编译过了，用的正是 WinForms 控件，已实证。

改完必须跑闸门：`build.cmd`（会重新编译并执行 `tests\ManifestCheck.exe build\WindowStudio.dll
WindowStudio.bundle\PackageContents.xml <acadDir>`，漏命令会 `[MISSING]` + 退出码 1）。

> 这 3 处我**一个都没动**（本轮只新增 `tests/ui-prototype/*`、`tests/out/PanelDraft.txt` 与 `design/` 下的文档；
> `build.cmd` 与 `PackageContents.xml` 的时间戳仍是本次会话之前的）。

---

## 8. 已知坑（本机踩到的，全部有实证）

### 8.1 运行期：**不要 `Assembly.LoadFrom` 插件 dll**（本次崩溃的真因）

`tests/ui-prototype/PanelDraft.cs` 第一版在 `AssemblyResolve` 里对 `build\WindowStudio.dll` 做
`Assembly.LoadFrom`，结果自检**一行输出都没有**就死掉（`exit=-532462766` = `0xE0434352`），
PowerShell 只说「由于 Exception.ToString() 失败，因此无法打印异常字符串」。

用极小复现器（`tests/ui-prototype/MiniTest.cs`）拿到真正的异常：

```
System.IO.FileLoadException: 未能加载文件或程序集
  "file:///…\build\WindowStudio.dll" 或它的某一个依赖项。不支持操作。
  (异常来自 HRESULT: 0x80131515)
```

`0x80131515` = 「从远程位置加载」策略拒绝（查看 ADS 流确认**没有** Zone.Identifier，
所以是 LoadFrom 这条路本身在这台机器上不可用）。
**正确写法**（`tests/ManifestCheck.cs:41-55` 早就写明了，照抄即可）：

```csharp
// 用 Load(byte[]) 放进 Load 上下文；Load 上下文不查 LoadFrom 上下文/应用目录，
// 所以必须自己接管依赖解析：
Assembly ws = Assembly.Load(File.ReadAllBytes(wsPath));       // 插件本体
AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {        // 依赖（acmgd/acdbmgd/accoremgd/acdbmgdbrep）
    string n = new AssemblyName(e.Name).Name;
    if (n == "WindowStudio") return ws;
    string p = Path.Combine(acadDir, n + ".dll");
    return File.Exists(p) ? Assembly.LoadFrom(p) : null;      // acad 的 dll 用 LoadFrom 没问题
};
// 已加载过就别再 Load 一份（NETLOAD 进 AutoCAD 时插件本来就在进程里，重复加载会造成两份类型标识）
foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
    if (a.GetName().Name == "WindowStudio") { ws = a; break; }
```

改完之后：`--selftest` `exit=0`，`tests/out/PanelDraft.txt` 6320 字节，全绿。

另一条副产品：**载入 acad 程序集后进程常常不自己退出**（`Environment.Exit` 也会卡住，疑似
finalizer / loader lock）。所以探针类工具不要靠「退出码」判定成败，要看它写出来的 txt。
（`--direct` 那条不调 `Assembly.GetTypes()` 的路径能正常退出；一旦对 acad 类型做全量 `GetTypes()`，
进程会挂住 —— `MiniTest --refl` 就是停在打印完 `exit 8` 之后。）

### 8.2 编译期：三个 `CS0104` 同名歧义 + 一个枚举同名

同时 `using Autodesk.AutoCAD.Windows;` 与 `using System.Windows.Forms;` 时：

```
error CS0104: 'ColorDialog'    is an ambiguous reference between
                'System.Windows.Forms.ColorDialog'    and 'Autodesk.AutoCAD.Windows.ColorDialog'
error CS0104: 'OpenFileDialog'  … 'System.Windows.Forms.OpenFileDialog'  vs 'Autodesk.AutoCAD.Windows.OpenFileDialog'
error CS0104: 'SaveFileDialog'  … 'System.Windows.Forms.SaveFileDialog'  vs 'Autodesk.AutoCAD.Windows.SaveFileDialog'
error CS0104: 'FlowDirection'   … 'Autodesk.AutoCAD.DatabaseServices.FlowDirection'
                                   vs 'System.Windows.Forms.FlowDirection'
```

→ 结论：**`Autodesk.AutoCAD.Windows` 里有自己的 `ColorDialog`/`OpenFileDialog`/`SaveFileDialog`**，
`Autodesk.AutoCAD.DatabaseServices` 里有 `FlowDirection`。写面板时这些名字一律写全名。

### 8.3 名字与预期不一样的清单（历史继续踩）

| 你以为 | 实际 | 证据 |
|---|---|---|
| `PaletteSetStyle` | `PaletteSetStyles` | UiProbe U1 |
| `PaletteSet.Current` | `TransientManager.CurrentTransientManager` | ViewProbe/UiProbe |
| `Application.ShowModalDialog(Form)` | 不存在；`ShowModalWindow(Autodesk.AutoCAD.Windows.Window)` | UiProbe U3 |
| `Application.ShowModelessDialog` | 不存在；`ShowModelessWindow(Window)` | UiProbe U3 |
| `Autodesk.AutoCAD.ApplicationServices.Window` | 不存在；窗口类是 `Autodesk.AutoCAD.Windows.Window` | UiProbe |
| `Autodesk.AutoCAD.Windows.Theme` | 不存在；主题枚举是 `Autodesk.AutoCAD.Internal.ColorThemeEnum` | UiProbe |
| `Editor.CaptureXxx` / `Editor.PreviewXxx` | NOT-FOUND；截图是 `DocumentExtension.CapturePreviewImage` | UiProbe U7-1 |
| `IExtensionApplication` 有基类 | `Autodesk.AutoCAD.Runtime.ExtensionApplication` 不存在，直接实现接口（`Initialize()`/`Terminate()`） | UiProbe U6 |

---

## 9. 分阶段落地

| 阶段 | 范围 | 依赖的接缝 | 验收 |
|---|---|---|---|
| **P1 只读面板** | 5 页签骨架 + 资产行/分类表/图层建议/预期结果/报告（全部离线可算）+ `WS_PANEL` | 无（纯 `Core` 调用） | 离线自检全绿（**已达成**）；真机：面板能开、字不糊 |
| **P2 写回图纸** | `WS_PANEL_APPLY` 真正调几何；长度 / 端部加工 / 位姿 | `MemberStore.EnsureDefinition` 等提成 public；资产枚举/写回 | 在 AutoCAD 里「改参数 → 应用 → 模型变了，且 XY 投影不变」 |
| **P3 视角/外观/抓图** | 视角按钮、真实着色、`CapturePreviewImage` 抓图 | 无 | 抓图里能看到着色；`_.VSCURRENT` 成功 |
| **P4 面级材质升级** | 面板的「外观」页从「颜色」升级到真 `Material` | 需要新的探针（`Material`/`MaterialMap` 已查过一部分） | 面上出现材质而不是纯色 |

P1 的面板 UI 已经**离线证明可行**（数据层）；P1 剩下的只有「真机上长什么样」。

---

## 10. 未验证 / 待确认（诚实清单）

1. 面板在真 AutoCAD 2020 里的**外观**（字体、DPI、页签高度）—— 本机无宿主。
2. `PaletteSet` 必须静态持有的**经典坑**是否在本版本仍然成立（社区经验，未验证）。
3. `PaletteSet.StateChanged` 事件参数的**成员名**（`PaletteSetStateEventArgs` 已查实存在，
   但它的字段/属性没 dump）→ 第一次写「面板关闭时保存状态」时先 dump 它。
4. `PaletteSetStyles` 的**枚举成员名**（只查到类型存在）。
5. `View`/`Device` 实例的获取路径（`GraphicsManager` 那层没探）→ 第一版只用
   `DocumentExtension.CapturePreviewImage`。
6. `_.RENDER` / `CAPTUREPREVIEW` 之类**原生命令名**在 2020 里是否还有效。
7. `VSCURRENT` 的取值到底是 `"Realistic"` 还是 `"真实"`（原型两条都试，先英文后中文）。
8. WPF 路（`AddVisual`）虽然已查实可挂，但本设计第一版不用，未验证其布局行为。

---

## 11. 与已有 mockup 的关系

`design/panel-mockup.png`（由 `design/make-mockup.py` 生成）里画了 A/B 两版：
A = 单页长滚动，B = 五页签。**本设计选 B**，并把 B 里没有画出来的两处补上：
- 加工页底部**常驻**的「预期结果」多行框（含不变式结论）；
- 外观页的「视角」按钮组与「抓图」入口（B 方案只画了颜色块）。
