// WindowStudio 插件 · CAD 侧面板原型（初版草案 · 不接进插件）
// ---------------------------------------------------------------------------
// 目的：把「面板怎么建、参数怎么收、怎么进内核、怎么设视觉样式、怎么抓图」这一套，
//       用**能编译、且有一半能离线跑**的代码钉住。它只新增本文件（放 tests\ 下），
//       不改 src\ 下任何文件，不动 build.cmd，不动 PackageContents.xml。
//
// 编译（与 build.cmd 同一套 Roslyn csc，WinForms 无需额外 /r: —— csc.rsp 自带）：
//   csc.exe /nologo /target:exe /langversion:latest /codepage:65001 /preferreduilang:en-US
//           /out:tests\ui-prototype\out\PanelDraft.exe
//           /r:<acad>\acmgd.dll /r:<acad>\acdbmgd.dll /r:<acad>\accoremgd.dll
//           /r:build\WindowStudio.dll
//           tests\ui-prototype\PanelDraft.cs
//
// 运行：
//   PanelDraft.exe --selftest --acad <acadDir> --out tests\out\PanelDraft.txt
//                    ← 离线：不开 AutoCAD。只跑「纯内核绑定」那一半（数据/分类/算料/JSON）。
//   PanelDraft.exe --ui
//                    ← 需在 AutoCAD 进程内（NETLOAD 后执行 WS_PANEL / WS_PANEL_APPLY）。
//                    AutoCAD 外调用只会打印一句提示，不抛异常。
//
// 三条设计原则（对齐 功能清单.md 的「内核纪律」）：
//   1. 面板不重算几何，只收集参数 + 显示结果；几何一律走内核（WindowStudio.Core/*）
//      与既有命令。面板是第二个前端，不是第二套逻辑。
//   2. 面板不自己发明调用路径：能复用的走「请求对象 + 握手命令」（见 PanelBus），
//      原生动作（VSCURRENT / ZOOM / MOVE / 3DROTATE）直接 SendStringToExecute。
//   3. 每个面板动作都要能在命令行复现 —— 面板只是把已经能用的命令用人话组织起来。
//
// 反射查实过的 API（写进代码前都在 tests\out\UiProbe.txt / ViewProbe*.txt 里核过）：
//   Autodesk.AutoCAD.Windows.PaletteSet
//     CTOR PaletteSet(String name)/ (String, Guid) / (String, String cmd, Guid)
//     Palette Add(String name, System.Windows.Forms.Control control)
//     Palette AddVisual(String name, System.Windows.Media.Visual, Boolean)   ← WPF 路线
//     Boolean Visible {get;set;} / DockSides Dock {get;set;} / Void Activate(Int32)
//   enum Autodesk.AutoCAD.Windows.DockSides { None=0, Left=4096, Top=8192, Right=16384, Bottom=32768 }
//   Autodesk.AutoCAD.ApplicationServices.DocumentExtension
//     [static] Bitmap CapturePreviewImage(Document doc, UInt32 width, UInt32 height)   ← 抓图真名
//   Document.SendStringToExecute(String command, Boolean activate, Boolean wrapUpInactiveDoc, Boolean echoCommand)
//   WindowStudio.Core.* 全部 public（Classify / Materials / Report / AssetJson / MemberModel / AssetModel）
//   WindowStudio.Cad.MemberStore.Read/Write/AssetPath/TryLoadAsset/EnsureDefinition/BuildSplitDefinitions
//
// 还没查实的（本文件刻意不碰，留给下一轮探针）：
//   · PaletteSet.MinimumSize/Location/DeviceIndependent* 的类型归属（System.Drawing.Size/Point 还是
//     Autodesk.AutoCAD.Windows 自己的同名类型）—— 所以下面不设尺寸，只用 Dock + Add。
//   · PaletteSetStateEventHandler / PalettePersistEventHandler 的**参数列表**（事件名与 delegate
//     类型名已查到，参数没查到）—— 所以下面不挂事件，只留 TODO。
//   · PaletteSetStyles 的成员名 —— 所以不设 Style（用默认值）。

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.Windows;

using WindowStudio.Core;
using WindowStudio.Cad;      // MemberStore（读构件参数 / 取资产）

// AutoCAD 的 Application 和 WinForms 的 Application 同名：显式给 AutoCAD 的那个起别名。
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcDocument = Autodesk.AutoCAD.ApplicationServices.Document;

namespace WindowStudio.PanelDraft
{
    // =======================================================================
    // 1. 纯内核绑定层（离线可跑、可断言）——面板上每一行字都出自这里
    // =======================================================================
    internal static class PanelData
    {
        /// <summary>资产库列表行（mockup 的「资产库」列表）。</summary>
        public static string AssetRow(AssetDef a)
        {
            if (a == null) return "(无资产)";
            string extra = (a.RecordOnlyCount() > 0) ? " / 仅记录 " + a.RecordOnlyCount() : "";
            return a.Code + "  " + a.Name
                 + "  [" + a.Parts.Count + " 部件 / " + a.Classes.Count + " 类" + extra + "]"
                 + "  默认 " + Report.Fmt(a.DefaultLength, 0) + " mm";
        }

        /// <summary>分类属性表（功能清单 A3）——每行一个分类，颜色显示的是**最终生效值**。</summary>
        public static List<string> ClassRows(AssetDef a)
        {
            List<string> rows = new List<string>();
            if (a == null) return rows;
            for (int i = 0; i < a.Classes.Count; i++)
            {
                ClassProp c = a.Classes[i];
                rows.Add(Report.Pad(c.Code, 10) + Report.Pad(c.Name, 24) + Report.Pad(c.Material, 8)
                       + "立面 " + PanelData.ColorOf(a, c.Code, false)
                       + "  截面 " + PanelData.ColorOf(a, c.Code, true)
                       + "  切角 " + (c.ParticipatesCut ? "是" : "否")
                       + "  出实体 " + (c.GeneratesSolid ? "是" : "否")
                       + "  " + Report.Fmt(c.PricePerKg, 1) + " 元/kg");
            }
            return rows;
        }

        /// <summary>一个分类最终该用什么颜色（资产里存的 > 材料表默认）。面板色块用它。</summary>
        public static string ColorOf(AssetDef a, string classCode, bool section)
        {
            ClassProp c = (a == null) ? null : a.FindClass(classCode);
            if (c == null) return section ? "#808080" : "#A0A0A0";
            return Materials.Appearance(c.Material, section ? c.SectionColor : c.FaceColor, section);
        }

        /// <summary>分类建议（功能清单 A2）：图层 → 候选分类码。</summary>
        public static List<string> GuessRows(List<string> layers)
        {
            List<string> rows = new List<string>();
            List<KeyValuePair<string, string>> t = Classify.GuessTable(layers);
            for (int i = 0; i < t.Count; i++)
                rows.Add(Report.Pad(t[i].Key, 26) + "→ " + Report.Pad(t[i].Value, 12)
                       + Classify.TypeName(Classify.LayerType(t[i].Key)));
            return rows;
        }

