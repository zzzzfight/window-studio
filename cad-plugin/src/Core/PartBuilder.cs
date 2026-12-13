// -----------------------------------------------------------------------------
// PartBuilder —— 把「一堆已经判好嵌套的环」切成「部件」。
//
// 为什么需要这一层：一张装配图里，同一个剖面上的环分三类
//   深度 0：材料本体（外形）
//   深度 1：空腔（要挖掉）
//   深度 2：空腔里的另一块材料（隔热条、胶条 —— 它是材料，不是空腔！）
// 而「部件」在资产里的定义是「一种材料的一块几何」。
//
// 所以切法是：
//   * 偶数深度的环 = 材料环 → 按【图层】归并成一个部件
//     （同一图层上的多个材料环合成一个部件；不同图层 = 不同材料 = 不同部件）
//   * 奇数深度的环 = 空腔环 → 挂到它【最近的偶数深度祖先】所在的那个部件
//     （空腔可以画在跟材料不同的图层上，这里要把它拉回正确的部件，
//       否则它会自己成一个「部件」，既挖不掉材料，还会被算成材料面积）
//
// 切完之后，每个部件的 Contour 里同时有外环和内环，Parent 改写成【部件内】的下标：
//   Loops[i].Parent == -1 → 外环；>= 0 → 该空腔要从 Loops[Parent] 这块材料里减掉。
// 这是纯逻辑，不碰 AutoCAD 的任何类型，所以能在沙箱里离线跑测试。
// -----------------------------------------------------------------------------

using System.Collections.Generic;

namespace WindowStudio.Core
{
    public static class PartBuilder
    {
        public sealed class Result
        {
            public List<PartRef> Parts = new List<PartRef>();
            public List<string> Notes = new List<string>();
        }

        /// <summary>一次算完「部件」＋「每一件是材料还是空腔、该从哪一件里减」。</summary>
        public sealed class Decision
        {
            public Result Parts = new Result();
            /// <summary>按【实体】下标：这一件整件是不是空腔（它所有的环都是内环）。</summary>
            public bool[] IsVoidEnt;
            /// <summary>按【实体】下标：这件空腔该从哪一件里布尔减（-1 = 没找到宿主）。</summary>
            public int[] HostEnt;
        }

        /// <summary>
        /// 顺序在这里被焊死：空腔的**宿主**必须用【池化下标】的 Parent 去查，
        /// 而 <see cref="Build"/> 会把 Parent 改写成【部件内】的局部下标。
        /// 所以两者必须在同一个函数里、按这个顺序一次做完 ——
        /// 分开调用（先在 CAD 端算宿主、再调 Build）就会出现「宿主查错 → 空腔挖不掉」，
        /// 真机已经踩过一次。调用方只需要这一个入口，就没法把顺序搞错。
        /// </summary>
        public static Decision Decide(ContourData cd, IList<int> loopOwners, IList<string> loopLayers, int entityCount)
        {
            Decision d = new Decision();
            if (entityCount < 0) entityCount = 0;
            d.IsVoidEnt = new bool[entityCount];
            d.HostEnt = new int[entityCount];

            // ---- 先判宿主（此时 Parent 还是池化下标）
            for (int i = 0; i < entityCount; i++)
            {
                d.IsVoidEnt[i] = IsVoidOwner(cd, loopOwners, i);
                d.HostEnt[i] = d.IsVoidEnt[i] ? HostOf(cd, loopOwners, i) : -1;
            }

            // ---- 再切部件（这一步会改写 Parent）
            d.Parts = Build(cd, loopLayers);
            return d;
        }

        /// <summary>
        /// 第 idx 件（实体）整件是不是空腔：它**所有的**环在嵌套判定里都是内环。
        ///
        /// 这是装配图那种画法的识别点 —— 「外形 Region 填平 + 空腔另画成几个 Region」时，
        /// 空腔那几件自身看都是实心的（各自的环都是外环），只有合到一起才落在外形里面变成内环。
        /// 放在 Core 里是为了能离线测（它只依赖 ContourData 和一份「环属于哪件」的下标表）。
        /// </summary>
        public static bool IsVoidOwner(ContourData cd, IList<int> loopOwners, int idx)
        {
            if (cd == null || loopOwners == null) return false;
            bool any = false;
            for (int i = 0; i < cd.Loops.Count && i < loopOwners.Count; i++)
            {
                if (loopOwners[i] != idx) continue;
                any = true;
                if (!cd.Loops[i].IsHole) return false;
            }
            return any;
        }

