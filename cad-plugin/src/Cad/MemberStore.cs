// WindowStudio 插件 · CAD 侧
// 构件：参数挂在块参照的 XData 上，几何缓存在块定义里。
//
// 这一层只做三件事：
//   1. 参数 ↔ XData 的读写（含 RegApp 登记，AutoCAD 规定写 XData 前 App 必须已注册）；
//   2. 给定 (资产, 参数) 生成 / 复用块定义 —— 这就是「重算而非拉伸」的落地点；
//   3. 按编号把资产文件读回来（重算必须拿到原始剖面，不能靠拉伸已有实体反推）。
//
// 为什么用「一套参数一个块定义」而不是「一根构件一个块定义」：
//   同一张图上 20 根 600 长的横料是一模一样的几何。按参数命名块定义，
//   20 根共享 1 份几何；按构件命名就是 20 份，图纸体积和重生成时间都按 20 倍涨。
//
// 为什么参数不能只存在块定义里、必须挂在参照上：
//   反过来 —— 块定义是缓存，可能被手工删除/清理；参照上的参数是唯一真相，
//   丢了参数就再也没法知道「这根料原本多长」。所以参照 > 定义。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using WindowStudio.Core;

namespace WindowStudio.Cad
{
    public static class MemberStore
    {
        /// <summary>
        /// 每条 XData 字符串的字节上限是 255。按 200 **字节**切，不是按字符 ——
        /// 中文一个字符 3 字节，按字符切的话「200 个字符」能到 600 字节，写进去直接报错。
        /// </summary>
        const int XDataChunk = 200;

        // ------------------------------------------------------------------ RegApp

        /// <summary>确保 WS_MEMBER 已注册。已注册就什么都不做（重复 Add 会抛 eDuplicateRecordName）。</summary>
        static void EnsureRegApp(Database db, Transaction tr)
        {
            RegAppTable rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (rat.Has(MemberParams.RegAppName)) return;

            rat.UpgradeOpen();
            RegAppTableRecord rec = new RegAppTableRecord();
            rec.Name = MemberParams.RegAppName;
            rat.Add(rec);
            tr.AddNewlyCreatedDBObject(rec, true);
        }

        // ------------------------------------------------------------------ 参数读写

