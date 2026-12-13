// WindowStudio 插件 · 内核层
// 剖面轮廓简化（LOD 降级）：保住结构、丢掉细节。
//
// 为什么需要这一层：
//   型材剖面里有大量小圆角、碎边（图纸里常常是 0.2~0.5 mm 的工艺圆角）。沿 1.5~3 m
//   拉伸成实体后，每一条边都变成一张细长曲面；端部切角要做布尔运算时，这些碎面全都要
//   逐个求交 —— 慢得离谱，而它们在成品上根本看不见。所以要一层「保留结构、丢掉细节」
//   的简化器。
//
// 保留优先级（硬约束，不是可选项）：
//   外环 + 每一个内腔环，一个都不能少；顺序不能变；IsHole / Depth / Parent 必须原样带过去。
//   原因在 Contour.cs 里已经写过：CAD 端靠 Parent 下标决定「这个空腔从哪个外环里减掉」，
//   少一个环或者顺序一乱，减腔就减错地方 —— 那比慢更糟。
//
// 三阶段简化（顺序就是代码里的执行顺序，也是「先粗后细」的安全顺序）：
//   阶段 1 圆角直角化：半径 < RadiusMinMm 的圆弧 → 相邻两条直线延长线的交点（尖角）。
//   阶段 2 共线合并：相邻两段都是直线、夹角 < CollinearTolDeg → 去掉中间那个点。
//   阶段 3 碎边合并：长度 < EpsilonMm 的段 → 两端点合成中点。
//
// 为什么每一步都要兜底（本文件的重点）：
//   三种操作都是「用局部近似换顶点数」，任何一次改错的代价都是自交或翻面。而自交的轮廓
//   在 CAD 里拉伸出来的实体是坏的（布尔会直接失败，或者更糟：静默出一个非流形实体）。
//   所以每改一次都要过 CheckRing 的四条不变式，任何一条不满足就整环退回原始轮廓并置
//   Ok=false —— 宁可慢，也不能坏。
using System;
using System.Collections.Generic;
using System.Text;

namespace WindowStudio.Core
{
    /// <summary>
    /// 简化参数。默认值就是产品默认：0.5 mm 以下圆角直角化、0.2 mm 以下碎边并入邻边、
    /// 0.5° 以内的近共线点合并。这三个数都刻意取得很小 —— 它们只该吃掉「工艺噪声」，
    /// 不该吃掉任何肉眼能看见的结构。
    /// </summary>
    public sealed class SimplifyOptions
    {
        public bool Enabled = true;
        public double RadiusMinMm = 0.5;      // 半径小于它的圆弧 -> 直角化
        public double EpsilonMm = 0.2;        // 短于它的边 -> 并入邻边
        public double CollinearTolDeg = 0.5;  // 相邻两直线夹角小于它的，合并成一个点
    }

    /// <summary>单个环的简化结果。原环不动，Loop 是新的环。</summary>
    public sealed class SimplifyResult
    {
        public ContourLoop Loop;          // 简化后的新环；Ok=false 时是原环的 Clone
        public int ArcsFlattened;         // 塌成直角的圆弧数
        public int SegmentsMerged;        // 合并掉的碎边数
        public int CollinearRemoved;      // 去掉的共线点
        public double MaxDeviationMm;     // 简化前后同位置的最大偏差（自检用）
        public bool Ok;                   // 有没有因为兜底而放弃
        public string Note = "";          // 中文说明（可直接打命令行）
    }

    /// <summary>整份剖面（所有环）的简化报告。</summary>
    public sealed class SimplifyReport
    {
        public int LoopsIn, LoopsOut, ArcsFlattened, SegmentsMerged;
        public double MaxDeviationMm;
        public bool Ok = true;
        public string Text = "";          // 一行可直接打在 CAD 命令行上的中文摘要
    }

    public static class ProfileSimplify
    {
        // bulge「等于 0」的判定阈值必须和 Contour.cs 一致（1e-12）：
        // 两边用不同阈值就会出现「这里当成直线、那里当成圆弧」的错位，面积算出来对不上。
        const double BulgeEps = 1e-12;
        const double GeomEps = 1e-9;

        const int DeviationSamples = 200;     // MaxDeviationMm 的采样点数（按弧长均匀）
        const double MaxAreaRate = 0.05;      // 兜底：面积变化率上限 5%
        const double TessStepDeg = 10.0;      // 自交检测时圆弧的离散步长
        const double DevTessStepDeg = 5.0;    // 算偏差时「简化后边界」的离散步长
        const double ParallelEps = 1e-9;      // 两条直线夹角正弦小于它 -> 视为平行

        // ================================================================ 公开 API

