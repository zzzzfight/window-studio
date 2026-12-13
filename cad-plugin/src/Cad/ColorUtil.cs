// WindowStudio 插件 · CAD 端
// 把资产里存的 "#RRGGBB" 变成 AutoCAD 的颜色对象。
//
// 只在 CAD 层出现的原因：Autodesk.AutoCAD.Colors.Color 属于 acdbmgd，
// 内核测试（CoreTests / MemberTests）跑在没有 AutoCAD 的进程里，不能引它。
using Autodesk.AutoCAD.Colors;
using WindowStudio.Core;

namespace WindowStudio.Cad
{
    static class ColorUtil
    {
        /// <summary>解析成功返回非 null；空串/非法返回 null（调用方保持「随层」）。</summary>
        public static Color FromHex(string hex)
        {
            int r, g, b;
            if (!ColorHex.TryParse(hex, out r, out g, out b)) return null;
            try { return Color.FromRgb((byte)r, (byte)g, (byte)b); }
            catch { return null; }
        }
    }
}