        /// <summary>读构件参数。不是本插件的实体（没有 XData / 格式不对）返回 null。</summary>
        public static MemberParams Read(Entity ent)
        {
            if (ent == null) return null;
            try
            {
                ResultBuffer rb = ent.GetXDataForApplication(MemberParams.RegAppName);
                if (rb == null) return null;

                StringBuilder sb = new StringBuilder();
                foreach (TypedValue tv in rb)
                {
                    if (tv.TypeCode == 1000 && tv.Value is string) sb.Append((string)tv.Value);
                }
                if (sb.Length == 0) return null;
                return MemberParams.Decode(sb.ToString());
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 把参数写进块参照的 XData。调用方必须已经把实体以 ForWrite 打开。
        ///
        /// 只替换 WS_MEMBER 自己那一段，其它 App 的 XData 原样保留 ——
        /// <c>XData</c> 的 setter 是「整块替换」，不自己拼一遍会把别人的数据抹掉。
        /// </summary>
        public static void Write(Entity ent, MemberParams p, Database db, Transaction tr)
        {
            if (ent == null || p == null) return;
            EnsureRegApp(db, tr);

            List<TypedValue> vals = new List<TypedValue>();

            // 先把别人的 XData 抄一遍（同 App 之内连续，遇到新的 1001 才切换归属）。
            try
            {
                ResultBuffer old = ent.XData;
                if (old != null)
                {
                    bool mine = false;
                    foreach (TypedValue tv in old)
                    {
                        if (tv.TypeCode == 1001)
                            mine = ((tv.Value as string) ?? "") == MemberParams.RegAppName;
                        if (!mine) vals.Add(tv);
                    }
                }
            }
            catch { }

            vals.Add(new TypedValue(1001, MemberParams.RegAppName));

            // 按 UTF-8 字节数切块（见 XDataChunk 的注释）。
            string s = p.Encode();
            int at = 0;
            while (at < s.Length)
            {
                int bytes = 0, take = 0;
                while (at + take < s.Length)
                {
                    int cb = Encoding.UTF8.GetByteCount(s.Substring(at + take, 1));
                    if (bytes + cb > XDataChunk && take > 0) break;
                    bytes += cb;
                    take++;
                }
                if (take == 0) take = 1;
                vals.Add(new TypedValue(1000, s.Substring(at, take)));
                at += take;
            }
            ent.XData = new ResultBuffer(vals.ToArray());
        }

        // ------------------------------------------------------------------ 资产文件

        /// <summary>资产文件路径：跟资产导出时同一套规则（图纸目录 + 清洗后的编号）。</summary>
        public static string AssetPath(Document doc, string code)
        {
            return Path.Combine(AssetCommands.AssetDirOf(doc),
                                AssetCommands.SafeCode(code) + ".wsasset.json");
        }

        /// <summary>重算前把资产读回来。读不到就明确说清「缺什么」，别让用户猜。</summary>
        public static bool TryLoadAsset(Document doc, string code, out AssetDef a, out string err)
        {
            a = null; err = "";
            if (string.IsNullOrEmpty(code)) { err = "构件没有记录资产编号。"; return false; }

            string path = AssetPath(doc, code);
            if (!File.Exists(path))
            {
                err = "找不到资产文件：\n      " + path
                    + "\n      重算需要原始剖面。请先用 WS_ASSET 对这根料的剖面重新导出一次"
                    + "（编号保持 " + code + "），资产文件会写回同一个位置。";
                return false;
            }
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                a = AssetJson.FromJson(json);
                if (a == null || a.Parts == null || a.Parts.Count == 0)
                {
                    err = "资产文件里没有部件：" + path;
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                err = "读资产文件失败：" + ex.Message;
                return false;
            }
        }

        // ------------------------------------------------------------------ 从已造的实体收成构件

        /// <summary>
        /// 把 WS_ASSET 已经拉好的一堆世界坐标实体，收成「一根构件」：造块定义（几何转局部坐标）
        /// 并给出块参照该插在哪。返回块定义 Id；实体为 0 个返回 ObjectId.Null。
        ///
        /// 为什么不重新造一遍几何：拉伸那一步已经把块参照、图案填充、散段缝合、空腔布尔
        /// 全都处理过了，重来一遍等于把那些边界情况再踩一遍。这里只做「坐标系搬家」。
        ///
        /// 局部的定义是：剖面在导出时已经被挪到左下角为 (0,0)，沿 +Z 拉料长。
        /// 于是插入点 = 剖面左下角在世界里的位置。改长度时只要换定义名 + 挪插入点，
        /// 整根料的朝向、所在位置一个字都不用动。
        /// </summary>
        public static ObjectId BuildDefinitionFromSolids(
            Database db, Transaction tr, AssetDef a, MemberParams p,
            List<Solid3d> solids, Vector3d ux, Vector3d uy, StringBuilder warn,
            out Point3d insertPos)
        {
            insertPos = Point3d.Origin;
            if (solids == null || solids.Count == 0) return ObjectId.Null;

            Vector3d n = ux.CrossProduct(uy);
            try { n = n.GetNormal(); } catch { n = Vector3d.ZAxis; }

            // 世界 -> 剖面框架 (u, v, w)。
            // 注意：AlignCoordinateSystem 的方向（from→to）在文档里说得不硬，所以这里
            // **用几何自检**来确定方向：轮廓的 u/v 一定落在 [Origin, Origin+Span] 里，
            // 哪个矩阵能把实体落进这个盒子，哪个就是对的。自检失败就两个都不用、只报出来。
            Matrix3d M = Matrix3d.AlignCoordinateSystem(
                Point3d.Origin, ux, uy, n,
                Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis);

            double tol = Math.Max(0.5, 0.01 * Math.Max(a.SpanU, a.SpanV));
            double z0 = 0.0;
            bool oriented = TryProbeFrame(solids[0], M, a, tol, out z0);
            if (!oriented)
            {
                Matrix3d inv = M.Inverse();
                if (TryProbeFrame(solids[0], inv, a, tol, out z0)) M = inv;
                else if (warn != null)
                    warn.Append("\n  · 坐标系自检没通过，已按常规方向转换 —— 若构件拉歪了，"
                              + "请确认剖面是画在世界 XY 平面上的。");
            }

            insertPos = new Point3d(
                a.OriginU * ux.X + a.OriginV * uy.X + z0 * n.X,
                a.OriginU * ux.Y + a.OriginV * uy.Y + z0 * n.Y,
                a.OriginU * ux.Z + a.OriginV * uy.Z + z0 * n.Z);

            string name = p.BlockName();
            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (bt.Has(name)) return bt[name];

            BlockTableRecord btr = new BlockTableRecord();
            btr.Name = name;
            btr.Origin = Point3d.Origin;
            bt.UpgradeOpen();
            ObjectId btrId = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);

            Matrix3d toLocal = M;
            Matrix3d shift = Matrix3d.Displacement(
                new Vector3d(-a.OriginU, -a.OriginV, -z0));

            for (int i = 0; i < solids.Count; i++)
            {
                Solid3d src = solids[i];
                if (src == null || src.IsDisposed) continue;
                Solid3d c;
                try { c = (Solid3d)src.Clone(); }
                catch { continue; }
                try
                {
                    c.TransformBy(toLocal);
                    c.TransformBy(shift);
                    btr.AppendEntity(c);
                    tr.AddNewlyCreatedDBObject(c, true);
                }
                catch (Exception ex)
                {
                    try { c.Dispose(); } catch { }
                    if (warn != null) warn.Append("\n  · 有一个实体搬家失败：" + ex.Message);
                }
            }
            return btrId;
        }

        /// <summary>
        /// 试一次转换方向：把实体搬到候选坐标系的包围盒里，看它是不是落在资产的
        /// [Origin, Origin+Span] 盒子内。是就返回 true，并把 w 偏移（剖面平面在
        /// 该框架里的 z）带出来。
        /// </summary>
        static bool TryProbeFrame(Solid3d src, Matrix3d m, AssetDef a, double tol, out double z0)
        {
            z0 = 0.0;
            Solid3d probe = null;
            try
            {
                probe = (Solid3d)src.Clone();
                probe.TransformBy(m);
                Extents3d e = probe.GeometricExtents;

                bool inside =
                    e.MinPoint.X >= a.OriginU - tol && e.MaxPoint.X <= a.OriginU + a.SpanU + tol &&
                    e.MinPoint.Y >= a.OriginV - tol && e.MaxPoint.Y <= a.OriginV + a.SpanV + tol &&
                    Math.Abs(e.MaxPoint.Z - e.MinPoint.Z) <= tol;
                z0 = e.MinPoint.Z;
                return inside;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (probe != null) { try { probe.Dispose(); } catch { } }
            }
        }

        // ------------------------------------------------------------------ 块定义（重算的核心）

        /// <summary>
        /// 确保「这组参数」对应的块定义存在，返回它的 ObjectId。
        /// 存在就直接复用（同一份几何只造一次）；不存在就按剖面 + 料长 + 切角现场重算。
        ///
        /// 几何永远在「局部坐标」里造：剖面左下角在 (0,0)，沿 +Z 拉料长 L。
        /// 于是块参照的插入点就是「这根料的起点端剖面左下角」，位姿全部由参照携带 ——
        /// 改长度只需要换一个定义名 + 按锚定端挪一下插入点，位置和朝向一个字都不用动。
        /// </summary>
        public static ObjectId EnsureDefinition(Database db, Transaction tr, AssetDef a, MemberParams p,
                                                List<string> warns)
        {
            string name = p.BlockName();

            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (bt.Has(name)) return bt[name];

            // ---- 先把几何全部造在内存里 ----
            List<int> partOfSolid;
            List<Solid3d> solids = BuildSolids(db, tr, a, p, warns, out partOfSolid);
            if (solids.Count == 0)
            {
                if (warns != null) warns.Add("这根料一个实体都没造出来，未生成块定义。");
                return ObjectId.Null;
            }

            // ---- 再建块定义并把实体塞进去 ----
            BlockTableRecord btr = new BlockTableRecord();
            btr.Name = name;
            btr.Origin = Point3d.Origin;
            // 定义里放的是「真实尺寸」的几何，爆炸出来要和世界坐标一致 —— 不能让 AutoCAD
            // 按单位去猜，所以显式关掉注释性缩放相关的东西（Origin 归零即等价 1:1）。

            bt.UpgradeOpen();
            ObjectId btrId = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);

            for (int i = 0; i < solids.Count; i++)
            {
                Solid3d s = solids[i];
                btr.AppendEntity(s);
                tr.AddNewlyCreatedDBObject(s, true);

                // ---- 面级上色 ----
                // 放在「进库」之后：SetSubentityColor 走的是 ACIS 子实体编号，
                // 实体必须是数据库里的有效 3DSOLID 才稳。上色失败只是少一层颜色，
                // 不影响几何 —— 所以这里绝不往外抛。
                int pi = (partOfSolid != null && i < partOfSolid.Count) ? partOfSolid[i] : -1;
                if (pi >= 0 && pi < a.Parts.Count)
                {
                    try
                    {
                        FacePainter.Paint(s, a.Parts[pi].Contour,
                                          ExteriorHex(tr, db, a, pi), SectionHex(a, pi));
                    }
                    catch (Exception) { }
                }
            }
            return btrId;
        }

