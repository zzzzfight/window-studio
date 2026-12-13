// WindowStudio 插件 · 内核层
// 图层名 → 分类码。纯字符串逻辑，离线完全可测（这是最能自测的一块，所以做厚）。
//
// 设计意图：A1 导入时不可能要求设计人员逐个填分类，必须能「按图层自动建议」，
// 再由用户在面板上确认/改。同一图层的部件默认归同一分类。
using System;
using System.Collections.Generic;

namespace WindowStudio.Core
{
    public static class Classify
    {
        public const string FallbackCode = "M-ALU";

        public sealed class Rule
        {
            public string Code;
            public string[] Keywords;
        }

        // 顺序即优先级：先命中的赢。「密封毛条」必须先命中毛条规则，再轮到胶条规则。
        public static readonly List<Rule> Rules = BuildRules();

        static List<Rule> BuildRules()
        {
            List<Rule> r = new List<Rule>();

            r.Add(Rule1("M-WOOL", "隔音", "保温", "吸音", "棉", "WOOL", "INSUL", "ACOUST"));
            r.Add(Rule1("M-BRUSH", "毛条", "毛刷", "密封毛", "BRUSH", "PILE", "WOOLPILE"));
            r.Add(Rule1("M-GASKET", "胶条", "密封胶", "橡胶", "胶", "EPDM", "GASKET", "SEAL", "RUBBER"));
            r.Add(Rule1("M-BEAD", "压线", "扣盖", "压条", "盖板", "BEAD", "COVER"));
            r.Add(Rule1("M-PA", "尼龙", "隔热条", "PA66", "NYLON", "POLYAMIDE", "THERMALBREAK"));
            r.Add(Rule1("M-GLASS", "玻璃", "玻", "GLASS"));
            r.Add(Rule1("M-HW", "五金", "锁", "合页", "铰链", "滑轮", "执手", "HARDWARE", "LOCK", "HINGE", "HANDLE"));
            r.Add(Rule1("M-STEEL", "钢", "铁", "STEEL", "IRON"));
            r.Add(Rule1("M-ALU", "铝", "型材", "框", "扇", "梃", "ALU", "ALUMIN", "PROFILE", "FRAME", "SASH", "MULLION"));

            return r;
        }

        static Rule Rule1(string code, params string[] keywords)
        {
            Rule r = new Rule();
            r.Code = code;
            r.Keywords = keywords;
            return r;
        }

