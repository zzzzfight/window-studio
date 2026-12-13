// -----------------------------------------------------------------------------
// WS_VOID / WS_SOLID —— 把选中的对象「标成空心 / 标成实心」。
//
// 类型轴只有两种：**实心**（材料，拉伸成实体）和**空心**（拉伸后挖掉）。
// 判定依据就是**对象所在的图层名**，标准图层名两个：
//
//     WS_VOID   → 选中的对象移到图层「空心」（红色）
//     WS_SOLID  → 选中的对象移到图层「实心」（绿色）
//
// **策略：只有空腔需要标。** 没标的（含整张图都在图层 0 上的）一律按实心（材料）处理，
// 所以「实心」这个图层其实可以不建 —— WS_SOLID 只用来把标错的件改回来。
// 标了「空心」的件，跑 WS_ASSET 时一定按空腔挖掉，不再依赖几何嵌套能不能判对。
// 某个对象不符合它所在图层的归属时（例外），也用这两个命令单独摘出来。
//
// 规则本体在 Classify.LayerType（Core 层，可离线测试），还认一批旧别名：
//   空心 / 空腔 / 空洞 / WS-VOID / WSHOLLOW → 空心（**唯一**会改变行为的）
//   实心 / 材料 / WS-SOLID / WS-MAT        → 实心（和「没标」完全等价）
//   其它图层                               → 没标 = 实心（材料）
// 所以用户也可以直接在图层下拉框里改图层名，两条路等价。
//
// 图层 API 已用反射在 AutoCAD 2020 (23.1.0.0) 上查实：
//   Database.get_LayerTableId() : ObjectId
//   SymbolTable.Has(String) : Boolean 、SymbolTable.get_Item(String) : ObjectId
//   SymbolTable.Add(SymbolTableRecord) : ObjectId
//   LayerTableRecord.set_Color(Color)
//   Colors.Color.FromColorIndex(ColorMethod, Int16) [static]，ColorMethod.ByAci = 195
// 改用升级打开图层表（UpgradeOpen）是因为它是 ForRead 拿进来的。
// -----------------------------------------------------------------------------

using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;

namespace WindowStudio.Cad
{
    public class TypeCommands
    {
        /// <summary>空心图层名（Classify.LayerType 认这个前缀）。</summary>
        public const string VoidLayer = "空心";
        /// <summary>实心（材料）图层名。</summary>
        public const string MatLayer = "实心";

        [CommandMethod("WS_VOID")]
        public void WsVoid() { Mark(true); }

        [CommandMethod("WS_SOLID")]
        public void WsSolid() { Mark(false); }

        static void Mark(bool asVoid)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            string target = asVoid ? VoidLayer : MatLayer;
            string what = asVoid ? "空心" : "实心";

            PromptSelectionOptions pso = new PromptSelectionOptions();
            pso.MessageForAdding = "\n选择要标成「" + what + "」的对象：";
            PromptSelectionResult psr = ed.GetSelection(pso);
            if (psr.Status != PromptStatus.OK)
            {
                ed.WriteMessage("\n没有选中对象，什么都没改。\n");
                return;
            }

            ObjectId[] ids = psr.Value.GetObjectIds();
            if (ids.Length == 0)
            {
                ed.WriteMessage("\n没有选中对象，什么都没改。\n");
                return;
            }

            int n = 0;
            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                try
                {
                    EnsureLayer(db, tr, target, asVoid ? (short)1 : (short)3);

                    for (int i = 0; i < ids.Length; i++)
                    {
                        Entity e = tr.GetObject(ids[i], OpenMode.ForWrite, false) as Entity;
                        if (e == null) continue;
                        e.Layer = target;
                        // 颜色也设成「随层」(ACI 256)：装配图里的对象常带显式颜色
                        // （对象级青色之类），会盖住图层色，用户就没法靠颜色一眼确认
                        // 标记生效。随层之后：空腔=红、材料=绿。
                        try { e.ColorIndex = 256; } catch { }
                        n++;
                    }

                    tr.Commit();
                }
                catch (System.Exception ex)
                {
                    tr.Abort();
                    ed.WriteMessage("\n标记失败：" + ex.Message + "\n");
                    return;
                }
            }

            ed.WriteMessage("\n已把 " + n + " 个对象标成「" + what + "」（图层 \"" + target + "\"）。");
            ed.WriteMessage("\n再跑 WS_ASSET 时它们就按「" + what + "」处理。\n");
        }

        /// <summary>图层不存在就建一个（编号 1 = 红，3 = 绿，方便肉眼区分）。</summary>
        static void EnsureLayer(Database db, Transaction tr, string name, short aci)
        {
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(name)) return;

            LayerTableRecord ltr = new LayerTableRecord();
            ltr.Name = name;
            try { ltr.Color = Color.FromColorIndex(ColorMethod.ByAci, aci); }
            catch { /* 颜色设不上不影响功能 */ }

            lt.UpgradeOpen();
            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }
    }
}
