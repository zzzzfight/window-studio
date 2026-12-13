// ============================================================================
//  WindowStudio - 选取策略（纯逻辑，不依赖 AutoCAD，可离线测试）
//
//  用户的规矩（2026-12-12）：
//    「这样所有块参照我会主动 explode 掉然后精调，如果既有面域又有块参照 以面域
//      优先，如果没有面域那么就直接实体。」
//
//  为什么面域优先：面域 / 闭合多段线是画剖面最正的画法；块参照常常是同一件东西的
//  另一种表达（或者干脆是图框、装饰），两样一起收就会把同一块料算两遍 —— 净面积、
//  米重、成本全线虚高，而且看不出来。所以只要选中集合里**有**面域，块参照这一轮就
//  不参与建模，只报个数，让用户自己决定要不要 EXPLODE 之后再选一次。
//
//  这套判断放在 Core 而不是 AssetCommands 里，是因为本机的沙箱跑不了 AutoCAD ——
//  只有挪到这里才测得到（和 Classify / PartBuilder 同样的理由）。
// ============================================================================

using System;

namespace WindowStudio.Core
{
    public static class AssetPolicy
    {
        /// <summary>
        /// 面域优先：选中集合里有面域 / 闭合多段线时，块参照不再参与建模。
        /// 一件面域都没有时，块参照就是唯一的来源，照常拆。
        /// </summary>
        public static bool UseBlockReferences(int outlineCount)
        {
            return outlineCount <= 0;
        }

        /// <summary>
        /// 「面域优先」生效时给用户的一句说明。返回 null = 没什么可说的（没面域，或没块参照）。
        /// </summary>
        public static string RegionFirstNote(int outlineCount, int blockRefCount)
        {
            if (outlineCount <= 0 || blockRefCount <= 0) return null;
            return "选中里有 " + outlineCount + " 件面域/闭合多段线，所以 " + blockRefCount
                 + " 个块参照这一轮**没参与建模**（面域优先）。想让块里的件也算进来，"
                 + "先把它 EXPLODE 成面域再一起选。";
        }

        /// <summary>
        /// 一件面域都没有、只有块参照时的一句说明。返回 null = 不需要出声。
        /// </summary>
        public static string BlockRefFallbackNote(int outlineCount, int blockRefCount)
        {
            if (outlineCount > 0 || blockRefCount <= 0) return null;
            return "选中里一件面域都没有，只有 " + blockRefCount
                 + " 个块参照 —— 按「没面域就直接用块里的实体」处理。";
        }
    }
}