        /// <summary>第 idx 件（空腔）该从哪一件里减掉：沿 Parent 往上走到第一个材料环，它的主人就是宿主。</summary>
        public static int HostOf(ContourData cd, IList<int> loopOwners, int idx)
        {
            if (cd == null || loopOwners == null) return -1;
            for (int i = 0; i < cd.Loops.Count && i < loopOwners.Count; i++)
            {
                if (loopOwners[i] != idx) continue;
                int a = cd.Loops[i].Parent, guard = 0;
                while (a >= 0 && a < cd.Loops.Count && cd.Loops[a].IsHole && guard++ <= cd.Loops.Count)
                    a = cd.Loops[a].Parent;
                if (a >= 0 && a < cd.Loops.Count && a < loopOwners.Count) return loopOwners[a];
            }
            return -1;
        }

        /// <param name="cd">所有环，IsHole / Depth / Parent 已经判好（Pooled 下标）。</param>
        /// <param name="loopLayers">每个环的来源图层，与 cd.Loops 一一对应。</param>
        public static Result Build(ContourData cd, IList<string> loopLayers)
        {
            Result res = new Result();
            if (cd == null) { res.Notes.Add("轮廓为空。"); return res; }

            int n = cd.Loops.Count;
            int[] owner = new int[n];
            for (int i = 0; i < n; i++) owner[i] = -1;

            List<PartRef> parts = res.Parts;

            // ---- 第一趟：材料环（深度为偶数）→ 按图层归并
            for (int i = 0; i < n; i++)
            {
                ContourLoop L = cd.Loops[i];
                if (L.IsHole) continue;

                string lay = LayerOf(loopLayers, i);
                int p = FindPart(parts, lay);
                if (p < 0)
                {
                    PartRef np = new PartRef();
                    np.Layer = lay;
                    np.ClassCode = Classify.Guess(lay);
                    parts.Add(np);
                    p = parts.Count - 1;
                }

                L.Parent = -1;
                parts[p].Contour.Loops.Add(L);
                owner[i] = p;
            }

            // ---- 第二趟：空腔环（深度为奇数）→ 挂到最近的材料祖先所在部件
            int orphans = 0;
            for (int i = 0; i < n; i++)
            {
                ContourLoop L = cd.Loops[i];
                if (!L.IsHole) continue;

                int a = L.Parent;
                int guard = 0;
                while (a >= 0 && a < n && cd.Loops[a].IsHole && guard++ <= n) a = cd.Loops[a].Parent;

                int target = (a >= 0 && a < n) ? owner[a] : -1;
                if (target < 0)
                {
                    // 兜底：画散了的空腔，找不到包住它的材料环。不塞进任何一块材料里，
                    // 自己单独放一个部件（保持 IsHole，Parent 留 -1），并在清单里警告。
                    string lay = LayerOf(loopLayers, i);
                    target = FindPart(parts, lay);
                    if (target < 0)
                    {
                        PartRef np = new PartRef();
                        np.Layer = lay;
                        np.ClassCode = Classify.Guess(lay);
                        parts.Add(np);
                        target = parts.Count - 1;
                    }
                    L.Parent = -1;
                    parts[target].Contour.Loops.Add(L);
                    owner[i] = target;
                    orphans++;
                    continue;
                }

                // 父环在该部件内的局部下标
                int localParent = parts[target].Contour.Loops.IndexOf(cd.Loops[a]);
                L.Parent = localParent;
                parts[target].Contour.Loops.Add(L);
                owner[i] = target;
            }

            // ---- 收尾：重算面积（不再重判嵌套，IsHole 与 Parent 保留上面的结果）
            for (int k = 0; k < parts.Count; k++)
            {
                PartRef p = parts[k];
                p.Contour.Recompute(false);
                p.Area = p.Contour.OuterArea;
                p.Perimeter = SumPerimeter(p.Contour);
            }

            if (orphans > 0)
                res.Notes.Add("⚠ 有 " + orphans + " 个空腔环没找到包住它的材料环，已单独成件 —— 它们不会被挖掉。");

            int voids = 0;
            for (int k = 0; k < parts.Count; k++) voids += parts[k].VoidLoopCount;
            res.Notes.Add("切件完成：部件 " + parts.Count + " 个，空腔环 " + voids + " 个。");

            return res;
        }

        static string LayerOf(IList<string> layers, int i)
        {
            if (layers == null || i < 0 || i >= layers.Count) return "";
            return layers[i] ?? "";
        }

        static int FindPart(List<PartRef> parts, string layer)
        {
            for (int i = 0; i < parts.Count; i++)
                if (string.Equals(parts[i].Layer, layer, System.StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        static double SumPerimeter(ContourData cd)
        {
            double p = 0;
            for (int i = 0; i < cd.Loops.Count; i++) p += cd.Loops[i].Perimeter;
            return p;
        }
    }
}
