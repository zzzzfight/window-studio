// WindowStudio 插件 · CAD 侧
// WS_CUT：中部切片（用户 2026-12-13 定的流程，第 3 版）
//
// 流程一步都不能少，也别自作主张加问题：
//   1. 选构件
//   2. 视图切透视图
//   3. 点两个点定铰边（捕捉 + 高亮）→ 二次确认
//   4. 显示玻璃填充风格的四边形切片；视图把铰边挪到正中；这之后只允许滚轮缩放和 Esc
//   5. 输入角度 → 切片实时预览 → 二次确认
//   6. 按这个切片把料从中切断，两段都保留
//
// 2026-12-13 第二版修正（用户原话：「我想用两点来确定铰边」「铰边 + 角度切掉，两端构件都保留」）：
// 铰边不再吸附剖面轮廓上现成的边，改成用户点两个点连出来；切在长度方向的哪儿、斜多少，
// 全由这两个点和角度决定，不再固定死在料长中点。
using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using WindowStudio.Core;

namespace WindowStudio.Cad
{
    static class SliceCutUi
    {
        /// <summary>切片预览用的颜色：青 = 切片，蓝 = 铰边。</summary>
        const int PaneColor = 4;
        const int HingeColor = 5;

        /// <summary>整条命令。取消返回 false（事务由调用方 Abort）。</summary>
        public static bool Run(Document doc, Database db, Editor ed, Transaction tr)
        {
            ed.WriteMessage("\n---------- WS_CUT · 中部切片（" + AssetCommands.VersionTag + "） ----------");
            ed.WriteMessage("\n点两个点定铰边 → 看玻璃切片 → 输角度 → 切断，两段都留着。");

            List<ObjectId> ids = MemberCommands.SelectMembers(ed, "选择要剖开的构件");
            if (ids == null) return false;
            if (ids.Count == 0) { ed.WriteMessage("\n没选中任何构件。"); return false; }

            List<MemberCommands.MemberJob> jobs = MemberCommands.Collect(tr, ids, ed);
            if (jobs.Count == 0) { ed.WriteMessage("\n选中的对象里没有构件。"); return false; }

            // ---- 1b. 切法（2026-12-13：第 2 种平面切法、第 3 种点定平面） ----
            int mode = AskCutMode(ed);
            if (mode == 1)
                ed.WriteMessage("\n平面切法：铰边定好后，视线会锁到「沿着铰边看」的方向，"
                              + "铰边变成屏幕上一个点，一条线从它那里摆出来，拖着转、点一下就是那一刀。");
            else if (mode == 2)
                ed.WriteMessage("\n点定平面：铰边定好后，视线同样锁到「沿着铰边看」的方向，"
                              + "然后在料里点一点，这一点和铰边就把切片平面定死了，点一下就是那一刀。");

            // ---- 2. 透视图 ----
            ViewState vs = ViewState.Capture(ed);
            object persp0 = null;
            try { persp0 = Application.GetSystemVariable("PERSPECTIVE"); } catch { }

            bool aborted = false;
            try
            {
                vs.ToPerspective(ed, true);
                ed.WriteMessage("\n已切到透视图（命令结束后会还原）。");

                int done = 0;
                for (int i = 0; i < jobs.Count; i++)
                {
                    if (jobs.Count > 1) ed.WriteMessage("\n[" + (i + 1) + "/" + jobs.Count + "]");
                    string err;
                    if (!CutOne(doc, db, ed, tr, jobs[i], mode, out err))
                    {
                        if (string.IsNullOrEmpty(err)) { aborted = true; break; }     // Esc = 整条命令取消
                        ed.WriteMessage("\n  · 这根跳过：" + err);
                        continue;
                    }
                    done++;
                }

                if (aborted)
                {
                    ed.WriteMessage("\n已取消（什么都没改）。\n");
                    return false;
                }
                if (done == 0)
                {
                    ed.WriteMessage("\n一根都没切成。\n");
                    return false;
                }

                ed.WriteMessage("\n切片完成：" + done + " 根剖成两段，两段都保留在图上。");
                ed.WriteMessage("\n  两段用的是独立块定义，可以随时 MOVE/ROTATE 摆开看剖面；"
                              + "\n  它们不再是参数化构件（WS_LENGTH 之类不会再改它们）。");
                return true;
            }
            finally
            {
                vs.Restore(ed);
                if (persp0 != null) { try { Application.SetSystemVariable("PERSPECTIVE", persp0); } catch { } }
                MemberCommands.SafeRegen(ed);
            }
        }

        /// <summary>
        /// 问切法。0 = 两点定铰边 + 输角度；1 = 平面切法（视线锁铰边、拖线定角）；
        /// 2 = 点定平面（视线锁铰边、点一点定面，用户 2026-12-13 说的"最简单那种"）。
        /// </summary>
        static int AskCutMode(Editor ed)
        {
            try
            {
                PromptKeywordOptions o = new PromptKeywordOptions(
                    "\n切法 [两点定铰边+输角度(S) / 平面切法：拖线定角(P) / 点定平面：点一点定面(T)]");
                o.AllowNone = true;
                o.Keywords.Add("S", "S", "输入角度（切片绕着铰边转）");
                o.Keywords.Add("P", "P", "平面切法（沿铰边看，拖线定角）");
                o.Keywords.Add("T", "T", "点定平面（沿铰边看，点一点定面）");
                PromptResult r = ed.GetKeywords(o);
                if (r.Status != PromptStatus.OK) return 0;
                string k = (r.StringResult ?? "").Trim().ToUpperInvariant();
                if (k == "P") return 1;
                if (k == "T") return 2;
                return 0;
            }
            catch (Exception) { return 0; }
        }

