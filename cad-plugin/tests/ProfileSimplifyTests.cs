// WindowStudio 插件 · 剖面轮廓简化（ProfileSimplify）离线自测
//
// 约定与 tests\ContourTests.cs 一致：
//   - /target:exe，不引用任何 AutoCAD 程序集，直接 csc 编译即可跑；
//   - stdout 只打 ASCII（PASS/FAIL/TOTAL/ALL PASS），完整中文报告写 UTF-8 文件，
//     因为控制台代码页不可靠，中文打到 stdout 会被吞成 '?'；
//   - 退出码：全部通过 0，有失败 1。
//
// 测试重点（对应产品纪律）：
//   外环 + 每一个内腔都不能丢、IsHole/Depth/Parent 不能变；小圆角可以直角化，大圆角不许动；
//   碎边合并必须过「不自交 / 不翻面 / 面积变化 < 5% / 顶点数 ≥ 3」四道兜底。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using WindowStudio.Core;

public static class ProfileSimplifyTests
{
    // 90° 圆弧的 bulge = tan(90°/4) = tan(22.5°) —— 和 ContourTests 里同一个常数
    const double QuarterBulge = 0.4142135623730951;
    const double TessDeg = 10.0;   // 测试侧离散步长（与产品代码无关，独立实现）

    static int passed = 0;
    static int failed = 0;
    static readonly List<string> FailedIds = new List<string>();
    static readonly StringBuilder Log = new StringBuilder();

    // ================================================================ 断言（中文进报告，ASCII 进 stdout）

    static void Check(string id, string cnDesc, bool ok, string detail)
    {
        if (ok) { passed++; Log.AppendLine("[PASS] " + id + "  " + cnDesc + "  :: " + detail); Console.WriteLine("PASS " + id); }
        else
        {
            failed++;
            FailedIds.Add(id);
            Log.AppendLine("[FAIL] " + id + "  " + cnDesc + "  :: " + detail);
            Console.WriteLine("FAIL " + id + " :: " + detail);
        }
    }

    static void Near(string id, string cnDesc, double got, double want, double tol)
    {
        bool ok = Math.Abs(got - want) <= tol;
        Check(id, cnDesc, ok,
              "got=" + Fmt(got, 6) + " want=" + Fmt(want, 6) + " tol=" + Fmt(tol, 6) +
              " diff=" + Fmt(got - want, 6));
    }

    static void Sec(string title)
    {
        Log.AppendLine();
        Log.AppendLine("## " + title);
        Console.WriteLine("-- " + title);
    }

