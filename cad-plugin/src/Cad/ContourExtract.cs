// WindowStudio 插件 · CAD 侧：把图纸里的剖面变成「中性轮廓」
//
// 这一层只做一件事：把 AutoCAD 的实体（Region / 闭合 LWPOLYLINE / 散落的 LINE·ARC·CIRCLE…）
// 变成 Core 层的 Seg 列表，再缝合成 ContourData。
//
// 为什么要有这一层（而不是直接拉伸完事）：
//   资产要能脱离 AutoCAD 存在。Region 的边界在 DWG 文件层面根本不存在（ACIS 实体里只有
//   satCache/sabBytes 二进制块），所以必须靠 CAD 自己 Explode 出来 —— 这一步只能在 CAD 里做。
//   做出来之后立刻翻译成 (x, y, bulge)，就和 DXF 的 LWPOLYLINE 顶点同构了，网页端能原样复用。
//
// 两条路都通到同一个缝合器：
//   A. 选中 Region        -> 内部复制一份再 Explode（不动原图）
//   B. 选中已打散的曲线    -> 直接缝合
//   B 路完全不依赖任何不确定的 API，A 路万一在你机器上不работа（见下），退回 B 路即可。
//
// 坐标系：统一在「参考平面框架」(ux, uy) 里做二维计算。
//   ux/uy 由参考实体的法向 n 生成，且 ux × uy = n（右手系）。
//   平面点 (u, v) = (P·ux, P·uy)，P 为 WCS 点，原点取 WCS 原点。
//   动手写之前必须记住的坑：Region/Line/Arc/Circle 的 StartPoint 等是 WCS 坐标，
//   而 LWPOLYLINE 的顶点是 OCS 坐标 —— 这里一律用 WCS 取点，再用同一个框架投影，
//   所以 common case（剖面画在世界 XY 平面上，n = +Z）下二者等价。

using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using WindowStudio.Core;

namespace WindowStudio.Cad
{
    /// <summary>一次提取的结果。</summary>
    public sealed class ExtractResult
    {
        public ContourData Contour = new ContourData();
        public double ExpectedArea = -1;    // Region.Area / Polyline.Area；< 0 表示拿不到，不做交叉校验
        public string Error = "";
        public List<string> Notes = new List<string>();

        public bool Ok { get { return Error.Length == 0 && Contour.IsValid; } }
    }

    public static class ContourExtract
    {
        /// <summary>端点重合容差（mm）。图纸里的散段常常差个千分之几。</summary>
        public const double DefaultTol = 0.05;

        /// <summary>非 Line/Arc/Circle 的曲线最多往下拆几层（Spline/Ellipse -> 折线）。</summary>
        const int MaxDepth = 3;

        /// <summary>Spline/Ellipse 离散成多少段直线。</summary>
        const int DiscretizeSteps = 64;

        // ---------------------------------------------------------------- 法向与框架

        /// <summary>取实体的法向。取不到（或不是平面实体）时退化为 +Z。</summary>
        public static Vector3d NormalOf(Entity ent)
        {
            try
            {
                Region reg = ent as Region;
                if (reg != null) return SafeNormal(reg.Normal);

                Polyline pl = ent as Polyline;
                if (pl != null) return SafeNormal(pl.Normal);

                Line ln = ent as Line;
                if (ln != null) return SafeNormal(ln.Normal);

                Arc ar = ent as Arc;
                if (ar != null) return SafeNormal(ar.Normal);

                Circle ci = ent as Circle;
                if (ci != null) return SafeNormal(ci.Normal);
            }
            catch
            {
                // 有些实体的 Normal 在特定状态下会抛异常，退化即可。
            }
            return Vector3d.ZAxis;
        }

        static Vector3d SafeNormal(Vector3d n)
        {
            double len = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
            if (len < 1e-9) return Vector3d.ZAxis;
            return new Vector3d(n.X / len, n.Y / len, n.Z / len);
        }

        /// <summary>
        /// 由法向构造平面正交基，保证 ux × uy = normal（右手系，剖面的「逆时针」才有确定含义）。
        /// n 平行 +Z 时直接取 X/Y 轴，避免叉乘引入无谓的浮点噪声。
        /// </summary>
        public static void MakeFrame(Vector3d normal, out Vector3d ux, out Vector3d uy)
        {
            Vector3d n = SafeNormal(normal);
            if (Math.Abs(Math.Abs(n.Z) - 1.0) < 1e-9)
            {
                ux = Vector3d.XAxis;
                uy = (n.Z > 0) ? Vector3d.YAxis : new Vector3d(0, -1, 0);
                return;
            }
            // ux = normalize(Z × n)；ux × uy = ux × (n × ux) = n(ux·ux) − ux(ux·n) = n
            ux = Vector3d.ZAxis.CrossProduct(n).GetNormal();
            uy = n.CrossProduct(ux);
        }

