// WindowStudio 插件 · 内核层
// 端部加工的「几何规划器」：把 CutSpec 变成 CAD 端可以直接执行的东西 ——
// 一个切平面（点 + 法向）和一个布尔刀体（盒尺寸 + 中心 + 旋转轴 + 旋转角）。
//
// 为什么放在内核层：
//   规划是纯数学，不碰 AutoCAD，所以能在沙箱里离线验证；
//   而 CAD 端拿到规划后只剩下「造盒 → 旋转 → 平移 → 布尔减」四步机械动作，
//   命令层因此薄到不可能出错。
//
// 局部坐标约定（与网页端、与 GeometrySmoke 一致）：
//   剖面落在 u ∈ [0, SpanU]、v ∈ [0, SpanV]，沿 +Z 从 0 拉伸到料长 L。
//
// 不变式的几何含义（右端切角为例）：
//   切平面 z(v) = L − (v − Vmin)·tanθ，保留侧是 z ≤ z(v)。
//   于是 v = Vmin 的那一列保留整长 L，v = Vmax 的那一列只剩 L − SpanV·tanθ。
//   只要 L ≥ SpanV·tanθ + 余量，每一列 (u,v) 都还留着材料 → XY 投影逐段不变。
using System;
using System.Collections.Generic;
using System.Globalization;

namespace WindowStudio.Core
{
    /// <summary>切平面：保留侧为 (X − Point)·Normal ≥ 0。</summary>
    public sealed class CutPlane
    {
        public string End = "";
        public double[] Point = new double[3];    // mm，局部坐标 (u, v, z)
        public double[] Normal = new double[3];   // 单位法向
        public double AngleDeg = 0;
        public string Note = "";
    }

    /// <summary>布尔刀体。CAD 端执行：CreateBox(Size) → 绕 Axis 过原点旋转 RotDeg → 平移到 Center。</summary>
    public sealed class CutterBox
    {
        public string End = "";
        public double[] Size = new double[3];     // 盒尺寸（局部三向）
        public double[] Center = new double[3];   // 盒中心（局部坐标）
        public double[] Axis = new double[3];     // 旋转轴（单位向量）
        public double RotDeg = 0;
        public string Note = "";
    }

    /// <summary>
    /// 棱柱刀体（v3，四边形模式用）：底面是一个四边形（局部坐标 4 个点），
    /// 沿 Dir 方向拉出 Depth 深。CAD 端执行：Region(4 点) → CreateExtrudedSolid(Dir, Depth) → 布尔减。
    ///
    /// 为什么不能再用盒：四边形的窗口是用户在平面上随手拖出来的，一般不是矩形、
    /// 也不与 (U,V) 轴对齐 —— 用一个轴对齐盒去近似会多削或漏削。
    /// </summary>
    public sealed class CutterPrism
    {
        public string End = "";
        public double[] Base = new double[12];    // 底面 4 点，局部 (u,v,z)
        public double[] Dir = new double[3];      // 拉伸方向（单位向量，指向被切掉的一侧）
        public double Depth = 0;                  // 拉伸深度（mm）
        public string Note = "";
    }

    public sealed class CutPlan
    {
        public bool Ok = true;
        public List<CutPlane> Planes = new List<CutPlane>();
        public List<CutterBox> Cutters = new List<CutterBox>();
        public List<CutterPrism> Prisms = new List<CutterPrism>();
        public List<string> Notes = new List<string>();
    }

