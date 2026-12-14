// WindowStudio 插件 · CAD 侧命令
// WS_VIEW —— 一键切到 3D 视角（轴测 / 端面 / 顶视 / 侧视）。
//
// 为什么需要它，而不是只告诉用户「按 Shift+中键自己转」：
//   1. AutoCAD 新建的图默认是**俯视 + 二维线框**。俯视看一根沿 +Z 拉的料，看到的
//      只是一条线（或一个小方块），用户第一反应是「没生成出来」——0.6.x 的散实体
//      时代就是这样被误判的。切到轴测 + 真实着色，这一步必须自动做掉。
//   2. 斜切角、挖空腔这些加工只有从「端面」和「侧视」才看得出来。让用户自己
//      对着一个旋转过的视角调方向，是在把工具的活推给用户。
//   3. 「端面」视角是**验证用的**：它和原始 CAD 剖面是同一朝向（u 向右、v 向上），
//      截出来和 2D 剖面对着一比，就能确认重算没有把截面搞变形。
//
// 视角按构件**自己的**坐标系算（用块参照的法向推 ux/uy/n），所以构件被旋转过也照样对；
// 选不到构件时退回世界坐标系。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using WindowStudio.Core;

namespace WindowStudio.Cad
{
    public class ViewCommands
    {
        [CommandMethod("WS_VIEW")]
        public void WsView()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            // 顶层兜底：命令里任何一处抛异常都在这里接住。
            // 不接的话 AutoCAD 弹「应用程序的组件中发生了未经处理的异常」——用户看不懂，
            // 我们也拿不到栈。这里既把栈打到命令行（F2 可看），又落一份日志文件。
            try
            {
                WsViewCore(doc);
            }
            catch (System.Exception ex)
            {
                ReportError(doc, ex);
            }
        }

