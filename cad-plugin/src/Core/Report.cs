// WindowStudio 插件 · 内核层
// 清单回报、米重/报价，以及 2.5D 不变式的可计算判定。
//
// 这一块是纯逻辑（不引用 AutoCAD），所以它能在沙箱里跑出真实数字 ——
// 这正是「先把能离线自测的部分做厚」的落点。
//
// 不变式的可计算形式（关键）：
//   设 θ 为切角、spanV 为剖面在「剖面平面内、垂直于切角旋转轴」方向上的跨度（mm），
//   该端至少需要沿 Z 切掉   required = spanV × tan(θ) + 余量。
//   只要料长 L ≥ required，剖面在每一列 (x,y) 上都还留着材料 → XY 投影逐段不变 → 不变式成立。
//   于是 θ → 90° 时 required → ∞ > L，自动被排除：
//   不是「我们决定不做」，而是「做了就违反定义」。
//   由同一条式子还能反解出「给定料长下允许的最大切角」，可以直接显示给用户。
using System;
using System.Collections.Generic;
using System.Globalization;

namespace WindowStudio.Core
{
    public sealed class InvariantResult
    {
        public bool Ok;
        public double RequiredDepth;   // 需要的切深（mm）
        public double MaxAngleDeg;     // 该料长下允许的最大切角
        public string Message = "";
    }

    public static class Report
    {
        // ---------------------------------------------------------------- 数字与对齐

        public static string Fmt(double v, int decimals)
        {
            return v.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }

        /// <summary>中文字符按宽度 2 计算的显示宽度（清单回报用它对齐，避免中英混排错位）。</summary>
        public static int DisplayWidth(string s)
        {
            if (s == null) return 0;
            int w = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                w += IsWide(c) ? 2 : 1;
            }
            return w;
        }

        static bool IsWide(char c)
        {
            return (c >= 0x1100 && c <= 0x115F)
                || (c >= 0x2E80 && c <= 0xA4CF)
                || (c >= 0xAC00 && c <= 0xD7A3)
                || (c >= 0xF900 && c <= 0xFAFF)
                || (c >= 0xFE10 && c <= 0xFE19)
                || (c >= 0xFE30 && c <= 0xFE6F)
                || (c >= 0xFF00 && c <= 0xFF60)
                || (c >= 0xFFE0 && c <= 0xFFE6);
        }

        /// <summary>右补空格到指定显示宽度；超出则原样返回（不截断，宁可错位也不丢信息）。</summary>
        public static string Pad(string s, int width)
        {
            if (s == null) s = "";
            int w = DisplayWidth(s);
            if (w >= width) return s;
            return s + new string(' ', width - w);
        }

        // ---------------------------------------------------------------- 米重 / 成本

        /// <summary>米重 kg/m = Σ(部件材料净面积 mm² × 密度 kg/m³ × 1e-6)。
        ///
        /// 用 MaterialArea（外环 − 内环）而不是 p.Area：装配图里的空腔常常是**另外几个
        /// Region**（不在外形 Region 里），p.Area 等于「外形填平」的面积，拿它算米重会
        /// 明显偏大 —— 实测 85 门槛：外环 970.212、空腔 652.145，用外环算米重 2.6196 kg/m，
        /// 正确值是 0.8588 kg/m，差 3.05 倍。
        /// 注意：毛条、隔音棉同样计入 —— 它们不出实体，但真实存在重量与成本。</summary>
        public static double WeightPerMetre(AssetDef a)
        {
            double w = 0;
            for (int i = 0; i < a.Parts.Count; i++)
            {
                PartRef p = a.Parts[i];
                ClassProp c = a.FindClass(p.ClassCode);
                string mat = (c == null) ? "" : c.Material;
                w += p.MaterialArea * Materials.DensityOf(mat) * 1e-6;
            }
            return w;
        }

        public static double TotalWeight(AssetDef a, double lengthMm)
        {
            return WeightPerMetre(a) * lengthMm / 1000.0;
        }

        public static double CostPerMetre(AssetDef a)
        {
            double cost = 0;
            for (int i = 0; i < a.Parts.Count; i++)
            {
                PartRef p = a.Parts[i];
                ClassProp c = a.FindClass(p.ClassCode);
                string mat = (c == null) ? "" : c.Material;
                cost += p.MaterialArea * Materials.DensityOf(mat) * 1e-6 * Materials.PriceOf(mat);
            }
            return cost;
        }