        // ---------------------------------------------------------------- 中部切片

        /// <summary>
        /// 用「过 planePoint、法向 planeNormal 的平面」把一根料剖成两段，各造一个块定义。
        ///
        /// 局部坐标：几何和平面都在引擎的局部系里（剖面左下角 (0,0)，沿 +Z 拉料长），
        /// 所以调用方只要把铰边/法向换算到局部再传进来，这里一个矩阵都不用管。
        /// 两段都留着 —— 用户要的是「切开看剖面」，不是把谁切掉。
        ///
        /// 切完把每段的面重新刷一遍：布尔出来的新实体会丢掉原来的面级颜色，
        /// 不刷的话切开就是两坨灰的，看不出哪是侧壁、哪是空腔。
        /// </summary>
        public static bool BuildSplitDefinitions(
            Database db, Transaction tr, AssetDef a, MemberParams p,
            Point3d planePoint, Vector3d planeNormal,
            List<string> warns, out ObjectId defA, out ObjectId defB)
        {
            defA = ObjectId.Null;
            defB = ObjectId.Null;

            if (a == null || p == null) return false;

            Vector3d n;
            try { n = planeNormal.GetNormal(); }
            catch (Exception) { return false; }

            List<int> partOfSolid;
            List<Solid3d> solids = BuildSolids(db, tr, a, p, warns, out partOfSolid);
            if (solids.Count == 0) return false;

            Solid3d boxA = null, boxB = null;
            List<Solid3d> sa = new List<Solid3d>(), sb = new List<Solid3d>();
            List<int> pa = new List<int>(), pb = new List<int>();
            try
            {
                boxA = HalfSpaceBox(planePoint, n, +1.0, p.Length);
                boxB = HalfSpaceBox(planePoint, n, -1.0, p.Length);
                if (boxA == null || boxB == null) return false;

                IntersectAll(solids, partOfSolid, boxA, sa, pa, warns);
                IntersectAll(solids, partOfSolid, boxB, sb, pb, warns);
            }
            finally
            {
                if (boxA != null) { try { boxA.Dispose(); } catch { } }
                if (boxB != null) { try { boxB.Dispose(); } catch { } }
                for (int i = 0; i < solids.Count; i++)
                    if (solids[i] != null && !solids[i].IsDisposed)
                        try { solids[i].Dispose(); } catch { }
            }

            if (sa.Count == 0 || sb.Count == 0)
            {
                for (int i = 0; i < sa.Count; i++) try { sa[i].Dispose(); } catch { }
                for (int i = 0; i < sb.Count; i++) try { sb[i].Dispose(); } catch { }
                if (warns != null) warns.Add("这一刀只切到了料的一边 —— 切面没有真正穿过这根料。");
                return false;
            }

            defA = MakePieceDefinition(db, tr, a, p, sa, pa, planePoint, n, "_切A", warns);
            defB = MakePieceDefinition(db, tr, a, p, sb, pb, planePoint, n, "_切B", warns);
            return defA != ObjectId.Null && defB != ObjectId.Null;
        }