        static double U(Point3d p, Vector3d ux) { return p.X * ux.X + p.Y * ux.Y + p.Z * ux.Z; }
        static double V(Point3d p, Vector3d uy) { return p.X * uy.X + p.Y * uy.Y + p.Z * uy.Z; }

        // ---------------------------------------------------------------- 选择过滤

        /// <summary>能被本层处理的实体：Region / 闭合多段线 / 各类曲线（曲线用于「用户自己 Explode 之后」）。</summary>
        public static bool IsSupported(Entity ent)
        {
            if (ent == null) return false;
            if (ent is Region) return true;
            if (ent is Polyline) return ((Polyline)ent).Closed;
            if (ent is Line || ent is Arc || ent is Circle) return true;
            // Spline / Ellipse 会被递归拆成上面几种
            if (ent is Spline || ent is Ellipse) return true;
            return false;
        }

        // ---------------------------------------------------------------- 主入口

        /// <param name="ux">参考平面 U 轴（由 WS_ASSET 统一调用 MakeFrame 得到，全部部件共用一套）。</param>
        /// <param name="uy">参考平面 V 轴。</param>
        public static ExtractResult Extract(Entity ent, Vector3d ux, Vector3d uy, double tol)
        {
            ExtractResult r = new ExtractResult();
            if (ent == null) { r.Error = "实体为空。"; return r; }
            if (tol <= 0) tol = DefaultTol;

            try
            {
                Region reg = ent as Region;
                Polyline pl = ent as Polyline;

                if (reg != null)
                {
                    r.ExpectedArea = reg.Area;
                    List<Seg> segs = new List<Seg>();
                    CollectFromRegion(reg, ux, uy, tol, segs, r.Notes, 0);
                    if (segs.Count == 0)
                    {
                        r.Error = "这个 Region 没能打散出任何曲线（Explode 返回空）。"
                                + "请手动：复制一份该 Region → EXPLODE → 用 REGION 命令把散线重新做成面域 → 再跑本命令。";
                        return r;
                    }
                    Stitch(segs, ux, uy, tol, r);
                }
                else if (pl != null)
                {
                    if (!pl.Closed)
                    {
                        r.Error = "多段线没有闭合（封闭的多段线才能当剖面）。";
                        return r;
                    }
                    r.ExpectedArea = pl.Area;
                    BuildFromPolyline(pl, ux, uy, tol, r);
                }
                else
                {
                    // 用户自己 Explode 之后的散段：直接拆成 Seg 再缝
                    List<Seg> segs = new List<Seg>();
                    CollectSegs(ent, ux, uy, tol, segs, r.Notes, 0);
                    if (segs.Count == 0)
                    {
                        r.Error = "不支持的实体类型：" + ent.GetType().Name;
                        return r;
                    }
                    Stitch(segs, ux, uy, tol, r);
                }
            }
            catch (System.Exception ex)
            {
                r.Error = "提取轮廓失败：" + ex.Message;
            }
            return r;
        }

        // ---------------------------------------------------------------- 成组提取（多实体、跨图层）

        /// <summary>成组提取的结果。</summary>
        public sealed class GroupResult
        {
            /// <summary>所有环放在同一张平面上，IsHole / Depth / Parent 已经判好。</summary>
            public ContourData Contour = new ContourData();

            /// <summary>每个环的来源图层，与 <c>Contour.Loops</c> 一一对应。</summary>
            public List<string> LoopLayers = new List<string>();

            /// <summary>每个环在 CAD 里的显式颜色（"#RRGGBB"，空串 = 跟随图层），与 <c>Contour.Loops</c> 一一对应。</summary>
            public List<string> LoopColors = new List<string>();

            /// <summary>每个环来自第几个实体（ents 的下标），与 <c>Contour.Loops</c> 一一对应。
            /// 判断「这个实体整件是空腔」和「空腔该从哪一件里减掉」全靠它。</summary>
            public List<int> LoopOwners = new List<int>();

            /// <summary>每个实体自报的面积（Region.Area / Polyline.Area），-1 表示取不到。长度 = 实体数。</summary>
            public List<double> OwnerAreas = new List<double>();

            /// <summary>每个实体是否提不出闭合轮廓。长度 = 实体数。</summary>
            public List<bool> OwnerFailed = new List<bool>();