        /// <summary>按分类统计（面积 / 件数），清单回报用。</summary>
        public static Dictionary<string, int> CountByClass(AssetDef a)
        {
            Dictionary<string, int> n = new Dictionary<string, int>();
            for (int i = 0; i < a.Parts.Count; i++)
            {
                string code = a.Parts[i].ClassCode;
                if (n.ContainsKey(code)) n[code] = n[code] + 1;
                else n[code] = 1;
            }
            return n;
        }

        /// <summary>按分类统计材料净面积（外环 − 内环）。
        /// 必须用 MaterialArea 而不是 Area：要和「XY 投影」那一行的口径一致，
        /// 否则表里写的面积（外形填平）会比净面积大出一整块空腔。</summary>
        public static Dictionary<string, double> AreaByClass(AssetDef a)
        {
            Dictionary<string, double> s = new Dictionary<string, double>();
            for (int i = 0; i < a.Parts.Count; i++)
            {
                string code = a.Parts[i].ClassCode;
                double ar = a.Parts[i].MaterialArea;
                if (s.ContainsKey(code)) s[code] = s[code] + ar;
                else s[code] = ar;
            }
            return s;
        }

        public static int LayerCount(AssetDef a)
        {
            List<string> seen = new List<string>();
            for (int i = 0; i < a.Parts.Count; i++)
            {
                string L = a.Parts[i].Layer;
                if (L == null) L = "";
                bool hit = false;
                for (int j = 0; j < seen.Count; j++) if (seen[j] == L) { hit = true; break; }
                if (!hit) seen.Add(L);
            }
            return seen.Count;
        }

        // ---------------------------------------------------------------- 加工目标

        /// <summary>本次加工作用到哪些部件。
        /// AluOnly=true 时排除「不参与切角」的分类（胶条/毛条/玻璃棉/玻璃…）。
        /// 这条在真实 45° 组角里是必须的：铝型材切 45°，胶条不切。</summary>
        public static List<PartRef> CutTargets(AssetDef a, CutSpec cut)
        {
            List<PartRef> list = new List<PartRef>();
            for (int i = 0; i < a.Parts.Count; i++)
            {
                PartRef p = a.Parts[i];
                ClassProp c = a.FindClass(p.ClassCode);
                bool participates = (c == null) || c.ParticipatesCut;
                if (cut.AluOnly && !participates) continue;
                list.Add(p);
            }
            return list;
        }

        // ---------------------------------------------------------------- 不变式判定

        /// <summary>端部「角度切角」是否保持 XY 投影不变。</summary>
        public static InvariantResult CheckAngleCut(string end, double angleDeg, double spanV, double lengthMm, double clearanceMm)
        {
            InvariantResult r = new InvariantResult();

            double rad = angleDeg * Math.PI / 180.0;
            double tan = Math.Tan(rad);

            r.RequiredDepth = Math.Abs(spanV * tan) + clearanceMm;
            r.MaxAngleDeg = Math.Atan(Math.Max(0.0, (lengthMm - clearanceMm) / Math.Max(1e-9, spanV))) * 180.0 / Math.PI;
            r.Ok = (angleDeg > 0 && angleDeg < 90 && lengthMm >= r.RequiredDepth);

            string who = (end == "left") ? "左端" : ((end == "right") ? "右端" : "端部");

            if (!r.Ok)
            {
                if (angleDeg <= 0)
                    r.Message = who + "切角角度必须为正。";
                else if (angleDeg >= 90)
                    r.Message = who + "切角 " + Fmt(angleDeg, 2) + "° 已使切面平行于 Z 轴 → 会把整列材料削掉，"
                              + "改变 XY 投影，违反不变式。";
                else
                    r.Message = who + "切角 " + Fmt(angleDeg, 2) + "° 需切深 " + Fmt(r.RequiredDepth, 2)
                              + " mm > 料长 " + Fmt(lengthMm, 2) + " mm → 会削穿某一列 (x,y)，违反不变式。";
                return r;
            }

            r.Message = who + "切角 " + Fmt(angleDeg, 2) + "°：需切深 " + Fmt(r.RequiredDepth, 2)
                      + " mm（剖面跨度 " + Fmt(spanV, 2) + " × tan" + Fmt(angleDeg, 2) + "° + 余量 " + Fmt(clearanceMm, 2)
                      + "），料长 " + Fmt(lengthMm, 2) + " mm → XY 投影逐段不变 ✓（本料长下最大允许 "
                      + Fmt(r.MaxAngleDeg, 2) + "°）";
            return r;
        }