        /// <summary>加工页「预期结果」——面板最该显示的三块（不变式 / 算料 / 逐项校验）。</summary>
        public static List<string> ExpectRows(AssetDef a, MemberInst m, double clearanceMm, out bool allOk)
        {
            allOk = true;
            List<string> rows = new List<string>();
            if (a == null) { rows.Add("(无资产)"); return rows; }

            double len = (m == null || m.Length <= 0) ? a.DefaultLength : m.Length;

            rows.Add("XY 投影：段数 " + a.ProjectedSegments
                   + "，净面积 " + Report.Fmt(a.ProjectedArea, 1) + " mm²（任何 Z 向加工都不该改变它）");
            rows.Add("米重 " + Report.Fmt(Report.WeightPerMetre(a), 3) + " kg/m"
                   + "；整根 " + Report.Fmt(Report.TotalWeight(a, len), 3) + " kg"
                   + "；成本 " + Report.Fmt(Report.CostPerMetre(a), 2) + " 元/m");

            if (m != null)
            {
                rows.Add("左端 " + Report.ModeLabel(m.Left.Mode) + "，右端 " + Report.ModeLabel(m.Right.Mode));
                List<string> rep = Report.MemberReport(a, m, clearanceMm);
                if (rep != null) rows.AddRange(rep);
                allOk = Report.AllOk(a, m, clearanceMm);
            }
            rows.Add(allOk ? "不变式：全部通过" : "不变式：有项目未通过（见上）");
            return rows;
        }

        /// <summary>只切铝材时，这一刀会切到哪些部件（Report.CutTargets）。</summary>
        public static string CutTargetsText(AssetDef a, CutSpec cut)
        {
            if (a == null || cut == null) return "(无)";
            List<PartRef> targets = Report.CutTargets(a, cut);
            int n = (targets == null) ? 0 : targets.Count;
            return n + " / " + a.Parts.Count + " 个部件会被这一刀削到";
        }
    }

    // =======================================================================
    // 2. 与内核的握手通道（面板 → 命令）
    // =======================================================================
    // 为什么不是「面板直接调内核」：核心里真正的几何入口现在是**命令方法**
    //   （AssetCommands.WsAsset / MemberCommands.WsCut …），它们的参数来自命令行提示
    //   （PromptDoubleOptions / GetPoint 的 DrawJig），面板喂不进去；而且改图纸必须在
    //   「文档上下文 + 文档锁」里做，命令方法天然满足，WinForms 面板事件不保证。
    // 于是：面板只写一个请求对象，再让一条内部命令去读它。
    //   面板：[收集参数] → PanelBus.PendingXxx = ... → SendStringToExecute("WS_PANEL_APPLY ")
    //   命令：读 PanelBus.PendingXxx → 起事务 → 调内核 → Commit → 写命令行回报
    // 这条路的好处：参数校验、报错、文档锁、撤销（UNDO）全部复用现有命令那套。
    internal static class PanelBus
    {
        public static AssetDef PendingAsset;     // 资产页 / 构件页
        public static MemberInst PendingMember;  // 构件页「应用」/ 加工页「应用」
        public static CutSpec PendingCut;        // 加工页
        public static string Job = "";           // 只用于日志与回报

        public static void Clear()
        {
            PendingAsset = null; PendingMember = null; PendingCut = null; Job = "";
        }
    }

    /// <summary>面板专用命令：面板的「应用」落点。真实现时把 MemberStore.EnsureDefinition 那套调用搬进来。</summary>
    public class PanelCommands
    {
        [CommandMethod("WS_PANEL_APPLY")]
        public void WsPanelApply()
        {
            AcDocument doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            MemberInst m = PanelBus.PendingMember;
            if (m == null) { ed.WriteMessage("\n[面板] 没有待应用的参数（先在面板里点「应用」）。\n"); return; }

            try
            {
                // 面板事件不保证在命令上下文里 → 文档锁是必须的（漏了会 eLockViolation）。
                using (doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    // TODO(接缝 · 需要新增 src\Cad\PanelService.cs)：
                    //   AssetDef a = MemberStore.TryLoadAsset(doc, m.AssetCode, out a2, out err) ...
                    //   MemberParams p = ...（长度/切角 → MemberParams.ToSpec）
                    //   ObjectId defId = MemberStore.EnsureDefinition(doc.Database, tr, a, p, warns);
                    //   ...建/移动块参照、写 XData，最后 tr.Commit()
                    ed.WriteMessage("\n[面板] 收到参数：" + m.AssetCode
                                  + "  L=" + Report.Fmt(m.Length, 1) + " mm  左端 "
                                  + Report.ModeLabel(m.Left.Mode) + "  右端 " + Report.ModeLabel(m.Right.Mode)
                                  + "（几何接入待 PanelService）\n");
                    tr.Commit();
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\n[面板] 应用失败：" + ex.GetType().Name + "：" + ex.Message + "\n");
            }
            finally { PanelBus.Clear(); }
        }
    }

    // =======================================================================
    // 3. 视角 / 视觉样式 / 抓图（把 ViewCommands 里已经跑通的那套搬出来给面板用）
    // =======================================================================
    internal static class ViewService
    {
        public const string Iso = "Iso";
        public const string End = "End";
        public const string Top = "Top";
        public const string Side = "Side";

        /// <summary>
        /// 切视角。逻辑与 src\Cad\ViewCommands.cs 的 WsViewCore 一致（那边是用
        /// 命令行的关键字选的视角，这边是面板按钮直接给）。v2 建议把这段整体提到
        /// src\Cad\ViewService.cs 的 public 助手里，命令与面板共用一份相机代码。
        /// </summary>
        public static void ApplyView(AcDocument doc, string kind, ObjectId[] ids)
        {
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            if (!InModelSpace())
            {
                ed.WriteMessage("\n[面板] 当前在图纸空间，三维视角请先回模型空间。\n");
                return;
            }

            Vector3d ux = Vector3d.XAxis, uy = Vector3d.YAxis, n = Vector3d.ZAxis;
            bool viewed = false;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                try
                {
                    if (ids != null && ids.Length > 0) TryGetFrame(tr, ids, out ux, out uy, out n);

                    Extents3d box = new Extents3d();
                    bool have = false;
                    if (ids != null && ids.Length > 0) have = UnionExtents(tr, ids, out box);
                    if (!have)
                    {
                        try { box = new Extents3d(db.Extmin, db.Extmax); have = true; }
                        catch { have = false; }
                        if (!have) box = new Extents3d(new Point3d(-1000, -1000, 0), new Point3d(1000, 1000, 0));
                    }

                    Point3d center = new Point3d(
                        (box.MinPoint.X + box.MaxPoint.X) / 2.0,
                        (box.MinPoint.Y + box.MaxPoint.Y) / 2.0,
                        (box.MinPoint.Z + box.MaxPoint.Z) / 2.0);

                    double dx = box.MaxPoint.X - box.MinPoint.X;
                    double dy = box.MaxPoint.Y - box.MinPoint.Y;
                    double dz = box.MaxPoint.Z - box.MinPoint.Z;
                    double span = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (span < 1e-6) span = 100.0;

                    Vector3d dir, up;
                    FrameFor(kind, ux, uy, n, out dir, out up);

                    using (ViewTableRecord vtr = (ViewTableRecord)ed.GetCurrentView())
                    {
                        double aspect = (vtr.Height > 1e-6) ? (vtr.Width / vtr.Height) : 1.6;
                        vtr.ViewDirection = dir;
                        vtr.Target = center;
                        vtr.Height = span * 1.3;          // 留 30% 余量
                        vtr.Width = vtr.Height * aspect;
                        ed.SetCurrentView(vtr);
                    }

                    // 平行投影：量尺寸不被近大远小误导。
                    try { AcApp.SetSystemVariable("PERSPECTIVE", 0); } catch { }

                    tr.Commit();
                    viewed = true;
                }
                catch (System.Exception ex)
                {
                    try { tr.Abort(); } catch { }
                    ed.WriteMessage("\n[面板] 切视角失败：" + ex.Message + "\n");
                }
            }

