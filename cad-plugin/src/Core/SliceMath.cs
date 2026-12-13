// WindowStudio · 中部切片（WS_CUT）的纯数学
//
// 用户的切法（2026-12-13 第三次改）：不切端头，而是把整根料从**中间**剖开，两段都留下。
// 一刀由两样东西定：剖面上的一条边（铰边）+ 绕这条边转的角度。
//   · 0°   → 切面垂直于料轴，就是在料长中点正着切一刀；
//   · 非 0 → 切面绕铰边倒过去，切出一个斜的剖面（看内腔、看壁厚最直观）。
//
// 全世界只有这里在算这个平面，所以放在 Core 里离线可测：
// CAD 侧拿到的角点/法向直接喂给 HalfSpace + 布尔，不再自己重推一遍（以前预览和真正
// 切的数学各写一份，结果两边对不上，用户看到的就是「切角不对」）。
using System;

namespace WindowStudio.Core
{
    public static class SliceMath
    {
        /// <summary>铰边方向（度，剖面平面内）→ 单位向量 (dx, dy, 0)。</summary>
        public static double[] HingeDir(double dirDeg)
        {
            double rad = dirDeg * Math.PI / 180.0;
            double dx = Math.Cos(rad), dy = Math.Sin(rad);
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-12) return new double[] { 1, 0, 0 };
            return new double[] { dx / len, dy / len, 0 };
        }

        /// <summary>
        /// 切面法向：把剖面法向 +Z 绕铰边转 angleDeg（罗德里格，右手定则）。
        /// angleDeg = 0 时就是 +Z —— 垂直于料轴，等于「正中间横切一刀」。
        /// </summary>
        public static double[] CutNormal(double dirDeg, double angleDeg)
        {
            double[] k = HingeDir(dirDeg);
            double[] v = new double[] { 0, 0, 1 };
            return Rotate(v, k, angleDeg * Math.PI / 180.0);
        }

        /// <summary>罗德里格旋转 v 绕单位轴 k 转 rad。</summary>
        public static double[] Rotate(double[] v, double[] k, double rad)
        {
            double cs = Math.Cos(rad), sn = Math.Sin(rad);
            double[] cr = new double[] {
                k[1] * v[2] - k[2] * v[1],
                k[2] * v[0] - k[0] * v[2],
                k[0] * v[1] - k[1] * v[0] };
            double dot = k[0] * v[0] + k[1] * v[1] + k[2] * v[2];
            return new double[] {
                v[0] * cs + cr[0] * sn + k[0] * dot * (1.0 - cs),
                v[1] * cs + cr[1] * sn + k[1] * dot * (1.0 - cs),
                v[2] * cs + cr[2] * sn + k[2] * dot * (1.0 - cs) };
        }

        /// <summary>叉积（顺手归一，切面内第二个基向量用）。</summary>
        public static double[] Cross(double[] a, double[] b)
        {
            double[] c = new double[] {
                a[1] * b[2] - a[2] * b[1],
                a[2] * b[0] - a[0] * b[2],
                a[0] * b[1] - a[1] * b[0] };
            double len = Math.Sqrt(c[0] * c[0] + c[1] * c[1] + c[2] * c[2]);
            if (len < 1e-12) return new double[] { 0, 0, 1 };
            return new double[] { c[0] / len, c[1] / len, c[2] / len };
        }

        /// <summary>一根料「切片半边长」：盖住整个剖面外接圆再留点余量。</summary>
        public static double PaneHalf(double spanU, double spanV, double marginMm)
        {
            double r = 0.5 * Math.Sqrt(spanU * spanU + spanV * spanV);
            return r + Math.Abs(marginMm);
        }