        /// <summary>
        /// 简化一个环。原环（loop）绝对不被修改；返回值里的 Loop 是一个新对象。
        /// </summary>
        public static SimplifyResult Simplify(ContourLoop loop, SimplifyOptions opt)
        {
            SimplifyResult r = new SimplifyResult();

            if (loop == null)
            {
                r.Ok = false;
                r.Note = "输入轮廓为 null，无法简化。";
                return r;
            }

            // 先把原环完整抄一份。注意 ContourLoop.Clone() 不复制 Depth/Parent（它只抄几何与
            // IsHole/Kind），而这两个字段恰恰是 CAD 端减腔要用的 —— 必须自己补。
            r.Loop = CloneLoop(loop);

            if (loop.Xs.Count != loop.Ys.Count || loop.Xs.Count != loop.Bs.Count)
            {
                r.Ok = false;
                r.Note = "顶点表长度不一致（Xs/Ys/Bs），输入本身已损坏，未简化。";
                return r;
            }

            // 0/1/2 点的环不是合法闭合轮廓（2 点 + bulge 理论上能表示半圆，但那不是
            // 我们抽取出来的东西）。这种输入一律不动，返回 Ok=false，让调用方自己决定。
            if (loop.Count < 3)
            {
                r.Ok = false;
                r.Note = "顶点数 " + loop.Count + "（少于 3），退化环不做简化。";
                return r;
            }

            if (opt == null) opt = new SimplifyOptions();
            if (!opt.Enabled)
            {
                r.Ok = true;
                r.Note = "简化未启用，原样返回。";
                return r;
            }

            double area0 = Contour.SignedArea(loop);
            if (Math.Abs(area0) < GeomEps)
            {
                r.Ok = false;
                r.Note = "原环面积接近 0，面积兜底判据不可用，放弃简化。";
                return r;
            }

            // 输入是否简单（不自交）。这个判断只做一次：
            //   - 输入简单 → 之后每一步只检查「被改到的那两段 vs 其余所有段」就够了
            //     （其余段的相对关系没变），复杂度从 O(n²) 降到 O(n)。
            //   - 输入本来就自交 → 基线就脏，逐点自交检查没有意义，直接关掉自交守卫，
            //     只靠面积/顶点数兜底。这比「因为输入脏就整个拒绝简化」更实用：
            //     真机图纸里的自交常常只是 1e-6 级的数值贴合，不是真的坏。
            ContourLoop work = CloneLoop(loop);
            bool inputSimple = !SelfIntersects(work, null);
            List<string> notes = new List<string>();
            if (!inputSimple) notes.Add("输入环本来就自交，已关闭逐点自交守卫");

            // ---------------------------------------------------------- 阶段 1：圆角直角化
            int arcsFlattened = 0;
            string why = "";
            if (!FlattenSmallArcs(work, opt, area0, inputSimple, ref arcsFlattened, notes, out why))
            {
                r.Ok = false;
                r.Loop = CloneLoop(loop);
                r.Note = "圆角直角化后兜底校验不通过（" + why + "），整环已回退到未简化。";
                return r;
            }

            // ---------------------------------------------------------- 阶段 2：共线合并
            int collinearRemoved = 0;
            if (!MergeCollinear(work, opt, area0, inputSimple, ref collinearRemoved, notes, out why))
            {
                r.Ok = false;
                r.Loop = CloneLoop(loop);
                r.Note = "共线合并后兜底校验不通过（" + why + "），整环已回退到未简化。";
                return r;
            }

            // ---------------------------------------------------------- 阶段 3：碎边合并
            int segsMerged = 0;
            if (!MergeTinySegments(work, opt, area0, inputSimple, ref segsMerged, notes, out why))
            {
                r.Ok = false;
                r.Loop = CloneLoop(loop);
                r.Note = "碎边合并后兜底校验不通过（" + why + "），整环已回退到未简化。";
                return r;
            }

            // ---------------------------------------------------------- 收尾：最终兜底 + 自检
            // 阶段内部已经逐步校验，这里再整体兜一次。理由：任何一个阶段的「最后一次」改动
            // 也可能踩线，而返回一个坏环的代价远大于多算一次面积。
            if (!CheckRing(work, area0, out why))
            {
                r.Ok = false;
                r.Loop = CloneLoop(loop);
                r.Note = "简化后兜底校验不通过（" + why + "），整环已回退到未简化。";
                return r;
            }

            r.MaxDeviationMm = MaxDeviationMm(loop, work);

            // 面积/周长可以重算（调用方也可以自己重算，这里填上省得每次再算一遍）；
            // IsHole/Depth/Parent/Kind 是「身份」，原样带过去，一个都不许变。
            work.Area = Contour.SignedArea(work);
            work.Perimeter = Contour.Perimeter(work);
            work.Closed = true;
            work.IsHole = loop.IsHole;
            work.Kind = loop.Kind;
            work.Depth = loop.Depth;
            work.Parent = loop.Parent;

            r.Loop = work;
            r.Ok = true;
            r.ArcsFlattened = arcsFlattened;
            r.SegmentsMerged = segsMerged;
            r.CollinearRemoved = collinearRemoved;

            StringBuilder sb = new StringBuilder();
            sb.Append("简化：顶点 ").Append(loop.Count).Append(" → ").Append(work.Count)
              .Append("，圆角直角化 ").Append(arcsFlattened).Append(" 处")
              .Append("，碎边合并 ").Append(segsMerged).Append(" 条")
              .Append("，共线点去掉 ").Append(collinearRemoved).Append(" 个")
              .Append("，最大偏差 ").Append(Report.Fmt(r.MaxDeviationMm, 3)).Append(" mm。");
            for (int i = 0; i < notes.Count; i++) sb.Append(notes[i]).Append("；");
            r.Note = sb.ToString();
            return r;
        }