            public string Error = "";
            public List<string> Notes = new List<string>();
            public int ForcedVoid = 0;       // 被图层名强制判成空腔的环数
            public int ForcedMaterial = 0;   // 被图层名强制判成材料的环数
            public int EmptyCount = 0;       // 提不出环的实体数

            public bool Ok { get { return Error.Length == 0 && Contour.IsValid; } }

            /// <summary>
            /// 第 idx 个实体整件是不是空腔：它**所有的**环在全球嵌套里都是内环。
            /// 这就是装配图那种画法的识别点 —— 「外形 Region 填平 + 空腔另画成几个 Region」时，
            /// 空腔那几件自身看都是实心的（各自的环都是外环），只有合到一起才落在外形里面变成内环。
            /// </summary>
            public bool IsVoidOwner(int idx)
            {
                return PartBuilder.IsVoidOwner(Contour, LoopOwners, idx);
            }

            /// <summary>第 idx 个实体（空腔）该从哪个实体里减掉；-1 表示找不到宿主。</summary>
            public int HostOf(int idx)
            {
                return PartBuilder.HostOf(Contour, LoopOwners, idx);
            }
        }

        /// <summary>
        /// 图层名覆盖：让用户能零点击地人工干预「这块是实心还是空心」。
        ///
        /// 规则本体已挪到 <see cref="Classify.LayerType"/>（Core 层，可离线测试）：
        ///   空心 / 空腔 / 空洞 / WS-VOID / WSHOLLOW → 1（空心，要挖掉）
        ///   实心 / 材料 / WS-SOLID / WS-MAT        → 2（实心）
        ///   其它                                    → 0（**没标 = 实心/材料**，不是「未定」）
        ///
        /// 只有 1 会改变行为。0 和 2 走的是同一条路，所以「实心」图层是可选的 ——
        /// 用户只需要把要挖的腔标出来，其余一件都不用管。
        ///
        /// 为什么用图层名而不是让用户逐个确认：一个剖面动辄十几个 Region，
        /// 逐个确认没人受得了；图层名是可以一次性框选改掉的，成本最低。
        /// </summary>
        public static int LayerOverride(string layer)
        {
            return Classify.LayerType(layer);
        }

        static string SafeLayer(Entity e)
        {
            try { return e.Layer ?? ""; }
            catch { return ""; }
        }

        /// <summary>
        /// 实体自己挑过的颜色（"#RRGGBB"）；ByLayer / ByBlock / 索引色 7 / 无效色返回空串。
        ///
        /// 为什么空串就够：跟随图层的情况在拉伸时还会再查一次图层色（MemberStore.LayerHex），
        /// 这里只负责记「这一圈画的时候被单独指定过颜色」——同层里一条灰铝一条黑胶条就是靠它分开的。
        /// 索引色 7 是 CAD 的「白/黑」，绝大多数图纸的默认值，当它没挑过色。
        /// </summary>
        static string ExplicitColorHex(Entity e)
        {
            try
            {
                Autodesk.AutoCAD.Colors.Color c = e.Color;
                if (c == null) return "";
                if (c.IsByLayer || c.IsByBlock || c.IsNone) return "";
                if (c.ColorIndex == 7 || c.ColorIndex <= 0) return "";
                return ColorHex.ToHex(c.Red, c.Green, c.Blue);
            }
            catch { return ""; }
        }

