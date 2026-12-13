// WindowStudio 插件 · CAD 端（v3 四边形切口）
//
// 用户描述的操作流（逐步对应到本文件）：
//   ① 先选一条边当铰边（由 MemberCommands 的取边 jig 完成，本文件接收结果）；
//   ② 自动生成一个四边形：默认贴着端面、盖住整个剖面 —— 此时等价于整端斜切；
//   ③ 视角切到透视图，四边形用填充图显示，在这里「选四边形的角度」；
//   ④ 视图转到四边形所在的平面（正视），依次点四个角的位置 —— 四边形缩到哪，
//      就只有那一块被削掉；
//   ⑤ 最后按四边形切角。
//
// 为什么默认四边形盖住整个端面：这样「四边形模式」是「切面模式」的推广 ——
// 用户什么都不改直接切，得到的就是老功能的结果；想让只削一块，就把四个角往里收。
using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using WindowStudio.Core;

namespace WindowStudio
{
    internal static class QuadFaceUi
    {
        /// <summary>
        /// 跑完「四边形切口」的四步交互。成功时 quad = 12 个数（局部 u,v,z × 4 角），
        /// tiltDeg = 四边形平面相对端面的倾角。
        /// </summary>
        public static bool Run(Editor ed, Matrix3d trx, AssetDef a, bool isLeft, double L,
                               double edgeU, double edgeV, double edgeDirDeg,
                               out double[] quad, out double tiltDeg)
        {
            quad = null;
            tiltDeg = 0;
            if (ed == null || a == null) return false;
            double spanU = a.SpanU, spanV = a.SpanV;
            if (spanU <= 0 || spanV <= 0 || L <= 0) return false;

            // ---- ① 角度：绕铰边转多少度（回车=30；也可以拖鼠标实时定角）----
            // 铰边方向、端面法向先算出来 —— 后面的拖拽定角和建平面都用这一份。
            double phi = edgeDirDeg * Math.PI / 180.0;
            double dx = Math.Cos(phi), dy = Math.Sin(phi);
            if (dx < -1e-9 || (Math.Abs(dx) <= 1e-9 && dy < 0)) { dx = -dx; dy = -dy; }
            Vector3d hingeDir = new Vector3d(dx, dy, 0.0).GetNormal();

            double endZ = isLeft ? 0.0 : L;
            Point3d A = new Point3d(edgeU, edgeV, endZ);                 // 铰边上一点
            Vector3d n0 = isLeft ? Vector3d.ZAxis.Negate() : Vector3d.ZAxis;  // 端面外法向

            double tilt = 30.0;
            PromptDoubleOptions d = new PromptDoubleOptions(
                "\n四边形平面绕铰边转多少度（回车=30，负号=往另一侧转）[拖动定角(D)]");
            d.DefaultValue = 30.0;
            d.UseDefaultValue = true;
            d.AllowNone = true;
            d.Keywords.Add("D", "D", "拖动鼠标定角度：透视图里直接看着四边形转");
            PromptDoubleResult dr = ed.GetDouble(d);

            if (dr.Status == PromptStatus.OK)
            {
                tilt = dr.Value;
            }
            else if (dr.Status == PromptStatus.Keyword
                     && string.Equals(dr.StringResult, "D", StringComparison.OrdinalIgnoreCase))
            {
                // 「拖动」不是另一个模式，只是把同一个角度换种填法 —— 松手后照样走
                // 透视确认 → 平面视图点四个角，后面的流程一个字都不变。
                if (!DragTilt(ed, trx, A, hingeDir, n0, spanU, spanV, endZ, isLeft, L, tilt, out tilt))
                {
                    ed.WriteMessage("\n已取消。\n");
                    return false;
                }
            }
            else if (dr.Status == PromptStatus.None)
            {
                tilt = d.DefaultValue;
            }
            else
            {
                return false;
            }

            if (Math.Abs(tilt) < 0.5 || Math.Abs(tilt) > 85.0)
            {
                ed.WriteMessage("\n角度要在 0.5~85 度之间（0 度=直切，90 度=截断）。\n");
                return false;
            }
            tiltDeg = tilt;

            // ---- ② 由铰边 + 角度造出四边形所在的平面，并生成默认四边形 ----
            Vector3d remDir, keepN, planeX, planeY;
            Point3d[] corners;
            BuildQuadPlane(A, hingeDir, n0, tilt, spanU, spanV, endZ, isLeft,
                           out remDir, out keepN, out planeX, out planeY, out corners);
            if (corners == null) return false;

            // ---- ③ 透视图 + 填充预览：让用户在立体感下确认四边形姿态 ----
            ViewTableRecord savedView = null;
            Matrix3d savedUcs = Matrix3d.Identity;
            bool ucsChanged = false;
            try
            {
                savedView = ed.GetCurrentView();
                savedUcs = ed.CurrentUserCoordinateSystem;

                Point3d center = trx * new Point3d(spanU / 2.0, spanV / 2.0, L / 2.0);
                double modelSize = Math.Max(Math.Max(spanU, spanV), Math.Min(L, 4.0 * Math.Max(spanU, spanV)));

                ViewTableRecord vt = ed.GetCurrentView();
                vt.PerspectiveEnabled = true;
                vt.ViewDirection = new Vector3d(
                    remDir.X + planeX.X * 0.9 + (planeY.X * 0.45),
                    remDir.Y + planeX.Y * 0.9 + (planeY.Y * 0.45),
                    remDir.Z + planeX.Z * 0.9 + (planeY.Z * 0.45)).GetNormal();
                vt.Target = center;
                FitWidth(vt, modelSize * 2.2);
                vt.CenterPoint = new Point2d(0.5, 0.5);
                ed.SetCurrentView(vt);

                DrawQuadEdges(ed, trx, corners, 2);          // 黄：四边形边界
                FillPoly(ed, trx, corners, 8, 24);           // 填充：淡青
                ed.UpdateScreen();

                ed.WriteMessage("\n四边形已生成（默认盖住整个端面 = 整端斜切）。"
                              + "\n现在你看到的是透视图 + 填充的四边形。回车继续，转到四边形平面的正视方向点四个角。");
                PromptPointOptions go = new PromptPointOptions("\n回车转到四边形平面视图（Esc 取消）");
                go.AllowNone = true;
                PromptPointResult gr = ed.GetPoint(go);
                if (gr.Status != PromptStatus.None && gr.Status != PromptStatus.OK) return false;

                // ---- ④ 转到四边形平面的正视方向，并把 UCS 对齐到四边形平面 ----
                vt = ed.GetCurrentView();
                vt.PerspectiveEnabled = false;
                vt.ViewDirection = remDir;                       // 从外侧正对着切面看
                vt.Target = A;
                FitWidth(vt, Math.Max(spanU + spanV, modelSize) * 1.3);
                vt.CenterPoint = new Point2d(0.5, 0.5);
                ed.SetCurrentView(vt);

                Matrix3d ucs = Matrix3d.AlignCoordinateSystem(
                    Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis,
                    A, planeX, planeY, remDir);
                ed.CurrentUserCoordinateSystem = ucs;
                ucsChanged = true;

                DrawQuadEdges(ed, trx, corners, 2);
                FillPoly(ed, trx, corners, 8, 24);
                ed.UpdateScreen();
                ed.WriteMessage("\n已转到四边形平面。依次点四个角（会吸附轮廓端点），四边形缩到哪，"
                              + "就只有那一块被削掉。");

                // ---- ⑤ 依次点四个角 ----
                Point3d[] picked = new Point3d[4];
                int got = 0;
                QuadPickJig jig = new QuadPickJig();
                while (got < 4)
                {
                    jig.Set(picked, got, ed.CurrentUserCoordinateSystem);
                    PromptResult pr = ed.Drag(jig);
                    if (pr.Status != PromptStatus.OK)
                    {
                        ed.WriteMessage("\n已取消。\n");
                        return false;
                    }
                    picked[got] = jig.Cursor;
                    got++;
                    if (got < 4)
                        ed.WriteMessage("\n  已点 " + got + "/4，继续点第 " + (got + 1) + " 个角。");
                }

                Matrix3d inv = trx.Inverse();
                quad = new double[12];
                for (int i = 0; i < 4; i++)
                {
                    Point3d lp = inv * picked[i];
                    quad[i * 3 + 0] = lp.X;
                    quad[i * 3 + 1] = lp.Y;
                    quad[i * 3 + 2] = lp.Z;
                }
                return true;
            }
            finally
            {
                // 无论成败都把视图/UCS 还回去（用户可能会接着画图）
                try
                {
                    if (ucsChanged) ed.CurrentUserCoordinateSystem = savedUcs;
                    if (savedView != null)
                    {
                        ed.SetCurrentView(savedView);
                        savedView.Dispose();
                    }
                    SafeRegen(ed);
                }
                catch { }
            }
        }

