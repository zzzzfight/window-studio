// WindowStudio 插件 · 命令层：WS_ASSET（数字资产导入）
//
// 这条命令是「数字资产」这条线的入口。它做五件事：
//   1. 让用户选剖面（Region / 闭合多段线，也支持已经手工 EXPLODE 出来的线、弧、样条）
//   2. 按图层名自动分类（铝材 / 胶条 / 毛条 / 隔热条 / 玻璃 / 五金 / 钢 / 隔音棉…）
//   3. 把每件的轮廓提成中性表示 (x, y, bulge)，并做面积交叉校验
//   4. 沿法向拉伸成 3D 实体（跳过「只记录不出实体」的分类，如隔音棉），并按材料把实体编成一组
//   5. 导出 <图纸目录>\<编号>.wsasset.json —— 这个文件才是资产的本体
//
// 分层纪律（用户明确要求过）：命令 = 交互外壳，内核 = 纯函数。
// 本文件里的几何/数据全部来自 WindowStudio.Core 与 WindowStudio.Cad.ContourExtract，
// 它们不碰 Editor、不弹提示；将来面板（PaletteSet）要复用同一条路径，只是换成控件收集参数。
//
// 一条重要的不变式：实体是**从原剖面沿 +法向单向拉出来的**，不做居中。
// 这样「切回 XY 视角看到的永远是原图」自动成立（用户提的硬要求）。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using WindowStudio.Core;

namespace WindowStudio.Cad
{
    public class AssetCommands
    {
        /// <summary>
        /// 选件过滤：认 Region、多段线、块参照、图案填充，**以及散段**（LINE/ARC/CIRCLE/SPLINE/ELLIPSE）。
        ///
        /// 0.6.3 及以前散段被挡在这里，注释的理由是「收了也拉不出来」。0.6.4 补上了那一
        /// 步（第 4b 步：按图层交给 <c>Region.CreateFromCurves</c> 缝成真面域），所以散段
        /// 现在必须**放进来** —— 挡在最外层的话，用户框选了自己画的线，AutoCAD 会静默丢掉，
        /// 插件连「我看到几件散段、缝成了几个面域」都说不出口，就又回到「没生效」那种猜谜。
        ///
        /// 多段线本来就放行（闭合与否由后面的逻辑分流：闭合的直接用，没闭合的进 4b 缝）。
        /// </summary>
        // 允许的实体类型。INSERT（块参照）和 HATCH（图案填充）也要放进来 ——
        // 选择过滤器在最外层生效：不在这里的类型，AutoCAD 会静默丢掉，
        // 连一句「跳过了什么」都轮不到我们说。
        // 0.5.0 把 INSERT/HATCH 挡在门外，块参照根本没进过插件，用户看到的就是「没生效」。
        // HATCH 放进来**不是为了拿它当材料**，而是为了能明确说一句「跳过了 N 个填充」——
        // 让它在过滤阶段静默消失，用户就又只能猜了。填充默认只当装饰（见第 4a-2 步）。
        // 0.6.4 补进散段：LINE/ARC/CIRCLE/SPLINE/ELLIPSE —— 见第 4b 步的缝合前处理。
        const string FilterTypes = "REGION,LWPOLYLINE,INSERT,HATCH,LINE,ARC,CIRCLE,SPLINE,ELLIPSE";

        /// <summary>
        /// 本文件编译出来的版本号。命令一进来就把它连同程序集的实际路径打出来 ——
        /// 这是唯一能确定「AutoCAD 内存里跑的是哪一份 DLL」的办法
        /// （bundle 目录名、清单版本号都只是磁盘上的事实，说明不了已载入的那一个）。
        /// </summary>
        public const string VersionTag = "0.12.0";

        [CommandMethod("WS_ASSET")]
        public void WsAsset()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            // ---------------------------------------------------------- 0. 自报家门
            // 0.5.0 那次「没生效」白耗了一整轮来回，就因为分不清用户跑的是哪一份。
            // 这行输出把这件事变成一眼就能看死的证据。
            // 0.6.2 起再加一条：本条命令**只增不改**——选中的 2D 原图（面域/多段线/块参照/
            // 图案填充）全部保留原样，临时拆出来的克隆件在写文件前统一擦掉。
            string selfPath = "";
            try { selfPath = System.Reflection.Assembly.GetExecutingAssembly().Location; } catch { }
            ed.WriteMessage("\n========== WindowStudio " + VersionTag + " ==========");
            ed.WriteMessage("\n程序集：" + (selfPath.Length > 0 ? selfPath : "（取不到路径）"));

            // ---------------------------------------------------------- 1. 选件
            PromptSelectionResult sel;
            try
            {
                TypedValue[] filter = new TypedValue[] {
                    new TypedValue((int)DxfCode.Start, FilterTypes)
                };
                ed.WriteMessage("\n选择构成这个型材剖面的对象"
                              + "（面域、多段线、块参照、图案填充，或者单纯用直线/圆弧画的轮廓都行）。");
                sel = ed.GetSelection(new SelectionFilter(filter));
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\n选择失败：" + ex.Message);
                return;
            }
            if (sel.Status != PromptStatus.OK || sel.Value == null || sel.Value.Count == 0)
            {
                ed.WriteMessage("\n没有选中任何对象，已取消。");
                return;
            }

            // ---------------------------------------------------------- 1b. 类型预检（事前确认）
            // 「实心 / 空心」只看对象所在的图层名（Classify.LayerType）。
            // 先把判定结果列出来、让用户点一次头再动手 —— 上一轮「挖不动」的坑，
            // 根源就是程序自己决定了却没告诉用户。这一步是那条经验的制度化。
            if (!ConfirmTypes(ed, db, sel.Value.GetObjectIds())) return;

            // ---------------------------------------------------------- 2. 参数
            PromptDoubleOptions pdo = new PromptDoubleOptions("\n默认长度（每根材料沿法向拉多长）<1500>: ");
            pdo.DefaultValue = 1500.0;
            pdo.UseDefaultValue = true;
            pdo.AllowNegative = false;
            pdo.AllowZero = false;
            pdo.AllowNone = false;
            PromptDoubleResult pdr = ed.GetDouble(pdo);
            if (pdr.Status != PromptStatus.OK)
            {
                ed.WriteMessage("\n已取消。");
                return;
            }
            double defLen = pdr.Value;

            string defCode = SafeCode(Path.GetFileNameWithoutExtension(doc.Name));
            string code = AskString(ed, "\n资产编号 <" + defCode + ">: ", defCode);
            string name = AskString(ed, "\n资产名称 <" + code + ">: ", code);

            AssetDef a = new AssetDef();
            a.Code = code;
            a.Name = name;
            a.DefaultLength = defLen;
            a.Classes = Classify.DefaultProps();

            StringBuilder warn = new StringBuilder();
            List<ObjectId> made = new List<ObjectId>();
            int skippedSolid = 0;
            int cutCount = 0;
            string savedPath = "";
            // 收成构件块之后回报用（块定义名 + 里面有几个实体）。
            string memberDefName = "";
            int memberSolidCount = 0;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = null;
                try
                {
                    space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                }
                catch (System.Exception ex)
                {
                    ed.WriteMessage("\n打不开当前空间（只读图纸？）：" + ex.Message);
                    return;
                }

                // ------------------------------------------------------ 3. 统一参考框架
                // 用选中集合里第一个「有确定法向」的实体定平面。剖面通常都画在世界 XY 平面上，
                // 所以绝大多数情况 n = +Z，ux/uy 就是 X/Y 轴。
                Vector3d normal = Vector3d.ZAxis;
                bool frameFound = false;
                ObjectId[] ids = sel.Value.GetObjectIds();
                for (int i = 0; i < ids.Length && !frameFound; i++)
                {
                    Entity e = tr.GetObject(ids[i], OpenMode.ForRead, false) as Entity;
                    if (e == null) continue;
                    if (e is Region || e is Polyline)
                    {
                        normal = ContourExtract.NormalOf(e);
                        frameFound = true;
                    }
                }
                if (!frameFound && ids.Length > 0)
                {
                    Entity e0 = tr.GetObject(ids[0], OpenMode.ForRead, false) as Entity;
                    if (e0 != null) normal = ContourExtract.NormalOf(e0);
                }
                Vector3d ux, uy;
                ContourExtract.MakeFrame(normal, out ux, out uy);