        /// <summary>
        /// 对一整个 ContourData 里的所有环做简化。环的个数、顺序、IsHole、Depth、Parent
        /// 一一对应保持不变（CAD 端要靠 Parent 索引去减腔）。
        /// 原 ContourData 不被修改，返回一个新的。
        /// </summary>
        public static ContourData SimplifyAll(ContourData cd, SimplifyOptions opt, out SimplifyReport rep)
        {
            rep = new SimplifyReport();
            if (cd == null)
            {
                rep.Ok = false;
                rep.Text = "剖面为空（null），未简化。";
                return null;
            }
            if (cd.Loops == null)
            {
                rep.Ok = false;
                rep.Text = "剖面环表为空，未简化。";
                return null;
            }

            double netBefore = cd.NetArea;
            ContourData outCd = new ContourData();
            List<string> notes = new List<string>();
            bool ok = true;

            rep.LoopsIn = cd.Loops.Count;
            for (int i = 0; i < cd.Loops.Count; i++)
            {
                SimplifyResult r = Simplify(cd.Loops[i], opt);
                if (r.Loop == null)
                {
                    // Simplify 只有在输入为 null 时才可能不给 Loop；这里兜一下，绝不丢环。
                    r.Loop = CloneLoop(cd.Loops[i]);
                    r.Ok = false;
                    r.Note = "环为 null，原样保留。";
                }
                if (!r.Ok)
                {
                    ok = false;
                    notes.Add("环 " + i + " 回退：" + r.Note);
                }
                rep.ArcsFlattened += r.ArcsFlattened;
                rep.SegmentsMerged += r.SegmentsMerged;
                if (r.MaxDeviationMm > rep.MaxDeviationMm) rep.MaxDeviationMm = r.MaxDeviationMm;
                outCd.Loops.Add(r.Loop);
            }
            rep.LoopsOut = outCd.Loops.Count;

            // 身份字段（IsHole/Depth/Parent/Kind）在 Simplify 里已经逐个带过来了，所以这里
            // 用 Recompute(false) —— 传 false 表示「不要重新按几何判嵌套」，否则会把带过来的
            // Depth/Parent 冲掉，而这两个必须与简化前完全一致。
            outCd.Recompute(false);

            // 环守恒自检：这是交付给 CAD 之前最后一道闸。
            string detail = "";
            if (!StructurePreserved(cd, outCd, out detail))
            {
                ok = false;
                notes.Add(detail);
            }
            rep.Ok = ok;

            double rate = 0.0;
            if (Math.Abs(netBefore) > GeomEps)
                rate = (outCd.NetArea - netBefore) / Math.Abs(netBefore);

            StringBuilder sb = new StringBuilder();
            sb.Append("剖面简化：环 ").Append(rep.LoopsIn).Append(" → ").Append(rep.LoopsOut)
              .Append("，圆角直角化 ").Append(rep.ArcsFlattened).Append(" 处")
              .Append("，碎边合并 ").Append(rep.SegmentsMerged).Append(" 条")
              .Append("，最大偏差 ").Append(Report.Fmt(rep.MaxDeviationMm, 3)).Append(" mm")
              .Append("，净面积 ").Append(Report.Fmt(netBefore, 1)).Append(" → ")
              .Append(Report.Fmt(outCd.NetArea, 1)).Append(" mm²（")
              .Append(Report.Fmt(rate * 100.0, 2)).Append("%）");
            if (notes.Count > 0)
            {
                sb.Append("；");
                for (int i = 0; i < notes.Count; i++)
                {
                    if (i > 0) sb.Append("；");
                    sb.Append(notes[i]);
                }
            }
            if (!ok) sb.Insert(0, "[简化未完全生效] ");
            rep.Text = sb.ToString();
            return outCd;
        }

        /// <summary>
        /// 环守恒自检：简化前后环数、每个环的 IsHole / Depth / Parent（以及 Kind）是否一致。
        /// 这是「一个内腔都不能丢、顺序不能乱」的可执行定义。
        /// </summary>
        public static bool StructurePreserved(ContourData before, ContourData after, out string detail)
        {
            detail = "";
            if (before == null || after == null)
            {
                detail = "结构自检失败：剖面为空（null）。";
                return false;
            }
            int nb = (before.Loops == null) ? 0 : before.Loops.Count;
            int na = (after.Loops == null) ? 0 : after.Loops.Count;
            if (nb != na)
            {
                detail = "结构自检失败：环数 " + nb + " → " + na + "，环丢了。";
                return false;
            }
            for (int i = 0; i < nb; i++)
            {
                ContourLoop b = before.Loops[i];
                ContourLoop a = after.Loops[i];
                if (a == null)
                {
                    detail = "结构自检失败：第 " + i + " 个环为 null。";
                    return false;
                }
                if (b.IsHole != a.IsHole)
                {
                    detail = "结构自检失败：第 " + i + " 个环的 IsHole 变了（" + b.IsHole + " → " + a.IsHole + "）。";
                    return false;
                }
                if (b.Depth != a.Depth)
                {
                    detail = "结构自检失败：第 " + i + " 个环的 Depth 变了（" + b.Depth + " → " + a.Depth + "）。";
                    return false;
                }
                if (b.Parent != a.Parent)
                {
                    detail = "结构自检失败：第 " + i + " 个环的 Parent 变了（" + b.Parent + " → " + a.Parent + "）。";
                    return false;
                }
                if (b.Kind != a.Kind)
                {
                    detail = "结构自检失败：第 " + i + " 个环的 Kind 变了（" + b.Kind + " → " + a.Kind + "）。";
                    return false;
                }
            }
            detail = "结构自检通过：环数 " + na + "，内外环/深度/父环/类型逐环一致。";
            return true;
        }

        /// <summary>
        /// 简化前后「同位置最大偏差」：按弧长把原环均匀采样 200 个点，量每个点到简化后环
        /// 边界的最短距离，取最大值。
        /// 实现说明：简化后环的边界用 5° 离散折线近似（圆弧段本来就没有解析的点到弧距离，
        /// 5° 的内接折线误差远小于这个指标关心的量级）。这条只用于自检/回报，不参与兜底判定。
        /// </summary>
        public static double MaxDeviationMm(ContourLoop before, ContourLoop after)
        {
            if (before == null || after == null) return 0.0;
            if (before.Count < 2 || after.Count < 2) return 0.0;

            double total = Contour.Perimeter(before);
            if (total <= GeomEps) return 0.0;

            List<double> tess = Contour.Tessellate(after, DevTessStepDeg);
            if (tess.Count < 6) return 0.0;

            double worst = 0.0;
            double px, py;

            // ① 按弧长均匀采样 200 个点
            for (int k = 0; k < DeviationSamples; k++)
            {
                double s = total * ((double)k / (double)DeviationSamples);
                if (!PointOnLoopByLength(before, s, out px, out py)) continue;
                double d = DistToPolyline(tess, px, py);
                if (d > worst) worst = d;
            }

            // ② 再补「每段的中点」。
            // 为什么必须补：200 个等距点在 3000 mm 周长上的间距是 15 mm，而 0.3 mm 的圆角
            // 只有 1.5 mm 长 —— 会被等距采样整段跳过，指标直接报 0。而小圆角恰恰是直角化
            // 之后偏差最大的地方。补中点是为了让这条指标不至于因为采样漏掉小特征而说谎。
            for (int i = 0; i < before.Count; i++)
            {
                PointOnSegment(before, i, 0.5, out px, out py);
                double d = DistToPolyline(tess, px, py);
                if (d > worst) worst = d;
            }
            return worst;
        }