        static InvariantResult CheckSpec(string end, CutSpec c, AssetDef a, double lengthMm, double clearanceMm)
        {
            string who = (end == "left") ? "左端" : "右端";

            if (c.Mode == CutMode.Angle)
                return CheckAngleCut(end, c.AngleDeg, a.SpanV, lengthMm, clearanceMm);

            if (c.Mode == CutMode.Plane)
            {
                InvariantResult rp = new InvariantResult();
                rp.MaxAngleDeg = 90;
                rp.RequiredDepth = 0;
                rp.Ok = true;
                rp.Message = who + "平面切角：保持 XY 投影不变的条件是 —— 切平面必须包含 Z 方向"
                           + "（即法向 ⟂ Z，只沿 Z 去料）、且切体的 Z 区间完全落在料长 (0, "
                           + Fmt(lengthMm, 2) + ") 内。基准边「" + (c.RefEdge == null ? "" : c.RefEdge)
                           + "」由 CAD 端按真实平面判定。";
                return rp;
            }

            if (c.Mode == CutMode.Shape)
            {
                InvariantResult rs = new InvariantResult();
                rs.MaxAngleDeg = 90;
                rs.RequiredDepth = 0;
                rs.Ok = true;
                rs.Message = who + "形状切角：保持 XY 投影不变的条件是 —— 轮廓多边形沿 Z 柱状拉伸成刀体、"
                           + "不贯穿整根、且刀体 Z 区间完全落在料长 (0, " + Fmt(lengthMm, 2) + ") 内。"
                           + "由 CAD 端按真实刀体判定。";
                return rs;
            }

            InvariantResult r0 = new InvariantResult();
            r0.MaxAngleDeg = 90;
            r0.Ok = true;
            r0.Message = who + "无加工。";
            return r0;
        }

        /// <summary>对构件两端做整体判定；返回空列表表示两端都没有加工。</summary>
        public static List<KeyValuePair<string, InvariantResult>> Verify(AssetDef a, MemberInst m, double clearanceMm)
        {
            List<KeyValuePair<string, InvariantResult>> list = new List<KeyValuePair<string, InvariantResult>>();
            if (m.Left != null && m.Left.IsActive)
                list.Add(new KeyValuePair<string, InvariantResult>("left", CheckSpec("left", m.Left, a, m.Length, clearanceMm)));
            if (m.Right != null && m.Right.IsActive)
                list.Add(new KeyValuePair<string, InvariantResult>("right", CheckSpec("right", m.Right, a, m.Length, clearanceMm)));
            return list;
        }

        public static bool AllOk(AssetDef a, MemberInst m, double clearanceMm)
        {
            List<KeyValuePair<string, InvariantResult>> vr = Verify(a, m, clearanceMm);
            for (int i = 0; i < vr.Count; i++) if (!vr[i].Value.Ok) return false;
            return true;
        }

        // ---------------------------------------------------------------- 清单回报

        public static List<string> AssetReport(AssetDef a)
        {
            List<string> lines = new List<string>();

            lines.Add("资产「" + a.Name + "」  " + a.Code + "   系列 " + a.Series);
            lines.Add("剖面跨度 " + Fmt(a.SpanU, 2) + " × " + Fmt(a.SpanV, 2) + " mm；默认长度 "
                      + Fmt(a.DefaultLength, 2) + " mm");

            Dictionary<string, int> counts = CountByClass(a);
            Dictionary<string, double> areas = AreaByClass(a);

            lines.Add("部件 " + a.Parts.Count.ToString(CultureInfo.InvariantCulture) + " 个 / 分类 "
                      + counts.Count.ToString(CultureInfo.InvariantCulture) + " 类 / 图层 "
                      + LayerCount(a).ToString(CultureInfo.InvariantCulture) + " 个");

            lines.Add("  " + Pad("分类", 13) + Pad("名称", 26) + Pad("材料", 12)
                      + Pad("面积(mm²)", 12) + Pad("出实体", 8) + Pad("参与切角", 10) + "件数");

            for (int i = 0; i < a.Classes.Count; i++)
            {
                ClassProp c = a.Classes[i];
                if (!counts.ContainsKey(c.Code)) continue;
                lines.Add("  " + Pad(c.Code, 13) + Pad(c.Name, 26) + Pad(c.Material, 12)
                          + Pad(Fmt(areas[c.Code], 1), 12)
                          + Pad(c.GeneratesSolid ? "✓" : "✗", 8)
                          + Pad(c.ParticipatesCut ? "✓" : "✗", 10)
                          + counts[c.Code].ToString(CultureInfo.InvariantCulture));
            }

            lines.Add("XY 投影：段数 " + a.ProjectedSegments.ToString(CultureInfo.InvariantCulture)
                      + "、面积 " + Fmt(a.ProjectedArea, 2)
                      + " mm²（这是资产的「标准答案」，任何加工都不许改变它）");

            lines.Add("米重 " + Fmt(WeightPerMetre(a), 4) + " kg/m；材料成本 " + Fmt(CostPerMetre(a), 2)
                      + " 元/m（按分类的材料密度与单价折算）");

            int recordOnly = a.RecordOnlyCount();
            if (recordOnly > 0)
                lines.Add("仅记录不出实体 " + recordOnly.ToString(CultureInfo.InvariantCulture)
                          + " 个（几何不拉伸，但仍参与算料 / 报价）");

            return lines;
        }