    static string Fmt(double v, int dec)
    {
        return v.ToString("F" + dec.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    static void Metric(string key, string value)
    {
        string line = "METRIC " + key + " " + value;
        Log.AppendLine(line);
        Console.WriteLine(line);
    }

    // ================================================================ 造轮廓

    static ContourLoop Rect(double x, double y, double w, double h)
    {
        ContourLoop L = new ContourLoop();
        L.Add(x, y, 0);
        L.Add(x + w, y, 0);
        L.Add(x + w, y + h, 0);
        L.Add(x, y + h, 0);
        return L;
    }

    /// <summary>圆角矩形：四个角各一段 90° 圆弧，bulge 挂在圆弧起点上（与 DXF LWPOLYLINE 一致）。</summary>
    static ContourLoop RoundedRect(double x, double y, double w, double h, double r)
    {
        ContourLoop L = new ContourLoop();
        L.Add(x + r, y, 0);                 // 底边直线
        L.Add(x + w - r, y, QuarterBulge);  // 右下圆角（起点）
        L.Add(x + w, y + r, 0);             // 右边直线
        L.Add(x + w, y + h - r, QuarterBulge); // 右上圆角
        L.Add(x + w - r, y + h, 0);         // 顶边直线
        L.Add(x + r, y + h, QuarterBulge);  // 左上圆角
        L.Add(x, y + h - r, 0);             // 左边直线
        L.Add(x, y + r, QuarterBulge);      // 左下圆角
        return L;
    }

    /// <summary>20 条 0.1~0.14 mm 碎边组成的锯齿轮廓（型材端面常见的"毛边"）。</summary>
    static ContourLoop Sawtooth()
    {
        ContourLoop L = new ContourLoop();
        L.Add(0, 0, 0);
        for (int k = 1; k <= 19; k++)
        {
            double y = ((k % 2 == 1) ? 0.05 : -0.05);
            L.Add(0.1 * k, y, 0);
        }
        L.Add(2.0, 0, 0);
        L.Add(100, 0, 0);
        L.Add(100, 50, 0);
        L.Add(0, 50, 0);
        return L;
    }

    /// <summary>
    /// "发丝缝隙"轮廓：100×40 的板，从左边开一条 0.1 mm 宽、99 mm 深的密封槽。
    /// 槽上壁在 x=50 处有一个 0.08 mm 的折点（v5），槽底是一条 0.1 mm 的短边（v6→v7）。
    /// 这条短边就是"删了会自交"的那种碎边：删掉它要同时改两条邻边，而槽上壁还在折点上，
    /// 合并后的下壁会从上面穿过去。
    /// </summary>
    static ContourLoop Hairline()
    {
        ContourLoop L = new ContourLoop();
        L.Add(0, 0, 0);        // v0
        L.Add(100, 0, 0);      // v1
        L.Add(100, 40, 0);     // v2
        L.Add(0, 40, 0);       // v3
        L.Add(0, 19.96, 0);    // v4  槽上壁起点
        L.Add(50, 19.97, 0);   // v5  折点
        L.Add(99, 20.05, 0);   // v6  槽上壁终点
        L.Add(99, 19.95, 0);   // v7  槽底（短边 v6→v7 = 0.1 mm）
        L.Add(0, 19.95, 0);    // v8  槽下壁终点
        return L;
    }

    static ContourData Data(params ContourLoop[] loops)
    {
        ContourData cd = new ContourData();
        for (int i = 0; i < loops.Length; i++) cd.Loops.Add(loops[i]);
        cd.Recompute();      // 会自动做嵌套判定（MarkNesting），填 IsHole/Depth/Parent
        return cd;
    }

    // ================================================================ 测试侧独立几何（不调用产品简化代码）

    /// <summary>把环离散成闭合折线（测试侧独立实现，用来判自交）。</summary>
    static List<double> TessClosed(ContourLoop L)
    {
        List<double> xy = new List<double>();
        int n = L.Count;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            double x0 = L.X(i), y0 = L.Y(i);
            double x1 = L.X(j), y1 = L.Y(j);
            double b = L.B(i);
            xy.Add(x0); xy.Add(y0);
            if (Math.Abs(b) < 1e-12) continue;
            double dx = x1 - x0, dy = y1 - y0;
            double c = Math.Sqrt(dx * dx + dy * dy);
            if (c < 1e-12) continue;
            double th = 4.0 * Math.Atan(b);
            int steps = (int)Math.Ceiling(Math.Abs(th) * 180.0 / Math.PI / TessDeg);
            if (steps < 1) steps = 1;
            double r = c / (2.0 * Math.Abs(Math.Sin(th / 2.0)));
            double nx = -dy / c, ny = dx / c;
            double h = c / (2.0 * Math.Tan(th / 2.0));
            double cx = (x0 + x1) * 0.5 + nx * h;
            double cy = (y0 + y1) * 0.5 + ny * h;
            double a0 = Math.Atan2(y0 - cy, x0 - cx);
            for (int k = 1; k <= steps; k++)
            {
                double a = a0 + th * ((double)k / (double)steps);
                xy.Add(cx + r * Math.Cos(a));
                xy.Add(cy + r * Math.Sin(a));
            }
        }
        return xy;
    }

    static double Cr(double ax, double ay, double bx, double by, double cx, double cy)
    {
        return (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
    }

    static int Sgn(double v)
    {
        if (v > 1e-12) return 1;
        if (v < -1e-12) return -1;
        return 0;
    }

    /// <summary>严格穿越（端点相接/共线贴合不算自交，真机图纸里那太常见了）。</summary>
    static bool SegCross(double ax, double ay, double bx, double by,
                         double cx, double cy, double dx, double dy)
    {
        int o1 = Sgn(Cr(ax, ay, bx, by, cx, cy));
        int o2 = Sgn(Cr(ax, ay, bx, by, dx, dy));
        int o3 = Sgn(Cr(cx, cy, dx, dy, ax, ay));
        int o4 = Sgn(Cr(cx, cy, dx, dy, bx, by));
        return (o1 * o2 < 0) && (o3 * o4 < 0);
    }

    static bool HasSelfIntersection(ContourLoop L)
    {
        List<double> t = TessClosed(L);
        int m = t.Count / 2;
        if (m < 3) return false;
        for (int a = 0; a < m; a++)
        {
            for (int b = a + 2; b < m; b++)
            {
                if (a == 0 && b == m - 1) continue;   // 闭合环的首末边相邻
                int a2 = (a + 1) % m;                 // 边的终点：闭合环要取模，否则最后一条边越界
                int b2 = (b + 1) % m;
                if (SegCross(t[a * 2], t[a * 2 + 1], t[a2 * 2], t[a2 * 2 + 1],
                             t[b * 2], t[b * 2 + 1], t[b2 * 2], t[b2 * 2 + 1]))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 模拟"不做任何守卫就删碎边"的写法，用来证明守卫不是多余的。
    /// 删法与产品代码保持一致（保留起点、丢掉终点）—— 只有和产品同一种删法，
    /// 才能证明产品里那道「删完自交就不删」的守卫确实是必要的。
    /// </summary>
    static ContourLoop NaiveMergeTiny(ContourLoop src, double eps)
    {
        ContourLoop c = src.Clone();
        int n0 = c.Count;
        for (int i = 0; i < n0; i++)
        {
            int j = (i + 1) % n0;
            double dx = c.X(j) - c.X(i), dy = c.Y(j) - c.Y(i);
            if (Math.Sqrt(dx * dx + dy * dy) >= eps) continue;
            if (j == 0) { c.Xs.RemoveAt(0); c.Ys.RemoveAt(0); c.Bs.RemoveAt(0); }
            else { c.Xs.RemoveAt(j); c.Ys.RemoveAt(j); c.Bs.RemoveAt(j); }
            return c;
        }
        return c;
    }

    /// <summary>环的坐标/bulge 是否完全一致（用来验证"原环不动"）。</summary>
    static bool SameLoop(ContourLoop a, ContourLoop b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (Math.Abs(a.X(i) - b.X(i)) > 1e-12) return false;
            if (Math.Abs(a.Y(i) - b.Y(i)) > 1e-12) return false;
            if (Math.Abs(a.B(i) - b.B(i)) > 1e-12) return false;
        }
        return true;
    }

    static double Area(ContourLoop L)
    {
        return Contour.SignedArea(L);
    }

    static double RelChange(double beforeValue, double afterValue)
    {
        if (Math.Abs(beforeValue) < 1e-9) return 0.0;
        return Math.Abs(afterValue - beforeValue) / Math.Abs(beforeValue);
    }

    // ================================================================ 主流程

    public static int Main(string[] args)
    {
        string outDir = (args != null && args.Length > 0) ? args[0] : ".";
        string reportPath = Path.Combine(outDir, "ProfileSimplifyTests-report.txt");
        Log.AppendLine("ProfileSimplify 离线自测报告");

        try
        {
            RunAll();
        }
        catch (Exception ex)
        {
            Check("no-unexpected-exception", "测试过程没有抛未处理异常", false, ex.GetType().Name + ": " + ex.Message);
            Log.AppendLine(ex.ToString());
        }

        // ---------------------------------------------------------- 收尾
        int total = passed + failed;
        Console.WriteLine("TOTAL checks=" + total + " PASS=" + passed + " FAIL=" + failed);
        Log.AppendLine();
        Log.AppendLine("TOTAL checks=" + total + " PASS=" + passed + " FAIL=" + failed);
        if (failed == 0)
        {
            Console.WriteLine("ALL PASS");
            Log.AppendLine("ALL PASS");
        }
        else
        {
            Console.WriteLine("FAILED LIST:");
            Log.AppendLine("FAILED LIST:");
            for (int i = 0; i < FailedIds.Count; i++)
            {
                Console.WriteLine("  - " + FailedIds[i]);
                Log.AppendLine("  - " + FailedIds[i]);
            }
        }

        try
        {
            Directory.CreateDirectory(outDir);
            File.WriteAllText(reportPath, Log.ToString(), new UTF8Encoding(false));
            Console.WriteLine("REPORT " + reportPath);
        }
        catch (Exception ex)
        {
            Console.WriteLine("WARN report write failed: " + ex.Message);
        }

        Console.WriteLine(failed == 0 ? "RESULT ok" : "RESULT FAILED");
        return (failed == 0) ? 0 : 1;
    }

    static void RunAll()
    {
        SimplifyOptions def = new SimplifyOptions();

        // ------------------------------------------------------------ 1. 纯矩形：什么都不该变
        Sec("1 rect");
        {
            ContourLoop a = Rect(0, 0, 1000, 500);
            ContourLoop keep = a.Clone();
            SimplifyResult r = ProfileSimplify.Simplify(a, def);
            Check("rect-4pts", "1000×500 矩形简化后仍是 4 点", r.Loop.Count == 4, "count=" + r.Loop.Count);
            Near("rect-area", "矩形面积不变", r.Loop.Area, 500000.0, 1e-6);
            Near("rect-perim", "矩形周长不变", r.Loop.Perimeter, 3000.0, 1e-6);
            Check("rect-ok", "矩形简化 Ok=true", r.Ok, r.Note);
            Check("rect-src-untouched", "原环未被修改", SameLoop(a, keep), "顶点/B 逐项比对");
            Near("rect-dev", "矩形最大偏差≈0", r.MaxDeviationMm, 0.0, 1e-6);
        }

        // ------------------------------------------------------------ 2. 小圆角（r=0.3）→ 直角化
        Sec("2 small fillets 0.3mm");
        {
            ContourLoop b = RoundedRect(0, 0, 1000, 500, 0.3);
            ContourLoop keep = b.Clone();
            SimplifyResult r = ProfileSimplify.Simplify(b, def);
            Check("fillet03-4pts", "0.3 mm 圆角全部塌成尖角，顶点 8 → 4", r.Loop.Count == 4, "count=" + r.Loop.Count);
            Check("fillet03-count", "ArcsFlattened=4", r.ArcsFlattened == 4, "flattened=" + r.ArcsFlattened);
            // 圆角矩形面积 = w*h - (4-π)r² = 500000 - 0.0773，直角化后回到 500000
            Near("fillet03-area", "面积回到矩形值（误差 < 0.1 mm²）", r.Loop.Area, 500000.0, 0.1);
            Check("fillet03-simple", "直角化后不自交", !HasSelfIntersection(r.Loop), "测试侧独立自交判定");
            Check("fillet03-ok", "小圆角简化 Ok=true", r.Ok, r.Note);
            Check("fillet03-src-untouched", "原环未被修改（bulge 仍在）", SameLoop(b, keep), "顶点/B 逐项比对");
            // 0.3 mm 圆角直角化成尖角后，偏差最大处是 45° 方向的弧中点：
            //   dev = r - r/√2 = 0.3 × (1 - 0.70710678) = 0.087868 mm
            // 这条断言同时验证「偏差指标真的量到了小圆角」——早先版本按弧长均匀采样 200 点
            // 会整段跳过这个 1.5 mm 的圆角，指标虚报 0，这里就是它的回归测试。
            Near("fillet03-dev", "小圆角最大偏差 ≈ r-r/√2 = 0.0879 mm（±0.002）", r.MaxDeviationMm, 0.087868, 0.002);
            Metric("small-fillet", "verts=" + b.Count + "->" + r.Loop.Count +
                   " area=" + Fmt(Area(b), 4) + "->" + Fmt(r.Loop.Area, 4) +
                   " maxDev=" + Fmt(r.MaxDeviationMm, 4));
        }

        // ------------------------------------------------------------ 3. 大圆角（r=3）→ 一个都不许动
        Sec("3 big fillets 3mm");
        {
            ContourLoop c = RoundedRect(0, 0, 1000, 500, 3.0);
            SimplifyResult r = ProfileSimplify.Simplify(c, def);
            Check("fillet3-8pts", "3 mm 圆角保留，顶点数仍为 8", r.Loop.Count == 8, "count=" + r.Loop.Count);
            Check("fillet3-count", "ArcsFlattened=0", r.ArcsFlattened == 0, "flattened=" + r.ArcsFlattened);
            Check("fillet3-bulge", "圆角 bulge 原样保留", SameLoop(r.Loop, c), "顶点/B 逐项比对");
            Near("fillet3-area", "面积只差圆角半径造成的量，不变", r.Loop.Area, Area(c), 1e-6);
        }

        // ------------------------------------------------------------ 4. 带内腔（外环 + 内腔都带 0.3 mm 小圆角）
        Sec("4 cavity (outer + hole)");
        {
            ContourLoop outer = RoundedRect(0, 0, 1000, 500, 0.3);
            ContourLoop inner = RoundedRect(50, 50, 900, 400, 0.3);
            ContourData before = Data(outer, inner);

            SimplifyReport rep;
            ContourData after = ProfileSimplify.SimplifyAll(before, def, out rep);

            Check("cav-loops2", "环数仍然是 2（内腔一个都没丢）",
                  after.Loops.Count == 2, "count=" + after.Loops.Count);
            Check("cav-holeflag", "每个环的 IsHole 标记不变",
                  after.Loops[0].IsHole == before.Loops[0].IsHole &&
                  after.Loops[1].IsHole == before.Loops[1].IsHole,
                  "before=[" + before.Loops[0].IsHole + "," + before.Loops[1].IsHole + "] after=[" +
                  after.Loops[0].IsHole + "," + after.Loops[1].IsHole + "]");
            Check("cav-parent", "每个环的 Parent 不变",
                  after.Loops[0].Parent == before.Loops[0].Parent &&
                  after.Loops[1].Parent == before.Loops[1].Parent,
                  "before=[" + before.Loops[0].Parent + "," + before.Loops[1].Parent + "] after=[" +
                  after.Loops[0].Parent + "," + after.Loops[1].Parent + "]");
            Check("cav-depth", "每个环的 Depth 不变",
                  after.Loops[0].Depth == before.Loops[0].Depth &&
                  after.Loops[1].Depth == before.Loops[1].Depth,
                  "before=[" + before.Loops[0].Depth + "," + before.Loops[1].Depth + "] after=[" +
                  after.Loops[0].Depth + "," + after.Loops[1].Depth + "]");
            Check("cav-kind", "每个环的 Kind 不变",
                  after.Loops[0].Kind == before.Loops[0].Kind &&
                  after.Loops[1].Kind == before.Loops[1].Kind, "Kind 逐环一致");

            double outerBefore = Area(before.Loops[0]), outerAfter = Area(after.Loops[0]);
            double innerBefore = Area(before.Loops[1]), innerAfter = Area(after.Loops[1]);
            Check("cav-outer-area", "外层面积变化 < 5%", RelChange(outerBefore, outerAfter) < 0.05,
                  Fmt(outerBefore, 3) + " -> " + Fmt(outerAfter, 3));
            Check("cav-inner-area", "内层面积变化 < 5%", RelChange(innerBefore, innerAfter) < 0.05,
                  Fmt(innerBefore, 3) + " -> " + Fmt(innerAfter, 3));

            string detail;
            bool sp = ProfileSimplify.StructurePreserved(before, after, out detail);
            Check("cav-structure", "StructurePreserved 返回 true", sp, detail);
            Check("cav-rep-ok", "SimplifyReport.Ok=true", rep.Ok, rep.Text);
            Check("cav-rep-loops", "报告里环数 2 → 2", rep.LoopsIn == 2 && rep.LoopsOut == 2,
                  "in=" + rep.LoopsIn + " out=" + rep.LoopsOut);
            Check("cav-src-untouched", "原 ContourData 未被修改",
                  before.Loops.Count == 2 &&
                  Math.Abs(Area(before.Loops[0]) - outerBefore) < 1e-9 &&
                  Math.Abs(Area(before.Loops[1]) - innerBefore) < 1e-9, "环数/面积逐环一致");

            int vertsBefore = before.Loops[0].Count + before.Loops[1].Count;
            int vertsAfter = after.Loops[0].Count + after.Loops[1].Count;
            Metric("cavity", "loops=" + before.Loops.Count + "->" + after.Loops.Count +
                   " verts=" + vertsBefore + "->" + vertsAfter +
                   " facesEst=" + vertsBefore + "->" + vertsAfter +
                   " outerArea=" + Fmt(outerBefore, 3) + "->" + Fmt(outerAfter, 3) +
                   " innerArea=" + Fmt(innerBefore, 3) + "->" + Fmt(innerAfter, 3) +
                   " netArea=" + Fmt(before.NetArea, 3) + "->" + Fmt(after.NetArea, 3) +
                   " maxDev=" + Fmt(rep.MaxDeviationMm, 4));
            Log.AppendLine("REPORT_TEXT " + rep.Text);
        }

        // ------------------------------------------------------------ 5. 碎边锯齿
        Sec("5 sawtooth tiny segments");
        {
            ContourLoop saw = Sawtooth();
            double area0 = Area(saw);
            SimplifyResult r = ProfileSimplify.Simplify(saw, def);
            int removed = saw.Count - r.Loop.Count;
            Check("saw-reduce", "碎边明显减少（至少少 10 个点）", removed >= 10,
                  "verts " + saw.Count + " -> " + r.Loop.Count + " (少 " + removed + ")");
            Check("saw-area", "锯齿面积变化 < 5%", RelChange(area0, r.Loop.Area) < 0.05,
                  Fmt(area0, 4) + " -> " + Fmt(r.Loop.Area, 4));
            Check("saw-simple", "锯齿简化后不自交", !HasSelfIntersection(r.Loop), "测试侧独立自交判定");
            Check("saw-merged", "SegmentsMerged > 0", r.SegmentsMerged > 0, "merged=" + r.SegmentsMerged);

            // 回归测试（这一次是真实踩到的 bug）：碎边合取中点时，一串碎边会把相邻的
            // 结构角点一点点拖走 —— 实测板子的角点 (0,0) 被拖到 (0.306, -0.016)，
            // 于是 50 mm 的直边歪了 0.3 mm、面积丢了 8 mm²。改成「保留起点」后，
            // (0,0) 必须原封不动地留在结果里。
            bool cornerKept = false;
            for (int k = 0; k < r.Loop.Count; k++)
            {
                if (Math.Abs(r.Loop.X(k)) < 1e-9 && Math.Abs(r.Loop.Y(k)) < 1e-9) cornerKept = true;
            }
            Check("saw-corner-kept", "结构角点 (0,0) 原封不动（中点法会漂走 0.3 mm）",
                  cornerKept, "cornerKept=" + cornerKept);
            Metric("sawtooth", "verts=" + saw.Count + "->" + r.Loop.Count +
                   " merged=" + r.SegmentsMerged + " area=" + Fmt(area0, 4) + "->" + Fmt(r.Loop.Area, 4) +
                   " maxDev=" + Fmt(r.MaxDeviationMm, 4));
        }

        // ------------------------------------------------------------ 6. 退化输入
        Sec("6 degenerate input");
        {
            ContourLoop e0 = new ContourLoop();
            SimplifyResult r0 = ProfileSimplify.Simplify(e0, def);
            Check("deg-0pts", "0 点环不崩、Ok=false、不改原环",
                  r0 != null && r0.Loop != null && r0.Loop.Count == 0 && !r0.Ok && e0.Count == 0,
                  "Ok=" + r0.Ok + " count=" + (r0.Loop == null ? -1 : r0.Loop.Count));

            ContourLoop e1 = new ContourLoop();
            e1.Add(10, 20, 0);
            SimplifyResult r1 = ProfileSimplify.Simplify(e1, def);
            Check("deg-1pts", "1 点环不崩、Ok=false、不改原环",
                  r1.Loop != null && r1.Loop.Count == 1 && !r1.Ok &&
                  Math.Abs(e1.X(0) - 10) < 1e-12 && Math.Abs(e1.Y(0) - 20) < 1e-12,
                  "Ok=" + r1.Ok + " count=" + r1.Loop.Count);

            ContourLoop e2 = new ContourLoop();
            e2.Add(0, 0, 1.0);      // 两个半圆拼一个整圆：合法但只有 2 个点
            e2.Add(100, 0, 1.0);
            ContourLoop keep2 = e2.Clone();
            SimplifyResult r2 = ProfileSimplify.Simplify(e2, def);
            Check("deg-2pts", "2 点环不崩、Ok=false、不改原环",
                  r2.Loop != null && r2.Loop.Count == 2 && !r2.Ok && SameLoop(e2, keep2),
                  "Ok=" + r2.Ok + " count=" + r2.Loop.Count);

            SimplifyResult rn = ProfileSimplify.Simplify(null, def);
            Check("deg-null", "null 输入不崩、Ok=false", rn != null && !rn.Ok, rn == null ? "null" : rn.Note);

            SimplifyOptions off = new SimplifyOptions();
            off.Enabled = false;
            ContourLoop rr = RoundedRect(0, 0, 100, 50, 0.3);
            SimplifyResult ro = ProfileSimplify.Simplify(rr, off);
            Check("deg-disabled", "Enabled=false 时原样返回、Ok=true",
                  ro.Ok && SameLoop(ro.Loop, rr), "note=" + ro.Note);
        }

        // ------------------------------------------------------------ 7. 自交兜底（发丝缝隙）
        Sec("7 self-intersection guard");
        {
            ContourLoop hair = Hairline();
            Check("hair-input-simple", "前置：发丝缝隙轮廓本身不自交",
                  !HasSelfIntersection(hair), "测试侧独立自交判定");

            // 先证明这道守卫不是多余的：不做检查就删掉那条 0.1 mm 短边 -> 立刻自交
            ContourLoop naive = NaiveMergeTiny(hair, def.EpsilonMm);
            Check("hair-naive-crosses", "前置：盲目删碎边确实会自交（所以守卫是必须的）",
                  naive.Count == hair.Count - 1 && HasSelfIntersection(naive),
                  "naive.Count=" + naive.Count + " crosses=" + HasSelfIntersection(naive));

            // 关掉共线合并，让槽上壁的折点保留 -> 删短边必然穿过去 -> 必须放弃这一处
            SimplifyOptions noCol = new SimplifyOptions();
            noCol.CollinearTolDeg = 0.0;
            ContourLoop keep = hair.Clone();
            SimplifyResult r = ProfileSimplify.Simplify(hair, noCol);
            Check("hair-not-merged", "删了会自交的碎边没有被删（顶点数不变）",
                  r.Loop.Count == hair.Count, "count " + hair.Count + " -> " + r.Loop.Count);
            Check("hair-simple", "结果不自交", !HasSelfIntersection(r.Loop), "测试侧独立自交判定");
            Check("hair-guard-fired", "守卫确实触发了（是「不删」，而不是碰巧没删）",
                  r.Note.Contains("碎边") && r.Note.Contains("保留"), r.Note);
            Near("hair-area", "面积不变（要么不删、要么整环回退）", Area(r.Loop), Area(hair), 1e-6);
            Check("hair-src-untouched", "原环未被修改", SameLoop(hair, keep), "顶点/B 逐项比对");

            // 默认参数下先做共线合并、槽壁变直，短边就可以安全删掉了 —— 两种情况都不能产出坏环
            SimplifyResult rd = ProfileSimplify.Simplify(hair, def);
            Check("hair-default-simple", "默认参数下结果同样不自交",
                  !HasSelfIntersection(rd.Loop), "count=" + rd.Loop.Count + " ok=" + rd.Ok);
            Check("hair-default-area", "默认参数下面积变化 < 5%",
                  RelChange(Area(hair), rd.Loop.Area) < 0.05, Fmt(Area(hair), 4) + " -> " + Fmt(rd.Loop.Area, 4));
            Metric("hairline", "verts=" + hair.Count + "->noCol=" + r.Loop.Count + "/default=" + rd.Loop.Count +
                   " area=" + Fmt(Area(hair), 4) + "->" + Fmt(rd.Loop.Area, 4));
        }

        // ------------------------------------------------------------ 8. StructurePreserved 负例
        Sec("8 StructurePreserved negatives");
        {
            ContourData before = Data(Rect(0, 0, 100, 50), Rect(20, 10, 60, 30));
            SimplifyReport rep;
            ContourData good = ProfileSimplify.SimplifyAll(before, def, out rep);
            string detail;

            Check("sp-good", "正常简化的 StructurePreserved=true",
                  ProfileSimplify.StructurePreserved(before, good, out detail), detail);

            // 少一个环
            ContourData less = new ContourData();
            less.Loops.Add(good.Loops[0].Clone());
            string d1;
            Check("sp-missing", "少一个环 -> false",
                  !ProfileSimplify.StructurePreserved(before, less, out d1), d1);

            // Parent 被改
            ContourData badParent = new ContourData();
            badParent.Loops.Add(good.Loops[0].Clone());
            ContourLoop h = good.Loops[1].Clone();
            h.Parent = -1;
            h.Depth = 0;
            h.IsHole = false;
            badParent.Loops.Add(h);
            string d2, d3;
            Check("sp-parent", "Parent 被改 -> false",
                  !ProfileSimplify.StructurePreserved(before, badParent, out d2), d2);

            // IsHole 被改
            ContourData badFlag = new ContourData();
            badFlag.Loops.Add(good.Loops[0].Clone());
            ContourLoop h2 = good.Loops[1].Clone();
            h2.IsHole = !h2.IsHole;
            badFlag.Loops.Add(h2);
            Check("sp-holeflag", "IsHole 被改 -> false",
                  !ProfileSimplify.StructurePreserved(before, badFlag, out d3), d3);

            string d4;
            Check("sp-null", "null 剖面 -> false",
                  !ProfileSimplify.StructurePreserved(null, good, out d4), d4);
        }

        // ------------------------------------------------------------ 9. 大量内腔 + 圆角的压力样例（报告实测数字用）
        Sec("9 stress sample");
        {
            // 一个外环 + 6 个内腔，每个环都带 4 个 0.3 mm 圆角：模拟真实型材断面
            List<ContourLoop> loops = new List<ContourLoop>();
            loops.Add(RoundedRect(0, 0, 1000, 500, 0.3));
            for (int k = 0; k < 6; k++)
            {
                double x = 20 + (k % 3) * 320;
                double y = 20 + (k / 3) * 230;
                loops.Add(RoundedRect(x, y, 280, 190, 0.3));
            }
            ContourData before = new ContourData();
            for (int i = 0; i < loops.Count; i++) before.Loops.Add(loops[i]);
            before.Recompute();

            SimplifyReport rep;
            ContourData after = ProfileSimplify.SimplifyAll(before, def, out rep);
            Check("stress-loops", "7 个环全部保留",
                  after.Loops.Count == 7 && before.Loops.Count == 7, "count=" + after.Loops.Count);

            int vBefore = 0, vAfter = 0;
            for (int i = 0; i < before.Loops.Count; i++) vBefore += before.Loops[i].Count;
            for (int i = 0; i < after.Loops.Count; i++) vAfter += after.Loops[i].Count;

            bool allSimple = true;
            for (int i = 0; i < after.Loops.Count; i++)
                if (HasSelfIntersection(after.Loops[i])) allSimple = false;

            Check("stress-simple", "简化后 7 个环都不自交", allSimple, "测试侧独立自交判定");
            Check("stress-structure", "StructurePreserved=true", rep.Ok, rep.Text);
            Check("stress-netarea", "净面积变化 < 5%",
                  RelChange(before.NetArea, after.NetArea) < 0.05,
                  Fmt(before.NetArea, 3) + " -> " + Fmt(after.NetArea, 3));
            Metric("stress", "loops=" + before.Loops.Count + "->" + after.Loops.Count +
                   " verts=" + vBefore + "->" + vAfter + " facesEst=" + vBefore + "->" + vAfter +
                   " netArea=" + Fmt(before.NetArea, 3) + "->" + Fmt(after.NetArea, 3) +
                   " maxDev=" + Fmt(rep.MaxDeviationMm, 4));
            Log.AppendLine("REPORT_TEXT " + rep.Text);
        }
    }
}