        /// <summary>归一化：去空白/下划线/连字符/点，转大写。中文不受影响。</summary>
        public static string Normalize(string layer)
        {
            if (layer == null) return "";
            System.Text.StringBuilder sb = new System.Text.StringBuilder(layer.Length);
            for (int i = 0; i < layer.Length; i++)
            {
                char c = layer[i];
                if (c == ' ' || c == '\t' || c == '\u3000' || c == '_' || c == '-' || c == '.' || c == '/') continue;
                sb.Append(char.ToUpperInvariant(c));
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------ 实心 / 空心（类型轴）

        /// <summary>按图层名判定「实心 / 空心」。
        /// 返回 1 = **空心**（拉伸后要挖掉）、2 = **实心**、0 = **没标**（一律按实心处理）。
        ///
        /// **策略：只有空腔需要标。** 一张剖面图上绝大多数件都是材料，没必要逐件标 ——
        /// 所以「没标」(0) 和「标了实心」(2) 在后续每一步里完全等价，
        /// `实心` 这个图层名是可选的（保留它只是为了把标错的件改回来）。
        /// **只有 `空心` 会改变行为。**
        ///
        /// 唯一不需要你标、程序也会当孔的是「同一个实体自带的内环」——
        /// 比如一个「回」字形的 Region，那是 AutoCAD 的几何事实，不是设计意图。
        ///
        /// 现阶段只有这一条轴。下面还认一批等价别名，是为了不破坏用旧名标过的图纸
        /// （`空腔`/`空洞`/`材料`）。
        ///
        /// 以后升级成「图层 → 类型 + 分类」的可编辑映射表时，**只需替换这个函数** ——
        /// 调用方（ContourExtract 的图层覆盖、WS_ASSET 的预检表）都不用动。</summary>
        public static int LayerType(string layer)
        {
            string n = Normalize(layer);
            if (n.Length == 0) return 0;

            // 空心（标准）／空腔、空洞（旧名）／WS-VOID、WSHOLLOW
            if (n.StartsWith("空心")) return 1;
            if (n.StartsWith("空腔")) return 1;
            if (n.StartsWith("空洞")) return 1;
            if (n.StartsWith("WSVOID")) return 1;
            if (n.StartsWith("WSHOLLOW")) return 1;

            // 实心（标准）／材料（旧名）／WS-SOLID、WS-MAT
            if (n.StartsWith("实心")) return 2;
            if (n.StartsWith("材料")) return 2;
            if (n.StartsWith("WSSOLID")) return 2;
            if (n.StartsWith("WSMAT")) return 2;

            return 0;
        }

        /// <summary>类型码 → 中文（报告 / 预检表用）。0 不是「未知」，是「**没标**」——
        /// 按本项目的策略，没标的一律当实心（材料），所以显示成「实心(默认)」。</summary>
        public static string TypeName(int t)
        {
            if (t == 1) return "空心";
            if (t == 2) return "实心";
            return "实心(默认)";
        }

        public static string Guess(string layer)
        {
            string n = Normalize(layer);
            for (int i = 0; i < Rules.Count; i++)
            {
                Rule r = Rules[i];
                for (int k = 0; k < r.Keywords.Length; k++)
                    if (n.IndexOf(r.Keywords[k]) >= 0) return r.Code;
            }
            return FallbackCode;
        }

        /// <summary>已知图层集合 → 候选分类表。同图层同类；按出现顺序输出，便于面板逐行确认。</summary>
        public static List<KeyValuePair<string, string>> GuessTable(List<string> layers)
        {
            List<KeyValuePair<string, string>> t = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < layers.Count; i++)
            {
                string layer = layers[i];
                bool seen = false;
                for (int j = 0; j < t.Count; j++)
                    if (t[j].Key == layer) { seen = true; break; }
                if (seen) continue;
                t.Add(new KeyValuePair<string, string>(layer, Guess(layer)));
            }
            return t;
        }

        /// <summary>内置分类属性模板（A3），默认值全部来自材料物性表。</summary>
        public static List<ClassProp> DefaultProps()
        {
            List<ClassProp> list = new List<ClassProp>();
            list.Add(Make("M-ALU", "铝 · 框/扇/梃", "铝"));
            list.Add(Make("M-PA", "尼龙隔热条", "尼龙"));
            list.Add(Make("M-GASKET", "EPDM 胶条", "EPDM"));
            list.Add(Make("M-BRUSH", "毛条", "EPDM"));
            list.Add(Make("M-WOOL", "隔音/保温棉（仅记录）", "玻璃棉"));
            list.Add(Make("M-BEAD", "压线/扣盖", "铝"));
            list.Add(Make("M-HW", "五金", "不锈钢"));
            list.Add(Make("M-GLASS", "玻璃", "玻璃"));
            list.Add(Make("M-STEEL", "钢件", "钢"));
            list.Add(Make("M-UNKNOWN", "未分类", "其他"));
            return list;
        }

        static ClassProp Make(string code, string name, string material)
        {
            MaterialDef d = Materials.Find(material);
            ClassProp p = new ClassProp();
            p.Code = code;
            p.Name = name;
            p.Material = material;
            p.FaceColor = d == null ? "#A0A0A0" : d.FaceColor;
            p.SectionColor = d == null ? "#808080" : d.SectionColor;
            p.ParticipatesCut = d == null || d.ParticipatesCut;
            p.GeneratesSolid = d == null || d.GeneratesSolid;
            p.PricePerKg = d == null ? 0 : d.PricePerKg;
            return p;
        }
    }
}