        /// <summary>
        /// 成组提取：把一批实体各自提出的环**全部汇总到同一张平面上**，统一做一次嵌套判定。
        ///
        /// 为什么必须成组而不是逐件：
        ///   装配图里常见「外形 Region 填平 + 空腔另画成几个 Region」的画法，
        ///   逐件拉伸会把空腔也各拉成一根实心柱正好塞进腔里，结果是实心的（真机已经踩到）。
        ///   成组之后空腔环自然落在外形环里面，被判成内环，面积才会真的被减掉。
        ///
        /// 为什么是「按实体分池」而不是「按图层分池」：拉伸那一步用的仍是**原实体**
        /// （Solid3d.CreateExtrudedSolid 要 Region 或闭合多段线，散段拉不出来），
        /// 所以「哪个环来自哪个实体」必须留住 —— 否则没法知道该把空腔从哪一根里减掉。
        /// 代价是放弃了跨实体的缝合，也就是「用户自己 Explode 之后框选散段」这条路
        /// 现在仍然走不通（提取能，拉伸不能）。要支持得另补一步：
        /// 把缝好的环用 Polyline（带 bulge）+ Region.CreateFromCurves 重做成面域再拉伸。
        /// </summary>
        public static GroupResult ExtractGrouped(IList<Entity> ents, Vector3d ux, Vector3d uy, double tol)
        {
            GroupResult g = new GroupResult();
            if (ents == null || ents.Count == 0) { g.Error = "没有选中任何对象。"; return g; }
            if (tol <= 0) tol = DefaultTol;

            for (int i = 0; i < ents.Count; i++)
            {
                Entity e = ents[i];
                g.OwnerAreas.Add(-1);
                g.OwnerFailed.Add(false);

                if (e == null) { g.OwnerFailed[i] = true; continue; }
                if (!IsSupported(e))
                {
                    g.OwnerFailed[i] = true;
                    g.Notes.Add("跳过 1 个 " + e.GetType().Name + "（" + SafeLayer(e) + "）：类型不支持提取轮廓。");
                    continue;
                }

                // 逐件提取：每件自己缝合、自己跟 Region.Area / Polyline.Area 交叉校验
                ExtractResult r = Extract(e, ux, uy, tol);
                for (int k = 0; k < r.Notes.Count; k++) g.Notes.Add("[" + SafeLayer(e) + "] " + r.Notes[k]);

                if (!r.Ok)
                {
                    g.OwnerFailed[i] = true;
                    g.EmptyCount++;
                    g.Notes.Add("跳过 1 个 " + e.GetType().Name + "（" + SafeLayer(e) + "）：" + r.Error);
                    continue;
                }

                g.OwnerAreas[i] = r.ExpectedArea;
                string lay = SafeLayer(e);
                string col = ExplicitColorHex(e);
                for (int k = 0; k < r.Contour.Loops.Count; k++)
                {
                    g.Contour.Loops.Add(r.Contour.Loops[k]);
                    g.LoopLayers.Add(lay);
                    g.LoopColors.Add(col);
                    g.LoopOwners.Add(i);
                }
            }

            if (g.Contour.Loops.Count == 0)
            {
                g.Error = "曲线没能缝合成任何闭合环。请把命令行里那条「未闭合链 … 最大缺口 … mm」的提示抄给我。";
                return g;
            }

            // 判定顺序（方案 A：**类型由人定，程序只算归属**）：
            //   1) 按几何算一遍嵌套 —— 只用来认「同一个实体自己带的孔」（那是结构，不是意图）
            //   2) 跨实体的嵌套一律作废 → 全部先当材料
            //   3) 再用图层名覆盖 —— 用户标过的说了算
            //   4) 标成空腔却没有宿主的，按包含关系补找一次
            g.Contour.Recompute(true);

            // 2) 跨实体嵌套作废。
            // 一件 Region 落在另一件里面，程序无法知道它是「腔」还是「镶在里面的另一块料」——
            // 同样一个矩形，可以是一个空腔，也可以是一块隔热条。这是设计意图，不是几何。
            // 所以除「同一实体自己的孔」以外一律先当材料；要挖的腔必须明确标出来。
            List<int> demoted = new List<int>();
            for (int i = 0; i < g.Contour.Loops.Count; i++)
            {
                ContourLoop L0 = g.Contour.Loops[i];
                if (!L0.IsHole) continue;
                int p0 = L0.Parent;
                bool structural = p0 >= 0 && p0 < g.LoopOwners.Count
                                  && g.LoopOwners[p0] == g.LoopOwners[i];
                if (structural) continue;
                L0.IsHole = false;
                L0.Kind = "outer";
                L0.Parent = -1;
                L0.Depth = 0;
                demoted.Add(i);
            }

            // 3) 图层名覆盖
            for (int i = 0; i < g.Contour.Loops.Count; i++)
            {
                int o = LayerOverride(g.LoopLayers[i]);
                // o == 0（没标）**不需要做任何事**：上面第 2 步已经把「跨实体的嵌套」全部
                // 降级成外环了，此刻还挂着 IsHole 的只剩两种 ——
                //   ① 同一个实体自带的结构孔（「回」字形 Region 的内环，那是几何事实，该留）
                //   ② 被明确标成空腔的环
                // 所以「没标」= 材料，这里的 continue 就是正确的默认，不是「待定」。
                if (o == 0) continue;
                ContourLoop L = g.Contour.Loops[i];
                if (o == 1)
                {
                    if (!L.IsHole) { L.IsHole = true; L.Kind = "hole"; g.ForcedVoid++; }
                }
                else
                {
                    if (L.IsHole) { L.IsHole = false; L.Kind = "outer"; g.ForcedMaterial++; }
                }
            }
            // 2b) 汇报跨实体嵌套的处理结果。必须在覆盖**之后**统计 ——
            // 否则用户明明标全了，报告还在说「按材料处理」，白让人怀疑。
            int stillMaterial = 0;
            for (int k = 0; k < demoted.Count; k++)
                if (!g.Contour.Loops[demoted[k]].IsHole) stillMaterial++;

            if (demoted.Count > 0)
            {
                string s = "类型策略：跨实体嵌套的环 " + demoted.Count + " 个 —— 标成空腔 "
                         + (demoted.Count - stillMaterial) + " 个，其余 " + stillMaterial
                         + " 个按**实心（材料）**处理。";
                if (stillMaterial > 0) s += "（没标的一律当材料；只有 `空心` 图层上的件才会被挖掉。）";
                g.Notes.Add(s);
            }

            // 手工标成空腔、但几何上没落进任何材料环里面的环：按包含关系补找一次宿主。
            // 没有这一步，「把这块标成空腔」在有些画法下就是空话 —— Parent 仍是 -1，
            // 到拉伸那一步找不到要减的件，最后还是没挖掉。
            int reparented = 0;
            for (int i = 0; i < g.Contour.Loops.Count; i++)
            {
                ContourLoop L = g.Contour.Loops[i];
                if (!L.IsHole || L.Parent >= 0) continue;
                int host = FindHostByContainment(g.Contour, i);
                if (host >= 0) { L.Parent = host; reparented++; }
            }
            if (reparented > 0)
                g.Notes.Add("标成空腔的环补宿主：" + reparented + " 个按包含关系挂到了包住它的材料环上。");

            // 4) 把 Depth 补一致（只影响报告里显示的那一列）
            for (int i = 0; i < g.Contour.Loops.Count; i++)
            {
                ContourLoop L2 = g.Contour.Loops[i];
                if (!L2.IsHole) { L2.Depth = 0; continue; }
                L2.Depth = (L2.Parent >= 0 && L2.Parent < g.Contour.Loops.Count)
                         ? g.Contour.Loops[L2.Parent].Depth + 1 : 1;
            }

            g.Contour.Recompute(false);

            int voidOwners = 0;
            for (int i = 0; i < ents.Count; i++) if (g.IsVoidOwner(i)) voidOwners++;

            g.Notes.Add("成组提取：实体 " + ents.Count + " 件（提不出环 " + g.EmptyCount + " 件），环 "
                      + g.Contour.Loops.Count + " 个（空腔 " + g.Contour.HoleCount + " 个），段数 " + g.Contour.SegmentCount
                      + "，外环面积 " + Report.Fmt(g.Contour.OuterArea, 3)
                      + "，空腔面积 " + Report.Fmt(g.Contour.HoleArea, 3)
                      + "，净面积 " + Report.Fmt(g.Contour.NetArea, 3) + " mm²。");
            if (voidOwners > 0)
                g.Notes.Add("其中 " + voidOwners + " 件被整件标成空腔 → 拉伸后挖掉。");
            if (g.ForcedVoid > 0 || g.ForcedMaterial > 0)
                g.Notes.Add("图层名覆盖生效：强制空腔 " + g.ForcedVoid + " 个环，强制材料 " + g.ForcedMaterial + " 个环。");

            for (int i = 0; i < g.Contour.Loops.Count; i++)
            {
                ContourLoop L = g.Contour.Loops[i];
                if (!L.IsHole) continue;
                if (L.Parent < 0)
                    g.Notes.Add("⚠ 有 1 个空腔环（面积 " + Report.Fmt(Math.Abs(L.Area), 3)
                              + " mm²）没找到包住它的材料环 —— 它不会被挖掉。"
                              + "检查一下它是不是落在所有材料外面；如果它本来就在某块材料里面，用 WS_VOID 把它标成空腔再跑一次。");
            }

            return g;
        }