        /// <summary>
        /// 半个空间，做成一个足够厚的盒子：从平面往 side 方向长 1 m 厚的料以外全是实心。
        /// 用盒子而不是无限平面，是因为 ACIS 的布尔要两个实心体。
        /// </summary>
        static Solid3d HalfSpaceBox(Point3d p, Vector3d n, double side, double lengthMm)
        {
            // 盒子边长跟着料走：1 km 的大盒子和 0.1 mm 的壁厚做布尔，ACIS 的容差会糊掉切面，
            // 切成斜角时最容易看出"切口不对"。留 10 倍料长的余量就够了。
            double T = Math.Max(1000.0, 10.0 * (Math.Abs(lengthMm) + 100.0));
            Vector3d dir = n.GetNormal();
            Vector3d ax = Math.Abs(dir.Z) > 0.9 ? Vector3d.XAxis : Vector3d.ZAxis;
            Vector3d u, v;
            try
            {
                u = dir.CrossProduct(ax).GetNormal();
                v = dir.CrossProduct(u).GetNormal();
            }
            catch (Exception) { return null; }

            try
            {
                Solid3d s = new Solid3d();
                s.CreateBox(T, 4.0 * T, 4.0 * T);

                Point3d c = new Point3d(
                    p.X + dir.X * side * T * 0.5,
                    p.Y + dir.Y * side * T * 0.5,
                    p.Z + dir.Z * side * T * 0.5);

                s.TransformBy(Matrix3d.AlignCoordinateSystem(
                    Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis,
                    c, dir, u, v));
                return s;
            }
            catch (Exception) { return null; }
        }

        /// <summary>把每个部件实体和一把刀求交，结果按部件序号收集起来。</summary>
        static void IntersectAll(List<Solid3d> solids, List<int> partOfSolid, Solid3d tool,
                                 List<Solid3d> outp, List<int> outpart, List<string> warns)
        {
            for (int i = 0; i < solids.Count; i++)
            {
                Solid3d s = solids[i];
                if (s == null || s.IsDisposed) continue;

                Solid3d clone = null, toolClone = null;
                try
                {
                    clone = (Solid3d)s.Clone();
                    toolClone = (Solid3d)tool.Clone();
                    clone.BooleanOperation(BooleanOperationType.BoolIntersect, toolClone);
                    toolClone = null;                 // 布尔成功，刀已被吃掉

                    if (clone == null || clone.IsNull) { try { clone.Dispose(); } catch { } continue; }

                    // 图层沿用原部件：爆炸/图层隔离的时候还能对上号。
                    try { clone.Layer = s.Layer; } catch { }
                    outp.Add(clone);
                    outpart.Add((partOfSolid != null && i < partOfSolid.Count) ? partOfSolid[i] : -1);
                    clone = null;                     // 交给调用方
                }
                catch (Exception ex)
                {
                    if (warns != null) warns.Add("普通剖切时有一个部件没切出来：" + ex.Message);
                }
                finally
                {
                    if (clone != null) { try { clone.Dispose(); } catch { } }
                    if (toolClone != null) { try { toolClone.Dispose(); } catch { } }
                }
            }
        }

        /// <summary>把一段料做成块定义（名字 = 原定义名 + 后缀，重名自动加号）。</summary>
        static ObjectId MakePieceDefinition(Database db, Transaction tr, AssetDef a, MemberParams p,
                                            List<Solid3d> pieces, List<int> parts,
                                            Point3d planePoint, Vector3d planeNormal,
                                            string suffix, List<string> warns)
        {
            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);

            string baseName = p.BlockName() + suffix;
            string name = baseName;
            int k = 2;
            while (bt.Has(name)) { name = baseName + "_" + k; k++; }