        /// <summary>切一根。返回 false 时：err 为空 = 用户 Esc（取消整条命令）；有字 = 这根切不了。</summary>
        static bool CutOne(Document doc, Database db, Editor ed, Transaction tr,
                           MemberCommands.MemberJob j, int mode, out string err)
        {
            err = "";
            MemberParams p = j.Params;
            double L = p.Length;

            if (L <= 1.0) { err = "料长 " + L.ToString("0.#") + " mm 太短，切不出两段。"; return false; }

            AssetDef a;
            string aerr;
            if (!MemberStore.TryLoadAsset(doc, p.AssetCode, out a, out aerr)) { err = aerr; return false; }
            if (a.SpanU <= 0 || a.SpanV <= 0) { err = "资产剖面尺寸异常（SpanU/SpanV ≤ 0）。"; return false; }

            Matrix3d trx;
            try { trx = j.Ref.BlockTransform; }
            catch { err = "取不到这根构件的坐标系（块参照的变换异常）。"; return false; }

            Matrix3d inv;
            try { inv = trx.Inverse(); }
            catch { err = "这根构件的坐标系不可逆（缩放为 0？）。"; return false; }

            Vector3d axisW;
            try { axisW = trx.CoordinateSystem3d.Zaxis.GetNormal(); }
            catch { axisW = Vector3d.ZAxis; }

            // ---- 3. 两点定铰边 ----
            Point3d w0, w1;
            if (!PickTwoPoints(ed, trx, L, out w0, out w1)) { err = ""; return false; }

            // 转成本地坐标（块定义里的几何都在本地坐标系里）
            Point3d pL = inv * w0;
            Point3d pL1 = inv * w1;
            double[] dL = SliceMath.DirBetween(
                new double[] { pL.X, pL.Y, pL.Z },
                new double[] { pL1.X, pL1.Y, pL1.Z });
            if (dL == null) { err = "两个点重合了，定不出铰边。"; return false; }

            // ---- 3b. 铰边沿料长方向落在哪儿：默认用点到的位置，可以一键挪到中点或输距离 ----
            for (int turn = 0; turn < 8; turn++)
            {
                MemberCommands.SafeRegen(ed);
                DrawHinge(ed, trx, pL, dL, a, L);
                ed.WriteMessage("\n铰边：过料长 z=" + pL.Z.ToString("0.#") + " mm（占 "
                              + (100.0 * pL.Z / L).ToString("0.#") + "%），方向 "
                              + (Math.Atan2(dL[1], dL[0]) * 180.0 / Math.PI).ToString("0.#") + "°");

                PromptKeywordOptions o = new PromptKeywordOptions(
                    "\n铰边就这样？[确认(C)/挪到料长中点(M)/按距起点(mm)定位(D)]");
                o.AllowNone = true;
                o.Keywords.Add("C", "C", "就这样");
                o.Keywords.Add("M", "M", "挪到料长中点");
                o.Keywords.Add("D", "D", "输入距起点的距离");
                PromptResult r = ed.GetKeywords(o);
                if (r.Status != PromptStatus.OK) { err = ""; return false; }

                string kw = (r.StringResult ?? "").Trim().ToUpperInvariant();
                if (kw == "M" || kw == "D")
                {
                    double target = L * 0.5;
                    if (kw == "D")
                    {
                        PromptDoubleOptions dopt = new PromptDoubleOptions(
                            "\n铰边要落在距起点多少毫米处（0 ~ " + L.ToString("0.#") + "）");
                        dopt.DefaultValue = L * 0.5;
                        dopt.UseDefaultValue = true;
                        PromptDoubleResult dt = ed.GetDouble(dopt);
                        if (dt.Status != PromptStatus.OK) { err = ""; return false; }
                        target = Math.Max(0.0, Math.Min(L, dt.Value));
                    }
                    double delta = target - pL.Z;
                    w0 = w0 + axisW * delta;
                    w1 = w1 + axisW * delta;
                    pL = inv * w0;
                    continue;
                }
                break;
            }

            double angle = 0.0;
            double[] nL = SliceMath.CutNormalFromHinge(dL, angle);
            bool confirmed = false;

            if (mode == 2)
            {
                // ---- 5T. 点定平面：视线锁到铰边上，在料里点一点，这一点和铰边定死切片 ----
                MemberCommands.SafeRegen(ed);
                if (!LockViewToHinge(ed, trx, pL, dL, a, L)) { err = ""; return false; }

                for (int turn = 0; turn < 8; turn++)
                {
                    Point3d qW;
                    if (!PickPlanePoint(ed, trx, pL, dL, a, L, out qW, out err)) return false;

                    Point3d qL = inv * qW;
                    double[] nT = SliceMath.PlaneNormalFromLine(
                        new double[] { pL.X, pL.Y, pL.Z }, dL,
                        new double[] { qL.X, qL.Y, qL.Z });
                    if (nT == null)
                    {
                        ed.WriteMessage("\n  · 这一点落在铰边上了，定不出平面，往料里再点一点。");
                        continue;
                    }
                    nL = nT;

                    MemberCommands.SafeRegen(ed);
                    DrawPane(ed, trx, pL, dL, nL, a, L);

                    double lo, hi;
                    if (!SliceMath.CrossesMaterial(
                            new double[] { pL.X, pL.Y, pL.Z }, nL, a.SpanU, a.SpanV, L, out lo, out hi))
                    {
                        ed.WriteMessage("\n  · 这一点定出来的切片整个落在料的外侧，切不到料，重新点。");
                        continue;
                    }

                    PromptKeywordOptions c = new PromptKeywordOptions(
                        "\n按这个切片把料从中切断（两段都保留）？[确认(C)/重新点(N)]");
                    c.AllowNone = true;
                    c.Keywords.Add("C", "C", "就这样切");
                    c.Keywords.Add("N", "N", "回去重新点");
                    PromptResult cr = ed.GetKeywords(c);
                    if (cr.Status != PromptStatus.OK) { err = ""; return false; }
                    if ((cr.StringResult ?? "").Trim().ToUpperInvariant() == "N") continue;
                    confirmed = true;
                    break;
                }
            }
            else if (mode == 1)
            {
                // ---- 5P. 平面切法：视线锁到铰边上，从铰点摆一条线拖角度 ----
                MemberCommands.SafeRegen(ed);
                if (!LockViewToHinge(ed, trx, pL, dL, a, L)) { err = ""; return false; }

                for (int turn = 0; turn < 8; turn++)
                {
                    if (!DragPlaneAngle(ed, trx, pL, dL, a, L, angle, out angle, out err)) return false;

                    MemberCommands.SafeRegen(ed);
                    nL = SliceMath.CutNormalFromHinge(dL, angle);
                    DrawPane(ed, trx, pL, dL, nL, a, L);

                    double lo, hi;
                    if (!SliceMath.CrossesMaterial(
                            new double[] { pL.X, pL.Y, pL.Z }, nL, a.SpanU, a.SpanV, L, out lo, out hi))
                    {
                        ed.WriteMessage("\n  · 这个角度切片整个落在料的外侧，切不到料，再拖一次。");
                        continue;
                    }

                    PromptKeywordOptions c = new PromptKeywordOptions(
                        "\n按 " + angle.ToString("0.#") + "° 把料从中切断（两段都保留）？[确认(C)/重拖(N)]");
                    c.AllowNone = true;
                    c.Keywords.Add("C", "C", "就这样切");
                    c.Keywords.Add("N", "N", "回去重新拖角度");
                    PromptResult cr = ed.GetKeywords(c);
                    if (cr.Status != PromptStatus.OK) { err = ""; return false; }
                    if ((cr.StringResult ?? "").Trim().ToUpperInvariant() == "N") continue;
                    confirmed = true;
                    break;
                }
            }
            else
            {
            // ---- 4. 把铰边挪到视角正中，摆出玻璃切片 ----
            Point3d hingeW = trx * new Point3d(pL.X, pL.Y, pL.Z);
            CenterViewOn(ed, hingeW);

            MemberCommands.SafeRegen(ed);
            DrawPane(ed, trx, pL, dL, nL, a, L);
            ed.WriteMessage("\n切片摆在铰边上了（青 = 切片，蓝 = 铰边）。"
                          + "\n现在只能滚轮缩放、Esc 取消 —— 角度用键盘输，别用鼠标转视图。");

            // ---- 5. 角度 + 二次确认 ----
            for (int turn = 0; turn < 12; turn++)
            {
                PromptDoubleOptions d = new PromptDoubleOptions(
                    "\n切片绕铰边转多少度（0 = 切片垂直于料轴，正负 = 往两头倒）");
                d.DefaultValue = angle;
                d.UseDefaultValue = true;
                d.AllowNone = true;
                PromptDoubleResult dr = ed.GetDouble(d);
                if (dr.Status != PromptStatus.OK) { err = ""; return false; }
                angle = dr.Value;

                MemberCommands.SafeRegen(ed);
                nL = SliceMath.CutNormalFromHinge(dL, angle);
                DrawPane(ed, trx, pL, dL, nL, a, L);

                // 切面没真正穿过料 → 当场说，别等布尔失败
                double lo, hi;
                if (!SliceMath.CrossesMaterial(
                        new double[] { pL.X, pL.Y, pL.Z }, nL, a.SpanU, a.SpanV, L, out lo, out hi))
                {
                    ed.WriteMessage("\n  · 这个角度切片整个落在料的外侧，切不到料，换个角度。");
                    continue;
                }

                PromptKeywordOptions c = new PromptKeywordOptions(
                    "\n按 " + angle.ToString("0.##") + "° 把料从中切断（两段都保留）？[确认(C)/改角度(N)]");
                c.AllowNone = true;
                c.Keywords.Add("C", "C", "就这样切");
                c.Keywords.Add("N", "N", "回去改角度");
                PromptResult cr = ed.GetKeywords(c);
                if (cr.Status != PromptStatus.OK) { err = ""; return false; }

                string kw = (cr.StringResult ?? "").Trim().ToUpperInvariant();
                if (kw == "N") continue;
                confirmed = true;
                break;
            }
            }

            if (!confirmed) { err = "角度一直没确认。"; return false; }

            // ---- 6. 切：两段都留 ----
            MemberCommands.SafeRegen(ed);
            Vector3d nLocV = new Vector3d(nL[0], nL[1], nL[2]);

            List<string> warns = new List<string>();
            ObjectId defA, defB;
            if (!MemberStore.BuildSplitDefinitions(db, tr, a, p, new Point3d(pL.X, pL.Y, pL.Z), nLocV, warns, out defA, out defB))
            {
                err = "这一刀没剖开（布尔失败）。" + (warns.Count > 0 ? " " + warns[0] : "");
                return false;
            }

            BlockTableRecord ms = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            InsertPiece(tr, ms, defA, j.Ref);
            InsertPiece(tr, ms, defB, j.Ref);

            // 原构件换成两段，旧的块定义没人用就顺手清掉。
            BlockReference br = (BlockReference)tr.GetObject(j.Id, OpenMode.ForWrite);
            string oldDefName = p.BlockName();
            br.Erase();

            string note;
            MemberStore.TryEraseIfUnused(db, tr, oldDefName, out note);

            ed.WriteMessage("\n  ✔ 已切成两段："
                          + (mode == 2 ? "切片由铰边 + 那个点确定" : angle.ToString("0.##") + "°")
                          + "，铰边在料长 z="
                          + pL.Z.ToString("0.#") + " mm（中点 " + (L * 0.5).ToString("0.#") + "）");
            for (int i = 0; i < warns.Count; i++)
                if (!string.IsNullOrEmpty(warns[i])) ed.WriteMessage("\n  · " + warns[i]);
            return true;
        }