                // ------------------------------------------------------ 3b. 面域优先（用户定的规矩）
                // 「如果既有面域又有块参照，以面域优先；如果没有面域，那就直接用块参照里的实体。」
                // 规则本体在 Core/AssetPolicy.cs（可离线测试），这里只负责数数。
                int nOutline = 0, nBlockRefs = 0;
                for (int i = 0; i < ids.Length; i++)
                {
                    Entity e = tr.GetObject(ids[i], OpenMode.ForRead, false) as Entity;
                    if (e == null) continue;
                    if (e is BlockReference) { nBlockRefs++; continue; }
                    if (e is Region) { nOutline++; continue; }
                    Polyline plScan = e as Polyline;
                    if (plScan != null && plScan.Closed) nOutline++;
                }
                bool useBlocks = AssetPolicy.UseBlockReferences(nOutline);

                // ------------------------------------------------------ 4. 成组提取 + 判嵌套 + 组装部件
                // 关键：选中件必须**一起**提取，不能逐件拉伸。
                // 装配图常见画法「外形 Region 填平 + 空腔另画成几个 Region」下，
                // 逐件拉会把空腔也各拉成一根实心柱正好塞进腔里，结果是实心的（真机已踩到）。
                //
                // 4a. 先处理块参照（真机踩到：85 门槛里 4 块材料画成了块参照，旧版 IsSupported
                //     不认 → 报告里一句「跳过 BlockReference」→ 3D 上凭空少 4 块，用户完全
                //     不知道少了什么）。块里的几何在块坐标里，而且拉伸那一步
                //     （Solid3d.CreateExtrudedSolid）只要 Region 或闭合多段线，所以必须把块内
                //     能用的实体克隆出来、按 BlockTransform 搬到世界坐标顶上；一件都造不出来
                //     （块里只有散线或图案填充）就原样留着，让下面照常报「类型不支持」。
                //     **0.6.3 起由「面域优先」把关**：选中里有面域时块参照整轮不参与
                //     （见上面 3b，理由在 Core/AssetPolicy.cs）。
                List<Entity> ents = new List<Entity>();
                // 临时几何（块里拆出来的克隆件、从填充派生的面域）——**只当脚手架**：
                // 提取轮廓、挤出实体都要用到它们，用完（第 6b 步）就擦掉。
                // 目的：跑完 WS_ASSET 只多出 3D 实体和一个编组，2D 原图一件不动。
                List<Entity> scaffolding = new List<Entity>();
                List<Entity> fresh = new List<Entity>();   // 暂存（每个块/填充一份）
                int blocksExpanded = 0;  // 拆成功的块参照个数
                int fromBlocks = 0;      // 从块参照里拆出来的可剖面件数
                int hatchRegions = 0;    // 从图案填充派生出来的面域数
                int hatchSkipped = 0;    // 只跳过、不当材料的填充数
                int curveRegions = 0;    // 由散段（线/弧）缝出来的面域数
                for (int i = 0; i < ids.Length; i++)
                {
                    Entity e = tr.GetObject(ids[i], OpenMode.ForRead, false) as Entity;
                    if (e == null) continue;

                    BlockReference br = e as BlockReference;
                    if (br != null)
                    {
                        // 面域优先：这一轮有面域，块参照不参与（件数照样报，不闷声跳过）。
                        if (!useBlocks) continue;
                        int got = ExpandBlock(db, tr, space, br, fresh, warn, 0);
                        if (fresh.Count > 0)
                        {
                            scaffolding.AddRange(fresh);
                            ents.AddRange(fresh);
                            fresh.Clear();
                        }
                        if (got > 0) { blocksExpanded++; fromBlocks += got; continue; }
                    }

                    // 4a-2. 图案填充：**默认只跳过**（理由见 ExpandBlock 里同一段注释）。
                    //       例外还是那一条：填充**自己那一层**写明了是实心，才当材料用 ——
                    //       图层 0 的语义是「没说」，不算显式指定。
                    Hatch ha = e as Hatch;
                    if (ha != null)
                    {
                        if (Classify.LayerType(ha.Layer ?? "") == 2)
                        {
                            int got = ExpandHatch(tr, space, ha, Matrix3d.Identity, fresh, warn, ha.Layer);
                            if (fresh.Count > 0)
                            {
                                scaffolding.AddRange(fresh);
                                ents.AddRange(fresh);
                                fresh.Clear();
                            }
                            if (got > 0) { hatchRegions += got; continue; }
                        }
                        hatchSkipped++;
                        continue;
                    }

                    ents.Add(e);
                }
                // 注意：**块参照原件不删**。0.6.1 及以前这里会把它 Erase 掉（等于替你 EXPLODE），
                // 用户看到的就是「我的图怎么被改了」——而命令结尾还写着「原剖面未做任何改动」，
                // 自相矛盾。现在块里拆出来的件只当脚手架，第 6b 步统一擦掉，原图 100% 不动。
                // 面域优先 / 只有块参照 —— 两条都要出声，不能闷声少建几块。
                string rfNote = AssetPolicy.RegionFirstNote(nOutline, nBlockRefs);
                if (rfNote != null) warn.Append("\n  · " + rfNote);
                string fbNote = AssetPolicy.BlockRefFallbackNote(nOutline, nBlockRefs);
                if (fbNote != null) warn.Append("\n  · " + fbNote);
                if (blocksExpanded > 0)
                    warn.Append("\n  · 从 " + blocksExpanded + " 个块参照里拆出 " + fromBlocks
                              + " 件能当剖面的几何（**块参照原件保留在图上，一件都没删**）。");
                if (hatchRegions > 0)
                    warn.Append("\n  · 从图案填充派生出了 " + hatchRegions + " 个面域（填充本身也没动）。");
                if (hatchSkipped > 0)
                    warn.Append("\n  · 跳过了 " + hatchSkipped + " 个图案填充：填充只当装饰，不当材料。"
                              + "若某个填充才是材料的表达，把它移到 `实心` 图层（例如 `实心-铝`）再跑一次。");

                // ------------------------------------------------------ 4b. 散段 → 面域
                // 「剖面是单纯用直线画的」以前一路走不通：轮廓那一步能跨实体缝出闭环、
                // 面积也算得对，但**拉伸**那一步只认 Region 或闭合多段线，喂一条 Line
                // 进去必抛异常 —— 报告里只剩一句「拉伸失败」，3D 上就凭空少几块。
                // 现在把散段交给 AutoCAD 自己缝成真面域（Region.CreateFromCurves），
                // 后面全部走已经验证过的那条路（边界/嵌套/布尔减/拉伸都是现成的）。
                // 按图层分组是关键：同一层上的线通常就是同一个闭合环，而且「图层决定类型」
                // 这个前提也才成立（空心层上的线缝出来还在空心层 → 挖腔链路原样复用）。
                // 原曲线一件都不动；造出来的面域只当脚手架，第 6b 步统一擦掉。
                List<Entity> loose = new List<Entity>();
                for (int k = 0; k < ents.Count; k++)
                {
                    Entity le = ents[k];
                    if (le is Region) continue;
                    Polyline lp = le as Polyline;
                    if (lp != null) { if (!lp.Closed) loose.Add(le); continue; }
                    if (le is Line || le is Arc || le is Circle || le is Spline || le is Ellipse) loose.Add(le);
                }
                if (loose.Count > 0)
                {
                    int looseCount = loose.Count;
                    // **只把克隆件交出去缝**：原线是用户图上的东西，`DELOBJ` 之类的系统变量
                    // 或 API 自身的副作用都不该有机会碰它们。克隆件没进过数据库，缝完就 Dispose。
                    List<Entity> looseClones = new List<Entity>();
                    for (int k = 0; k < loose.Count; k++)
                    {
                        Entity lc = null;
                        try { lc = loose[k].Clone() as Entity; }
                        catch { }
                        if (lc != null) looseClones.Add(lc);
                    }
                    int cv = CurvesToRegions(tr, space, looseClones, fresh, warn, "选中");
                    for (int k = 0; k < looseClones.Count; k++)
                    {
                        try { if (!looseClones[k].IsDisposed) looseClones[k].Dispose(); }
                        catch { }
                    }
                    // 不管缝成没缝成，这些散段都不能再进轮廓那一步：缝成了是重复计算，
                    // 没缝成的也拉不出实体（留着只会多出几件假的「部件」和一片拉伸失败）。
                    for (int k = 0; k < loose.Count; k++) ents.Remove(loose[k]);
                    if (fresh.Count > 0)
                    {
                        ents.AddRange(fresh);
                        scaffolding.AddRange(fresh);
                        fresh.Clear();
                        curveRegions = cv;
                        warn.Append("\n  · 有 " + looseCount + " 件散段（直线/圆弧等）按图层缝成了 "
                                  + cv + " 个面域，已按面域处理（**原线一件没动**）。");
                    }
                }

