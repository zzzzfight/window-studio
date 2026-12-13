# 型材 3D 工坊（Profile Extruder）

把门窗型材的 CAD 剖面图，沿长度方向拉伸成可旋转、可导出的 3D 材料模型。

当前版本聚焦第一件事：**剖面 → 3D 型材**。型材库、参数化整窗装配是下一步。

## 现在能做什么

- 导入 **DWG / DXF**（支持多选），每份图纸生成一根型材构件，自动上下错开摆放
- **多构件**：构件列表 + 场景内点选，可复制、删除、清空
- **选中**：左键点选（选中后棱线高亮并出现蓝色包围框），双击聚焦，Esc 取消，Delete 删除
- 沿长度方向拉伸：长度滑杆 0.3–12 m + 快捷档 + 自定义毫米数
- 单根构件独立设置：长度、材质、X/Y/Z 位移（mm）、X/Y/Z 旋转（°）、Z+90°/X+90°/翻转
- 材质可「应用到全部」

### 材质与上色规则

材质预设（左侧色块，鼠标悬停有说明）：**铝**（阳极氧化亮银）、**铝常规**、**香槟**、**白**、**石墨**、**木**。

- **「铝常规」**是常规粉末喷涂铝合金：**立面**（非横截面）用实拍取的喷涂灰 `#75757f`，粗糙、基本不反光；**横截面**（两端切/拼角面）是**银白色裸铝** `#e9ecef`，带金属高光。其余预设的横截面也都是银白裸铝——喷了什么颜色的漆，锯开都是铝本色。
- 一根料上的两种面是**按三角形法线**分的（法线沿杆件轴向 = 横截面，其余 = 立面），不依赖几何体分组，所以 CSG / 水密化之后依然成立。
- **CAD 端从 `0.9.0` 起用同一套规则**（端面/切面银、空腔壁银、Z 向侧壁取来源图层色），所以两边看起来是一致的；见 `cad-plugin/README.md` 的「外观颜色」。
- 预设只接管**铝型材本身的颜色**（`M-ALU` / `M-BEAD` / 未分类 / 无分类信息的 DXF 导入）。玻璃、EPDM 胶条、尼龙隔热条、五金保留 CAD 侧给它们的颜色，否则一整樘窗会糊成一块灰。
- 改材质会真的重新上色（不是只换金属度）：预设的立面色与横截面色覆盖资产里带来的 `faceColor`/`sectionColor`。

- 实时 3D 预览：轨道旋转、平移、缩放，轴测 / 端面 / 侧面 / 顶视
- 导出 **GLB / STL**（全部可见构件），以及构件 JSON（后续做型材库用）
- 内置示例型材（85 门下槛），打开即可看效果

## 快捷操作

| 操作 | 说明 |
| --- | --- |
| 左键单击 | 选中构件；点空白处取消 |
| 拖动**箭头** | 只沿世界 X/Y/Z 单轴平移构件（红=X 绿=Y 蓝=Z） |
| 拖动**两端圆环** | 绕世界 X/Y/Z 轴、**以该端点为轴心**旋转构件 |
| 按住 `Alt` 拖动 | 吸附：平移 10 mm，旋转 15° |
| 左键拖动空白处 | 旋转视角（切到「平移」模式则是平移） |
| 右键拖动 | 平移视角 |
| 双击构件 | 聚焦到该构件 |
| 方向键 | 平移视角；`0` 回到轴测 |
| `Delete` / `Backspace` | 删除选中构件 |
| `Esc` | 取消选择 |
| `Ctrl+D` | 复制选中构件 |

### 变换控件（gizmo）

选中构件后出现：

- **中心：三根箭头**，沿世界 X（红）/ Y（绿）/ Z（蓝）。拖动只能沿抓取的那一根轴移动，不会歪到别的轴上去。
- **两端：各三圈圆环 + 一个黄色球**。黄色球标出旋转轴心 = 杆件端点；圆环按颜色对应世界 X/Y/Z 轴，拖动即**绕该轴、穿过该端点**旋转，杆件像真实料一样绕端头摆动，另一端跟着划弧。
- 旋转是**绕杆件端点**而不是绕截面中心，因此旋转后位置会同步改变（`p' = E + R(θ)·(p − E)`），旋转矩阵则叠加为 `R' = R(θ)·R₀`，再分解回 XYZ 欧拉角。

## 运行

### 方式一：WSL（推荐，纯静态，无依赖）

```bash
cd /mnt/c/Users/张洪峰/Documents/deepseek-harness/default-workspace/window-studio
bash start-wsl.sh
```

然后 Windows 浏览器打开 <http://localhost:8765>。

