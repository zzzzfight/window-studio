// WindowStudio 插件 · 内核层
// 面级上色：一个实体上「每个面该是什么颜色」——纯几何判据，没有 CAD 依赖，可离线测。
//
// 规则（用户 2026-12-13 定）：
//   1. 端面 / 切角面（法向几乎平行 Z 轴）        → 截面色（默认银 #E9ECEF）
//   2. Z 向侧面落在【空腔环】上                  → 截面色（空腔是裸露的切口，也是银）
//   3. Z 向侧面落在【材料环】上                  → 外观色（来源图层的线段颜色）
//   4. 其余（斜切面留下的面、认不出来的面）      → 截面色
//
// 为什么规则 4 兜到银：一根料上「不是侧壁」的面，本质上都是被切断的面。
// 把看不清的面画成银色，比让它继承一个错误的立面色更安全 —— 用户一眼就能认出
// 「这里被切过」，而不是「这里为什么有一块灰」。
//
// 判据只用两样东西：面的重心投影 (x, y) 和面法向的 z 分量。
// 不依赖 ACIS 面序号（布尔运算会重排），所以必须在【所有布尔运算都做完之后】再上色。
using System;

namespace WindowStudio.Core
{
    public static class FacePaint
    {
        /// <summary>|nz| 大于它就算端面。60° 斜切 → 0.5，45° → 0.707，都够不进来。</summary>
        public const double CapNz = 0.995;

        /// <summary>面重心到轮廓边界的距离容差（mm）。侧壁的重心本来就【落】在边界上，有余量即可。</summary>
        public const double TolMm = 0.8;

        /// <summary>法向几乎平行 Z 轴 = 端面（上下两个端面、以及切角很浅时的端切面）。</summary>
        public static bool IsCapFace(double nz)
        {
            return Math.Abs(nz) >= CapNz;
        }

        /// <summary>
        /// 给一个面上色。参数是面重心的 (x, y)（剖面坐标系）和面法向 z 分量。
        /// <paramref name="exteriorHex"/> 是这个部件的外观色（来源线段 / 图层颜色），
        /// <paramref name="sectionHex"/> 是截面色。都应当是 "#RRGGBB"。
        /// 侧壁优先取【最近那一圈自己的颜色】：同层里不同颜色的多段线各上各的色；
        /// 环上没有颜色时才退回 exteriorHex / sectionHex。
        /// </summary>
        public static string Classify(ContourData part, double x, double y, double nz,
                                      string exteriorHex, string sectionHex)
        {
            if (string.IsNullOrEmpty(sectionHex)) sectionHex = "#E9ECEF";
            if (IsCapFace(nz)) return sectionHex;
            if (part == null || part.Loops == null) return sectionHex;

            double best = double.MaxValue;
            ContourLoop near = null;
            for (int i = 0; i < part.Loops.Count; i++)
            {
                ContourLoop L = part.Loops[i];
                if (L == null || L.Count < 2) continue;
                double d = DistanceToLoop(L, x, y);
                if (d < best) { best = d; near = L; }
            }

            if (near == null || best > TolMm) return sectionHex;      // 落在剖面内部 = 切断面
            if (!string.IsNullOrEmpty(near.Color)) return near.Color;  // 这一圈自带颜色，就用它
            return near.IsHole ? sectionHex
                               : (string.IsNullOrEmpty(exteriorHex) ? sectionHex : exteriorHex);
        }

        /// <summary>点到环边界的最近距离（圆弧按真圆弧算，不是按弦）。</summary>
        public static double DistanceToLoop(ContourLoop L, double px, double py)
        {
            if (L == null || L.Count < 2) return double.MaxValue;

            double best = double.MaxValue;
            int n = L.Count;
            int last = L.Closed ? n : n - 1;          // 闭合环：n 段；开口环：n-1 段
            for (int i = 0; i < last; i++)
            {
                int j = (i + 1) % n;
                double d = DistanceToSeg(L.X(i), L.Y(i), L.B(i), L.X(j), L.Y(j), px, py);
                if (d < best)
                {
                    best = d;
                    if (best <= 1e-9) return 0.0;
                }
            }
            return best;
        }

        /// <summary>点到一段曲线（直线或圆弧）的最近距离。圆弧的圆心/半径算法与 ArcMath 完全一致。</summary>
        public static double DistanceToSeg(double x0, double y0, double bulge, double x1, double y1,
                                           double px, double py)
        {
            double dx = x1 - x0, dy = y1 - y0;
            double c = Math.Sqrt(dx * dx + dy * dy);
            if (c < 1e-12) return Hypot(px - x0, py - y0);

            if (Math.Abs(bulge) < 1e-12)
            {
                double t = ((px - x0) * dx + (py - y0) * dy) / (c * c);
                if (t < 0) t = 0; else if (t > 1) t = 1;
                return Hypot(px - (x0 + t * dx), py - (y0 + t * dy));
            }

            double th = 4.0 * Math.Atan(bulge);              // 有符号圆心角
            double nx = -dy / c, ny = dx / c;                // 弦方向左法向
            double h = c / (2.0 * Math.Tan(th / 2.0));       // 有符号：圆心沿左法向偏移
            double cx = (x0 + x1) / 2.0 + nx * h;
            double cy = (y0 + y1) / 2.0 + ny * h;
            double r = c / (2.0 * Math.Abs(Math.Sin(th / 2.0)));

            // 点在不在弧的扫掠范围里：从起点方位角沿 θ 的方向走 |θ| 度
            double a0 = Math.Atan2(y0 - cy, x0 - cx);
            double ap = Math.Atan2(py - cy, px - cx);
            double da, dp;
            if (th > 0)
            {
                da = Mod2Pi(a0 + th - a0);                   // = th
                dp = Mod2Pi(ap - a0);
            }
            else
            {
                da = Mod2Pi(a0 - (a0 + th));                 // = -th
                dp = Mod2Pi(a0 - ap);
            }
            if (dp <= da + 1e-12) return Math.Abs(Hypot(px - cx, py - cy) - r);

            // 落在弧的延长线上：最近点只能是两个端点
            return Math.Min(Hypot(px - x0, py - y0), Hypot(px - x1, py - y1));
        }

        static double Hypot(double dx, double dy) { return Math.Sqrt(dx * dx + dy * dy); }

        static double Mod2Pi(double a)
        {
            double two = Math.PI * 2.0;
            a = a % two;
            if (a < 0) a += two;
            return a;
        }
    }
}