                ContourExtract.GroupResult gr = ContourExtract.ExtractGrouped(ents, ux, uy, ContourExtract.DefaultTol);
                if (!gr.Ok)
                {
                    tr.Abort();
                    ed.WriteMessage("\n没能提出闭合轮廓，没有生成资产。");
                    if (gr.Error.Length > 0) ed.WriteMessage("\n  " + gr.Error);
                    for (int k = 0; k < gr.Notes.Count; k++) ed.WriteMessage("\n  · " + gr.Notes[k]);
                    // 上面攒的提示（块参照/图案填充/散段的处置结果）在这一步一样重要 ——
                    // 失败原因常常就写在里面，不能因为提前 return 就吞掉。
                    if (warn.Length > 0) ed.WriteMessage("\n" + warn.ToString());
                    ed.WriteMessage("\n");
                    return;
                }

                // 部件的切分 + 「哪一件是空腔、该从哪一件里减」必须**一次**算完：
                // Build 会把环的 Parent 改写成【部件内】下标，分两次调用就会查错宿主
                // （真机踩过：空腔的环被挂到别的环上 → 宿主查不到 → 一个空腔都挖不掉）。
                PartBuilder.Decision dec = PartBuilder.Decide(gr.Contour, gr.LoopOwners, gr.LoopLayers, ents.Count);
                bool[] isVoidEnt = dec.IsVoidEnt;
                int[] hostEnt = dec.HostEnt;
                PartBuilder.Result pb = dec.Parts;
                a.Parts = pb.Parts;

                // 每圈自己的 CAD 颜色（同层里不同颜色的多段线各自保留）：
                // 三维上色是「侧壁取最近那一圈的颜色」，所以要落到环上，再随资产存下去。
                for (int k = 0; k < gr.Contour.Loops.Count && k < gr.LoopColors.Count; k++)
                    gr.Contour.Loops[k].Color = gr.LoopColors[k];

                // ------------------------------------------------------ 5. 归一化到 (0,0)~(SpanU,SpanV)
                a.OriginU = gr.Contour.MinU;
                a.OriginV = gr.Contour.MinV;
                a.SpanU = gr.Contour.MaxU - gr.Contour.MinU;
                a.SpanV = gr.Contour.MaxV - gr.Contour.MinV;
                a.CutAxis = 1;                 // 默认：把剖面的「窄边」方向当作端部加工方向
                // 把剖面法向记下来：构件重算是在局部坐标里沿 +Z 拉的，法向不是 +Z 时
                // 方向会反，届时能拿这个值给出明确提示，而不是静默镜像。
                try
                {
                    Vector3d nrm = ux.CrossProduct(uy);
                    nrm = nrm.GetNormal();
                    a.NormalX = nrm.X; a.NormalY = nrm.Y; a.NormalZ = nrm.Z;
                }
                catch { a.NormalX = 0; a.NormalY = 0; a.NormalZ = 1; }

                gr.Contour.Translate(-a.OriginU, -a.OriginV);
                a.RecountProjectedSegments();

                for (int k = 0; k < gr.Notes.Count; k++) warn.Append("\n  · " + gr.Notes[k]);
                for (int k = 0; k < pb.Notes.Count; k++) warn.Append("\n  · " + pb.Notes[k]);

                ed.WriteMessage("\n识别到：选中 " + ents.Count + " 件 → 闭合环 " + gr.Contour.Loops.Count
                              + " 个（材料 " + (gr.Contour.Loops.Count - gr.Contour.HoleCount)
                              + "，空腔 " + gr.Contour.HoleCount + "），部件 " + a.Parts.Count
                              + " 个，净面积 " + Report.Fmt(a.ProjectedArea, 3) + " mm²。");

                // 逐件回报：判错时一眼能看出是哪一件、判成了什么。
                for (int i = 0; i < ents.Count; i++)
                {
                    int lc = 0;
                    double sumA = 0.0;
                    int dep = -1;
                    bool mixed = false;
                    for (int k = 0; k < gr.Contour.Loops.Count && k < gr.LoopOwners.Count; k++)
                    {
                        if (gr.LoopOwners[k] != i) continue;
                        lc++;
                        sumA += gr.Contour.Loops[k].Area;
                        if (dep < 0) dep = gr.Contour.Loops[k].Depth;
                        else if (dep != gr.Contour.Loops[k].Depth) mixed = true;
                    }
                    ed.WriteMessage("\n   [" + (i + 1) + "] 图层 \"" + (ents[i].Layer ?? "")
                                  + "\" 环 " + lc + " 个 面积 " + Report.Fmt(System.Math.Abs(sumA), 3)
                                  + " 深度 " + (mixed ? "多个" : dep.ToString())
                                  + " → " + (isVoidEnt[i] ? "空腔（要挖掉）" : "材料"));
                }

                // ------------------------------------------------------ 6. 拉伸 + 把空腔挖掉
                // 材料件各拉一根实体；空腔件也拉一根（当刀体），再从它所属的材料件里布尔减。
                Solid3d[] solidOfEnt = new Solid3d[ents.Count];

                for (int i = 0; i < ents.Count; i++)
                {
                    Entity e = ents[i];
                    if (e == null) continue;
                    if (!ContourExtract.IsSupported(e)) continue;
                    if (gr.OwnerFailed[i]) continue;

                    bool isVoid = isVoidEnt[i];
                    ClassProp cp = a.FindClass(Classify.Guess(e.Layer));
                    bool generates = (cp == null) || cp.GeneratesSolid;

                    if (!isVoid && !generates)
                    {
                        skippedSolid++;
                        continue;
                    }
                    if (isVoid && !generates) continue;   // 空腔本身被标成「不出实体」，那就连刀体也不做

                    try
                    {
                        Solid3d s = new Solid3d();
                        s.CreateExtrudedSolid(e, ContourExtract.NormalOf(e) * defLen, new SweepOptions());
                        s.Layer = e.Layer ?? "";   // 继承原图层 -> 保住按材料分色（WS_EXTRUDE 没做这件事）
                        // 再盖一层「分类立面色」：装配图里图层色常被统一成一种，
                        // 只有显式颜色才能让铝 / 胶条 / 玻璃一眼分开，且和三维构件同色。
                        Color app = ColorUtil.FromHex(
                            Materials.Appearance(cp == null ? "" : cp.Material,
                                                 cp == null ? "" : cp.FaceColor, false));
                        if (app != null) { try { s.Color = app; } catch { } }
                        space.AppendEntity(s);
                        tr.AddNewlyCreatedDBObject(s, true);
                        solidOfEnt[i] = s;
                        if (!isVoid) made.Add(s.ObjectId);
                    }
                    catch (System.Exception ex)
                    {
                        warn.Append("\n  · 拉伸失败（图层 " + (e.Layer ?? "") + "）：" + ex.Message);
                    }
                }