        /// <summary>
        /// 切片四个角（局部坐标，顺序 = 绕法向一圈），铰边中点当作切片的中心。
        /// 面内两轴：a = 铰边方向，b = 法向 × 铰边方向。
        /// 注意切片的中心取铰边**中点**而不是剖面的中心：绕铰边转的时候，只有铰边这条线
        /// 上的点是不动的，切片跟着它走最不容易让人看花眼。
        /// </summary>
        public static double[][] PaneCorners(double hingeU, double hingeV, double midZ,
                                             double dirDeg, double angleDeg, double half)
        {
            double[] n = CutNormal(dirDeg, angleDeg);
            double[] a = HingeDir(dirDeg);
            double[] b = Cross(n, a);
            double[][] unit = new double[][] {
                new double[] { -1, -1 }, new double[] { 1, -1 },
                new double[] { 1, 1 }, new double[] { -1, 1 } };

            double[][] res = new double[4][];
            for (int i = 0; i < 4; i++)
            {
                double sa = unit[i][0] * half, sb = unit[i][1] * half;
                res[i] = new double[] {
                    hingeU + a[0] * sa + b[0] * sb,
                    hingeV + a[1] * sa + b[1] * sb,
                    midZ   + a[2] * sa + b[2] * sb };
            }
            return res;
        }

        // ---------------------------------------------------------------- 两点定铰边
        // 用户的定法（2026-12-13 第三次修正）：铰边不由剖面轮廓的边决定，而是**用户点两个点**连出来。
        // 这样切在长度方向哪一处、斜着什么方向，都由用户说了算。

        /// <summary>
        /// 铰边方向 + 倾角 → 切面法向。
        /// 0 度时取「垂直于铰边、又尽量垂直于料轴」的那个法向（铰边本身垂直于料轴时，就是 +Z，
        /// 即正着切一刀）；倾角再把这个法向绕铰边转过去。
        /// </summary>
        public static double[] CutNormalFromHinge(double[] dirU, double angleDeg)
        {
            double[] z = new double[] { 0, 0, 1 };
            double dot = Dot(dirU, z);
            double[] n0 = new double[] { z[0] - dot * dirU[0], z[1] - dot * dirU[1], z[2] - dot * dirU[2] };

            double len = Len(n0);
            if (len < 1e-9)
            {
                // 铰边跟料轴平行：退一步用 X 方向里垂直于铰边的那一半当法向。
                double[] x = new double[] { 1, 0, 0 };
                double dx = Dot(dirU, x);
                n0 = new double[] { x[0] - dx * dirU[0], x[1] - dx * dirU[1], x[2] - dx * dirU[2] };
                len = Len(n0);
                if (len < 1e-9) n0 = new double[] { 0, 1, 0 };
                else n0 = Scale(n0, 1.0 / len);
            }
            else n0 = Scale(n0, 1.0 / len);

            return Rotate(n0, dirU, angleDeg * Math.PI / 180.0);
        }

        /// <summary>切片的四个角：以 c 为中心、面内两轴 a=铰边方向、b=法向×铰边方向。</summary>
        public static double[][] PaneQuad(double[] c, double[] u, double[] n, double half)
        {
            double[] a = Normalize(u);
            double[] b = Cross(n, a);
            double[][] unit = new double[][] {
                new double[] { -1, -1 }, new double[] { 1, -1 },
                new double[] { 1, 1 }, new double[] { -1, 1 } };

            double[][] res = new double[4][];
            for (int i = 0; i < 4; i++)
            {
                double sa = unit[i][0] * half, sb = unit[i][1] * half;
                res[i] = new double[] {
                    c[0] + a[0] * sa + b[0] * sb,
                    c[1] + a[1] * sa + b[1] * sb,
                    c[2] + a[2] * sa + b[2] * sb };
            }
            return res;
        }

        /// <summary>
        /// 切片的半边长：让它一定盖得住整根料 —— 算料的外包盒 8 个角在切片两个面内方向上离中心最远有多远。
        /// 以前按剖面外接圆给尺寸，铰边一偏出剖面中心，切片看着就"飘"了。
        /// </summary>
        public static double PaneHalfFor(double[] hingeP, double[] u, double[] n,
                                         double spanU, double spanV, double length, double marginMm)
        {
            double[] a = Normalize(u);
            double[] b = Cross(n, a);
            double[] c = ClosestOnLine(hingeP, a, new double[] { spanU * 0.5, spanV * 0.5, length * 0.5 });

            double half = 0;
            for (int i = 0; i < 8; i++)
            {
                double[] corner = new double[] {
                    ((i & 1) == 0) ? 0.0 : spanU,
                    ((i & 2) == 0) ? 0.0 : spanV,
                    ((i & 4) == 0) ? 0.0 : length };
                double[] w = new double[] { corner[0] - c[0], corner[1] - c[1], corner[2] - c[2] };
                half = Math.Max(half, Math.Abs(Dot(w, a)));
                half = Math.Max(half, Math.Abs(Dot(w, b)));
            }
            return half + Math.Abs(marginMm);
        }

