// WindowStudio · 内核（v3 四边形切口）
//
// 四边形的几何只用 double[]，和 CutPlanner 一样不碰 AutoCAD 类型 —— 这样
// MemberTests 能在没有 AutoCAD 的机器上直接验，拖拽调角这类交互数学也不例外。
using System;

namespace WindowStudio.Core
{
    /// <summary>四边形切口的纯数学：绕铰边转、从鼠标位置反解倾角。</summary>
    public static class QuadCutMath
    {
        /// <summary>绕单位轴 k 转 deg 度（罗德里格）。v/k 都是 3 个连续放的 double。</summary>
        public static double[] RotateAbout(double[] v, double[] k, double deg)
        {
            double rad = deg * Math.PI / 180.0;
            double cs = Math.Cos(rad), sn = Math.Sin(rad);
            double dot = v[0] * k[0] + v[1] * k[1] + v[2] * k[2];
            double[] cr = new double[] {
                k[1] * v[2] - k[2] * v[1],
                k[2] * v[0] - k[0] * v[2],
                k[0] * v[1] - k[1] * v[0] };
            return new double[] {
                v[0] * cs + cr[0] * sn + k[0] * dot * (1 - cs),
                v[1] * cs + cr[1] * sn + k[1] * dot * (1 - cs),
                v[2] * cs + cr[2] * sn + k[2] * dot * (1 - cs) };
        }

        /// <summary>
        /// 由鼠标点反解「四边形绕铰边转了几度」。
        /// 铰边过 a、方向 hingeDir；n0 是端面外法向。把 cursor−a 里沿铰边的分量去掉，
        /// 剩下的一截在 (n0, m=hingeDir×n0) 里分解成 (pb, pc)，倾角就是 atan2(pc, pb) ——
        /// 与 RotateAbout(n0, hingeDir, θ) 的定义严格互为反函数（θ=0 时四边形贴端面）。
        /// 无法判定（鼠标落在铰边上、或退化）时返回 NaN，由调用方保持上一个角度。
        /// </summary>
        public static double TiltDegFromCursor(double[] cursor, double[] a, double[] hingeDir, double[] n0,
                                               double minAbsDeg, double maxAbsDeg)
        {
            if (cursor == null || a == null || hingeDir == null || n0 == null) return double.NaN;

            double[] w = new double[] { cursor[0] - a[0], cursor[1] - a[1], cursor[2] - a[2] };
            double ph = w[0] * hingeDir[0] + w[1] * hingeDir[1] + w[2] * hingeDir[2];
            double[] perp = new double[] {
                w[0] - hingeDir[0] * ph,
                w[1] - hingeDir[1] * ph,
                w[2] - hingeDir[2] * ph };
            double len = Math.Sqrt(perp[0] * perp[0] + perp[1] * perp[1] + perp[2] * perp[2]);
            if (len < 1e-9) return double.NaN;          // 鼠标压在铰边线上，方向不可判

            double[] m = new double[] {
                hingeDir[1] * n0[2] - hingeDir[2] * n0[1],
                hingeDir[2] * n0[0] - hingeDir[0] * n0[2],
                hingeDir[0] * n0[1] - hingeDir[1] * n0[0] };
            double ml = Math.Sqrt(m[0] * m[0] + m[1] * m[1] + m[2] * m[2]);
            if (ml < 1e-9) return double.NaN;           // 铰边和端面法向平行，转不出东西
            m[0] /= ml; m[1] /= ml; m[2] /= ml;

            double pb = perp[0] * n0[0] + perp[1] * n0[1] + perp[2] * n0[2];
            double pc = perp[0] * m[0] + perp[1] * m[1] + perp[2] * m[2];
            double deg = Math.Atan2(pc, pb) * 180.0 / Math.PI;

            if (maxAbsDeg > 0 && Math.Abs(deg) > maxAbsDeg) deg = (deg < 0) ? -maxAbsDeg : maxAbsDeg;
            if (minAbsDeg > 0 && Math.Abs(deg) < minAbsDeg) deg = (deg < 0) ? -minAbsDeg : minAbsDeg;
            return deg;
        }

        /// <summary>把角度吸附到 snap 度的整数倍（拖拽时避免 27.318…° 这种脏数）。</summary>
        public static double SnapDeg(double deg, double snap)
        {
            if (snap <= 0) return deg;
            if (double.IsNaN(deg) || double.IsInfinity(deg)) return deg;
            return Math.Round(deg / snap) * snap;
        }

        public static double Norm3(double[] v)
        {
            return Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        }

        public static double[] Normalize3(double[] v)
        {
            double n = Norm3(v);
            if (n < 1e-12) return new double[] { 0, 0, 0 };
            return new double[] { v[0] / n, v[1] / n, v[2] / n };
        }
    }
}
