// WindowStudio —— AutoCAD 插件，第 1 步：剖面拉伸
//
// 目标：给一张门窗型材的剖面图，沿立面方向拉长，得到 3D 构件。
//
//   WS_EXTRUDE   选中剖面轮廓（REGION 或闭合 LWPOLYLINE）-> 输入长度 -> 生成 3D 实体
//
// 就这一个命令。
//
// 编译：csc /nologo /target:library /langversion:latest /codepage:65001
//         /r:"<AutoCAD>\acmgd.dll" /r:"<AutoCAD>\acdbmgd.dll" /r:"<AutoCAD>\accoremgd.dll"
//         /out:WindowStudio.dll src\WindowStudio.cs
// 目标 AutoCAD 2020 (R23.1) / .NET Framework 4.8。

using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace WindowStudio
{
    public class Commands
    {
        /// <summary>
        /// 剖面轮廓 -> 3D 构件。
        ///
        /// 为什么这个命令在 CAD 里这么短：剖面的本体在图纸里就是 Region（ACIS 实体），
        /// 拉伸它是一次 API 调用的事，不需要"先提取轮廓线"这一步 —— 那一步正是
        /// 网页端读不动这类图纸的原因（轮廓线在文件里根本不存在，只存在于 CAD 内部）。
        /// </summary>
        [CommandMethod("WS_EXTRUDE")]
        public void WsExtrude()
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            // 允许选 Region，也允许选闭合的 LWPOLYLINE（有些图纸的剖面是描出来的多段线）
            TypedValue[] filter = new TypedValue[]
            {
                new TypedValue((int)DxfCode.Start, "REGION,LWPOLYLINE")
            };
            PromptSelectionResult psr = ed.GetSelection(new SelectionFilter(filter));
            if (psr.Status != PromptStatus.OK) return;
            if (psr.Value == null || psr.Value.Count == 0)
            {
                ed.WriteMessage("\n没有选中任何剖面。");
                return;
            }

            PromptDoubleOptions pdo = new PromptDoubleOptions("\n输入拉伸长度 <1500>: ");
            pdo.DefaultValue = 1500.0;
            pdo.UseDefaultValue = true;
            pdo.AllowNone = false;
            pdo.AllowNegative = true;   // 输负数 = 反方向拉伸
            pdo.AllowZero = false;
            PromptDoubleResult pdr = ed.GetDouble(pdo);
            if (pdr.Status != PromptStatus.OK) return;
            double length = pdr.Value;

            int made = 0;
            int skipped = 0;

            try
            {
                using (Transaction tr = doc.TransactionManager.StartTransaction())
                {
                    BlockTableRecord space =
                        (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                    foreach (SelectedObject so in psr.Value)
                    {
                        if (so == null) { continue; }
                        Entity src = tr.GetObject(so.ObjectId, OpenMode.ForRead) as Entity;
                        if (src == null) { skipped++; continue; }

                        // 拉伸方向 = 剖面自身法向（画在 XY 平面上的剖面就是 +Z）
                        Vector3d normal = Vector3d.ZAxis;
                        Region reg = src as Region;
                        Polyline pl = src as Polyline;

                        if (reg != null)
                        {
                            normal = reg.Normal;
                        }
                        else if (pl != null)
                        {
                            if (!pl.Closed) { skipped++; continue; }
                            normal = pl.Normal;
                        }
                        else
                        {
                            skipped++;
                            continue;
                        }

                        Solid3d solid = new Solid3d();
                        // 一次调用就是网页端整个"纵向拉长剖面图"的功能。
                        // 反射实测签名 (acdbmgd 23.1.0.0)：
                        //   CreateExtrudedSolid(Entity, Vector3d directionVector, SweepOptions)
                        //   CreateExtrudedSolid(Entity, SubentityId, Vector3d, SweepOptions)
                        //   CreateExtrudedSolid(Entity, SubentityId, Double height, SweepOptions)
                        // 用第一个：向量长度就是拉伸长度，方向取截面法向。
                        solid.CreateExtrudedSolid(src, normal * length, new SweepOptions());

                        space.AppendEntity(solid);
                        tr.AddNewlyCreatedDBObject(solid, true);
                        made++;
                    }
                    tr.Commit();
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\n拉伸失败: " + ex.Message);
                return;
            }

            ed.WriteMessage(string.Format(
                "\n已生成 {0} 个 3D 构件，长度 {1:0.###} mm。（原剖面保留未动）", made, length));
            if (skipped > 0)
            {
                ed.WriteMessage(string.Format(
                    "\n跳过 {0} 个：不是 Region，也不是闭合的多段线。", skipped));
            }
        }
    }
}