### 方式二：Windows 一键

双击 `start-windows.bat`（用 PowerShell 起一个本地静态服务器，自动打开浏览器）。

不需要安装 Node、Python 或任何运行时——`web/` 里是构建好的静态文件。

## 导入说明

1. 把 DWG/DXF 拖到左侧虚线框，或点击选择文件。
2. 如果单位识别不对，用「单位」下拉框手动指定毫米 / 厘米 / 米。
3. 空腔会被自动扣除；如果有多块独立截面，会一起拉伸。

### 关于 DWG 里的 REGION

DWG 是闭源格式，浏览器里用 LibreDWG（WebAssembly）解析。**纯多段线画的剖面可以直接用**；但如果截面是 **REGION / 3D 实体 / ACAD 代理对象**（ACIS 实体），LibreDWG 取不到边界，页面会提示「没有找到闭合轮廓」。

处理办法（30 秒）：

1. AutoCAD 打开 DWG
2. 选中要拉伸的截面，输入 `EXPLODE`（REGION 会炸成直线/圆弧）
3. `另存为` → 格式选 **DXF 2018**
4. 把 DXF 拖进本工具

## 目录

```
window-studio/
├─ web/                  # 构建产物，直接部署这个目录即可
│  ├─ index.html
│  ├─ style.css
│  ├─ bundle.js
│  ├─ libredwg.wasm      # DWG 解析（LibreDWG）
│  └─ samples/
├─ src/
│  ├─ main.js            # 三维场景 / 选中 / 交互 / 导出
│  ├─ members.js         # 构件模型（纯函数，可单测）
│  ├─ finish.js          # 材质预设 + 每个面该上什么色（纯函数，可单测）
│  ├─ geometry.js        # 拉伸几何 + T 型接点修复（水密网格）
│  └─ dxf.js             # DXF 轮廓提取、圆弧离散、空腔嵌套
├─ scripts/              # 示例生成、单测、几何校验、离线渲染
├─ build.mjs             # esbuild 打包
├─ server.mjs            # 本地调试服务器
├─ start-wsl.sh
└─ start-windows.bat
```

重新构建：

```bash
pnpm install
node build.mjs
```

自检：

```bash
node scripts/test-members.mjs    # 构件模型单测
node scripts/test-scene.mjs      # 多构件装配 / 包围盒 / 水密性
node scripts/check-dom.mjs       # 页面 id / 选择器契约检查
node scripts/test-finish.mjs     # 材质预设与上色规则（哪个面什么色）
node debug/probe-two-tone.mjs    # 在真实样例资产上量：横截面 / 立面各多少面积
node scripts/test-model.mjs      # 体积与水密性校验（导出 debug/mesh.json）
node scripts/render-mesh.py      # 离线渲染一张预览图（需 Pillow）
```

几何约定（`src/geometry.js`）：

- 截面以构件原点为中心，拉伸方向为本地 Z 轴，范围 `[-L/2, +L/2]`
- 构件 Object3D 带 `scale = 0.001`，场景单位是米
- 拉伸端面由 earcut 三角化，可能出现 T 型接点（长边穿过相邻三角形的顶点）；
  `makeConforming()` 会把这些顶点插入长边，得到**边流形（水密）**网格，
  这样导出的 STL/GLB 能被严格的 CAD/切片软件接受，且面积与体积保持不变。

## 文档

| 文档 | 内容 |
| --- | --- |
| [STATUS.md](STATUS.md) | **版本口径、功能进度、已知限制、下一步** |
| [DEVELOPMENT.md](DEVELOPMENT.md) | 开发环境、构建与测试命令、常见坑 |
| [CONTRIBUTING.md](CONTRIBUTING.md) | 协作与提交规矩、CI |
| [cad-plugin/功能清单.md](cad-plugin/功能清单.md) | 产品规格（不变式、A/B/C/D 编号） |
| [cad-plugin/README.md](cad-plugin/README.md) | 插件详细设计（构件模型、坐标系、上色、API 坑） |
| [cad-plugin/数字资产格式.md](cad-plugin/数字资产格式.md) | `.wsasset.json` 字段说明 |

## 已知限制 / 下一步

- **REGION/ACIS 截面**需要先在 CAD 里炸开（见上）。
- 目前是单根型材。下一步做**型材库 + 参数化整窗**：宽 W、高 H、框宽、扇宽、中梃位置可调，45° 拼角，玻璃自动填充。
- DWG 解析用 LibreDWG（GPL-3.0）。自用/内部工具没问题；如果要闭源商业化发布，需要换成 ODA File Converter 或购买 ODA 授权。