        // ------------------------------------------------------------ 铰边

        /// <summary>
        /// 点两个点定铰边。第一个点给出位置，第二个点给它方向；两点都在当前视图的可视面上，
        /// 靠对象捕捉抓端点/中点，比在剖面里挑一条预先切好的边自由得多。
        /// 第一个点落定后，光标移动时会实时画一条预览线，免得点第二个点时不知道方向。
        /// </summary>
        /// <summary>
        /// 平面切法的视角：视线沿铰边看过去（正交投影），铰边塌成屏幕上一个点，
        /// 料的剖面摊在屏幕上 —— 用户原话「切视角到铰边垂直的平面位置」。
        /// </summary>
        static bool LockViewToHinge(Editor ed, Matrix3d trx, Point3d pL, double[] dL, AssetDef a, double L)
        {
            try
            {
                Vector3d dW = (trx * new Vector3d(dL[0], dL[1], dL[2])).GetNormal();
                Point3d hingeW = trx * new Point3d(pL.X, pL.Y, pL.Z);
                Point3d ctrW = trx * new Point3d(a.SpanU * 0.5, a.SpanV * 0.5, L * 0.5);
                double t = (ctrW - hingeW).DotProduct(dW);

                ViewTableRecord v = ed.GetCurrentView();
                v.ViewDirection = new Vector3d(-dW.X, -dW.Y, -dW.Z);
                v.Target = hingeW + dW * t;
                double span = Math.Sqrt(a.SpanU * a.SpanU + a.SpanV * a.SpanV + L * L);
                v.Height = Math.Max(span * 1.25, v.Height);
                try { Application.SetSystemVariable("PERSPECTIVE", 0); } catch { }
                ed.SetCurrentView(v);

                ed.WriteMessage("\n视线已经锁到铰边上（正交）：铰边就是屏幕上那个交叉点，料摊平在你面前。");
                return true;
            }
            catch (Exception ex)
            {
                ed.WriteMessage("\n切不了这个视角：" + ex.Message);
                return false;
            }
        }