        // ================================================================ 阶段 1：圆角直角化

        /// <summary>
        /// 把半径小于阈值的圆弧替换成「前一段直线延长线 ∩ 后一段直线延长线」的尖角。
        ///
        /// 为什么要求前后两段都是直线：这个操作的本质是「用两条直线的交点替换圆弧」，
        /// 前后只要有一段还是圆弧，交点就没有意义（会把圆角改成另一种曲线，噪点更多）。
        /// 这种情况下的保守做法是保留原圆弧 —— 宁可留着圆角，也不许乱改。
        ///
        /// 为什么交点必须落在两条延长线上、且削掉的长度不超过邻边全长：
        /// 交点落在线段侧面（而不是延长线上）意味着两条邻边是「反向」的，硬改会让轮廓
        /// 自交或翻转；削掉的长度超过邻边全长意味着这个尖角会把整条邻边吃掉并反向，
        /// 结果同样是自交。这两种情况都放弃这一处（保留圆弧），不整环回退 ——
        /// 因为局部保守是安全的，只有「改完整个环不对了」才必须整环退回。
        /// </summary>
        static bool FlattenSmallArcs(ContourLoop L, SimplifyOptions opt, double area0, bool guardSelfIntersect,
                                     ref int count, List<string> notes, out string why)
        {
            why = "";
            int guard = 8 * L.Count + 64;
            int skipped = 0;

            bool changed = true;
            while (changed)
            {
                if (guard-- <= 0) break;   // 防御：绝不允许死循环
                changed = false;

                int n = L.Count;
                for (int i = 0; i < n; i++)
                {
                    if (Math.Abs(L.B(i)) < BulgeEps) continue;   // 不是圆弧
                    double R = ArcRadiusOf(L, i);
                    // 写成 !(R < 阈值) 而不是 R >= 阈值：R 可能是 NaN（退化弧），
                    // 两种写法在 NaN 上的行为不同，这里要的是「不确定就当不满足条件」。
                    if (!(R < opt.RadiusMinMm)) continue;

                    int ip = (i - 1 + n) % n;       // 前一段的起点（前一段 = ip -> i）
                    int inext = (i + 1) % n;        // 圆弧的终点（后一段 = inext -> inext2）
                    int inext2 = (i + 2) % n;

                    if (Math.Abs(L.B(ip)) > BulgeEps) continue;      // 前一段不是直线
                    if (Math.Abs(L.B(inext)) > BulgeEps) continue;   // 后一段不是直线

                    double t1, t2, cx, cy;
                    if (!LineIntersect(L.X(ip), L.Y(ip), L.X(i), L.Y(i),
                                       L.X(inext), L.Y(inext), L.X(inext2), L.Y(inext2),
                                       out t1, out t2, out cx, out cy))
                        continue;   // 两段平行/反方向，没有交点

                    // 交点必须落在前一段的延长线上、后一段的反向延长线上，且削掉的长度
                    // 不超过邻边全长；否则说明两条邻边「对不上」，硬改会自交或吃掉邻边。
                    bool inExtent = (t1 >= 1.0 - 1e-9) && (t1 - 1.0 <= 1.0)
                                 && (t2 <= 1e-9) && (-t2 <= 1.0);
                    if (!inExtent)
                    {
                        skipped++;
                        continue;
                    }

                    // —— 试做：备份 → 改 → 校验，失败就回滚这一处（备份是整环，代码简单到不会写错）
                    ContourLoop backup = CloneLoop(L);

                    L.Xs[i] = cx;
                    L.Ys[i] = cy;
                    L.Bs[i] = 0.0;                    // 交点之后那一段是直线
                    if (inext == 0)
                    {
                        L.Xs.RemoveAt(0); L.Ys.RemoveAt(0); L.Bs.RemoveAt(0);
                    }
                    else
                    {
                        L.Xs.RemoveAt(inext); L.Ys.RemoveAt(inext); L.Bs.RemoveAt(inext);
                    }

                    bool selfCross = false;
                    bool okRing = CheckRing(L, area0, out why);
                    if (okRing && guardSelfIntersect)
                    {
                        List<int> changedSegs = ChangedSegs(i, inext, n);
                        if (SelfIntersects(L, changedSegs))
                        {
                            okRing = false;
                            selfCross = true;
                            why = "这一处直角化会让轮廓自交";
                        }
                    }

                    if (!okRing)
                    {
                        CopyFrom(L, backup);
                        if (selfCross)
                        {
                            skipped++;                // 局部放弃（保留圆角），继续看下一个
                            continue;
                        }
                        return false;                 // 整环兜底不通过 -> 整环回退
                    }

                    count++;
                    changed = true;
                    break;                            // 顶点表变了，重新从头扫
                }
            }
            if (skipped > 0) notes.Add(skipped + " 处小圆角因交点越界或会自交保留原圆弧");
            return true;
        }

        // ================================================================ 阶段 2：共线合并