        // ================================================================ 内部

        /// <summary>
        /// 铰边 + 角度 → 四边形所在的平面（remDir/keepN/planeX/planeY）和默认四边形。
        /// 拖拽定角和真正的生成都用这一份，保证「眼睛看到的」和「最后切出来的」是同一个四边形。
        /// </summary>
        static void BuildQuadPlane(Point3d A, Vector3d hingeDir, Vector3d n0, double tiltDeg,
                                   double spanU, double spanV, double endZ, bool isLeft,
                                   out Vector3d remDir, out Vector3d keepN,
                                   out Vector3d planeX, out Vector3d planeY, out Point3d[] corners)
        {
            remDir = RotateAbout(n0, hingeDir, tiltDeg * Math.PI / 180.0);  // 被切掉的一侧
            keepN = remDir.Negate();                                        // 保留侧
            planeX = hingeDir;
            planeY = keepN.CrossProduct(planeX).GetNormal();
            corners = DefaultQuad(A, keepN, planeX, planeY, spanU, spanV, endZ, isLeft);
        }

        /// <summary>
        /// 拖动定角：把视角摆到透视，鼠标绕着铰边转，四边形跟着实时转。
        /// 单击/回车 = 用当前角度；Esc = 放弃（返回 false，整个命令退出）。
        /// 这只是「填角度」的另一种填法，返回的值走后面的同一套流程。
        /// </summary>
        static bool DragTilt(Editor ed, Matrix3d trx, Point3d A, Vector3d hingeDir, Vector3d n0,
                             double spanU, double spanV, double endZ, bool isLeft, double L,
                             double startTilt, out double tilt)
        {
            tilt = startTilt;
            if (ed == null) return false;

            ViewTableRecord savedView = null;
            try
            {
                savedView = ed.GetCurrentView();

                Vector3d rem0, keep0, px0, py0;
                Point3d[] c0;
                BuildQuadPlane(A, hingeDir, n0, startTilt, spanU, spanV, endZ, isLeft,
                               out rem0, out keep0, out px0, out py0, out c0);
                Point3d center = trx * new Point3d(spanU / 2.0, spanV / 2.0, L / 2.0);
                double modelSize = Math.Max(Math.Max(spanU, spanV), Math.Min(L, 4.0 * Math.Max(spanU, spanV)));

                ViewTableRecord vt = ed.GetCurrentView();
                vt.PerspectiveEnabled = true;
                vt.ViewDirection = new Vector3d(
                    rem0.X + px0.X * 0.9 + py0.X * 0.45,
                    rem0.Y + px0.Y * 0.9 + py0.Y * 0.45,
                    rem0.Z + px0.Z * 0.9 + py0.Z * 0.45).GetNormal();
                vt.Target = center;
                FitWidth(vt, modelSize * 2.2);
                vt.CenterPoint = new Point2d(0.5, 0.5);
                ed.SetCurrentView(vt);
                ed.UpdateScreen();

                TiltJig jig = new TiltJig(trx, A, hingeDir, n0, spanU, spanV, endZ, isLeft, startTilt);
                PromptResult pr = ed.Drag(jig);
                if (pr.Status != PromptStatus.OK) return false;
                tilt = jig.Tilt;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                try
                {
                    if (savedView != null)
                    {
                        ed.SetCurrentView(savedView);
                        savedView.Dispose();
                    }
                    ed.UpdateScreen();
                    SafeRegen(ed);
                }
                catch { }
            }
        }