        /// <summary>平面切法拖角度：从铰点摆一条线，拖到哪就是哪，点一下锁定。</summary>
        static bool DragPlaneAngle(Editor ed, Matrix3d trx, Point3d pL, double[] dL, AssetDef a, double L,
                                   double startDeg, out double lockedDeg, out string err)
        {
            lockedDeg = startDeg;
            err = null;
            Vector3d dLoc = new Vector3d(dL[0], dL[1], dL[2]);
            double[] n0 = SliceMath.CutNormalFromHinge(dL, 0.0);
            Vector3d nLoc = new Vector3d(n0[0], n0[1], n0[2]);

            PlaneAngleJig jig = new PlaneAngleJig(trx, pL, dLoc, nLoc, a, L, startDeg);
            PromptResult pr = ed.Drag(jig);
            if (pr.Status == PromptStatus.Cancel) { err = ""; return false; }
            lockedDeg = jig.Deg;
            return true;
        }

        /// <summary>平面切法的拖拽：屏幕上从铰点摆出来的那条线 + 料的轮廓（外包盒投影）。</summary>
        sealed class PlaneAngleJig : DrawJig
        {
            readonly Matrix3d _trx, _inv;
            readonly Point3d _pL;
            readonly Vector3d _dL, _n0;
            readonly double _spanU, _spanV, _L;
            readonly List<Point3d[]> _pane = new List<Point3d[]>();
            readonly List<Point3d[]> _sil = new List<Point3d[]>();
            readonly List<Point3d[]> _hinge = new List<Point3d[]>();
            double _deg;

            public double Deg { get { return _deg; } }

            public PlaneAngleJig(Matrix3d trx, Point3d pL, Vector3d dL, Vector3d n0,
                                 AssetDef a, double L, double startDeg)
            {
                _trx = trx;
                _inv = trx.Inverse();
                _pL = pL;
                _dL = dL;
                _n0 = n0;
                _spanU = a.SpanU;
                _spanV = a.SpanV;
                _L = L;
                _deg = startDeg;
                Build();
            }

            static double[] P(Point3d p)
            {
                return new double[] { p.X, p.Y, p.Z };
            }

