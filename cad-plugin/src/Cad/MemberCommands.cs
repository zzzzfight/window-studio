// WindowStudio 插件 · CAD 侧命令
// WS_LENGTH / WS_CUT / WS_INFO —— 改料长、加端部斜切、查构件参数。
//
// 这一层只负责「问用户」和「把结果写回图面」；几何怎么重算在 MemberStore 里，
// 参数怎么编码在 MemberModel 里。分开的理由：几何是最容易出错也最需要单独验证的部分，
// 不能让它和一批 Prompt 选项缠在一起。
//
// 三个命令共同的前提：构件是**块参照**，参数存在它的 XData 里。
// 所以这里凡是拿到一个不是块参照、或者 XData 读不出来的对象，都只提示、不猜。
using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using WindowStudio.Core;

namespace WindowStudio.Cad
{
    public class MemberCommands
    {
        // ------------------------------------------------------------------ WS_LENGTH

        [CommandMethod("WS_LENGTH")]
        public void WsLength()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            ed.WriteMessage("\n========== WS_LENGTH · 改料长 (" + AssetCommands.VersionTag + ") ==========");
            ed.WriteMessage("\n构件是按「资产剖面 + 料长 + 端部加工」重算出来的，所以改长度是"
                          + "重新生成几何，不是把实体拉长 —— 剖面里的空腔、壁厚、圆角一个都不会变形。");

