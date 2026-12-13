// WindowStudio 插件 · 内核层离线自测
// 这是「能自测的部分做厚」的落点：不依赖 AutoCAD，在沙箱里直接编译成 exe 跑真实数字。
//
// 输出约定（避免 pwsh 中文乱码）：stdout 只打 ASCII（PASS/FAIL/汇总），
// 完整中文报告写进 UTF-8 文件，再用 read 工具看。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using WindowStudio.Core;

public static class CoreTests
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
        if (ok)
        {
            passed++;
            Console.WriteLine("PASS " + name);
        }
        else
        {
            failed++;
            Console.WriteLine("FAIL " + name + " :: " + detail);
        }
        Log.AppendLine((ok ? "PASS  " : "FAIL  ") + name + (ok ? "" : "   <-- " + detail));
    }

    static void Near(string name, double got, double want, double tol)
    {
        bool ok = Math.Abs(got - want) <= tol;
        Check(name, ok, "got " + F(got, 6) + "  want " + F(want, 6) + "  tol " + F(tol, 9));
    }

    static PartRef Part(string code, string layer, string handle, double area, double perimeter)
    {
        PartRef p = new PartRef();
        p.ClassCode = code;
        p.Layer = layer;
        p.Handle = handle;
        p.Area = area;
        p.Perimeter = perimeter;
        return p;
    }

    /// <summary>逆时针矩形环（正面积），用于造嵌套用例。</summary>
    static ContourLoop Rect(double x0, double y0, double w, double h)
    {
        ContourLoop L = new ContourLoop();
        L.Add(x0, y0, 0);
        L.Add(x0 + w, y0, 0);
        L.Add(x0 + w, y0 + h, 0);
        L.Add(x0, y0 + h, 0);
        return L;
    }

    static AssetDef BuildDemo()
    {
        AssetDef a = new AssetDef();
        a.Code = "85-MEN-XIAKAN";
        a.Series = "领航 85";
        a.Name = "85门下槛";
        a.DefaultLength = 1500;
        a.SpanU = 85;
        a.SpanV = 22;
        a.ProjectedSegments = 12;
        a.Classes = Classify.DefaultProps();
        a.Parts.Add(Part("M-ALU", "铝型材-框", "AA01", 620, 210.5));
        a.Parts.Add(Part("M-GASKET", "胶条-EPDM", "AA02", 58, 96.2));
        a.Parts.Add(Part("M-WOOL", "隔音棉", "AA03", 90, 130.0));
        return a;
    }

    static MemberInst BuildMember(AssetDef a)
    {
        MemberInst m = new MemberInst();
        m.AssetCode = a.Code;
        m.Length = 1500;
        m.Right.Mode = CutMode.Angle;
        m.Right.AngleDeg = 45;
        m.Right.RefEdge = "外侧面";
        m.Right.AluOnly = true;
        m.Pos[0] = 0; m.Pos[1] = 0; m.Pos[2] = 0;
        m.RotZDeg = 0;
        return m;
    }

    public static int Main(string[] args)
    {
        string outDir = (args.Length > 0) ? args[0] : ".";
        if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);

        const double clearance = 0.5;   // 余量：切角不能正好切到端面，留一点

        // ---------------------------------------------------------- 1. 材料表
        Near("1a 铝密度 2700", Materials.DensityOf("铝"), 2700.0, 1e-9);
        MaterialDef wool = Materials.Find("玻璃棉");
        Check("1b 玻璃棉不出实体且不参与切角",
              wool != null && !wool.GeneratesSolid && !wool.ParticipatesCut,
              wool == null ? "玻璃棉没找到" : ("solid=" + wool.GeneratesSolid + " cut=" + wool.ParticipatesCut));
        Near("1c 未知材料密度为 0", Materials.DensityOf("没有这种材料"), 0.0, 1e-9);

        // ---------------------------------------------------------- 2. 图层名 → 分类
        string[][] cases = new string[][]
        {
            new string[] { "M-WOOL 隔音棉", "M-WOOL" },
            new string[] { "密封毛条", "M-BRUSH" },
            new string[] { "胶条-EPDM", "M-GASKET" },
            new string[] { "压线", "M-BEAD" },
            new string[] { "隔热条 PA66", "M-PA" },
            new string[] { "玻璃", "M-GLASS" },
            new string[] { "五金件", "M-HW" },
            new string[] { "铝型材", "M-ALU" },
            new string[] { "图层 17", "M-ALU" },
        };
        for (int i = 0; i < cases.Length; i++)
        {
            string got = Classify.Guess(cases[i][0]);
            Check("2." + (i + 1) + " 猜分类 「" + cases[i][0] + "」", got == cases[i][1],
                  "got " + got + " want " + cases[i][1]);
        }

        AssetDef a = BuildDemo();

        // ---------------------------------------------------------- 3. 米重
        Near("3a 米重 620铝+58EPDM+90玻璃棉 = 1.7472 kg/m",
             Report.WeightPerMetre(a), 1.7472, 1e-9);
        Near("3b 总重 @1500mm", Report.TotalWeight(a, 1500), 2.6208, 1e-9);

        // ---------------------------------------------------------- 4. 资产 JSON 往返
        string assetText = AssetJson.ToJson(a);
        AssetDef back = AssetJson.FromJson(assetText);
        Check("4a 资产往返：编号/系列/名称",
              back.Code == a.Code && back.Series == a.Series && back.Name == a.Name,
              back.Code + "/" + back.Series + "/" + back.Name);
        Check("4b 资产往返：跨度与投影段数",
              Math.Abs(back.SpanU - 85) < 1e-9 && Math.Abs(back.SpanV - 22) < 1e-9 && back.ProjectedSegments == 12,
              "spanU=" + F(back.SpanU, 3) + " spanV=" + F(back.SpanV, 3) + " seg=" + back.ProjectedSegments);
        Check("4c 资产往返：分类数与部件数",
              back.Classes.Count == a.Classes.Count && back.Parts.Count == a.Parts.Count,
              "classes=" + back.Classes.Count + " parts=" + back.Parts.Count);
        Check("4d 资产往返：部件句柄/图层/面积",
              back.Parts[0].Handle == "AA01" && back.Parts[0].Layer == "铝型材-框"
              && Math.Abs(back.Parts[0].Area - 620) < 1e-9,
              back.Parts[0].Handle + "/" + back.Parts[0].Layer + "/" + F(back.Parts[0].Area, 2));
        Check("4e 资产往返：分类属性开关",
              back.FindClass("M-WOOL") != null && !back.FindClass("M-WOOL").GeneratesSolid
              && !back.FindClass("M-WOOL").ParticipatesCut
              && back.FindClass("M-ALU").ParticipatesCut,
              "M-WOOL solid=" + back.FindClass("M-WOOL").GeneratesSolid);

        // 逐环颜色（0.9.1）：同层不同色的多段线靠它分色，存了必须读得回来
        AssetDef acol = new AssetDef();
        acol.Code = "COLOR-RT";
        PartRef pc = new PartRef();
        pc.ClassCode = "M-ALU";
        pc.Layer = "铝型材-框";
        pc.Handle = "BB01";
        pc.Contour = new ContourData();
        pc.Contour.Loops.Add(Rect(0, 0, 10, 10));
        pc.Contour.Loops[0].Color = "#102030";
        acol.Parts.Add(pc);
        AssetDef backColor = AssetJson.FromJson(AssetJson.ToJson(acol));
        Check("4f 资产往返：环颜色",
              backColor.Parts.Count == 1 && backColor.Parts[0].Contour.Loops.Count == 1
              && backColor.Parts[0].Contour.Loops[0].Color == "#102030",
              "color=" + (backColor.Parts.Count > 0 && backColor.Parts[0].Contour.Loops.Count > 0
                          ? backColor.Parts[0].Contour.Loops[0].Color : "<none>"));

        // ---------------------------------------------------------- 5. 构件 JSON 往返
        MemberInst m = BuildMember(a);
        string memberText = AssetJson.ToJson(m);
        MemberInst mb = AssetJson.MemberFromJson(memberText);
        Check("5a 构件往返：长度与右端 45° 角度切角",
              Math.Abs(mb.Length - 1500) < 1e-9 && mb.Right.Mode == CutMode.Angle
              && Math.Abs(mb.Right.AngleDeg - 45) < 1e-9 && mb.Right.IsActive,
              "len=" + F(mb.Length, 3) + " mode=" + mb.Right.Mode + " ang=" + F(mb.Right.AngleDeg, 3));
        Check("5b 构件往返：左端保持未加工", mb.Left.Mode == CutMode.None && !mb.Left.IsActive,
              "left mode=" + mb.Left.Mode);
        Check("5c 构件往返：基准边与只切铝材", mb.Right.RefEdge == "外侧面" && mb.Right.AluOnly,
              mb.Right.RefEdge + " aluOnly=" + mb.Right.AluOnly);

        // ---------------------------------------------------------- 6. 不变式（核心）
        InvariantResult r45 = Report.CheckAngleCut("right", 45, 22, 1500, clearance);
        Near("6a 45° 需切深 = 22 * tan45 + 0.5 = 22.50", r45.RequiredDepth, 22.5, 1e-9);
        Check("6b 45° 在 1500mm 料长下成立", r45.Ok, r45.Message);
        Near("6c 1500mm/跨度22 的最大允许切角 ≈ 89.1602°", r45.MaxAngleDeg,
             Math.Atan((1500 - clearance) / 22) * 180.0 / Math.PI, 1e-9);

        InvariantResult shortLen = Report.CheckAngleCut("right", 45, 85, 15, clearance);
        Check("6d 料长 15mm + 跨度 85 + 45° 不成立", !shortLen.Ok, shortLen.Message);

        InvariantResult ninety = Report.CheckAngleCut("right", 90, 22, 1500, clearance);
        Check("6e 90° 被排除（切面平行于 Z 轴）", !ninety.Ok, ninety.Message);

        InvariantResult zero = Report.CheckAngleCut("right", 0, 22, 1500, clearance);
        Check("6f 0° 被排除（不是有效加工）", !zero.Ok, zero.Message);

        Check("6g 构件整体判定：45° + 1500mm 两端成立", Report.AllOk(a, m, clearance), "AllOk false");

        MemberInst bad = BuildMember(a);
        bad.Length = 15;
        Check("6h 构件整体判定：料长 15mm 不成立", !Report.AllOk(a, bad, clearance), "AllOk true");

        // ---------------------------------------------------------- 7. 报告关键字
        List<string> ar = Report.AssetReport(a);
        string assetJoined = Report.Join(ar);
        Check("7a 资产报告含「XY 投影」", assetJoined.Contains("XY 投影"), "缺关键字");
        Check("7b 资产报告含「仅记录不出实体」", assetJoined.Contains("仅记录不出实体"), "缺关键字");
        Check("7c 资产报告含「米重」", assetJoined.Contains("米重"), "缺关键字");

        List<string> mr = Report.MemberReport(a, m, clearance);
        string memberJoined = Report.Join(mr);
        Check("7d 构件报告含不变式成立", memberJoined.Contains("不变式成立"), "缺关键字");
        Check("7e 构件报告含受影响部件 1/3（胶条与隔音棉不切）",
              memberJoined.Contains("右端受影响部件 1/3"), "缺关键字或数目不对");

        // ---------------------------------------------------------- 8. 投影面积 = Σ 部件面积
        Near("8a ProjectedArea = 620+58+90 = 768", a.ProjectedArea, 768.0, 1e-9);
        Check("8b 只出实体的部件数为 2（隔音棉被排除）", a.SolidParts().Count == 2,
              "SolidParts=" + a.SolidParts().Count);
        Check("8c 仅记录不出实体数为 1", a.RecordOnlyCount() == 1, "RecordOnly=" + a.RecordOnlyCount());
        Check("8d 图层数为 3", Report.LayerCount(a) == 3, "layers=" + Report.LayerCount(a));

        // ---------------------------------------------------------- 9. 只切铝材
        List<PartRef> targets = Report.CutTargets(a, m.Right);
        Check("9a AluOnly：只切 1 个部件（排除胶条与隔音棉）", targets.Count == 1,
              "targets=" + targets.Count);
        Check("9b AluOnly：被切的就是 M-ALU", targets.Count == 1 && targets[0].ClassCode == "M-ALU",
              targets.Count == 1 ? targets[0].ClassCode : "n/a");

        CutSpec allCut = new CutSpec();
        allCut.Mode = CutMode.Angle;
        allCut.AngleDeg = 45;
        allCut.AluOnly = false;
        Check("9c 关闭 AluOnly：切全部 3 个部件", Report.CutTargets(a, allCut).Count == 3,
              "targets=" + Report.CutTargets(a, allCut).Count);

        // ---------------------------------------------------------- 10. 端部加工几何规划
        MemberInst rightOnly = BuildMember(a);                       // 只有右端 45°
        CutPlan planR = CutPlanner.Plan(a, rightOnly, clearance);
        Check("10a 右端 45° 规划成功（1 切面 + 1 刀体）",
              planR.Ok && planR.Planes.Count == 1 && planR.Cutters.Count == 1,
              "ok=" + planR.Ok + " planes=" + planR.Planes.Count + " cutters=" + planR.Cutters.Count);

        CutPlane plR = planR.Planes[0];
        Near("10b 右端切面过 (0, 0, 1500)", plR.Point[2], 1500.0, 1e-9);
        Near("10c 右端切面法向 y = −sin45", plR.Normal[1], -Math.Sin(Math.PI / 4), 1e-12);
        Near("10d 右端切面法向 z = −cos45", plR.Normal[2], -Math.Cos(Math.PI / 4), 1e-12);
        Check("10e 右端切面法向是单位向量",
              Math.Abs(plR.Normal[0] * plR.Normal[0] + plR.Normal[1] * plR.Normal[1] + plR.Normal[2] * plR.Normal[2] - 1.0) < 1e-12,
              "模长不是 1");

        string d1 = "";
        bool sc1 = CutPlanner.CutterSelfCheck(plR, planR.Cutters[0], a.SpanU, a.SpanV, rightOnly.Length, out d1);
        Check("10f 右端刀体自检（不侵入保留侧 / 贴住切面 / 盖住剖面）", sc1, d1);

        MemberInst bothEnds = BuildMember(a);
        bothEnds.Left.Mode = CutMode.Angle;
        bothEnds.Left.AngleDeg = 45;
        bothEnds.Left.RefEdge = "外侧面";
        CutPlan planB = CutPlanner.Plan(a, bothEnds, clearance);
        Check("10g 两端 45° 规划成功（2 切面 + 2 刀体）",
              planB.Ok && planB.Planes.Count == 2 && planB.Cutters.Count == 2,
              "ok=" + planB.Ok + " planes=" + planB.Planes.Count + " cutters=" + planB.Cutters.Count);

        // 注意：Plan 先加左端再加右端 ⇒ Planes[0] 是左端
        CutPlane plL = planB.Planes[0];
        Near("10h 左端切面过 (0, 0, 0)", plL.Point[2], 0.0, 1e-9);
        Near("10i 左端切面法向 z = +cos45", plL.Normal[2], Math.Cos(Math.PI / 4), 1e-12);
        string d2 = "";
        bool sc2 = CutPlanner.CutterSelfCheck(plL, planB.Cutters[0], a.SpanU, a.SpanV, bothEnds.Length, out d2);
        Check("10j 左端刀体自检", sc2, d2);

        double atV1 = 0;
        double minR = CutPlanner.MinRetained(a, rightOnly, 200, out atV1);
        Near("10k 右端 45°：最小保留量 = 1500 − 22·tan45 = 1478", minR, 1478.0, 1e-9);
        Near("10l 最小保留出现在 v = spanV = 22", atV1, 22.0, 1e-9);
        Check("10m 右端 45°：没有任何一列被削穿", CutPlanner.EmptyColumns(a, rightOnly, 200) == 0,
              "empty=" + CutPlanner.EmptyColumns(a, rightOnly, 200));

        double atV2 = 0;
        double minB = CutPlanner.MinRetained(a, bothEnds, 200, out atV2);
        Near("10n 两端 45°：最小保留量 = 1500 − 2×22 = 1456", minB, 1456.0, 1e-9);
        Check("10o 两端 45°：没有任何一列被削穿", CutPlanner.EmptyColumns(a, bothEnds, 200) == 0,
              "empty=" + CutPlanner.EmptyColumns(a, bothEnds, 200));

        double[] iv0 = CutPlanner.RetainedInterval(a, rightOnly, 0);
        double[] ivV = CutPlanner.RetainedInterval(a, rightOnly, 22);
        Near("10p 右端 45°：v=0 保留整长 1500（长边不切）", iv0[1] - iv0[0], 1500.0, 1e-9);
        Near("10q 右端 45°：v=22 保留 1478（短边切掉 22）", ivV[1] - ivV[0], 1478.0, 1e-9);

        MemberInst tooShort = BuildMember(a);
        tooShort.Length = 15;
        CutPlan planS = CutPlanner.Plan(a, tooShort, clearance);
        Check("10r 料长 15mm：规划被拒（Ok=false）", !planS.Ok, "ok=" + planS.Ok);
        Check("10s 料长 15mm：确实存在被削穿的列", CutPlanner.EmptyColumns(a, tooShort, 200) > 0,
              "empty=" + CutPlanner.EmptyColumns(a, tooShort, 200));

        // 厚料（跨度 85）也要自检通过
        AssetDef thick = BuildDemo();
        thick.SpanU = 85;
        thick.SpanV = 85;
        MemberInst tm = BuildMember(thick);
        CutPlan planT = CutPlanner.Plan(thick, tm, clearance);
        string d3 = "";
        bool sc3 = CutPlanner.CutterSelfCheck(planT.Planes[0], planT.Cutters[0], thick.SpanU, thick.SpanV, tm.Length, out d3);
        Check("10t 跨度 85 的刀体自检", planT.Ok && sc3, d3);

        // ========================================================== 11. 成组嵌套 + 部件切分
        // 盯的是真机上踩到的那个坑：「外形 Region 填平 + 空腔另画成几个 Region」时，
        // 逐件拉伸会把空腔也各拉成一根实心柱塞进去，结果看着是实心的。
        {
            ContourData pool = new ContourData();
            pool.Loops.Add(Rect(0, 0, 85, 22));      // 0 外形（第 0 件）
            pool.Loops.Add(Rect(5, 5, 20, 6));       // 1 空腔（第 1 件）
            pool.Loops.Add(Rect(40, 10, 30, 4));     // 2 空腔（第 2 件）
            List<int> owners = new List<int>();
            owners.Add(0); owners.Add(1); owners.Add(2);
            List<string> lays = new List<string>();
            lays.Add("铝型材"); lays.Add("空腔"); lays.Add("空腔");
            pool.Recompute(true);

            Near("11a 外形面积 85x22", pool.Loops[0].Area, 1870, 1e-9);
            Check("11b 外形是材料不是空腔", !pool.Loops[0].IsHole && pool.Loops[0].Depth == 0, "depth=" + pool.Loops[0].Depth);
            Check("11c 第 1 个空腔被判成内环", pool.Loops[1].IsHole && pool.Loops[1].Depth == 1, "depth=" + pool.Loops[1].Depth);
            Check("11d 第 2 个空腔被判成内环", pool.Loops[2].IsHole && pool.Loops[2].Depth == 1, "depth=" + pool.Loops[2].Depth);
            Near("11e 空腔面积合计 20x6+30x4", pool.HoleArea, 240, 1e-9);
            Near("11f 净面积 = 外形 - 空腔", pool.NetArea, 1630, 1e-9);
            Check("11g 第 0 件不是空腔件", !PartBuilder.IsVoidOwner(pool, owners, 0), "");
            Check("11h 第 1 件是空腔件", PartBuilder.IsVoidOwner(pool, owners, 1), "");
            Check("11i 第 2 件是空腔件", PartBuilder.IsVoidOwner(pool, owners, 2), "");
            Check("11j 第 1 件的宿主是第 0 件", PartBuilder.HostOf(pool, owners, 1) == 0,
                  "host=" + PartBuilder.HostOf(pool, owners, 1));
            Check("11k 第 2 件的宿主是第 0 件", PartBuilder.HostOf(pool, owners, 2) == 0,
                  "host=" + PartBuilder.HostOf(pool, owners, 2));

            PartBuilder.Result pb = PartBuilder.Build(pool, lays);
            Check("11l 只切出 1 个部件（空腔并进外形那件）", pb.Parts.Count == 1, "parts=" + pb.Parts.Count);
            if (pb.Parts.Count == 1)
            {
                PartRef p0 = pb.Parts[0];
                Check("11m 部件图层 = 外形图层", p0.Layer == "铝型材", p0.Layer);
                Check("11n 部件分类 = M-ALU", p0.ClassCode == "M-ALU", p0.ClassCode);
                Near("11o 部件 Area = 外环面积（Region.Area 语义）", p0.Area, 1870, 1e-9);
                Near("11p 部件材料面积 = 净面积", p0.MaterialArea, 1630, 1e-9);
                Near("11q 部件空腔面积", p0.VoidArea, 240, 1e-9);
                Check("11r 部件空腔环数 = 2", p0.VoidLoopCount == 2, "n=" + p0.VoidLoopCount);
                Check("11s 部件里有 2 个内环", p0.Contour.HoleCount == 2, "n=" + p0.Contour.HoleCount);

                int outerIdx = -1;
                for (int i = 0; i < p0.Contour.Loops.Count; i++) if (!p0.Contour.Loops[i].IsHole) outerIdx = i;
                bool parentsOk = outerIdx >= 0 && p0.Contour.Loops.Count == 3;
                for (int i = 0; i < p0.Contour.Loops.Count; i++)
                    if (p0.Contour.Loops[i].IsHole && p0.Contour.Loops[i].Parent != outerIdx) parentsOk = false;
                Check("11t 空腔的 Parent 都指向部件内的外环", parentsOk, "outerIdx=" + outerIdx);
            }
        }

        // 腔里还夹着一块材料（隔热条）：深度 2 的环是材料，绝不能被当空腔挖掉
        {
            ContourData pool2 = new ContourData();
            pool2.Loops.Add(Rect(0, 0, 100, 100));   // 0 外形
            pool2.Loops.Add(Rect(20, 20, 60, 60));   // 1 空腔
            pool2.Loops.Add(Rect(40, 40, 20, 20));   // 2 腔里的隔热条
            List<string> lays2 = new List<string>();
            lays2.Add("铝型材"); lays2.Add("空腔"); lays2.Add("隔热条");
            pool2.Recompute(true);

            Check("11u 深度 2 的环是材料不是空腔", !pool2.Loops[2].IsHole && pool2.Loops[2].Depth == 2,
                  "depth=" + pool2.Loops[2].Depth + " hole=" + pool2.Loops[2].IsHole);

            PartBuilder.Result pb2 = PartBuilder.Build(pool2, lays2);
            Check("11v 切出 2 个部件（铝型材 + 隔热条）", pb2.Parts.Count == 2, "parts=" + pb2.Parts.Count);
            if (pb2.Parts.Count == 2)
            {
                PartRef mp = null, ip = null;
                for (int i = 0; i < pb2.Parts.Count; i++)
                {
                    if (pb2.Parts[i].Layer == "铝型材") mp = pb2.Parts[i];
                    if (pb2.Parts[i].Layer == "隔热条") ip = pb2.Parts[i];
                }
                Check("11w 铝型材与隔热条都在", mp != null && ip != null, "");
                if (mp != null && ip != null)
                {
                    Near("11x 铝型材材料面积 = 10000 - 3600", mp.MaterialArea, 6400, 1e-9);
                    Near("11y 隔热条面积 = 400（没被当空腔）", ip.MaterialArea, 400, 1e-9);
                }
            }
        }

        // 参数赢过几何：JSON 里显式写的 hole 不能被读回来时的几何判定冲掉
        {
            string head = "{\"schema\":\"ws.asset/1\",\"code\":\"OVR\",\"series\":\"S\",\"name\":\"N\","
                        + "\"defaultLength\":1500,\"spanU\":100,\"spanV\":100,\"originU\":0,\"originV\":0,"
                        + "\"cutAxis\":1,\"projectedSegments\":8,\"projectedArea\":13200,"
                        + "\"classes\":[{\"code\":\"M-ALU\",\"name\":\"铝\",\"material\":\"铝\","
                        + "\"faceColor\":\"#B8BEC6\",\"sectionColor\":\"#8C949E\",\"participatesCut\":true,"
                        + "\"generatesSolid\":true,\"pricePerKg\":22}],"
                        + "\"parts\":[{\"classCode\":\"M-ALU\",\"layer\":\"L\",\"handle\":\"1\","
                        + "\"area\":13200,\"perimeter\":640,"
                        + "\"contour\":{\"segmentCount\":8,\"outerArea\":13200,\"holeArea\":0,\"netArea\":13200,"
                        + "\"isValid\":true,\"loops\":["
                        + "{\"closed\":true,\"hole\":false,\"area\":10000,\"perimeter\":400,"
                        + "\"xy\":[0,0,100,0,100,100,0,100],\"bulges\":[0,0,0,0]},{";
            string tail = "\"closed\":true,\"area\":3200,\"perimeter\":240,"
                        + "\"xy\":[110,0,150,0,150,80,110,80],\"bulges\":[0,0,0,0]}]}}]}";

            AssetDef ao = AssetJson.FromJson(head + "\"hole\":false," + tail);
            Check("11z1 分离的两个环按几何都是外环", ao != null && ao.Parts.Count == 1
                  && !ao.Parts[0].Contour.Loops[0].IsHole && !ao.Parts[0].Contour.Loops[1].IsHole, "");

            AssetDef af = AssetJson.FromJson(head + "\"hole\":true," + tail);
            Check("11z2 文件里写的 hole=true 覆盖了几何判定",
                  af != null && af.Parts.Count == 1 && af.Parts[0].Contour.Loops[1].IsHole,
                  af == null ? "null" : ("parts=" + af.Parts.Count));
            if (af != null && af.Parts.Count == 1)
                Near("11z3 覆盖后净面积 = 10000 - 3200", af.Parts[0].Contour.NetArea, 6800, 1e-9);
        }

        Log.AppendLine();
        Log.AppendLine("========== 端部加工几何规划（右端 45°） ==========");
        Log.AppendLine("切面：" + plR.Note);
        Log.AppendLine("  点 (" + F(plR.Point[0], 2) + ", " + F(plR.Point[1], 2) + ", " + F(plR.Point[2], 2) + ")"
                      + "  法向 (" + F(plR.Normal[0], 4) + ", " + F(plR.Normal[1], 4) + ", " + F(plR.Normal[2], 4) + ")");
        Log.AppendLine("刀体：" + planR.Cutters[0].Note);
        Log.AppendLine("  尺寸 (" + F(planR.Cutters[0].Size[0], 2) + ", " + F(planR.Cutters[0].Size[1], 2)
                      + ", " + F(planR.Cutters[0].Size[2], 2) + ")  轴 (" + F(planR.Cutters[0].Axis[0], 1)
                      + ", " + F(planR.Cutters[0].Axis[1], 1) + ", " + F(planR.Cutters[0].Axis[2], 1) + ")");
        Log.AppendLine("刀体自检：" + d1);
        Log.AppendLine("左端刀体自检：" + d2);
        Log.AppendLine("跨度 85 刀体自检：" + d3);
        Log.AppendLine("保留量：右端 45° 最小 " + F(minR, 2) + " mm（出现在 v = " + F(atV1, 2) + "）");
        Log.AppendLine("保留量：两端 45° 最小 " + F(minB, 2) + " mm（出现在 v = " + F(atV2, 2) + "）");
        Log.AppendLine("对照：v=0 保留 " + F(iv0[1] - iv0[0], 2) + " mm，v=22 保留 " + F(ivV[1] - ivV[0], 2) + " mm");
        Log.AppendLine("料长 15mm 时被削穿的采样列数：" + CutPlanner.EmptyColumns(a, tooShort, 200));
        for (int i = 0; i < planB.Notes.Count; i++) Log.AppendLine("规划备注：" + planB.Notes[i]);

        Log.AppendLine();
        Log.AppendLine("========== 部件切分 / 空腔宿主（PartBuilder.Decide） ==========");

        // 12a 外形 + 一个画在里面的框：框是空腔，宿主是外形那一件
        {
            ContourData cd = new ContourData();
            cd.Loops.Add(Rect(0, 0, 100, 50));      // 外形，owner 0
            cd.Loops.Add(Rect(20, 10, 30, 20));     // 腔，  owner 1
            cd.Recompute(true);
            List<int> ow = new List<int> { 0, 1 };
            List<string> ly = new List<string> { "0", "0" };
            PartBuilder.Decision d = PartBuilder.Decide(cd, ow, ly, 2);

            Check("12a1 外形那件是材料", !d.IsVoidEnt[0], "");
            Check("12a2 里面的框那件是空腔（要挖掉）", d.IsVoidEnt[1], "");
            Check("12a3 空腔的宿主是外形那一件", d.HostEnt[1] == 0, "host=" + d.HostEnt[1]);
            Check("12a4 同一图层归并成一个部件，带 1 个空腔环",
                  d.Parts.Parts.Count == 1 && d.Parts.Parts[0].VoidLoopCount == 1,
                  "parts=" + d.Parts.Parts.Count);
            if (d.Parts.Parts.Count == 1)
                Near("12a5 净面积 = 5000 - 600", d.Parts.Parts[0].Contour.NetArea, 4400, 1e-9);
        }

        // 12b 外形 + 两个并排的框（真实图纸就是这种：两个框是兄弟，互不嵌套）
        {
            ContourData cd = new ContourData();
            cd.Loops.Add(Rect(0, 0, 100, 50));      // owner 0
            cd.Loops.Add(Rect(10, 10, 20, 15));     // owner 1
            cd.Loops.Add(Rect(60, 10, 20, 15));     // owner 2
            cd.Recompute(true);
            List<int> ow = new List<int> { 0, 1, 2 };
            List<string> ly = new List<string> { "0", "0", "0" };
            PartBuilder.Decision d = PartBuilder.Decide(cd, ow, ly, 3);

            Check("12b1 两个框都是空腔", !d.IsVoidEnt[0] && d.IsVoidEnt[1] && d.IsVoidEnt[2], "");
            Check("12b2 两个框的宿主都是外形那一件",
                  d.HostEnt[1] == 0 && d.HostEnt[2] == 0,
                  "host=" + d.HostEnt[1] + "," + d.HostEnt[2]);
            Check("12b3 两个空腔都挂在同一个部件上",
                  d.Parts.Parts.Count == 1 && d.Parts.Parts[0].VoidLoopCount == 2,
                  "parts=" + d.Parts.Parts.Count);
            if (d.Parts.Parts.Count == 1)
                Near("12b4 净面积 = 5000 - 300 - 300", d.Parts.Parts[0].Contour.NetArea, 4400, 1e-9);
        }

        // 12c 只选了框、没选外形 —— 这就是「挖不动」的原因：没有任何东西包住它们
        {
            ContourData cd = new ContourData();
            cd.Loops.Add(Rect(10, 10, 20, 15));     // owner 0
            cd.Loops.Add(Rect(60, 10, 20, 15));     // owner 1
            cd.Recompute(true);
            List<int> ow = new List<int> { 0, 1 };
            List<string> ly = new List<string> { "0", "0" };
            PartBuilder.Decision d = PartBuilder.Decide(cd, ow, ly, 2);

            Check("12c1 没有外形包住时两件都判成材料（所以挖不动）",
                  !d.IsVoidEnt[0] && !d.IsVoidEnt[1] && d.HostEnt[0] < 0 && d.HostEnt[1] < 0, "");
            Check("12c2 此时空腔环数 = 0",
                  d.Parts.Parts.Count == 1 && d.Parts.Parts[0].VoidLoopCount == 0,
                  "void=" + (d.Parts.Parts.Count == 1 ? d.Parts.Parts[0].VoidLoopCount : -1));
        }

        // 12d Build 会改写 Parent —— 所以宿主必须用 Decide 一次算完（真机 bug 的回归钉子）
        {
            ContourData cd = new ContourData();
            cd.Loops.Add(Rect(200, 0, 50, 30));     // owner 0，图层 "B"
            cd.Loops.Add(Rect(0, 0, 100, 50));      // owner 1，图层 "A"（外形）
            cd.Loops.Add(Rect(20, 10, 30, 20));     // owner 2，图层 "A"（腔）
            cd.Recompute(true);
            Check("12d1 池化下标：腔的父环是下标 1（外形）", cd.Loops[2].Parent == 1,
                  "parent=" + cd.Loops[2].Parent);

            List<int> ow = new List<int> { 0, 1, 2 };
            List<string> ly = new List<string> { "B", "A", "A" };
            PartBuilder.Decision d = PartBuilder.Decide(cd, ow, ly, 3);

            Check("12d2 Decide 给出的宿主正确（= 外形那一件 1）", d.HostEnt[2] == 1,
                  "host=" + d.HostEnt[2]);
            Check("12d3 同一次 Decide 里部件也切对了（两个图层 = 两个部件）",
                  d.Parts.Parts.Count == 2, "parts=" + d.Parts.Parts.Count);
            Check("12d4 Build 已把 Parent 改写成部件内下标（1 → 0）—— 所以不能先 Build 再查宿主",
                  cd.Loops[2].Parent == 0, "parent=" + cd.Loops[2].Parent);
        }

        Log.AppendLine();
        Log.AppendLine("========== 米重口径：外环 vs 材料净面积 ==========");

        // 13a 一个外形件 + 画在里面的空腔：Area 是「外形填平」，MaterialArea 才是真材料
        {
            ContourData cd = new ContourData();
            cd.Loops.Add(Rect(0, 0, 100, 50));      // 外形 5000，owner 0
            cd.Loops.Add(Rect(20, 10, 30, 20));     // 腔   600，  owner 1
            cd.Recompute(true);
            PartBuilder.Decision d = PartBuilder.Decide(cd,
                new List<int> { 0, 1 }, new List<string> { "0", "0" }, 2);

            AssetDef aArea = new AssetDef();
            aArea.Code = "T-MAT-AREA";
            aArea.Classes = Classify.DefaultProps();
            aArea.Parts.Add(d.Parts.Parts[0]);

            Check("13a1 部件 Area 是外环（外形填平）= 5000",
                  Math.Abs(aArea.Parts[0].Area - 5000) < 1e-9, "area=" + F(aArea.Parts[0].Area, 6));
            Near("13a2 部件 MaterialArea 是净面积 = 5000 - 600", aArea.Parts[0].MaterialArea, 4400, 1e-9);
            Near("13a3 资产投影面积（不变式基准）也是净面积", aArea.ProjectedArea, 4400, 1e-9);

            // 米重必须用净面积：4400 mm² × 2700 kg/m³ × 1e-6 = 11.88 kg/m
            Near("13a4 米重按净面积算 = 11.88 kg/m", Report.WeightPerMetre(aArea), 11.88, 1e-9);
            Check("13a5 米重不再是按外环算的 13.5 kg/m（旧 bug 的值）",
                  Math.Abs(Report.WeightPerMetre(aArea) - 13.5) > 0.1,
                  "got " + F(Report.WeightPerMetre(aArea), 4));

            var ac = Report.AreaByClass(aArea);
            Near("13a6 分类表面积也是净面积", ac["M-ALU"], 4400, 1e-9);
            Near("13a7 材料成本按净面积算 = 11.88 × 22", Report.CostPerMetre(aArea), 11.88 * 22, 1e-9);
        }

        // 13b 真机量级：85 门槛 外环 970.212 mm²、空腔 652.145 mm²
        //     真机报告曾打出 米重 2.6196 kg/m（= 970.212 × 2700 × 1e-6），正确值是净面积算的。
        {
            AssetDef aThr = new AssetDef();
            aThr.Code = "85-THRESHOLD";
            aThr.Classes = Classify.DefaultProps();

            PartRef p = Part("M-ALU", "0", "", 970.21247608068279, 364.6820735505413);

            // 方框套方框，材料就是一圈边框：外环 31.15² = 970.3225，内环 25.55² = 652.8025
            ContourData cd = new ContourData();
            cd.Loops.Add(Rect(0, 0, 31.15, 31.15));
            cd.Loops.Add(Rect(3, 3, 25.55, 25.55));
            cd.Recompute(true);
            p.Contour = cd;
            aThr.Parts.Add(p);

            Near("13b1 净面积优先于 CAD 的 Area：31.15² - 25.55² = 317.52",
                 p.MaterialArea, 317.52, 1e-9);
            Near("13b2 米重 = 317.52 mm² × 2700 × 1e-6 = 0.857304 kg/m",
                 Report.WeightPerMetre(aThr), 0.857304, 1e-9);
            Check("13b3 米重不再是按外环算的 2.6196 kg/m（真机报告里的错值）",
                  Math.Abs(Report.WeightPerMetre(aThr) - 2.6196) > 1.0,
                  "got " + F(Report.WeightPerMetre(aThr), 4));
            Near("13b4 分类表面也用净面积", Report.AreaByClass(aThr)["M-ALU"], 317.52, 1e-9);
        }

        // ------------------------------------------ 14. 图层名 → 实心 / 空心（类型轴）
        // 类型轴只有两种：实心（材料，拉伸成实体）和空心（拉伸后挖掉），
        // 判定依据就是对象所在的图层名。Classify.LayerType 是这条轴唯一的入口，
        // 以后升级成可编辑映射表时只换这一个函数，所以边界行为要用测试钉住。
        {
            Check("14a1 图层「空心」→ 空心", Classify.LayerType("空心") == 1,
                  "got " + Classify.LayerType("空心"));
            Check("14a2 图层「实心」→ 实心", Classify.LayerType("实心") == 2,
                  "got " + Classify.LayerType("实心"));
            Check("14a3 分隔符与大小写不敏感：ws-void / WS_VOID / Ws Void 都是空心",
                  Classify.LayerType("ws-void") == 1
                  && Classify.LayerType("WS_VOID") == 1
                  && Classify.LayerType("Ws Void") == 1, "got mixed");
            Check("14a4 旧别名仍认：空腔 / 空洞 / WSHOLLOW → 空心",
                  Classify.LayerType("空腔") == 1
                  && Classify.LayerType("空洞") == 1
                  && Classify.LayerType("WSHOLLOW") == 1, "got mixed");
            Check("14a5 旧别名仍认：材料 / WS-MAT / WS-SOLID → 实心",
                  Classify.LayerType("材料") == 2
                  && Classify.LayerType("WS-MAT") == 2
                  && Classify.LayerType("WS-SOLID") == 2, "got mixed");
            Check("14a6 前缀命中：空心-1 / 实心部位A 也算",
                  Classify.LayerType("空心-1") == 1
                  && Classify.LayerType("实心部位A") == 2, "got mixed");
            Check("14a7 不相关的图层返回 0（**没标 = 实心/材料**，不是未定）：0 / 轮廓 / DEFPOINTS",
                  Classify.LayerType("0") == 0
                  && Classify.LayerType("轮廓") == 0
                  && Classify.LayerType("DEFPOINTS") == 0, "got mixed");
            Check("14a8 空图层名不炸，返回 0",
                  Classify.LayerType("") == 0 && Classify.LayerType(null) == 0, "got mixed");
            // 14a9/14a10 钉住「只有空腔需要标」这条策略：0 必须和 2 走同一条路，
            // 也就是说「没标」不能有任何额外含义 —— 否则用户还得逐件标材料。
            Check("14a9 没标(0) 与 标了实心(2) 都不得判成空腔",
                  Classify.LayerType("0") != 1 && Classify.LayerType("DEFPOINTS") != 1
                  && Classify.LayerType("实心") != 1 && Classify.LayerType("材料") != 1, "got mixed");
            Check("14a10 除空心别名外，没有别的图层名会被判成空腔",
                  Classify.LayerType("0") != 1 && Classify.LayerType("轮廓") != 1
                  && Classify.LayerType("实心") != 1 && Classify.LayerType("材料") != 1
                  && Classify.LayerType("铝合金") != 1 && Classify.LayerType("M-ALU") != 1
                  && Classify.LayerType("空心-1") == 1, "got mixed");

            Check("14b1 TypeName 1 → 空心", Classify.TypeName(1) == "空心", Classify.TypeName(1));
            Check("14b2 TypeName 2 → 实心", Classify.TypeName(2) == "实心", Classify.TypeName(2));
            Check("14b3 TypeName 0 / 其它 → 实心(默认)（0.6.2 起不再叫「未定」）",
                  Classify.TypeName(0) == "实心(默认)" && Classify.TypeName(7) == "实心(默认)", "got mixed");
        }

        // ---------------------------------------------------------- 15. 选取策略（面域优先）
        // 用户的规矩：「如果既有面域又有块参照，以面域优先；如果没有面域，那就直接实体。」
        {
            // 15a 有面域 → 块参照不参与
            Check("15a1 有 1 件面域时，块参照不参与建模",
                  AssetPolicy.UseBlockReferences(1) == false, "got true");
            Check("15a2 有 3 件面域时，块参照不参与建模",
                  AssetPolicy.UseBlockReferences(3) == false, "got true");
            // 15b 没面域 → 块参照就是唯一来源，照常拆
            Check("15b1 一件面域都没有时，用块参照里的实体",
                  AssetPolicy.UseBlockReferences(0) == true, "got false");
            Check("15b2 负数（理论上不会出现）也当没面域",
                  AssetPolicy.UseBlockReferences(-1) == true, "got false");

            // 15c/15d 两条说明都只在「确实发生了那件事」时才出声，
            //        而且必须点名件数 —— 少建了几块必须能一眼看到。
            Check("15c1 面域优先：有面域 + 有块参照 → 出声，且报出两个件数",
                  AssetPolicy.RegionFirstNote(2, 4) != null
                  && AssetPolicy.RegionFirstNote(2, 4).Contains("2")
                  && AssetPolicy.RegionFirstNote(2, 4).Contains("4")
                  && AssetPolicy.RegionFirstNote(2, 4).Contains("面域优先"),
                  AssetPolicy.RegionFirstNote(2, 4) ?? "null");
            Check("15c2 面域优先：没有块参照就不出声",
                  AssetPolicy.RegionFirstNote(2, 0) == null, "got a note");
            Check("15c3 面域优先：没有面域就不出声",
                  AssetPolicy.RegionFirstNote(0, 4) == null, "got a note");

            Check("15d1 只有块参照 → 出声",
                  AssetPolicy.BlockRefFallbackNote(0, 3) != null, "got null");
            Check("15d2 只有块参照：报出块参照件数",
                  AssetPolicy.BlockRefFallbackNote(0, 3).Contains("3"),
                  AssetPolicy.BlockRefFallbackNote(0, 3) ?? "null");
            Check("15d3 有面域时就不再拿块参照兜底，不出声",
                  AssetPolicy.BlockRefFallbackNote(2, 3) == null, "got a note");
            Check("15d4 什么都没有（既没面域也没块参照）也不出声",
                  AssetPolicy.BlockRefFallbackNote(0, 0) == null, "got a note");

            // 15e/15f 两条说明互斥 —— 绝不可能同时提示「面域优先」和「用块兜底」，
            //         而「有面域 + 有块参照」这种最要紧的组合必须走「面域优先」那条。
            Check("15e 两条说明互斥（不会同时出声）",
                  !(AssetPolicy.RegionFirstNote(2, 3) != null
                    && AssetPolicy.BlockRefFallbackNote(2, 3) != null), "got both");
            Check("15f 有面域 + 有块参照 → 只出「面域优先」，不出兜底",
                  AssetPolicy.RegionFirstNote(2, 3) != null
                  && AssetPolicy.BlockRefFallbackNote(2, 3) == null, "got mixed");
        }

        // ---------------------------------------------------------- 外观颜色
        // 颜色字符串是资产 JSON 里少见的「人也能手改」的字段，所以边界要多测一点：
        // 写错一个字符不能把整份资产读崩，也不能让料变成白色（白色在 CAD 里等于没上色）。
        {
            int r, g, b;

            Check("16a #RRGGBB 正常解析",
                  ColorHex.TryParse("#75757F", out r, out g, out b) && r == 117 && g == 117 && b == 127,
                  "got " + r + "," + g + "," + b);
            Check("16b 不带 # 也能解析",
                  ColorHex.TryParse("75757f", out r, out g, out b) && r == 117 && g == 117 && b == 127,
                  "got " + r + "," + g + "," + b);
            Check("16c 三位缩写 #757 展开成 #775577",
                  ColorHex.TryParse("#757", out r, out g, out b) && r == 0x77 && g == 0x55 && b == 0x77,
                  "got " + r + "," + g + "," + b);
            Check("16d 大小写混写 + 前后空格",
                  ColorHex.TryParse("  #E9eCeF  ", out r, out g, out b) && r == 0xE9 && g == 0xEC && b == 0xEF,
                  "got " + r + "," + g + "," + b);
            Check("16e 空串/null/位数不对/非十六进制 一律拒绝",
                  !ColorHex.TryParse("", out r, out g, out b)
                  && !ColorHex.TryParse(null, out r, out g, out b)
                  && !ColorHex.TryParse("#12345", out r, out g, out b)
                  && !ColorHex.TryParse("#GGGGGG", out r, out g, out b)
                  && !ColorHex.TryParse("红", out r, out g, out b), "accepted something");
            Check("16f Normalize 统一成大写 #RRGGBB",
                  ColorHex.Normalize("#75757f") == "#75757F"
                  && ColorHex.Normalize("757") == "#775577"
                  && ColorHex.Normalize("乱写") == "", "got " + ColorHex.Normalize("#75757f"));

            // 铝的两种颜色 = 用户实拍（立面 #75757F）+ 铝本色（截面 #E9ECEF）。
            MaterialDef alu = Materials.Find("铝");
            Check("16g 铝的默认立面色 = 实拍红框灰 #75757F",
                  alu != null && alu.FaceColor == "#75757F", alu == null ? "no 铝" : alu.FaceColor);
            Check("16h 铝的默认截面色 = 银白 #E9ECEF",
                  alu != null && alu.SectionColor == "#E9ECEF", alu == null ? "no 铝" : alu.SectionColor);

            Check("16i 资产没填颜色 → 用材料表默认",
                  Materials.Appearance("铝", "", false) == "#75757F"
                  && Materials.Appearance("EPDM", "", false) == "#2C2C30", "got fallback");
            Check("16j 旧内置色会被升级（老资产不改 JSON 也对）",
                  Materials.Appearance("铝", "#B8BEC6", false) == "#75757F"
                  && Materials.Appearance("铝", "#8C949E", true) == "#E9ECEF", "legacy not upgraded");
            Check("16k 用户自己改过的颜色要尊重（不升级，只统一大小写）",
                  Materials.Appearance("铝", "#123456", false) == "#123456"
                  && Materials.Appearance("铝", "#8050a0", false) == "#8050A0", "overrode user color");
            Check("16l 不认识的料也有安全色（面 #A0A0A0 / 截面 #808080）",
                  Materials.Appearance("未知料", "", false) == "#A0A0A0"
                  && Materials.Appearance("未知料", "", true) == "#808080", "no safety color");
            Check("16m 乱写的颜色当没填，退回默认而不是变白",
                  Materials.Appearance("铝", "乱写", false) == "#75757F", "garbage not ignored");
        }

        // ---------------------------------------------------------- 面级上色
        // 用户要的三色：端面/切面银、空腔壁银、Z 向侧壁 = 来源图层色（2026-12-13）。
        // 判据全在几何上（面心投影 + 法向 z），所以能离线测 —— CAD 端只负责把
        // Brep 的面喂进来、把颜色刷回去。
        {
            const string EXT = "#75757F";
            const string SEC = "#E9ECEF";

            Check("17a 端面判定：只有法向几乎平行 Z 才算端面",
                  FacePaint.IsCapFace(1.0) && FacePaint.IsCapFace(-1.0) && FacePaint.IsCapFace(0.999)
                  && !FacePaint.IsCapFace(0.9) && !FacePaint.IsCapFace(0.707),
                  "cap threshold off");

            ContourLoop sq = new ContourLoop();
            sq.Add(0, 0, 0); sq.Add(10, 0, 0); sq.Add(10, 10, 0); sq.Add(0, 10, 0);

            Near("17b 面心正落在直边上 → 距离 0", FacePaint.DistanceToLoop(sq, 5, 0), 0.0, 1e-9);
            Near("17c 边外 2mm → 距离 2", FacePaint.DistanceToLoop(sq, 5, -2), 2.0, 1e-9);
            Near("17d 方框中心 → 距离 5", FacePaint.DistanceToLoop(sq, 5, 5), 5.0, 1e-9);

            // 圆弧按真弧算：半圆 R=5，(0,0)→(10,0) bulge=1，弧顶在 (5,-5)。
            Near("17e 弧上的点距离 = 0（按真弧，不按弦）",
                 FacePaint.DistanceToSeg(0, 0, 1.0, 10, 0, 5, -5), 0.0, 1e-6);
            Near("17f 圆心到圆弧 = 半径 5",
                 FacePaint.DistanceToSeg(0, 0, 1.0, 10, 0, 5, 0), 5.0, 1e-6);
            Near("17g 弧外 2mm → 距离 2",
                 FacePaint.DistanceToSeg(0, 0, 1.0, 10, 0, 5, -7), 2.0, 1e-6);

            // 与「离散成折线再算」交叉校验：两条算法必须给出同一个答案，
            // 否则弧面会被判成全在内部（于是整根料的圆弧侧壁都会变成银色）。
            List<double> arcPts = new List<double>();
            arcPts.Add(0); arcPts.Add(0);
            ArcMath.AppendPoints(arcPts, 0, 0, 10, 0, 1.0, 1.0);
            double worst = 0;
            for (int k = 0; k < 60; k++)
            {
                double px = -3.0 + k * 0.27;
                double py = -9.0 + k * 0.31;
                double byArc = FacePaint.DistanceToSeg(0, 0, 1.0, 10, 0, px, py);
                double byPoly = double.MaxValue;
                for (int seg = 0; seg + 3 < arcPts.Count; seg += 2)
                {
                    double ax = arcPts[seg], ay = arcPts[seg + 1];
                    double bx = arcPts[seg + 2], by = arcPts[seg + 3];
                    double dx = bx - ax, dy = by - ay;
                    double len2 = dx * dx + dy * dy;
                    double t = len2 < 1e-12 ? 0 : ((px - ax) * dx + (py - ay) * dy) / len2;
                    if (t < 0) t = 0; else if (t > 1) t = 1;
                    double ddx = px - (ax + t * dx), ddy = py - (ay + t * dy);
                    double d = Math.Sqrt(ddx * ddx + ddy * ddy);
                    if (d < byPoly) byPoly = d;
                }
                double diff = Math.Abs(byArc - byPoly);
                if (diff > worst) worst = diff;
            }
            Check("17h 圆弧距离与离散折线距离一致（误差 < 0.02mm）", worst < 0.02, "worst=" + worst);

            // 带空腔的部件：外框 0..100，空腔 20..80（IsHole）
            ContourData part = new ContourData();
            ContourLoop body = new ContourLoop();
            body.Add(0, 0, 0); body.Add(100, 0, 0); body.Add(100, 100, 0); body.Add(0, 100, 0);
            ContourLoop hole = new ContourLoop();
            hole.Add(20, 20, 0); hole.Add(80, 20, 0); hole.Add(80, 80, 0); hole.Add(20, 80, 0);
            hole.IsHole = true; hole.Kind = "hole"; hole.Depth = 1;
            part.Loops.Add(body);
            part.Loops.Add(hole);

            Check("17i 侧壁落在材料环上 → 外观色（图层线段色）",
                  FacePaint.Classify(part, 0, 50, 0, EXT, SEC) == EXT,
                  "got " + FacePaint.Classify(part, 0, 50, 0, EXT, SEC));
            Check("17j 空腔壁 → 截面色（空腔看起来是银的）",
                  FacePaint.Classify(part, 20, 50, 0, EXT, SEC) == SEC,
                  "got " + FacePaint.Classify(part, 20, 50, 0, EXT, SEC));
            Check("17k 斜切面留在剖面上的面 → 截面色（不是侧壁）",
                  FacePaint.Classify(part, 10, 50, 0, EXT, SEC) == SEC,
                  "got " + FacePaint.Classify(part, 10, 50, 0, EXT, SEC));
            Check("17l 端面（法向平行 Z）→ 截面色，与位置无关",
                  FacePaint.Classify(part, 0, 50, 1.0, EXT, SEC) == SEC
                  && FacePaint.Classify(part, 0, 50, -1.0, EXT, SEC) == SEC, "cap not silver");
            Check("17m 没有部件轮廓（现场拉伸那条路）→ 一律截面色，不抛异常",
                  FacePaint.Classify(null, 3, 4, 0, EXT, SEC) == SEC
                  && FacePaint.Classify(part, 0, 50, 0, "", SEC) == SEC, "empty part not silver");

            Near("17n ToHex 越界夹到 0..255",
                 ColorHex.ToHex(-5, 300, 128) == "#00FF80" ? 0 : 1, 0, 0.5);
            Check("17o ToHex 输出与大写 Normalize 对齐",
                  ColorHex.ToHex(0x75, 0x75, 0x7F) == ColorHex.Normalize("#75757f"), "hex mismatch");

            // 逐环颜色（0.9.1）：侧壁取「最近那一圈自己的颜色」，同层不同色的多段线才分得开
            body.Color = "#102030";
            Check("17p 材料环自己带色 → 侧壁用它，压过外观色",
                  FacePaint.Classify(part, 0, 50, 0, EXT, SEC) == "#102030",
                  "got " + FacePaint.Classify(part, 0, 50, 0, EXT, SEC));
            hole.Color = "#405060";
            Check("17q 空腔环自己带色 → 空腔壁用它，压过默认银",
                  FacePaint.Classify(part, 20, 50, 0, EXT, SEC) == "#405060",
                  "got " + FacePaint.Classify(part, 20, 50, 0, EXT, SEC));
            Check("17r 端面不受环颜色影响（喷漆铝切开就是铝本色）",
                  FacePaint.Classify(part, 0, 50, 1.0, EXT, SEC) == SEC, "cap took loop color");
            Check("17s 环颜色为空 → 退回外观色 / 截面色",
                  (body.Color = "") == "" && FacePaint.Classify(part, 0, 50, 0, EXT, SEC) == EXT
                  && (hole.Color = "") == "" && FacePaint.Classify(part, 20, 50, 0, EXT, SEC) == SEC,
                  "empty loop color did not fall back");
        }

        // ---------------------------------------------------------- [18] 中部切片数学
        // 对应 2026-12-13 的 WS_CUT 第三版：铰边（方向）+ 倾角 -> 一张无限平面，
        // 用它把构件从中间剖成两段。钉住四件事：
        //   1) 0 度的平面必须垂直于料轴（用户说的"正切"）；
        //   2) 倾角正负往两头倒，90 度时平面躺平（和料轴平行）；
        //   3) 切片四边要真的长在平面上（含 90 度这种退化情形）；
        //   4) 没切到料的平面必须能被识别出来，命令里要报错而不是把料削没。
        {
            Func<double, double, bool> eq = (g, w) => System.Math.Abs(g - w) <= 1e-9;

            double[] d0 = SliceMath.HingeDir(0), d90 = SliceMath.HingeDir(90);
            Check("18a 铰边方向 0度 = +U，90度 = +V",
                  eq(d0[0], 1) && eq(d0[1], 0) && eq(d90[0], 0) && eq(d90[1], 1), "hinge dir wrong");

            double[] n0 = SliceMath.CutNormal(0, 0);
            Check("18b 0度倾角 -> 平面法线就是料轴（垂直料轴正切）",
                  eq(n0[2], 1) && eq(n0[0], 0) && eq(n0[1], 0), "cut normal at 0 deg is not +Z");

            double[] n90u = SliceMath.CutNormal(0, 90);
            Check("18c 绕 +U 转 90 度 -> 法线变成 -V（平面躺平）",
                  eq(n90u[1], -1) && eq(n90u[2], 0), "cut normal at 90 deg about U wrong");

            double[] n90v = SliceMath.CutNormal(90, 90);
            Check("18d 铰边沿 +V 时，转 90 度法线变成 +U",
                  eq(n90v[0], 1) && eq(n90v[2], 0), "cut normal at 90 deg about V wrong");

            double[] np = SliceMath.CutNormal(30, 20), nm = SliceMath.CutNormal(30, -20);
            Check("18e 倾角正负对称（往两头倒）",
                  eq(np[1], -nm[1]) && eq(np[2], nm[2]), "tilt sign not symmetric");

            Near("18f 切片半边长 = 外接圆半径 + 余量",
                 0.5 * System.Math.Sqrt(100 * 100 + 60 * 60) + 30, SliceMath.PaneHalf(100, 60, 30), 1e-6);

            double[][] c0 = SliceMath.PaneCorners(0, 0, 300, 0, 0, 50);
            bool flat0 = true;
            for (int i = 0; i < 4; i++) if (!eq(c0[i][2], 300)) flat0 = false;
            Check("18g 0度切片的四角都在同一个 z 上（竖直切片）", flat0, "corners not at midZ");

            double[] hinge = new double[] { 0, 0, 300 };
            double[][] c90 = SliceMath.PaneCorners(0, 0, 300, 0, 90, 50);
            bool onPlane = true;
            for (int i = 0; i < 4; i++)
                if (System.Math.Abs(SliceMath.PlaneDistance(hinge, n90u, c90[i])) > 1e-9) onPlane = false;
            Check("18h 90度切片的四角仍落在自己那张平面上", onPlane, "corner off plane");

            bool span90 = true;
            for (int i = 0; i < 4; i++) if (!eq(c90[i][1], 0)) span90 = false;
            Check("18i 90度切片的四角落在 y=0 平面上（绕铰边躺平）", span90, "corner not on hinge plane");

            double lo, hi;
            bool cross = SliceMath.CrossesMaterial(hinge, n0, 100, 60, 600, out lo, out hi);
            Check("18j 垂直料轴的中分平面切得到料",
                  cross && lo < 0 && hi > 0 && eq(lo, -300) && eq(hi, 300),
                  "crosses=" + cross + " lo=" + lo + " hi=" + hi);

            double lo2, hi2;
            bool miss = SliceMath.CrossesMaterial(new double[] { 200, 0, 300 }, new double[] { 1, 0, 0 },
                                                  100, 60, 600, out lo2, out hi2);
            Check("18k 完全在料外侧的平面必须报没切到", !miss, "outside plane reported as cutting");

            double lo3, hi3;
            bool touch = SliceMath.CrossesMaterial(new double[] { 0, 0, 600 }, n0, 100, 60, 600, out lo3, out hi3);
            Check("18l 平面刚好擦着料端面算没切到（不许留空壳）", !touch, "touch plane counted as cut");
        }
        // ---------------------------------------------------------- [19] 两点定铰边（第三版）
        // 用户 2026-12-13：「我想用两点来确定铰边」「切角就是铰边+角度切掉，两端构件都保留」。
        // 钉住新加的这套数学：法向跟铰边走、切片整块落在切面上、尺寸一定盖得住整根料。
        {
            Func<double, double, bool> eq = (g, w) => System.Math.Abs(g - w) <= 1e-9;

            double[] ux = new double[] { 1, 0, 0 }, uy = new double[] { 0, 1, 0 };

            double[] nA = SliceMath.CutNormalFromHinge(ux, 0);
            Check("19a 铰边沿 U、0度 -> 切面法向 = +Z（正着切一刀）",
                  eq(nA[2], 1) && eq(nA[0], 0) && eq(nA[1], 0), "n=" + nA[0] + "," + nA[1] + "," + nA[2]);

            double[] nB = SliceMath.CutNormalFromHinge(ux, 90);
            Check("19b 铰边沿 U、转90度 -> 法向 = -V（面躺平）",
                  eq(nB[1], -1) && eq(nB[2], 0), "n=" + nB[0] + "," + nB[1] + "," + nB[2]);

            double[] nC = SliceMath.CutNormalFromHinge(uy, 90);
            Check("19c 铰边沿 V、转90度 -> 法向 = +U",
                  eq(nC[0], 1) && eq(nC[2], 0), "n=" + nC[0] + "," + nC[1] + "," + nC[2]);

            // 不管铰边怎么斜、角度怎么转，法向都必须垂直于铰边本身（不然就绕着线转不起来）
            bool perp = true;
            double[] odd = SliceMath.Normalize(new double[] { 0.3, 0.4, 0.5 });
            for (int i = 0; i <= 8; i++)
            {
                double[] nn = SliceMath.CutNormalFromHinge(odd, i * 15.0 - 60.0);
                if (System.Math.Abs(SliceMath.Dot(nn, odd)) > 1e-9) perp = false;
            }
            Check("19d 任意角度下法向都垂直于铰边", perp, "normal not perpendicular to hinge");

            double[] dir = SliceMath.DirBetween(new double[] { 10, 0, 0 }, new double[] { 10, 0, 50 });
            Check("19e 两点定方向：沿 +Z 竖直向上",
                  eq(dir[0], 0) && eq(dir[1], 0) && eq(dir[2], 1), "dir wrong");
            Check("19f 两点重合 -> 拒绝（返回 null，命令报铰边太短）",
                  SliceMath.DirBetween(new double[] { 5, 5, 5 }, new double[] { 5, 5, 5 }) == null, "degenerate accepted");

            double[] onLine = SliceMath.ClosestOnLine(new double[] { 0, 0, 0 },
                new double[] { 0, 0, 1 }, new double[] { 30, 20, 300 });
            Check("19g 切片中心落在料的长度中点上（跟用户点得偏不偏无关）",
                  eq(onLine[0], 0) && eq(onLine[1], 0) && eq(onLine[2], 300),
                  "c=" + onLine[0] + "," + onLine[1] + "," + onLine[2]);

            // 切片尺寸：100x60x600 的料，铰边斜 30 度，切片在两个面内方向上都盖得住外包盒
            double[] hinge = new double[] { 50, 30, 100 };
            double[] u30 = SliceMath.Normalize(new double[] { 1, 0.577350269189626, 0 });   // 30 度
            double[] n30 = SliceMath.CutNormalFromHinge(u30, 25);
            double[] c30 = SliceMath.ClosestOnLine(hinge, u30, new double[] { 50, 30, 300 });
            double half = SliceMath.PaneHalfFor(hinge, u30, n30, 100, 60, 600, 20);
            // 自己按定义再算一遍最大距离（切片中心 = 料长中点投到铰边上），比的是"取最大值"这件事
            double[] ua = SliceMath.Normalize(u30);
            double[] ub = SliceMath.Normalize(SliceMath.Cross(n30, ua));
            double[] boxC = new double[] { 50, 30, 300 };
            double tt = SliceMath.Dot(new double[] { boxC[0] - hinge[0], boxC[1] - hinge[1], boxC[2] - hinge[2] }, ua);
            double[] cExp = new double[] { hinge[0] + ua[0] * tt, hinge[1] + ua[1] * tt, hinge[2] + ua[2] * tt };
            double need = 0;
            for (int i = 0; i < 8; i++)
            {
                double[] corner = new double[] {
                    ((i & 1) == 0) ? 0.0 : 100.0,
                    ((i & 2) == 0) ? 0.0 : 60.0,
                    ((i & 4) == 0) ? 0.0 : 600.0 };
                double[] w = new double[] { corner[0] - cExp[0], corner[1] - cExp[1], corner[2] - cExp[2] };
                need = System.Math.Max(need, System.Math.Abs(SliceMath.Dot(w, ua)));
                need = System.Math.Max(need, System.Math.Abs(SliceMath.Dot(w, ub)));
            }
            Check("19h 切片半边长 = 外包盒最远角的距离 + 余量",
                  System.Math.Abs(half - (need + 20)) < 1e-6, "half=" + half + " need=" + (need + 20));

            double[] bAxis = SliceMath.Cross(n30, SliceMath.Normalize(u30));
            bool covers = true;
            for (int i = 0; i < 8; i++)
            {
                double[] corner = new double[] {
                    ((i & 1) == 0) ? 0.0 : 100.0,
                    ((i & 2) == 0) ? 0.0 : 60.0,
                    ((i & 4) == 0) ? 0.0 : 600.0 };
                double[] w = new double[] { corner[0] - c30[0], corner[1] - c30[1], corner[2] - c30[2] };
                if (System.Math.Abs(SliceMath.Dot(w, u30)) > half) covers = false;
                if (System.Math.Abs(SliceMath.Dot(w, bAxis)) > half) covers = false;
            }
            Check("19i 外包盒 8 个角都在切片范围内（不漏料）", covers, "corner outside pane");

            double[][] q = SliceMath.PaneQuad(c30, u30, n30, half);
            bool onPlane = true, sized = true;
            for (int i = 0; i < 4; i++)
            {
                if (System.Math.Abs(SliceMath.PlaneDistance(c30, n30, q[i])) > 1e-9) onPlane = false;
                double[] w = new double[] { q[i][0] - c30[0], q[i][1] - c30[1], q[i][2] - c30[2] };
                if (System.Math.Abs(System.Math.Abs(SliceMath.Dot(w, SliceMath.Normalize(u30))) - half) > 1e-6) sized = false;
                if (System.Math.Abs(System.Math.Abs(SliceMath.Dot(w, bAxis)) - half) > 1e-6) sized = false;
            }
            Check("19j 切片四角都落在切面上", onPlane, "corner off plane");
            Check("19k 切片四角正好在 ±half 上（方形、不缺角）", sized, "quad size wrong");

            // 切不切得到料：法向跟铰边走以后，判断不能再用"法向≡Z"的老假设
            double lo, hi;
            bool cuts = SliceMath.CrossesMaterial(new double[] { 0, 0, 300 }, n30, 100, 60, 600, out lo, out hi);
            Check("19l 斜着的切面照样能判出切得到料", cuts, "slanted plane not detected");
            bool outside = SliceMath.CrossesMaterial(new double[] { 0, 0, -900 }, n30, 100, 60, 600, out lo, out hi);
            Check("19m 平面整体在料外时必须报没切到", !outside, "outside plane accepted");
        }

        // ---------------------------------------------------------- [20] 平面切法（视线锁铰边、拖线定角，第四版）
        {
            // 用户原话：选择平面切法后，视线转到「铰边垂直的平面」上，从铰点摆一条线预览角度，
            // 锁定后切角、两端都保留。拖拽的角度靠 QuadCutMath.TiltDegFromCursor 读，
            // 它必须和 SliceMath.CutNormalFromHinge（= RotateAbout(n0, dL, θ)）严格互逆。
            double[][] hinges = new double[][] {
                new double[] { 1, 0, 0 },
                new double[] { 0, 1, 0 },
                SliceMath.Normalize(new double[] { 1, 1, 0 }),
                SliceMath.Normalize(new double[] { 1, 1, 1 }) };
            double[] pivot = new double[] { 40, -25, 310 };
            Random rnd = new Random(20261213);
            int worst = 0;
            double worstErr = 0;
            for (int h = 0; h < hinges.Length; h++)
            {
                double[] d = hinges[h];
                double[] n0 = SliceMath.CutNormalFromHinge(d, 0.0);

                // 拖拽点放在 a + RotateAbout(n0, d, θ)·r 上，读回来必须还是 θ
                for (int t = 0; t < 7; t++)
                {
                    double th = -80.0 + 160.0 * t / 6.0;
                    double r = 200.0 + rnd.NextDouble() * 300.0;
                    double[] dir = SliceMath.CutNormalFromHinge(d, th);
                    double[] cursor = new double[] {
                        pivot[0] + dir[0] * r, pivot[1] + dir[1] * r, pivot[2] + dir[2] * r };
                    double got = QuadCutMath.TiltDegFromCursor(cursor, pivot, d, n0, 0.0, 89.0);
                    double e = Math.Abs(got - th);
                    if (e > worstErr) { worstErr = e; worst = h; }
                }

                // 鼠标压在铰边线上（跟铰边共线）→ 判不出来，返回 NaN，调用方保持原角
                double[] onLine = new double[] {
                    pivot[0] + d[0] * 173.0, pivot[1] + d[1] * 173.0, pivot[2] + d[2] * 173.0 };
                double nan = QuadCutMath.TiltDegFromCursor(onLine, pivot, d, n0, 0.0, 89.0);
                Check("20b 鼠标压在铰边线上时判不出角度（返回 NaN，界面保持原角）",
                      double.IsNaN(nan), "expected NaN on hinge line");

                // 超出上限必须夹到 ±89（再大就翻到料另一侧去了）
                double[] far = SliceMath.CutNormalFromHinge(d, 95.0);
                double clamped = QuadCutMath.TiltDegFromCursor(
                    new double[] { pivot[0] + far[0] * 250, pivot[1] + far[1] * 250, pivot[2] + far[2] * 250 },
                    pivot, d, n0, 0.0, 89.0);
                Check("20c 拖过 89° 时角度必须夹到上限（不会翻面）",
                      Math.Abs(clamped - 89.0) < 1e-9, "clamp failed: " + clamped.ToString("0.####"));
            }
            Check("20a 拖拽点落在各个角度上，读回来的角度必须一致（四组铰边 × 七个角度）",
                  worstErr < 1e-6, "worst off by " + worstErr.ToString("0.######") + "° (hinge " + worst + ")");

            Check("20d 拖拽角度吸附到 0.5°（避免 27.318…° 这种脏数）",
                  Math.Abs(QuadCutMath.SnapDeg(27.3, 0.5) - 27.5) < 1e-9
                  && Math.Abs(QuadCutMath.SnapDeg(-12.2, 0.5) + 12.0) < 1e-9,
                  "snap wrong");

            // 平面切法的平面和拧角度那版必须是同一个家：CutNormalFromHinge 用同一套旋转
            double[] viaRot = QuadCutMath.RotateAbout(
                SliceMath.CutNormalFromHinge(new double[] { 0, 1, 0 }, 0.0), new double[] { 0, 1, 0 }, 33.0);
            double[] viaCut = SliceMath.CutNormalFromHinge(new double[] { 0, 1, 0 }, 33.0);
            double diff = Math.Sqrt(
                (viaRot[0] - viaCut[0]) * (viaRot[0] - viaCut[0]) +
                (viaRot[1] - viaCut[1]) * (viaRot[1] - viaCut[1]) +
                (viaRot[2] - viaCut[2]) * (viaRot[2] - viaCut[2]));
            Check("20e 拖拽算出来的法向与「铰边+角度」那套完全一致",
                  diff < 1e-12, "normal mismatch " + diff.ToString("0.#######"));
        }

        {
            Log.AppendLine();
            Log.AppendLine("=== [21] 点定平面：铰边 + 一个点 → 切面 ===");

            double[] pivot = new double[] { 40, -25, 310 };
            double[][] hinges = new double[][] {
                new double[] { 1, 0, 0 },
                SliceMath.Normalize(new double[] { 1, 1, 0 }),
                SliceMath.Normalize(new double[] { 0, 1, 1 }) };
            Random rnd = new Random(20261214);
            double worstD = 0, worstPar = 0, worstPerp = 0, worstUnit = 0;

            foreach (double[] h in hinges)
            {
                for (int i = 0; i < 9; i++)
                {
                    double deg = -80.0 + 20.0 * i;
                    double[] n = SliceMath.CutNormalFromHinge(h, deg);
                    double[] b = SliceMath.Normalize(SliceMath.Cross(h, n));   // 切面内、垂于铰边的方向
                    double r = 40.0 + rnd.NextDouble() * 460.0;
                    double[] q = new double[] {
                        pivot[0] + b[0] * r, pivot[1] + b[1] * r, pivot[2] + b[2] * r };
                    double[] got = SliceMath.PlaneNormalFromLine(pivot, h, q);
                    if (got == null) { worstD = 1e9; continue; }

                    worstD = Math.Max(worstD, Math.Abs(SliceMath.PlaneDistance(pivot, got, q)));
                    worstPar = Math.Max(worstPar, Math.Abs(Math.Abs(SliceMath.Dot(got, n)) - 1.0));
                    worstPerp = Math.Max(worstPerp, Math.Abs(SliceMath.Dot(got, SliceMath.Normalize(h))));
                    worstUnit = Math.Max(worstUnit, Math.Abs(SliceMath.Len(got) - 1.0));
                }
            }
            Check("21a 点落在切面上、法向与「铰边+角度」那张面平行、⊥ 铰边、单位长度（三组铰边 × 九个角度）",
                  worstD < 1e-9 && worstPar < 1e-12 && worstPerp < 1e-12 && worstUnit < 1e-12,
                  "d=" + worstD.ToString("0.######") + " par=" + worstPar.ToString("0.########")
                  + " perp=" + worstPerp.ToString("0.########") + " unit=" + worstUnit.ToString("0.########"));

            double[] hz = SliceMath.Normalize(new double[] { 1, 1, 0 });
            double[] onHinge = new double[] {
                pivot[0] + hz[0] * 211.0, pivot[1] + hz[1] * 211.0, pivot[2] };
            Check("21b 点落在铰边（含延长线）上 → 返回 null（命令提示「往料里再点一点」）",
                  SliceMath.PlaneNormalFromLine(pivot, hz, onHinge) == null, "expected null on hinge");

            double[] h2 = SliceMath.Normalize(new double[] { 0, 1, 1 });
            double[] want = SliceMath.CutNormalFromHinge(h2, 27.5);
            double[] inPlane = SliceMath.Normalize(SliceMath.Cross(h2, want));   // 切面内、垂于铰边
            double[] qq = new double[] {
                pivot[0] + inPlane[0] * 120, pivot[1] + inPlane[1] * 120, pivot[2] + inPlane[2] * 120 };
            double[] got2 = SliceMath.PlaneNormalFromLine(pivot, h2, qq);
            double dotErr = Math.Abs(Math.Abs(SliceMath.Dot(got2, want)) - 1.0);
            Check("21c 由点反推的法向与「铰边+27.5°」共线（正负号无所谓，切面是同一张）",
                  dotErr < 1e-12, "mismatch " + dotErr.ToString("0.########"));

            double lo, hi;
            bool cross = SliceMath.CrossesMaterial(
                pivot, SliceMath.CutNormalFromHinge(h2, 0.0), 60, 80, 600, out lo, out hi);
            Check("21d 点定出来的切面穿过料（两侧都有料，才不会只留一段）", cross, "does not cross material");
        }

        // ---------------------------------------------------------- 写产物
        string assetPath = Path.Combine(outDir, "demo-85.wsasset.json");
        string memberPath = Path.Combine(outDir, "demo-85.member.json");
        File.WriteAllText(assetPath, assetText, new UTF8Encoding(false));
        File.WriteAllText(memberPath, memberText, new UTF8Encoding(false));

        Log.AppendLine();
        Log.AppendLine("========== 资产清单回报 ==========");
        Log.AppendLine(assetJoined);
        Log.AppendLine();
        Log.AppendLine("========== 构件清单回报 ==========");
        Log.AppendLine(memberJoined);
        Log.AppendLine();
        Log.AppendLine("========== 资产 JSON 预览（前 60 行） ==========");
        string[] jsonLines = assetText.Split('\n');
        for (int i = 0; i < jsonLines.Length && i < 60; i++) Log.AppendLine(jsonLines[i]);
        if (jsonLines.Length > 60) Log.AppendLine("... (共 " + jsonLines.Length + " 行)");

        string reportPath = Path.Combine(outDir, "CoreTests-report.txt");
        File.WriteAllText(reportPath, Log.ToString(), new UTF8Encoding(false));

        Console.WriteLine();
        Console.WriteLine("TOTAL pass=" + passed + " fail=" + failed);
        Console.WriteLine("JSON " + assetPath + " " + new FileInfo(assetPath).Length + " bytes");
        Console.WriteLine("JSON " + memberPath + " " + new FileInfo(memberPath).Length + " bytes");
        Console.WriteLine("REPORT " + reportPath);
        Console.WriteLine(failed == 0 ? "RESULT ok" : "RESULT FAIL");
        return failed == 0 ? 0 : 1;
    }
}
