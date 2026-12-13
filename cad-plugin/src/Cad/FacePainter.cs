// WindowStudio 插件 · CAD 端
// 面级上色：把一根料上的每一个面，按几何判据分别刷成「外观色 / 截面色」。
//
// 用户要的效果（2026-12-13）：
//   端面、切面    → 银色（截面色）
//   空腔壁       → 银色（空腔是裸露的切口）
//   Z 向侧壁     → 来源图层线段的颜色（外观色）
// 于是「真实」视图里，空腔看起来是银色的槽，其他面保持平面图上的颜色。
//
// 判据本身在 WindowStudio.Core.FacePaint（纯几何，离线可测）；这里只负责：
//   1. 用 Brep 遍历实体的所有面，拿到每个面的多边形；
//   2. 算重心 (x, y) 和法向 z 分量，交给 FacePaint.Classify；
//   3. 把颜色刷回那个面。
//
// 为什么每次生成都重新遍历面，而不是记面号：布尔运算（挖空腔、切两端）之后
// ACIS 会重排拓扑，面号既不能存也不能信。用几何自己认，才不会被重排坑到。
using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using WindowStudio.Core;

// acdbmgd 里也有 Face/Edge/Vertex（SubDMesh 那套），和 Brep 的这两个重名。
// 这里要的是 ACIS 的拓扑，显式起别名，免得编到一半被歧义打断。
using AcBrFace = Autodesk.AutoCAD.BoundaryRepresentation.Face;
using AcBrEdge = Autodesk.AutoCAD.BoundaryRepresentation.Edge;
using AcBrLoop = Autodesk.AutoCAD.BoundaryRepresentation.BoundaryLoop;
using AcBrBrep = Autodesk.AutoCAD.BoundaryRepresentation.Brep;

namespace WindowStudio.Cad
{
    static class FacePainter
    {
        /// <summary>
        /// 给一个实体的所有面上色，返回成功刷上的面数。
        /// 实体不是有效 ACIS 体时安静返回 0（保持整体色，不中断生成）。
        /// </summary>
        public static int Paint(Solid3d solid, ContourData part, string exteriorHex, string sectionHex)
        {
            if (solid == null) return 0;

            AcBrBrep brep;
            try { brep = new AcBrBrep(solid); }
            catch (Exception) { return 0; }

            Dictionary<string, Color> cache = new Dictionary<string, Color>();
            int painted = 0;
            try
            {
                foreach (AcBrFace face in brep.Faces)
                {
                    Point3d[] poly = LargestLoop(face);
                    if (poly == null) continue;

                    double cx, cy, nz;
                    if (!Analyze(poly, out cx, out cy, out nz)) continue;

                    string hex = FacePaint.Classify(part, cx, cy, nz, exteriorHex, sectionHex);
                    if (string.IsNullOrEmpty(hex)) continue;

                    Color c;
                    if (!cache.TryGetValue(hex, out c))
                    {
                        c = ColorUtil.FromHex(hex);
                        if (c == null) continue;
                        cache[hex] = c;
                    }

                    try { solid.SetSubentityColor(face.SubentityPath.SubentId, c); painted++; }
                    catch (Exception) { }   // 单个面刷失败不影响别的面
                }
            }
            catch (Exception) { }
            finally { try { brep.Dispose(); } catch { } }
            return painted;
        }

        /// <summary>
        /// 只把「躺在某个平面上」的那些面刷成指定颜色。
        ///
        /// 用在**中部切片**上：布尔剖开之后新冒出来的那张切面，按 2D 位置分类会被
        /// 当成侧壁（它跟剖面轮廓根本不在同一个 z 上），必须用「这个面是不是正好落在
        /// 切面上」来认。先走 Paint 把侧壁/空腔刷对，再用这个方法覆盖切面 —— 银的。
        /// </summary>
        public static int PaintPlane(Solid3d solid, Point3d p, Vector3d n, string hex, double tolMm)
        {
            if (solid == null || string.IsNullOrEmpty(hex)) return 0;

            Color c = ColorUtil.FromHex(hex);
            if (c == null) return 0;

            Vector3d nn;
            try { nn = n.GetNormal(); }
            catch (Exception) { return 0; }

            AcBrBrep brep;
            try { brep = new AcBrBrep(solid); }
            catch (Exception) { return 0; }

            int painted = 0;
            try
            {
                foreach (AcBrFace face in brep.Faces)
                {
                    Point3d[] poly = LargestLoop(face);
                    if (poly == null || poly.Length < 3) continue;

                    bool onPlane = true;
                    for (int i = 0; i < poly.Length; i++)
                    {
                        Vector3d w = poly[i] - p;
                        if (Math.Abs(nn.DotProduct(w)) > tolMm) { onPlane = false; break; }
                    }
                    if (!onPlane) continue;

                    try { solid.SetSubentityColor(face.SubentityPath.SubentId, c); painted++; }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
            finally { try { brep.Dispose(); } catch { } }
            return painted;
        }

        /// <summary>取面上面积最大的那一圈（外边界；内圈是洞，不能用来定重心）。</summary>
        static Point3d[] LargestLoop(AcBrFace face)
        {
            Point3d[] best = null;
            double bestArea = 0;
            try
            {
                foreach (AcBrLoop loop in face.Loops)
                {
                    List<Point3d> pts = new List<Point3d>();
                    foreach (AcBrEdge e in loop.Edges)
                    {
                        try
                        {
                            Point3d q = e.Vertex1.Point;
                            pts.Add(q);
                        }
                        catch (Exception) { }
                    }
                    if (pts.Count < 3) continue;
                    double area = Newell(pts.ToArray()).Length;
                    if (area > bestArea) { bestArea = area; best = pts.ToArray(); }
                }
            }
            catch (Exception) { }
            return best;
        }

        /// <summary>多边形有向面积向量（Newell 法）。长度 = 2×面积，方向 = 面法向。</summary>
        static Vector3d Newell(Point3d[] p)
        {
            double x = 0, y = 0, z = 0;
            for (int i = 0; i < p.Length; i++)
            {
                Point3d a = p[i];
                Point3d b = p[(i + 1) % p.Length];
                x += (a.Y - b.Y) * (a.Z + b.Z);
                y += (a.Z - b.Z) * (a.X + b.X);
                z += (a.X - b.X) * (a.Y + b.Y);
            }
            return new Vector3d(x * 0.5, y * 0.5, z * 0.5);
        }

        /// <summary>面重心 (x, y) 与法向 z 分量。退化成直线的面返回 false。</summary>
        static bool Analyze(Point3d[] p, out double cx, out double cy, out double nz)
        {
            cx = 0; cy = 0; nz = 0;

            Vector3d n = Newell(p);
            double len = n.Length;
            if (len < 1e-9) return false;
            nz = n.Z / len;

            double a = 0, sx = 0, sy = 0;
            for (int i = 0; i < p.Length; i++)
            {
                Point3d q = p[i];
                Point3d r = p[(i + 1) % p.Length];
                double cr = q.X * r.Y - r.X * q.Y;
                a += cr;
                sx += (q.X + r.X) * cr;
                sy += (q.Y + r.Y) * cr;
            }
            if (Math.Abs(a) < 1e-12) return false;
            cx = sx / (3.0 * a);
            cy = sy / (3.0 * a);
            return true;
        }
    }
}