        /// <summary>
        /// 拖拽调倾角的 jig：鼠标到铰边的垂直分量在 (n0, hingeDir×n0) 里分解，
        /// 反解出的角度与 RotateAbout 的定义严格互逆（见 Core/QuadCutMath），所以
        /// 「光标指到哪，四边形的面就转到哪」。角度吸附到整度，避免 27.318° 这种脏数。
        /// </summary>
        sealed class TiltJig : DrawJig
        {
            readonly Matrix3d _trx, _invTrx;
            readonly Point3d _a;
            readonly Vector3d _hinge, _n0;
            readonly double _spanU, _spanV, _endZ;
            readonly bool _isLeft;
            Point3d[] _corners;
            Point3d _cursor;
            double _tilt = 30.0;

            public double Tilt { get { return _tilt; } }

            public TiltJig(Matrix3d trx, Point3d a, Vector3d hingeDir, Vector3d n0,
                           double spanU, double spanV, double endZ, bool isLeft, double startTilt)
            {
                _trx = trx;
                _invTrx = trx.Inverse();
                _a = a;
                _hinge = hingeDir;
                _n0 = n0;
                _spanU = spanU;
                _spanV = spanV;
                _endZ = endZ;
                _isLeft = isLeft;
                _tilt = startTilt;
                Rebuild();
            }