            List<ObjectId> ids = SelectMembers(ed, "选择要改料长的构件（WS_ASSET 生成的块参照）");
            if (ids == null) return;
            if (ids.Count == 0) { ed.WriteMessage("\n没选中任何构件。\n"); return; }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                try
                {
                    List<MemberJob> jobs = Collect(tr, ids, ed);
                    if (jobs.Count == 0) { ed.WriteMessage("\n选中的对象里没有构件（块参照上没有 WS_ASSET 记下的参数）。\n"); return; }

                    // 一次问一个料长，套用到所有选中的构件上。
                    // 逐个问的话，20 根横料要点 20 次回车 —— 而实际装配时它们通常就是同一个长度。
                    double def = jobs[0].Params.Length;
                    double newLen;
                    AnchorMode anchor;
                    bool lod;
                    if (!AskLengthAndAnchor(ed, def, jobs[0].Params.Lod > 0, out newLen, out anchor, out lod))
                    { tr.Abort(); return; }
                    if (newLen <= 0) { ed.WriteMessage("\n料长必须为正，已取消。\n"); tr.Abort(); return; }

                    List<string> warns = new List<string>();
                    List<string> oldDefs = new List<string>();
                    int ok = 0, fail = 0;

                    for (int i = 0; i < jobs.Count; i++)
                    {
                        MemberJob j = jobs[i];
                        MemberParams p = j.Params.Clone();
                        p.Length = newLen;
                        // 档位跟着这次选择走（不是每根各记各的）：用户按 L 是想「这批构件都简化」。
                        p.Lod = lod ? 1 : 0;

                        string err;
                        if (Apply(tr, db, doc, j, p, anchor, warns, out err))
                        {
                            ok++;
                            oldDefs.Add(j.OldDefName);
                        }
                        else
                        {
                            fail++;
                            ed.WriteMessage("\n  [" + (i + 1) + "] 改失败：" + err);
                        }
                    }

                    CleanupOldDefinitions(tr, db, oldDefs, warns);

                    // 提示分两条走：一条是「这次做了什么」，一条是「顺手清理了什么」，
                    // 混在一起用户会以为清理也是他要求的。
                    for (int i = 0; i < warns.Count; i++)
                        if (warns[i] != null && warns[i].Length > 0) ed.WriteMessage("\n  · " + warns[i]);

                    ed.WriteMessage("\n改料长：" + ok + " 根成功" + (fail > 0 ? ("，" + fail + " 根失败") : "") + "。");
                    tr.Commit();
                    // 重生成放在提交之后：提交前的图面状态还没落定，先 Regen 可能画出中间态。
                    Regen(doc);
                }
                catch (System.Exception ex)
                {
                    try { tr.Abort(); } catch { }
                    ed.WriteMessage("\n改料长出错了，已撤销：" + ex.Message + "\n");
                }
                finally
                {
                    /* transaction 已 Commit/Abort */
                }
            }
            ed.WriteMessage("\n");
        }

        // ------------------------------------------------------------------ WS_CUT

        // 2026-12-13 第三版：切法整个换掉 —— 不再切端头，改成「从中间剖开、两段都留下」。
        // 完整流程（选构件 → 透视图 → 铰边 → 玻璃切片 → 角度 → 切断）都在 SliceCutUi 里，
        // 这里只留一个入口，别在这层再写几何。
        [CommandMethod("WS_CUT")]
        public void WsCut()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                try
                {
                    if (!SliceCutUi.Run(doc, db, ed, tr))
                    {
                        try { tr.Abort(); } catch { }
                        ed.WriteMessage("\n");
                        return;
                    }
                    tr.Commit();
                    Regen(doc);
                }
                catch (System.Exception ex)
                {
                    try { tr.Abort(); } catch { }
                    ed.WriteMessage("\n切片出错了，已撤销：" + ex.Message + "\n");
                }
            }
            ed.WriteMessage("\n");
        }
        // ------------------------------------------------------------------ WS_INFO

        [CommandMethod("WS_INFO")]
        public void WsInfo()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            List<ObjectId> ids = SelectMembers(ed, "选择要查看的构件");
            if (ids == null) return;
            if (ids.Count == 0) { ed.WriteMessage("\n没选中任何构件。\n"); return; }

            ed.WriteMessage("\n========== WS_INFO · 构件参数 (" + AssetCommands.VersionTag + ") ==========");
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                int shown = 0;
                for (int i = 0; i < ids.Count; i++)
                {
                    Entity ent = tr.GetObject(ids[i], OpenMode.ForRead) as Entity;
                    MemberParams p = MemberStore.Read(ent);
                    if (p == null)
                    {
                        ed.WriteMessage("\n  [" + (i + 1) + "] 不是构件（没有 WS_ASSET 记下的参数）。");
                        continue;
                    }
                    shown++;

                    string defName = p.BlockName();
                    int solidCount;
                    int code = MemberStore.DefinitionSolidCount(db, tr, defName, out solidCount);

                    ed.WriteMessage("\n  [" + (i + 1) + "] " + p.Describe());
                    ed.WriteMessage("\n       块定义：" + defName
                                  + (code < 0 ? "（定义已被删除！实体是空的）"
                                              : ("（内含实体 " + solidCount + " 个）")));
                    AssetDef a;
                    string err;
                    if (MemberStore.TryLoadAsset(doc, p.AssetCode, out a, out err))
                    {
                        ed.WriteMessage("\n       资产：" + (a.Name.Length > 0 ? a.Name : a.Code)
                                      + " · 剖面 " + Report.Fmt(a.SpanU, 1) + "×" + Report.Fmt(a.SpanV, 1)
                                      + " mm · 部件 " + a.Parts.Count + " 个");
                    }
                    else
                    {
                        ed.WriteMessage("\n       ⚠ " + err);
                    }
                }
                ed.WriteMessage("\n共 " + shown + " 个构件。\n");
            }
        }

        // ------------------------------------------------------------------ WS_ROTATE

        /// <summary>
        /// 一根待转构件：转轴、轴心、角度。
        /// 角度单独存（而不是共用一个变量），是因为「点目标点定角度」时每根构件的角不一样，
        /// 预览和真正转都只能按各自的角来。
        /// </summary>
        sealed class RotItem
        {
            public BlockReference Br;
            public Vector3d Axis;
            public Point3d Pivot;
            public double Angle;
        }

        [CommandMethod("WS_ROTATE")]
        public void WsRotate()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            ed.WriteMessage("\n========== WS_ROTATE · 绕自身轴 / 铰边 / 世界轴旋转 (" + AssetCommands.VersionTag + ") ==========");
            ed.WriteMessage("\n绕一条任意直线转（墙边、铰链线）：选轴时按 A —— 点两下选铰边，再给角度"
                          + "（或按 P 点一个目标点让程序算），看完红色预览确认了才转。");

            try
            {
                List<ObjectId> ids = SelectMembers(ed, "选择要旋转的构件（块参照）");
                if (ids == null) return;
                if (ids.Count == 0) { ed.WriteMessage("\n没选中任何构件。\n"); return; }

                int axisKind, pivotKind, worldAxis;
                double angle;
                bool angleByPoint;
                Point3d axisP1, axisP2, pivotPt, targetPt;
                if (!AskRotate(ed, out axisKind, out pivotKind, out angle,
                               out axisP1, out axisP2, out pivotPt, out worldAxis,
                               out angleByPoint, out targetPt)) return;
                if (!angleByPoint && Math.Abs(angle) < 1e-9) { ed.WriteMessage("\n角度为 0，什么都没改。\n"); return; }

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    int ok = 0, fail = 0;
                    // 先算好「每根怎么转」，再决定是预览后确认（铰边档）还是直接转（自身轴/世界轴）。
                    // 分成"算"和"动"两步，是因为预览那一步要拿同一批矩阵去画替身；
                    // 如果边算边转，就没有"还没动"的状态可预览了。
                    List<RotItem> plan = new List<RotItem>();
                    for (int i = 0; i < ids.Count; i++)
                    {
                        try
                        {
                            BlockReference br = tr.GetObject(ids[i], OpenMode.ForWrite) as BlockReference;
                            if (br == null) { ed.WriteMessage("\n  [" + (i + 1) + "] 不是块参照，已跳过。"); fail++; continue; }

                            MemberParams p = MemberStore.Read(br);
                            if (p == null) { ed.WriteMessage("\n  [" + (i + 1) + "] 不是构件（没有参数），已跳过。"); fail++; continue; }

                            // ---- 转轴 ----
                            // 0/1/2 = 构件自身的 X/Y/Z 三根轴：X/Y 是剖面的 u/v，Z 是料长方向。
                            // 用 BlockTransform 而不是 Normal：Normal 只给出「块平面法向」，
                            // 滚转角会让它与真实料长方向差一个角度。
                            // 3 = 用户点的两个世界点定的一条空间直线，方向 P1→P2、轴心就是这条线。
                            //     这是「任意旋转」真正缺的那一档：只给自身三轴时，绕墙边、绕铰链线、
                            //     绕图里画好的任意一条线转全都做不了。Matrix3d.Rotation 本来就吃
                            //     「单位向量 + 线上一点」，所以缺的只是把这根线问出来。
                            // 4 = 世界轴：过基点（默认起点端）、平行于世界 X/Y/Z 的直线，方向不随构件转。
                            CoordinateSystem3d cs = br.BlockTransform.CoordinateSystem3d;
                            Vector3d axisW;
                            if (axisKind == 3)
                            {
                                // AskRotate 已经挡住了重合点，这里再兜一次：退化轴宁可不转这一根，
                                // 也不能让 GetNormal() 抛出去，把整批构件的循环断在中间。
                                Vector3d dir = axisP2 - axisP1;
                                if (dir.Length < 1e-6)
                                {
                                    ed.WriteMessage("\n  [" + (i + 1) + "] 轴线两点重合，已跳过。");
                                    fail++;
                                    continue;
                                }
                                axisW = dir.GetNormal();
                            }
                            else if (axisKind == 4)
                            {
                                // 世界轴：Vector3d.XAxis/YAxis/ZAxis 就是世界坐标，不受 UCS 影响。
                                // 别改成 br.BlockTransform 里的轴 —— 那又回到构件自身轴了。
                                axisW = (worldAxis == 0) ? Vector3d.XAxis
                                      : (worldAxis == 1 ? Vector3d.YAxis : Vector3d.ZAxis);
                            }
                            else
                            {
                                axisW = (axisKind == 0) ? cs.Xaxis : (axisKind == 1 ? cs.Yaxis : cs.Zaxis);
                                try { axisW = axisW.GetNormal(); } catch { axisW = Vector3d.ZAxis; }
                            }

                            // ---- 轴心 ----
                            // 0/1/2 = 沿**料长方向**取：起点端 / 中点 / 末端。
                            // 摆门窗扇时基准点就是铰链所在的角，所以这个选择比角度本身还重要。
                            // 3 = 用户拾取的那一个世界点；多选时所有构件共用它（要各转各的角，
                            //     就分几次选）。原来只能选三个"料上的点"，绕窗框角点转根本做不到。
                            // 4 = 任意轴专用：轴心就是用户点出来的那条线（取 axisP1 当线上一点）。
                            Point3d pivot;
                            if (pivotKind == 3)
                            {
                                pivot = pivotPt;
                            }
                            else if (pivotKind == 4)
                            {
                                // 少这一支的话，方向对了、位置却偏：构件会绕一根**平行**于
                                // 用户点的墙边、但过自己起点的轴转 —— 看起来在动，却永远对不上
                                // 那条线，而且越转越远。这是"看起来能用"的错里最难查的一种。
                                pivot = axisP1;
                            }
                            else
                            {
                                double along = (pivotKind == 1) ? p.Length * 0.5 : (pivotKind == 2 ? p.Length : 0.0);
                                Point3d origin = cs.Origin;
                                Vector3d axisZ = cs.Zaxis;
                                try { axisZ = axisZ.GetNormal(); } catch { axisZ = Vector3d.ZAxis; }
                                pivot = new Point3d(
                                    origin.X + axisZ.X * along,
                                    origin.Y + axisZ.Y * along,
                                    origin.Z + axisZ.Z * along);
                            }

                            double useAngle = angle;
                            if (angleByPoint)
                            {
                                // 点目标点这条路线：逐根算「把起点相对轴心的方向，转到目标点方向」的角。
                                // 为什么逐根算：多选时每根起点位置不同，同一个目标点对它们意味着不同的转角；
                                // 共用一个角会转成一排散开的构件，看起来像"没绕在一条铰边上"。
                                Vector3d v = cs.Origin - pivot;
                                Vector3d t = targetPt - pivot;
                                v = v - axisW * v.DotProduct(axisW);
                                t = t - axisW * t.DotProduct(axisW);
                                if (v.Length < 1e-6 || t.Length < 1e-6)
                                {
                                    ed.WriteMessage("\n  [" + (i + 1) + "] 目标点和轴心落在轴线上，角度算不出来，已跳过。");
                                    fail++;
                                    continue;
                                }
                                useAngle = Math.Atan2(axisW.DotProduct(v.CrossProduct(t)), v.DotProduct(t))
                                         * 180.0 / Math.PI;
                            }

                            plan.Add(new RotItem { Br = br, Axis = axisW, Pivot = pivot, Angle = useAngle });
                        }
                        catch (System.Exception ex)
                        {
                            fail++;
                            ed.WriteMessage("\n  [" + (i + 1) + "] 旋转失败：" + ex.Message);
                        }
                    }

                    // ---- 预览 + 二次确认（所有档都走）----
                    // 早先只给铰边档加预览，理由是"自身轴转错一眼可见"。实测下来这个理由不成立：
                    // 用户真正要确认的是"转过去之后停在哪"，不管绕哪根轴，看一眼红色替身都比
                    // 事后 Ctrl+Z 省事；统一成一条流程，提示也一致，不会再有"这档怎么没预览"的疑问。
                    if (plan.Count > 0)
                    {
                        while (true)
                        {
                            List<BlockReference> ghosts = new List<BlockReference>();
                            try
                            {
                                for (int i = 0; i < plan.Count; i++)
                                {
                                    BlockReference g = (BlockReference)plan[i].Br.Clone();
                                    g.TransformBy(Matrix3d.Rotation(plan[i].Angle * Math.PI / 180.0,
                                                                    plan[i].Axis, plan[i].Pivot));
                                    g.ColorIndex = 1;      // 红：转过去的替身，和本体区分开
                                    space.AppendEntity(g);
                                    tr.AddNewlyCreatedDBObject(g, true);
                                    ghosts.Add(g);
                                }
                                // 关键一行：让 CAD 立刻把"还没提交的替身"画出来。
                                // 替身是在这个事务里 AppendEntity 的，而事务提交前图形系统默认不刷新 ——
                                // 不主动 QueueForGraphicsFlush，用户看到的永远是"没有预览"：等 GetKeywords
                                // 拿完答复、走到 finally 把替身擦掉，事务再提交，红色替身一次都没上过屏。
                                // 这正是"命令行流程对、就是看不见东西"的根因。
                                try { db.TransactionManager.QueueForGraphicsFlush(); } catch { }
                                try { ed.UpdateScreen(); } catch { }
                                ed.WriteMessage("\n红色 = 转过去的样子；构件本体还没动（回车 = 确认）。");
                                PromptKeywordOptions q = new PromptKeywordOptions(
                                    "\n就这样转吗? [Y=是(默认,回车即转)/N=否(重新给角度或目标点)]");
                                q.AllowNone = true;
                                q.Keywords.Add("Y", "Y", "确认，就按预览转过去");
                                q.Keywords.Add("N", "N", "不转，重新给角度或目标点");
                                PromptResult rq = ed.GetKeywords(q);
                                if (rq.Status == PromptStatus.Cancel) return;   // 事务不提交，替身随事务一起消失
                                string kq = (rq.StringResult ?? "").Trim().ToUpperInvariant();
                                if (kq == "N")
                                {
                                    if (!AskRotateAngle(ed, out angle, out angleByPoint, out targetPt)) return;
                                    RecomputePlanAngles(plan, angle, angleByPoint, targetPt);
                                    continue;               // finally 里擦替身，然后重新画一轮
                                }
                                break;
                            }
                            finally
                            {
                                for (int i = 0; i < ghosts.Count; i++)
                                {
                                    try { if (!ghosts[i].ObjectId.IsNull) ghosts[i].Erase(); } catch { }
                                }
                                // 擦掉后也要刷一次，否则按 N 重来时会看到上一轮的红色残留
                                try { db.TransactionManager.QueueForGraphicsFlush(); } catch { }
                                try { ed.UpdateScreen(); } catch { }
                            }
                        }
                    }

                    for (int i = 0; i < plan.Count; i++)
                    {
                        try
                        {
                            plan[i].Br.TransformBy(Matrix3d.Rotation(plan[i].Angle * Math.PI / 180.0,
                                                                     plan[i].Axis, plan[i].Pivot));
                            ok++;

                            // 把实际轴和角度打出来：用户拿它和"我以为我转的是这根"对账，
                            // 对不上当场就能看出来，不用回滚去猜。
                            if (axisKind == 3)
                            {
                                ed.WriteMessage("\n  [" + (i + 1) + "] 绕铰边 ("
                                    + Report.Fmt(axisP1.X, 1) + ", " + Report.Fmt(axisP1.Y, 1) + ", " + Report.Fmt(axisP1.Z, 1)
                                    + ")→(" + Report.Fmt(axisP2.X, 1) + ", " + Report.Fmt(axisP2.Y, 1) + ", "
                                    + Report.Fmt(axisP2.Z, 1) + ") 旋转 " + Report.Fmt(plan[i].Angle, 3) + "°");
                            }
                            if (axisKind == 4)
                            {
                                string wn = (worldAxis == 0) ? "X" : (worldAxis == 1 ? "Y" : "Z");
                                ed.WriteMessage("\n  [" + (i + 1) + "] 绕世界 " + wn + " 轴、过"
                                    + (pivotKind == 0 ? "起点" : "点") + " ("
                                    + Report.Fmt(plan[i].Pivot.X, 1) + ", " + Report.Fmt(plan[i].Pivot.Y, 1) + ", "
                                    + Report.Fmt(plan[i].Pivot.Z, 1) + ") 旋转 " + Report.Fmt(plan[i].Angle, 3) + "°");
                            }
                        }
                        catch (System.Exception ex)
                        {
                            fail++;
                            ed.WriteMessage("\n  [" + (i + 1) + "] 旋转失败：" + ex.Message);
                        }
                    }

                    tr.Commit();
                    Regen(doc);

                    ed.WriteMessage("\n旋转：" + ok + " 根成功" + (fail > 0 ? ("，" + fail + " 根跳过/失败") : "") + "。");
                    ed.WriteMessage("\n（只改了朝向，参数和剖面都没动 —— WS_LENGTH / WS_CUT 照常可用；"
                                  + "绕任意轴转出去也一样，几何是按块定义局部坐标重算的。）");
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nWS_ROTATE 出错：" + ex.Message + "\n");
            }
            ed.WriteMessage("\n");
        }

        // ------------------------------------------------------------------ WS_COPY

        /// <summary>
        /// 整体复制构件：选构件 → 点基点（默认点选，建议拿角点）→ 点目标点，可连续点，回车结束。
        ///
        /// 原生 COPY 其实也能复制块参照，但它对「构件」不做任何校验：复制出来的是不是构件、
        /// 参数跟没跟过去，用户只能事后再敲 WS_INFO 才看得出来。这里把两件事补齐：
        ///   ① 复制完当场说清楚复制了几处、几个；一次都没复制就回车必须明说，不能静默退出。
        ///   ② 参数（XData）显式跟着走 —— 复制品不能 WS_LENGTH / WS_CUT 的话，
        ///      等于复制了一堆"看着像构件的死块"，比复制不出来更坑。
        /// </summary>
        [CommandMethod("WS_COPY")]
        public void WsCopy()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            ed.WriteMessage("\n========== WS_COPY · 整体复制构件 (" + AssetCommands.VersionTag + ") ==========");
            ed.WriteMessage("\n跟 COPY 一样：选构件 → 点基点 → 点目标点。基点默认点选（建议拿构件上的角点）；"
                          + "也可以按 S/C/E 用构件自己的起点/中点/末端整根平移。");
            ed.WriteMessage("\n复制出来的构件参数、剖面、刀口都跟着走，改其中一个不影响另一个。");

            try
            {
                List<ObjectId> ids = SelectMembers(ed, "选择要复制的构件（块参照）");
                if (ids == null) return;
                if (ids.Count == 0) { ed.WriteMessage("\n没选中任何构件。\n"); return; }

                // ---- 基点 ----
                // 0/1/2 沿料轴取（每根构件各自算）；3 = 用户点选的那个世界点。
                // 默认（直接点图）就是 3：复制过去通常拿构件上的一个角点当基准，
                // 先让用户点准它，比先猜"起点在哪"直观。
                int baseKind;
                Point3d basePick = Point3d.Origin;
                PromptPointOptions pbo = new PromptPointOptions(
                    "\n复制基点 [S=起点端/C=中点/E=末端]（直接在图上点一点 = 拿那个点当基点）");
                pbo.Keywords.Add("S", "S", "起点端");
                pbo.Keywords.Add("C", "C", "中点");
                pbo.Keywords.Add("E", "E", "末端");
                PromptPointResult rp = ed.GetPoint(pbo);
                if (rp.Status != PromptStatus.OK) { ed.WriteMessage("\n已取消。\n"); return; }
                string kw = (rp.StringResult ?? "").Trim().ToUpperInvariant();
                if (kw == "S") baseKind = 0;
                else if (kw == "C") baseKind = 1;
                else if (kw == "E") baseKind = 2;
                else { baseKind = 3; basePick = rp.Value; }

                int placements = 0, made = 0, fail = 0;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    // 连续复制：同一个基点，点一次生成一处，回车结束。
                    while (true)
                    {
                        PromptPointResult rd = ed.GetPoint("\n复制到（回车结束）: ");
                        if (rd.Status != PromptStatus.OK) break;
                        Point3d dest = rd.Value;
                        placements++;

                        for (int i = 0; i < ids.Count; i++)
                        {
                            BlockReference copy = null;
                            try
                            {
                                BlockReference br = tr.GetObject(ids[i], OpenMode.ForRead) as BlockReference;
                                if (br == null) { fail++; continue; }

                                // 不是构件就别复制 —— 复制一个普通块出去，用户会以为自己复制的是构件。
                                MemberParams p = MemberStore.Read(br);
                                if (p == null) { fail++; continue; }

                                // 基点：S/C/E 用这根构件自己的料轴位置，所以多选时是
                                // 「每根各自把那个点放到目标点」，也就是整根平移复制。
                                Point3d bp;
                                if (baseKind == 3)
                                {
                                    bp = basePick;
                                }
                                else
                                {
                                    CoordinateSystem3d cs = br.BlockTransform.CoordinateSystem3d;
                                    double along = (baseKind == 1) ? p.Length * 0.5 : (baseKind == 2 ? p.Length : 0.0);
                                    Vector3d az = cs.Zaxis;
                                    try { az = az.GetNormal(); } catch { az = Vector3d.ZAxis; }
                                    bp = new Point3d(cs.Origin.X + az.X * along,
                                                     cs.Origin.Y + az.Y * along,
                                                     cs.Origin.Z + az.Z * along);
                                }

                                // 克隆块参照：块定义是共用的（几何不复制一份，省图纸体积），
                                // XData 通常也会跟着克隆。但这里不赌 —— 见下面的显式 Write。
                                copy = br.Clone() as BlockReference;
                                if (copy == null) { fail++; continue; }

                                copy.TransformBy(Matrix3d.Displacement(dest - bp));

                                BlockTableRecord space = tr.GetObject(br.OwnerId, OpenMode.ForWrite) as BlockTableRecord;
                                if (space == null) { copy.Dispose(); copy = null; fail++; continue; }
                                space.AppendEntity(copy);
                                tr.AddNewlyCreatedDBObject(copy, true);

                                // 显式再写一遍参数：WS_INFO / WS_LENGTH / WS_CUT 全靠这份 XData
                                // 认构件。万一哪天克隆的语义变了（换 DeepClone、或有人改了 Read），
                                // 复制品至少还是构件，不会退化成"看着像的普通块"。
                                MemberStore.Write(copy, p, db, tr);
                                made++;
                            }
                            catch (System.Exception ex)
                            {
                                fail++;
                                // 写参数失败时把半成品删掉：留在图上就是一个不能用的块，比没有更糟。
                                if (copy != null)
                                {
                                    try { copy.Erase(); } catch { }
                                    try { copy.Dispose(); } catch { }
                                }
                                ed.WriteMessage("\n  [" + (i + 1) + "] 复制失败：" + ex.Message);
                            }
                        }
                    }

                    // 一次都没复制就回车：必须明说。静默退出会让人以为复制成功了，
                    // 而且图纸上确实什么都没多出来，回头很难查是不是命令没生效。
                    if (made == 0)
                    {
                        tr.Commit();
                        ed.WriteMessage("\n没有复制任何构件（" + (placements > 0 ? "选中的对象里有不是构件的" : "没给复制点") + "）。\n");
                        return;
                    }

                    tr.Commit();
                    Regen(doc);

                    ed.WriteMessage("\n复制：" + placements + " 处 × " + ids.Count + " 根 = " + made + " 个构件"
                                  + (fail > 0 ? ("，" + fail + " 个跳过/失败") : "") + "。");
                    ed.WriteMessage("\n（复制品带着参数走：选中它敲 WS_INFO / WS_LENGTH / WS_CUT 都认，"
                                  + "改一个不影响另一个。）");
                    ed.WriteMessage("\n");
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nWS_COPY 出错：" + ex.Message + "\n");
            }
        }

        // ------------------------------------------------------------------ 内部

        internal sealed class MemberJob
        {
            public ObjectId Id;
            public BlockReference Ref;
            public MemberParams Params;
            public string OldDefName;
        }

        /// <summary>选块参照。返回 null = 用户取消；返回空表 = 选中了但是没有可用的。</summary>
        internal static List<ObjectId> SelectMembers(Editor ed, string message)
        {
            try
            {
                PromptSelectionOptions pso = new PromptSelectionOptions();
                pso.MessageForAdding = "\n" + message;

                TypedValue[] filter = new TypedValue[] {
                    new TypedValue((int)DxfCode.Start, "INSERT")
                };
                PromptSelectionResult r = ed.GetSelection(pso, new SelectionFilter(filter));
                if (r.Status == PromptStatus.Cancel) { ed.WriteMessage("\n已取消。\n"); return null; }
                if (r.Status != PromptStatus.OK || r.Value == null) { ed.WriteMessage("\n没有选中。\n"); return null; }

                List<ObjectId> ids = new List<ObjectId>();
                ObjectId[] arr = r.Value.GetObjectIds();
                for (int i = 0; i < arr.Length; i++) ids.Add(arr[i]);
                return ids;
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\n选择出错：" + ex.Message + "\n");
                return null;
            }
        }

        /// <summary>把选中的 id 解析成构件任务；不是构件的当场说明原因并跳过。</summary>
        internal static List<MemberJob> Collect(Transaction tr, List<ObjectId> ids, Editor ed)
        {
            List<MemberJob> jobs = new List<MemberJob>();
            for (int i = 0; i < ids.Count; i++)
            {
                try
                {
                    BlockReference br = tr.GetObject(ids[i], OpenMode.ForRead) as BlockReference;
                    if (br == null) continue;

                    MemberParams p = MemberStore.Read(br);
                    if (p == null) continue;

                    MemberJob j = new MemberJob();
                    j.Id = ids[i];
                    j.Ref = br;
                    j.Params = p;
                    j.OldDefName = p.BlockName();
                    jobs.Add(j);
                }
                catch (System.Exception ex)
                {
                    ed.WriteMessage("\n  · 读第 " + (i + 1) + " 个对象失败：" + ex.Message);
                }
            }
            return jobs;
        }

        /// <summary>
        /// 重算一根构件：读资产 → 生成/复用块定义 → 换定义 → 按锚定端挪位 → 写回参数。
        /// 任何一步不成立都返回 false 并给出人能看懂的原因（不要返回技术性的异常串）。
        /// </summary>
        static bool Apply(Transaction tr, Database db, Document doc, MemberJob j,
                          MemberParams p, AnchorMode anchor, List<string> warns, out string err)
        {
            err = "";

            string oldName = j.OldDefName;
            string newName = p.BlockName();
            // 参数没变就等于「已经是你想要的样子」，不是失败。报失败会让用户以为出了问题。
            if (newName == oldName) return true;

            AssetDef a;
            string loadErr;
            if (!MemberStore.TryLoadAsset(doc, p.AssetCode, out a, out loadErr)) { err = loadErr; return false; }

            List<string> defWarns = new List<string>();
            ObjectId defId = MemberStore.EnsureDefinition(db, tr, a, p, defWarns);
            for (int i = 0; i < defWarns.Count; i++)
                if (defWarns[i] != null && defWarns[i].Length > 0) warns.Add(defWarns[i]);

            if (defId == ObjectId.Null)
            {
                err = "重算失败，几何没造出来（详细原因见上面的提示）。";
                return false;
            }

            BlockReference br = tr.GetObject(j.Id, OpenMode.ForWrite) as BlockReference;
            if (br == null) { err = "对象已不是块参照。"; return false; }

            // 换定义。位置、朝向都不动 —— 位置变化只来自下面的锚定端补偿。
            br.BlockTableRecord = defId;

            // 锚定端补偿：改长度时「哪一头不动」。
            //
            // 这里有两个坑，踩过才知道：
            //   ① 方向要沿构件**自身的 Z 轴**，不是世界 Z —— 型材可能被 3DROTATE 摆过角度。
            //      用 BlockTransform 的第 3 列拿到的才是真正的料长方向（含滚转角）。
            //   ② BlockReference.Position 是**OCS 坐标**（相对 Normal 的平面坐标系），
            //      把世界方向的位移直接加到 Position 的分量上，只有 Normal = +Z 时才凑巧对。
            //      所以世界位移要先经 WorldToPlane 换成 OCS 位移。
            double d = p.Length - j.Params.Length;
            if (Math.Abs(d) > 1e-9)
            {
                double off = MemberAnchor.OffsetMm(anchor, j.Params.Length, p.Length);
                if (Math.Abs(off) > 1e-9)
                {
                    Vector3d axisW = Vector3d.ZAxis;
                    try
                    {
                        axisW = br.BlockTransform.CoordinateSystem3d.Zaxis;
                        axisW = axisW.GetNormal();
                    }
                    catch { axisW = Vector3d.ZAxis; }

                    Vector3d dispW = new Vector3d(axisW.X * off, axisW.Y * off, axisW.Z * off);
                    Vector3d dispOcs;
                    try { dispOcs = dispW.TransformBy(Matrix3d.WorldToPlane(br.Normal)); }
                    catch { dispOcs = new Vector3d(0, 0, off); }

                    Point3d pos = br.Position;
                    br.Position = new Point3d(pos.X + dispOcs.X, pos.Y + dispOcs.Y, pos.Z + dispOcs.Z);
                }
            }

            MemberStore.Write(br, p, db, tr);
            return true;
        }

        /// <summary>清掉没人引用的旧块定义。必须在所有构件都改完之后再清 —— 提前清会把还在用的删掉。</summary>
        static void CleanupOldDefinitions(Transaction tr, Database db, List<string> names, List<string> warns)
        {
            if (names == null) return;
            List<string> done = new List<string>();
            for (int i = 0; i < names.Count; i++)
            {
                string n = names[i];
                if (string.IsNullOrEmpty(n) || done.Contains(n)) continue;
                done.Add(n);
                string note;
                if (MemberStore.TryEraseIfUnused(db, tr, n, out note) && note.Length > 0) warns.Add(note);
            }
        }

        static void Regen(Document doc)
        {
            try { doc.Editor.Regen(); } catch { }
        }

        /// <summary>
        /// 问「绕哪根轴 / 基准点 / 角度」。
        ///
        /// 三个提示都用 AllowNone：回车 = 接受默认，熟练用户就是「回车、回车、30、回车」。
        /// 但**不设** Keywords.Default —— 那个 setter 会立刻去集合里按名字查，
        /// 查不到就抛 ArgumentNullException（WS_VIEW 正是这么崩过一次的）。
        ///
        /// 0.12.0 补了两档，补的就是用户说的「只能绕 Z 摆扇，没法任意转」：
        ///   · 轴   A = 两点定任意空间轴（原来只有构件自身 X/Y/Z）
        ///   · 轴心 P = 拾取任意世界点（原来只能选起点端/中点/末端）
        /// 之所以用「两点定直线」而不是欧拉角：门窗现场的人指着一根墙边/一根铰链线说
        /// 「绕这条转」是最直接的说法，两点是他唯一能准确表达这根线的方式；
        /// 欧拉角还得先想清楚先后顺序，反而更容易转错。
        ///
        /// 两点重合必须当场拦下：方向 P1→P2 退化时 GetNormal() 会抛异常，而且用户分不清
        /// 是「轴没定出来」还是「转了但看起来没动」，所以让他直接重选第二点，最多 8 次。
        /// </summary>
        static bool AskRotate(Editor ed, out int axisKind, out int pivotKind, out double angle,
                              out Point3d axisP1, out Point3d axisP2, out Point3d pivotPt,
                              out int worldAxis, out bool angleByPoint, out Point3d targetPt)
        {
            axisKind = 2;       // 默认绕料长轴
            pivotKind = 0;      // 默认起点端
            angle = 30.0;
            axisP1 = Point3d.Origin;
            axisP2 = Point3d.Origin;
            pivotPt = Point3d.Origin;
            worldAxis = 0;      // 0/1/2 = 世界 X/Y/Z，只有 W 路线用得上
            angleByPoint = false;
            targetPt = Point3d.Origin;

            // 提示里 A 排在最前：这行是用户唯一能发现"铰边模式"的地方。之前 A 排在
            // Z/X/Y 后面、默认又是回车=Z，第一次用的人根本没看见 A，一个回车就走了
            // 以前那三个轴，然后反馈"没有选铰边这一步、也没有预览"。
            PromptKeywordOptions o = new PromptKeywordOptions(
                "\n绕哪根轴  [A=铰边(点两下选棱线) / Z=料长摆扇 / X=剖面横 / Y=剖面纵 / W=世界轴]  回车=Z");
            o.AllowNone = true;
            o.Keywords.Add("A", "A", "铰边：点两下选棱线，绕它转（带预览）");
            o.Keywords.Add("Z", "Z", "料长摆扇（回车默认）");
            o.Keywords.Add("L", "L", "同 Z");
            o.Keywords.Add("X", "X", "剖面横（构件自身 U 轴）");
            o.Keywords.Add("Y", "Y", "剖面纵（构件自身 V 轴）");
            o.Keywords.Add("W", "W", "世界轴（过起点，平行世界 X/Y/Z）");
            // 回车的处理：AllowNone=true 时按回车返回的是 Status.None（不是 OK）。
            // 早先写成「Status != OK 就 return」，结果用户按回车整个命令直接消失，
            // 而提示里又写着「回车=料长轴」—— 自相矛盾。现在只有 Esc 才退出，
            // 回车/空输入一律落到默认的 Z；这正是用户"摆扇"那一下想表达的意思。
            PromptResult r = ed.GetKeywords(o);
            if (r.Status == PromptStatus.Cancel) return false;
            string kw = (r.Status == PromptStatus.OK) ? (r.StringResult ?? "").Trim().ToUpperInvariant() : "";
            axisKind = (kw == "X") ? 0 : (kw == "Y") ? 1 : (kw == "A") ? 3 : (kw == "W") ? 4 : 2;

            // W 路线再追问一次方向。
            // 为什么要单列这一档：X/Y/Z 是**构件自己的**三根轴，构件转过了它们也跟着转；
            // 用户嘴上说的"绕 X 轴"绝大多数指世界 X（或当前 UCS 的 X，这里一律用世界）
            // —— 一根已经躺倒的横料想立起来，用自身轴永远对不上。之前只能拿 A 点两点
            // 去凑，能凑出来但每次都要输坐标，太绕。
            if (axisKind == 4)
            {
                PromptKeywordOptions pw = new PromptKeywordOptions(
                    "\n世界轴方向 [X=世界X(绕横轴翻倒)/Y=世界Y/Z=世界Z(俯视平面内转)]");
                pw.AllowNone = true;
                pw.Keywords.Add("X", "X", "世界 X 轴");
                pw.Keywords.Add("Y", "Y", "世界 Y 轴");
                pw.Keywords.Add("Z", "Z", "世界 Z 轴");
                PromptResult rw = ed.GetKeywords(pw);
                if (rw.Status == PromptStatus.Cancel) return false;
                string kwW = (rw.Status == PromptStatus.OK) ? (rw.StringResult ?? "").Trim().ToUpperInvariant() : "";
                worldAxis = (kwW == "Y") ? 1 : (kwW == "Z" ? 2 : 0);
            }

            if (axisKind == 3)
            {
                // 第 2 步：选铰边。
                // 所谓"选铰边"，就是在这根料（或窗框）的棱线上点两下：
                // 建议 osnap 端点/最近点，第一下点在铰链一端、第二下点在铰链另一端。
                // 不用 3DORBIT 之后去猜世界方向 —— 用户手指点的就是那根真实的棱。
                // 为什么不自动吸附到"最近的棱线端点"：45° 拼角的构件，包围盒角点会落在
                // 棱线外头的假点上，吸附比不吸附还错；等用户明确要再谈。
                ed.WriteMessage("\n—— 铰边模式：点两下选一根棱线，这条线就是转轴 ——");
                ed.WriteMessage("\n   （看不到棱线全貌时，先 -WS_VIEW 切轴测再点；或直接键盘输坐标）");
                PromptPointOptions pa = new PromptPointOptions(
                    "\n铰边的第一点（osnap 端点/中点；也可直接键盘输坐标，如 0,0,0）");
                pa.AllowNone = false;
                PromptPointResult ra = ed.GetPoint(pa);
                if (ra.Status != PromptStatus.OK) return false;
                axisP1 = ra.Value;

                bool gotAxis = false;
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    // UseBasePoint + BasePoint：第二点会从第一点拉一条橡皮筋线，
                    // 用户能"看见"自己正在定的那根铰边，比盲输坐标可靠得多。
                    PromptPointOptions pb = new PromptPointOptions(
                        "\n铰边的第二点（沿铰链边点，也可直接输坐标，如 0,0,1500；不能和第一点重合）");
                    pb.UseBasePoint = true;
                    pb.BasePoint = ra.Value;
                    PromptPointResult rb = ed.GetPoint(pb);
                    if (rb.Status != PromptStatus.OK) return false;
                    if ((rb.Value - ra.Value).Length < 1e-6)
                    {
                        ed.WriteMessage("\n两点重合，铰边定不出来，请重选第二点。\n");
                        continue;
                    }
                    axisP2 = rb.Value;
                    gotAxis = true;
                    break;
                }
                if (!gotAxis) { ed.WriteMessage("\n铰边一直没定出来，已取消。\n"); return false; }
            }

            // 轴心。
            // 铰边档不再问 S/C/E/P：铰边这条线本身就是转轴，线上任何一个点当轴心结果完全一样，
            // 再问一遍只会让"选构件 → 选铰边 → 角度"这个三段式多断一次。
            // 之前给的「P=另拾取一个轴心」也一并去掉：拿它去转，得到的是一根**平行**于铰边的轴，
            // 看起来在动、位置却永远对不上那条棱 —— 这正是不该鼓励的操作，要用请走 3DROTATE。
            if (axisKind == 3)
            {
                pivotKind = 4;      // 轴心 = 铰边上的 axisP1
            }
            else
            {
                PromptKeywordOptions p = new PromptKeywordOptions(
                    "\n旋转基准点 [S=起点端(默认)/C=料轴中点/E=末端/P=拾取任意点]  回车=S");
                p.AllowNone = true;
                p.Keywords.Add("S", "S", "起点端不动（铰链在起点时选这个）");
                p.Keywords.Add("C", "C", "料轴中点不动");
                p.Keywords.Add("E", "E", "末端不动");
                p.Keywords.Add("P", "P", "拾取任意点当轴心（世界坐标）");
                PromptResult r2 = ed.GetKeywords(p);
                if (r2.Status == PromptStatus.Cancel) return false;
                string kw2 = (r2.Status == PromptStatus.OK) ? (r2.StringResult ?? "").Trim().ToUpperInvariant() : "";
                pivotKind = (kw2 == "C") ? 1 : (kw2 == "E" ? 2 : (kw2 == "P" ? 3 : 0));
            }

            if (pivotKind == 3)
            {
                PromptPointOptions pp = new PromptPointOptions("\n点一下轴心（任意位置，世界坐标）");
                pp.AllowNone = false;
                PromptPointResult pr = ed.GetPoint(pp);
                if (pr.Status != PromptStatus.OK) return false;
                pivotPt = pr.Value;
            }

            // 第 3 步：角度 —— 直接输度数，或按 P 点一个目标点让程序算。
            if (!AskRotateAngle(ed, out angle, out angleByPoint, out targetPt)) return false;
            return true;
        }

        /// <summary>
        /// 问旋转角度：输入度数，或按 P 点一个目标点自动算。
        ///
        /// 「点目标点」的语义：以铰边为轴，把「构件起点相对轴心的方向」转到目标点方向上。
        /// 为什么要有它：现场的人手里只有"扇要摆到那个位置"，拿量角器去量反而难；
        /// 点一下目标位置，角度怎么算交给程序 —— 算错了也是"转过去看得见"，比输错数值好查。
        /// </summary>
        static bool AskRotateAngle(Editor ed, out double angle, out bool byPoint, out Point3d target)
        {
            angle = 30.0;
            byPoint = false;
            target = Point3d.Origin;

            PromptDoubleOptions d = new PromptDoubleOptions(
                "\n旋转角度（度，正值逆时针，回车=30）/ 或 P=点一个目标点定角度");
            d.DefaultValue = 30.0;
            d.UseDefaultValue = true;
            d.AllowNone = false;
            d.Keywords.Add("P", "P", "点一个目标点：把构件起点方向转到那个点，角度自动算");
            PromptDoubleResult r = ed.GetDouble(d);
            if (r.Status == PromptStatus.Keyword)
            {
                PromptPointOptions pp = new PromptPointOptions(
                    "\n点一个目标点（从铰边看过去，让构件起点方向对着它）");
                pp.AllowNone = false;
                PromptPointResult pr = ed.GetPoint(pp);
                if (pr.Status != PromptStatus.OK) return false;
                target = pr.Value;
                byPoint = true;
                return true;
            }
            if (r.Status != PromptStatus.OK) return false;
            angle = r.Value;
            return true;
        }

        /// <summary>
        /// 预览里按了 N（改角度再看）之后，用新角度重算每根构件的转角。
        /// 只重算角度，轴和轴心不动 —— 用户按 N 想改的是"转多少"，不是"绕哪根转"；
        /// 真要换铰边，重新跑一次 WS_ROTATE 更清楚。
        /// </summary>
        static void RecomputePlanAngles(List<RotItem> plan, double angle, bool byPoint, Point3d target)
        {
            for (int i = 0; i < plan.Count; i++)
            {
                if (!byPoint) { plan[i].Angle = angle; continue; }
                Point3d o = plan[i].Br.BlockTransform.CoordinateSystem3d.Origin;
                Vector3d v = o - plan[i].Pivot;
                Vector3d t = target - plan[i].Pivot;
                Vector3d a = plan[i].Axis;
                v = v - a * v.DotProduct(a);
                t = t - a * t.DotProduct(a);
                plan[i].Angle = (v.Length < 1e-6 || t.Length < 1e-6)
                    ? 0.0
                    : Math.Atan2(a.DotProduct(v.CrossProduct(t)), v.DotProduct(t)) * 180.0 / Math.PI;
            }
        }

        /// <summary>问料长，同时允许在这一个提示里改锚定端、开关剖面简化。</summary>
        static bool AskLengthAndAnchor(Editor ed, double def, bool lod0,
                                       out double len, out AnchorMode anchor, out bool lod)
        {
            len = def;
            anchor = AnchorMode.Start;
            lod = lod0;

            for (int attempt = 0; attempt < 12; attempt++)
            {
                PromptDoubleOptions o = new PromptDoubleOptions("\n新料长");
                o.DefaultValue = def;
                o.UseDefaultValue = true;
                o.AllowNone = false;
                o.Keywords.Add("S", "S", "起点端不动（默认）");
                o.Keywords.Add("C", "C", "两端对称伸缩");
                o.Keywords.Add("E", "E", "末端不动");
                o.Keywords.Add("L", "L", lod ? "剖面简化：关" : "剖面简化：开");

                PromptDoubleResult r = ed.GetDouble(o);
                if (r.Status == PromptStatus.Keyword)
                {
                    string kw = (r.StringResult ?? "").Trim().ToUpperInvariant();
                    if (kw == "C") anchor = AnchorMode.Center;
                    else if (kw == "E") anchor = AnchorMode.End;
                    else if (kw == "L") lod = !lod;
                    else anchor = AnchorMode.Start;
                    // 选完还要输长度，所以再问一遍（默认值保持不变）。
                    continue;
                }
                if (r.Status != PromptStatus.OK) return false;
                len = r.Value;
                return true;
            }
            return false;
        }

        /// <summary>问切哪一端。</summary>
        static bool AskWhichEnd(Editor ed, out int endKind)
        {
            endKind = 2;
            PromptKeywordOptions o = new PromptKeywordOptions("\n切哪一端");
            // AllowNone：直接回车 = 两端都切。不设 Keywords.Default —— 那个 setter 会立刻
            // 去集合里按名字查，查不到就抛 ArgumentNullException（0.7.2 之前正是这么崩的）。
            o.AllowNone = true;
            o.Keywords.Add("L", "L", "左端（起点端）");
            o.Keywords.Add("R", "R", "右端（末端）");
            o.Keywords.Add("B", "B", "两端都切（回车默认）");

            PromptResult r = ed.GetKeywords(o);
            if (r.Status == PromptStatus.Cancel) return false;
            // 回车或任何非关键字状态 → 两端都切，绝不把用户扔进「无效的选项关键字」循环。
            if (r.Status != PromptStatus.OK) { endKind = 2; return true; }
            string kw = (r.StringResult ?? "").Trim().ToUpperInvariant();
            if (kw == "L") endKind = 0;
            else if (kw == "R") endKind = 1;
            else endKind = 2;
            return true;
        }

        /// <summary>问切法（0=角度斜切 / 1=切面 / 2=四边形切口）。回车 = 角度斜切。</summary>
        static bool AskMode(Editor ed, out int cutKind)
        {
            cutKind = 0;
            PromptKeywordOptions o = new PromptKeywordOptions("\n切法");
            // 回车 = 角度斜切（最常见），想切面再按 P。同样不设 Keywords.Default。
            o.AllowNone = true;
            o.Keywords.Add("A", "A", "角度斜切：绕剖面 U 轴，45° 拼角够用（回车默认）");
            o.Keywords.Add("P", "P", "切面：在剖面上点一条边当铰边，绕它转一个角度");
            o.Keywords.Add("Q", "Q", "四边形切口：铰边 + 角度 → 平面视图点四个角，只削那一块");
            PromptResult r = ed.GetKeywords(o);
            if (r.Status == PromptStatus.Cancel) return false;
            string kw = (r.Status == PromptStatus.OK) ? (r.StringResult ?? "").Trim().ToUpperInvariant() : "";
            if (kw == "P") cutKind = 1;
            else if (kw == "Q") cutKind = 2;
            else cutKind = 0;

            if (cutKind == 1)
                ed.WriteMessage("\n→ 切面模式：接着点一下铰边，最后输角度。");
            else if (cutKind == 2)
                ed.WriteMessage("\n→ 四边形切口：先点铰边 → 透视图看四边形 → 转到平面视图点四个角。");
            else
                ed.WriteMessage("\n→ 角度斜切模式：接着输角度。");
            return true;
        }

        /// <summary>问切角角度。回车 = 45°，输 0 = 取消该端加工。</summary>
        static bool AskAngle(Editor ed, bool isPlane, out double angle)
        {
            angle = 45.0;
            PromptDoubleOptions d = new PromptDoubleOptions(isPlane
                ? "\n绕这条边转多少度（回车=45，0 = 取消该端加工）"
                : "\n斜切角度（度，回车=45，0 = 取消该端加工）");
            d.DefaultValue = 45.0;
            d.UseDefaultValue = true;
            d.AllowNone = false;   // UseDefaultValue=true 时回车即取默认值，不会报错
            PromptDoubleResult dr = ed.GetDouble(d);
            if (dr.Status != PromptStatus.OK) return false;
            angle = dr.Value;
            if (Math.Abs(angle) >= 89.0)
            {
                ed.WriteMessage("\n角度太接近 90 度，会把整根料削没。\n");
                return false;
            }
            return true;
        }

        /// <summary>
        /// 让用户点一下剖面，取离得最近的那条边当铰边。
        ///
        /// 为什么是「点一下、取最近的边」而不是让用户选实体：剖面常常已经收进块定义里了
        /// （WS_ASSET 之后原 2D 图仍在，但构件上的剖面不一定可点），点一下再就近匹配
        /// 比要求用户精确选中一条线可靠得多。取不到就明确说「离轮廓远了」。
        /// </summary>
        /// <summary>
        /// 取铰边：把剖面上的每条边都交给 jig，光标靠近哪条哪条就变红，
        /// 直接单击 = 就是它。不用「点一下再猜我取的是不是那条」，
        /// 也不会出现「点完才发现是远端的那条边」。
        ///
        /// 拾取判据用「眼睛射线到线段的距离」，而不是把点投到 UCS 平面再算 ——
        /// 3D 视图里光标点落在 UCS 平面上、离型材很远，那样会取错边。
        /// </summary>
        static bool AskEdge(Editor ed, Transaction tr, MemberJob first, AssetDef a,
                            out double eu, out double ev, out double edgeDir, out string label)
        {
            eu = ev = edgeDir = 0.0;
            label = "";

            Matrix3d trx;
            try { trx = first.Ref.BlockTransform; }
            catch
            {
                ed.WriteMessage("\n取不到这根构件的坐标系（块参照的变换异常）。\n");
                return false;
            }

            // 剖面上每条边 → 局部 (u,v) + 世界坐标。局部留着写进参数，世界坐标给 jig 画。
            List<EdgeRef> edges = new List<EdgeRef>();
            for (int pi = 0; pi < a.Parts.Count; pi++)
            {
                ContourData c = a.Parts[pi].Contour;
                if (c == null) continue;
                for (int li = 0; li < c.Loops.Count; li++)
                {
                    ContourLoop loop = c.Loops[li];
                    int n = loop.Count;
                    if (n < 2) continue;
                    for (int i = 0; i < n; i++)
                    {
                        int j = (i + 1) % n;
                        double u0 = loop.X(i), v0 = loop.Y(i), u1 = loop.X(j), v1 = loop.Y(j);
                        double len2 = (u1 - u0) * (u1 - u0) + (v1 - v0) * (v1 - v0);
                        if (len2 < 1e-12) continue;

                        EdgeRef e = new EdgeRef();
                        e.U0 = u0;
                        e.V0 = v0;
                        e.U1 = u1;
                        e.V1 = v1;
                        e.DirDeg = Math.Atan2(v1 - v0, u1 - u0) * 180.0 / Math.PI;
                        e.Arc = loop.B(i) != 0;
                        e.Label = "「" + (a.Parts[pi].Layer ?? "") + "」第 " + (i + 1) + " 条边 (u="
                                + u0.ToString("0.#") + ", v=" + v0.ToString("0.#") + ")，方向 "
                                + e.DirDeg.ToString("0.#") + "°";
                        // 铰边画在起点端面上；z 前后都用 0（同一个剖面，两个端面各有一段料）
                        e.W0 = trx * new Point3d(u0, v0, 0.0);
                        e.W1 = trx * new Point3d(u1, v1, 0.0);
                        edges.Add(e);
                    }
                }
            }
            if (edges.Count == 0)
            {
                ed.WriteMessage("\n这个资产里没有可用的边（剖面轮廓是空的）。\n");
                return false;
            }

            Vector3d view;
            try { view = ed.GetCurrentView().ViewDirection; }
            catch { view = Vector3d.ZAxis; }

            Point3d seed = trx * new Point3d(a.SpanU / 2.0, a.SpanV / 2.0, 0.0);
            EdgePickJig jig = new EdgePickJig(edges, seed, view);
            PromptResult jr = ed.Drag(jig);
            if (jr.Status != PromptStatus.OK)
            {
                ed.WriteMessage("\n已取消：切面模式必须先点一条铰边。\n");
                return false;
            }
            if (jig.Best < 0)
            {
                ed.WriteMessage("\n没找到离光标最近的边，请再点一次。\n");
                return false;
            }

            EdgeRef pick = edges[jig.Best];
            eu = pick.U0;
            ev = pick.V0;
            edgeDir = pick.DirDeg;
            label = pick.Label;

            ed.WriteMessage("\n  铰边：" + label + "，距光标 " + jig.BestDist.ToString("0.##") + " mm。"
                          + (jig.BestDist > 8.0 ? "（光标离轮廓偏远，请确认是不是这条边）" : ""));
            if (pick.Arc)
                ed.WriteMessage("\n  注意：这条边是圆弧，本版按它的弦当铰边 —— 弦长较短时偏差可以忽略。");
            return true;
        }

        static double DistToSegment(double px, double py, double x1, double y1, double x2, double y2)
        {
            double dx = x2 - x1, dy = y2 - y1;
            double l2 = dx * dx + dy * dy;
            if (l2 < 1e-18) return Math.Sqrt((px - x1) * (px - x1) + (py - y1) * (py - y1));
            double t = ((px - x1) * dx + (py - y1) * dy) / l2;
            if (t < 0) t = 0;
            if (t > 1) t = 1;
            double qx = x1 + t * dx, qy = y1 + t * dy;
            return Math.Sqrt((px - qx) * (px - qx) + (py - qy) * (py - qy));
        }
        // ------------------------------------------------------- 切面预览（虚拟平面）

        /// <summary>
        /// 切之前的「虚拟切面」预览：把切面跟构件包围盒的交线画出来，
        /// 红/绿 = 左/右端的切口轮廓，蓝 = 铰边。纯显示，不动模型，
        /// 下次 regen 就没了。几何公式与 Core.CutPlanner 的 AddAngle / AddPlane 一致。
        /// </summary>
        static void PreviewCut(Editor ed, MemberJob job, AssetDef a, int endKind, bool isPlane,
                               double angle, double edgeU, double edgeV, double edgeDirDeg)
        {
            if (a == null) return;
            double L = job.Params.Length;
            double spanU = a.SpanU, spanV = a.SpanV;
            if (L <= 0 || spanU <= 0 || spanV <= 0) return;

            Matrix3d trx;
            try { trx = job.Ref.BlockTransform; }
            catch { return; }

            double rad = angle * Math.PI / 180.0;
            string[] names = new string[] { "左端", "右端" };
            int[] colors = new int[] { 1, 3 };            // 左端红 / 右端绿

            for (int e = 0; e < 2; e++)
            {
                bool isLeftEnd = (e == 0);
                bool wanted = (endKind == 2) || (endKind == 0 && isLeftEnd) || (endKind == 1 && !isLeftEnd);
                if (!wanted) continue;

                double endZ = isLeftEnd ? 0.0 : L;
                double[] n;
                double[] p;

                if (isPlane)
                {
                    // 铰边方向归一（和 CutPlanner.AddPlane 完全一样）
                    double phi = edgeDirDeg * Math.PI / 180.0;
                    double dx = Math.Cos(phi), dy = Math.Sin(phi);
                    if (dx < -1e-9 || (Math.Abs(dx) <= 1e-9 && dy < 0)) { dx = -dx; dy = -dy; }
                    double[] d = new double[] { dx, dy, 0 };

                    double[] n0 = isLeftEnd ? new double[] { 0, 0, -1 } : new double[] { 0, 0, 1 };
                    double[] n1 = Rot3(n0, d, rad);
                    double[] keep = new double[] { -n1[0], -n1[1], -n1[2] };
                    // 一个方向切不到料 → 规划器会自动反向，预览也跟着反
                    if (KeepLength(keep, new double[] { edgeU, edgeV, endZ }, L, spanU, spanV) >= L - 1e-6)
                    {
                        n1 = Rot3(n0, d, -rad);
                        keep = new double[] { -n1[0], -n1[1], -n1[2] };
                    }
                    n = keep;
                    p = new double[] { edgeU, edgeV, endZ };
                }
                else
                {
                    double sinT = Math.Sin(rad), cosT = Math.Cos(rad);
                    n = new double[] { 0, -sinT, isLeftEnd ? cosT : -cosT };
                    p = new double[] { 0, 0, endZ };
                }

                List<double[]> poly = PlaneBoxPolygon(n, p, spanU, spanV, L);
                if (poly.Count >= 3)
                {
                    for (int i = 0; i < poly.Count; i++)
                    {
                        double[] q0 = poly[i];
                        double[] q1 = poly[(i + 1) % poly.Count];
                        ed.DrawVector(trx * new Point3d(q0[0], q0[1], q0[2]),
                                      trx * new Point3d(q1[0], q1[1], q1[2]),
                                      colors[e], false);
                    }
                }

                if (isPlane)
                {
                    double phi = edgeDirDeg * Math.PI / 180.0;
                    double ext = 0.5 * (spanU + spanV) + 20.0;
                    Point3d h0 = trx * new Point3d(edgeU - Math.Cos(phi) * ext, edgeV - Math.Sin(phi) * ext, endZ);
                    Point3d h1 = trx * new Point3d(edgeU + Math.Cos(phi) * ext, edgeV + Math.Sin(phi) * ext, endZ);
                    ed.DrawVector(h0, h1, 5, false);      // 铰边：蓝
                }

                ed.WriteMessage("\n  " + names[e] + "预览：" + (isPlane ? "切面" : "斜切") + " "
                              + angle.ToString("0.##") + "°"
                              + (isLeftEnd ? "（红）" : "（绿）")
                              + (poly.Count >= 3 ? "" : " —— 切面落在料外，什么也切不到"));
            }
        }

        /// <summary>平面切轴对齐盒子 → 切口凸多边形（局部坐标，按面内极角排好序）。</summary>
        static List<double[]> PlaneBoxPolygon(double[] n, double[] p, double spanU, double spanV, double L)
        {
            double[][] c = new double[8][];
            c[0] = new double[] { 0, 0, 0 };
            c[1] = new double[] { spanU, 0, 0 };
            c[2] = new double[] { 0, spanV, 0 };
            c[3] = new double[] { spanU, spanV, 0 };
            c[4] = new double[] { 0, 0, L };
            c[5] = new double[] { spanU, 0, L };
            c[6] = new double[] { 0, spanV, L };
            c[7] = new double[] { spanU, spanV, L };

            int[][] eg = new int[][] {
                new int[] { 0, 1 }, new int[] { 1, 3 }, new int[] { 3, 2 }, new int[] { 2, 0 },
                new int[] { 4, 5 }, new int[] { 5, 7 }, new int[] { 7, 6 }, new int[] { 6, 4 },
                new int[] { 0, 4 }, new int[] { 1, 5 }, new int[] { 2, 6 }, new int[] { 3, 7 }
            };

            List<double[]> pts = new List<double[]>();
            for (int i = 0; i < eg.Length; i++)
            {
                double[] A = c[eg[i][0]];
                double[] B = c[eg[i][1]];
                double fa = Dot3(n, A, p);
                double fb = Dot3(n, B, p);
                if (Math.Abs(fa) < 1e-9) AddUnique3(pts, A);
                if (Math.Abs(fb) < 1e-9) AddUnique3(pts, B);
                if (fa * fb < 0)
                {
                    double t = fa / (fa - fb);
                    AddUnique3(pts, new double[] {
                        A[0] + (B[0] - A[0]) * t,
                        A[1] + (B[1] - A[1]) * t,
                        A[2] + (B[2] - A[2]) * t });
                }
            }
            if (pts.Count < 3) return pts;

            double cx = 0, cy = 0, cz = 0;
            for (int i = 0; i < pts.Count; i++) { cx += pts[i][0]; cy += pts[i][1]; cz += pts[i][2]; }
            cx /= pts.Count; cy /= pts.Count; cz /= pts.Count;
            double[] ct = new double[] { cx, cy, cz };

            Vector3d nn = new Vector3d(n[0], n[1], n[2]).GetNormal();
            Vector3d up = Math.Abs(nn.Z) > 0.9 ? Vector3d.XAxis : Vector3d.ZAxis;
            Vector3d e1 = up.CrossProduct(nn).GetNormal();
            Vector3d e2 = nn.CrossProduct(e1).GetNormal();

            List<double[]> sorted = new List<double[]>(pts);
            sorted.Sort(delegate (double[] x, double[] y)
            {
                return PolarAngle(e1, e2, ct, x).CompareTo(PolarAngle(e1, e2, ct, y));
            });
            return sorted;
        }

        static double PolarAngle(Vector3d e1, Vector3d e2, double[] c, double[] x)
        {
            Vector3d w = new Vector3d(x[0] - c[0], x[1] - c[1], x[2] - c[2]);
            return Math.Atan2(w.DotProduct(e2), w.DotProduct(e1));
        }

        static void AddUnique3(List<double[]> list, double[] p)
        {
            for (int i = 0; i < list.Count; i++)
                if (Math.Abs(list[i][0] - p[0]) < 1e-6
                 && Math.Abs(list[i][1] - p[1]) < 1e-6
                 && Math.Abs(list[i][2] - p[2]) < 1e-6) return;
            list.Add(p);
        }

        static double Dot3(double[] n, double[] x, double[] p)
        {
            return n[0] * (x[0] - p[0]) + n[1] * (x[1] - p[1]) + n[2] * (x[2] - p[2]);
        }

        /// <summary>罗德里格旋转（与 CutPlanner 同一份数学，纯 double[]）。</summary>
        static double[] Rot3(double[] v, double[] k, double rad)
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

        /// <summary>刷屏失败不该让整条命令挂掉。</summary>
        internal static void SafeRegen(Editor ed)
        {
            try { ed.Regen(); } catch { }
        }
        /// <summary>剖面四角上沿 Z 还剩多长（切穿判据，复制自 CutPlanner）。</summary>
        static double KeepLength(double[] keep, double[] A, double L, double spanU, double spanV)
        {
            double[][] cs = new double[][] {
                new double[] { 0, 0 }, new double[] { spanU, 0 },
                new double[] { 0, spanV }, new double[] { spanU, spanV } };
            double minKeep = double.MaxValue;
            for (int i = 0; i < cs.Length; i++)
            {
                double s = keep[0] * (cs[i][0] - A[0])
                         + keep[1] * (cs[i][1] - A[1])
                         + keep[2] * (0.0 - A[2]);
                double lo = 0.0, hi = L;
                if (Math.Abs(keep[2]) < 1e-9)
                {
                    if (s < -1e-9) hi = 0.0;
                }
                else if (keep[2] > 0) lo = Math.Max(0.0, -s / keep[2]);
                else hi = Math.Min(L, -s / keep[2]);

                double len = hi - lo;
                if (len < minKeep) minKeep = len;
            }
            return minKeep;
        }

        // ------------------------------------------------------------ 取铰边的 jig

        /// <summary>剖面一条边：局部 (u,v) 坐标（写进参数）+ 世界坐标（画高亮）。</summary>
        internal sealed class EdgeRef
        {
            public double U0, V0, U1, V1, DirDeg;
            public bool Arc;
            public string Label;
            public Point3d W0, W1;
        }

        /// <summary>
        /// 取铰边的动态预览：光标靠近哪条边，那条就变红并标十字，
        /// 单击即确认。拾取用「眼睛射线 ↔ 线段」距离，3D 视图里也准确。
        /// </summary>
        internal sealed class EdgePickJig : DrawJig
        {
            readonly List<EdgeRef> _edges;
            readonly Vector3d _view;
            public Point3d Cursor;
            public int Best = -1;
            public double BestDist = double.MaxValue;
            public Point3d BestPoint;

            public EdgePickJig(List<EdgeRef> edges, Point3d seed, Vector3d view)
            {
                _edges = edges;
                Cursor = seed;
                _view = view.Length < 1e-12 ? Vector3d.ZAxis : view.GetNormal();
                UpdateBest();
            }

            void UpdateBest()
            {
                Best = -1;
                BestDist = double.MaxValue;
                for (int i = 0; i < _edges.Count; i++)
                {
                    EdgeRef e = _edges[i];
                    double d = DistSegToLine(e.W0, e.W1, Cursor, _view);
                    if (d < BestDist)
                    {
                        BestDist = d;
                        Best = i;
                        double s = SegLineParam(e.W0, e.W1, Cursor, _view);
                        BestPoint = e.W0 + (e.W1 - e.W0) * s;
                    }
                }
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                JigPromptPointOptions o = new JigPromptPointOptions(
                    "\n点一下要当铰边的那条边（光标靠近时它会变红，回车/Esc 取消）");
                o.UserInputControls = UserInputControls.Accept3dCoordinates
                                    | UserInputControls.NullResponseAccepted;
                PromptPointResult r = prompts.AcquirePoint(o);
                if (r.Status != PromptStatus.OK) return SamplerStatus.Cancel;
                if (r.Value.DistanceTo(Cursor) < 1e-9) return SamplerStatus.NoChange;
                Cursor = r.Value;
                UpdateBest();
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(WorldDraw wd)
            {
                if (Best < 0) return true;
                EdgeRef e = _edges[Best];

                // 认下来的那条边：红色
                wd.SubEntityTraits.Color = 1;
                wd.Geometry.WorldLine(e.W0, e.W1);

                // 光标落在边上的位置：黄色的十字，明确「就是这条」
                Vector3d up = Math.Abs(_view.Z) > 0.9 ? Vector3d.YAxis : Vector3d.ZAxis;
                Vector3d ax = _view.CrossProduct(up).GetNormal();
                Vector3d ay = _view.CrossProduct(ax).GetNormal();
                double s = Math.Max(6.0, 0.03 * e.W0.DistanceTo(e.W1));
                wd.SubEntityTraits.Color = 2;
                wd.Geometry.WorldLine(BestPoint - ax * s, BestPoint + ax * s);
                wd.Geometry.WorldLine(BestPoint - ay * s, BestPoint + ay * s);
                return true;
            }
        }

        /// <summary>线段 AB 上离「过 P、方向 dir 的直线」最近那一点的参数 s ∈ [0,1]。</summary>
        static double SegLineParam(Point3d a, Point3d b, Point3d p, Vector3d dir)
        {
            Vector3d d = dir.GetNormal();
            Vector3d u = b - a;
            Vector3d w = a - p;
            Vector3d w2 = w - d * d.DotProduct(w);
            Vector3d u2 = u - d * d.DotProduct(u);
            double uu = u2.DotProduct(u2);
            if (uu < 1e-18) return 0.0;
            double s = -(w2.DotProduct(u2)) / uu;
            if (s < 0.0) return 0.0;
            if (s > 1.0) return 1.0;
            return s;
        }

        /// <summary>线段 AB 到直线的距离（直线 = P + t·dir）。</summary>
        static double DistSegToLine(Point3d a, Point3d b, Point3d p, Vector3d dir)
        {
            Vector3d d = dir.GetNormal();
            Vector3d u = b - a;
            Vector3d w = a - p;
            Vector3d w2 = w - d * d.DotProduct(w);
            Vector3d u2 = u - d * d.DotProduct(u);
            double uu = u2.DotProduct(u2);
            double s = uu < 1e-18 ? 0.0 : -(w2.DotProduct(u2)) / uu;
            if (s < 0.0) s = 0.0;
            else if (s > 1.0) s = 1.0;
            return (w2 + u2 * s).Length;
        }

    }
}