                for (int i = 0; i < ents.Count; i++)
                {
                    if (solidOfEnt[i] == null) continue;
                    if (!isVoidEnt[i]) continue;

                    int host = hostEnt[i];
                    if (host < 0 || host >= solidOfEnt.Length || solidOfEnt[host] == null)
                    {
                        warn.Append("\n  · 有 1 个空腔（图层 " + (ents[i].Layer ?? "")
                                  + "）没找到要减的材料件，没挖掉 —— 那根多余的实体已经替你删掉了。"
                                  + "（通常是包住它的那件没跟它一起选中，或者两件的类型判反了。）");
                        try { solidOfEnt[i].UpgradeOpen(); } catch { }
                        try { solidOfEnt[i].Erase(); } catch { }
                        solidOfEnt[i] = null;
                        continue;
                    }
                    try
                    {
                        solidOfEnt[host].BooleanOperation(BooleanOperationType.BoolSubtract, solidOfEnt[i]);
                        solidOfEnt[i] = null;   // 布尔减会把刀体吃掉，别再碰它
                        cutCount++;
                    }
                    catch (System.Exception ex)
                    {
                        warn.Append("\n  · 布尔减失败（空腔图层 " + (ents[i].Layer ?? "") + "）：" + ex.Message);
                    }
                }

                // ------------------------------------------------------ 6a. 收成一根「构件」
                // 0.7.0 起，拉伸出来的实体不再是散在图上的 3D 实体，而是收进**一个块定义**、
                // 图上只留一个块参照。原因是后面要能改料长 / 加切角：那些加工必须以
                // 「剖面 + 长度 + 切角」为参数重算，而散实体上没有任何地方能记住这三个数。
                // 收的方式是把已经造好的实体（连同挖空的布尔结果）整体搬到块定义的
                // 局部坐标系里，不重算 —— 前面那一整套边界情况（块参照、填充、散段缝合、
                // 空腔归属）不必再踩一遍。
                if (made.Count > 0)
                {
                    try
                    {
                        List<Solid3d> built = new List<Solid3d>();
                        for (int i = 0; i < made.Count; i++)
                        {
                            Solid3d s = tr.GetObject(made[i], OpenMode.ForRead) as Solid3d;
                            if (s != null) built.Add(s);
                        }

                        MemberParams mp = new MemberParams();
                        mp.AssetCode = a.Code;
                        mp.Length = defLen;
                        mp.Lod = 0;          // 首版一律用原始轮廓；改料长时可以再选简化

                        Point3d insertPos;
                        ObjectId defId = MemberStore.BuildDefinitionFromSolids(
                            db, tr, a, mp, built, ux, uy, warn, out insertPos);

                        if (defId != ObjectId.Null)
                        {
                            BlockReference br = new BlockReference(insertPos, defId);
                            space.AppendEntity(br);
                            tr.AddNewlyCreatedDBObject(br, true);
                            br.Layer = "0";
                            // 参数挂在参照上 —— 这一句是「以后还能改长度」的全部依据。
                            MemberStore.Write(br, mp, db, tr);

                            memberDefName = mp.BlockName();
                            memberSolidCount = built.Count;

                            // 散实体已经搬进块定义了，从图上撤掉，否则会和块参照里那份重影。
                            for (int i = 0; i < made.Count; i++)
                            {
                                try
                                {
                                    Entity e0 = tr.GetObject(made[i], OpenMode.ForWrite) as Entity;
                                    if (e0 != null && !e0.IsErased) e0.Erase();
                                }
                                catch { }
                            }
                        }
                        else
                        {
                            warn.Append("\n  · 没能收成构件块，3D 实体保持散件（不影响后续使用）。");
                        }
                    }
                    catch (System.Exception ex)
                    {
                        warn.Append("\n  · 收成构件块失败，3D 实体保持散件：" + ex.Message);
                    }
                }

                // ------------------------------------------------------ 6b. 清掉脚手架
                // 拆块 / 从填充派生面域造出来的中间几何，到这一步已经没用了（轮廓数据早就在内存里、
                // 实体也挤完了）。留着它们等于给你的图凭空加一堆线，所以擦掉。
                // 擦的**全是我们自己新建的对象**，你原来选的、画的，一件都不碰。
                for (int k = 0; k < scaffolding.Count; k++)
                {
                    try { scaffolding[k].UpgradeOpen(); } catch { }
                    try { scaffolding[k].Erase(); } catch { }
                }

                // ------------------------------------------------------ 7. 写资产文件
                savedPath = WriteAsset(doc, a, warn);

                tr.Commit();
            }