            void Rebuild()
            {
                Vector3d rem, keep, px, py;
                BuildQuadPlane(_a, _hinge, _n0, _tilt, _spanU, _spanV, _endZ, _isLeft,
                               out rem, out keep, out px, out py, out _corners);
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                JigPromptPointOptions o = new JigPromptPointOptions(
                    "\n拖动鼠标定倾角（当前 " + _tilt.ToString("0.#") + "°）—— 单击/回车确定，Esc 取消");
                o.UserInputControls = UserInputControls.Accept3dCoordinates
                                    | UserInputControls.NullResponseAccepted;
                PromptPointResult r = prompts.AcquirePoint(o);
                if (r.Status != PromptStatus.OK) return SamplerStatus.Cancel;

                Point3d lp = _invTrx * r.Value;
                double deg = QuadCutMath.TiltDegFromCursor(
                    new double[] { lp.X, lp.Y, lp.Z },
                    new double[] { _a.X, _a.Y, _a.Z },
                    new double[] { _hinge.X, _hinge.Y, _hinge.Z },
                    new double[] { _n0.X, _n0.Y, _n0.Z }, 0.5, 85.0);
                if (double.IsNaN(deg)) return SamplerStatus.NoChange;
                deg = QuadCutMath.SnapDeg(deg, 1.0);

                bool tiltMoved = Math.Abs(deg - _tilt) > 1e-9;
                bool cursorMoved = _cursor.DistanceTo(r.Value) > 1e-9;
                if (!tiltMoved && !cursorMoved) return SamplerStatus.NoChange;

                _cursor = r.Value;
                if (tiltMoved) { _tilt = deg; Rebuild(); }
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(WorldDraw wd)
            {
                if (_corners == null) return true;

                wd.SubEntityTraits.Color = 2;
                for (int i = 0; i < 4; i++)
                {
                    Point3d p0 = _trx * _corners[i];
                    Point3d p1 = _trx * _corners[(i + 1) % 4];
                    if (p0.DistanceTo(p1) > 1e-9) wd.Geometry.WorldLine(p0, p1);
                }

                // 铰边：画长一点，让用户看得出「绕谁转」
                Vector3d hv = _hinge.GetNormal();
                double hl = Math.Max(_spanU, _spanV) * 1.6;
                Point3d ha = _trx * (_a - hv * hl);
                Point3d hb = _trx * (_a + hv * hl);
                wd.SubEntityTraits.Color = 6;
                wd.Geometry.WorldLine(ha, hb);

                // 四边形面填充：光标指到哪，这块面就转到哪
                Point3d[] wp = new Point3d[4];
                for (int i = 0; i < 4; i++) wp[i] = _trx * _corners[i];
                FillScanlines(wp, 18, delegate (Point3d p0, Point3d p1)
                {
                    wd.SubEntityTraits.Color = 8;
                    wd.Geometry.WorldLine(p0, p1);
                });
                return true;
            }
        }

