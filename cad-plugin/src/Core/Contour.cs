// WindowStudio 插件 · 内核层
// 剖面轮廓：中性 2D 表示 + 闭合缝合 + 内外环嵌套 + 序列化。
//
// 为什么这一层才是整个「数字资产」的本体：
//   资产必须能脱离 AutoCAD 存在 —— WorkBuddy 要能自己渲染同一根型材，而图纸文件里
//   往往只有一个 REGION（ACIS 实体），它的边界在文件层面根本不存在（只有 SAB 字节流）。
//   所以取轮廓的唯一办法是「复制一份 Region 再 Explode」，把结果曲线转成这里的中性表示。
//
// 顶点表示法与 DXF LWPOLYLINE 同构：每个顶点 (x, y, bulge)。
//   这样网页端已经写好的 bulge 离散化（window-studio/src/dxf.js）可以原样复用，
//   两端不会各写一套圆弧算法、也不会各自算出一个不一样的面积。
//   bulge = tan(θ/4)，θ 为圆弧圆心角；正 = 从起点到终点逆时针。
using System;
using System.Collections.Generic;

namespace WindowStudio.Core
{
    /// <summary>一段曲线（直线或圆弧）。spline 由 CAD 端离散成多段直线后进来。</summary>
    public sealed class Seg
    {
        public double X0, Y0, X1, Y1;
        public double Bulge;          // 0 = 直线；≠0 = 圆弧
        public string Kind = "line";  // line | arc | spline

        public Seg() { }
        public Seg(double x0, double y0, double x1, double y1, double bulge, string kind)
        {
            X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; Bulge = bulge; Kind = kind;
        }

        public double ChordLength
        {
            get { double dx = X1 - X0, dy = Y1 - Y0; return Math.Sqrt(dx * dx + dy * dy); }
        }

        public double Length
        {
            get
            {
                double c = ChordLength;
                if (Math.Abs(Bulge) < 1e-12) return c;
                double th = 4.0 * Math.Atan(Bulge);
                double r = c / (2.0 * Math.Abs(Math.Sin(th / 2.0)));
                return Math.Abs(r * th);
            }
        }
    }

    /// <summary>一个环（闭合或未闭合）。顶点与 bulge 同步增长。</summary>
    public sealed class ContourLoop
    {
        public List<double> Xs = new List<double>();
        public List<double> Ys = new List<double>();
        public List<double> Bs = new List<double>();

        public bool Closed = true;
        public double Area = 0;        // 有符号面积（正 = 逆时针）
        public double Perimeter = 0;   // mm
        public bool IsHole = false;
        public string Kind = "outer";  // outer | hole

        // 嵌套深度与父环下标（由 MarkNesting 填）。
        // 为什么必须记下来：一个部件里可能有好几个外环，每个外环各有自己的空腔；
        // CAD 端做布尔减时必须知道「这个空腔该从哪一个外环里减掉」，光有 IsHole 不够。
        // 深度 0 = 材料本体；1 = 空腔；2 = 腔里的另一块材料（例如隔热条）；以此类推。
        public int Depth = 0;
        public int Parent = -1;

        // 这一圈在 CAD 里是什么颜色（"#RRGGBB"，空串 = 没取到）。
        // 为什么记在【环】上而不是部件上：同一图层里可能画了颜色不同的几条多段线
        // （比如同层里一条灰铝、一条黑胶条），按图层取色会把它们抹成同一个颜色。
        // 3D 上色时侧壁取「离它最近的那一圈」的颜色，所以必须逐环保存。
        public string Color = "";

        public int Count { get { return Xs.Count; } }

        /// <summary>闭合环：段数 == 顶点数。</summary>
        public int SegmentCount { get { return Xs.Count; } }

        public void Add(double x, double y, double bulge) { Xs.Add(x); Ys.Add(y); Bs.Add(bulge); }

        public double X(int i) { return Xs[i]; }
        public double Y(int i) { return Ys[i]; }
        public double B(int i) { return Bs[i]; }

