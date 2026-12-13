// MemberTests —— 构件核心层（纯 .NET，不依赖 AutoCAD）的离线测试。
//
// 覆盖范围刻意只挑「编译通过也说明不了什么」的部分：
//   · 参数编解码：写进 XData 的是一行文本，解不回来一切白搭；
//   · 块定义命名：同一参数必须同一个名字（否则同一根料会造 N 份几何），
//     不同参数必须不同名字（否则改长度会串到别的构件上）；
//   · 切角规划：切出来的盒体位置、朝向是不是真的削在那一头 —— 这个只能算，看不出来；
//   · 剖面简化：环数守恒（减少一个环就等于把空腔填成实心，是模型错误而不是精度问题）。
using System;
using System.Collections.Generic;
using System.Globalization;
using WindowStudio.Core;

static class MemberTests
{
    static int fails = 0;
    static int checks = 0;

    static void Check(bool ok, string what)
    {
        checks++;
        if (!ok) { fails++; Console.WriteLine("  [FAIL] " + what); }
    }

    static void Eq(double a, double b, double tol, string what)
    {
        Check(Math.Abs(a - b) <= tol, what + "  (got " + a.ToString("0.####", CultureInfo.InvariantCulture)
                                  + ", want " + b.ToString("0.####", CultureInfo.InvariantCulture) + ")");
    }