            if (!viewed) return;
            SetShaded(ed);      // 必须在事务关掉之后再发命令：事务开着发命令会 eInvalidContext
            ed.WriteMessage("\n[面板] 视角：" + ViewName(kind) + "。");
        }

        /// <summary>
        /// 切到真实着色。
        ///
        /// 关键坑：VSCURRENT 的**值**是本地化的视觉样式名（中文版是「真实」），
        /// 所以 SetSystemVariable("VSCURRENT", "Realistic") 在中文版上不一定认。
        /// 走命令 `_.VSCURRENT` + `_Realistic`，下划线前缀让选项恒为英文，任何语言版本都能用；
        /// SetSystemVariable 只当兜底。
        /// </summary>
        public static void SetShaded(Editor ed)
        {
            bool ok = false;
            try { ed.Command("_.VSCURRENT", "_Realistic"); ok = true; } catch { }
            if (!ok) { try { AcApp.SetSystemVariable("VSCURRENT", "Realistic"); ok = true; } catch { } }
            if (!ok)
            {
                try { AcApp.SetSystemVariable("VSCURRENT", "真实"); }
                catch (System.Exception ex) { ed.WriteMessage("\n[面板] 着色没切成功：" + ex.Message); }
            }
            // 「真实」默认不画边线；正对一个大面看时屏幕上就一块平涂色（看着像"全白"）。
            try { AcApp.SetSystemVariable("VSEDGES", 2); } catch { }
        }

        /// <summary>
        /// 抓当前视图成 PNG。
        /// 真名（离线反射查实，acmgd.dll）：
        ///   Autodesk.AutoCAD.ApplicationServices.DocumentExtension
        ///     [static] Bitmap CapturePreviewImage(Document doc, UInt32 width, UInt32 height)
        /// 注意它是**文档级抓图**（与 Windows 预览图同源的抓取），不是任意分辨率的离屏渲染；
        /// 要出大图/带材质效果，兜底走原生命令：`_.RENDER` + `_.SAVEIMG`（见 PanelUi 的「出图」）。
        /// </summary>
        public static string CapturePng(AcDocument doc, int width, int height, string path)
        {
            if (doc == null) return "没有活动文档";
            try
            {
                Bitmap bmp = Autodesk.AutoCAD.ApplicationServices.DocumentExtension.CapturePreviewImage(
                    doc, (uint)width, (uint)height);
                if (bmp == null) return "抓图返回 null";
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                bmp.Save(path, ImageFormat.Png);
                bmp.Dispose();
                return "已保存 " + path + "（" + width + "×" + height + "）";
            }
            catch (System.Exception ex)
            {
                return "抓图失败：" + ex.GetType().Name + "：" + ex.Message;
            }
        }

        // ---------------------------------------------------------------- 内部

        static bool InModelSpace()
        {
            try { return Convert.ToInt16(AcApp.GetSystemVariable("TILEMODE")) == 1; }
            catch { return true; }
        }

        static void TryGetFrame(Transaction tr, ObjectId[] ids, out Vector3d ux, out Vector3d uy, out Vector3d n)
        {
            ux = Vector3d.XAxis; uy = Vector3d.YAxis; n = Vector3d.ZAxis;
            for (int i = 0; i < ids.Length; i++)
            {
                try
                {
                    Entity e = tr.GetObject(ids[i], OpenMode.ForRead) as Entity;
                    if (e == null) continue;
                    MemberParams p = MemberStore.Read(e);
                    if (p == null) continue;
                    BlockReference br = e as BlockReference;
                    if (br == null) continue;

                    // 用 BlockTransform 的三根轴（带构件自己的滚转角），不要用 Normal 临时凑 u/v：
                    // 用户 3DROTATE 摆过角度后，两者差一个转角，端面视角里截面会歪着躺。
                    CoordinateSystem3d cs = br.BlockTransform.CoordinateSystem3d;
                    ux = cs.Xaxis.GetNormal();
                    uy = cs.Yaxis.GetNormal();
                    n = cs.Zaxis.GetNormal();
                    return;
                }
                catch { }
            }
        }

        static bool UnionExtents(Transaction tr, ObjectId[] ids, out Extents3d box)
        {
            box = new Extents3d();
            bool have = false;
            for (int i = 0; i < ids.Length; i++)
            {
                try
                {
                    Entity e = tr.GetObject(ids[i], OpenMode.ForRead) as Entity;
                    if (e == null) continue;
                    Extents3d eb = e.GeometricExtents;
                    if (!have) { box = eb; have = true; } else { box.AddExtents(eb); }
                }
                catch { }
            }
            return have;
        }

        static void FrameFor(string kind, Vector3d ux, Vector3d uy, Vector3d n, out Vector3d dir, out Vector3d up)
        {
            if (kind == End) { dir = n; up = uy; return; }          // 正对截面：和 2D 剖面同向，可对着比
            if (kind == Top) { dir = uy; up = n; return; }          // 看长边立面，斜切角最清楚
            if (kind == Side) { dir = ux; up = n; return; }

            Vector3d v = new Vector3d(ux.X - uy.X + n.X, ux.Y - uy.Y + n.Y, ux.Z - uy.Z + n.Z);
            try { dir = v.GetNormal(); } catch { dir = new Vector3d(1, -1, 1).GetNormal(); }
            up = n;
        }

        static string ViewName(string kind)
        {
            if (kind == End) return "端面（正对截面）";
            if (kind == Top) return "顶视（看长边立面）";
            if (kind == Side) return "侧视";
            return "东南轴测";
        }
    }

    // =======================================================================
    // 4. 面板本体：PaletteSet + WinForms 5 个页签（对照 design\panel-mockup.png 的 B 方案）
    // =======================================================================
    internal static class PanelUi
    {
        static PaletteSet ps;
        static AssetDef current;                 // 当前资产（真实现里由 MemberStore.TryLoadAsset 拿）