        /// <summary>
        /// 默认四边形：把剖面四角投到四边形平面上，取包围盒再放大一圈 ——
        /// 这样它一定盖住整个剖面（= 整端斜切）。
        /// </summary>
        static Point3d[] DefaultQuad(Point3d A, Vector3d keepN, Vector3d planeX, Vector3d planeY,
                                     double spanU, double spanV, double endZ, bool isLeft)
        {
            double[][] prof = new double[][] {
                new double[] { 0, 0, endZ }, new double[] { spanU, 0, endZ },
                new double[] { 0, spanV, endZ }, new double[] { spanU, spanV, endZ }
            };

            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            for (int i = 0; i < prof.Length; i++)
            {
                Point3d p = new Point3d(prof[i][0], prof[i][1], prof[i][2]);
                Vector3d w = p - A;
                double s = w.DotProduct(keepN);
                Point3d q = p - keepN * s;                 // 投到平面上
                double qx = (q - A).DotProduct(planeX);
                double qy = (q - A).DotProduct(planeY);
                if (qx < minX) minX = qx;
                if (qx > maxX) maxX = qx;
                if (qy < minY) minY = qy;
                if (qy > maxY) maxY = qy;
            }
            double pad = Math.Max(8.0, 0.15 * (spanU + spanV));
            minX -= pad; maxX += pad; minY -= pad; maxY += pad;
            if (maxX - minX < 1.0 || maxY - minY < 1.0)
            {
                minX = -pad; maxX = pad; minY = -pad; maxY = pad;
            }

            Point3d[] q4 = new Point3d[4];
            q4[0] = A + planeX * minX + planeY * minY;
            q4[1] = A + planeX * maxX + planeY * minY;
            q4[2] = A + planeX * maxX + planeY * maxY;
            q4[3] = A + planeX * minX + planeY * maxY;
            return q4;
        }

        static Vector3d RotateAbout(Vector3d v, Vector3d k, double rad)
        {
            Vector3d kn = k.GetNormal();
            double c = Math.Cos(rad), s = Math.Sin(rad);
            Vector3d cr = kn.CrossProduct(v);
            double dot = kn.DotProduct(v);
            return new Vector3d(
                v.X * c + cr.X * s + kn.X * dot * (1.0 - c),
                v.Y * c + cr.Y * s + kn.Y * dot * (1.0 - c),
                v.Z * c + cr.Z * s + kn.Z * dot * (1.0 - c));
        }

        /// <summary>按当前视口长宽比设 Width，并保持 Height 同步（否则视图会被拉变形）。</summary>
        static void FitWidth(ViewTableRecord vt, double width)
        {
            double aspect = 1.5;
            try
            {
                if (vt.Height > 1e-9) aspect = vt.Width / vt.Height;
            }
            catch { }
            if (aspect < 0.2 || aspect > 8.0) aspect = 1.5;
            if (width < 10.0) width = 10.0;
            vt.Width = width;
            vt.Height = width / aspect;
        }

        static void DrawQuadEdges(Editor ed, Matrix3d trx, Point3d[] q, int color)
        {
            for (int i = 0; i < 4; i++)
            {
                Point3d a = trx * q[i];
                Point3d b = trx * q[(i + 1) % 4];
                ed.DrawVector(a, b, color, false);
            }
        }

        /// <summary>
        /// 多边形填充（不是真实 Hatch，而是按扫描线画一组短线）：不用建实体、不污染图形，
        /// regen 即消失，效果上就是一块半透明的色块。三角形（点角点的过程）也能用。
        /// </summary>
        static void FillPoly(Editor ed, Matrix3d trx, Point3d[] q, int color, int lines)
        {
            FillScanlines(q, lines, delegate (Point3d w0, Point3d w1)
            {
                Point3d a = trx * w0, b = trx * w1;
                if (a.DistanceTo(b) > 1e-6) ed.DrawVector(a, b, color, false);
            });
        }