        /// <summary>铰边这条直线上离 c 最近的点 —— 用来把切片摆到料的正中间，跟用户点得偏不偏无关。</summary>
        public static double[] ClosestOnLine(double[] p, double[] u, double[] c)
        {
            double[] a = Normalize(u);
            double t = Dot(new double[] { c[0] - p[0], c[1] - p[1], c[2] - p[2] }, a);
            return new double[] { p[0] + a[0] * t, p[1] + a[1] * t, p[2] + a[2] * t };
        }

        /// <summary>两个点 → 单位方向。两点重合返回 null（调用方要报"铰边太短"）。</summary>
        public static double[] DirBetween(double[] p0, double[] p1)
        {
            double[] d = new double[] { p1[0] - p0[0], p1[1] - p0[1], p1[2] - p0[2] };
            double len = Len(d);
            if (len < 1e-6) return null;
            return Scale(d, 1.0 / len);
        }

        /// <summary>
        /// 第三种切法（用户 2026-12-13）：铰边 + 另一个点 → 切面法向。
        /// 切面必须含着铰边，所以法向就取「点到铰边这条线的垂直分量」；
        /// 点正好落在铰边上时垂足为 0，定不出平面，返回 null。
        /// </summary>
        public static double[] PlaneNormalFromLine(double[] p, double[] u, double[] q)
        {
            double[] a = Normalize(u);
            double[] v = new double[] { q[0] - p[0], q[1] - p[1], q[2] - p[2] };
            double t = Dot(v, a);
            // 点到铰边的垂直分量：它躺在切面里，是「切面内垂直于铰边」的方向 b。
            double[] b = new double[] { v[0] - a[0] * t, v[1] - a[1] * t, v[2] - a[2] * t };
            if (Len(b) < 1e-6) return null;          // 点压在铰边上
            return Normalize(Cross(a, b));           // 切面法向 = 铰边 × b
        }

        public static double Dot(double[] a, double[] b)
        {
            return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        }

        public static double Len(double[] a)
        {
            return Math.Sqrt(a[0] * a[0] + a[1] * a[1] + a[2] * a[2]);
        }

        public static double[] Normalize(double[] a)
        {
            double len = Len(a);
            if (len < 1e-12) return new double[] { 0, 0, 1 };
            return Scale(a, 1.0 / len);
        }

        static double[] Scale(double[] a, double s)
        {
            return new double[] { a[0] * s, a[1] * s, a[2] * s };
        }

        /// <summary>点到切面（过 p，法向 n）的有符号距离。</summary>
        public static double PlaneDistance(double[] p, double[] n, double[] x)
        {
            return n[0] * (x[0] - p[0]) + n[1] * (x[1] - p[1]) + n[2] * (x[2] - p[2]);
        }

        /// <summary>
        /// 这一刀到底擦没擦到料：剖面外包盒的 8 个角在切面两侧都要有东西，
        /// 否则切出来只有一段（等于白切一半），要提前告诉用户。
        /// </summary>
        public static bool CrossesMaterial(double[] hinge, double[] n,
                                           double spanU, double spanV, double length, out double minSide, out double maxSide)
        {
            minSide = double.MaxValue;
            maxSide = double.MinValue;
            for (int i = 0; i < 8; i++)
            {
                double[] c = new double[] {
                    ((i & 1) == 0) ? 0.0 : spanU,
                    ((i & 2) == 0) ? 0.0 : spanV,
                    ((i & 4) == 0) ? 0.0 : length };
                double d = PlaneDistance(hinge, n, c);
                if (d < minSide) minSide = d;
                if (d > maxSide) maxSide = d;
            }
            return minSide < -1e-6 && maxSide > 1e-6;
        }
    }
}