        static ListBox lstAssets;
        static ComboBox cboAsset, cboLeft, cboRight, cboBase;
        static NumericUpDown numLen, numAngle, numDepth;
        static CheckBox chkAluOnly;
        static DataGridView gridClasses;
        static TextBox txtExpect, txtStatus;
        static TextBox txtX, txtY, txtZ, txtRot;

        /// <summary>面板入口。AutoCAD 外调用会抛（调用方自己兜住）。</summary>
        public static void Show()
        {
            if (ps == null) ps = Build();
            ps.Visible = true;
            try { ps.Activate(0); } catch { }
            RefreshAll();
        }

        public static void Hide() { if (ps != null) ps.Visible = false; }

        public static void Toggle()
        {
            if (ps != null && ps.Visible) Hide(); else Show();
        }

        static PaletteSet Build()
        {
            // CTOR 三个重载都查实了：(String) / (String, Guid) / (String, String cmd, Guid)。
            // 给 toolID 的好处：AutoCAD 按 Guid 记住面板的停靠位置/浮动尺寸，跨会话恢复。
            PaletteSet p = new PaletteSet("WindowStudio 门窗型材",
                                          new Guid("7C4B0E64-6E1B-4B7B-9C1E-2F1A3D5B7C9E"));
            p.Dock = DockSides.Right;

            // TODO(下一轮探针)：设 Style（PaletteSetStyles 成员名没查到）、挂 StateChanged /
            // Load / Save（PaletteSetStateEventHandler / PalettePersistEventHandler 的参数列表没查到）。
            // 设尺寸同理待查：MinimumSize/Location 的类型归属还不确定。

            p.Add("资产 · 构件 · 加工 · 外观 · 位姿", BuildTabs());   // Add(String, Control) : Palette
            return p;
        }

        static Control BuildTabs()
        {
            TabControl tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;
            tabs.TabPages.Add(TabAsset());
            tabs.TabPages.Add(TabMember());
            tabs.TabPages.Add(TabCut());
            tabs.TabPages.Add(TabLook());
            tabs.TabPages.Add(TabPose());
            return tabs;
        }

        // ---------------------------------------------------------------- 页签 1：资产库
        static TabPage TabAsset()
        {
            TabPage t = new TabPage("资产");
            FlowLayoutPanel f = NewFlow(t);

            lstAssets = new ListBox();
            lstAssets.Width = 340; lstAssets.Height = 130;
            f.Controls.Add(Lbl("资产库（本图纸已导出的资产）"));
            f.Controls.Add(lstAssets);

            Button bGrab = Btn("① 从图纸取剖面（WS_ASSET）", delegate { Run("WS_ASSET"); });
            Button bImport = Btn("② 载入资产 JSON", delegate { ImportAsset(); });
            Button bExport = Btn("③ 导出资产 JSON", delegate { ExportAsset(); });
            f.Controls.Add(bGrab); f.Controls.Add(bImport); f.Controls.Add(bExport);

            f.Controls.Add(Lbl("分类属性（A3）· 双击色块改颜色"));
            gridClasses = new DataGridView();
            gridClasses.Width = 340; gridClasses.Height = 200; gridClasses.ReadOnly = true;
            gridClasses.AllowUserToAddRows = false; gridClasses.RowHeadersVisible = false;
            gridClasses.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            gridClasses.Columns.Add("code", "分类");
            gridClasses.Columns.Add("name", "名称");
            gridClasses.Columns.Add("mat", "材料");
            gridClasses.Columns.Add("face", "立面");
            gridClasses.Columns.Add("sect", "截面");
            gridClasses.Columns.Add("cut", "切角");
            gridClasses.Columns.Add("solid", "出实体");
            gridClasses.CellDoubleClick += GridCellDoubleClick;
            f.Controls.Add(gridClasses);

            t.Controls.Add(f);
            return t;
        }

        // ---------------------------------------------------------------- 页签 2：构件
        static TabPage TabMember()
        {
            TabPage t = new TabPage("构件");
            FlowLayoutPanel f = NewFlow(t);

            f.Controls.Add(Lbl("当前构件"));
            cboAsset = new ComboBox();
            cboAsset.Width = 340; cboAsset.DropDownStyle = ComboBoxStyle.DropDownList;
            f.Controls.Add(cboAsset);

            f.Controls.Add(Lbl("长度 L（mm）"));
            numLen = new NumericUpDown();
            numLen.Width = 140; numLen.Minimum = 0; numLen.Maximum = 60000; numLen.Value = 1500;
            numLen.DecimalPlaces = 1; numLen.Increment = 5;
            f.Controls.Add(numLen);

            Button bApply = Btn("应用（写入构件）", delegate
            {
                MemberInst m = BuildMember();
                PanelBus.PendingMember = m; PanelBus.PendingAsset = current;
                PanelBus.Job = "构件应用";
                Run("WS_PANEL_APPLY");
            });
            Button bReport = Btn("构件清单（WS_INFO）", delegate { Run("WS_INFO"); });
            Button bReload = Btn("重算（换块定义）", delegate { Run("WS_RELOAD"); });
            f.Controls.Add(bApply); f.Controls.Add(bReport); f.Controls.Add(bReload);

            f.Controls.Add(Lbl("说明：改长度 = 换一个块定义名 + 按锚定端挪插入点；"));
            f.Controls.Add(Lbl("朝向和位置一个字都不用动（见 MemberStore.EnsureDefinition）。"));
            t.Controls.Add(f);
            return t;
        }

        // ---------------------------------------------------------------- 页签 3：加工
        static TabPage TabCut()
        {
            TabPage t = new TabPage("加工");
            FlowLayoutPanel f = NewFlow(t);

            f.Controls.Add(Lbl("加工方式（两端各选一个）"));
            cboLeft = Combo(new string[] { "无", "角度切角", "平面切角", "形状切角", "四边形窗口" }, 160);
            cboRight = Combo(new string[] { "无", "角度切角", "平面切角", "形状切角", "四边形窗口" }, 160);
            f.Controls.Add(cboLeft); f.Controls.Add(cboRight);

            f.Controls.Add(Lbl("角度（°））"));
            numAngle = Num(0, 90, 45, 0.5, 90);
            f.Controls.Add(numAngle);

            f.Controls.Add(Lbl("切深（mm）"));
            numDepth = Num(0, 5000, 12, 1, 90);
            f.Controls.Add(numDepth);

            f.Controls.Add(Lbl("基准边"));
            cboBase = Combo(new string[] { "自动（最近边）", "选一条边", "剖面最下边", "剖面最左边" }, 200);
            f.Controls.Add(cboBase);

            chkAluOnly = new CheckBox();
            chkAluOnly.Text = "只切铝材（按分类表的「参与切角」）"; chkAluOnly.Checked = true;
            chkAluOnly.AutoSize = true;
            f.Controls.Add(chkAluOnly);

            Button bPreview = Btn("预览（只算不变式，不动图纸）", delegate { RefreshExpect(); });
            Button bApply = Btn("应用（WS_CUT）", delegate
            {
                PanelBus.PendingCut = CutFromUi();
                PanelBus.PendingMember = BuildMember();
                PanelBus.Job = "加工应用";
                Run("WS_PANEL_APPLY");
            });
            f.Controls.Add(bPreview); f.Controls.Add(bApply);

            f.Controls.Add(Lbl("预期结果"));
            txtExpect = new TextBox();
            txtExpect.Multiline = true; txtExpect.ReadOnly = true;
            txtExpect.ScrollBars = ScrollBars.Vertical;
            txtExpect.Width = 340; txtExpect.Height = 170;
            f.Controls.Add(txtExpect);

            f.Controls.Add(Lbl("中切（看剖面）仍走既有命令 WS_CUT 的切片模式："));
            f.Controls.Add(Lbl("两个点定铰边 → 拖角度 → 两个半空间布尔，两段都留着。"));
            t.Controls.Add(f);
            return t;
        }