            static double[] V(Vector3d v)
            {
                return new double[] { v.X, v.Y, v.Z };
            }

            Point3d W(double[] p)
            {
                return _trx * new Point3d(p[0], p[1], p[2]);
            }

            void Build()
            {
                _pane.Clear(); _sil.Clear(); _hinge.Clear();

                double[] p = P(_pL);
                double[] dl = V(_dL);
                double[] n0 = V(_n0);
                double[] n = SliceMath.CutNormalFromHinge(dl, _deg);

                // 切片本身（玻璃填充风格：边框 + 几道横线）
                double[] ctr = new double[] { _spanU * 0.5, _spanV * 0.5, _L * 0.5 };
                double[] c = SliceMath.ClosestOnLine(p, dl, ctr);
                double half = Math.Max(SliceMath.PaneHalfFor(p, dl, n, _spanU, _spanV, _L, 30), 160.0);
                double[][] q = SliceMath.PaneQuad(c, dl, n, half);
                for (int i = 0; i < 4; i++) _pane.Add(new Point3d[] { W(q[i]), W(q[(i + 1) % 4]) });

                double[] b = SliceMath.Normalize(SliceMath.Cross(n, SliceMath.Normalize(dl)));
                for (int i = 1; i < 6; i++)
                {
                    double t = -half + 2.0 * half * i / 6.0;
                    double[] s0 = new double[] { c[0] - dl[0] * half + b[0] * t,
                                                 c[1] - dl[1] * half + b[1] * t,
                                                 c[2] - dl[2] * half + b[2] * t };
                    double[] s1 = new double[] { c[0] + dl[0] * half + b[0] * t,
                                                 c[1] + dl[1] * half + b[1] * t,
                                                 c[2] + dl[2] * half + b[2] * t };
                    _pane.Add(new Point3d[] { W(s0), W(s1) });
                }

                // 铰边（穿过铰点、沿铰边方向）
                double diag = Math.Sqrt(_spanU * _spanU + _spanV * _spanV + _L * _L);
                double hl = diag * 0.75;
                _hinge.Add(new Point3d[] {
                    W(new double[] { p[0] - dl[0] * hl, p[1] - dl[1] * hl, p[2] - dl[2] * hl }),
                    W(new double[] { p[0] + dl[0] * hl, p[1] + dl[1] * hl, p[2] + dl[2] * hl }) });

                // 料在这个视角下的轮廓：外包盒 8 角投到 (n0, m) 平面取矩形
                double[] m = SliceMath.Normalize(SliceMath.Cross(dl, n0));
                double minX = double.MaxValue, maxX = double.MinValue;
                double minY = double.MaxValue, maxY = double.MinValue;
                for (int i = 0; i < 8; i++)
                {
                    double[] w = new double[] {
                        ((i & 1) == 0) ? 0 : _spanU,
                        ((i & 2) == 0) ? 0 : _spanV,
                        ((i & 4) == 0) ? 0 : _L };
                    double w0 = w[0] - p[0], w1 = w[1] - p[1], w2 = w[2] - p[2];
                    double x = w0 * n0[0] + w1 * n0[1] + w2 * n0[2];
                    double y = w0 * m[0] + w1 * m[1] + w2 * m[2];
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
                double pad = Math.Max((maxX - minX + maxY - minY) * 0.04, 6.0);
                minX -= pad; maxX += pad; minY -= pad; maxY += pad;
                double[][] rc = new double[4][];
                rc[0] = new double[] { minX, minY };
                rc[1] = new double[] { maxX, minY };
                rc[2] = new double[] { maxX, maxY };
                rc[3] = new double[] { minX, maxY };
                for (int i = 0; i < 4; i++)
                {
                    double[] a0 = rc[i];
                    double[] a1 = rc[(i + 1) % 4];
                    _sil.Add(new Point3d[] {
                        W(new double[] { p[0] + n0[0] * a0[0] + m[0] * a0[1],
                                         p[1] + n0[1] * a0[0] + m[1] * a0[1],
                                         p[2] + n0[2] * a0[0] + m[2] * a0[1] }),
                        W(new double[] { p[0] + n0[0] * a1[0] + m[0] * a1[1],
                                         p[1] + n0[1] * a1[0] + m[1] * a1[1],
                                         p[2] + n0[2] * a1[0] + m[2] * a1[1] }) });
                }
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                JigPromptPointOptions o = new JigPromptPointOptions(
                    "\n从铰点摆线定切线角度：当前 " + _deg.ToString("0.#") + "°（单击锁定，Esc 取消）");
                o.UserInputControls = UserInputControls.Accept3dCoordinates | UserInputControls.NullResponseAccepted;
                PromptPointResult r = prompts.AcquirePoint(o);
                if (r.Status != PromptStatus.OK) return SamplerStatus.Cancel;

                Point3d lp = _inv * r.Value;
                double deg = QuadCutMath.TiltDegFromCursor(
                    new double[] { lp.X, lp.Y, lp.Z },
                    new double[] { _pL.X, _pL.Y, _pL.Z },
                    new double[] { _dL.X, _dL.Y, _dL.Z },
                    new double[] { _n0.X, _n0.Y, _n0.Z }, 0.0, 89.0);
                if (double.IsNaN(deg) || double.IsInfinity(deg)) return SamplerStatus.NoChange;

                deg = QuadCutMath.SnapDeg(deg, 0.5);
                if (Math.Abs(deg - _deg) < 1e-9) return SamplerStatus.NoChange;
                _deg = deg;
                Build();
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(WorldDraw wd)
            {
                DrawList(wd, _pane, PaneColor);
                DrawList(wd, _sil, 8);
                DrawList(wd, _hinge, HingeColor);
                return true;
            }

            static void DrawList(WorldDraw wd, List<Point3d[]> lines, int color)
            {
                wd.SubEntityTraits.Color = (short)color;
                for (int i = 0; i < lines.Count; i++) wd.Geometry.WorldLine(lines[i][0], lines[i][1]);
            }
        }

        /// <summary>
        /// 点定平面：在锁定的视角里点一点，这一点和铰边把切片定死。
        /// 拖动的时候切片跟着走（预览就是那一刀），单击落定。
        /// </summary>
        static bool PickPlanePoint(Editor ed, Matrix3d trx, Point3d pL, double[] dL, AssetDef a, double L,
                                   out Point3d world, out string err)
        {
            world = Point3d.Origin;
            err = "";
            double[] n0 = SliceMath.CutNormalFromHinge(dL, 0.0);
            PlanePointJig jig = new PlanePointJig(trx, pL, new Vector3d(dL[0], dL[1], dL[2]),
                                                  new Vector3d(n0[0], n0[1], n0[2]), a, L);
            PromptResult pr = ed.Drag(jig);
            if (pr.Status != PromptStatus.OK || !jig.HasPoint) return false;
            world = jig.Point;
            return true;
        }

        /// <summary>点定平面的拖拽：铰边 + 料轮廓照旧，光标一动切片就跟着摆。</summary>
        sealed class PlanePointJig : DrawJig
        {
            readonly Matrix3d _trx, _inv;
            readonly Point3d _pL;
            readonly Vector3d _dL, _n0;
            readonly double _spanU, _spanV, _L;
            readonly List<Point3d[]> _pane = new List<Point3d[]>();
            readonly List<Point3d[]> _sil = new List<Point3d[]>();
            readonly List<Point3d[]> _hinge = new List<Point3d[]>();
            readonly List<Point3d[]> _rub = new List<Point3d[]>();
            Point3d _q;
            bool _has;

            public bool HasPoint { get { return _has; } }
            public Point3d Point { get { return _q; } }

            public PlanePointJig(Matrix3d trx, Point3d pL, Vector3d dL, Vector3d n0,
                                 AssetDef a, double L)
            {
                _trx = trx;
                _inv = trx.Inverse();
                _pL = pL;
                _dL = dL;
                _n0 = n0;
                _spanU = a.SpanU;
                _spanV = a.SpanV;
                _L = L;
                Build();
            }

            static double[] P(Point3d p)
            {
                return new double[] { p.X, p.Y, p.Z };
            }

            static double[] V(Vector3d v)
            {
                return new double[] { v.X, v.Y, v.Z };
            }

            Point3d W(double[] p)
            {
                return _trx * new Point3d(p[0], p[1], p[2]);
            }

            void Build()
            {
                _pane.Clear(); _sil.Clear(); _hinge.Clear(); _rub.Clear();

                double[] p = P(_pL);
                double[] dl = SliceMath.Normalize(V(_dL));
                double[] n0 = SliceMath.Normalize(V(_n0));

                // 铰边
                double diag = Math.Sqrt(_spanU * _spanU + _spanV * _spanV + _L * _L);
                double hl = diag * 0.75;
                _hinge.Add(new Point3d[] {
                    W(new double[] { p[0] - dl[0] * hl, p[1] - dl[1] * hl, p[2] - dl[2] * hl }),
                    W(new double[] { p[0] + dl[0] * hl, p[1] + dl[1] * hl, p[2] + dl[2] * hl }) });

                // 料在这个视角下的轮廓（同平面切法：外包盒 8 角投到 (n0, m) 平面取矩形）
                double[] m = SliceMath.Normalize(SliceMath.Cross(dl, n0));
                double minX = double.MaxValue, maxX = double.MinValue;
                double minY = double.MaxValue, maxY = double.MinValue;
                for (int i = 0; i < 8; i++)
                {
                    double[] w = new double[] {
                        ((i & 1) == 0) ? 0 : _spanU,
                        ((i & 2) == 0) ? 0 : _spanV,
                        ((i & 4) == 0) ? 0 : _L };
                    double w0 = w[0] - p[0], w1 = w[1] - p[1], w2 = w[2] - p[2];
                    double x = w0 * n0[0] + w1 * n0[1] + w2 * n0[2];
                    double y = w0 * m[0] + w1 * m[1] + w2 * m[2];
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
                double pad = Math.Max((maxX - minX + maxY - minY) * 0.04, 6.0);
                minX -= pad; maxX += pad; minY -= pad; maxY += pad;
                double[][] rc = new double[4][];
                rc[0] = new double[] { minX, minY };
                rc[1] = new double[] { maxX, minY };
                rc[2] = new double[] { maxX, maxY };
                rc[3] = new double[] { minX, maxY };
                for (int i = 0; i < 4; i++)
                {
                    double[] a0 = rc[i];
                    double[] a1 = rc[(i + 1) % 4];
                    _sil.Add(new Point3d[] {
                        W(new double[] { p[0] + n0[0] * a0[0] + m[0] * a0[1],
                                         p[1] + n0[1] * a0[0] + m[1] * a0[1],
                                         p[2] + n0[2] * a0[0] + m[2] * a0[1] }),
                        W(new double[] { p[0] + n0[0] * a1[0] + m[0] * a1[1],
                                         p[1] + n0[1] * a1[0] + m[1] * a1[1],
                                         p[2] + n0[2] * a1[0] + m[2] * a1[1] }) });
                }

                if (!_has) return;

                double[] n = SliceMath.PlaneNormalFromLine(p, dl, P(_q));
                if (n == null) return;                      // 光标正压在铰边上，先不画

                // 切片（玻璃填充风格）
                double[] ctr = new double[] { _spanU * 0.5, _spanV * 0.5, _L * 0.5 };
                double[] c = SliceMath.ClosestOnLine(p, dl, ctr);
                double half = Math.Max(SliceMath.PaneHalfFor(p, dl, n, _spanU, _spanV, _L, 30), 160.0);
                double[][] q = SliceMath.PaneQuad(c, dl, n, half);
                for (int i = 0; i < 4; i++) _pane.Add(new Point3d[] { W(q[i]), W(q[(i + 1) % 4]) });

                double[] b = SliceMath.Normalize(SliceMath.Cross(n, dl));
                for (int i = 1; i < 6; i++)
                {
                    double t = -half + 2.0 * half * i / 6.0;
                    double[] s0 = new double[] { c[0] - dl[0] * half + b[0] * t,
                                                 c[1] - dl[1] * half + b[1] * t,
                                                 c[2] - dl[2] * half + b[2] * t };
                    double[] s1 = new double[] { c[0] + dl[0] * half + b[0] * t,
                                                 c[1] + dl[1] * half + b[1] * t,
                                                 c[2] + dl[2] * half + b[2] * t };
                    _pane.Add(new Point3d[] { W(s0), W(s1) });
                }

                // 从铰点拉到光标的引导线
                _rub.Add(new Point3d[] { W(p), _q });
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                JigPromptPointOptions o = new JigPromptPointOptions(
                    "\n点一点定切片（这一点和铰边定死切面；单击落定，Esc 取消）");
                o.UserInputControls = UserInputControls.Accept3dCoordinates | UserInputControls.NullResponseAccepted;
                PromptPointResult r = prompts.AcquirePoint(o);
                if (r.Status != PromptStatus.OK) return SamplerStatus.Cancel;
                if (_has && r.Value.DistanceTo(_q) < 0.01) return SamplerStatus.NoChange;
                _q = r.Value;
                _has = true;
                Build();
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(WorldDraw wd)
            {
                DrawList(wd, _pane, PaneColor);
                DrawList(wd, _sil, 8);
                DrawList(wd, _hinge, HingeColor);
                DrawList(wd, _rub, 2);
                return true;
            }

            static void DrawList(WorldDraw wd, List<Point3d[]> lines, int color)
            {
                wd.SubEntityTraits.Color = (short)color;
                for (int i = 0; i < lines.Count; i++) wd.Geometry.WorldLine(lines[i][0], lines[i][1]);
            }
        }

        static bool PickTwoPoints(Editor ed, Matrix3d trx, double L, out Point3d w0, out Point3d w1)
        {
            w0 = Point3d.Origin;
            w1 = Point3d.Origin;

            PromptPointOptions o1 = new PromptPointOptions(
                "\n点铰边的起点（可捕捉端点/中点；回车取消）");
            o1.AllowNone = true;
            PromptPointResult r1 = ed.GetPoint(o1);
            if (r1.Status != PromptStatus.OK) return false;
            w0 = r1.Value;

            // 预览：第一个点 + 光标
            Point3d origin = w0;
            PromptPointOptions o2 = new PromptPointOptions("\n点铰边的终点（回车取消）");
            o2.UseBasePoint = true;
            o2.BasePoint = origin;
            o2.AllowNone = false;

            // DrawJig 不合适（两次点选要连续），用简单循环：拿点 → 画线 → 再问，直到确认。
            for (int attempt = 0; attempt < 6; attempt++)
            {
                PromptPointResult r2 = ed.GetPoint(o2);
                if (r2.Status != PromptStatus.OK) return false;

                double dist = origin.DistanceTo(r2.Value);
                if (dist < 1e-3)
                {
                    ed.WriteMessage("\n  · 跟起点重合了，重新点终点。");
                    continue;
                }

                MemberCommands.SafeRegen(ed);
                ed.DrawVector(origin, r2.Value, HingeColor, false);
                ed.WriteMessage("\n铰边长 " + dist.ToString("0.#") + " mm。");

                PromptKeywordOptions k = new PromptKeywordOptions("\n就用这条线当铰边？[确认(C)/重选终点(S)]");
                k.AllowNone = true;
                k.Keywords.Add("C", "C", "就这条");
                k.Keywords.Add("S", "S", "重新点终点");
                PromptResult kr = ed.GetKeywords(k);
                if (kr.Status != PromptStatus.OK) return false;

                if ((kr.StringResult ?? "").Trim().ToUpperInvariant() == "S") continue;

                w1 = r2.Value;
                return true;
            }
            return false;
        }

        /// <summary>把铰边画出来：蓝线，长度跟着料的外包盒走，保证看起来整根都串上了。</summary>
        static void DrawHinge(Editor ed, Matrix3d trx, Point3d pL, double[] dL, AssetDef a, double L)
        {
            double[] c = SliceMath.ClosestOnLine(
                new double[] { pL.X, pL.Y, pL.Z }, dL,
                new double[] { a.SpanU * 0.5, a.SpanV * 0.5, L * 0.5 });
            double half = SliceMath.PaneHalfFor(new double[] { pL.X, pL.Y, pL.Z }, dL,
                                                new double[] { 0, 0, 1 }, a.SpanU, a.SpanV, L, 20);

            Point3d cW = trx * new Point3d(c[0], c[1], c[2]);
            Point3d e0 = trx * new Point3d(c[0] - dL[0] * half, c[1] - dL[1] * half, c[2] - dL[2] * half);
            Point3d e1 = trx * new Point3d(c[0] + dL[0] * half, c[1] + dL[1] * half, c[2] + dL[2] * half);
            ed.DrawVector(e0, e1, HingeColor, false);
            ed.DrawVector(cW, cW + (e1 - cW).GetNormal() * 20.0, 1, false);
        }

        // ------------------------------------------------------------ 画切片

        /// <summary>
        /// 玻璃填充风格的四边形切片：青色外框 + 里面有平行的填充线 + 中间那条蓝的铰边。
        /// 不用实体/面片是因为临时图元只能画线；线密度给够，看上去就是一块玻璃。
        /// 整块切片都在切面上 —— 预览看到的，就是真正落刀的那张面。
        /// </summary>
        static void DrawPane(Editor ed, Matrix3d trx, Point3d pL, double[] dL, double[] nL, AssetDef a, double L)
        {
            double[] p = new double[] { pL.X, pL.Y, pL.Z };
            double[] aDir = SliceMath.Normalize(dL);

            double half = SliceMath.PaneHalfFor(p, aDir, nL, a.SpanU, a.SpanV, L, 30.0);
            double[] c = SliceMath.ClosestOnLine(p, aDir, new double[] { a.SpanU * 0.5, a.SpanV * 0.5, L * 0.5 });
            double[][] q = SliceMath.PaneQuad(c, aDir, nL, half);

            Point3d[] w = new Point3d[4];
            for (int i = 0; i < 4; i++) w[i] = trx * new Point3d(q[i][0], q[i][1], q[i][2]);

            // 外框
            for (int i = 0; i < 4; i++)
                ed.DrawVector(w[i], w[(i + 1) % 4], PaneColor, false);

            // 填充线（一片“玻璃”）：沿 b 方向切片，每条线贯穿整块
            double[] b = SliceMath.Cross(nL, aDir);
            int lines = 9;
            for (int i = 1; i < lines; i++)
            {
                double t = -half + 2.0 * half * i / lines;
                Point3d p0 = trx * new Point3d(
                    c[0] - aDir[0] * half + b[0] * t,
                    c[1] - aDir[1] * half + b[1] * t,
                    c[2] - aDir[2] * half + b[2] * t);
                Point3d p1 = trx * new Point3d(
                    c[0] + aDir[0] * half + b[0] * t,
                    c[1] + aDir[1] * half + b[1] * t,
                    c[2] + aDir[2] * half + b[2] * t);
                ed.DrawVector(p0, p1, PaneColor, false);
            }

            // 铰边：蓝，压在中间
            Point3d h0 = trx * new Point3d(c[0] - aDir[0] * half, c[1] - aDir[1] * half, c[2] - aDir[2] * half);
            Point3d h1 = trx * new Point3d(c[0] + aDir[0] * half, c[1] + aDir[1] * half, c[2] + aDir[2] * half);
            ed.DrawVector(h0, h1, HingeColor, false);
        }

        // ------------------------------------------------------------ 视图

        /// <summary>把某个世界点挪到视图正中（只动 Target，不改视线方向/高度）。</summary>
        static void CenterViewOn(Editor ed, Point3d wcs)
        {
            try
            {
                ViewTableRecord vt = ed.GetCurrentView();
                vt.Target = wcs;
                ed.SetCurrentView(vt);
                ed.UpdateScreen();
            }
            catch (Exception) { }
        }

        /// <summary>视图状态：进命令前记下来，退出时还原（用户没让我们改他的视图）。</summary>
        sealed class ViewState
        {
            ViewTableRecord _orig;

            public static ViewState Capture(Editor ed)
            {
                ViewState vs = new ViewState();
                try { vs._orig = ed.GetCurrentView(); }
                catch (Exception) { vs._orig = null; }
                return vs;
            }

            public void ToPerspective(Editor ed, bool on)
            {
                if (_orig == null) return;
                try
                {
                    ViewTableRecord vt = _orig;
                    vt.PerspectiveEnabled = on;
                    ed.SetCurrentView(vt);
                    ed.UpdateScreen();
                }
                catch (Exception) { }
            }

            public void Restore(Editor ed)
            {
                if (_orig == null) return;
                try
                {
                    ed.SetCurrentView(_orig);
                    ed.UpdateScreen();
                }
                catch (Exception) { }
            }
        }

        /// <summary>插一段料：位置/朝向/图层全部沿用原构件，只是换成那半段的定义。</summary>
        static void InsertPiece(Transaction tr, BlockTableRecord ms, ObjectId defId, BlockReference src)
        {
            BlockReference nb = new BlockReference(Point3d.Origin, defId);
            try { nb.BlockTransform = src.BlockTransform; }
            catch (Exception) { nb.Position = src.Position; }
            try { nb.Layer = src.Layer; } catch { }

            ms.AppendEntity(nb);
            tr.AddNewlyCreatedDBObject(nb, true);
        }
    }
}