        /// <summary>
        /// 给一个空腔环在别的材料环里找一个「宿主」：取环内几个候选点，逐个问「在哪个材料环里面」，
        /// 命中多个时取面积最小的（套得最紧的那一层）。
        ///
        /// 候选点第一个是顶点平均值（凸形就是重心），后面几个是从顶点平均值朝各顶点收一半的点 ——
        /// 凹形时平均值可能落在环外，靠后面几个兜住。一个都没命中就返回 -1，
        /// 调用方照常报「没找到宿主，这个环不会被挖掉」。
        /// </summary>
        static int FindHostByContainment(ContourData cd, int idx)
        {
            const double Step = 5.0;
            List<double> poly = Contour.Tessellate(cd.Loops[idx], Step);
            int n = poly.Count / 2;
            if (n < 3) return -1;

            double cx = 0.0, cy = 0.0;
            for (int i = 0; i < n; i++) { cx += poly[i * 2]; cy += poly[i * 2 + 1]; }
            cx /= n; cy /= n;

            const int Extra = 4;
            for (int p = 0; p <= Extra; p++)
            {
                double px = cx, py = cy;
                if (p > 0)
                {
                    int vi = (p - 1) * n / Extra;
                    if (vi >= n) vi = n - 1;
                    px = (cx + poly[vi * 2]) * 0.5;
                    py = (cy + poly[vi * 2 + 1]) * 0.5;
                }

                int best = -1;
                double bestArea = double.MaxValue;
                for (int j = 0; j < cd.Loops.Count; j++)
                {
                    if (j == idx) continue;
                    if (cd.Loops[j].IsHole) continue;
                    if (!Contour.Contains(cd.Loops[j], px, py, Step)) continue;
                    double ar = Math.Abs(cd.Loops[j].Area);
                    if (ar < bestArea) { bestArea = ar; best = j; }
                }
                if (best >= 0) return best;
            }

            return -1;
        }