        // ---------------------------------------------------------------- 页签 4：外观
        static TabPage TabLook()
        {
            TabPage t = new TabPage("外观");
            FlowLayoutPanel f = NewFlow(t);

            f.Controls.Add(Lbl("按分类给面上色（立面 / 截面两色）"));
            f.Controls.Add(Lbl("颜色优先级：资产里存的 > 材料物性表默认值。"));
            f.Controls.Add(Lbl("铝默认 立面 #75757F / 截面 #E9ECEF（与 web 端 src/finish.js 一致）"));

            Button bView = Btn("真实着色（VSCURRENT=_Realistic）", delegate
            {
                AcDocument doc = AcApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                ViewService.SetShaded(doc.Editor);
            });
            Button bEdges = Btn("打开边线（VSEDGES=2）", delegate { SetSysVar("VSEDGES", 2); });
            Button bPersp = Btn("透视开关（PERSPECTIVE）", delegate { Run("_VPOINT"); });
            f.Controls.Add(bView); f.Controls.Add(bEdges); f.Controls.Add(bPersp);

            f.Controls.Add(Lbl("说明：v1 只用 **面级颜色**（Solid3d.SetSubentityColor），"));
            f.Controls.Add(Lbl("不建 Material 材质对象 —— 颜色是唯一能和 web 端对齐的表现。"));
            t.Controls.Add(f);
            return t;
        }

        // ---------------------------------------------------------------- 页签 5：位姿 / 视角 / 出图
        static TabPage TabPose()
        {
            TabPage t = new TabPage("位姿");
            FlowLayoutPanel f = NewFlow(t);

            f.Controls.Add(Lbl("位姿（建议全部走 CAD 原生，不做 XY 缩放）"));
            txtX = Inp("0"); txtY = Inp("0"); txtZ = Inp("0"); txtRot = Inp("0");
            f.Controls.Add(Lbl("X / Y / Z（mm）")); f.Controls.Add(txtX); f.Controls.Add(txtY); f.Controls.Add(txtZ);
            f.Controls.Add(Lbl("绕 Z 旋转（°）")); f.Controls.Add(txtRot);
            f.Controls.Add(Lbl("移动/旋转/端点捕获请用原生 MOVE · 3DROTATE · 对象捕捉（C 组）"));

            f.Controls.Add(Lbl("视角（与 WS_VIEW 同一套相机代码）"));
            f.Controls.Add(Btn("轴测", delegate { ApplyView(ViewService.Iso); }));
            f.Controls.Add(Btn("端面看截面", delegate { ApplyView(ViewService.End); }));
            f.Controls.Add(Btn("顶视", delegate { ApplyView(ViewService.Top); }));
            f.Controls.Add(Btn("侧视", delegate { ApplyView(ViewService.Side); }));

            f.Controls.Add(Lbl("出图"));
            f.Controls.Add(Btn("抓当前视图 → PNG", delegate { Shoot(); }));
            f.Controls.Add(Btn("原生渲染出图（_.RENDER + _.SAVEIMG）", delegate { Run("_.RENDER"); }));

            txtStatus = new TextBox();
            txtStatus.ReadOnly = true; txtStatus.Multiline = true;
            txtStatus.Width = 340; txtStatus.Height = 70;
            txtStatus.ScrollBars = ScrollBars.Vertical;
            f.Controls.Add(txtStatus);

            t.Controls.Add(f);
            return t;
        }

        // ---------------------------------------------------------------- 刷新与动作

        static void RefreshAll()
        {
            RefreshAssetList();
            RefreshClassGrid();
            RefreshExpect();
        }

        static void RefreshAssetList()
        {
            if (lstAssets == null) return;
            lstAssets.Items.Clear();
            if (current != null) lstAssets.Items.Add(PanelData.AssetRow(current));
            if (cboAsset != null)
            {
                cboAsset.Items.Clear();
                if (current != null) cboAsset.Items.Add(current.Code + " · " + current.Name);
                if (cboAsset.Items.Count > 0) cboAsset.SelectedIndex = 0;
            }
            SetStatus(current == null ? "当前没有资产（先取剖面或载入 JSON）" : "当前资产：" + current.Code);
        }

        static void RefreshClassGrid()
        {
            if (gridClasses == null) return;
            gridClasses.Rows.Clear();
            if (current == null) return;
            for (int i = 0; i < current.Classes.Count; i++)
            {
                ClassProp c = current.Classes[i];
                string face = PanelData.ColorOf(current, c.Code, false);
                string sect = PanelData.ColorOf(current, c.Code, true);
                int r = gridClasses.Rows.Add(c.Code, c.Name, c.Material, face, sect,
                                             c.ParticipatesCut ? "是" : "否",
                                             c.GeneratesSolid ? "是" : "否");
                gridClasses.Rows[r].Cells[3].Style.BackColor = ToColor(face);
                gridClasses.Rows[r].Cells[4].Style.BackColor = ToColor(sect);
            }
        }

        static void RefreshExpect()
        {
            if (txtExpect == null) return;
            bool allOk;
            List<string> rows = PanelData.ExpectRows(current, BuildMember(), 1.0, out allOk);
            txtExpect.Lines = rows.ToArray();
            if (current != null)
                SetStatus("预期结果已刷新（" + PanelData.CutTargetsText(current, CutFromUi()) + "）");
        }

        static void GridCellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            if (e.ColumnIndex != 3 && e.ColumnIndex != 4) return;      // 只让立面/截面两列可改
            bool section = (e.ColumnIndex == 4);
            string code = Convert.ToString(gridClasses.Rows[e.RowIndex].Cells[0].Value);
            ClassProp c = (current == null) ? null : current.FindClass(code);
            if (c == null) return;

            // 注意坑：Autodesk.AutoCAD.Windows 里也有 ColorDialog/OpenFileDialog/SaveFileDialog
            //（同名的三个类型），同时 import 两个命名空间会 CS0104 歧义。这里显式写全名。
            using (System.Windows.Forms.ColorDialog dlg = new System.Windows.Forms.ColorDialog())
            {
                dlg.Color = ToColor(PanelData.ColorOf(current, code, section));
                if (dlg.ShowDialog() != DialogResult.OK) return;
                string hex = ColorHex.ToHex(dlg.Color.R, dlg.Color.G, dlg.Color.B);
                if (section) c.SectionColor = hex; else c.FaceColor = hex;
            }
            RefreshClassGrid();
            SetStatus("已改 " + code + (section ? " 截面" : " 立面") + " 颜色（点「导出资产」才会落盘）");
        }