            // ---------------------------------------------------------- 8. 回报
            ed.WriteMessage("\n");
            ed.WriteMessage(Report.Join(Report.AssetReport(a)));
            if (warn.Length > 0) ed.WriteMessage("\n处理记录：" + warn.ToString());
            if (memberDefName.Length > 0)
            {
                ed.WriteMessage("\n生成构件 1 根：块定义「" + memberDefName + "」，内含实体 "
                              + memberSolidCount + " 个（挖掉空腔 " + cutCount
                              + " 个，跳过只记录 " + skippedSolid + " 个）。");
                ed.WriteMessage("\n         料长 " + Report.Fmt(defLen, 1) + " mm。"
                              + "改料长用 WS_LENGTH，加端部斜切用 WS_CUT，查参数用 WS_INFO。");
            }
            else
            {
                ed.WriteMessage("\n生成 3D 实体 " + made.Count + " 个，挖掉空腔 " + cutCount
                              + " 个，跳过（只记录不出实体）" + skippedSolid + " 个。");
            }
            if (cutCount == 0)
                ed.WriteMessage("\n⚠ 一个空腔都没挖掉。如果中间那些框本该是空心的，检查这两条："
                              + "\n   ① 外轮廓那一件有没有和它们一起选中？"
                              + "空腔必须跟包住它的外形在同一批选择里 —— 单选框是挖不动的，"
                              + "它们只会各自被拉成一根实心柱（看着就是实心的）。"
                              + "\n   ② 或者把那几个框放到 WS-VOID 图层：选中它们 → CHPROP → LA → 输 WS-VOID → 回车两下，"
                              + "再跑一次 WS_ASSET，就会强制当空腔挖掉。");
            if (savedPath.Length > 0)
                ed.WriteMessage("\n资产文件：" + savedPath);
            else
                ed.WriteMessage("\n⚠ 资产文件没写成功，请看上面的提示。");
            ed.WriteMessage("\n（你的 2D 原图一件没动：块参照、面域、图案填充都保留原样；"
                          + "只新增了一根构件块参照。按 F2 可看完整记录。）\n");
        }

        // ---------------------------------------------------------------- 辅助

        static string AskString(Editor ed, string prompt, string def)
        {
            try
            {
                PromptStringOptions pso = new PromptStringOptions(prompt);
                pso.AllowSpaces = true;
                pso.DefaultValue = def;
                pso.UseDefaultValue = true;
                PromptResult pr = ed.GetString(pso);
                if (pr.Status != PromptStatus.OK) return def;
                string s = pr.StringResult;
                if (s == null) return def;
                s = s.Trim();
                return (s.Length == 0) ? def : s;
            }
            catch
            {
                return def;
            }
        }

        /// <summary>
        /// 把一个图案填充的边界环变成**真面域**，塞进 sink，返回造出来的件数（0 = 没成）。
        ///
        /// Hatch 本身不是 Solid3d.CreateExtrudedSolid 认的东西，但它的环
        /// （<c>HatchLoop.Polyline</c>，一个 BulgeVertexCollection）直接以「顶点 + bulge」给出，
        /// 正是面域需要的形式。多段线外环做主体，其余环当内岛用 <c>Region.BooleanOperation</c>
        /// 挖掉 —— 一块填充出**一个带洞的面域**，而不是一堆互相重叠的面域
        /// （后者会让净面积虚高，装配图上填充常画在材料上面，尤其容易撞上）。
        ///
        /// 只接多段线环：从 Curve2d 反推圆弧的扫掠方向有歧义（正负 180° 附近判不出来），
        /// 与其猜，不如老实说这一环读不出来。
        /// </summary>
        static int ExpandHatch(Transaction tr, BlockTableRecord space, Hatch ha, Matrix3d xf,
                               List<Entity> sink, StringBuilder warn, string layer)
        {
            if (ha == null) return 0;
            int n = 0;
            try { n = ha.NumberOfLoops; } catch { return 0; }
            if (n <= 0) return 0;

            List<Point2d[]> loopPts = new List<Point2d[]>();
            List<double[]> loopBul = new List<double[]>();
            List<double> loopArea = new List<double>();
            List<bool> loopOuter = new List<bool>();
            int skipped = 0;

            for (int i = 0; i < n; i++)
            {
                HatchLoopTypes lt = HatchLoopTypes.Default;
                try { lt = ha.LoopTypeAt(i); } catch { }
                if ((lt & HatchLoopTypes.Textbox) != 0) continue;          // 文字外框不是轮廓
                if ((lt & HatchLoopTypes.NotClosed) != 0) { skipped++; continue; }

                HatchLoop hl = null;
                try { hl = ha.GetLoopAt(i); } catch { }
                if (hl == null) { skipped++; continue; }

                Point2d[] p; double[] b; double ar;
                if (!HatchLoopToLoop(hl, out p, out b, out ar)) { skipped++; continue; }
                loopPts.Add(p); loopBul.Add(b); loopArea.Add(ar);
                loopOuter.Add((lt & HatchLoopTypes.Outermost) != 0);
            }

            if (loopPts.Count == 0)
            {
                warn.Append("\n  · 有个图案填充（图层 " + (layer ?? "") + "）的边界读不出来"
                          + (skipped > 0 ? "（" + skipped + " 个环不是多段线环或没闭合）" : "")
                          + "，它没变成材料。");
                return 0;
            }

            // 哪个是外环：优先信 Outermost 标志，没有就取面积最大的那个
            int outer = 0;
            bool flagged = false;
            for (int i = 0; i < loopOuter.Count; i++)
                if (loopOuter[i]) { outer = i; flagged = true; break; }
            if (!flagged)
            {
                double best = -1.0;
                for (int i = 0; i < loopPts.Count; i++)
                    if (Math.Abs(loopArea[i]) > best) { best = Math.Abs(loopArea[i]); outer = i; }
            }

            Region main = BuildRegion(loopPts[outer], loopBul[outer], ha.Elevation, layer, xf);
            if (main == null)
            {
                warn.Append("\n  · 有个图案填充（图层 " + (layer ?? "") + "）的外环合不拢"
                          + "（边界自交或有缝），没变成材料。");
                return 0;
            }

            int holes = 0, lost = 0;
            for (int i = 0; i < loopPts.Count; i++)
            {
                if (i == outer) continue;
                Region hole = BuildRegion(loopPts[i], loopBul[i], ha.Elevation, layer, xf);
                if (hole == null) { lost++; continue; }
                try
                {
                    main.BooleanOperation(BooleanOperationType.BoolSubtract, hole);
                    holes++;
                }
                catch { lost++; }
                finally { try { hole.Dispose(); } catch { } }
            }
            if (lost > 0)
                warn.Append("\n  · 有个图案填充（图层 " + (layer ?? "") + "）里有 " + lost
                          + " 个内岛没能减掉（已减掉 " + holes + " 个），那一块面积会偏大，请手工核一下。");

            space.AppendEntity(main);
            tr.AddNewlyCreatedDBObject(main, true);
            sink.Add(main);
            return 1;
        }

        /// <summary>
        /// 把一个 HatchLoop 读成「点 + bulge」。只认多段线环，见 ExpandHatch 的说明。
        /// </summary>
        static bool HatchLoopToLoop(HatchLoop hl, out Point2d[] pts, out double[] bul, out double area)
        {
            pts = null; bul = null; area = 0.0;
            BulgeVertexCollection bv = null;
            try { if (hl.IsPolyline) bv = hl.Polyline; } catch { }
            if (bv == null || bv.Count < 3) return false;

            pts = new Point2d[bv.Count];
            bul = new double[bv.Count];
            for (int i = 0; i < bv.Count; i++)
            {
                BulgeVertex v = bv[i];
                pts[i] = v.Vertex;
                bul[i] = v.Bulge;
            }
            area = LoopArea(pts, bul);
            return true;
        }

        /// <summary>
        /// 环的有向面积：鞋带（弦多边形）+ 每段的圆弧扇形。
        /// 与 Core 里 <c>Contour</c> 的 SignedArea 是同一套式子，别在这儿另发明一个 ——
        /// 两边口径不一致的话，报告里的对账就失去意义了。
        /// </summary>
        static double LoopArea(Point2d[] p, double[] b)
        {
            int n = p.Length;
            double s = 0.0;
            for (int i = 0; i < n; i++)
            {
                Point2d a = p[i];
                Point2d c = p[(i + 1) % n];
                s += a.X * c.Y - c.X * a.Y;

                double bulge = (b != null && i < b.Length) ? b[i] : 0.0;
                if (Math.Abs(bulge) > 1e-12)
                {
                    double dx = c.X - a.X, dy = c.Y - a.Y;
                    double chord = Math.Sqrt(dx * dx + dy * dy);
                    double bb = bulge * bulge;
                    s += 2.0 * (chord * chord * ((1.0 + bb) * (1.0 + bb) * Math.Atan(bulge)
                                                 - bulge * (1.0 - bb)) / (8.0 * bb));
                }
            }
            return 0.5 * s;
        }

        /// <summary>
        /// 把一堆「散段」（直线 / 圆弧 / 圆 / 样条 / 椭圆 / 没闭合的多段线）缝成**真面域**。
        ///
        /// 为什么必须补这一步：剖面如果是**单纯用直线画的**，以前一路走不通 ——
        /// 轮廓那一步（<c>ContourExtract.ExtractGrouped</c>）能把散段跨实体缝成闭环、
        /// 面积也算得对，但**拉伸**那一步（<c>Solid3d.CreateExtrudedSolid</c>）只认
        /// Region 或闭合多段线，喂一条 Line 进去必抛异常，报告里只留一句「拉伸失败」，
        /// 3D 上就凭空少几块。现在把散段先用 <c>Region.CreateFromCurves</c> 变成面域，
        /// 后面全部走已经验证过的那条路：面域的边界、嵌套、布尔减、拉伸都是现成的。
        ///
        /// **按图层分组**是关键，两个理由：
        ///   1. 同一图层上的散段通常就是同一个闭合环；跨图层的环本来就该由用户自己理清。
        ///   2. 「图层决定类型」这个前提才成立 —— 空心层上的线缝出来还是空心层，
        ///      于是挖腔那条链路（LayerOverride → 内环 → 布尔减）原样复用。
        ///
        /// 输入是**克隆件**（还没进数据库），本函数只读它们，用完由调用方 Dispose。
        /// 造出来的面域挂到 space 上、加进 sink（当脚手架，收尾统一擦掉）。
        /// 一条缝不成都不静默吞掉：每个失败的图层都出一条能照着做的提示。
        /// </summary>
        static int CurvesToRegions(Transaction tr, BlockTableRecord space, IList<Entity> curves,
                                   List<Entity> sink, StringBuilder warn, string label)
        {
            if (curves == null || curves.Count == 0) return 0;

            // 按图层分组，保持首次出现的顺序（报告读起来跟图上的顺序一致）
            List<string> groupLayers = new List<string>();
            List<List<Entity>> groups = new List<List<Entity>>();
            for (int i = 0; i < curves.Count; i++)
            {
                string lay = curves[i].Layer ?? "";
                int g = -1;
                for (int k = 0; k < groupLayers.Count; k++)
                    if (string.Equals(groupLayers[k], lay, System.StringComparison.OrdinalIgnoreCase)) { g = k; break; }
                if (g < 0)
                {
                    groupLayers.Add(lay);
                    groups.Add(new List<Entity>());
                    g = groups.Count - 1;
                }
                groups[g].Add(curves[i]);
            }

            int made = 0;
            for (int gi = 0; gi < groups.Count; gi++)
            {
                List<Entity> g = groups[gi];
                if (g.Count < 3) continue;   // 三条线以下合不成面域，留给下面照常报

                DBObjectCollection src = new DBObjectCollection();
                for (int i = 0; i < g.Count; i++) src.Add(g[i]);

                DBObjectCollection outRegs = null;
                try { outRegs = Region.CreateFromCurves(src); }
                catch { outRegs = null; }

                int got = 0;
                if (outRegs != null)
                {
                    for (int i = 0; i < outRegs.Count; i++)
                    {
                        Region r = outRegs[i] as Region;
                        if (r == null) { try { outRegs[i].Dispose(); } catch { } continue; }
                        try
                        {
                            r.Layer = groupLayers[gi];       // 继承原图层 -> 类型/分类/颜色都跟着走
                            space.AppendEntity(r);
                            tr.AddNewlyCreatedDBObject(r, true);
                            sink.Add(r);
                            got++;
                        }
                        catch (System.Exception ex)
                        {
                            warn.Append("\n  · " + label + "：图层 \"" + groupLayers[gi]
                                      + "\" 缝出来的面域没能放上图：" + ex.Message);
                            try { r.Dispose(); } catch { }
                        }
                    }
                }

                if (got == 0)
                    warn.Append("\n  · " + label + "：图层 \"" + groupLayers[gi] + "\" 上的 " + g.Count
                              + " 件散段没能缝成闭合环（首尾没接上，或者一个环跨了好几个图层），"
                              + "这几件没参与建模。把同一个环上的线放到同一图层、并确认首尾相接"
                              + "（`PEDIT` → 合并，或者直接用 `BOUNDARY` 在环里点一下做成面域）再试。");

                made += got;
            }
            return made;
        }

        /// <summary>
        /// 用「点 + bulge」造一个真面域。<c>Region.CreateFromCurves</c> 只吃曲线，
        /// 所以先做成闭合多段线（bulge 原样带上，圆弧不会退化成折线）。
        /// 失败返回 null —— 调用方负责出一条提示，不要静默吞掉。
        /// </summary>
        internal static Region BuildRegion(Point2d[] pts, double[] bul, double elevation,
                                  string layer, Matrix3d xf)
        {
            if (pts == null || pts.Length < 3) return null;
            Polyline pl = null;
            try
            {
                pl = new Polyline(pts.Length);
                for (int i = 0; i < pts.Length; i++)
                    pl.AddVertexAt(i, pts[i], (bul != null && i < bul.Length) ? bul[i] : 0.0, 0.0, 0.0);
                pl.Closed = true;
                pl.Elevation = elevation;

                DBObjectCollection src = new DBObjectCollection();
                src.Add(pl);
                DBObjectCollection made = Region.CreateFromCurves(src);
                if (made == null || made.Count == 0) return null;

                Region r = null;
                for (int i = 0; i < made.Count; i++)
                {
                    Region rr = made[i] as Region;
                    if (rr == null) { try { made[i].Dispose(); } catch { } continue; }
                    if (r == null) { r = rr; continue; }
                    try { rr.Dispose(); } catch { }     // 一个环只会出一个面域，多的丢掉
                }
                if (r == null) return null;

                r.TransformBy(xf);
                if (layer != null && layer.Length > 0) r.Layer = layer;
                return r;
            }
            catch
            {
                return null;
            }
            finally
            {
                try { if (pl != null && !pl.IsDisposed) pl.Dispose(); } catch { }
            }
        }

        /// <summary>
        /// 块里的子实体该落到哪一层。AutoCAD 自己的规矩：块定义里**图层 0** 的实体
        /// 跟随块参照所在的层（这正是图层 0 的语义），其它图层保持自己的名字。
        ///
        /// 0.5.0 版把**所有**子实体都写成块参照那一层 —— 于是块内部靠图层区分的
        /// 实心 / 空心被抹平了：块里画的空腔跟着变成材料，怎么也挖不掉。
        /// 用户 2026-12-12 问的「块参照里有空腔怎么办」就是撞在这上面。
        /// </summary>
        static string SubLayerName(string subLayer, string blockLayer)
        {
            string s = subLayer ?? "";
            if (s.Length == 0 || s == "0") return blockLayer;
            return s;
        }

        /// <summary>把一个块参照拆成「能直接当剖面用」的实体，返回新造的件数。
        ///
        /// 块里的几何在**块坐标**里，直接量是错的；而且拉伸那一步（Solid3d.CreateExtrudedSolid）
        /// 只要 Region 或闭合多段线，块参照本身两样都不是。所以这里读它的 BlockTableRecord，
        /// 把里面每个子实体克隆一份、按 <c>br.BlockTransform</c> 搬到世界坐标，只留
        /// Region / 闭合多段线 —— 散线虽然能缝成环，但**缝出来的环仍然拉不出实体**
        /// （见 ContourExtract.ExtractGrouped 的注释），顶上去也没用，所以明确不要。
        ///
        /// 一件都没造出来就什么都不改，返回 0，并留下一条能照着做的提示。
        /// </summary>
        static int ExpandBlock(Database db, Transaction tr, BlockTableRecord space,
                               BlockReference br, List<Entity> sink, StringBuilder warn, int depth)
        {
            string lay = br.Layer ?? "";
            if (depth >= 3)
            {
                warn.Append("\n  · 块参照嵌套超过 3 层（图层 " + lay + "），没敢再往下拆，已跳过。"
                          + "建议在 CAD 里对它 EXPLODE 到只剩一层。");
                return 0;
            }

            Matrix3d xf = br.BlockTransform;
            int made = 0;
            List<string> saw = new List<string>();
            List<string> keptLayers = new List<string>();   // 子实体实际落到的层（去重，用于报告）
            // 块里那些「散段」（线/弧/圆/样条/椭圆/没闭合的多段线）：单看一件拉不出实体，
            // 但同一个块里它们的**集合**往往就是一个闭合环。先把克隆件攒起来，等 btr 走完
            // 统一交给 CurvesToRegions 按图层缝成真面域（理由见那个函数的注释）。
            List<Entity> curveCopies = new List<Entity>();
            try
            {
                BlockTableRecord btr = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                foreach (ObjectId sid in btr)
                {
                    Entity sub = tr.GetObject(sid, OpenMode.ForRead, false) as Entity;
                    if (sub == null) continue;

                    // 嵌套块：先把自己这层的变换搬上去，再递归拆下一层
                    BlockReference nested = sub as BlockReference;
                    if (nested != null)
                    {
                        Entity nc = null;
                        try { nc = nested.Clone() as Entity; }
                        catch { }
                        if (nc != null)
                        {
                            try
                            {
                                nc.TransformBy(xf);
                                made += ExpandBlock(db, tr, space, (BlockReference)nc, sink, warn, depth + 1);
                            }
                            catch (System.Exception ex)
                            {
                                warn.Append("\n  · 嵌套块参照（图层 " + lay + "）没拆成：" + ex.Message);
                            }
                            finally
                            {
                                try { nc.Dispose(); }
                                catch { }
                            }
                        }
                        continue;
                    }

                    // 块里的图案填充：**默认直接跳过**，只记一笔。
                    // 装配图里填充多半只是画在材料上面的装饰（用户 2026-12-12 明确说
                    // 「图案填充就不管了」）—— 照它的边界再造一个面域，只会和真正的
                    // 材料件重复，净面积虚高一倍。
                    // 唯一的例外：填充**自己那一层**就写明了是实心（比如 `实心-铝`），
                    // 那是用户显式说的「这是材料」，才拿它当材料。
                    // 判断用的是 sub.Layer（原始层名）而不是继承后的：图层 0 的语义是
                    // 「跟随块参照」，属于「没说」，不算显式指定。
                    Hatch sh = sub as Hatch;
                    if (sh != null)
                    {
                        if (Classify.LayerType(sub.Layer ?? "") == 2)
                        {
                            string hl = SubLayerName(sub.Layer, lay);
                            int hg = ExpandHatch(tr, space, sh, xf, sink, warn, hl);
                            if (hg > 0)
                            {
                                made += hg;
                                if (!keptLayers.Contains(hl)) keptLayers.Add(hl);
                                continue;
                            }
                        }
                        saw.Add("图案填充");
                        continue;
                    }

                    bool usable = (sub is Region) || (sub is Polyline && ((Polyline)sub).Closed);
                    if (!usable)
                    {
                        // 0.6.1 及以前这里一句 saw.Add(类型名) 就把它丢了 —— 块里用散段
                        // （直线/圆弧）画的剖面于是永远成不了材料（真机现象：块参照那几处
                        // 3D 上凭空少掉）。现在只要是曲线就先克隆攒着，btr 走完统一缝成面域。
                        if (sub is Line || sub is Arc || sub is Circle
                            || sub is Spline || sub is Ellipse || sub is Polyline)
                        {
                            Entity cc = null;
                            try { cc = sub.Clone() as Entity; }
                            catch { }
                            if (cc != null)
                            {
                                try
                                {
                                    cc.TransformBy(xf);                  // 块坐标 → 世界坐标
                                    cc.Layer = SubLayerName(sub.Layer, lay);
                                    curveCopies.Add(cc);
                                }
                                catch (System.Exception ex)
                                {
                                    warn.Append("\n  · 块参照（图层 " + lay + "）里有个 " + sub.GetType().Name
                                              + " 没能搬出来：" + ex.Message);
                                    try { cc.Dispose(); } catch { }
                                }
                            }
                            continue;
                        }
                        saw.Add(sub.GetType().Name);
                        continue;
                    }

                    Entity copy = null;
                    try { copy = sub.Clone() as Entity; }
                    catch { }
                    if (copy == null) continue;

                    try
                    {
                        copy.TransformBy(xf);              // 块坐标 → 世界坐标
                        // 注意这一行是 0.6.1 修的（`_12`/`_13` 里是无条件 copy.Layer = 块参照那一层，
                        // 块里靠图层区分的实心/空心会被抹平，块里的空腔就永远挖不掉）。
                        string useLayer = SubLayerName(sub.Layer, lay);
                        copy.Layer = useLayer;
                        space.AppendEntity(copy);
                        tr.AddNewlyCreatedDBObject(copy, true);
                        sink.Add(copy);
                        made++;
                        if (!keptLayers.Contains(useLayer)) keptLayers.Add(useLayer);
                    }
                    catch (System.Exception ex)
                    {
                        warn.Append("\n  · 块参照（图层 " + lay + "）里有个 " + sub.GetType().Name
                                  + " 没能搬出来：" + ex.Message);
                        try { copy.Dispose(); }
                        catch { }
                    }
                }

                // btr 走完了：把攒下来的散段克隆件按图层缝成真面域。
                // 原曲线一件没动 —— 这些本来就是克隆件，没缝成的在下面 Dispose 掉即可。
                if (curveCopies.Count > 0)
                {
                    int cv = CurvesToRegions(tr, space, curveCopies, sink, warn,
                                             "块参照（图层 " + lay + "）");
                    if (cv > 0)
                    {
                        made += cv;
                        for (int i = 0; i < curveCopies.Count; i++)
                        {
                            string ul = curveCopies[i].Layer ?? "";
                            if (ul.Length > 0 && !keptLayers.Contains(ul)) keptLayers.Add(ul);
                        }
                    }
                    for (int i = 0; i < curveCopies.Count; i++)
                    {
                        try { if (!curveCopies[i].IsDisposed) curveCopies[i].Dispose(); }
                        catch { }
                    }
                    curveCopies.Clear();
                }
            }
            catch (System.Exception ex)
            {
                warn.Append("\n  · 读块参照（图层 " + lay + "）失败了：" + ex.Message);
                return made;
            }

            // 成功也要说清楚「件都落到哪一层去了」——
            // 块里有空腔的话，答案就看这一行：块里的空腔件必须落在 `空心` 那一层才会被挖掉。
            if (made > 0 && keptLayers.Count > 0)
            {
                string ls = "";
                for (int i = 0; i < keptLayers.Count && i < 6; i++)
                {
                    if (i > 0) ls += "、";
                    ls += keptLayers[i];
                }
                if (keptLayers.Count > 6) ls += " 等 " + keptLayers.Count + " 层";
                warn.Append("\n  · 块参照（图层 " + lay + "）拆出 " + made + " 件，分属图层：" + ls
                          + "（块里图层 `0` 的件跟随块参照那一层，其它层原样保留）");
            }

            if (made == 0)
            {
                string inner;
                if (saw.Count == 0) inner = "（里面是空的）";
                else
                {
                    inner = "（里面只有 ";
                    for (int i = 0; i < saw.Count && i < 3; i++)
                    {
                        if (i > 0) inner += "、";
                        inner += saw[i];
                    }
                    if (saw.Count > 3) inner += " 等 " + saw.Count + " 种";
                    inner += "）";
                }
                warn.Append("\n  · 块参照（图层 " + lay + "）里没有能当剖面的东西" + inner
                          + "，所以它整块没变成材料。两条路："
                          + "① 在 CAD 里对它 EXPLODE，看里面有没有闭合多段线或面域；"
                          + "② 直接在这个缺口内部用 BOUNDARY 点一下生成闭合多段线，再跟其它件一起选进来。");
            }
            return made;
        }

        /// <summary>类型预检：把「按图层判出来的实心 / 空心」先摊开给用户看，点头才继续。
        ///
        /// 为什么要有这一步：类型轴只有两种 —— **实心**（材料，拉伸成实体）和**空心**
        /// （拉伸后挖掉），判定依据就是对象所在的**图层名**（Classify.LayerType）。
        /// 之前吃过一次亏：程序自己判了却没告诉用户，用户以为功能没生效。所以现在
        /// 事前把归属列清楚，按回车（默认 Y）才动手，按 N 就干净退出、什么都不改。
        ///
        /// 返回 false = 用户取消，调用方必须立刻返回、不要碰数据库。</summary>
        static bool ConfirmTypes(Editor ed, Database db, ObjectId[] ids)
        {
            List<string> layers = new List<string>();
            List<int> counts = new List<int>();
            List<int> types = new List<int>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                for (int i = 0; i < ids.Length; i++)
                {
                    Entity e = tr.GetObject(ids[i], OpenMode.ForRead, false) as Entity;
                    if (e == null) continue;

                    string lay = "";
                    try { lay = e.Layer; } catch { }
                    if (lay == null) lay = "";

                    int k = -1;
                    for (int j = 0; j < layers.Count; j++)
                    {
                        if (layers[j] == lay) { k = j; break; }
                    }
                    if (k < 0)
                    {
                        layers.Add(lay);
                        counts.Add(0);
                        types.Add(Classify.LayerType(lay));
                        k = layers.Count - 1;
                    }
                    counts[k] = counts[k] + 1;
                }
                tr.Commit();
            }

            int nVoid = 0, nMat = 0;
            for (int i = 0; i < layers.Count; i++)
            {
                if (types[i] == 1) nVoid += counts[i];
                else nMat += counts[i];          // 0（没标）和 2（实心）走同一条路：都是材料
            }

            ed.WriteMessage("\n选中 " + ids.Length + " 件。类型判定（按图层）：");
            for (int i = 0; i < layers.Count; i++)
            {
                ed.WriteMessage("\n  [" + Classify.TypeName(types[i]) + "] 图层 \"" + layers[i] + "\" —— "
                                + counts[i] + " 件"
                                + (types[i] == 0 ? "   ← 没标，按实心（材料）处理" : ""));
            }
            ed.WriteMessage("\n  小计：空腔 " + nVoid + " 件 / 实心 " + nMat + " 件");

            // 0.6.2 起这里不再说「交给几何嵌套自动判定」—— 那是旧话术，会让人以为
            // 程序在猜。真实策略是：**没标的一律当材料**，只有 `空心` 图层上的件会被挖掉。
            if (nVoid == 0)
                ed.WriteMessage("\n  提示：这一批里没有空腔。若图上有要挖掉的腔，"
                              + "把那些件放到 `空心` 图层（用 WS_VOID）再跑一次。");

            PromptKeywordOptions pko = new PromptKeywordOptions("\n按这个判定继续吗？");
            pko.Keywords.Add("Y");
            pko.Keywords.Add("N");
            pko.Keywords.Default = "Y";
            pko.AllowNone = false;

            PromptResult pr = ed.GetKeywords(pko);
            if (pr.Status != PromptStatus.OK || pr.StringResult != "Y")
            {
                ed.WriteMessage("\n已取消，什么都没改。\n");
                return false;
            }
            return true;
        }

        /// <summary>把资产编号整理成能用做文件名的形式。
        ///
        /// 中文**保留**：Windows 文件名与 UTF-8 的 JSON 都支持中文，只有文件名非法字符
        /// 需要换掉。早先版本把所有非 ASCII 一律换成下划线，「85门下槛」会变成「85___」，
        /// 不同中文型材编号会互相撞名。JSON 里的 code 字段始终是用户输入的原值，
        /// 只有这里产出的文件名是清洗过的。</summary>
        internal static string SafeCode(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "ASSET";
            char[] bad = Path.GetInvalidFileNameChars();
            StringBuilder b = new StringBuilder();
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                bool hit = (c < 32);
                for (int j = 0; !hit && j < bad.Length; j++) if (bad[j] == c) hit = true;
                b.Append(hit ? '_' : c);
            }
            // Windows 不允许文件名以点或空格结尾
            string s = b.ToString().Trim().TrimEnd('.', ' ').Trim();
            return (s.Length == 0) ? "ASSET" : s;
        }

        /// <summary>
        /// 资产文件放哪个目录：优先图纸所在目录，图纸没存盘就退到「我的文档\WindowStudio」。
        /// 抽出来给构件层复用 —— 导出和读回必须用同一个目录，两边各写一份迟早会分裂。
        /// </summary>
        internal static string AssetDirOf(Document doc)
        {
            string dir = "";
            try
            {
                string dn = (doc != null) ? doc.Name : null;
                if (!string.IsNullOrEmpty(dn)) dir = Path.GetDirectoryName(dn);
            }
            catch { }
            if (string.IsNullOrEmpty(dir))
                dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WindowStudio");
            return dir;
        }

        static string WriteAsset(Document doc, AssetDef a, StringBuilder warn)
        {
            // 目录规则只维护一份（AssetDirOf）：构件重算要靠同一个路径把资产读回来，
            // 两边各写一份的话，改了导出规则忘了读回，用户就会看到「找不到资产文件」。
            bool saved = false;
            try { saved = (doc != null && !string.IsNullOrEmpty(doc.Name)); } catch { }
            string dir = AssetDirOf(doc);
            if (!saved)
                warn.Append("\n  · 图纸还没存盘，资产文件改放到：" + dir);

            // JSON 里的 code 保持用户输入的原值；只有文件名需要清洗
            // （用户可能输入 \ / : * ? 等文件名非法字符）。
            string path = Path.Combine(dir, SafeCode(a.Code) + ".wsasset.json");
            try
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, AssetJson.ToJson(a), new UTF8Encoding(false));
                return path;
            }
            catch (System.Exception ex)
            {
                warn.Append("\n  · 写文件失败：" + ex.Message);
                return "";
            }
        }
    }
}