        // ---------------------------------------------------------------- Region 路径

        /// <summary>
        /// Region -> 曲线 -> Seg。
        /// 关键：**复制一份**再 Explode，绝不碰图上的原件（Explode 会把 Region 拆掉）。
        /// 复制出来的实体不在数据库里，用完就地 Dispose，不会在图纸里留下垃圾。
        /// </summary>
        static void CollectFromRegion(Region reg, Vector3d ux, Vector3d uy, double tol,
                                      List<Seg> segs, List<string> notes, int depth)
        {
            List<DBObject> trash = new List<DBObject>();
            try
            {
                Entity clone = (Entity)reg.Clone();
                trash.Add(clone);

                DBObjectCollection parts = new DBObjectCollection();
                clone.Explode(parts);

                for (int i = 0; i < parts.Count; i++)
                {
                    Entity e = parts[i] as Entity;
                    if (e == null) continue;
                    trash.Add(e);
                    CollectSegs(e, ux, uy, tol, segs, notes, depth + 1);
                }
            }
            finally
            {
                for (int i = 0; i < trash.Count; i++)
                {
                    try { trash[i].Dispose(); }
                    catch { }
                }
            }
        }

        // ---------------------------------------------------------------- 曲线 -> Seg

        /// <summary>
        /// 把任意曲线翻译成 Seg。只认 Line / Arc / Circle；
        /// 其余（Spline、Ellipse、以及某些 Explode 会返回的 Polyline）先往下再拆一层。
        /// 这样就不用去猜 Spline/Ellipse 的点提取 API —— 那是编译期看不出来、运行期才知道的坑。
        /// </summary>
        static void CollectSegs(Entity ent, Vector3d ux, Vector3d uy, double tol,
                                List<Seg> segs, List<string> notes, int depth)
        {
            if (ent == null) return;

            Line ln = ent as Line;
            if (ln != null)
            {
                segs.Add(MakeSeg(ln.StartPoint, ln.EndPoint, 0.0, "line", ux, uy));
                return;
            }

            Arc ar = ent as Arc;
            if (ar != null)
            {
                double bulge = ArcBulge(ar, ux, uy);
                segs.Add(MakeSeg(ar.StartPoint, ar.EndPoint, bulge, "arc", ux, uy));
                return;
            }

            Circle ci = ent as Circle;
            if (ci != null)
            {
                // 圆 = 两段半圆（bulge = tan(90°/4) = 1）；两个端点取 U 轴上的对径点。
                double h = ci.Radius;
                Point3d a = new Point3d(ci.Center.X + h * ux.X, ci.Center.Y + h * ux.Y, ci.Center.Z + h * ux.Z);
                Point3d b = new Point3d(ci.Center.X - h * ux.X, ci.Center.Y - h * ux.Y, ci.Center.Z - h * ux.Z);
                segs.Add(MakeSeg(a, b, 1.0, "arc", ux, uy));
                segs.Add(MakeSeg(b, a, 1.0, "arc", ux, uy));
                return;
            }

            Polyline pl = ent as Polyline;
            if (pl != null)
            {
                if (pl.Closed) BuildPolylineSegs(pl, ux, uy, tol, segs);
                else AddPolylineAsOpenSegs(pl, ux, uy, segs);
                return;
            }

            // Spline / Ellipse：不靠炸开，直接用基类 Curve 的参数域取点离散。
            // 反射实测 acdbmgd 23.1.0.0：Curve 有 StartParam / EndParam / GetPointAtParameter(Double)，
            // 一个 API 同时覆盖 Spline 和 Ellipse，不必去猜两者各自的重载。
            if (ent is Spline || ent is Ellipse)
            {
                Curve cv = ent as Curve;
                if (cv != null && TryDiscretize(cv, ux, uy, segs, notes))
                    return;
            }

            if (depth >= MaxDepth)
            {
                notes.Add("有一段 " + ent.GetType().Name + " 拆到底了还是没变成线或弧，已跳过。"
                        + "建议在 CAD 里对它单独执行 EXPLODE，直到只剩线/弧。");
                return;
            }

            // 其余类型（以及 Spline/Ellipse 的兜底）：再拆一层看看
            try
            {
                DBObjectCollection sub = new DBObjectCollection();
                ent.Explode(sub);
                List<DBObject> trash = new List<DBObject>();
                for (int i = 0; i < sub.Count; i++)
                {
                    Entity e = sub[i] as Entity;
                    if (e == null) continue;
                    trash.Add(e);
                    CollectSegs(e, ux, uy, tol, segs, notes, depth + 1);
                }
                for (int i = 0; i < trash.Count; i++)
                {
                    try { trash[i].Dispose(); }
                    catch { }
                }
                if (sub.Count == 0)
                    notes.Add("一段 " + ent.GetType().Name + " 拆不出任何东西，已跳过。");
            }
            catch (System.Exception ex)
            {
                notes.Add(ent.GetType().Name + " 拆分失败（" + ex.Message + "），已跳过这一小段。");
            }
        }

