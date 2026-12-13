// WindowStudio 插件 · 内核层
// 颜色字符串：资产 JSON 里只存 "#RRGGBB"（人写错了要能兜住，不能把整个列表带崩）。
//
// 为什么解析放在内核而不是 CAD 层：『带不带 # / 三位缩写 / 大小写 / 空格 / 空串』
// 这些边界全是纯逻辑，不需要跑 AutoCAD 就能验，放进可离线编译的 CoreTests 最划算；
// CAD 层只负责把三个通道包成 Autodesk.AutoCAD.Colors.Color。
using System;
using System.Globalization;

namespace WindowStudio.Core
{
    public static class ColorHex
    {
        /// <summary>
        /// 解析 "#RRGGBB" / "RRGGBB" / "#RGB"，前后空格无所谓。成功返回 true。
        /// null、空串、位数不对、有非十六进制字符 → false（调用方保持原颜色）。
        /// </summary>
        public static bool TryParse(string hex, out int r, out int g, out int b)
        {
            r = g = b = 0;
            if (hex == null) return false;

            string s = hex.Trim();
            if (s.Length > 0 && s[0] == '#') s = s.Substring(1);
            if (s.Length == 3)
                s = new string(new char[] { s[0], s[0], s[1], s[1], s[2], s[2] });
            if (s.Length != 6) return false;

            int v;
            if (!int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v))
                return false;

            r = (v >> 16) & 0xFF;
            g = (v >> 8) & 0xFF;
            b = v & 0xFF;
            return true;
        }

        /// <summary>归一成大写 "#RRGGBB"；解析不了返回空串（便于比对旧值）。</summary>
        public static string Normalize(string hex)
        {
            int r, g, b;
            if (!TryParse(hex, out r, out g, out b)) return "";
            return "#" + r.ToString("X2") + g.ToString("X2") + b.ToString("X2");
        }

        /// <summary>
        /// 三个分量拼成 "#RRGGBB"。分量越界时夹到 0..255 —— 图层色这类外部来源
        /// 偶尔会给回 -1（ByLayer/ByBlock），不夹的话 ToString("X2") 会拼出垃圾。
        /// </summary>
        public static string ToHex(int r, int g, int b)
        {
            return "#" + Clamp(r).ToString("X2") + Clamp(g).ToString("X2") + Clamp(b).ToString("X2");
        }

        static int Clamp(int v)
        {
            if (v < 0) return 0;
            if (v > 255) return 255;
            return v;
        }
    }
}