        /// <summary>扫描线填充的公共部分：调 draw(w0, w1) 画每一条填充线。</summary>
        static void FillScanlines(Point3d[] q, int lines, Action<Point3d, Point3d> draw)
        {
            try
            {
                int n = q.Length;
                if (n < 3) return;
                Vector3d ax = (q[1] - q[0]);
                if (ax.Length < 1e-9) return;
                ax = ax.GetNormal();
                Vector3d ay = (q[n - 1] - q[0]);
                if (ay.Length < 1e-9) return;
                ay = ay.GetNormal();

                double minB = double.MaxValue, maxB = double.MinValue;
                for (int i = 0; i < n; i++)
                {
                    double pb = (q[i] - q[0]).DotProduct(ay);
                    if (pb < minB) minB = pb;
                    if (pb > maxB) maxB = pb;
                }
                if (maxB - minB < 1e-9) return;

                List<double> hits = new List<double>();
                for (int i = 0; i <= lines; i++)
                {
                    double b = minB + (maxB - minB) * (double)i / (double)lines;
                    hits.Clear();
                    for (int k = 0; k < n; k++)
                    {
                        Point3d p0 = q[k], p1 = q[(k + 1) % n];
                        double b0 = (p0 - q[0]).DotProduct(ay);
                        double b1 = (p1 - q[0]).DotProduct(ay);
                        if (Math.Abs(b1 - b0) < 1e-12) continue;
                        double u = (b - b0) / (b1 - b0);
                        if (u < 0.0 || u > 1.0) continue;
                        double a0 = (p0 - q[0]).DotProduct(ax);
                        double a1 = (p1 - q[0]).DotProduct(ax);
                        hits.Add(a0 + u * (a1 - a0));
                    }
                    hits.Sort();
                    for (int k = 0; k + 1 < hits.Count; k += 2)
                    {
                        if (hits[k + 1] - hits[k] < 1e-9) continue;
                        draw(q[0] + ax * hits[k] + ay * b, q[0] + ax * hits[k + 1] + ay * b);
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// 点四个角的 jig：已点的角连成折线，≥3 点时按三角形填充；
        /// 光标与上一个角之间拉橡皮线。点在 UCS 平面上，内部换成世界坐标。
        /// </summary>
        sealed class QuadPickJig : DrawJig
        {
            readonly Point3d[] _pts = new Point3d[4];
            int _count;
            Matrix3d _ucs = Matrix3d.Identity;
            public Point3d Cursor;

            public void Set(Point3d[] all, int count, Matrix3d ucs)
            {
                for (int i = 0; i < 4; i++) _pts[i] = all[i];
                _count = count;
                _ucs = ucs;
                if (count > 0) Cursor = _pts[count - 1];
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                JigPromptPointOptions o = new JigPromptPointOptions(
                    "\n点第 " + (_count + 1) + " 个角（回车/Esc 取消）");
                o.UserInputControls = UserInputControls.Accept3dCoordinates
                                    | UserInputControls.NullResponseAccepted;
                if (_count > 0)
                {
                    o.UseBasePoint = true;
                    o.BasePoint = _pts[_count - 1];
                }
                PromptPointResult r = prompts.AcquirePoint(o);
                if (r.Status != PromptStatus.OK) return SamplerStatus.Cancel;
                Point3d w = _ucs * r.Value;
                if (w.DistanceTo(Cursor) < 1e-9) return SamplerStatus.NoChange;
                Cursor = w;
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(WorldDraw wd)
            {
                // 已经点出来的折线：黄色
                wd.SubEntityTraits.Color = 2;
                for (int i = 0; i + 1 < _count; i++)
                    if (_pts[i].DistanceTo(_pts[i + 1]) > 1e-9)
                        wd.Geometry.WorldLine(_pts[i], _pts[i + 1]);

                // ≥3 个角：把这块「窗口」填出来，用户能直接看到会削掉哪一块
                if (_count >= 3)
                {
                    Point3d[] poly = new Point3d[_count];
                    for (int i = 0; i < _count; i++) poly[i] = _pts[i];
                    FillScanlines(poly, 14, delegate (Point3d a, Point3d b)
                    {
                        wd.SubEntityTraits.Color = 8;
                        wd.Geometry.WorldLine(a, b);
                    });
                }

                // 橡皮线 + 光标十字：红色
                wd.SubEntityTraits.Color = 1;
                if (_count > 0 && _pts[_count - 1].DistanceTo(Cursor) > 1e-9)
                    wd.Geometry.WorldLine(_pts[_count - 1], Cursor);

                double s = 3.0;
                Vector3d cx = Vector3d.XAxis * s, cy = Vector3d.YAxis * s;
                wd.Geometry.WorldLine(Cursor - cx, Cursor + cx);
                wd.Geometry.WorldLine(Cursor - cy, Cursor + cy);
                return true;
            }
        }

        /// <summary>刷屏失败不该让整条命令挂掉。</summary>
        static void SafeRegen(Editor ed)
        {
            try { ed.Regen(); } catch { }
        }
    }
}