        /// <summary>
        /// Spline / Ellipse -> 折线。
        /// 离散出来的段标记为 "spline"（不是 "arc"），这样资产文件里能看出
        /// 「这条边是近似的折线，不是真圆弧」—— 网页端照着做扫掠时会有一点点偏差，不能瞒着。
        /// 取点失败时返回 false，并保证不往 segs 里留半截数据。
        /// </summary>
        static bool TryDiscretize(Curve cv, Vector3d ux, Vector3d uy, List<Seg> segs, List<string> notes)
        {
            double p0, p1;
            try
            {
                p0 = cv.StartParam;
                p1 = cv.EndParam;
            }
            catch { return false; }
            if (!(p1 > p0)) return false;

            List<Seg> tmp = new List<Seg>();
            try
            {
                Point3d prev = cv.GetPointAtParameter(p0);
                for (int i = 1; i <= DiscretizeSteps; i++)
                {
                    double t = p0 + (p1 - p0) * i / (double)DiscretizeSteps;
                    Point3d cur = cv.GetPointAtParameter(t);
                    tmp.Add(MakeSeg(prev, cur, 0.0, "spline", ux, uy));
                    prev = cur;
                }
            }
            catch (System.Exception ex)
            {
                notes.Add(cv.GetType().Name + " 离散取点失败（" + ex.Message + "），改用再拆一层。");
                return false;
            }

            segs.AddRange(tmp);
            notes.Add(cv.GetType().Name + " 已按 " + DiscretizeSteps + " 段直线离散（资产里保留为折线，非原曲线）。");
            return true;
        }

        static Seg MakeSeg(Point3d a, Point3d b, double bulge, string kind, Vector3d ux, Vector3d uy)
        {
            return new Seg(U(a, ux), V(a, uy), U(b, ux), V(b, uy), bulge, kind);
        }

        /// <summary>
        /// AutoCAD 的 Arc 永远沿自身法向逆时针从 StartAngle 转到 EndAngle（跨 0 时 EndAngle 会小于 StartAngle）。
        /// 圆心角取正后 bulge = tan(θ/4)；若弧的法向与参考法向相反，投影到 (u,v) 平面里它就变成顺时针 → bulge 取负。
        /// </summary>
        static double ArcBulge(Arc ar, Vector3d ux, Vector3d uy)
        {
            double th = ar.EndAngle - ar.StartAngle;
            while (th < 0) th += 2.0 * Math.PI;
            while (th >= 2.0 * Math.PI) th -= 2.0 * Math.PI;
            if (th < 1e-9) return 0.0;

            double bulge = Math.Tan(th / 4.0);
            Vector3d n = Vector3d.ZAxis;   // 参考平面法向 = ux × uy
            n = ux.CrossProduct(uy);
            try
            {
                if (ar.Normal.DotProduct(n) < 0) bulge = -bulge;
            }
            catch { }
            return bulge;
        }

        // ---------------------------------------------------------------- 多段线路径

