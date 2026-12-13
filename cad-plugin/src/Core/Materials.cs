// WindowStudio 插件 · 内核层
// 材料物性表（离线可测）。密度 kg/m^3，价格 元/kg。
// 「是否参与切角 / 是否生成实体 / 立面颜色 / 截面颜色」四列的默认值就来自这张表 ——
// 它们在真实做法里是有物理依据的：45° 组角时铝材切、胶条不切（胶条端部本来就是断的）；
// 毛条与隔音棉拉伸成实体意义不大，只会让模型又重又乱，但仍然要留在部件表里算料报价。
using System;
using System.Collections.Generic;

namespace WindowStudio.Core
{
    public sealed class MaterialDef
    {
        public string Name = "";
        public double Density = 0;        // kg/m^3
        public double PricePerKg = 0;     // 元/kg
        public bool ParticipatesCut = true;
        public bool GeneratesSolid = true;
        public string FaceColor = "";     // 立面
        public string SectionColor = "";  // 截面
    }

    public static class Materials
    {
        public static readonly List<MaterialDef> Table = Build();

        static List<MaterialDef> Build()
        {
            List<MaterialDef> t = new List<MaterialDef>();

            // 铝的两种颜色对应「喷涂面」和「铣切断面」，取自用户实拍：
            //   立面 #75757F —— 照片里【红框】框出来的窗框灰（实测均值 #75757F、中位 #76767E）；
            //   截面 #E9ECEF —— 切开的铝本色（银白）。
            // 这两个值必须和 web 端 src/finish.js 的 aluminumStd 保持一致，
            // 否则同一根料在 CAD 里和网页上不是一个颜色。
            t.Add(Make("铝", 2700, 22.0, true, true, "#75757F", "#E9ECEF"));
            t.Add(Make("EPDM", 1200, 18.0, false, true, "#2C2C30", "#2C2C30"));
            t.Add(Make("硅胶", 1250, 26.0, false, true, "#8A8F96", "#8A8F96"));
            t.Add(Make("尼龙", 1150, 32.0, true, true, "#E9E4D8", "#D8D2C4"));
            t.Add(Make("玻璃棉", 40, 12.0, false, false, "#E5D79B", "#E5D79B"));
            t.Add(Make("钢", 7850, 6.0, true, true, "#6E7379", "#5A5F66"));
            t.Add(Make("不锈钢", 7900, 28.0, true, true, "#C6CBD1", "#A9AFB6"));
            t.Add(Make("玻璃", 2500, 30.0, false, true, "#CFE0E6", "#CFE0E6"));
            t.Add(Make("其他", 0, 0, true, true, "#A0A0A0", "#808080"));

            return t;
        }

        static MaterialDef Make(string name, double density, double price, bool cut, bool solid,
                               string face, string section)
        {
            MaterialDef d = new MaterialDef();
            d.Name = name;
            d.Density = density;
            d.PricePerKg = price;
            d.ParticipatesCut = cut;
            d.GeneratesSolid = solid;
            d.FaceColor = face;
            d.SectionColor = section;
            return d;
        }

        public static MaterialDef Find(string name)
        {
            for (int i = 0; i < Table.Count; i++)
                if (Table[i].Name == name) return Table[i];
            return null;
        }

        public static double DensityOf(string name)
        {
            MaterialDef d = Find(name);
            return d == null ? 0 : d.Density;
        }

        public static double PriceOf(string name)
        {
            MaterialDef d = Find(name);
            return d == null ? 0 : d.PricePerKg;
        }

        // ---- 外观颜色 ----------------------------------------------------
        //
        // 优先级：资产里存的颜色 > 材料表默认值。
        // 为什么不是反过来：资产的 faceColor/sectionColor 是「分类属性」，
        // 将来界面上让人一根料一种颜色就靠它；材料表只是没填时的兜底。
        //
        // 旧默认值要升级：0.8.1 之前「铝」的立面/截面是 #B8BEC6 / #8C949E，
        // 那是旧版内置的、用户从没选过的值。老资产里存着它们，如果不升级，
        // 用户眼里就是「换了版本颜色还是不对」。所以把这两个已知旧值当场换掉。
        static readonly string[,] LegacyAlu = new string[,]
        {
            { "#B8BEC6", "#75757F" },   // 旧立面 → 实拍喷涂灰
            { "#8C949E", "#E9ECEF" },   // 旧截面 → 铝本色银白
        };

        /// <summary>把已知的旧内置色换成当前默认色；其它值原样返回。</summary>
        public static string UpgradeLegacy(string material, string color)
        {
            if (string.IsNullOrEmpty(color) || material != "铝") return color;
            string c = ColorHex.Normalize(color);
            if (c.Length == 0) return color;          // 认不出来就别动它
            for (int i = 0; i < LegacyAlu.GetLength(0); i++)
                if (c == LegacyAlu[i, 0]) return LegacyAlu[i, 1];
            return color;                              // 本次真的被改过的颜色：保留
        }

        /// <summary>
        /// 求一个分类最终该用什么颜色：<paramref name="assetColor"/> 是资产里存的
        /// （空串表示没填），<paramref name="section"/> 区分立面 / 截面。
        /// 返回归一后的 "#RRGGBB" —— 认不出来的值（手写 JSON 打错字）也算没填，
        /// 退回默认色。保证调用方永远拿到一个能画出来的颜色。
        /// </summary>
        public static string Appearance(string material, string assetColor, bool section)
        {
            MaterialDef d = Find(material);
            string def = d == null
                       ? (section ? "#808080" : "#A0A0A0")
                       : (section ? d.SectionColor : d.FaceColor);

            string c = ColorHex.Normalize(UpgradeLegacy(material, assetColor));
            if (c.Length == 0) c = ColorHex.Normalize(def);
            if (c.Length == 0) c = section ? "#808080" : "#A0A0A0";   // 表被改坏时的最后兜底
            return c;
        }
    }
}