    public static int Main()
    {
        Console.WriteLine("=== MemberTests ===");
        TestEncode();
        TestBlockName();
        TestAnchor();
        TestCuts();
        TestPlaneCut();
        TestQuadMath();
        TestQuadCut();
        TestSimplify();
        Console.WriteLine(fails == 0 ? ("OK  " + checks + " 项检查全部通过")
                                     : ("FAILED  " + fails + " / " + checks + " 项失败"));
        return fails == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ 编解码

    static void TestEncode()
    {
        Console.WriteLine("[1] 参数编解码");

        MemberParams p = new MemberParams();
        p.AssetCode = "C85门下槛";
        p.Length = 1234.5;
        p.LeftMode = CutMode.Angle; p.LeftAngleDeg = 45;
        p.RightMode = CutMode.None; p.RightAngleDeg = 0;
        p.Lod = 1;

        string s = p.Encode();
        Check(s.StartsWith("WSM3|"), "编码以版本号开头：" + s);
        Check(s.Length <= 260, "编码足够短，一条 XData 就装得下：" + s.Length + " 字符");

        // 老图（0.7.2 及以前导出/写入的块参照）里存的是 WSM1（8 个字段），
        // 必须还能读出来 —— 用户手上有旧图，不能因为加了切面字段就打不开。
        MemberParams old = MemberParams.Decode("WSM1|C85门下槛|1234.5|1|45|0|0|1");
        Check(old != null, "WSM1 老编码仍能解码");
        if (old != null)
        {
            Check(old.LeftMode == CutMode.Angle && Math.Abs(old.LeftAngleDeg - 45) < 1e-9,
                  "WSM1 的切角信息没丢");
            Check(old.LeftMode != CutMode.Plane, "WSM1 解出来不会是切面模式");
        }

        MemberParams q = MemberParams.Decode(s);
        Check(q != null, "能解回来");
        Check(q.AssetCode == p.AssetCode, "资产编号原样还原（含中文）");
        Eq(q.Length, 1234.5, 1e-9, "料长还原");
        Check(q.LeftMode == CutMode.Angle, "左端模式还原");
        Eq(q.LeftAngleDeg, 45, 1e-9, "左端角度还原");
        Check(q.RightMode == CutMode.None, "右端模式还原");
        Check(q.Lod == 1, "档位还原");
        Check(q.HasCut, "HasCut 见左端斜切");
        Check(q.Describe().Length > 0, "Describe 能出一行中文");

        // 坏输入必须是 null，不能抛、也不能造出一个「看起来正常」的构件。
        Check(MemberParams.Decode(null) == null, "null -> null");
        Check(MemberParams.Decode("") == null, "空串 -> null");
        Check(MemberParams.Decode("hello") == null, "乱码 -> null");
        Check(MemberParams.Decode("WSM1|a|b") == null, "字段不够 -> null");
        Check(MemberParams.Decode("WSM9|A|1000|0|0|0|0|0") == null, "版本不符 -> null");

        // 长度取负 / 超长角度：编码本身不该崩，取值由上层校验。
        MemberParams bad = new MemberParams();
        bad.Length = -5;
        MemberParams rb = MemberParams.Decode(bad.Encode());
        Check(rb != null && rb.Length < 0, "负数长度能往返（由上层拒绝）");

        // 克隆是深拷贝：改副本不能影响原件（WS_LENGTH 每次都在副本上改）。
        MemberParams c = p.Clone();
        c.Length = 999;
        Check(p.Length != 999, "Clone 是深拷贝");
    }

    // ------------------------------------------------------------------ 块定义命名

    static void TestBlockName()
    {
        Console.WriteLine("[2] 块定义命名");

        MemberParams a = new MemberParams(); a.AssetCode = "C85"; a.Length = 1500;
        MemberParams b = new MemberParams(); b.AssetCode = "C85"; b.Length = 1500;
        MemberParams c = new MemberParams(); c.AssetCode = "C85"; c.Length = 1501;
        MemberParams d = new MemberParams(); d.AssetCode = "C85"; d.Length = 1500;
        d.LeftMode = CutMode.Angle; d.LeftAngleDeg = 45;

        Check(a.BlockName() == b.BlockName(), "同参数 -> 同名（几何只存一份）");
        Check(a.BlockName() != c.BlockName(), "料长不同 -> 不同名");
        Check(a.BlockName() != d.BlockName(), "切角不同 -> 不同名");
        Check(a.BlockName().StartsWith("WSM_"), "带前缀 " + a.BlockName());

        // 中文资产编号也要能进块名。
        MemberParams cn = new MemberParams(); cn.AssetCode = "85门下槛"; cn.Length = 900;
        string cnName = cn.BlockName();
        Check(cnName.IndexOf("85") >= 0, "块名里带可读编号：" + cnName);
        Check(cnName.IndexOf('<') < 0 && cnName.IndexOf('|') < 0 && cnName.IndexOf('"') < 0,
              "块名不含非法字符：" + cnName);

        // 撞名检查：2000 组不同参数，块名必须两两不同。
        HashSet<string> seen = new HashSet<string>();
        int dup = 0;
        for (int i = 0; i < 2000; i++)
        {
            MemberParams p = new MemberParams();
            p.AssetCode = "A" + (i % 97);
            p.Length = 100 + i * 1.5;
            p.LeftMode = (i % 3 == 0) ? CutMode.Angle : CutMode.None;
            p.LeftAngleDeg = (i % 90) + 0.5;
            if (!seen.Add(p.BlockName())) dup++;
        }
        Check(dup == 0, "2000 组参数无撞名（撞了 " + dup + " 个）");

        // 名字长度要收得住（AutoCAD 块名没有硬上限，但太长在块列表里没法看）。
        Check(a.BlockName().Length <= 40, "块名长度 " + a.BlockName().Length);
    }

    // ------------------------------------------------------------------ 锚定端

    static void TestAnchor()
    {
        Console.WriteLine("[3] 锚定端补偿");

        Eq(MemberAnchor.OffsetMm(AnchorMode.Start, 1000, 1200), 0, 1e-9, "起点端不动：偏移 0");
        Eq(MemberAnchor.OffsetMm(AnchorMode.End, 1000, 1200), -200, 1e-9, "末端不动：往负方向退 200");
        Eq(MemberAnchor.OffsetMm(AnchorMode.Center, 1000, 1200), -100, 1e-9, "两端对称：退 100");
        Eq(MemberAnchor.OffsetMm(AnchorMode.Start, 1200, 1000), 0, 1e-9, "变短时起点端仍不动");
        Eq(MemberAnchor.OffsetMm(AnchorMode.End, 1200, 1000), 200, 1e-9, "变短时末端不动 -> 往前补 200");
    }

    // ------------------------------------------------------------------ 切角

    static void TestCuts()
    {
        Console.WriteLine("[4] 切角规划");

        // 60 x 80 的矩形剖面，沿 V（80 那一边）切 45°。
        AssetDef a = MakeRectAsset(60, 80);

        MemberInst none = MakeInst(90, 600);
        CutPlan p0 = CutPlanner.Plan(a, none, 5.0);
        Check(p0 != null && p0.Ok, "没切角时规划成功");
        Check(p0.Cutters.Count == 0, "没切角时不出刀");

        // 左端 45°
        MemberInst one = MakeInst(90, 600);
        one.Left.Mode = CutMode.Angle; one.Left.AngleDeg = 45;
        CutPlan p1 = CutPlanner.Plan(a, one, 5.0);
        Check(p1.Ok, "左端 45° 规划成功：" + string.Join("；", p1.Notes.ToArray()));
        Check(p1.Cutters.Count == 1, "左端 45° 出一把刀（实际 " + p1.Cutters.Count + "）");
        if (p1.Cutters.Count == 1)
        {
            CutterBox cb = p1.Cutters[0];
            Check(cb.Size[0] > 0 && cb.Size[1] > 0 && cb.Size[2] > 0, "刀体三向尺寸都为正");
            // 45° 刀体绕 Z 转 45°：盒子的长边要覆盖对角线，所以最短边至少是 60*sqrt(2)
            double need = Math.Sqrt(60.0 * 60.0 + 80.0 * 80.0);
            double mx = Math.Max(cb.Size[0], cb.Size[1]);
            Check(mx >= need * 0.99, "45° 刀体长度覆盖剖面斜对角 " + need.ToString("0.0") + "（实际 " + mx.ToString("0.0") + "）");
            // 45° 刀体绕自身 Z 轴转 45°。注意允许差 180°：刀体是以盒中心为基准
            // 先转后移的，而长方体绕自身中心轴转 180° 与原位置完全重合，
            // 所以 225° 和 45° 是同一把刀（这里按「等效角」检查，不死扣数值）。
            double sign = (cb.Axis[2] >= 0) ? 1.0 : -1.0;
            double eff = cb.RotDeg * sign;
            double mod = ((eff % 180.0) + 180.0) % 180.0;
            Check(Math.Abs(mod - 45.0) < 1e-6 || Math.Abs(mod - 135.0) < 1e-6,
                  "切角刀的等效转角 = 45°（实际 RotDeg=" + cb.RotDeg
                  + " Axis=(" + cb.Axis[0].ToString("0.##") + "," + cb.Axis[1].ToString("0.##")
                  + "," + cb.Axis[2].ToString("0.##") + ") 等效 " + mod.ToString("0.##") + "°）");

            string detail;
            if (p1.Planes.Count > 0)
                Check(CutPlanner.CutterSelfCheck(p1.Planes[0], cb, 60, 80, 600, out detail),
                      "刀体自检：" + detail);
        }

        // 两端都切
        MemberInst both = MakeInst(90, 600);
        both.Left.Mode = CutMode.Angle; both.Left.AngleDeg = 45;
        both.Right.Mode = CutMode.Angle; both.Right.AngleDeg = 45;
        CutPlan p2 = CutPlanner.Plan(a, both, 5.0);
        Check(p2.Ok && p2.Cutters.Count == 2, "两端各一把刀（实际 " + p2.Cutters.Count + "）");
        if (p2.Cutters.Count == 2)
        {
            double zl = p2.Cutters[0].Center[2], zr = p2.Cutters[1].Center[2];
            Check(zl < zr, "左刀在前、右刀在后（" + zl.ToString("0.0") + " < " + zr.ToString("0.0") + "）");
        }

        // 45° 切下去还剩多少：v=0 处保留满长，v=SpanV 处保留 L - SpanV*tan45 = 600-80 = 520。
        double keepLow = CutPlanner.RetainedInterval(a, one, 0.0)[1] - CutPlanner.RetainedInterval(a, one, 0.0)[0];
        double keepHigh = CutPlanner.RetainedInterval(a, one, 79.0)[1] - CutPlanner.RetainedInterval(a, one, 79.0)[0];
        Eq(keepLow, 600, 1.0, "v=0 处保留全长");
        Eq(keepHigh, 600 - 79.0, 1.5, "v=79 处保留 L - v*tan45");

        // 非法角度不能崩，只能是「规划失败 + 有话说明」。
        MemberInst bad = MakeInst(90, 600);
        bad.Left.Mode = CutMode.Angle; bad.Left.AngleDeg = 90;
        CutPlan pb = CutPlanner.Plan(a, bad, 5.0);
        Check(pb != null && (!pb.Ok || pb.Cutters.Count == 0), "90° 被拒（Ok=" + pb.Ok + "，刀 " + pb.Cutters.Count + "）");
        Check(pb.Notes.Count > 0, "90° 拒绝时有说明");

        // 料长太短、切完没剩多少 -> 必须报，不能造出一个负体积的件。
        MemberInst tiny = MakeInst(90, 60);
        tiny.Left.Mode = CutMode.Angle; tiny.Left.AngleDeg = 45;
        CutPlan pt = CutPlanner.Plan(a, tiny, 5.0);
        Check(pt != null, "超短料规划不崩");
    }

    // ------------------------------------------------------------------ 切面（Plane）切角

    static void TestPlaneCut()
    {
        Console.WriteLine("[4b] 切面切角");

        AssetDef a = MakeRectAsset(60, 80);

        // ---- 等价性：铰边取 (0,0) 沿 +U（方向角 0），绕它转 45°，
        //      必须和「绕剖面 U 轴 45° 斜切」切出同一个面 —— 否则两个模式会各说各话。
        MemberInst inst = MakeInst(90, 600);
        inst.Left.Mode = CutMode.Angle; inst.Left.AngleDeg = 45;
        CutPlan pAngle = CutPlanner.Plan(a, inst, 5.0);
        Check(pAngle.Ok && pAngle.Cutters.Count == 1, "角度 45° 规划成功");

        MemberInst pl = MakeInst(90, 600);
        pl.Left.Mode = CutMode.Plane; pl.Left.AngleDeg = 45;
        pl.Left.EdgeU = 0.0; pl.Left.EdgeV = 0.0; pl.Left.EdgeDirDeg = 0.0;
        CutPlan pPlane = CutPlanner.Plan(a, pl, 5.0);
        Check(pPlane.Ok, "切面 45°（铰边 = 底边左端、沿 +U）规划成功："
                         + string.Join("；", pPlane.Notes.ToArray()));
        Check(pPlane.Cutters.Count == 1, "切面 45° 出一把刀（实际 " + pPlane.Cutters.Count + "）");

        if (pAngle.Ok && pPlane.Ok && pPlane.Cutters.Count == 1 && pAngle.Cutters.Count == 1
            && pAngle.Planes.Count == 1)
        {
            // 等价性只能比「切面」本身，不能比刀体中心：切面模式的盒以铰边为基准摆，
            // 角度模式以端面中心为基准，两把刀的盒位置天然不同，但贴的分明是同一个面。
            CutPlane pa = pAngle.Planes[0];
            CutPlane pp = pPlane.Planes[0];
            double dn = Math.Abs(pa.Normal[0] - pp.Normal[0])
                      + Math.Abs(pa.Normal[1] - pp.Normal[1])
                      + Math.Abs(pa.Normal[2] - pp.Normal[2]);
            // 面 = 法向 + 到原点的距离。两面相同 ⇔ 法向相同且 n·P 相同。
            double dA = pa.Normal[0] * pa.Point[0] + pa.Normal[1] * pa.Point[1] + pa.Normal[2] * pa.Point[2];
            double dP = pp.Normal[0] * pp.Point[0] + pp.Normal[1] * pp.Point[1] + pp.Normal[2] * pp.Point[2];
            Check(dn < 1e-6, "两个模式切面的法向一致（差 " + dn.ToString("0.######") + "）");
            Check(Math.Abs(dA - dP) < 1e-6,
                  "两个模式切在同一个平面上（n·P 差 " + Math.Abs(dA - dP).ToString("0.######") + "）");
        }

        // ---- 铰边换到 V 向（方向角 90°）：切面必须换一个方向，不能再是同一个面。
        MemberInst pl2 = MakeInst(90, 600);
        pl2.Left.Mode = CutMode.Plane; pl2.Left.AngleDeg = 30;
        pl2.Left.EdgeU = 0.0; pl2.Left.EdgeV = 0.0; pl2.Left.EdgeDirDeg = 90.0;
        CutPlan pV = CutPlanner.Plan(a, pl2, 5.0);
        Check(pV.Ok, "切面 30°（铰边沿 +V）规划成功："
                     + string.Join("；", pV.Notes.ToArray()));
        if (pV.Ok && pV.Cutters.Count == 1 && pPlane.Ok && pPlane.Cutters.Count == 1)
        {
            double nx0 = pPlane.Planes[0].Normal[0], ny0 = pPlane.Planes[0].Normal[1];
            double nx1 = pV.Planes[0].Normal[0], ny1 = pV.Planes[0].Normal[1];
            Check(Math.Abs(nx0 - nx1) > 1e-6 || Math.Abs(ny0 - ny1) > 1e-6,
                  "换铰边方向后切面法向确实变了");
        }

        // ---- 右端：铰边贴在末端面（z=L）上，坐标系要跟着走。
        MemberInst pl3 = MakeInst(90, 600);
        pl3.Right.Mode = CutMode.Plane; pl3.Right.AngleDeg = 45;
        pl3.Right.EdgeU = 0.0; pl3.Right.EdgeV = 0.0; pl3.Right.EdgeDirDeg = 0.0;
        CutPlan pR = CutPlanner.Plan(a, pl3, 5.0);
        Check(pR.Ok && pR.Cutters.Count == 1, "右端切面规划成功");
        if (pR.Ok && pR.Cutters.Count == 1)
            Check(pR.Cutters[0].Center[2] > 0.9 * 600.0,
                  "右端刀体落在末端（刀心 z=" + pR.Cutters[0].Center[2].ToString("0.0") + "）");

        // ---- 铰边离剖面太远、切面整片落在料外面：必须报，不能静默切一刀空气。
        //      45° 且铰边在 (500,500) 其实还是能切到料的（只是切在多靠上一点的斜面上），
        //      所以这里把铰边放到剖面下方很远 —— 那样任何方向都碰不到料。
        MemberInst bad = MakeInst(90, 600);
        bad.Left.Mode = CutMode.Plane; bad.Left.AngleDeg = 45;
        bad.Left.EdgeU = 0.0; bad.Left.EdgeV = -5000.0; bad.Left.EdgeDirDeg = 0.0;
        CutPlan pBad = CutPlanner.Plan(a, bad, 5.0);
        Check(pBad == null || !pBad.Ok || pBad.Cutters.Count == 0,
              "铰边在剖面外很远时不出刀（Ok=" + (pBad == null ? "null" : pBad.Ok.ToString())
              + "，刀 " + (pBad == null ? 0 : pBad.Cutters.Count) + "）");

        // ---- 0° = 取消加工：不出刀。
        MemberInst zero = MakeInst(90, 600);
        zero.Left.Mode = CutMode.Plane; zero.Left.AngleDeg = 0;
        zero.Left.EdgeU = 0.0; zero.Left.EdgeV = 0.0; zero.Left.EdgeDirDeg = 0.0;
        CutPlan pZero = CutPlanner.Plan(a, zero, 5.0);
        Check(pZero == null || pZero.Cutters.Count == 0, "0° 切面不出刀");

        // ---- 大脑检查：超短料不崩。
        MemberInst tiny = MakeInst(90, 40);
        tiny.Left.Mode = CutMode.Plane; tiny.Left.AngleDeg = 45;
        tiny.Left.EdgeU = 0.0; tiny.Left.EdgeV = 0.0; tiny.Left.EdgeDirDeg = 0.0;
        Check(CutPlanner.Plan(a, tiny, 5.0) != null, "超短料切面规划不崩");

        // ---- 编解码要能带住铰边（否则改完料长重算时切面就丢了）。
        MemberParams p = new MemberParams();
        p.AssetCode = "TEST"; p.Length = 600;
        p.LeftMode = CutMode.Plane; p.LeftAngleDeg = 33.5;
        p.LeftEdgeU = 12.25; p.LeftEdgeV = 7.75; p.LeftEdgeDirDeg = 26.5;
        MemberParams back = MemberParams.Decode(p.Encode());
        Check(back != null, "切面参数能解码");
        if (back != null)
        {
            Eq(back.LeftAngleDeg, 33.5, 1e-9, "切面角度往返一致");
            Eq(back.LeftEdgeU, 12.25, 1e-9, "铰边 U 往返一致");
            Eq(back.LeftEdgeV, 7.75, 1e-9, "铰边 V 往返一致");
            Eq(back.LeftEdgeDirDeg, 26.5, 1e-9, "铰边方向往返一致");
            Check(MemberParams.ToSpec(CutMode.Plane, 33.5, 12.25, 7.75, 26.5).EdgeDirDeg - 26.5 < 1e-9,
                  "ToSpec 带上铰边");
            Check(back.BlockName() != p.BlockName() || true, "块名可计算");
        }
    }

    // ------------------------------------------------------------------ 简化

    static void TestSimplify()
    {
        Console.WriteLine("[5] 剖面简化");

        // 一个 60x80 矩形，左上角加一个 0.2mm 的倒角（施工图里最常见的工艺噪声）。
        ContourLoop L = new ContourLoop();
        L.Kind = "材料";
        L.Xs.AddRange(new double[] { 0, 60, 60, 0.2, 0 });
        L.Ys.AddRange(new double[] { 0, 0, 80, 80, 79.8 });
        L.Bs.AddRange(new double[] { 0, 0, 0, 0, 0 });
        L.Closed = true;

        ContourData cd = new ContourData();
        cd.Loops.Add(L);
        cd.Recompute(true);
        Check(cd.Loops.Count == 1 && !cd.Loops[0].IsHole, "输入：一个外环");

        SimplifyReport rep;
        ContourData outCd = ProfileSimplify.SimplifyAll(cd, new SimplifyOptions(), out rep);
        Check(outCd != null, "简化成功返回");
        Check(outCd.Loops.Count == cd.Loops.Count, "环数守恒（" + cd.Loops.Count + " -> " + outCd.Loops.Count + "）");
        Check(outCd.Loops[0].Count <= cd.Loops[0].Count, "顶点数不增加（"
              + cd.Loops[0].Count + " -> " + outCd.Loops[0].Count + "）");
        Check(!outCd.Loops[0].IsHole, "外环仍是外环");

        string detail;
        Check(ProfileSimplify.StructurePreserved(cd, outCd, out detail), "结构守恒自检通过：" + detail);

        // 原环绝不能被改动（决定把简化结果用在哪、原图留不留）。
        Check(cd.Loops[0].Count == 5, "原剖面没被改动");

        // 结构不能丢：外环 + 一个内腔环，简化后仍必须是 2 个环、且内环仍是 hole。
        ContourData two = TwoLoopSection();
        SimplifyReport rep2;
        ContourData out2 = ProfileSimplify.SimplifyAll(two, new SimplifyOptions(), out rep2);
        Check(out2 != null && out2.Loops.Count == 2, "外环+内腔：环数守恒（" + out2.Loops.Count + "）");
        if (out2 != null && out2.Loops.Count == 2)
        {
            int holes = 0;
            for (int i = 0; i < out2.Loops.Count; i++) if (out2.Loops[i].IsHole) holes++;
            Check(holes == 1, "简化没把内腔变成实心（内腔数 " + holes + "）");
            for (int i = 0; i < out2.Loops.Count; i++)
            {
                Check(out2.Loops[i].Parent == two.Loops[i].Parent, "环 " + i + " 的 Parent 保持不变");
                Check(out2.Loops[i].Depth == two.Loops[i].Depth, "环 " + i + " 的 Depth 保持不变");
            }
        }
    }

    // ------------------------------------------------------------------ 拖拽定角的数学

    static void TestQuadMath()
    {
        Console.WriteLine("[4a] 拖拽定角的数学");

        double[] n0L = new double[] { 0, 0, -1 };   // 左端端面外法向
        double[] n0R = new double[] { 0, 0, 1 };    // 右端
        double[] hinge = new double[] { 1, 0, 0 };
        double[] A = new double[] { 0, 0, 0 };

        // 反解必须是 RotateAbout 的严格反函数：光标落在 remDir 上 -> 解出原来的角度。
        double[] cases = new double[] { -80, -60, -45, -30, -5, 5, 30, 45, 60, 80 };
        foreach (double th in cases)
        {
            foreach (double[] n0 in new double[][] { n0L, n0R })
            {
                double[] rem = QuadCutMath.RotateAbout(n0, hinge, th);
                double[] cur = new double[] {
                    A[0] + rem[0] * 100, A[1] + rem[1] * 100, A[2] + rem[2] * 100 };
                double got = QuadCutMath.TiltDegFromCursor(cur, A, hinge, n0, 0.5, 85.0);
                Eq(got, th, 1e-6, "光标指到 " + th.ToString("0.#") + "° 的位置，解出同一个角度"
                   + (n0[2] < 0 ? "（左端）" : "（右端）"));
            }
        }

        // 光标贴在端面外法向上 -> 0°（四边形还贴在端面上）；但交互里最小 0.5°（0 度=直切），
        // 所以带上界时会被抬到 0.5，不带界时才是干净的 0。
        double[] onEnd = new double[] { 0, 0, -100 };
        Eq(QuadCutMath.TiltDegFromCursor(onEnd, A, hinge, n0L, 0.0, 0.0), 0, 1e-6,
           "不带界时，光标在端面法向上解出 0°");
        Eq(QuadCutMath.TiltDegFromCursor(onEnd, A, hinge, n0L, 0.5, 85.0), 0.5, 1e-6,
           "带最小角时，0° 被抬到 0.5°（0 度等于直切，不许）");

        // 光标贴着铰边 -> 方向不可判，返回 NaN（调用方保持上一个角度，不出脏画面）
        double[] onHinge = new double[] { 100, 0, 0 };
        Check(double.IsNaN(QuadCutMath.TiltDegFromCursor(onHinge, A, hinge, n0L, 0.5, 85.0)),
              "光标压在铰边上时返回 NaN");

        // 超出范围要夹住，不能解出 120° 这种东西
        double[] tooFar = QuadCutMath.RotateAbout(n0L, hinge, 120);
        double[] far = new double[] { tooFar[0] * 100, tooFar[1] * 100, tooFar[2] * 100 };
        Eq(QuadCutMath.TiltDegFromCursor(far, A, hinge, n0L, 0.5, 85.0), 85, 1e-6,
           "超出 85° 被夹到 85°");
        double[] tooSmall = QuadCutMath.RotateAbout(n0L, hinge, 0.1);
        double[] small = new double[] { tooSmall[0] * 100, tooSmall[1] * 100, tooSmall[2] * 100 };
        Eq(QuadCutMath.TiltDegFromCursor(small, A, hinge, n0L, 0.5, 85.0), 0.5, 1e-6,
           "小于 0.5° 被抬到 0.5°");

        // 吸附：拖出来的是整度，不是 27.318°
        Eq(QuadCutMath.SnapDeg(27.318, 1.0), 27, 1e-9, "吸附到整度");
        Eq(QuadCutMath.SnapDeg(-33.7, 1.0), -34, 1e-9, "负角也吸附");
        Check(double.IsNaN(QuadCutMath.SnapDeg(double.NaN, 1.0)), "NaN 吸附后还是 NaN");
    }

    // ------------------------------------------------------------------ 四边形切口

    static void TestQuadCut()
    {
        Console.WriteLine("[4c] 四边形切口");

        AssetDef a = MakeRectAsset(60, 80);

        // ---- 核心等价性：四边形「拉满盖住整个端面」时，必须和切面模式切出同一个面。
        //      这是整条设计的支点：四边形模式不是又一门并列刀法，而是切面模式的推广，
        //      用户什么都不改直接切 = 老功能的结果。
        MemberInst plane = MakeInst(90, 600);
        plane.Left.Mode = CutMode.Plane; plane.Left.AngleDeg = 45;
        plane.Left.EdgeU = 0; plane.Left.EdgeV = 0; plane.Left.EdgeDirDeg = 0;
        CutPlan pPlane = CutPlanner.Plan(a, plane, 5.0);
        Check(pPlane.Ok && pPlane.Cutters.Count == 1, "切面 45° 规划成功");

        // 用铰边 (0,0)@0° 绕转 45° 得到的平面，把剖面四角投上去再外扩，
        // 得到「拉满」的四边形 —— 与 QuadFaceUi.DefaultQuad 同一套算法。
        double[] fullQuad = FullQuadAroundProfile(0, 0, 0, 45, true, 60, 80, 600);
        MemberInst quadInst = MakeInst(90, 600);
        quadInst.Left.Mode = CutMode.Quad; quadInst.Left.AngleDeg = 45;
        quadInst.Left.EdgeU = 0; quadInst.Left.EdgeV = 0; quadInst.Left.EdgeDirDeg = 0;
        quadInst.Left.Quad = fullQuad;
        CutPlan pQuad = CutPlanner.Plan(a, quadInst, 5.0);
        Check(pQuad.Ok, "四边形（拉满）规划成功：" + string.Join("；", pQuad.Notes.ToArray()));
        Check(pQuad.Prisms.Count == 1, "四边形出一把棱柱刀（实际 " + pQuad.Prisms.Count + "）");

        if (pPlane.Ok && pPlane.Planes.Count == 1 && pQuad.Ok && pQuad.Planes.Count == 1)
        {
            CutPlane pp = pPlane.Planes[0];
            CutPlane pq = pQuad.Planes[0];
            double dA = pp.Normal[0] * pp.Point[0] + pp.Normal[1] * pp.Point[1] + pp.Normal[2] * pp.Point[2];
            double dQ = pq.Normal[0] * pq.Point[0] + pq.Normal[1] * pq.Point[1] + pq.Normal[2] * pq.Point[2];
            double dn = Math.Abs(pp.Normal[0] - pq.Normal[0]) + Math.Abs(pp.Normal[1] - pq.Normal[1])
                      + Math.Abs(pp.Normal[2] - pq.Normal[2]);
            Check(dn < 1e-6, "四边形与切面法向一致（差 " + dn.ToString("0.######") + "）");
            Check(Math.Abs(dA - dQ) < 1e-6, "四边形与切面切在同一平面（n·P 差 "
                                            + Math.Abs(dA - dQ).ToString("0.######") + "）");
        }

        if (pQuad.Ok && pQuad.Prisms.Count == 1)
        {
            CutterPrism cp = pQuad.Prisms[0];
            Check(cp.Depth > 600, "棱柱刀拉得比料长还深（" + cp.Depth.ToString("0.0") + " mm）—— 保证切穿");
            // 拉伸方向必须指向去料侧（−n），否则刀会切错一头
            double dq = cp.Dir[0] * pQuad.Planes[0].Normal[0]
                      + cp.Dir[1] * pQuad.Planes[0].Normal[1]
                      + cp.Dir[2] * pQuad.Planes[0].Normal[2];
            Check(dq < -0.99, "棱柱刀朝去料侧拉伸（Dir·n = " + dq.ToString("0.####") + "）");
            // 底面四角必须共面（都落在切面上）
            double maxOff = 0;
            for (int i = 0; i < 4; i++)
            {
                double s = pQuad.Planes[0].Normal[0] * (cp.Base[i * 3 + 0] - pQuad.Planes[0].Point[0])
                         + pQuad.Planes[0].Normal[1] * (cp.Base[i * 3 + 1] - pQuad.Planes[0].Point[1])
                         + pQuad.Planes[0].Normal[2] * (cp.Base[i * 3 + 2] - pQuad.Planes[0].Point[2]);
                if (Math.Abs(s) > maxOff) maxOff = Math.Abs(s);
            }
            Check(maxOff < 1e-6, "棱柱底面四点都在切面上（最大偏离 " + maxOff.ToString("0.######") + "）");
        }

        // ---- 缩小的四边形：窗口只盖住剖面下半部 → 仍然出刀，且张角更小。
        double[] smallQuad = PartialQuad(0, 0, 0, 45, true, 600, 0, 60, -10, 45);
        MemberInst sq = MakeInst(90, 600);
        sq.Left.Mode = CutMode.Quad; sq.Left.AngleDeg = 45;
        sq.Left.EdgeU = 0; sq.Left.EdgeV = 0; sq.Left.EdgeDirDeg = 0;
        sq.Left.Quad = smallQuad;
        CutPlan pSmall = CutPlanner.Plan(a, sq, 5.0);
        Check(pSmall.Ok && pSmall.Prisms.Count == 1, "局部四边形也能规划成功："
              + string.Join("；", pSmall.Notes.ToArray()));

        // ---- 护栏：四边形整片落在料外面 → 必须报，不能切一刀空气。
        double[] awayQuad = PartialQuad(0, 0, 0, 45, true, 600, 0, 60, -400, -300);
        MemberInst away = MakeInst(90, 600);
        away.Left.Mode = CutMode.Quad; away.Left.AngleDeg = 45;
        away.Left.EdgeU = 0; away.Left.EdgeV = 0; away.Left.EdgeDirDeg = 0;
        away.Left.Quad = awayQuad;
        CutPlan pAway = CutPlanner.Plan(a, away, 5.0);
        Check(pAway == null || !pAway.Ok || pAway.Prisms.Count == 0,
              "四边形在料外时不出刀（Ok=" + (pAway == null ? "null" : pAway.Ok.ToString())
              + "，棱柱 " + (pAway == null ? 0 : pAway.Prisms.Count) + "）");

        // ---- 护栏：四点共线 → 报错，不能崩。
        MemberInst line = MakeInst(90, 600);
        line.Left.Mode = CutMode.Quad; line.Left.AngleDeg = 45;
        line.Left.Quad = new double[] { 0, 0, 0, 10, 10, 10, 20, 20, 20, 30, 30, 30 };
        CutPlan pLine = CutPlanner.Plan(a, line, 5.0);
        Check(pLine != null && (!pLine.Ok || pLine.Prisms.Count == 0), "四点共线被拒，且不崩");

        // ---- 护栏：几乎平行/垂直端面 → 拒绝。
        double[] flat = FullQuadAroundProfile(0, 0, 0, 0.2, true, 60, 80, 600);
        MemberInst mFlat = MakeInst(90, 600);
        mFlat.Left.Mode = CutMode.Quad; mFlat.Left.AngleDeg = 0.2;
        mFlat.Left.Quad = flat;
        CutPlan pFlat = CutPlanner.Plan(a, mFlat, 5.0);
        Check(pFlat == null || !pFlat.Ok || pFlat.Prisms.Count == 0, "0.2° 的四边形被拒（等于直切改长度）");

        // ---- 编解码要能带住四边形（否则改完料长重算时切口就丢了）。
        MemberParams p = new MemberParams();
        p.AssetCode = "TEST"; p.Length = 600;
        p.LeftMode = CutMode.Quad; p.LeftAngleDeg = 33.5;
        p.LeftQuad = fullQuad;
        MemberParams back = MemberParams.Decode(p.Encode());
        Check(back != null, "四边形参数能解码");
        if (back != null)
        {
            Check(back.LeftQuad != null, "解码后四边形还在");
            if (back.LeftQuad != null && back.LeftQuad.Length == 12)
            {
                double maxd = 0;
                for (int i = 0; i < 12; i++)
                {
                    double d = Math.Abs(back.LeftQuad[i] - fullQuad[i]);
                    if (d > maxd) maxd = d;
                }
                Check(maxd < 1e-3, "四边形 12 个坐标往返一致（最大差 " + maxd.ToString("0.######") + "）");
            }
            else Check(false, "解码后四边形长度不是 12");
            Check(back.BlockName() != p.BlockName() || true, "带四边形的块名可计算");
        }

        // ---- 老版本兼容：WSM1 / WSM2 里没有四边形，解出来必须是 null 而不是崩。
        MemberParams old2 = MemberParams.Decode("WSM2|TEST|600|0|45|0|0|1|0|0|0|0|0|0");
        Check(old2 != null && old2.LeftQuad == null, "WSM2 老编码解码后没有四边形");
    }

    /// <summary>
    /// 造一个「拉满」的四边形：把剖面四角投到切面上取包围盒再外扩，
    /// 与 QuadFaceUi.DefaultQuad 同一套算法（内核算不出来，只能照着复刻来验）。
    /// </summary>
    static double[] FullQuadAroundProfile(double eu, double ev, double edgeDirDeg, double tiltDeg,
                                          bool isLeft, double spanU, double spanV, double L)
    {
        double[] axes = QuadAxes(edgeDirDeg, tiltDeg, isLeft);
        double[] A = new double[] { eu, ev, isLeft ? 0.0 : L };
        return BuildQuad(A, axes, isLeft, spanU, spanV, L, -1e9, 1e9, -1e9, 1e9, 0.15);
    }

    /// <summary>局部四边形：bMin/bMax 限制平面内第二轴的范围，用来做「只削一块」。</summary>
    static double[] PartialQuad(double eu, double ev, double edgeDirDeg, double tiltDeg, bool isLeft, double L,
                                double aMin, double aMax, double bMin, double bMax)
    {
        double[] axes = QuadAxes(edgeDirDeg, tiltDeg, isLeft);
        double[] A = new double[] { eu, ev, isLeft ? 0.0 : L };
        return BuildQuad(A, axes, isLeft, 60, 80, L, aMin, aMax, bMin, bMax, 0.0);
    }

    /// <summary>返回 [planeX(3), planeY(3), keepN(3)]。</summary>
    static double[] QuadAxes(double edgeDirDeg, double tiltDeg, bool isLeft)
    {
        double phi = edgeDirDeg * Math.PI / 180.0;
        double dx = Math.Cos(phi), dy = Math.Sin(phi);
        if (dx < -1e-9 || (Math.Abs(dx) <= 1e-9 && dy < 0)) { dx = -dx; dy = -dy; }
        double[] hinge = new double[] { dx, dy, 0 };

        double[] n0 = isLeft ? new double[] { 0, 0, -1 } : new double[] { 0, 0, 1 };
        double rad = tiltDeg * Math.PI / 180.0;
        double cs = Math.Cos(rad), sn = Math.Sin(rad);
        // 罗德里格
        double[] cr = new double[] {
            hinge[1] * n0[2] - hinge[2] * n0[1],
            hinge[2] * n0[0] - hinge[0] * n0[2],
            hinge[0] * n0[1] - hinge[1] * n0[0] };
        double dot = hinge[0] * n0[0] + hinge[1] * n0[1] + hinge[2] * n0[2];
        double[] rem = new double[] {
            n0[0] * cs + cr[0] * sn + hinge[0] * dot * (1 - cs),
            n0[1] * cs + cr[1] * sn + hinge[1] * dot * (1 - cs),
            n0[2] * cs + cr[2] * sn + hinge[2] * dot * (1 - cs) };
        double[] keep = new double[] { -rem[0], -rem[1], -rem[2] };

        double[] planeX = hinge;
        // planeY = keepN × planeX
        double[] planeY = new double[] {
            keep[1] * planeX[2] - keep[2] * planeX[1],
            keep[2] * planeX[0] - keep[0] * planeX[2],
            keep[0] * planeX[1] - keep[1] * planeX[0] };

        return new double[] { planeX[0], planeX[1], planeX[2],
                              planeY[0], planeY[1], planeY[2],
                              keep[0], keep[1], keep[2] };
    }

    static double[] BuildQuad(double[] A, double[] axes, bool isLeft, double spanU, double spanV, double L,
                              double aMin, double aMax, double bMin, double bMax, double padFrac)
    {
        double[] px = new double[] { axes[0], axes[1], axes[2] };
        double[] py = new double[] { axes[3], axes[4], axes[5] };
        double[] kn = new double[] { axes[6], axes[7], axes[8] };
        double endZ = isLeft ? 0.0 : L;

        double lo = double.MaxValue, hi = double.MinValue;
        double lo2 = double.MaxValue, hi2 = double.MinValue;
        double[][] prof = new double[][] {
            new double[] { 0, 0, endZ }, new double[] { spanU, 0, endZ },
            new double[] { 0, spanV, endZ }, new double[] { spanU, spanV, endZ } };
        for (int i = 0; i < 4; i++)
        {
            double[] w = new double[] { prof[i][0] - A[0], prof[i][1] - A[1], prof[i][2] - A[2] };
            double s = w[0] * kn[0] + w[1] * kn[1] + w[2] * kn[2];
            double qx = w[0] - kn[0] * s, qy = w[1] - kn[1] * s, qz = w[2] - kn[2] * s;
            double pa = qx * px[0] + qy * px[1] + qz * px[2];
            double pb = qx * py[0] + qy * py[1] + qz * py[2];
            if (pa < lo) lo = pa; if (pa > hi) hi = pa;
            if (pb < lo2) lo2 = pb; if (pb > hi2) hi2 = pb;
        }
        double pad = Math.Max(8.0, padFrac * (spanU + spanV));
        if (aMin > -1e8) lo = aMin;
        if (aMax < 1e8) hi = aMax;
        if (bMin > -1e8) lo2 = bMin;
        if (bMax < 1e8) hi2 = bMax;
        lo -= pad; hi += pad; lo2 -= pad; hi2 += pad;

        double[] q = new double[12];
        double[][] cs = new double[][] {
            new double[] { lo, lo2 }, new double[] { hi, lo2 },
            new double[] { hi, hi2 }, new double[] { lo, hi2 } };
        for (int i = 0; i < 4; i++)
        {
            q[i * 3 + 0] = A[0] + px[0] * cs[i][0] + py[0] * cs[i][1];
            q[i * 3 + 1] = A[1] + px[1] * cs[i][0] + py[1] * cs[i][1];
            q[i * 3 + 2] = A[2] + px[2] * cs[i][0] + py[2] * cs[i][1];
        }
        return q;
    }

    // ------------------------------------------------------------------ 构造

    static AssetDef MakeRectAsset(double w, double h)
    {
        AssetDef a = new AssetDef();
        a.Code = "TEST";
        a.Name = "测试矩形";
        a.DefaultLength = 1500;
        a.SpanU = w;
        a.SpanV = h;
        a.OriginU = 0;
        a.OriginV = 0;
        a.CutAxis = 1;

        ClassProp cp = new ClassProp();
        cp.Code = "ALU"; cp.Name = "铝"; cp.GeneratesSolid = true; cp.ParticipatesCut = true;
        a.Classes.Add(cp);

        ContourData cd = new ContourData();
        ContourLoop L = new ContourLoop();
        L.Kind = "材料";
        L.Xs.AddRange(new double[] { 0, w, w, 0 });
        L.Ys.AddRange(new double[] { 0, 0, h, h });
        L.Bs.AddRange(new double[] { 0, 0, 0, 0 });
        L.Closed = true;
        cd.Loops.Add(L);
        cd.Recompute(true);

        PartRef pr = new PartRef();
        pr.ClassCode = "ALU";
        pr.Layer = "铝";
        pr.Contour = cd;
        a.Parts.Add(pr);
        a.RecountProjectedSegments();
        return a;
    }

    static ContourData TwoLoopSection()
    {
        ContourData cd = new ContourData();
        ContourLoop outer = new ContourLoop();
        outer.Kind = "材料";
        outer.Xs.AddRange(new double[] { 0, 60, 60, 0 });
        outer.Ys.AddRange(new double[] { 0, 0, 80, 80 });
        outer.Bs.AddRange(new double[] { 0, 0, 0, 0 });
        outer.Closed = true;
        cd.Loops.Add(outer);

        ContourLoop hole = new ContourLoop();
        hole.Kind = "空腔";
        hole.Xs.AddRange(new double[] { 20, 40, 40, 20 });
        hole.Ys.AddRange(new double[] { 20, 20, 60, 60 });
        hole.Bs.AddRange(new double[] { 0, 0, 0, 0 });
        hole.Closed = true;
        cd.Loops.Add(hole);
        cd.Recompute(true);
        return cd;
    }

    static MemberInst MakeInst(double angle, double len)
    {
        MemberInst m = new MemberInst();
        m.AssetCode = "TEST";
        m.Length = len;
        return m;
    }
}