            BlockTableRecord btr = new BlockTableRecord();
            btr.Name = name;
            btr.Origin = Point3d.Origin;

            bt.UpgradeOpen();
            ObjectId btrId = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);

            for (int i = 0; i < pieces.Count; i++)
            {
                Solid3d s = pieces[i];
                btr.AppendEntity(s);
                tr.AddNewlyCreatedDBObject(s, true);

                int pi = (parts != null && i < parts.Count) ? parts[i] : -1;
                if (pi < 0 || pi >= a.Parts.Count) continue;

                string sec = SectionHex(a, pi);
                try { FacePainter.Paint(s, a.Parts[pi].Contour, ExteriorHex(tr, db, a, pi), sec); }
                catch (Exception) { }
                // 切面最后覆盖成银的：它不在剖面轮廓上，2D 分类认不出来。
                try { FacePainter.PaintPlane(s, planePoint, planeNormal, sec, 0.8); }
                catch (Exception) { }
            }
            return btrId;
        }

        /// <summary>块定义里的实体个数（诊断用；块定义不存在返回 -1）。</summary>
        public static int DefinitionSolidCount(Database db, Transaction tr, string name, out int solidCount)
        {
            solidCount = 0;
            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (!bt.Has(name)) return -1;
            BlockTableRecord btr = (BlockTableRecord)tr.GetObject(bt[name], OpenMode.ForRead);
            foreach (ObjectId id in btr)
            {
                if (tr.GetObject(id, OpenMode.ForRead) is Solid3d) solidCount++;
            }
            return solidCount;
        }

        /// <summary>
        /// 没人用的块定义顺手删掉。做法：先看引用数，0 才删。
        /// 不删的话块列表会随着「改长度 → 改回来」越积越多，用户翻块列表就找不到东西了。
        /// 先判引用再删，不能反过来 —— 删掉还在用的定义会把图上的构件变成空块。
        /// </summary>
        public static bool TryEraseIfUnused(Database db, Transaction tr, string name, out string note)
        {
            note = "";
            if (string.IsNullOrEmpty(name)) return false;
            if (!name.StartsWith(MemberParams.BlockPrefix, StringComparison.Ordinal)) return false;

            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (!bt.Has(name)) return false;

            BlockTableRecord btr = (BlockTableRecord)tr.GetObject(bt[name], OpenMode.ForRead);
            ObjectIdCollection refs = btr.GetBlockReferenceIds(true, true);
            if (refs != null && refs.Count > 0) return false;

            try
            {
                btr.UpgradeOpen();
                btr.Erase();
                note = "已清理没人引用的块定义 " + name;
                return true;
            }
            catch (Exception ex)
            {
                note = "清理块定义 " + name + " 失败：" + ex.Message;
                return false;
            }
        }

        // ------------------------------------------------------------------ 几何

        /// <summary>
        /// 按参数造出一根料的全部实体（局部坐标：剖面左下角 (0,0)，+Z 为料长方向）。
        ///
        /// 造的顺序是有讲究的：先本体 → 再挖空腔 → 最后切两端。
        /// 空腔必须在切角之前挖：切角的刀是从外面削进来的，先切后挖会让空腔的
        /// 布尔工件和切面重合，AutoCAD 在这种共面情况下结果不稳定。
        /// </summary>
        static List<Solid3d> BuildSolids(Database db, Transaction tr, AssetDef a, MemberParams p,
                                        List<string> warns, out List<int> partOfSolid)
        {
            List<Solid3d> result = new List<Solid3d>();
            partOfSolid = new List<int>();
            if (a == null || a.Parts == null) return result;

            // 部件图层名来自资产文件（可能是在**另一张图**里导出的）。当前图里没有这个图层时
            // 直接赋值会抛 eKeyNotFound —— 那是「换张图重算就报错」的老坑，所以先查表。
            LayerTable lt = null;
            try { lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead); } catch { }

            double L = p.Length;
            if (L <= 0)
            {
                if (warns != null) warns.Add("料长必须为正，当前 " + L + "。");
                return result;
            }

            // ---- 剖面方向：只认标准 XY 平面 ----
            // 剖面是施工图里量出来的 2D 图元，法向就是 +Z。法向不是 +Z 的情形
            // （剖面画在竖直面上）照样能拉，但「拉向哪边」会反，这里明说一句，
            // 不做静默的镜像 —— 镜像过的型材看起来是对的，实际是错的。
            double nz = a.NormalZ;
            double nlen = Math.Sqrt(a.NormalX * a.NormalX + a.NormalY * a.NormalY + nz * nz);
            if (nlen > 1e-9 && Math.Abs(nz / nlen - 1.0) > 1e-3 && warns != null)
            {
                warns.Add("剖面法向是 (" + N(a.NormalX) + ", " + N(a.NormalY) + ", " + N(a.NormalZ)
                        + ")，不是标准 +Z，已按 +Z 处理 —— 若拉出来的料方向是反的，"
                        + "请把剖面旋转到世界 XY 平面上重新用 WS_ASSET 导出。");
            }

            // ---- 剖面简化（可选）----
            // 走 ProfileSimplify 自己的整套兜底：它每改一步都校验「结构不变 + 不自交 +
            // 面积不超差」，任何一项不过就整环退回原始轮廓。这里只管接结果。
            List<ContourData> contours = new List<ContourData>();
            for (int i = 0; i < a.Parts.Count; i++)
            {
                ContourData c = a.Parts[i].Contour;
                if (c == null) { contours.Add(null); continue; }

                if (p.Lod <= 0) { contours.Add(c); continue; }

                SimplifyReport rep;
                ContourData sc = ProfileSimplify.SimplifyAll(c, new SimplifyOptions(), out rep);
                if (sc == null) { contours.Add(c); continue; }
                if (rep != null && !rep.Ok && warns != null && rep.Text != null && rep.Text.Length > 0)
                    warns.Add(rep.Text);
                contours.Add(sc);
            }

            // ---- 本体 + 空腔 ----
            // solidOf[i] 对应「第 i 个部件的外环实体」；空腔按 Parent 链找到它归属的外环。
            List<Solid3d> partSolid = new List<Solid3d>();
            List<int> partOf = new List<int>();

            for (int pi = 0; pi < a.Parts.Count; pi++)
            {
                ContourData c = contours[pi];
                if (c == null || !c.IsValid) continue;

                // 每一圈先各自挤出成独立实体，最后再按嵌套关系做减。
                // 不按「外环套内环一次性挤出」的原因是：一个部件可能有多个外环
                // （比如被胶条隔开的两块铝），一次性挤出会造出一个假的连通体。
                Dictionary<int, Solid3d> byLoop = new Dictionary<int, Solid3d>();
                string exterior = ExteriorHex(tr, db, a, pi);
                Color appearance = ColorUtil.FromHex(exterior);
                for (int li = 0; li < c.Loops.Count; li++)
                {
                    ContourLoop loop = c.Loops[li];
                    if (loop.IsHole) continue;
                    if (loop.Count < 3) continue;
                    Solid3d s = ExtrudeLoop(loop, L, a.Parts[pi].Layer, pi, lt, warns, appearance);
                    if (s == null) continue;
                    byLoop[li] = s;
                }
                if (byLoop.Count == 0) continue;

                // 空腔减掉。
                for (int li = 0; li < c.Loops.Count; li++)
                {
                    ContourLoop hole = c.Loops[li];
                    if (!hole.IsHole || hole.Count < 3) continue;

                    int owner = NearestOuter(c, li);
                    Solid3d host;
                    if (owner < 0 || !byLoop.TryGetValue(owner, out host))
                    {
                        if (warns != null)
                            warns.Add("部件 " + a.Parts[pi].Layer + " 第 " + (li + 1)
                                    + " 圈空腔找不到外环，已跳过。");
                        continue;
                    }
                    Subtract(hole, L, host, warns);
                }

                foreach (KeyValuePair<int, Solid3d> kv in byLoop)
                {
                    partSolid.Add(kv.Value);
                    partOf.Add(pi);
                }
            }

            if (partSolid.Count == 0) return result;

            // ---- 两端切角 ----
            if (p.HasCut) ApplyCuts(a, p, partSolid, partOf, warns);

            result.AddRange(partSolid);
            partOfSolid.AddRange(partOf);
            return result;
        }

        /// <summary>沿环的 Parent 链往上找最近的外环下标。找不到返回 -1。</summary>
        static int NearestOuter(ContourData c, int loopIndex)
        {
            int guard = 0;
            int cur = loopIndex;
            while (cur >= 0 && cur < c.Loops.Count && guard++ < 64)
            {
                int par = c.Loops[cur].Parent;
                if (par < 0 || par >= c.Loops.Count) return -1;
                if (!c.Loops[par].IsHole) return par;
                cur = par;
            }
            return -1;
        }

        /// <summary>
        /// 一个部件的「外观色」= Z 向侧壁的颜色。
        ///
        /// 第一优先是**来源图层的颜色**（用户 2026-12-13：按照平面图层线段的颜色）：
        /// 平面图里画型材的人已经用图层把材料分了类，那套颜色就是他们要的立面颜色。
        /// 取不到（图层不在本图 / 颜色是随层或 7 号白 / 索引色转不了 RGB）再退到
        /// 资产里这个分类的立面颜色。都拿不到返回空串，实体保持随层。
        /// </summary>
        static string ExteriorHex(Transaction tr, Database db, AssetDef a, int partIndex)
        {
            if (a == null || partIndex < 0 || partIndex >= a.Parts.Count) return "";

            string hex = LayerHex(tr, db, a.Parts[partIndex].Layer);
            if (!string.IsNullOrEmpty(hex)) return hex;

            ClassProp cp = a.FindClass(a.Parts[partIndex].ClassCode);
            if (cp == null) return "";
            return Materials.Appearance(cp.Material, cp.FaceColor, false);
        }

        /// <summary>图层的真彩色。索引色只在能读出 RGB 时用，读不到返回空串。</summary>
        static string LayerHex(Transaction tr, Database db, string layer)
        {
            if (string.IsNullOrEmpty(layer)) return "";
            try
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (lt == null || !lt.Has(layer)) return "";
                LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(lt[layer], OpenMode.ForRead);
                if (ltr == null) return "";

                Color c = ltr.Color;
                if (c == null) return "";

                // 随层/随块/7 号白都不代表「用户挑过的颜色」，不能拿来当立面色。
                if (c.IsByLayer || c.IsByBlock || c.IsNone) return "";
                short aci = c.ColorIndex;
                if (aci == 7 || aci <= 0) return "";

                // 真彩色直接读；索引色在宿主内通常也能读到 RGB，读不到就放弃。
                return ColorHex.ToHex(c.Red, c.Green, c.Blue);
            }
            catch (Exception) { return ""; }
        }

        /// <summary>截面色 = 端面/切面/空腔壁的颜色（默认银）。永远有值，Appearance 兜底。</summary>
        static string SectionHex(AssetDef a, int partIndex)
        {
            if (a == null || partIndex < 0 || partIndex >= a.Parts.Count)
                return Materials.Appearance("铝", "", true);
            ClassProp cp = a.FindClass(a.Parts[partIndex].ClassCode);
            if (cp == null) return Materials.Appearance("铝", "", true);
            return Materials.Appearance(cp.Material, cp.SectionColor, true);
        }

        /// <summary>把一个环挤出成实体。失败返回 null（调用方只记提示，不中断）。</summary>
        static Solid3d ExtrudeLoop(ContourLoop loop, double L, string layer, int partIndex,
                                   LayerTable lt, List<string> warns, Color appearance)
        {
            Region r = LoopToRegion(loop, layer);
            if (r == null)
            {
                if (warns != null)
                    warns.Add("部件 " + layer + "（第 " + (partIndex + 1) + " 个）有一圈轮廓造面失败，已跳过。");
                return null;
            }
            try
            {
                Solid3d s = new Solid3d();
                s.CreateExtrudedSolid(r, new Vector3d(0, 0, L), new SweepOptions());
                if (!string.IsNullOrEmpty(layer) && lt != null && lt.Has(layer)) s.Layer = layer;
                // 外观颜色：显式颜色会盖住图层色 —— 这正是要的。
                // 装配图里一根料和胶条要一眼分得开，而图层色常被画图的人统一成一种。
                if (appearance != null) { try { s.Color = appearance; } catch { } }
                return s;
            }
            catch (Exception ex)
            {
                if (warns != null) warns.Add("部件 " + layer + " 挤出失败：" + ex.Message);
                return null;
            }
            finally
            {
                try { r.Dispose(); } catch { }
            }
        }

        /// <summary>
        /// 从实体里挖掉一个空腔。
        /// 工件要比本体在 Z 向上下都多出一点：正好一样长的话两个体的端面共面，
        /// AutoCAD 的布尔在这种退化情形下会偶发算错（有时直接失败、有时留一层薄壳）。
        /// </summary>
        static void Subtract(ContourLoop hole, double L, Solid3d host, List<string> warns)
        {
            Region r = LoopToRegion(hole, null);
            if (r == null) return;

            double margin = Math.Max(1.0, Math.Min(20.0, L * 0.02));
            Solid3d tool = null;
            try
            {
                tool = new Solid3d();
                tool.CreateExtrudedSolid(r, new Vector3d(0, 0, L + 2.0 * margin), new SweepOptions());
                tool.TransformBy(Matrix3d.Displacement(new Vector3d(0, 0, -margin)));
                host.BooleanOperation(BooleanOperationType.BoolSubtract, tool);
                tool = null;   // 布尔成功后工件已被消耗，不要再动它
            }
            catch (Exception ex)
            {
                if (warns != null) warns.Add("挖空腔失败：" + ex.Message);
            }
            finally
            {
                try { r.Dispose(); } catch { }
                if (tool != null) { try { tool.Dispose(); } catch { } }
            }
        }

        static Region LoopToRegion(ContourLoop loop, string layer)
        {
            int n = loop.Count;
            if (n < 3) return null;
            Point2d[] pts = new Point2d[n];
            double[] bul = new double[n];
            for (int i = 0; i < n; i++)
            {
                pts[i] = new Point2d(loop.X(i), loop.Y(i));
                bul[i] = loop.B(i);
            }
            // 局部坐标 foothold 就是 (0,0)：剖面在导出资产时已经被挪到左下角为原点。
            return AssetCommands.BuildRegion(pts, bul, 0.0, layer, Matrix3d.Identity);
        }

        /// <summary>
        /// 把 CutPlanner 规划出来的刀体施加到实体上。
        ///
        /// 刀体的坐标系和本体完全一致（都在这根料的局部坐标里：x = 跨切轴、y = 沿切轴、
        /// z = 料长 0..L），所以这里不需要任何换算，照规划结果摆盒子就行。
        /// </summary>
        static void ApplyCuts(AssetDef a, MemberParams p, List<Solid3d> solids, List<int> partOfSolid,
                              List<string> warns)
        {
            // 切角轴只在老的「角度」模式里有意义（角度模式是在「沿 V」这个假设下推的公式）；
            // 切面模式直接用剖面内的铰边，跟 CutAxis 无关，所以那种情况不必报警。
            bool anyAngle = (p.LeftMode == CutMode.Angle || p.RightMode == CutMode.Angle);
            if (anyAngle && a.CutAxis != 1 && warns != null)
            {
                warns.Add("资产的切角轴是 " + a.CutAxis + "（沿 U），本版角度切角按沿 V 处理 —— "
                        + "切角方向可能与预期垂直。请用 WS_ASSET 重新导出该资产，"
                        + "或改用切面模式（WS_CUT 里按 P 选一条边定义切面，不受这个限制）。");
            }

            CutPlan plan = CutPlanner.Plan(a, p.ToInst(), 5.0);
            for (int i = 0; i < plan.Notes.Count; i++)
                if (warns != null) warns.Add(plan.Notes[i]);
            if (!plan.Ok || (plan.Cutters.Count == 0 && plan.Prisms.Count == 0)) return;

            for (int ci = 0; ci < plan.Cutters.Count; ci++)
                ApplyTool(MakeCutterBox(plan.Cutters[ci]), "盒刀", a, solids, partOfSolid, warns);
            for (int pi = 0; pi < plan.Prisms.Count; pi++)
                ApplyTool(MakeCutterPrism(plan.Prisms[pi]), "四边形刀", a, solids, partOfSolid, warns);
        }

        /// <summary>把一把刀（盒或棱柱）减到所有参与切角的实体上。</summary>
        static void ApplyTool(Solid3d tool, string label, AssetDef a,
                              List<Solid3d> solids, List<int> partOfSolid, List<string> warns)
        {
            if (tool == null) return;
            bool used = false;
            for (int si = 0; si < solids.Count; si++)
            {
                Solid3d s = solids[si];
                if (s == null || s.IsDisposed) continue;

                // 只切参与切角的部件（铝切、胶条/毛条不切）。
                ClassProp cp = a.FindClass(a.Parts[partOfSolid[si]].ClassCode);
                if (cp != null && !cp.ParticipatesCut) continue;

                try
                {
                    Solid3d clone = (Solid3d)tool.Clone();
                    try
                    {
                        s.BooleanOperation(BooleanOperationType.BoolSubtract, clone);
                    }
                    finally
                    {
                        try { clone.Dispose(); } catch { }
                    }
                    used = true;
                }
                catch (Exception ex)
                {
                    if (warns != null)
                        warns.Add("切角布尔失败（第 " + (si + 1) + " 个实体）：" + ex.Message);
                }
            }
            if (!used && warns != null)
                warns.Add("有一把" + label + "没有作用到任何实体上（可能整件料都不参与切角）。");
            try { tool.Dispose(); } catch { }
        }

        /// <summary>
        /// 四边形刀体：四角 → 闭合线 → Region → 沿去料方向拉伸成实体。
        /// 用 Region 而不是直接造 Solid，是因为四边形是任意方向的凸多边形，
        /// 没有现成的 CreateBox/CreateWedge 能表达。
        /// </summary>
        static Solid3d MakeCutterPrism(CutterPrism cp)
        {
            if (cp == null) return null;
            DBObjectCollection segs = new DBObjectCollection();
            DBObjectCollection regs = null;
            Region region = null;
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    int j = (i + 1) % 4;
                    segs.Add(new Line(
                        new Point3d(cp.Base[i * 3 + 0], cp.Base[i * 3 + 1], cp.Base[i * 3 + 2]),
                        new Point3d(cp.Base[j * 3 + 0], cp.Base[j * 3 + 1], cp.Base[j * 3 + 2])));
                }
                regs = Region.CreateFromCurves(segs);
                if (regs == null || regs.Count == 0) return null;
                region = regs[0] as Region;
                if (region == null) return null;

                Solid3d solid = new Solid3d();
                Vector3d dir = new Vector3d(cp.Dir[0], cp.Dir[1], cp.Dir[2]);
                solid.CreateExtrudedSolid(region, dir * cp.Depth, new SweepOptions());
                return solid;
            }
            catch
            {
                return null;
            }
            finally
            {
                for (int i = 0; i < segs.Count; i++) { try { segs[i].Dispose(); } catch { } }
                if (regs != null) for (int i = 0; i < regs.Count; i++) { try { regs[i].Dispose(); } catch { } }
                if (region != null) { try { region.Dispose(); } catch { } }
            }
        }

        static Solid3d MakeCutterBox(CutterBox cb)
        {
            if (cb == null) return null;
            try
            {
                Solid3d box = new Solid3d();
                box.CreateBox(cb.Size[0], cb.Size[1], cb.Size[2]);
                double rad = cb.RotDeg * Math.PI / 180.0;
                Vector3d axis = new Vector3d(cb.Axis[0], cb.Axis[1], cb.Axis[2]);
                box.TransformBy(Matrix3d.Rotation(rad, axis, Point3d.Origin));
                box.TransformBy(Matrix3d.Displacement(
                    new Vector3d(cb.Center[0], cb.Center[1], cb.Center[2])));
                return box;
            }
            catch
            {
                return null;
            }
        }

        static string N(double v)
        {
            return v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