namespace WindowStudio.Cad
{
    /// <summary>
    /// 程序集被 Autoloader / NETLOAD 载入时由 AutoCAD 调用。
    ///
    /// 只做一件事：在命令行打出「哪个版本、从哪个路径加载的」。这样用户不必去
    /// %APPDATA% 里猜哪个文件夹生效了，也不会再出现「部署完了其实还在跑旧 DLL」——
    /// 0.7.5 之前就踩过：清单写的模块路径和 DLL 实际位置不一致，Autoloader 静默跳过。
    /// </summary>
    public class WindowStudioApp : Autodesk.AutoCAD.Runtime.IExtensionApplication
    {
        public void Initialize()
        {
            try { Banner(); }
            catch { }
        }

        public void Terminate() { }

        /// <summary>
        /// 随时自检「现在跑的是哪一份 DLL」。排查「部署了但没生效」时先敲这个：
        /// 版本号、完整路径、文件大小、写入时间一起打出来，对照磁盘上的构建产物即可。
        /// </summary>
        [CommandMethod("WS_VER")]
        public void WsVer()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            string path = "（取不到）";
            string size = "?", time = "?";
            try
            {
                path = System.Reflection.Assembly.GetExecutingAssembly().Location;
                System.IO.FileInfo fi = new System.IO.FileInfo(path);
                if (fi.Exists)
                {
                    size = fi.Length.ToString() + " 字节";
                    time = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss");
                }
            }
            catch { }