        /// <summary>
        /// 相邻两段都是直线、且夹角小于阈值时，去掉中间那个点。
        /// 注意判据是「方向的夹角」而不是「有符号转角的绝对值」：把 180° 的折返（尖刺）
        /// 也当成共线合并掉，等于把一根针剪掉 —— 那是结构，不是噪声。
        /// </summary>
        static bool MergeCollinear(ContourLoop L, SimplifyOptions opt, double area0, bool guardSelfIntersect,
                                   ref int count, List<string> notes, out string why)
        {
            why = "";
            if (opt.CollinearTolDeg <= 0.0) return true;   // 显式关掉（测试与排障用）
            double tolRad = opt.CollinearTolDeg * Math.PI / 180.0;
            int guard = 8 * L.Count + 64;
            int skipped = 0;

            bool changed = true;
            while (changed)
            {
                if (guard-- <= 0) break;
                changed = false;

                int n = L.Count;
                if (n <= 3) break;      // 少于 4 点再合并就成三角形了，没有意义

                for (int i = 0; i < n; i++)
                {
                    int ip = (i - 1 + n) % n;
                    int inx = (i + 1) % n;
                    if (Math.Abs(L.B(ip)) > BulgeEps) continue;   // 前一段不是直线
                    if (Math.Abs(L.B(i)) > BulgeEps) continue;    // 后一段不是直线

                    double ax = L.X(i) - L.X(ip), ay = L.Y(i) - L.Y(ip);
                    double bx = L.X(inx) - L.X(i), by = L.Y(inx) - L.Y(i);
                    double la = Math.Sqrt(ax * ax + ay * ay);
                    double lb = Math.Sqrt(bx * bx + by * by);
                    if (la < GeomEps || lb < GeomEps) continue;   // 零长段交给碎边环节处理

                    double dot = (ax * bx + ay * by) / (la * lb);
                    if (dot > 1.0) dot = 1.0;
                    if (dot < -1.0) dot = -1.0;
                    double ang = Math.Acos(dot);
                    if (!(ang <= tolRad)) continue;

                    ContourLoop backup = CloneLoop(L);
                    L.Xs.RemoveAt(i); L.Ys.RemoveAt(i); L.Bs.RemoveAt(i);

                    bool selfCross = false;
                    bool okRing = CheckRing(L, area0, out why);
                    if (okRing && guardSelfIntersect)
                    {
                        List<int> changedSegs = ChangedSegs(ip, i, n);
                        if (SelfIntersects(L, changedSegs))
                        {
                            okRing = false;
                            selfCross = true;
                            why = "这一处共线合并会让轮廓自交";
                        }
                    }

                    if (!okRing)
                    {
                        CopyFrom(L, backup);
                        if (selfCross)
                        {
                            skipped++;
                            continue;
                        }
                        return false;
                    }

                    count++;
                    changed = true;
                    break;
                }
            }
            if (skipped > 0) notes.Add(skipped + " 处共线点因会自交未合并");
            return true;
        }

        // ================================================================ 阶段 3：碎边合并

        /// <summary>
        /// 长度小于阈值的边：把它两端的点合成一个。合成的做法是
        /// **保留起点 P_i、丢掉终点 P_j**（而不是取中点）。
        ///
        /// 为什么不用中点：中点法每一步都让合并点离开两个原顶点各 length/2，而在一串
        /// 0.1mm 的碎边上这会一步步累积。实测（100×50 板 + 20 段锯齿碎边）中点法把
        /// 板子左上角的直边端点拖走了 0.306mm，于是整条 50mm 的直边跟着歪了 0.306mm、
        /// 面积丢了 8.1mm²（0.16%）。真实型材的直边是装配基准，这种「看起来很稳」的
        /// 中点法反而是错的。
        /// 保留起点则没有这个问题：存活顶点一动不动，只有被丢掉的 P_j 的位置消失
        /// （损失 ≤ EpsilonMm），与 P_i 相邻的那条邻边两个端点都没动，完全不变。
        ///
        /// 这是三条操作里最容易把轮廓搞坏的一条 —— 删一段等于把两条邻边接成一条，
        /// 一转向就可能穿过轮廓的其它部分。所以除了全局兜底以外，这里还有四道
        /// 局部守卫（都是「宁可留着碎边」）：
        ///   ① 环里只剩 3 个点时不再合并（再合就不是轮廓了）；
        ///   ② 只合并纯直线碎边 —— 圆弧碎边的弦一改弧就变了，收益极小、风险不小；
        ///   ③ 合并后新段不能退化成零长段（否则会出现重复点）；
        ///   ④ 新段方向不能翻转：从 jn 看，「指向 P_j」与「指向 P_i」夹角要 < 90°。
        /// 最后才是「删完自交就不删」的逐点自交检查。
        /// </summary>
        static bool MergeTinySegments(ContourLoop L, SimplifyOptions opt, double area0, bool guardSelfIntersect,
                                      ref int count, List<string> notes, out string why)
        {
            why = "";
            double eps = opt.EpsilonMm;
            if (eps <= 0.0) return true;
            int guard = 8 * L.Count + 64;
            int skipped = 0;

            bool changed = true;
            while (changed)
            {
                if (guard-- <= 0) break;
                changed = false;

                int n = L.Count;
                if (n <= 3) break;

                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    double dx = L.X(j) - L.X(i), dy = L.Y(j) - L.Y(i);
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    if (!(len < eps)) continue;

                    // ② 圆弧碎边不合并：弦一动弧就跟着变，收益极小、风险不小。
                    //    真正的「小圆弧」在阶段 1 已经按半径判据处理过了。
                    if (Math.Abs(L.B(i)) > BulgeEps) continue;
                    if (Math.Abs(L.B(j)) > BulgeEps) continue;

                    int jn = (j + 1) % n;

                    // ③ 合并后新段 i→jn 不能退化成零长段
                    if (!(Dist(L.X(i), L.Y(i), L.X(jn), L.Y(jn)) > GeomEps)) continue;

                    // ④ 方向守卫：从 jn 看，「指向被丢掉的 P_j」与「指向保留下来的 P_i」
                    //    必须同侧（夹角 < 90°、点积 > 0）。否则新段会反向折回，凭空造一个尖刺。
                    if (!SameSideDirection(L.X(jn), L.Y(jn), L.X(j), L.Y(j), L.X(i), L.Y(i)))
                    {
                        skipped++;
                        continue;
                    }

                    ContourLoop backup = CloneLoop(L);

                    // 保留 P_i、只删 P_j：P_i 的坐标和 bulge 一个字都不动。
                    // （前面已保证 B(i)==B(j)==0，所以没有任何弧信息需要搬家。）
                    if (j == 0)
                    {
                        L.Xs.RemoveAt(0); L.Ys.RemoveAt(0); L.Bs.RemoveAt(0);
                    }
                    else
                    {
                        L.Xs.RemoveAt(j); L.Ys.RemoveAt(j); L.Bs.RemoveAt(j);
                    }

                    bool selfCross = false;
                    bool okRing = CheckRing(L, area0, out why);
                    if (okRing && guardSelfIntersect)
                    {
                        List<int> changedSegs = ChangedSegs(i, j, n);
                        if (SelfIntersects(L, changedSegs))
                        {
                            okRing = false;
                            selfCross = true;
                            why = "这一处碎边合并会让轮廓自交";
                        }
                    }

                    if (!okRing)
                    {
                        CopyFrom(L, backup);
                        if (selfCross)
                        {
                            skipped++;            // 「如果删除后会让轮廓自交，就不要删」
                            continue;
                        }
                        return false;
                    }

                    count++;
                    changed = true;
                    break;
                }
            }
            // 有守卫拦住的地方要说出来：这些碎边是「为了不破坏结构而故意保留」的，
            // 打在 CAD 命令行上，用户才知道为什么轮廓没有变得更干净。
            if (skipped > 0) notes.Add(skipped + " 处碎边因会自交/邻边反向被保留");
            return true;
        }