        /// <summary>
        /// 闭合多段线本身就是「中性轮廓」的同构产物（顶点 + bulge），不需要缝合，
        /// 直接照着抄最忠实 —— 缝合一圈反而可能因容差把本来就对的顶点挪位。
        /// </summary>
        static void BuildFromPolyline(Polyline pl, Vector3d ux, Vector3d uy, double tol, ExtractResult r)
        {
            ContourLoop L = new ContourLoop();
            int n = pl.NumberOfVertices;
            for (int i = 0; i < n; i++)
            {
                Point3d p = pl.GetPoint3dAt(i);
                L.Add(U(p, ux), V(p, uy), pl.GetBulgeAt(i));
            }
            L.Closed = true;
            ContourBuilder.MergeTiny(L, tol);
            if (L.Count < 3)
            {
                r.Error = "多段线顶点太少（" + L.Count + " 个），不构成剖面。";
                return;
            }
            r.Contour.Loops.Add(L);
            r.Contour.Recompute();
            r.Notes.Add("多段线直读：" + n + " 个顶点 -> " + L.Count + " 个（合并重合点后），无缝合。");
            CrossCheck(r);
        }

        static void BuildPolylineSegs(Polyline pl, Vector3d ux, Vector3d uy, double tol, List<Seg> segs)
        {
            int n = pl.NumberOfVertices;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;      // 闭合：最后一点回到第一点
                Point3d a = pl.GetPoint3dAt(i);
                Point3d b = pl.GetPoint3dAt(j);
                double bulge = pl.GetBulgeAt(i);
                segs.Add(MakeSeg(a, b, bulge, Math.Abs(bulge) < 1e-12 ? "line" : "arc", ux, uy));
            }
        }

        static void AddPolylineAsOpenSegs(Polyline pl, Vector3d ux, Vector3d uy, List<Seg> segs)
        {
            int n = pl.NumberOfVertices;
            for (int i = 0; i + 1 < n; i++)
            {
                double bulge = pl.GetBulgeAt(i);
                segs.Add(MakeSeg(pl.GetPoint3dAt(i), pl.GetPoint3dAt(i + 1), bulge,
                                 Math.Abs(bulge) < 1e-12 ? "line" : "arc", ux, uy));
            }
        }

        // ---------------------------------------------------------------- 缝合与校验

        static void Stitch(List<Seg> segs, Vector3d ux, Vector3d uy, double tol, ExtractResult r)
        {
            int merged = 0;
            r.Notes.Clear();
            List<ContourLoop> loops = ContourBuilder.Stitch(segs, tol, r.Notes);

            // 先做「自成闭环」的快速检查：一段自己首尾重合的（例如 Region 里孤立的圆）
            for (int i = 0; i < loops.Count; i++)
            {
                ContourBuilder.MergeTiny(loops[i], tol);
                merged += loops[i].Count;
            }

            if (loops.Count == 0)
            {
                r.Error = "曲线没能缝合成任何闭合环。请把命令行里那条「未闭合链 … 最大缺口 … mm」的提示抄给我，"
                        + "缺口多半是图纸里轮廓线本来就不连续（常见的是一段线漏画、或某个图块没炸开）。";
                return;
            }
            r.Contour.Loops = loops;
            r.Contour.Recompute();
            r.Notes.Add("缝合后：环 " + loops.Count + " 个（内环 " + r.Contour.HoleCount
                      + " 个），段数 " + r.Contour.SegmentCount + "。");
            CrossCheck(r);
        }

        /// <summary>
        /// 交叉校验：自己算的净面积 vs CAD 自己报的 Area。
        /// 这是唯一能在插件里当场证明「轮廓提取没跑偏」的检查 —— 对不上就说明投影方向、
        /// 圆弧正负号、或者散段方向有一处错了。
        ///
        /// 目前只报警告、**不否决这一件**：第一阶段宁可把可疑结果连警告一起交出来，
        /// 也不要在用户还看不到东西的时候直接吞掉，这样才有诊断信息可查。
        /// 等这条链路在真机上稳定下来，再把这个阈值改成硬失败（配置项）。
        /// </summary>
        static void CrossCheck(ExtractResult r)
        {
            if (r.ExpectedArea <= 0) return;
            double got = r.Contour.NetArea;
            double rel = Math.Abs(got - r.ExpectedArea) / r.ExpectedArea;
            if (rel > 0.01)
            {
                r.Notes.Add("⚠ 面积交叉校验不一致：插件算出 " + Report.Fmt(got, 3)
                          + " mm²，CAD 报 " + Report.Fmt(r.ExpectedArea, 3)
                          + " mm²（相差 " + Report.Fmt(rel * 100.0, 2) + "%）。这份轮廓不可信。");
            }
            else
            {
                r.Notes.Add("面积交叉校验通过：插件 " + Report.Fmt(got, 3)
                          + " mm² vs CAD " + Report.Fmt(r.ExpectedArea, 3)
                          + " mm²（差 " + Report.Fmt(rel * 100.0, 3) + "%）。");
            }
        }
    }
}