    public static class CutPlanner
    {
        static string N(double v)
        {
            return v.ToString("F4", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 规划构件两端的角度切角。
        /// AluOnly 只影响「切谁」（由 Report.CutTargets 决定），不影响切平面本身 ——
        /// 刀体是同一个，只是不施加到不该切的部件上。
        /// </summary>
        public static CutPlan Plan(AssetDef a, MemberInst m, double clearanceMm)
        {
            CutPlan plan = new CutPlan();

            if (a == null) { plan.Ok = false; plan.Notes.Add("资产为空。"); return plan; }
            if (m == null) { plan.Ok = false; plan.Notes.Add("构件为空。"); return plan; }

            double L = m.Length;
            // 规划器的坐标框架就是构件几何的框架：(u, v) 是剖面坐标，z 沿料长。
            // 早先这里取的是 SpanAcrossCutAxis / SpanAlongCutAxis（按 CutAxis 换轴），
            // 但 CAD 端拿到刀体后是直接在 (u,v,z) 里摆盒子的，没有换轴，两边对不上：
            // 换轴时刀体的包围盒和「削掉一角」的判定会按错的跨度算。
            // 切面（Plane）模式尤其不能忍 —— 用户点的那条铰边就是 (u,v) 坐标，
            // 判定必须落在同一个框架里。所以统一用真实的 SpanU / SpanV。
            // CutAxis 只保留在资产报告里做说明，不再参与几何。
            double spanU = a.SpanU;
            double spanV = a.SpanV;

            if (spanU <= 0 || spanV <= 0)
            {
                plan.Ok = false;
                plan.Notes.Add("资产缺少剖面跨度 (SpanU/SpanV)，无法规划刀体。");
                return plan;
            }
            if (L <= 0)
            {
                plan.Ok = false;
                plan.Notes.Add("料长必须为正。");
                return plan;
            }

            // 面内富余量：刀体在面内方向必须完全盖住剖面，否则会切出奇怪的形状。
            double inPlaneMargin = Math.Max(10.0, spanV);
            double depthMargin = Math.Max(10.0, spanV);

            if (m.Left != null && m.Left.IsActive)
                AddEnd(plan, a, "left", m.Left, L, spanU, spanV, clearanceMm, inPlaneMargin, depthMargin);
            if (m.Right != null && m.Right.IsActive)
                AddEnd(plan, a, "right", m.Right, L, spanU, spanV, clearanceMm, inPlaneMargin, depthMargin);

            if (m.Left != null && m.Left.IsActive && m.Left.Mode == CutMode.Shape)
                plan.Notes.Add("左端是 " + Report.ModeLabel(m.Left.Mode) + "：内核暂未规划刀体，交由 CAD 端按真实刀体处理。");
            if (m.Right != null && m.Right.IsActive && m.Right.Mode == CutMode.Shape)
                plan.Notes.Add("右端是 " + Report.ModeLabel(m.Right.Mode) + "：内核暂未规划刀体，交由 CAD 端按真实刀体处理。");

            if (m.Left != null && m.Left.IsActive && m.Right != null && m.Right.IsActive)
                plan.Notes.Add("两端都有加工：请确认两端的刀体互不相交（短料尤其要注意），否则会削穿中间。");

            return plan;
        }

        static void AddEnd(CutPlan plan, AssetDef a, string end, CutSpec c,
                           double L, double spanU, double spanV,
                           double clearanceMm, double inPlaneMargin, double depthMargin)
        {
            if (c.Mode == CutMode.Angle)
            {
                AddAngle(plan, a, end, c, L, spanU, spanV, clearanceMm, inPlaneMargin, depthMargin);
                return;
            }
            if (c.Mode == CutMode.Plane)
            {
                AddPlane(plan, a, end, c, L, spanU, spanV, clearanceMm);
                return;
            }
            if (c.Mode == CutMode.Quad)
            {
                AddQuad(plan, a, end, c, L, spanU, spanV, clearanceMm);
                return;
            }
            plan.Ok = false;
            plan.Notes.Add((end == "left" ? "左端" : "右端") + "加工方式 " + Report.ModeLabel(c.Mode)
                         + " 还没有实现。");
        }

        /// <summary>
        /// 切面模式：以剖面内的一条边（铰边）为轴，把端面平面绕它转 theta 度，得到一个切面，
        /// 再用一个「底面贴住这个切面、整个倒在去料侧」的盒去切。
        ///
        /// 这是 Angle 模式的推广：Angle 模式相当于「铰边 = 过原点、沿 U 轴、贴在下边缘那条线」。
        /// 所以 <c>Plane(θ, 铰边=(0,0)@0°)</c> 和 <c>Angle(θ)</c> 切出来的料完全一样 —— 测试里就靠
        /// 这个等价关系来验证新代码（见 MemberTests 的 TestPlaneCut）。
        /// </summary>
        static void AddPlane(CutPlan plan, AssetDef a, string end, CutSpec c,
                             double L, double spanU, double spanV, double clearanceMm)
        {
            bool isLeft = (end == "left");
            double theta = c.AngleDeg;

            if (Math.Abs(theta) > 89.0 || Math.Abs(theta) < 1e-9)
            {
                plan.Ok = false;
                plan.Notes.Add((isLeft ? "左端" : "右端") + "切面倾角必须在 1~89 度之间（当前 "
                             + N(theta) + "°）。");
                return;
            }

            // 铰边方向统一化：让方向始终落在 dx > 0 的半平面（dx≈0 时取 dy>0）。
            // 理由：同一条边从两头点下去会得到相反的方向向量，若不归一，同一把切面
            // 会算出两个不同的块定义名，白造一份几何。
            double phi = c.EdgeDirDeg * Math.PI / 180.0;
            double dx = Math.Cos(phi), dy = Math.Sin(phi);
            if (dx < -1e-9 || (Math.Abs(dx) <= 1e-9 && dy < 0)) { dx = -dx; dy = -dy; }
            double[] d = new double[] { dx, dy, 0.0 };

            double endZ = isLeft ? 0.0 : L;
            double[] A = new double[] { c.EdgeU, c.EdgeV, endZ };
            // 端面外法向：左端朝 −Z，右端朝 +Z。绕铰边转过 theta 之后它变成切面的外法向，
            // 也就是「该被切掉的一侧」。
            double[] n0 = isLeft ? new double[] { 0, 0, -1 } : new double[] { 0, 0, 1 };

            // 同一个铰边、同一个角度，往哪边转决定一切：一个方向可能把切面转到型材外面
            // （什么都切不到），另一个方向才真正切进料。所以先按用户给的正负算，
            // 切不到料就自动取反 —— 用户关心的是「转多少度」，方向由几何定。
            double[] n1 = null;
            double[] keep = null;
            double minKeep = 0.0;
            bool flipped = false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                double t = flipped ? -theta : theta;
                n1 = RotateAbout(n0, d, t * Math.PI / 180.0);
                keep = new double[] { -n1[0], -n1[1], -n1[2] };
                minKeep = MinRetainedAtCorners(keep, A, L, spanU, spanV);

                if (minKeep <= 0.0) break;             // 切穿了 → 直接报错，别再试反向
                if (minKeep < L - 1e-6) break;         // 真的削到料了 → 就是这个方向
                if (attempt == 0) flipped = true;      // 一点料都没碰到 → 翻个方向再试
            }

            if (minKeep <= 0.0)
            {
                plan.Ok = false;
                plan.Notes.Add((isLeft ? "左端" : "右端") + "这个切面会把剖面的一角整个削掉"
                             + "（保留长度 " + N(minKeep) + " mm）。请减小倾角，或把铰边换到更靠外的边上。");
                return;
            }
            if (minKeep >= L - 1e-6)
            {
                plan.Ok = false;
                plan.Notes.Add((isLeft ? "左端" : "右端") + "这个铰边两个方向都切不到料 —— 切面整片在型材外面。"
                             + "铰边必须落在剖面轮廓的边上（点的时候往轮廓线上点）。");
                return;
            }
            if (flipped)
                plan.Notes.Add((isLeft ? "左端" : "右端") + "按该角度的方向切不到料，已自动反向，"
                             + "实际为 " + N(Math.Abs(theta)) + "° 的另一侧。");
            if (minKeep < clearanceMm)
                plan.Notes.Add((isLeft ? "左端" : "右端") + "切面之后最薄处只剩 " + N(minKeep)
                             + " mm，比余量 " + N(clearanceMm) + " mm 还小，请确认是不是想要的。");

            // ---- 切平面（保留侧为 (X−P)·n ≥ 0）----
            CutPlane pl = new CutPlane();
            pl.End = end;
            pl.AngleDeg = theta;
            pl.Point[0] = A[0]; pl.Point[1] = A[1]; pl.Point[2] = A[2];
            pl.Normal[0] = keep[0]; pl.Normal[1] = keep[1]; pl.Normal[2] = keep[2];
            pl.Note = (isLeft ? "左端" : "右端") + " " + N(theta) + "° 切面；铰边过 ("
                    + N(c.EdgeU) + ", " + N(c.EdgeV) + ")、方向 " + N(c.EdgeDirDeg) + "°";
            plan.Planes.Add(pl);

            // ---- 布尔刀体 ----
            // 造一个「+Z 对齐到去料侧 n1」的大盒：盒的底面正好是切面，整个盒倒在去料一侧。
            // 这样切面和刀体是同一份数据算出来的，不可能对不上（老 Angle 模式的盒是
            // 用反解角度凑出来的，虽然也验过，但不如这个直接从法向构造来得可靠）。
            double[] axis; double rotDeg;
            RotationTo(n1, out axis, out rotDeg);

            double W = 2.0 * (spanU + spanV) + 4.0 * Math.Max(10.0, spanV);
            double H = L + 2.0 * (spanU + spanV) + 200.0;

            CutterBox cb = new CutterBox();
            cb.End = end;
            cb.Size[0] = W; cb.Size[1] = W; cb.Size[2] = H;
            cb.Axis[0] = axis[0]; cb.Axis[1] = axis[1]; cb.Axis[2] = axis[2];
            cb.RotDeg = rotDeg;
            cb.Center[0] = A[0] + n1[0] * (H / 2.0);
            cb.Center[1] = A[1] + n1[1] * (H / 2.0);
            cb.Center[2] = A[2] + n1[2] * (H / 2.0);
            cb.Note = (isLeft ? "左端" : "右端") + " 切面刀体 " + N(W) + "×" + N(W) + "×" + N(H)
                    + " mm，轴 (" + N(axis[0]) + ", " + N(axis[1]) + ", " + N(axis[2])
                    + ") 转 " + N(rotDeg) + "°";
            plan.Cutters.Add(cb);
        }

        /// <summary>
        /// 剖面四角上「沿 Z 还剩多长」的最小值。切面把某角削穿的判据，也是最薄处。
        /// 用四角而不是整圈轮廓：切面是平面，(u,v) 方向上的线性函数在有界区域上取
        /// 极值于角点 —— 所以四角足够，不用扫整圈。
        /// </summary>
        static double MinRetainedAtCorners(double[] keep, double[] A, double L, double spanU, double spanV)
        {
            double[][] corners = new double[][] {
                new double[] { 0, 0 }, new double[] { spanU, 0 },
                new double[] { 0, spanV }, new double[] { spanU, spanV }
            };
            double minKeep = double.MaxValue;
            for (int i = 0; i < corners.Length; i++)
            {
                double s = keep[0] * (corners[i][0] - A[0])
                         + keep[1] * (corners[i][1] - A[1])
                         + keep[2] * (0.0 - A[2]);
                double lo = 0.0, hi = L;
                if (Math.Abs(keep[2]) < 1e-9)
                {
                    if (s < -1e-9) hi = 0.0;            // 整列都在去料侧
                }
                else if (keep[2] > 0) lo = Math.Max(0.0, -s / keep[2]);
                else hi = Math.Min(L, -s / keep[2]);

                double len = hi - lo;
                if (len < minKeep) minKeep = len;
            }
            return minKeep;
        }

        // ---------------------------------------------------------------- 向量小工具（纯数学，无 CAD 依赖）

        static double[] Cross(double[] u, double[] v)
        {
            return new double[] {
                u[1] * v[2] - u[2] * v[1],
                u[2] * v[0] - u[0] * v[2],
                u[0] * v[1] - u[1] * v[0]
            };
        }

        static double Dot(double[] u, double[] v)
        {
            return u[0] * v[0] + u[1] * v[1] + u[2] * v[2];
        }

        static double Len(double[] u)
        {
            return Math.Sqrt(Dot(u, u));
        }

        /// <summary>罗德里格旋转：把 v 绕单位轴 k 转 rad 弧度。</summary>
        static double[] RotateAbout(double[] v, double[] k, double rad)
        {
            double c = Math.Cos(rad), sin = Math.Sin(rad);
            double[] cr = Cross(k, v);
            double dotv = Dot(k, v);
            return new double[] {
                v[0] * c + cr[0] * sin + k[0] * dotv * (1.0 - c),
                v[1] * c + cr[1] * sin + k[1] * dotv * (1.0 - c),
                v[2] * c + cr[2] * sin + k[2] * dotv * (1.0 - c)
            };
        }

        /// <summary>求一个旋转 (axis, deg)：它把 +Z 转到给定方向 v。</summary>
        static void RotationTo(double[] v, out double[] axis, out double deg)
        {
            double[] z = new double[] { 0, 0, 1 };
            double[] k = Cross(z, v);
            double s = Len(k);
            double ct = v[2];
            if (s > 1e-9)
            {
                axis = new double[] { k[0] / s, k[1] / s, k[2] / s };
                deg = Math.Atan2(s, ct) * 180.0 / Math.PI;
            }
            else if (ct >= 0) { axis = new double[] { 1, 0, 0 }; deg = 0.0; }
            else { axis = new double[] { 1, 0, 0 }; deg = 180.0; }
        }

        static void AddAngle(CutPlan plan, AssetDef a, string end, CutSpec c,
                             double L, double spanU, double spanV,
                             double clearanceMm, double inPlaneMargin, double depthMargin)
        {
            double theta = c.AngleDeg;
            bool isLeft = (end == "left");

            InvariantResult inv = Report.CheckAngleCut(end, theta, spanV, L, clearanceMm);
            if (theta <= 0 || theta >= 90 || !inv.Ok)
            {
                plan.Ok = false;
                plan.Notes.Add(inv.Message);
                return;
            }

            double rad = theta * Math.PI / 180.0;
            double sinT = Math.Sin(rad);
            double cosT = Math.Cos(rad);
            double tanT = Math.Tan(rad);

            // ---- 切平面 ----
            // 右端：P = (0, Vmin, L)，n = (0, −sinθ, −cosθ) → 保留 z ≤ L − (v−Vmin)tanθ
            // 左端：P = (0, Vmin, 0)，n = (0, −sinθ, +cosθ) → 保留 z ≥ (v − Vmin)tanθ
            CutPlane pl = new CutPlane();
            pl.End = end;
            pl.AngleDeg = theta;
            pl.Point[0] = 0;
            pl.Point[1] = 0;                       // Vmin
            pl.Point[2] = isLeft ? 0 : L;
            pl.Normal[0] = 0;
            pl.Normal[1] = -sinT;
            pl.Normal[2] = isLeft ? cosT : -cosT;
            pl.Note = (isLeft ? "左端" : "右端") + " " + N(theta) + "° 切面；保留侧为 (X−P)·n ≥ 0"
                    + (isLeft ? "（即 z ≥ v·tanθ）" : "（即 z ≤ L − v·tanθ）");
            plan.Planes.Add(pl);

            // ---- 布尔刀体 ----
            // 盒的局部 Z 轴必须落在「被去掉的那一侧」(= −n)，且盒的一个面正好贴在切平面上。
            // 旋转角 α 由「绕 U 轴旋转后局部 Z 指向 −n」反解：
            //   右端 −n = (0, sinθ, cosθ) → α = −θ
            //   左端 −n = (0, sinθ, −cosθ) → α = θ + 180°
            double alphaDeg = isLeft ? (theta + 180.0) : (-theta);
            double alpha = alphaDeg * Math.PI / 180.0;
            double sinA = Math.Sin(alpha);
            double cosA = Math.Cos(alpha);

            // 旋转后：局部 X → U=(1,0,0)，局部 Y → yAxis，局部 Z → zAxis（= 被去掉的方向）
            double[] yAxis = new double[] { 0, cosA, sinA };
            double[] zAxis = new double[] { 0, -sinA, cosA };
            // 两种情形都成立：zAxis 的 V 分量 = +sinθ，|yAxis 的 V 分量| = cosθ

            // 切深：最深的被去料点是 v = Vmax 处的端面，离平面 spanV·sinθ
            double sizeZ = spanV * Math.Abs(sinT) + depthMargin;
            double halfZ = sizeZ / 2.0;
            double sizeX = spanU + 2.0 * inPlaneMargin;
            // 盒在剖面 V 轴上的投影半跨度 = halfY·cosθ + halfZ·sinθ，必须 ≥ spanV/2 + margin
            double halfY = (spanV / 2.0 + inPlaneMargin + halfZ * Math.Abs(sinT)) / Math.Abs(cosT);
            double sizeY = 2.0 * halfY;

            // 切平面上的一点 Q：让盒在 V 轴上的投影中心正好落在 spanV/2
            // （盒关于自己的中心对称 ⇒ 投影中心 = 盒中心的 V 坐标；而中心 V 坐标 = vQ + sinθ·halfZ）
            double vQ = spanV / 2.0 - halfZ * Math.Abs(sinT);
            double zQ = isLeft ? (vQ * tanT) : (L - vQ * tanT);

            // 盒中心 = 平面上一点 Q + 沿局部 Z 推出去 halfZ：于是盒的一端面正好贴住切平面
            double[] center = new double[3];
            center[0] = spanU / 2.0 + zAxis[0] * halfZ;
            center[1] = vQ + zAxis[1] * halfZ;
            center[2] = zQ + zAxis[2] * halfZ;

            CutterBox cb = new CutterBox();
            cb.End = end;
            cb.Size[0] = sizeX;
            cb.Size[1] = sizeY;
            cb.Size[2] = sizeZ;
            cb.Center = center;
            cb.Axis[0] = 1; cb.Axis[1] = 0; cb.Axis[2] = 0;
            cb.RotDeg = alphaDeg;
            cb.Note = (isLeft ? "左端" : "右端") + " 刀体 " + N(sizeX) + "×" + N(sizeY) + "×" + N(sizeZ)
                    + " mm，绕 U 轴转 " + N(alphaDeg) + "°，中心 (" + N(center[0]) + ", " + N(center[1]) + ", " + N(center[2]) + ")";
            plan.Cutters.Add(cb);
        }

        /// <summary>
        /// 四边形模式（v3）：用户在平面上拖出的四边形 = 切口的**窗口**，窗口所在平面 = **切面**。
        /// 几何上就是「以四边形为底面、朝去料侧拉穿整个构件」的一根棱柱，布尔减掉。
        ///
        /// 它与 Plane 模式的关系（这是本次设计的关键）：
        ///   窗口拉大到盖住整个剖面 → 结果就是整端斜切，和 Plane/ Angle 一模一样。
        /// 所以四边形模式不是又一门并列刀法，而是「切面 + 只削窗口这一块」的推广；
        /// Plane 模式 = 窗口恰好是整个端面。
        ///
        /// 安全护栏（宁可报错也不削坏料）：
        ///   · 四角必须共面、不重合；
        ///   · 切面倾角 1°~89°（0° 等于直切改长度，90° 等于从中间截断，都不该走这条路）；
        ///   · 不许把某一列削穿（保留长度 ≤ 0）；
        ///   · 最深削掉量不许超过料长一半（防止四边形拖得太深、把构件从中间截断）；
        ///   · 必须真的盖到料上（否则是空操作，用户会以为切了却没变）。
        /// </summary>
        static void AddQuad(CutPlan plan, AssetDef a, string end, CutSpec c,
                            double L, double spanU, double spanV, double clearanceMm)
        {
            bool isLeft = (end == "left");
            string endText = isLeft ? "左端" : "右端";
            double endZ = isLeft ? 0.0 : L;

            if (!c.HasQuad)
            {
                plan.Ok = false;
                plan.Notes.Add(endText + "四边形切口缺少四个角点。");
                return;
            }

            // ---- 1. 取四角、去重、按绕中心极角排序（用户点四角的顺序不可靠）----
            double[][] raw = new double[4][];
            for (int i = 0; i < 4; i++)
                raw[i] = new double[] { c.Quad[i * 3 + 0], c.Quad[i * 3 + 1], c.Quad[i * 3 + 2] };

            double[] cen = new double[3];
            for (int i = 0; i < 4; i++) { cen[0] += raw[i][0] / 4.0; cen[1] += raw[i][1] / 4.0; cen[2] += raw[i][2] / 4.0; }

            // 对角向量叉乘 → 拟合法向；两条对角线共线说明四点退化成一条线
            double[] d1 = Sub(raw[2], raw[0]);
            double[] d2 = Sub(raw[3], raw[1]);
            double[] nfit = Cross(d1, d2);
            if (Len(nfit) < 1e-9)
            {
                plan.Ok = false;
                plan.Notes.Add(endText + "四边形的四个点共线，形不成面。请按四边形的四个角点位置点。");
                return;
            }
            nfit = Normalize(nfit);
            if (Dot(nfit, Sub(raw[0], cen)) < 0) nfit = Neg(nfit);

            // 把四个点投影到拟合平面上（用户点选有微小误差，不投影会让底面扭曲）
            double[] p0 = raw[0];
            for (int i = 0; i < 4; i++)
            {
                double d = Dot(nfit, Sub(raw[i], p0));
                raw[i] = Sub(raw[i], Scale(nfit, d));
            }

            // 平面内正交基 x 轴：取「离中心最远的点」的方向，保证极角排序稳定
            double[] xAxis = null;
            double bestR = -1;
            for (int i = 0; i < 4; i++)
            {
                double[] r = Sub(raw[i], cen);
                double rl = Len(r);
                if (rl > bestR) { bestR = rl; xAxis = r; }
            }
            if (bestR < 0.5)
            {
                plan.Ok = false;
                plan.Notes.Add(endText + "四边形的四个点挤在一点上（跨度只有 " + N(bestR) + " mm）。");
                return;
            }
            xAxis = Normalize(Sub(xAxis, Scale(nfit, Dot(nfit, xAxis))));
            double[] yAxis = Cross(nfit, xAxis);

            double[] order = new double[4];
            for (int i = 0; i < 4; i++) order[i] = i;
            double[] angOf = new double[4];
            for (int i = 0; i < 4; i++)
            {
                double[] r = Sub(raw[i], cen);
                angOf[i] = Math.Atan2(Dot(r, yAxis), Dot(r, xAxis));
            }
            // 四点手工插排（不想为四元素引 List.Sort 的委托开销）
            for (int i = 0; i < 3; i++)
                for (int j = i + 1; j < 4; j++)
                    if (angOf[(int)order[j]] < angOf[(int)order[i]])
                    {
                        double tmp = order[i]; order[i] = order[j]; order[j] = tmp;
                    }
            double[][] quad = new double[4][];
            for (int i = 0; i < 4; i++) quad[i] = raw[(int)order[i]];

            // ---- 2. 法向指向料内 = 保留侧；去料侧为 -n ----
            double inward = isLeft ? 1.0 : -1.0;
            double[] n = nfit;
            if (n[2] * inward < 0) n = Neg(n);

            double tiltDeg = Math.Acos(Math.Min(1.0, Math.Abs(n[2]))) * 180.0 / Math.PI;
            if (tiltDeg < 1.0)
            {
                plan.Ok = false;
                plan.Notes.Add(endText + "四边形几乎与端面平行（" + N(tiltDeg) + "°）—— 这等于直切改长度，"
                             + "请把它稍微转一个角度再切。");
                return;
            }
            if (tiltDeg > 89.0)
            {
                plan.Ok = false;
                plan.Notes.Add(endText + "四边形几乎垂直于端面（" + N(tiltDeg) + "°）—— 那会把构件从中间截断，"
                             + "请减小倾角。");
                return;
            }

            double minKeep = MinRetainedAtCorners(n, quad[0], L, spanU, spanV);
            if (minKeep <= 0.0)
            {
                plan.Ok = false;
                plan.Notes.Add(endText + "这个四边形会把剖面某一列整个削穿（该列保留长度 " + N(minKeep) + " mm）。"
                             + "请减小倾斜，或把四边形往端面方向挪。");
                return;
            }
            if (L - minKeep > L * 0.5)
            {
                plan.Ok = false;
                plan.Notes.Add(endText + "这个四边形最深要削掉 " + N(L - minKeep) + " mm，超过料长的一半（"
                             + N(L) + " mm）—— 看着像要把构件从中间截断。请把四边形放在端部。");
                return;
            }
            if (minKeep < clearanceMm)
                plan.Notes.Add(endText + "切完之后最薄处只剩 " + N(minKeep) + " mm，比余量 " + N(clearanceMm)
                             + " mm 还小，请确认是不是想要的。");

            // ---- 3. 采样判断「到底盖没盖到料」，同时算刀体需要多深 ----
            // 在端面高度上取网格：既判断窗口是否压到剖面，也给出「是不是整端都切」的结论。
            const int G = 8;
            int inWindow = 0, inWindowAndRemoved = 0, total = 0;
            double maxRemove = 0.0;
            double[] refPt = quad[0];
            for (int iu = 0; iu <= G; iu++)
                for (int iv = 0; iv <= G; iv++)
                {
                    double u = spanU * (double)iu / (double)G;
                    double v = spanV * (double)iv / (double)G;
                    double[] s = new double[] { u, v, endZ };
                    total++;

                    bool inside = PointInQuad(s, refPt, n, xAxis, yAxis, quad);
                    if (!inside) continue;
                    inWindow++;

                    double keep = Dot(n, Sub(s, refPt));
                    if (keep <= 0.0)
                    {
                        inWindowAndRemoved++;
                        if (-keep > maxRemove) maxRemove = -keep;
                    }
                }

            if (inWindowAndRemoved == 0)
            {
                plan.Ok = false;
                plan.Notes.Add(endText + "这个四边形没有压到料上（窗口内没有一处落在切掉的那一侧）——"
                             + "切下去也不会有变化。请把它拖到剖面轮廓上，并让它斜着跨过端面。");
                return;
            }
            if (inWindow == total && inWindowAndRemoved > 0)
                plan.Notes.Add(endText + "四边形窗口覆盖了整个端面 —— 等同于整端斜切（和「切面」模式效果一样）。");

            // ---- 4. 刀体：四边形沿去料侧拉穿整个构件 ----
            double depth = maxRemove + clearanceMm;
            double minDepth = L + 2.0 * (spanU + spanV) + 200.0;
            if (depth < minDepth) depth = minDepth;

            CutterPrism cp = new CutterPrism();
            cp.End = end;
            for (int i = 0; i < 4; i++)
            {
                cp.Base[i * 3 + 0] = quad[i][0];
                cp.Base[i * 3 + 1] = quad[i][1];
                cp.Base[i * 3 + 2] = quad[i][2];
            }
            cp.Dir[0] = -n[0]; cp.Dir[1] = -n[1]; cp.Dir[2] = -n[2];
            cp.Depth = depth;
            cp.Note = endText + " 四边形刀体：4 点底面，沿去料方向拉深 " + N(depth) + " mm";
            plan.Prisms.Add(cp);

            // ---- 5. 挂一份切平面（只用于回报/预览，几何用棱柱）----
            CutPlane pl = new CutPlane();
            pl.End = end;
            pl.AngleDeg = tiltDeg;
            pl.Point[0] = cp.Base[0]; pl.Point[1] = cp.Base[1]; pl.Point[2] = cp.Base[2];
            pl.Normal[0] = n[0]; pl.Normal[1] = n[1]; pl.Normal[2] = n[2];
            pl.Note = endText + " " + N(tiltDeg) + "° 四边形切口；窗口覆盖端面 " + inWindow + "/" + total + " 个采样点";
            plan.Planes.Add(pl);

            if (c.AngleDeg != 0 && Math.Abs(Math.Abs(c.AngleDeg) - tiltDeg) > 0.5)
                plan.Notes.Add(endText + "记录的角度 " + N(c.AngleDeg) + "° 与实际四边形倾角 " + N(tiltDeg)
                             + "° 不一致（以实际四边形的几何为准）。");
        }

        /// <summary>点是否落在四边形窗口内（把点投到平面上，再用二维凸多边形判据）。</summary>
        static bool PointInQuad(double[] p, double[] refPt, double[] n, double[] xAxis, double[] yAxis, double[][] quad)
        {
            double[] q = Sub(p, Scale(n, Dot(n, Sub(p, refPt))));
            double px = Dot(Sub(q, refPt), xAxis);
            double py = Dot(Sub(q, refPt), yAxis);

            double sign = 0.0;
            for (int i = 0; i < 4; i++)
            {
                double[] A = To2(quad[i], refPt, xAxis, yAxis);
                double[] B = To2(quad[(i + 1) % 4], refPt, xAxis, yAxis);
                double cr = (B[0] - A[0]) * (py - A[1]) - (B[1] - A[1]) * (px - A[0]);
                if (Math.Abs(cr) < 1e-9) continue;
                if (sign == 0.0) sign = cr > 0 ? 1.0 : -1.0;
                else if ((cr > 0 ? 1.0 : -1.0) != sign) return false;
            }
            return true;
        }

        static double[] To2(double[] p, double[] refPt, double[] xAxis, double[] yAxis)
        {
            double[] r = Sub(p, refPt);
            return new double[] { Dot(r, xAxis), Dot(r, yAxis) };
        }

        static double[] Sub(double[] u, double[] v)
        {
            return new double[] { u[0] - v[0], u[1] - v[1], u[2] - v[2] };
        }

        static double[] Neg(double[] u)
        {
            return new double[] { -u[0], -u[1], -u[2] };
        }

        static double[] Scale(double[] u, double s)
        {
            return new double[] { u[0] * s, u[1] * s, u[2] * s };
        }

        static double[] Normalize(double[] u)
        {
            double l = Len(u);
            if (l < 1e-12) return new double[] { 0, 0, 1 };
            return new double[] { u[0] / l, u[1] / l, u[2] / l };
        }

        // ---------------------------------------------------------------- 数值验证

        /// <summary>
        /// 某一列 v 上，沿 Z 还保留着的区间 [lo, hi]。
        /// 这是不变式最直接的数值形式：只要每个 v 的 (hi − lo) &gt; 0，XY 投影就逐段不变。
        /// </summary>
        public static double[] RetainedInterval(AssetDef a, MemberInst m, double v)
        {
            double L = m.Length;
            double lo = 0.0;
            double hi = L;

            if (m.Left != null && m.Left.IsActive && m.Left.Mode == CutMode.Angle)
                lo = Math.Max(lo, v * Math.Tan(m.Left.AngleDeg * Math.PI / 180.0));
            if (m.Right != null && m.Right.IsActive && m.Right.Mode == CutMode.Angle)
                hi = Math.Min(hi, L - v * Math.Tan(m.Right.AngleDeg * Math.PI / 180.0));

            return new double[] { lo, hi };
        }

        /// <summary>在整个剖面高度上采样，返回「保留长度最小的那一列」的保留量（mm）。</summary>
        public static double MinRetained(AssetDef a, MemberInst m, int samples, out double atV)
        {
            if (samples < 2) samples = 2;
            double best = double.MaxValue;
            double bestV = 0;
            for (int i = 0; i <= samples; i++)
            {
                double v = a.SpanV * (double)i / (double)samples;
                double[] iv = RetainedInterval(a, m, v);
                double len = iv[1] - iv[0];
                if (len < best) { best = len; bestV = v; }
            }
            atV = bestV;
            return best;
        }

        /// <summary>保留量 ≤ 0 的采样列数。为 0 表示不变式在采样精度上成立。</summary>
        public static int EmptyColumns(AssetDef a, MemberInst m, int samples)
        {
            if (samples < 2) samples = 2;
            int n = 0;
            for (int i = 0; i <= samples; i++)
            {
                double v = a.SpanV * (double)i / (double)samples;
                double[] iv = RetainedInterval(a, m, v);
                if (iv[1] - iv[0] <= 0) n++;
            }
            return n;
        }

        /// <summary>
        /// 刀体自检：把刀体的 8 个角点做同样的旋转+平移，检查
        /// ① 每个角点都在被去掉的一侧（n·(X−P) ≤ 0，允许极小容差）
        /// ② 至少有一个角点贴在切平面上（|n·(X−P)| < 容差）
        /// ③ 刀体在面内确实盖住了剖面（U 与 V 方向都被包住）
        /// </summary>
        public static bool CutterSelfCheck(CutPlane pl, CutterBox cb, double spanU, double spanV, double lengthMm, out string detail)
        {
            double[] n = pl.Normal;
            double halfX = cb.Size[0] / 2.0;
            double halfY = cb.Size[1] / 2.0;
            double halfZ = cb.Size[2] / 2.0;

            double rad = cb.RotDeg * Math.PI / 180.0;
            // 轴向量：老的 Angle 模式恒为 U 轴；切面模式是任意轴，所以这里统一走
            // 罗德里格公式（绕 U 轴时它与原来的 rz 旋转逐项相同，老测试照样通过）。
            double[] ax = new double[] { cb.Axis[0], cb.Axis[1], cb.Axis[2] };
            double alen = Len(ax);
            if (alen < 1e-9) { ax = new double[] { 1, 0, 0 }; alen = 1.0; }
            ax[0] /= alen; ax[1] /= alen; ax[2] /= alen;

            double maxD = -1e9;    // 各角点中最大的 n·(X−P)：这才是「离保留侧最近」的那个角，必须 = 0
            double minD = 1e9;     // 最小的 n·(X−P)：盒最远的那一角，应当 ≈ −切深
            double minU = 1e9, maxU = -1e9, minV = 1e9, maxV = -1e9;

            for (int ix = -1; ix <= 1; ix += 2)
                for (int iy = -1; iy <= 1; iy += 2)
                    for (int iz = -1; iz <= 1; iz += 2)
                    {
                        double lx = ix * halfX, ly = iy * halfY, lz = iz * halfZ;
                        // 局部 → 旋转（绕 Axis，罗德里格）→ 平移
                        double[] w = RotateAbout(new double[] { lx, ly, lz }, ax, rad);
                        double wx = w[0] + cb.Center[0];
                        double wy = w[1] + cb.Center[1];
                        double wz = w[2] + cb.Center[2];

                        double d = n[0] * (wx - pl.Point[0]) + n[1] * (wy - pl.Point[1]) + n[2] * (wz - pl.Point[2]);
                        if (d > maxD) maxD = d;
                        if (d < minD) minD = d;

                        double vv = wy;
                        if (wx < minU) minU = wx;
                        if (wx > maxU) maxU = wx;
                        if (vv < minV) minV = vv;
                        if (vv > maxV) maxV = vv;
                    }

            bool noIntrude = maxD <= 1e-6;              // 不许有一角伸进保留侧
            bool touches = Math.Abs(maxD) <= 1e-6;     // 且必须有一角正好贴在切平面上
            bool coversU = (minU <= 0.0) && (maxU >= spanU);
            bool coversV = (minV <= 0.0) && (maxV >= spanV);

            detail = "maxD(离保留侧最近角)=" + N(maxD)
                   + " minD(最远角)=" + N(minD)
                   + " U[" + N(minU) + "," + N(maxU) + "] V[" + N(minV) + "," + N(maxV) + "]"
                   + " → 不侵入=" + noIntrude + " 贴面=" + touches + " 盖U=" + coversU + " 盖V=" + coversV;

            return noIntrude && touches && coversU && coversV;
        }
    }
}