        void WsViewCore(Document doc)
        {
            Editor ed = doc.Editor;
            Database db = doc.Database;

            // 图纸空间里转视角没有意义（看到的是视口边框），先请用户回模型空间。
            if (!InModelSpace())
            {
                ed.WriteMessage("\n当前在图纸空间。三维视角要切到模型空间再看"
                              + "（点底部的「模型」选项卡，或命令行输 MSPACE）。\n");
                return;
            }

            ed.WriteMessage("\n========== WS_VIEW · 三维视角 (" + AssetCommands.VersionTag + ") ==========");

            // ---------------------------------------------------------- 1. 选对象（可空）
            // 有「上一次的选择集」就直接用（用户刚选完构件就跑命令，这是最常见的情形）；
            // 没有就让他选，直接回车 = 用整张图的范围。
            ObjectId[] ids = null;
            try
            {
                PromptSelectionResult implied = ed.SelectImplied();
                if (implied.Status == PromptStatus.OK && implied.Value != null)
                {
                    ids = implied.Value.GetObjectIds();
                    ed.WriteMessage("\n用当前选择集：" + ids.Length + " 个对象。");
                }
            }
            catch { }

            if (ids == null || ids.Length == 0)
            {
                PromptSelectionOptions pso = new PromptSelectionOptions();
                pso.MessageForAdding = "\n选择要看的构件（回车 = 看整张图）";
                try
                {
                    PromptSelectionResult r = ed.GetSelection(pso);
                    if (r.Status == PromptStatus.Cancel) { ed.WriteMessage("\n已取消。\n"); return; }
                    if (r.Status == PromptStatus.OK && r.Value != null) ids = r.Value.GetObjectIds();
                }
                catch (System.Exception ex)
                {
                    // 空选择在某些 AutoCAD 版本上会以异常形式返回；这时按「回车 = 整张图」处理，
                    // 不能因为一次空选择就让整个命令挂掉。
                    ed.WriteMessage("\n（选择为空，按整张图取景：" + ex.Message + "）");
                }
            }

            // ---------------------------------------------------------- 2. 问视角
            ViewKind kind;
            if (!AskViewKind(ed, out kind)) { ed.WriteMessage("\n已取消。\n"); return; }

            // 世界坐标的四个正立面走另一条路：交给 AutoCAD 的命名视图（-VIEW），
            // 不套构件自己的框架 —— 立面图的意义就是"轴是世界的 X/Y/Z 轴"，
            // 构件转过多少角度都不该影响立面朝向（转过 45° 的扇，立面里也是斜的）。
            if (IsWorldElevation(kind))
            {
                ApplyWorldElevation(doc, kind);
                return;
            }

            // ---------------------------------------------------------- 3. 算朝向与范围
            Vector3d ux = Vector3d.XAxis;
            Vector3d uy = Vector3d.YAxis;
            Vector3d n = Vector3d.ZAxis;
            bool viewed = false;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                try
                {
                    // 3a. 朝向：优先用第一个构件自己的框架（块参照法向）。
                    if (ids != null && ids.Length > 0) TryGetFrame(tr, ids, out ux, out uy, out n);

                    // 3b. 范围：所有选中对象的包围盒并集；没选中就用整张图。
                    Extents3d box = new Extents3d();
                    bool have = false;
                    if (ids != null && ids.Length > 0) have = UnionExtents(tr, ids, out box);
                    if (!have)
                    {
                        // 空图时 Extmin/Extmax 可能是无效值，别让它把整条命令带崩。
                        try { box = new Extents3d(db.Extmin, db.Extmax); have = true; }
                        catch { have = false; }
                        if (!have)
                        {
                            box = new Extents3d(new Point3d(-1000, -1000, 0), new Point3d(1000, 1000, 0));
                            have = true;
                        }
                    }

                    Point3d center = new Point3d(
                        (box.MinPoint.X + box.MaxPoint.X) / 2.0,
                        (box.MinPoint.Y + box.MaxPoint.Y) / 2.0,
                        (box.MinPoint.Z + box.MaxPoint.Z) / 2.0);

                    double dx = box.MaxPoint.X - box.MinPoint.X;
                    double dy = box.MaxPoint.Y - box.MinPoint.Y;
                    double dz = box.MaxPoint.Z - box.MinPoint.Z;
                    double span = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (span < 1e-6) span = 100.0;   // 空图 / 退化包围盒

                    Vector3d dir, up;
                    FrameFor(kind, ux, uy, n, out dir, out up);

                    // ------------------------------------------------------ 4. 设视图
                    using (ViewTableRecord vtr = (ViewTableRecord)ed.GetCurrentView())
                    {
                        double aspect = (vtr.Height > 1e-6) ? (vtr.Width / vtr.Height) : 1.6;

                        // 说明：ViewTableRecord 只能给「看的方向」和「看的目标」，
                        // 屏幕的上方向（roll）没法设 —— 它由 AutoCAD 按 dir 自动派生。
                        // 好在派生的规则正好够用：dir 沿 +Z 时上方向取 +Y，也就是
                        // 「u 向右、v 向上」，和 2D 剖面完全同向，端面视角可以直接对着比。
                        vtr.ViewDirection = dir;
                        vtr.Target = center;
                        // 留 30% 余量：贴边看起来像被裁掉了。
                        vtr.Height = span * 1.3;
                        vtr.Width = vtr.Height * aspect;
                        ed.SetCurrentView(vtr);
                    }

                    // 平行投影：量尺寸不会被近大远小误导（透视是看效果时用的，默认关掉）。
                    try { Application.SetSystemVariable("PERSPECTIVE", 0); } catch { }

                    tr.Commit();
                    viewed = true;
                }
                catch (System.Exception ex)
                {
                    try { tr.Abort(); } catch { }
                    ed.WriteMessage("\n切视角失败：" + ex.Message + "\n");
                }
            }

            if (!viewed) return;