        static void ImportAsset()
        {
            AcDocument doc = AcApp.DocumentManager.MdiActiveDocument;
            using (System.Windows.Forms.OpenFileDialog d = new System.Windows.Forms.OpenFileDialog())
            {
                d.Filter = "WindowStudio 资产 (*.wsasset.json)|*.wsasset.json|JSON (*.json)|*.json|所有文件|*";
                if (d.ShowDialog() != DialogResult.OK) return;
                try
                {
                    string text = File.ReadAllText(d.FileName, new UTF8Encoding(false));
                    AssetDef a = AssetJson.FromJson(text);
                    current = a;
                    RefreshAll();
                    SetStatus("已载入 " + d.FileName + "（" + a.Parts.Count + " 部件）");
                }
                catch (System.Exception ex) { SetStatus("载入失败：" + ex.Message); }
            }
            if (doc != null) { }   // 真实现里这里可顺手 MemberStore.Touch 一下当前文档
        }

        static void ExportAsset()
        {
            if (current == null) { SetStatus("没有资产可导出"); return; }
            using (System.Windows.Forms.SaveFileDialog d = new System.Windows.Forms.SaveFileDialog())
            {
                d.Filter = "WindowStudio 资产 (*.wsasset.json)|*.wsasset.json";
                d.FileName = (current.Code.Length > 0 ? current.Code : "asset") + ".wsasset.json";
                if (d.ShowDialog() != DialogResult.OK) return;
                try
                {
                    File.WriteAllText(d.FileName, AssetJson.ToJson(current), new UTF8Encoding(false));
                    SetStatus("已导出 " + d.FileName);
                }
                catch (System.Exception ex) { SetStatus("导出失败：" + ex.Message); }
            }
        }