        public ContourLoop Clone()
        {
            ContourLoop L = new ContourLoop();
            L.Xs = new List<double>(Xs);
            L.Ys = new List<double>(Ys);
            L.Bs = new List<double>(Bs);
            L.Closed = Closed;
            L.Area = Area;
            L.Perimeter = Perimeter;
            L.IsHole = IsHole;
            L.Kind = Kind;
            L.Color = Color;
            return L;
        }
    }

    /// <summary>一个部件的剖面轮廓（外环 + 若干内环），外加它的包围盒。</summary>
    public sealed class ContourData
    {
        public List<ContourLoop> Loops = new List<ContourLoop>();

        public double MinU, MinV, MaxU, MaxV;
        public int SegmentCount;
        public double OuterArea;   // 外环面积之和
        public double HoleArea;    // 内环面积之和（正值）
        public double NetArea;     // OuterArea − HoleArea，应当 == Region.Area
        public bool IsValid;       // 至少一个外环
        public string Note = "";

        public int HoleCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < Loops.Count; i++) if (Loops[i].IsHole) n++;
                return n;
            }
        }

        /// <summary>按几何重算：有符号面积、周长、嵌套（内/外环）、包围盒、净面积。</summary>
        /// <param name="markNesting">
        /// 是否重新按嵌套深度判定内/外环。传 false 的场景：调用方已经用图层约定
        /// （WS-VOID / WS-MAT）人工干预过 IsHole，这里再按几何重判会把干预冲掉。
        /// 传 false 时 Depth / Parent 保留上一次的结果，只重算面积那一组。
        /// </param>
        public void Recompute(bool markNesting = true)
        {
            for (int i = 0; i < Loops.Count; i++)
            {
                Loops[i].Area = Contour.SignedArea(Loops[i]);
                Loops[i].Perimeter = Contour.Perimeter(Loops[i]);
            }
            if (markNesting) Contour.MarkNesting(this);

            SegmentCount = 0;
            OuterArea = 0;
            HoleArea = 0;
            for (int i = 0; i < Loops.Count; i++)
            {
                SegmentCount += Loops[i].SegmentCount;
                if (Loops[i].IsHole) HoleArea += Math.Abs(Loops[i].Area);
                else OuterArea += Math.Abs(Loops[i].Area);
            }
            NetArea = OuterArea - HoleArea;

            Bounds();
            IsValid = false;
            for (int i = 0; i < Loops.Count; i++)
                if (!Loops[i].IsHole && Loops[i].Count >= 3) { IsValid = true; break; }
        }

        void Bounds()
        {
            MinU = double.MaxValue; MinV = double.MaxValue;
            MaxU = -double.MaxValue; MaxV = -double.MaxValue;
            for (int i = 0; i < Loops.Count; i++)
            {
                ContourLoop L = Loops[i];
                for (int k = 0; k < L.Count; k++)
                {
                    double x = L.X(k), y = L.Y(k);
                    if (x < MinU) MinU = x;
                    if (x > MaxU) MaxU = x;
                    if (y < MinV) MinV = y;
                    if (y > MaxV) MaxV = y;
                }
            }
            if (Loops.Count == 0) { MinU = MinV = MaxU = MaxV = 0; }
        }

        /// <summary>整体平移（把剖面挪到以原点为左下角，便于渲染端归一化）。</summary>
        public void Translate(double dx, double dy)
        {
            for (int i = 0; i < Loops.Count; i++)
            {
                ContourLoop L = Loops[i];
                for (int k = 0; k < L.Count; k++) { L.Xs[k] += dx; L.Ys[k] += dy; }
                L.Area = Contour.SignedArea(L);
            }
            Bounds();
        }
    }

    /// <summary>
    /// 圆弧的基础数学。
    /// 注意类名：**不能叫 Arc** —— AutoCAD 自己有一个 Autodesk.AutoCAD.DatabaseServices.Arc
    /// （圆弧实体），CAD 侧任何一处「Arc ar = ent as Arc」都会变成 CS0104 二义性。
    /// </summary>
    public static class ArcMath
    {
        /// <summary>圆弧扇形面积（弦与弧之间那块，带符号）。bulge = tan(θ/4)。</summary>
        public static double SegmentArea(double chord, double bulge)
        {
            if (Math.Abs(bulge) < 1e-12 || chord <= 0) return 0.0;
            double b = bulge;
            double num = (1.0 + b * b) * (1.0 + b * b) * Math.Atan(b) - b * (1.0 - b * b);
            return chord * chord * num / (8.0 * b * b);
        }

        /// <summary>
        /// 把一段圆弧离散成折线（不含起点，含终点）。
        /// 圆心由弦中点沿「弦方向左法向」偏移 h = c / (2 tan(θ/2)) 得到；
        /// 从起点方位角起、按 θ 的符号扫过 θ —— 这样正 bulge 就是逆时针弧，
        /// 面积公式（Shoelace + 扇形面积）与离散结果完全一致。
        /// </summary>
        public static void AppendPoints(List<double> xy, double x0, double y0, double x1, double y1,
                                        double bulge, double maxStepDeg)
        {
            if (Math.Abs(bulge) < 1e-12) { xy.Add(x1); xy.Add(y1); return; }

            double c = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
            if (c < 1e-12) { xy.Add(x1); xy.Add(y1); return; }

            double th = 4.0 * Math.Atan(bulge);
            double mx = (x0 + x1) / 2.0, my = (y0 + y1) / 2.0;
            double nx = -(y1 - y0) / c, ny = (x1 - x0) / c;               // 弦方向左法向
            double h = c / (2.0 * Math.Tan(th / 2.0));                    // 有符号
            double cx = mx + nx * h, cy = my + ny * h;                    // 圆心

            double r = c / (2.0 * Math.Abs(Math.Sin(th / 2.0)));
            double a0 = Math.Atan2(y0 - cy, x0 - cx);

            if (maxStepDeg < 1.0) maxStepDeg = 1.0;
            int steps = (int)Math.Ceiling(Math.Abs(th) * 180.0 / Math.PI / maxStepDeg);
            if (steps < 1) steps = 1;

            for (int i = 1; i <= steps; i++)
            {
                double a = a0 + th * ((double)i / (double)steps);
                xy.Add(cx + r * Math.Cos(a));
                xy.Add(cy + r * Math.Sin(a));
            }
            // 末点用精确端点，避免累积误差造成缝合时对不上
            xy[xy.Count - 2] = x1;
            xy[xy.Count - 1] = y1;
        }
    }

    public static class Contour
    {
        // ---------------------------------------------------------------- 面积 / 周长

        /// <summary>有符号面积（正 = 逆时针）。直线环用鞋带公式，圆弧另加扇形面积项。</summary>
        public static double SignedArea(ContourLoop L)
        {
            int n = L.Count;
            if (n < 2) return 0.0;
            double s = 0.0;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                double x0 = L.X(i), y0 = L.Y(i), x1 = L.X(j), y1 = L.Y(j);
                s += x0 * y1 - x1 * y0;
                double c = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
                s += 2.0 * ArcMath.SegmentArea(c, L.B(i));
            }
            return 0.5 * s;
        }

        public static double Perimeter(ContourLoop L)
        {
            int n = L.Count;
            if (n < 2) return 0.0;
            double p = 0.0;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                double dx = L.X(j) - L.X(i), dy = L.Y(j) - L.Y(i);
                double c = Math.Sqrt(dx * dx + dy * dy);
                if (Math.Abs(L.B(i)) < 1e-12) p += c;
                else
                {
                    double th = 4.0 * Math.Atan(L.B(i));
                    double r = c / (2.0 * Math.Abs(Math.Sin(th / 2.0)));
                    p += Math.Abs(r * th);
                }
            }
            return p;
        }

        // ---------------------------------------------------------------- 离散 / 包含

        /// <summary>离散成折线，返回扁平的 [x0,y0,x1,y1,...]（闭合环末点已去重）。</summary>
        public static List<double> Tessellate(ContourLoop L, double maxStepDeg)
        {
            List<double> xy = new List<double>();
            int n = L.Count;
            if (n == 0) return xy;
            xy.Add(L.X(0)); xy.Add(L.Y(0));
            int last = L.Closed ? n : n - 1;
            for (int i = 0; i < last; i++)
            {
                int j = (i + 1) % n;
                ArcMath.AppendPoints(xy, L.X(i), L.Y(i), L.X(j), L.Y(j), L.B(i), maxStepDeg);
            }
            if (L.Closed && xy.Count >= 4)
            {
                double dx = xy[xy.Count - 2] - xy[0], dy = xy[xy.Count - 1] - xy[1];
                if (Math.Abs(dx) < 1e-9 && Math.Abs(dy) < 1e-9) { xy.RemoveAt(xy.Count - 1); xy.RemoveAt(xy.Count - 1); }
            }
            return xy;
        }

        /// <summary>射线法判断点是否在扁平折线内部（折线视为闭合）。</summary>
        public static bool PolyContains(List<double> xy, double px, double py)
        {
            int n = xy.Count / 2;
            if (n < 3) return false;
            bool inside = false;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = xy[i * 2], yi = xy[i * 2 + 1];
                double xj = xy[j * 2], yj = xy[j * 2 + 1];
                if (((yi > py) != (yj > py)) &&
                    (px < (xj - xi) * (py - yi) / (yj - yi) + xi))
                    inside = !inside;
            }
            return inside;
        }

        /// <summary>点是否在环内。</summary>
        public static bool Contains(ContourLoop L, double px, double py, double maxStepDeg)
        {
            return PolyContains(Tessellate(L, maxStepDeg), px, py);
        }

        /// <summary>
        /// 按嵌套深度判定内/外环：深度为偶数 → 外环（材料），奇数 → 内环（空腔）。
        /// 同时记下 Depth 与 Parent（最近的那个「深度 − 1」的包含环），CAD 端做布尔减要靠它。
        ///
        /// 代表点为什么要取多个再投票：环上的任意一点都可能正好落在另一个环的边界上，
        /// 射线法在那一点上会给出不稳定结果（真机图纸里两个环共边、相切的情形并不少见）。
        /// 单个代表点一次定生死太脆，改成沿折线均匀取几个点、取深度众数。
        /// </summary>
        public static void MarkNesting(ContourData cd)
        {
            const double step = 5.0;
            const int ProbeCount = 5;
            int n = cd.Loops.Count;

            // 缓存每个环的离散折线，避免 O(n²) 重复离散
            List<List<double>> polys = new List<List<double>>();
            for (int i = 0; i < n; i++) polys.Add(Tessellate(cd.Loops[i], step));

            // 代表点（每个环最多 ProbeCount 个）
            List<List<double>> probes = new List<List<double>>();
            for (int i = 0; i < n; i++)
            {
                List<double> pi = polys[i];
                List<double> ps = new List<double>();
                int pts = pi.Count / 2;
                if (pts >= 3)
                {
                    int take = Math.Min(ProbeCount, pts);
                    for (int k = 0; k < take; k++)
                    {
                        int idx = (int)((long)k * pts / take);
                        if (idx >= pts) idx = pts - 1;
                        ps.Add(pi[idx * 2]);
                        ps.Add(pi[idx * 2 + 1]);
                    }
                }
                probes.Add(ps);
            }

            // 包含矩阵：contains[j * n + i] = 环 j 的折线包含环 i 的代表点
            bool[] contains = new bool[n * n];

            for (int i = 0; i < n; i++)
            {
                List<double> pi = probes[i];
                if (pi.Count < 6) { cd.Loops[i].IsHole = false; cd.Loops[i].Kind = "outer"; cd.Loops[i].Depth = 0; cd.Loops[i].Parent = -1; continue; }

                int[] votes = new int[n + 1];
                for (int c = 0; c + 1 < pi.Count; c += 2)
                {
                    double px = pi[c], py = pi[c + 1];
                    int d = 0;
                    for (int j = 0; j < n; j++)
                    {
                        if (j == i) continue;
                        bool hit = PolyContains(polys[j], px, py);
                        if (hit) { contains[j * n + i] = true; d++; }
                    }
                    if (d > n) d = n;
                    votes[d]++;
                }
                // 取众数；平票时取较小的深度（保守：宁可当材料，也不要凭空挖掉一块）
                int bestDepth = 0, bestVotes = -1;
                for (int d = 0; d <= n; d++)
                {
                    if (votes[d] > bestVotes) { bestVotes = votes[d]; bestDepth = d; }
                }
                cd.Loops[i].Depth = bestDepth;
                cd.Loops[i].IsHole = ((bestDepth % 2) == 1);
                cd.Loops[i].Kind = cd.Loops[i].IsHole ? "hole" : "outer";
            }

            // 父环：所有「包含 i 且深度恰好比 i 少 1」的环里，面积最小的那个
            // （面积最小 = 套得最紧 = 真正的直接父环，而不是更外面的某一层）
            for (int i = 0; i < n; i++)
            {
                cd.Loops[i].Parent = -1;
                if (cd.Loops[i].Depth <= 0) continue;
                int want = cd.Loops[i].Depth - 1;
                int best = -1;
                double bestArea = double.MaxValue;
                for (int j = 0; j < n; j++)
                {
                    if (j == i) continue;
                    if (!contains[j * n + i]) continue;
                    if (cd.Loops[j].Depth != want) continue;
                    double ar = Math.Abs(cd.Loops[j].Area);
                    if (ar < bestArea) { bestArea = ar; best = j; }
                }
                cd.Loops[i].Parent = best;
            }
        }
    }

    // -------------------------------------------------------------------- 缝合

    /// <summary>把散落的曲线段缝合成闭合环（CAD 端 Explode 出来的就是一堆散段）。</summary>
    public static class ContourBuilder
    {
        /// <param name="tol">端点重合容差（mm）。</param>
        /// <param name="notes">缝合过程中的说明（未闭合的链会记在这里，便于 CAD 端回报给用户）。</param>
        public static List<ContourLoop> Stitch(List<Seg> segs, double tol, List<string> notes)
        {
            List<ContourLoop> loops = new List<ContourLoop>();
            if (segs == null || segs.Count == 0) return loops;
            if (tol <= 0) tol = 1e-3;

            bool[] used = new bool[segs.Count];
            int usedCount = 0;
            int openChains = 0;
            int degenerate = 0;
            int reversed = 0;
            double worstGap = 0.0;

            for (int start = 0; start < segs.Count; start++)
            {
                if (used[start]) continue;

                ContourLoop L = new ContourLoop();
                int idx = start;
                double firstX = segs[start].X0, firstY = segs[start].Y0;
                int guard = segs.Count + 2;

                while (guard-- > 0)
                {
                    Seg s = segs[idx];
                    L.Add(s.X0, s.Y0, s.Bulge);
                    used[idx] = true;
                    usedCount++;

                    // 回到起点 → 闭合
                    double dxc = s.X1 - firstX, dyc = s.Y1 - firstY;
                    if (L.Count >= 3 && Math.Abs(dxc) <= tol && Math.Abs(dyc) <= tol)
                    {
                        L.Closed = true;
                        break;
                    }

                    // 找下一段：起点贴近当前段终点的未用段。
                    // 正向优先；正着接不上时接受「反向」的段并就地翻转它 ——
                    // AutoCAD 的 Region.Explode 出来的散段方向是混着的（圆弧尤其如此，
                    // 一段 Arc 的法向朝哪由画图时的顺手方向决定），不做翻转就只能得到一堆断链。
                    int next = -1;
                    bool flip = false;
                    double best = double.MaxValue;
                    for (int k = 0; k < segs.Count; k++)
                    {
                        if (used[k]) continue;
                        double dx = segs[k].X0 - s.X1, dy = segs[k].Y0 - s.Y1;
                        double d = Math.Sqrt(dx * dx + dy * dy);
                        if (d <= tol && d < best) { best = d; next = k; flip = false; }
                    }
                    if (next < 0)
                    {
                        for (int k = 0; k < segs.Count; k++)
                        {
                            if (used[k]) continue;
                            double dx = segs[k].X1 - s.X1, dy = segs[k].Y1 - s.Y1;
                            double d = Math.Sqrt(dx * dx + dy * dy);
                            if (d <= tol && d < best) { best = d; next = k; flip = true; }
                        }
                    }
                    if (next < 0)
                    {
                        L.Closed = false;
                        double dx = s.X1 - firstX, dy = s.Y1 - firstY;
                        double gap = Math.Sqrt(dx * dx + dy * dy);
                        if (gap > worstGap) worstGap = gap;
                        break;
                    }
                    if (flip)
                    {
                        // 反向走同一段弧：圆心角取反 → bulge 取负；直线段 bulge 本来就是 0。
                        Seg t = segs[next];
                        double tx = t.X0, ty = t.Y0;
                        t.X0 = t.X1; t.Y0 = t.Y1;
                        t.X1 = tx; t.Y1 = ty;
                        t.Bulge = -t.Bulge;
                        reversed++;
                    }
                    idx = next;
                }

                if (guard <= 0) L.Closed = false;

                if (L.Closed && L.Count >= 3) loops.Add(L);
                else
                {
                    if (L.Count >= 2) openChains++;
                    else degenerate++;
                }
            }

            if (notes != null)
            {
                notes.Add("缝合：输入 " + segs.Count + " 段，闭合成 " + loops.Count + " 个环，"
                        + "未闭合链 " + openChains + " 个（最大缺口 " + Report.Fmt(worstGap, 3) + " mm），"
                        + "退化段 " + degenerate + " 个，反向段 " + reversed + " 个。");
                if (openChains > 0)
                    notes.Add("有未闭合链：图纸里的剖面轮廓不连续（常见于未能 EXPLODE 的图块或断线），"
                            + "请补全缺口后重跑，否则该部件不会被当成有效剖面。");
            }
            return loops;
        }

        /// <summary>合并相邻的重合顶点（Explode 结果常出现重复点），并去掉零长段。</summary>
        public static void MergeTiny(ContourLoop L, double tol)
        {
            if (L.Count < 2) return;
            List<double> xs = new List<double>(), ys = new List<double>(), bs = new List<double>();
            for (int i = 0; i < L.Count; i++)
            {
                if (xs.Count > 0)
                {
                    double dx = L.X(i) - xs[xs.Count - 1], dy = L.Y(i) - ys[ys.Count - 1];
                    if (Math.Sqrt(dx * dx + dy * dy) <= tol)
                    {
                        // 保留先出现的 bulge（它才带着弧信息）
                        continue;
                    }
                }
                xs.Add(L.X(i)); ys.Add(L.Y(i)); bs.Add(L.B(i));
            }
            if (L.Closed && xs.Count >= 3)
            {
                double dx = xs[0] - xs[xs.Count - 1], dy = ys[0] - ys[ys.Count - 1];
                if (Math.Sqrt(dx * dx + dy * dy) <= tol) { xs.RemoveAt(xs.Count - 1); ys.RemoveAt(ys.Count - 1); bs.RemoveAt(bs.Count - 1); }
            }
            L.Xs = xs; L.Ys = ys; L.Bs = bs;
        }
    }
}