            // ------------------------------------------------------ 5. 着色 + 提示
            // 着色是发 _.VSCURRENT 命令做的，所以放在事务关掉之后 —— 命令执行时还挂着
            // 一个打开的 Transaction，AutoCAD 在某些版本上会报 eInvalidContext。
            SetShaded(ed);
            ed.WriteMessage("\n视角：" + ViewName(kind) + "，已按所选范围取景。");
            ed.WriteMessage("\n着色：" + ShadeHint());
            ed.WriteMessage("\n  · 按住 Shift + 鼠标中键拖动 = 自由转（3DORBIT）");
            ed.WriteMessage("\n  · 整屏只剩一块白？那是正对着一大片平面在看（端面 / ViewCube 的「前」），"
                          + "截面本来就刷的是银白色；这条命令已经顺手打开边线（VSEDGES），轮廓就出来了。");
            ed.WriteMessage("\n  · 想回到俯视：WS_VIEW 里选 T（顶视）；"
                          + "想改回线框：命令行输 VSCURRENT，选「二维线框」");
            ed.WriteMessage("\n  · 平移：按住中键拖；滚轮缩放；ZOOM 输 E 回到全图\n");
        }

        // ------------------------------------------------------------------ 内部

        // End   = 正对构件截面（跟着构件自己的框架转，和 2D 剖面对比用）
        // Front/Left/Right/Top = 世界坐标的四个正立面（立面图、出图、FLATSHOT 用）
        enum ViewKind { Iso, End, Front, Left, Right, Top }

        static bool InModelSpace()
        {
            try
            {
                object v = Application.GetSystemVariable("TILEMODE");
                return Convert.ToInt16(v) == 1;
            }
            catch { return true; }   // 查不到就别拦着用户
        }

        /// <summary>从第一个构件读它自己的 ux/uy/n；没有构件就用世界坐标。</summary>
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

                    // 用 BlockTransform 的三根轴，而不是 br.Normal + MakeFrame：
                    // 前者带着构件**自己的滚转角**（绕自身轴转过多少），后者的 u/v 是
                    // 由法向临时凑出来的一对轴。用户用 3DROTATE 摆过角度之后，这两者
                    // 差一个转角 —— 端面视角里截面会歪着躺，看着像几何错了。
                    try
                    {
                        CoordinateSystem3d cs = br.BlockTransform.CoordinateSystem3d;
                        Vector3d fx = cs.Xaxis, fy = cs.Yaxis, fz = cs.Zaxis;
                        try
                        {
                            ux = fx.GetNormal();
                            uy = fy.GetNormal();
                            n = fz.GetNormal();
                        }
                        catch
                        {
                            Vector3d gx, gy;
                            ContourExtract.MakeFrame(br.Normal, out gx, out gy);
                            ux = gx; uy = gy; n = br.Normal;
                        }
                        return;
                    }
                    catch
                    {
                        Vector3d nv;
                        try { nv = br.Normal.GetNormal(); }
                        catch { nv = Vector3d.ZAxis; }
                        Vector3d fx2, fy2;
                        ContourExtract.MakeFrame(nv, out fx2, out fy2);
                        ux = fx2; uy = fy2; n = nv;
                        return;
                    }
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
                    if (!have) { box = eb; have = true; }
                    else box.AddExtents(eb);
                }
                catch { }
            }
            return have;
        }

        /// <summary>四种视角各自的相机方向与「上方向」。</summary>
        static void FrameFor(ViewKind kind, Vector3d ux, Vector3d uy, Vector3d n,
                             out Vector3d dir, out Vector3d up)
        {
            switch (kind)
            {
                case ViewKind.End:
                    // 正对截面看：相机在 +n 一侧往回看，看到的截面朝向和 CAD 2D 剖面一致
                    // （u 向右、v 向上），所以可以直接和原图对着比。
                    dir = n; up = uy;
                    break;
                // Front/Left/Right/Top 是世界的四个立面，在 WsViewCore 里就提前 return 了，
                // 根本走不到这里；留它们进 switch 只会让人误以为"立面是跟着构件转的"。
                default:
                    // 东南轴测：三个轴都不垂直屏幕，长度、截面、切角能同时看出来。
                    TryNormal(new Vector3d(ux.X - uy.X + n.X, ux.Y - uy.Y + n.Y, ux.Z - uy.Z + n.Z), out dir);
                    up = n;
                    break;
            }
        }

        static void TryNormal(Vector3d v, out Vector3d r)
        {
            try { r = v.GetNormal(); }
            catch { r = new Vector3d(1, -1, 1).GetNormal(); }
        }

        static bool AskViewKind(Editor ed, out ViewKind kind)
        {
            kind = ViewKind.Iso;
            try
            {
                PromptKeywordOptions o = new PromptKeywordOptions(
                    "\n视角 [I=轴测(默认,回车即轴测) / F=前视 / L=左视 / R=右视 / T=顶视 / E=端面看截面]  回车=I");
                o.AllowNone = true;         // 直接回车 = 轴测（下面按 StringResult 为空处理）
                o.Keywords.Add("I", "I", "轴测（默认，回车即此档）");
                o.Keywords.Add("F", "F", "前视：世界坐标正立面（看 XZ 面）");
                o.Keywords.Add("L", "L", "左视：世界坐标正立面（看 YZ 面）");
                o.Keywords.Add("R", "R", "右视：世界坐标正立面（看 YZ 面另一侧）");
                o.Keywords.Add("T", "T", "顶视：世界坐标俯视（看 XY 面）");
                o.Keywords.Add("E", "E", "端面：跟着构件自己的框架，和 2D 剖面对比用");

                // 注意：不要给 Keywords.Default 赋值。它的 setter 会去集合里按名字找，
                // 在关键字还没 Add 进去时赋值可能抛 ArgumentNullException（0.7.1 真机踩到过）。
                // AllowNone = true 时直接回车本来就会回到「轴测」这个默认分支。

                PromptResult r = ed.GetKeywords(o);
                if (r.Status == PromptStatus.Cancel) return false;
                if (r.Status != PromptStatus.OK) return true;   // 回车 -> 默认轴测

                string kw = (r.StringResult ?? "I").Trim().ToUpperInvariant();
                if (kw == "E") kind = ViewKind.End;
                else if (kw == "F") kind = ViewKind.Front;
                else if (kw == "L") kind = ViewKind.Left;
                else if (kw == "R") kind = ViewKind.Right;
                else if (kw == "T") kind = ViewKind.Top;
                else kind = ViewKind.Iso;
                return true;
            }
            catch (System.Exception ex)
            {
                // 机械键盘 / 某些版本上关键字提示本身出错时，别让整个命令挂掉：
                // 退化成「默认轴测」比弹异常对话框有用得多。
                ed.WriteMessage("\n（视角提示出错，已按默认轴测继续：" + ex.Message + "）");
                return true;
            }
        }

        /// <summary>四个世界正立面（前/左/右/顶）走 -VIEW 那条路，其余走构件框架取景。</summary>
        static bool IsWorldElevation(ViewKind kind)
        {
            return kind == ViewKind.Front || kind == ViewKind.Left
                || kind == ViewKind.Right || kind == ViewKind.Top;
        }

        /// <summary>
        /// 切成世界坐标的正立面，并顺手把「立面图」该有的状态配好。
        ///
        /// 为什么走 _. -VIEW 而不是自己拼 ViewDirection：
        ///   ① 命名视图（_FRONT/_LEFT/...）在 AutoCAD 里就是"世界坐标的立面"，
        ///      和 ViewCube 的「前/左/右/上」完全一致，用户一看就懂；
        ///   ② 自己拼方向还得同时处理「上方向」和滚转，稍不留神立面就是歪的，
        ///      而 -VIEW 没有这个问题；
        ///   ③ 命令加下划线前缀后选项恒用英文，中文版 / 英文版都能用。
        /// 每一步都单独 try/catch：切视图成功、透视没关上，也绝不能把整条命令弄成失败 ——
        /// 用户要的是"看到立面"，关不掉透视顶多是斜一点，不该比"什么都看不到"更糟。
        /// </summary>
        static void ApplyWorldElevation(Document doc, ViewKind kind)
        {
            Editor ed = doc.Editor;

            string viewName;
            switch (kind)
            {
                case ViewKind.Front: viewName = "_FRONT"; break;
                case ViewKind.Left: viewName = "_LEFT"; break;
                case ViewKind.Right: viewName = "_RIGHT"; break;
                default: viewName = "_TOP"; break;
            }

            bool okView = false;
            try { ed.Command("_.-VIEW", viewName); okView = true; }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\n（切视图没成功：" + ex.Message + "，可手动输 -VIEW 选 " + viewName + "）");
            }

            // 透视必须关：透视下立面的平行线会收敛，看着就不是立面了，更不能照着它量。
            try { ed.Command("_.PERSPECTIVE", "0"); }
            catch { ed.WriteMessage("\n视图已切，但透视没关掉，可手动输 PERSPECTIVE 0"); }

            // 线框：立面图要的是看清轮廓，不是一块平涂的色块。
            // 先走命令（下划线选项语言无关），不行再退回系统变量。
            bool wire = false;
            try { ed.Command("_.VSCURRENT", "_2Dwireframe"); wire = true; } catch { }
            if (!wire) { try { Application.SetSystemVariable("VSCURRENT", "2dwireframe"); wire = true; } catch { } }
            if (!wire) { ed.WriteMessage("\n视图已切，但线框样式没设上，可手动输 VSCURRENT 选「二维线框」"); }

            // 换了视角，原来的视口范围常把图形挤出屏幕，顺手缩放到全图。
            try { ed.Command("_.ZOOM", "_E"); } catch { }
            try { ed.UpdateScreen(); } catch { }

            ed.WriteMessage("\n已切到" + ViewName(kind) + "：正交、二维线框" + (okView ? "" : "（视图切换未确认）"));
            ed.WriteMessage("\n  · 要能标注、能打印的立面图：接着输 FLATSHOT，把当前视图拍成 2D 块");
        }

        /// <summary>切到真实着色。
        ///
        /// 走 _.VSCURRENT 命令而不是 SetSystemVariable：VSCURRENT 的值是**本地化的**
        /// 视觉样式名（中文版是「真实」），而命令加下划线前缀后选项恒用英文，
        /// 在任何语言版本上都能用。SetSystemVariable 那条只是兜底。
        /// </summary>
        static void SetShaded(Editor ed)
        {
            bool ok = false;
            try { ed.Command("_.VSCURRENT", "_Realistic"); ok = true; }
            catch { }

            if (!ok)
            {
                try { Application.SetSystemVariable("VSCURRENT", "Realistic"); ok = true; }
                catch { }
            }

            if (!ok)
            {
                try { Application.SetSystemVariable("VSCURRENT", "真实"); }
                catch (System.Exception ex) { ed.WriteMessage("\n（着色样式没切成功，可手动输 VSCURRENT 选「真实」：" + ex.Message + "）"); }
            }

            // 「真实」样式默认**不画边线**。正对一个大面看的时候（端面视角、ViewCube 的「前」），
            // 屏幕上就只剩一块平涂的颜色，看着像"全白了" —— 其实截面一直在，只是没有轮廓线。
            // VSEDGES = 2 打开边线，剖面轮廓、型材边就都出来了。老版本没有这个变量，try/catch 兜住。
            try { Application.SetSystemVariable("VSEDGES", 2); } catch { }
        }

        static string ShadeHint()
        {
            object v = null;
            try { v = Application.GetSystemVariable("VSCURRENT"); } catch { }
            string s = (v == null) ? "" : v.ToString();
            return (s.Length > 0 ? s : "已尝试切到真实着色") + "（手动切换：输 VSCURRENT）";
        }

        static string ViewName(ViewKind kind)
        {
            switch (kind)
            {
                case ViewKind.End: return "端面（正对截面）";
                case ViewKind.Front: return "前视立面（世界 XZ）";
                case ViewKind.Left: return "左视立面（世界 YZ）";
                case ViewKind.Right: return "右视立面（世界 YZ）";
                case ViewKind.Top: return "顶视（世界 XY）";
                default: return "东南轴测";
            }
        }

        // ------------------------------------------------------------------ 报错

        /// <summary>
        /// 命令里抛出来的异常统一走这里：栈打到命令行（F2 能看全），同时落一份日志。
        /// 用户不用截图，把日志发我就能定位 —— 未处理异常弹窗对谁都没有信息量。
        /// </summary>
        static void ReportError(Document doc, System.Exception ex)
        {
            string path = "";
            try { path = ErrorLogPath(); } catch { }

            try
            {
                Editor ed = doc.Editor;
                ed.WriteMessage("\n⚠ WS_VIEW 出错了，已中止（图纸没有任何改动）：");
                ed.WriteMessage("\n   " + ex.GetType().FullName + "：" + ex.Message);
                string st = ex.StackTrace;
                if (!string.IsNullOrEmpty(st)) ed.WriteMessage("\n" + st);
                if (path.Length > 0) ed.WriteMessage("\n\n日志：" + path + "（把这个文件发我即可）");
                ed.WriteMessage("\n");
            }
            catch { }

            if (path.Length == 0) return;
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(path,
                    "==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  WS_VIEW  ====" + Environment.NewLine
                    + ex.ToString() + Environment.NewLine + Environment.NewLine,
                    new UTF8Encoding(false));
            }
            catch { }
        }

        static string ErrorLogPath()
        {
            return Path.Combine(Path.GetTempPath(), "WindowStudio", "ws-view-error.log");
        }
    }
}