        static void Shoot()
        {
            AcDocument doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) { SetStatus("没有活动文档"); return; }
            using (System.Windows.Forms.SaveFileDialog d = new System.Windows.Forms.SaveFileDialog())
            {
                d.Filter = "PNG 图片 (*.png)|*.png";
                d.FileName = "view-" + DateTime.Now.ToString("HHmmss") + ".png";
                if (d.ShowDialog() != DialogResult.OK) return;
                SetStatus(ViewService.CapturePng(doc, 480, 320, d.FileName));
            }
        }

        static void ApplyView(string kind)
        {
            AcDocument doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            ObjectId[] ids = null;
            try
            {
                PromptSelectionResult r = doc.Editor.SelectImplied();   // 有上一次选择集就直接用
                if (r.Status == PromptStatus.OK && r.Value != null) ids = r.Value.GetObjectIds();
            }
            catch { }
            ViewService.ApplyView(doc, kind, ids);
        }

        static MemberInst BuildMember()
        {
            MemberInst m = new MemberInst();
            m.AssetCode = (current == null) ? "" : current.Code;
            m.Length = (numLen == null) ? 1500 : Convert.ToDouble(numLen.Value);
            if (cboLeft != null) m.Left = CutFromUi(cboLeft.SelectedIndex);
            if (cboRight != null) m.Right = CutFromUi(cboRight.SelectedIndex);
            return m;
        }

        static CutSpec CutFromUi()
        {
            int idx = (cboLeft == null) ? 0 : cboLeft.SelectedIndex;
            return CutFromUi(idx);
        }

        static CutSpec CutFromUi(int idx)
        {
            CutMode mode = CutMode.None;
            if (idx == 1) mode = CutMode.Angle;
            else if (idx == 2) mode = CutMode.Plane;
            else if (idx == 3) mode = CutMode.Shape;
            else if (idx == 4) mode = CutMode.Quad;

            double angle = (numAngle == null) ? 45 : Convert.ToDouble(numAngle.Value);
            double depth = (numDepth == null) ? 12 : Convert.ToDouble(numDepth.Value);
            bool aluOnly = (chkAluOnly == null) || chkAluOnly.Checked;
            string edge = (cboBase == null) ? "" : Convert.ToString(cboBase.SelectedItem);

            // 用内核的工厂方法造参数 —— 面板不自己拼 CutSpec 的字段，避免和命令走两条路。
            CutSpec s = MemberParams.ToSpec(mode, angle, 0, 0, depth);
            s.RefEdge = edge;
            s.AluOnly = aluOnly;
            return s;
        }

        // ---------------------------------------------------------------- 小工具

        static void Run(string commandLine)
        {
            AcDocument doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) { SetStatus("没有活动文档"); return; }
            // 已查实：Document.SendStringToExecute(String command, Boolean activate,
            //   Boolean wrapUpInactiveDoc, Boolean echoCommand)
            // 尾随空格必须有：不带空格 AutoCAD 不会把它当完整命令提交。
            doc.SendStringToExecute(commandLine + " ", true, false, false);
        }

        static void SetSysVar(string name, object value)
        {
            try { AcApp.SetSystemVariable(name, value); SetStatus(name + " = " + value); }
            catch (System.Exception ex) { SetStatus(name + " 设置失败：" + ex.Message); }
        }

        static void SetStatus(string s)
        {
            if (txtStatus != null) txtStatus.Text = s;
            try
            {
                AcDocument doc = AcApp.DocumentManager.MdiActiveDocument;
                if (doc != null) doc.Editor.WriteMessage("\n[面板] " + s);
            }
            catch { }
        }

        static TabPage NewTabPage(string title, out FlowLayoutPanel flow)
        {
            TabPage t = new TabPage(title);
            FlowLayoutPanel f = new FlowLayoutPanel();
            f.Dock = DockStyle.Fill;
            f.FlowDirection = System.Windows.Forms.FlowDirection.TopDown;
            f.WrapContents = false;
            f.AutoScroll = true;
            t.Controls.Add(f);
            flow = f;
            return t;
        }
        static FlowLayoutPanel NewFlow(TabPage t) { FlowLayoutPanel f; NewTabPage(t.Text, out f); return f; }

        static Label Lbl(string text)
        {
            Label l = new Label();
            l.Text = text; l.AutoSize = true;
            return l;
        }

        static Button Btn(string text, EventHandler onClick)
        {
            Button b = new Button();
            b.Text = text; b.AutoSize = true; b.Click += onClick;
            return b;
        }

        static ComboBox Combo(string[] items, int width)
        {
            ComboBox c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.Width = width;
            for (int i = 0; i < items.Length; i++) c.Items.Add(items[i]);
            c.SelectedIndex = 0;
            return c;
        }

        static NumericUpDown Num(double min, double max, double val, double inc, int width)
        {
            NumericUpDown n = new NumericUpDown();
            n.Minimum = (decimal)min; n.Maximum = (decimal)max; n.Value = (decimal)val;
            n.Increment = (decimal)inc; n.DecimalPlaces = (inc < 1) ? 1 : 0;
            n.Width = width;
            return n;
        }

        static TextBox Inp(string text)
        {
            TextBox b = new TextBox();
            b.Text = text; b.Width = 90;
            return b;
        }

        static Color ToColor(string hex)
        {
            try { return ColorTranslator.FromHtml(hex); }
            catch { return Color.Gray; }
        }
    }

    // =======================================================================
    // 5. 面板命令（真集成时这段搬进 src\Cad\PanelCommands.cs，并在 PackageContents.xml 里加一条）
    // =======================================================================
    public class PanelEntry
    {
        [CommandMethod("WS_PANEL")]
        public void WsPanel()
        {
            try { PanelUi.Toggle(); }
            catch (System.Exception ex)
            {
                try
                {
                    AcDocument doc = AcApp.DocumentManager.MdiActiveDocument;
                    if (doc != null) doc.Editor.WriteMessage("\n[面板] 打开失败：" + ex.Message + "\n");
                }
                catch { }
            }
        }
    }

    // =======================================================================
    // 6. 自检（离线那一半）：把面板要显示的行真的算出来，落一份 txt
    // =======================================================================
    public static class Program
    {
        public static int Main(string[] args)
        {
            string mode = (args.Length > 0) ? args[0].ToLowerInvariant() : "";
            string acad = Arg(args, "--acad", @"D:\program\CAD_PROGREAM\AutoCAD 2020");
            string outTxt = Arg(args, "--out", Path.Combine(ExeDir(), "..", "..", "out", "PanelDraft.txt"));

            InstallResolver(acad);

            if (mode == "--selftest") return SelfTest(acad, outTxt);
            if (mode == "--ui")
            {
                Console.WriteLine("--ui 只能在 AutoCAD 进程内用：把本 exe 当成程序集 NETLOAD，");
                Console.WriteLine("然后执行 WS_PANEL（面板）与 WS_PANEL_APPLY（面板的落点命令）。");
                return 0;
            }

            Console.WriteLine("用法：");
            Console.WriteLine("  PanelDraft.exe --selftest --acad <acadDir> --out <outTxt>   离线自检（不开 AutoCAD）");
            Console.WriteLine("  PanelDraft.exe --ui                                       在 AutoCAD 内打开面板");
            return 2;
        }

        // ---------------------------------------------------------------- 自检
        static int SelfTest(string acad, string outTxt)
        {
            StringBuilder sb = new StringBuilder();
            int problems = 0;
            Trace("进入 SelfTest；acad=" + acad);

            Sec(sb, "PanelDraft · 离线自检（面板的纯内核绑定那一半）");
            Line(sb, "acadDir = " + acad);
            Line(sb, "exe     = " + Environment.GetCommandLineArgs()[0]);
            Line(sb, "目的：证明「面板上要显示的每一行」都能从 WindowStudio.Core（纯逻辑）算出来，");
            Line(sb, "      不需要 AutoCAD 在跑；顺带证明参考 build\\WindowStudio.dll 是可行的。");

            AssetDef a = null;
            try
            {
                Trace("① 调 SampleAsset()");
                a = SampleAsset();
                Trace("① SampleAsset 返回");
                Sec(sb, "① 资产库行（PanelData.AssetRow）");
                Line(sb, PanelData.AssetRow(a));
                Line(sb, "  SpanU/SpanV = " + Report.Fmt(a.SpanU, 1) + " / " + Report.Fmt(a.SpanV, 1)
                          + " mm，CutAxis = " + a.CutAxis + "（沿 U 削长度时 " + (a.CutAxis == 0) + "）");
            }
            catch (System.Exception ex) { problems++; Line(sb, "  ✗ 失败：" + Describe(ex)); }

            try
            {
                Trace("② ClassRows");
                Sec(sb, "② 分类属性表（A3）· 面板的表格每一行");
                List<string> rows = PanelData.ClassRows(a);
                for (int i = 0; i < rows.Count; i++) Line(sb, "  " + rows[i]);
                Line(sb, "  共 " + rows.Count + " 个分类（Classify.DefaultProps，材料默认值来自 Materials.Table）");
            }
            catch (System.Exception ex) { problems++; Line(sb, "  ✗ 失败：" + Describe(ex)); }

            try
            {
                Trace("③ GuessRows");
                Sec(sb, "③ 分类建议（A2）· 图层 → 候选码");
                List<string> layers = new List<string> { "W-ALU-85", "W-GASKET-85", "W-WOOL-85", "W-STEEL", "0" };
                List<string> rows = PanelData.GuessRows(layers);
                for (int i = 0; i < rows.Count; i++) Line(sb, "  " + rows[i]);
            }
            catch (System.Exception ex) { problems++; Line(sb, "  ✗ 失败：" + Describe(ex)); }

            MemberInst m = null;
            try
            {
                Trace("④ SampleMember + ExpectRows");
                m = SampleMember(a);
                Trace("④ SampleMember 返回");
                Sec(sb, "④ 加工页「预期结果」（PanelData.ExpectRows）");
                bool allOk;
                List<string> rows = PanelData.ExpectRows(a, m, 1.0, out allOk);
                for (int i = 0; i < rows.Count; i++) Line(sb, "  " + rows[i]);
                Line(sb, "  allOk = " + allOk);
                Line(sb, "  会被这一刀削到的部件：" + PanelData.CutTargetsText(a, m.Left));
            }
            catch (System.Exception ex) { problems++; Line(sb, "  ✗ 失败：" + Describe(ex)); }

            try
            {
                Trace("⑤ AssetReport");
                Sec(sb, "⑤ 资产报告（面板「校验/报告」按钮要显示的那段）");
                List<string> rep = Report.AssetReport(a);
                for (int i = 0; i < rep.Count; i++) Line(sb, "  " + rep[i]);
            }
            catch (System.Exception ex) { problems++; Line(sb, "  ✗ 失败：" + Describe(ex)); }

            try
            {
                Trace("⑥ 导出/载入");
                Sec(sb, "⑥ 导出 / 载入（面板的 JSON 往返）");
                string json = AssetJson.ToJson(a);
                Line(sb, "  ToJson 长度 = " + json.Length + " 字符，前 160：" + Head(json, 160));
                AssetDef back = AssetJson.FromJson(json);
                Line(sb, "  FromJson：Code=" + back.Code + "，部件 " + back.Parts.Count
                          + "，分类 " + back.Classes.Count
                          + "，米重 " + Report.Fmt(Report.WeightPerMetre(back), 3) + " kg/m");
                double w0 = Report.WeightPerMetre(a), w1 = Report.WeightPerMetre(back);
                Line(sb, "  往返一致：" + (Math.Abs(w0 - w1) < 1e-9 ? "是" : "否（" + w0 + " vs " + w1 + "）"));
            }
            catch (System.Exception ex) { problems++; Line(sb, "  ✗ 失败：" + Describe(ex)); }

            try
            {
                Trace("⑦ 颜色/材料");
                Sec(sb, "⑦ 面板控件的纯逻辑部分（不经 AutoCAD 的类型）");
                Line(sb, "  ColorHex：ToHex(117,117,127) = " + ColorHex.ToHex(117, 117, 127)
                          + "，Normalize(\"#75757f\") = " + ColorHex.Normalize("#75757f"));
                Line(sb, "  Materials.Appearance(\"铝\", \"\", section=false) = " + Materials.Appearance("铝", "", false));
                Line(sb, "  Materials.Appearance(\"铝\", \"\", section=true ) = " + Materials.Appearance("铝", "", true));
                Line(sb, "  旧色升级：Materials.UpgradeLegacy(\"铝\", \"#B8BEC6\") = " + Materials.UpgradeLegacy("铝", "#B8BEC6"));
            }
            catch (System.Exception ex) { problems++; Line(sb, "  ✗ 失败：" + Describe(ex)); }

            Sec(sb, "小结");
            Line(sb, problems == 0 ? "  全部通过 —— 面板的数据/算料/JSON 那一半可以离线验证。"
                                   : "  有 " + problems + " 段失败（见上）。");
            Line(sb, "  需要在 AutoCAD 里人工验证的：PaletteSet 建面板、视角按钮、抓图、原生命令兜底。");

            string text = sb.ToString();
            Console.WriteLine(text);
            try
            {
                string dir = Path.GetDirectoryName(outTxt);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(outTxt, text, new UTF8Encoding(false));
                Console.WriteLine("SAVED " + outTxt);
            }
            catch (System.Exception ex) { Console.WriteLine("保存失败：" + ex.Message); return 3; }
            return (problems == 0) ? 0 : 1;
        }

        // ---------------------------------------------------------------- 样例数据（用内核自己的默认值，不自造分类）
        static AssetDef SampleAsset()
        {
            AssetDef a = new AssetDef();
            a.Code = "85-MEN-XIAKAN";
            a.Series = "领航 85";
            a.Name = "85门下槛";
            a.DefaultLength = 1500;
            a.SpanU = 85.0;
            a.SpanV = 44.0;
            a.OriginU = 0; a.OriginV = 0;
            a.NormalX = 0; a.NormalY = 0; a.NormalZ = 1;
            a.CutAxis = 1;

            a.Classes = Classify.DefaultProps();          // 与命令取剖面时用的是同一张表
            a.Parts.Add(Part("M-ALU", "W-WS-ALU-85", 604.2, 218.6));
            a.Parts.Add(Part("M-PA", "W-WS-PA-85", 96.0, 60.0));
            a.Parts.Add(Part("M-WOOL", "W-WS-WOOL-85", 210.5, 55.0));
            a.RecountProjectedSegments();
            return a;
        }

        static PartRef Part(string code, string layer, double area, double perimeter)
        {
            PartRef p = new PartRef();
            p.ClassCode = code;
            p.Layer = layer;
            p.Handle = "";
            p.Area = area;
            p.Perimeter = perimeter;
            // 原型不建轮廓（真实流程里 ContourExtract 从 Region 建、存进这里）。
            // 空轮廓 → PartRef.MaterialArea 自动退回 Area，算料仍然有意义。
            p.Contour = new ContourData();
            return p;
        }

        static MemberInst SampleMember(AssetDef a)
        {
            MemberInst m = new MemberInst();
            m.AssetCode = (a == null) ? "" : a.Code;
            m.Length = 1200;
            // 用内核的工厂造 CutSpec，别自己拼字段：
            //   MemberParams.ToSpec(CutMode mode, double angle, double eu, double ev, double ed)
            m.Left = MemberParams.ToSpec(CutMode.Angle, 45, 0, 0, 12);
            m.Left.AluOnly = true;
            m.Right = MemberParams.ToSpec(CutMode.None, 0, 0, 0, 0);
            m.Pos = new double[] { 0, 0, 0 };
            m.RotZDeg = 0;
            return m;
        }

        // ---------------------------------------------------------------- 基础设施
        // 【踩过的坑·务必保留】插件本体不能用 Assembly.LoadFrom 载入：
        //   FileLoadException: ...不支持操作 (HRESULT: 0x80131515)
        // 正确写法照抄 tests\ManifestCheck.cs：Assembly.Load(File.ReadAllBytes(...)) 放进
        // Load 上下文，再自己接管依赖解析（Load 上下文不查应用目录）。见:
        //   tests\ManifestCheck.cs:41-55「Assembly.Load(byte[]) 把插件放在 Load 上下文里…」
        static Assembly _wsAsm;

        static void InstallResolver(string acadDir)
        {
            string pluginRoot = Path.GetFullPath(Path.Combine(ExeDir(), "..", "..", ".."));
            string wsPath = Path.Combine(pluginRoot, "build", "WindowStudio.dll");

            // 已经加载过（例如本 exe 被 NETLOAD 进 AutoCAD，插件本来就在进程里）就别再 Load 一份，
            // 否则同一个程序集会存在两份拷贝、类型标识不一致。
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetName().Name == "WindowStudio") { _wsAsm = a; break; }
            if (_wsAsm == null && File.Exists(wsPath))
            {
                try { _wsAsm = Assembly.Load(File.ReadAllBytes(wsPath)); }
                catch (System.Exception ex) { Console.WriteLine("[WARN] 载入 WindowStudio.dll 失败：" + Describe(ex)); }
            }

            AppDomain.CurrentDomain.AssemblyResolve += delegate(object s, ResolveEventArgs e)
            {
                string simple = new AssemblyName(e.Name).Name;
                if (string.Equals(simple, "WindowStudio", StringComparison.OrdinalIgnoreCase) && _wsAsm != null)
                    return _wsAsm;
                string p = Path.Combine(acadDir, simple + ".dll");
                if (File.Exists(p)) { try { return Assembly.LoadFrom(p); } catch { } }
                return null;
            };
        }

        static string ExeDir()
        {
            try
            {
                string p = Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(p)) return Path.GetDirectoryName(p);
            }
            catch { }
            return Environment.CurrentDirectory;
        }

        static string Arg(string[] args, string name, string def)
        {
            for (int i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return def;
        }

        static void Sec(StringBuilder sb, string title)
        {
            sb.AppendLine();
            sb.AppendLine("================================================================");
            sb.AppendLine(title);
            sb.AppendLine("================================================================");
        }

        static void Line(StringBuilder sb, string s) { sb.AppendLine(s); }

        static string Head(string s, int n)
        {
            if (s == null) return "(null)";
            return (s.Length <= n) ? s : s.Substring(0, n) + " …";
        }

        static string Describe(System.Exception ex)
        {
            return ex.GetType().FullName + "：" + ex.Message;
        }

        // 排查用：崩溃时能看到停在哪一步（Console 缓冲会随进程一起丢，所以每步都 flush）
        static void Trace(string s)
        {
            try { Console.WriteLine("[T] " + s); Console.Out.Flush(); } catch { }
        }
    }
}