        // ================================================================ 兜底校验

        /// <summary>
        /// 四条不变式（任何一条不满足 → 调用方必须整环回退）：
        ///   ① 环仍然闭合：顶点表是隐式闭合的，所以这里检查「坐标全是有限数 + 首末点不重复
        ///      + 顶点数 ≥ 3」，也就是没有把起点重复塞进表尾、没有 NaN。
        ///   ② 有符号面积的符号没变（逆时针还是逆时针）—— 翻面会让 CAD 端的减腔方向反过来。
        ///   ③ 面积变化率绝对值 < 5% —— 这条挡住的是「小改动累积成大变形」，
        ///      例如一串碎边连着塌掉半个凸台；单次改动看起来都很小，合起来就不对了。
        ///   ④ 顶点数 ≥ 3 —— 少于 3 个点不是环。
        /// 为什么必须是「整环回退」而不是「退回这一步」：不回退的话，坏掉的几何会留在
        /// 顶点表里当后续操作的输入，误差会一层层放大；而简化本来就是个可选的优化，
        /// 失败了退回原始轮廓，代价只是「慢一点」，不会产出坏实体。
        /// </summary>
        static bool CheckRing(ContourLoop L, double area0, out string why)
        {
            why = "";
            int n = L.Count;
            if (n < 3)
            {
                why = "顶点数 " + n + " 少于 3";
                return false;
            }
            for (int i = 0; i < n; i++)
            {
                double x = L.X(i), y = L.Y(i);
                if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y))
                {
                    why = "第 " + i + " 个顶点坐标不是有限数";
                    return false;
                }
            }
            double cdx = L.X(0) - L.X(n - 1), cdy = L.Y(0) - L.Y(n - 1);
            if (Math.Sqrt(cdx * cdx + cdy * cdy) < GeomEps)
            {
                why = "首末顶点重复（闭合环不该把起点再存一遍）";
                return false;
            }

            double a = Contour.SignedArea(L);
            if (Math.Abs(a) < GeomEps)
            {
                why = "简化后面积接近 0";
                return false;
            }
            if (Math.Sign(a) != Math.Sign(area0))
            {
                why = "有符号面积符号翻转（" + Report.Fmt(area0, 3) + " → " + Report.Fmt(a, 3) + "）";
                return false;
            }
            double rate = Math.Abs(a - area0) / Math.Abs(area0);
            if (rate >= MaxAreaRate)
            {
                why = "面积变化率 " + Report.Fmt(rate * 100.0, 2) + "% 超过 " + Report.Fmt(MaxAreaRate * 100.0, 0) + "%";
                return false;
            }
            return true;
        }

        // ================================================================ 自交检测

        /// <summary>
        /// 环是否自交。onlySegs == null 时全对比（用于一次性判断输入是否简单）；
        /// 传下标表时只检查「这些段 vs 其它所有段」—— 因为只有被改到的段可能产生新交点，
        /// 其余段之间的相对关系没变（前提是基线简单，调用方负责保证）。
        ///
        /// 圆弧按 TessStepDeg 离散成折线后再做严格穿越判定（端点相接、共线贴合都不算自交）：
        /// 共线贴合在真机图纸里是常见现象（两个环共边），把它判成自交会让守卫过度保守。
        /// </summary>
        static bool SelfIntersects(ContourLoop L, List<int> onlySegs)
        {
            int n = L.Count;
            if (n < 3) return false;

            List<double> px = new List<double>();
            List<double> py = new List<double>();
            List<int> src = new List<int>();
            BuildEdges(L, TessStepDeg, px, py, src);

            int m = src.Count;
            if (m < 3) return false;

            bool[] want = null;
            if (onlySegs != null)
            {
                want = new bool[n];
                for (int k = 0; k < onlySegs.Count; k++)
                {
                    int s = onlySegs[k];
                    if (s >= 0 && s < n) want[s] = true;
                }
            }

            for (int a = 0; a < m; a++)
            {
                for (int b = a + 1; b < m; b++)
                {
                    // 相邻段共享端点，不算自交
                    if (b == a + 1) continue;
                    if (a == 0 && b == m - 1) continue;
                    if (want != null && !want[src[a]] && !want[src[b]]) continue;

                    if (SegmentsCross(px[a * 2], py[a * 2], px[a * 2 + 1], py[a * 2 + 1],
                                      px[b * 2], py[b * 2], px[b * 2 + 1], py[b * 2 + 1]))
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 把环离散成「边表」：px/py 每两个数为一条边，src 记这条边来自环的第几段。
        /// 保留 src 是为了做「只检查被改动的段」这个优化。
        /// </summary>
        static void BuildEdges(ContourLoop L, double stepDeg,
                               List<double> px, List<double> py, List<int> src)
        {
            px.Clear(); py.Clear(); src.Clear();
            int n = L.Count;
            if (n == 0) return;

            double lastX = L.X(0), lastY = L.Y(0);
            List<double> xy = new List<double>();
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                xy.Clear();
                xy.Add(L.X(i)); xy.Add(L.Y(i));
                ArcMath.AppendPoints(xy, L.X(i), L.Y(i), L.X(j), L.Y(j), L.B(i), stepDeg);
                int pts = xy.Count / 2;
                for (int k = 1; k < pts; k++)
                {
                    double x = xy[k * 2], y = xy[k * 2 + 1];
                    px.Add(lastX); py.Add(lastY);
                    px.Add(x); py.Add(y);
                    src.Add(i);
                    lastX = x; lastY = y;
                }
            }
        }

        static double Orient(double ax, double ay, double bx, double by, double cx, double cy)
        {
            return (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
        }

        static int Sgn(double v)
        {
            if (v > 1e-12) return 1;
            if (v < -1e-12) return -1;
            return 0;
        }

        /// <summary>严格的「穿越」判定：端点相接、共线重叠都不算（那些在真机图纸里很常见）。</summary>
        static bool SegmentsCross(double ax, double ay, double bx, double by,
                                  double cx, double cy, double dx, double dy)
        {
            int o1 = Sgn(Orient(ax, ay, bx, by, cx, cy));
            int o2 = Sgn(Orient(ax, ay, bx, by, dx, dy));
            int o3 = Sgn(Orient(cx, cy, dx, dy, ax, ay));
            int o4 = Sgn(Orient(cx, cy, dx, dy, bx, by));
            return (o1 * o2 < 0) && (o3 * o4 < 0);
        }

        // ================================================================ 几何小工具

        /// <summary>由弦长与 bulge 反算圆弧半径（与 Contour.Perimeter 里的公式一致）。</summary>
        static double ArcRadiusOf(ContourLoop L, int i)
        {
            double b = L.B(i);
            if (Math.Abs(b) < BulgeEps) return 0.0;
            int j = (i + 1) % L.Count;
            double dx = L.X(j) - L.X(i), dy = L.Y(j) - L.Y(i);
            double c = Math.Sqrt(dx * dx + dy * dy);
            double th = 4.0 * Math.Atan(b);
            double s = Math.Abs(Math.Sin(th / 2.0));
            if (c < GeomEps || s < 1e-12) return 0.0;
            return c / (2.0 * s);
        }

        /// <summary>
        /// 两条无限长直线的交点。t1 是交点在 A→B 上的参数（0=A, 1=B），t2 同理在 C→D 上。
        /// 返回值 false 表示两线平行（含反向重合），没有唯一交点。
        /// </summary>
        static bool LineIntersect(double ax, double ay, double bx, double by,
                                  double cx, double cy, double dx, double dy,
                                  out double t1, out double t2, out double ix, out double iy)
        {
            t1 = 0; t2 = 0; ix = 0; iy = 0;
            double rx = bx - ax, ry = by - ay;
            double sx = dx - cx, sy = dy - cy;
            double lr = Math.Sqrt(rx * rx + ry * ry);
            double ls = Math.Sqrt(sx * sx + sy * sy);
            if (lr < GeomEps || ls < GeomEps) return false;

            double den = rx * sy - ry * sx;
            // 用相对判据（除以两边长度）而不是绝对判据：坐标动辄几千 mm，
            // 绝对阈值会把「几乎平行」的长边误判成「相交于很远的地方」。
            if (Math.Abs(den) <= ParallelEps * lr * ls) return false;

            double qx = cx - ax, qy = cy - ay;
            t1 = (qx * sy - qy * sx) / den;
            t2 = (qx * ry - qy * rx) / den;
            ix = ax + t1 * rx;
            iy = ay + t1 * ry;
            return true;
        }

        static double Dist(double ax, double ay, double bx, double by)
        {
            double dx = bx - ax, dy = by - ay;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>
        /// 从 (ox,oy) 出发，「指向 (ax,ay)」与「指向 (bx,by)」是否同侧（夹角 &lt; 90°）。
        /// 碎边合并时用它判断邻边有没有被改到反向。
        /// </summary>
        static bool SameSideDirection(double ox, double oy, double ax, double ay, double bx, double by)
        {
            double ux = ax - ox, uy = ay - oy;
            double vx = bx - ox, vy = by - oy;
            double lu = Math.Sqrt(ux * ux + uy * uy);
            double lv = Math.Sqrt(vx * vx + vy * vy);
            if (lu < GeomEps || lv < GeomEps) return false;
            return (ux * vx + uy * vy) > 0.0;
        }

        /// <summary>
        /// 删掉一个顶点之后，受影响的那两段在新顶点表里的下标。
        /// keptOldIdx = 合并后仍然保留的那个顶点的旧下标；removedOldIdx = 被删掉的旧下标。
        /// 「受影响的两段」= 以该保留顶点为终点的那一段 + 以它为起点的那一段。
        /// </summary>
        static List<int> ChangedSegs(int keptOldIdx, int removedOldIdx, int nOld)
        {
            int nNew = nOld - 1;
            int vi = (keptOldIdx < removedOldIdx) ? keptOldIdx : keptOldIdx - 1;
            if (vi < 0) vi += nNew;
            if (nNew <= 0) return new List<int>();
            List<int> segs = new List<int>(2);
            segs.Add((vi - 1 + nNew) % nNew);
            segs.Add(vi % nNew);
            return segs;
        }

        /// <summary>第 i 段的弧长（直线就是弦长，圆弧按 |R·θ|；与 Contour.Perimeter 同一套公式）。</summary>
        static double SegLength(ContourLoop L, int i)
        {
            int n = L.Count;
            int j = (i + 1) % n;
            double dx = L.X(j) - L.X(i), dy = L.Y(j) - L.Y(i);
            double c = Math.Sqrt(dx * dx + dy * dy);
            double b = L.B(i);
            if (Math.Abs(b) < BulgeEps) return c;
            double th0 = 4.0 * Math.Atan(b);
            double r0 = c / (2.0 * Math.Abs(Math.Sin(th0 / 2.0)));
            double segLen = Math.Abs(r0 * th0);
            return (segLen > GeomEps) ? segLen : 0.0;
        }

        /// <summary>
        /// 第 i 段上参数 t∈[0,1] 处的点。圆弧用与 ArcMath.AppendPoints 完全同一套公式
        /// （圆心 / 起始角 / bulge 符号），否则「采样点」和「离散折线」会落在不同的弧上，
        /// 偏差指标就没意义了。
        /// </summary>
        static void PointOnSegment(ContourLoop L, int i, double t, out double px, out double py)
        {
            int n = L.Count;
            int j = (i + 1) % n;
            double x0 = L.X(i), y0 = L.Y(i), x1 = L.X(j), y1 = L.Y(j), b = L.B(i);
            double dx = x1 - x0, dy = y1 - y0;
            double c = Math.Sqrt(dx * dx + dy * dy);
            if (t < 0) t = 0;
            if (t > 1) t = 1;

            if (Math.Abs(b) < BulgeEps || c < GeomEps)
            {
                px = x0 + dx * t;
                py = y0 + dy * t;
                return;
            }

            double th = 4.0 * Math.Atan(b);
            double mx = (x0 + x1) / 2.0, my = (y0 + y1) / 2.0;
            double nx = -dy / c, ny = dx / c;
            double h = c / (2.0 * Math.Tan(th / 2.0));
            double cx = mx + nx * h, cy = my + ny * h;
            double r = c / (2.0 * Math.Abs(Math.Sin(th / 2.0)));
            double a0 = Math.Atan2(y0 - cy, x0 - cx);
            double a = a0 + th * t;
            px = cx + r * Math.Cos(a);
            py = cy + r * Math.Sin(a);
        }

        /// <summary>按弧长取环上的点（弧长参数化与 Contour.Perimeter / ArcMath 同一套公式）。</summary>
        static bool PointOnLoopByLength(ContourLoop L, double s, out double px, out double py)
        {
            px = 0; py = 0;
            int n = L.Count;
            if (n < 2) return false;
            if (s < 0) s = 0;

            double acc = 0.0;
            for (int i = 0; i < n; i++)
            {
                double segLen = SegLength(L, i);
                if (s <= acc + segLen || i == n - 1)
                {
                    double t = (segLen > GeomEps) ? (s - acc) / segLen : 0.0;
                    PointOnSegment(L, i, t, out px, out py);
                    return true;
                }
                acc += segLen;
            }
            return false;
        }

        /// <summary>点到闭合折线边界的最短距离（逐边做点到线段距离取最小）。</summary>
        static double DistToPolyline(List<double> xy, double px, double py)
        {
            int n = xy.Count / 2;
            if (n < 2) return double.MaxValue;
            double best = double.MaxValue;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                double ax = xy[i * 2], ay = xy[i * 2 + 1];
                double bx = xy[j * 2], by = xy[j * 2 + 1];
                double dx = bx - ax, dy = by - ay;
                double l2 = dx * dx + dy * dy;
                double t = 0.0;
                if (l2 > 0.0) t = ((px - ax) * dx + (py - ay) * dy) / l2;
                if (t < 0.0) t = 0.0;
                if (t > 1.0) t = 1.0;
                double qx = ax + dx * t, qy = ay + dy * t;
                double ddx = px - qx, ddy = py - qy;
                double d = Math.Sqrt(ddx * ddx + ddy * ddy);
                if (d < best) best = d;
            }
            return best;
        }

        // ================================================================ 拷贝小工具

        /// <summary>
        /// 完整复制一个环。不用 ContourLoop.Clone() 的理由：它不复制 Depth / Parent，
        /// 而这两个字段是「这个空腔属于哪个外环」的唯一依据，丢了就等于减错腔。
        /// </summary>
        static ContourLoop CloneLoop(ContourLoop L)
        {
            if (L == null) return null;
            ContourLoop c = L.Clone();
            c.Depth = L.Depth;
            c.Parent = L.Parent;
            return c;
        }

        /// <summary>就地覆盖（保持列表对象不变，避免外部持有的引用失效）。</summary>
        static void CopyFrom(ContourLoop dst, ContourLoop src)
        {
            dst.Xs.Clear(); dst.Xs.AddRange(src.Xs);
            dst.Ys.Clear(); dst.Ys.AddRange(src.Ys);
            dst.Bs.Clear(); dst.Bs.AddRange(src.Bs);
            dst.Closed = src.Closed;
            dst.Area = src.Area;
            dst.Perimeter = src.Perimeter;
            dst.IsHole = src.IsHole;
            dst.Kind = src.Kind;
            dst.Depth = src.Depth;
            dst.Parent = src.Parent;
        }
    }
}