            ed.WriteMessage("\n========== WindowStudio 自检 ==========");
            ed.WriteMessage("\n  版本号  ：" + AssetCommands.VersionTag);
            ed.WriteMessage("\n  程序集  ：" + path);
            ed.WriteMessage("\n  文件大小：" + size);
            ed.WriteMessage("\n  写入时间：" + time);
            ed.WriteMessage("\n  提    示：0.12.0 起 WS_CUT 是「中部剖切」，三种切法（都先选构件、自动翻到透视图）： S（默认）= 点两个点定铰边 → 青色玻璃切片自动摆在视角正中（之后只能滚轮缩放、Esc）→ 输角度预览 → 确认后从中间断开、两段都留； P = 平面切法，视线锁到铰边上（铰边塌成一个点），从那个点拖一条线拖出角度、点一下即切。T = 点定平面，同样先锁到铰边上，然后在料里点一点，这一点和铰边把切面定死，拖动时切片跟着走、点一下即切。切面银、侧壁和空腔仍按图层线段的颜色，视图要是「真实/着色」才看得见。"
                          + "第一个提示应该是「选择要剖开的构件」；若还是「切法 [A/P/Q]」，内存里是旧 DLL，需完全退出 AutoCAD 再开。\n");
        }

        static void Banner()
        {
            string path = "";
            try { path = System.Reflection.Assembly.GetExecutingAssembly().Location; } catch { }

            string msg = "\n========== WindowStudio " + AssetCommands.VersionTag
                       + " 已加载 =========="
                       + "\n  程序集：" + path
                       + "\n  命令：WS_EXTRUDE / WS_ASSET / WS_VOID / WS_SOLID / WS_LENGTH / WS_CUT / WS_INFO / WS_VIEW / WS_ROTATE\n";

            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc != null)
            {
                doc.Editor.WriteMessage(msg);
                return;
            }

            // 启动阶段有时还没有活动文档 —— 等第一张图纸激活时再打，打完立刻退订。
            Autodesk.AutoCAD.ApplicationServices.DocumentCollectionEventHandler h = null;
            h = delegate(object s, DocumentCollectionEventArgs e)
            {
                try
                {
                    if (e.Document != null) e.Document.Editor.WriteMessage(msg);
                }
                catch { }
                finally
                {
                    Application.DocumentManager.DocumentActivated -= h;
                }
            };
            Application.DocumentManager.DocumentActivated += h;
        }
    }
}
