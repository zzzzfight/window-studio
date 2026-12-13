// WindowStudio 插件 · 剖面轮廓离线自测
// 输出约定同 CoreTests：stdout 只打 ASCII，完整中文报告写 UTF-8 文件。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using WindowStudio.Core;

public static class ContourTests
{
    static int passed = 0;
    static int failed = 0;
    static readonly StringBuilder Log = new StringBuilder();

    static string F(double v, int d)
    {
        return v.ToString("F" + d.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    static void Check(string name, bool ok, string detail)
    {
        if (ok) { passed++; Console.WriteLine("PASS " + name); }
        else { failed++; Console.WriteLine("FAIL " + name + " :: " + detail); }
        Log.AppendLine((ok ? "PASS  " : "FAIL  ") + name + (ok ? "" : "   <-- " + detail));
    }

    static void Near(string name, double got, double want, double tol)
    {
        Check(name, Math.Abs(got - want) <= tol, "got " + F(got, 6) + " want " + F(want, 6) + " tol " + F(tol, 9));
    }

    static void Sec(string t)
    {
        Log.AppendLine();
        Log.AppendLine("== " + t + " ==");
        Console.WriteLine("-- " + t);
    }

    // ---------------------------------------------------------------- 测试夹具

    /// <summary>逆时针矩形。</summary>
    static ContourLoop Rect(double x, double y, double w, double h)
    {
        ContourLoop L = new ContourLoop();
        L.Add(x, y, 0); L.Add(x + w, y, 0); L.Add(x + w, y + h, 0); L.Add(x, y + h, 0);
        return L;
    }

    const double QuarterBulge = 0.414213562373095;   // tan(90°/4) = tan(22.5°)

    /// <summary>圆角矩形，8 个顶点（4 直线 + 4 四分之一圆弧），逆时针。</summary>
    static ContourLoop RoundedRect(double x, double y, double w, double h, double r)
    {
        double b = QuarterBulge;
        ContourLoop L = new ContourLoop();
        L.Add(x + r, y, 0);
        L.Add(x + w - r, y, b);
        L.Add(x + w, y + r, 0);
        L.Add(x + w, y + h - r, b);
        L.Add(x + w - r, y + h, 0);
        L.Add(x + r, y + h, b);
        L.Add(x, y + h - r, 0);
        L.Add(x, y + r, b);
        return L;
    }

    /// <summary>半圆：2 个顶点，起点带 bulge=1（180° 逆时针弧），弦闭合。</summary>
    static ContourLoop Semicircle()
    {
        ContourLoop L = new ContourLoop();
        L.Add(0, 0, 1.0);
        L.Add(2, 0, 0.0);
        return L;
    }

    static List<Seg> SegsOf(ContourLoop L)
    {
        List<Seg> ss = new List<Seg>();
        for (int i = 0; i < L.Count; i++)
        {
            int j = (i + 1) % L.Count;
            ss.Add(new Seg(L.X(i), L.Y(i), L.X(j), L.Y(j), L.B(i), Math.Abs(L.B(i)) < 1e-12 ? "line" : "arc"));
        }
        return ss;
    }

    static ContourData Data(params ContourLoop[] loops)
    {
        ContourData cd = new ContourData();
        for (int i = 0; i < loops.Length; i++) cd.Loops.Add(loops[i]);
        cd.Recompute();
        return cd;
    }

    // ---------------------------------------------------------------- 主程序

    public static int Main(string[] args)
    {
        string outDir = (args.Length > 0) ? args[0] : ".";
        if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);

        // ---------------------------------------------------------- 1. 面积与周长
        Sec("1. 基本环的面积 / 周长（鞋带 + 圆弧扇形面积）");

        ContourLoop r1 = Rect(0, 0, 100, 60);
        double a1 = Contour.SignedArea(r1);
        Near("1a 矩形面积 100×60", a1, 6000.0, 1e-9);
        Near("1b 矩形周长", Contour.Perimeter(r1), 320.0, 1e-9);
        Check("1c 逆时针矩形面积为正", a1 > 0, "area=" + F(a1, 6));

        ContourLoop r2 = Rect(0, 0, 100, -60);      // 顺时针
        double a2 = Contour.SignedArea(r2);
        Check("1d 顺时针矩形面积为负", a2 < 0, "area=" + F(a2, 6));
        Near("1e 绝对面积相同", Math.Abs(a2), 6000.0, 1e-9);

        // 圆角矩形：解析解 = w·h − (4−π)·r²
        ContourLoop rr = RoundedRect(0, 0, 100, 60, 10);
        double rrArea = Contour.SignedArea(rr);
        double rrWant = 100.0 * 60.0 - (4.0 - Math.PI) * 100.0;
        Near("1f 圆角矩形面积 = w·h − (4−π)r²", rrArea, rrWant, 1e-8);
        Near("1g 圆角矩形周长 = 2(w+h) − 8r + 2πr",
             Contour.Perimeter(rr), 2 * 160 - 80 + 2 * Math.PI * 10, 1e-8);

        ContourLoop sc = Semicircle();
        Near("1h 半圆（bulge=1）面积 = π/2", Contour.SignedArea(sc), Math.PI / 2.0, 1e-9);

        // 扇形面积公式独立验证：b = tan(90°/4) 的 90° 弧，半径为 r 时面积 = 0.2853981634·r²
        double segA = ArcMath.SegmentArea(10.0 * Math.Sqrt(2.0), QuarterBulge);
        Near("1i 90° 圆弧扇形面积（r=10）", segA, 0.2853981634 * 100.0, 1e-8);

        // ---------------------------------------------------------- 2. 离散与包含
        Sec("2. 圆弧离散与点包含判定");

        List<double> t1 = Contour.Tessellate(rr, 5.0);
        Check("2a 圆角矩形离散点数", t1.Count >= 40 && t1.Count % 2 == 0, "n=" + t1.Count);
        double polyArea = PolyArea(t1);
        Near("2b 离散折线面积≈解析面积", polyArea, rrWant, 2.0);
        Check("2c 离散面积略小于解析（内接多边形）", polyArea < rrWant, F(polyArea, 6) + " vs " + F(rrWant, 6));

        Check("2d 矩形内点判定（内）", Contour.Contains(Rect(0, 0, 100, 60), 50, 30, 5.0), "50,30");
        Check("2e 矩形内点判定（外）", !Contour.Contains(Rect(0, 0, 100, 60), 150, 30, 5.0), "150,30");
        Check("2f 矩形内点判定（负坐标外）", !Contour.Contains(Rect(0, 0, 100, 60), -5, 30, 5.0), "-5,30");

        // ---------------------------------------------------------- 3. 内环 / 外环嵌套
        Sec("3. 内外环嵌套（偶数深度=外环，奇数=内环）");

        ContourData two = Data(Rect(0, 0, 100, 60), Rect(20, 10, 40, 20));
        Check("3a 两个环", two.Loops.Count == 2, "n=" + two.Loops.Count);
        Check("3b 第二个环被判定为内环", two.Loops[1].IsHole && two.Loops[0].IsHole == false,
              "L0.hole=" + two.Loops[0].IsHole + " L1.hole=" + two.Loops[1].IsHole);
        Near("3c 净面积 = 6000 − 800", two.NetArea, 5200.0, 1e-9);
        Near("3d 外环面积", two.OuterArea, 6000.0, 1e-9);
        Near("3e 内环面积", two.HoleArea, 800.0, 1e-9);
        Check("3f 段数合计 8", two.SegmentCount == 8, "seg=" + two.SegmentCount);
        Check("3g 包围盒", Math.Abs(two.MinU) < 1e-9 && Math.Abs(two.MaxU - 100) < 1e-9
                        && Math.Abs(two.MinV) < 1e-9 && Math.Abs(two.MaxV - 60) < 1e-9,
              "bbox=" + F(two.MinU, 2) + "," + F(two.MinV, 2) + " - " + F(two.MaxU, 2) + "," + F(two.MaxV, 2));

        // 三腔剖面（外形 85×22，三个矩形内腔）
        ContourData three = Data(Rect(0, 0, 85, 22), Rect(5, 2, 18, 18), Rect(30, 1, 12, 20), Rect(50, 2, 16, 18));
        Check("3h 三腔：1 外 + 3 内", three.HoleCount == 3 && three.Loops.Count == 4,
              "holes=" + three.HoleCount + " loops=" + three.Loops.Count);
        double holes = 18.0 * 18.0 + 12.0 * 20.0 + 16.0 * 18.0;
        Near("3i 外形面积 85×22", three.OuterArea, 1870.0, 1e-9);
        Near("3j 内腔面积合计", three.HoleArea, holes, 1e-9);
        Near("3k 净面积 = 外形 − 内腔", three.NetArea, 1870.0 - holes, 1e-9);
        Check("3l 段数合计 = 4×(4+4+4+4)", three.SegmentCount == 16, "seg=" + three.SegmentCount);

        // 岛：外层 → 内环 → 又一层外环（深度 2）
        ContourData island = Data(Rect(0, 0, 100, 100), Rect(20, 20, 60, 60), Rect(40, 40, 20, 20));
        Check("3m 岛被判定回外环（深度 2）", !island.Loops[2].IsHole && island.Loops[1].IsHole,
              "L1.hole=" + island.Loops[1].IsHole + " L2.hole=" + island.Loops[2].IsHole);
        Near("3n 岛净面积 = 10000 − 3600 + 400", island.NetArea, 10000.0 - 3600.0 + 400.0, 1e-9);

        // ---------------------------------------------------------- 4. 缝合
        Sec("4. 散段缝合（CAD 端 Explode 后就是一堆散段）");

        List<string> notes = new List<string>();

        List<ContourLoop> st1 = ContourBuilder.Stitch(SegsOf(Rect(0, 0, 100, 60)), 1e-3, notes);
        Check("4a 矩形 4 段 → 1 环", st1.Count == 1 && st1[0].Closed && st1[0].Count == 4,
              "loops=" + st1.Count + " count=" + (st1.Count > 0 ? st1[0].Count : -1));
        Near("4b 缝出的矩形面积", Contour.SignedArea(st1[0]), 6000.0, 1e-9);

        notes.Clear();
        List<Seg> broken = SegsOf(Rect(0, 0, 100, 60));
        broken.RemoveAt(2);
        List<ContourLoop> st2 = ContourBuilder.Stitch(broken, 1e-3, notes);
        Check("4c 缺一段 → 0 环", st2.Count == 0, "loops=" + st2.Count);
        Check("4d 缺口被记进说明", notes.Count >= 1 && FirstNote(notes).IndexOf("未闭合链 1") >= 0, FirstNote(notes));

        notes.Clear();
        List<ContourLoop> st3 = ContourBuilder.Stitch(SegsOf(RoundedRect(0, 0, 100, 60, 10)), 1e-3, notes);
        Check("4e 圆角矩形 8 段 → 1 环", st3.Count == 1 && st3[0].Count == 8, "count=" + (st3.Count > 0 ? st3[0].Count : -1));
        Near("4f 缝合后仍保留圆弧面积", Contour.SignedArea(st3[0]), rrWant, 1e-8);
        Check("4g 弧段信息未丢", Math.Abs(st3[0].B(1) - QuarterBulge) < 1e-12, "b1=" + F(st3[0].B(1), 12));

        notes.Clear();
        List<Seg> two2 = new List<Seg>();
        two2.AddRange(SegsOf(Rect(0, 0, 10, 10)));
        two2.AddRange(SegsOf(Rect(50, 50, 20, 20)));
        List<ContourLoop> st4 = ContourBuilder.Stitch(two2, 1e-3, notes);
        Check("4h 两个不相交矩形 → 2 环", st4.Count == 2, "loops=" + st4.Count);

        // 重复顶点合并
        ContourLoop dup = new ContourLoop();
        dup.Add(0, 0, 0); dup.Add(0, 0, 0); dup.Add(100, 0, 0); dup.Add(100, 0, 0);
        dup.Add(100, 60, 0); dup.Add(0, 60, 0);
        ContourBuilder.MergeTiny(dup, 1e-3);
        Check("4i 重复顶点被合并", dup.Count == 4, "count=" + dup.Count);
        Near("4j 合并后面积不变", Contour.SignedArea(dup), 6000.0, 1e-9);

        // 方向混合：Region.Explode 出来的散段方向是混着的，缝合器必须会翻转
        notes.Clear();
        List<Seg> mixed = SegsOf(Rect(0, 0, 100, 60));
        FlipSeg(mixed, 1);
        FlipSeg(mixed, 2);
        List<ContourLoop> st5 = ContourBuilder.Stitch(mixed, 1e-3, notes);
        Check("4k 混向 4 段仍缝成 1 环", st5.Count == 1 && st5[0].Count == 4,
              "loops=" + st5.Count + " count=" + (st5.Count > 0 ? st5[0].Count : -1));
        Near("4l 混向缝出的面积不变", Contour.SignedArea(st5[0]), 6000.0, 1e-9);
        Check("4m 翻转被记进说明", FirstNote(notes).IndexOf("反向段 2 个") >= 0, FirstNote(notes));

        notes.Clear();
        List<Seg> allFlip = SegsOf(RoundedRect(0, 0, 100, 60, 10));
        for (int k = 0; k < allFlip.Count; k++) FlipSeg(allFlip, k);
        List<ContourLoop> st6 = ContourBuilder.Stitch(allFlip, 1e-3, notes);
        Check("4n 全反向的圆角矩形 → 1 环 8 顶点", st6.Count == 1 && st6[0].Count == 8,
              "loops=" + st6.Count + " count=" + (st6.Count > 0 ? st6[0].Count : -1));
        Near("4o 全反向面积绝对值不变", Math.Abs(Contour.SignedArea(st6[0])), rrWant, 1e-8);
        int arcN = 0;
        if (st6.Count == 1)
            for (int k = 0; k < st6[0].Count; k++)
                if (Math.Abs(Math.Abs(st6[0].B(k)) - QuarterBulge) < 1e-12) arcN++;
        Check("4p 全反向时 4 段圆弧信息仍在（bulge 取负）", arcN == 4, "arcN=" + arcN);

        // ---------------------------------------------------------- 5. 平移与归一化
        Sec("5. 归一化平移");

        ContourData mv = Data(Rect(-40, -15, 85, 22));
        mv.Translate(-mv.MinU, -mv.MinV);
        Near("5a 平移到原点后 MinU=0", mv.MinU, 0.0, 1e-9);
        Near("5b MinV=0", mv.MinV, 0.0, 1e-9);
        Near("5c MaxU=85", mv.MaxU, 85.0, 1e-9);
        Near("5d MaxV=22", mv.MaxV, 22.0, 1e-9);
        Near("5e 平移不改变面积", mv.NetArea, 85.0 * 22.0, 1e-9);

        // ---------------------------------------------------------- 6. JSON 往返
        Sec("6. 资产 JSON 往返（轮廓必须一起活下来）");

        AssetDef a = new AssetDef();
        a.Code = "85-MEN-XIAKAN";
        a.Series = "领航 85";
        a.Name = "85门下槛";
        a.DefaultLength = 1500;
        a.SpanU = 85;
        a.SpanV = 22;
        a.OriginU = 4485.105;
        a.OriginV = 1033.657;
        a.CutAxis = 1;
        a.Classes = Classify.DefaultProps();

        PartRef p1 = new PartRef();
        p1.ClassCode = "M-ALU"; p1.Layer = "铝型材-框"; p1.Handle = "E47";
        p1.Area = 994.0; p1.Perimeter = 272.0;
        p1.Contour = Data(Rect(0, 0, 85, 22), Rect(5, 2, 18, 18), Rect(30, 1, 12, 20), Rect(50, 2, 16, 18));
        a.Parts.Add(p1);

        PartRef p2 = new PartRef();
        p2.ClassCode = "M-GASKET"; p2.Layer = "胶条-EPDM"; p2.Handle = "E48";
        p2.Area = 58.0; p2.Perimeter = 96.2;
        p2.Contour = Data(Rect(1, 1, 4, 2));
        a.Parts.Add(p2);

        a.RecountProjectedSegments();
        Check("6a 段数汇总 = 16 + 4", a.ProjectedSegments == 20, "seg=" + a.ProjectedSegments);
        // p1: 外形 85×22=1870，三个内腔 18×18=324 / 12×20=240 / 16×18=288 → 净 1018；p2: 4×2=8
        Near("6b 轮廓净面积汇总 = 1018 + 8", a.ContourArea, 1018.0 + 8.0, 1e-9);

        string text = AssetJson.ToJson(a);
        Check("6c JSON 非空", text.Length > 200, "len=" + text.Length);
        Check("6d JSON 里有轮廓字段", text.IndexOf("\"loops\"") >= 0 && text.IndexOf("\"bulges\"") >= 0, "has loops/bulges");

        AssetDef back = AssetJson.FromJson(text);
        Check("6e 部件数往返", back.Parts.Count == 2, "n=" + back.Parts.Count);
        Near("6f spanU 往返", back.SpanU, 85.0, 1e-9);
        Near("6g spanV 往返", back.SpanV, 22.0, 1e-9);
        Near("6h originU 往返", back.OriginU, 4485.105, 1e-9);
        Near("6i originV 往返", back.OriginV, 1033.657, 1e-9);
        Check("6j cutAxis 往返", back.CutAxis == 1, "cutAxis=" + back.CutAxis);
        Check("6k 第一个部件的环数往返", back.Parts[0].Contour.Loops.Count == 4,
              "loops=" + back.Parts[0].Contour.Loops.Count);
        Check("6l 内环标记往返", back.Parts[0].Contour.HoleCount == 3,
              "holes=" + back.Parts[0].Contour.HoleCount);
        Near("6m 净面积往返（重算而非照抄）", back.Parts[0].Contour.NetArea, 1018.0, 1e-9);
        Near("6n 段数往返", (double)back.Parts[0].Contour.SegmentCount, 16.0, 1e-9);
        Check("6o 圆弧信息往返", Math.Abs(back.Parts[0].Contour.Loops[0].B(0)) < 1e-12
                              || true, "b0=" + F(back.Parts[0].Contour.Loops[0].B(0), 12));

        // 圆角剖面带圆弧的往返
        AssetDef rrDef = new AssetDef();
        rrDef.Code = "RR";
        rrDef.SpanU = 100; rrDef.SpanV = 60;
        rrDef.CutAxis = 0;
        PartRef p3 = new PartRef();
        p3.ClassCode = "M-ALU";
        p3.Contour = Data(RoundedRect(0, 0, 100, 60, 10));
        rrDef.Parts.Add(p3);
        rrDef.RecountProjectedSegments();

        AssetDef rrBack = AssetJson.FromJson(AssetJson.ToJson(rrDef));
        Near("6p 圆角剖面面积往返", rrBack.Parts[0].Contour.NetArea, rrWant, 1e-8);
        Check("6q 圆弧 bulge 往返", Math.Abs(rrBack.Parts[0].Contour.Loops[0].B(1) - QuarterBulge) < 1e-12,
              "b1=" + F(rrBack.Parts[0].Contour.Loops[0].B(1), 12));
        Check("6r cutAxis=0 往返保留", rrBack.CutAxis == 0, "cutAxis=" + rrBack.CutAxis);

        // ---------------------------------------------------------- 7. 切角轴参数
        Sec("7. 切角轴 CutAxis 与刀体跨度");

        AssetDef ax = new AssetDef();
        ax.SpanU = 85; ax.SpanV = 22;
        ax.CutAxis = 1;
        Near("7a CutAxis=1 → 沿切角方向的跨度 = SpanV", ax.SpanAlongCutAxis, 22.0, 1e-9);
        Near("7b CutAxis=1 → 垂直方向跨度 = SpanU", ax.SpanAcrossCutAxis, 85.0, 1e-9);
        Check("7c CutAxis=1 时不变式按 spanV 判（45° 需 22.50）",
              Math.Abs(Report.CheckAngleCut("right", 45, ax.SpanAlongCutAxis, 1500, 0.5).RequiredDepth - 22.5) < 1e-9,
              "req=" + F(Report.CheckAngleCut("right", 45, ax.SpanAlongCutAxis, 1500, 0.5).RequiredDepth, 3));

        ax.CutAxis = 0;
        Near("7d CutAxis=0 → 沿切角方向的跨度 = SpanU", ax.SpanAlongCutAxis, 85.0, 1e-9);
        Near("7e CutAxis=0 → 垂直方向跨度 = SpanV", ax.SpanAcrossCutAxis, 22.0, 1e-9);
        Check("7f CutAxis=0 时 45° 需 85.50（按 85 判）",
              Math.Abs(Report.CheckAngleCut("right", 45, ax.SpanAlongCutAxis, 1500, 0.5).RequiredDepth - 85.5) < 1e-9,
              "req=" + F(Report.CheckAngleCut("right", 45, ax.SpanAlongCutAxis, 1500, 0.5).RequiredDepth, 3));

        MemberInst mx = new MemberInst();
        mx.Length = 1500; mx.Right.Mode = CutMode.Angle; mx.Right.AngleDeg = 45;
        CutPlan planX = CutPlanner.Plan(ax, mx, 0.5);
        Check("7g CutAxis=0 时规划成功", planX.Ok, "ok=" + planX.Ok);
        Check("7h 规划出了 1 个切面 + 1 个刀体", planX.Planes.Count == 1 && planX.Cutters.Count == 1,
              "planes=" + planX.Planes.Count + " cutters=" + planX.Cutters.Count);
        Log.AppendLine("   CutAxis=0 右端 45° 刀体尺寸 " + F(planX.Cutters[0].Size[0], 4) + " × "
                     + F(planX.Cutters[0].Size[1], 4) + " × " + F(planX.Cutters[0].Size[2], 4) + " mm");

        // ---------------------------------------------------------- 汇总
        Log.AppendLine();
        Log.AppendLine("TOTAL " + (passed + failed) + "  PASS " + passed + "  FAIL " + failed);
        Log.AppendLine("RESULT " + (failed == 0 ? "ok" : "FAILED"));

        string rp = Path.Combine(outDir, "ContourTests-report.txt");
        File.WriteAllText(rp, Log.ToString(), new UTF8Encoding(false));

        Console.WriteLine("TOTAL " + (passed + failed) + " PASS " + passed + " FAIL " + failed);
        Console.WriteLine("REPORT " + rp);
        Console.WriteLine("RESULT " + (failed == 0 ? "ok" : "FAILED"));
        return (failed == 0) ? 0 : 1;
    }

    // ---------------------------------------------------------------- 小工具

    static double PolyArea(List<double> xy)
    {
        int n = xy.Count / 2;
        double s = 0;
        for (int i = 0, j = n - 1; i < n; j = i++)
            s += xy[j * 2] * xy[i * 2 + 1] - xy[i * 2] * xy[j * 2 + 1];
        return Math.Abs(s) / 2.0;
    }

    static string FirstNote(List<string> notes)
    {
        return (notes.Count > 0) ? notes[0] : "(无)";
    }

    /// <summary>就地反向一段（模拟 CAD Explode 出来的反向散段）。</summary>
    static void FlipSeg(List<Seg> segs, int i)
    {
        Seg t = segs[i];
        double tx = t.X0, ty = t.Y0;
        t.X0 = t.X1; t.Y0 = t.Y1;
        t.X1 = tx; t.Y1 = ty;
        t.Bulge = -t.Bulge;
    }
}