        /// <summary>给人看的加工方式名称（JSON 里存的是 mode token，命令行回报要写中文）。</summary>
        public static string ModeLabel(CutMode m)
        {
            if (m == CutMode.Angle) return "角度切角";
            if (m == CutMode.Plane) return "平面切角";
            if (m == CutMode.Shape) return "形状切角";
            return "无";
        }

        public static List<string> MemberReport(AssetDef a, MemberInst m, double clearanceMm)
        {
            List<string> lines = new List<string>();

            lines.Add("构件 " + m.AssetCode + "   长度 " + Fmt(m.Length, 2) + " mm"
                      + "   位姿 (" + Fmt(m.Pos[0], 1) + ", " + Fmt(m.Pos[1], 1) + ", " + Fmt(m.Pos[2], 1) + ")"
                      + (Math.Abs(m.RotZDeg) > 1e-9 ? "   绕Z " + Fmt(m.RotZDeg, 2) + "°" : ""));

            string left = "无";
            if (m.Left != null && m.Left.IsActive)
                left = ModeLabel(m.Left.Mode) + (m.Left.Mode == CutMode.Angle ? " " + Fmt(m.Left.AngleDeg, 2) + "°" : "");
            string right = "无";
            if (m.Right != null && m.Right.IsActive)
                right = ModeLabel(m.Right.Mode) + (m.Right.Mode == CutMode.Angle ? " " + Fmt(m.Right.AngleDeg, 2) + "°" : "");
            lines.Add("端部加工：左 " + left + " / 右 " + right);

            if (m.Left != null && m.Left.IsActive)
            {
                List<PartRef> t = CutTargets(a, m.Left);
                lines.Add("左端受影响部件 " + t.Count.ToString(CultureInfo.InvariantCulture) + "/"
                          + a.Parts.Count.ToString(CultureInfo.InvariantCulture)
                          + (m.Left.AluOnly ? "（只切「参与切角」的分类）" : "（全部分类）"));
            }
            if (m.Right != null && m.Right.IsActive)
            {
                List<PartRef> t = CutTargets(a, m.Right);
                lines.Add("右端受影响部件 " + t.Count.ToString(CultureInfo.InvariantCulture) + "/"
                          + a.Parts.Count.ToString(CultureInfo.InvariantCulture)
                          + (m.Right.AluOnly ? "（只切「参与切角」的分类）" : "（全部分类）"));
            }

            lines.Add("XY 投影：段数 " + a.ProjectedSegments.ToString(CultureInfo.InvariantCulture)
                      + "、面积 " + Fmt(a.ProjectedArea, 2) + " mm² —— 不变式"
                      + (AllOk(a, m, clearanceMm) ? "成立 ✓" : "不成立 ✗"));

            List<KeyValuePair<string, InvariantResult>> vr = Verify(a, m, clearanceMm);
            if (vr.Count == 0) lines.Add("  （两端均无加工）");
            for (int i = 0; i < vr.Count; i++) lines.Add("  " + vr[i].Value.Message);

            lines.Add("总重（未计端部切除量）" + Fmt(TotalWeight(a, m.Length), 4) + " kg"
                      + "；精确净重需 CAD 端 MassProperties 在布尔之后取体积");

            return lines;
        }

        /// <summary>把一组行拼成一段可直接写进命令行的文本。</summary>
        public static string Join(List<string> lines)
        {
            return string.Join("\n", lines.ToArray());
        }
    }
}
