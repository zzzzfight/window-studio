// WindowStudio 插件 · 内核层
// 纯逻辑数据模型：不引用 AutoCAD、不引用 Editor、不依赖任何交互状态。
// 这样它既可以被插件调用，也可以在沙箱里单独编译成测试 exe 离线验证。
//
// 数据模型的唯一目的：资产存「参数」不存「实体」。
// 因为凡是几何实体一旦烘焙出来，改长度/切角/换色都得推倒重来。
using System;
using System.Collections.Generic;

namespace WindowStudio.Core
{
    /// <summary>分类属性（功能清单 A3）。一个分类一份，同类部件共享，改一次同类全变。</summary>
    public sealed class ClassProp
    {
        public string Code = "";           // M-ALU
        public string Name = "";           // 铝 · 框料
        public string Material = "";       // 铝 / EPDM / 玻璃棉 / 钢 / 尼龙
        public string FaceColor = "";      // 立面颜色 #RRGGBB ← 法向与 Z 垂直的面（剖面边界沿 Z 扫出）
        public string SectionColor = "";   // 截面颜色 #RRGGBB ← 法向与 Z 平行的面（端盖、斜切面）
        public bool ParticipatesCut = true;   // 是否参与切角（铝=是，胶条=否）
        public bool GeneratesSolid = true;     // 是否生成 3D 实体（隔音棉=否，但仍在部件表里参与算料）
        public double PricePerKg = 0;      // 元/kg（报价用）
    }

    /// <summary>部件（功能清单 A1）。对应图纸里一个闭合 Region。</summary>
    public sealed class PartRef
    {
        public string ClassCode = "";
        public string Layer = "";
        public string Handle = "";     // Region 句柄：图纸里的「引用」，用于回写与重算
        public double Area = 0;        // mm^2（Region.Area）
        public double Perimeter = 0;   // mm（Region.Perimeter）

        // 剖面轮廓（外环 + 内环，DXF LWPOLYLINE 同构的顶点+bulge）。
        // 这是资产能脱离 CAD 存在的那一半：句柄在别的软件里没用，轮廓才有用。
        public ContourData Contour = new ContourData();

        public int SegmentCount { get { return Contour.SegmentCount; } }

        /// <summary>
        /// 材料净面积 = 轮廓「外环 − 内环」。轮廓没建起来时才退回 CAD 报的 Area。
        ///
        /// 为什么不能用 Region.Area 当材料面积：装配图里的剖面常常只画外形轮廓，
        /// 空腔是**另外几个 Region**（不在外形 Region 里）。那种画法下 Region.Area 是
        /// 「外形填平」的面积，拿它算米重会明显偏大 —— 内环必须真的被减掉。
        /// </summary>
        public double MaterialArea
        {
            get { return (Contour != null && Contour.IsValid) ? Contour.NetArea : Area; }
        }

        /// <summary>这个部件里被判为空腔的面积合计（内环）。</summary>
        public double VoidArea
        {
            get { return Contour != null ? Contour.HoleArea : 0; }
        }

        /// <summary>这个部件里的空腔个数（内环个数）。</summary>
        public int VoidLoopCount
        {
            get { return Contour != null ? Contour.HoleCount : 0; }
        }
    }

    /// <summary>资产定义（功能清单 A4 的导出对象，引擎无关）。</summary>
    public sealed class AssetDef
    {
        public const string SchemaId = "ws.asset/1";

        public string Schema = SchemaId;
        public string Code = "";     // 85-MEN-XIAKAN
        public string Series = "";   // 领航 85
        public string Name = "";     // 85门下槛
        public double DefaultLength = 1500;

        // 剖面跨度（mm）—— 不变式检查用。u = 基准边方向，v = 剖面平面内垂直于 u 的方向。
        public double SpanU = 0;
        public double SpanV = 0;

        // 剖面在图纸坐标里的左下角。渲染端只需减去它就能把剖面归一化到 (0,0)~(SpanU,SpanV)。
        public double OriginU = 0;
        public double OriginV = 0;

        // 剖面平面的法向（世界坐标，已归一化由消费方自行处理）。
        // 为什么需要记下来：构件重算是在**局部坐标**里沿 +Z 拉出来的，而局部 +Z 只
        // 对应世界 +Z 时才是对的。剖面如果画在别的平面上（比如立面上的竖框剖面），
        // 拉出来的料方向是反的 —— 静默镜像比报错更坏，所以把法向存进资产文件，
        // 重算时能拿它对一下、给出明确提示。缺省 (0,0,1)：老资产文件没有这个字段，
        // 而那就是最普通的「剖面画在 XY 平面上」。
        public double NormalX = 0;
        public double NormalY = 0;
        public double NormalZ = 1;

        // 角度切角沿剖面内哪个轴「削掉长度」：0 = 沿 U，1 = 沿 V。
        // 为什么做成参数而不写死：切角往哪边倒，取决于型材怎么摆 —— 这属于「参数」，
        // 改它不能要求重新取一遍几何（这正是 CutPlanner 只在 spanV 一个地方用它的原因）。
        public int CutAxis = 1;

        /// <summary>切角方向上被削掉长度所沿的跨度（CutPlanner 里的 spanV）。</summary>
        public double SpanAlongCutAxis { get { return CutAxis == 0 ? SpanU : SpanV; } }

        /// <summary>与切角方向垂直的那个跨度（CutPlanner 里的 spanU）。</summary>
        public double SpanAcrossCutAxis { get { return CutAxis == 0 ? SpanV : SpanU; } }

        // XY 投影基准（不变式的「标准答案」）。由 CAD 端从 Region 边界取到后填入。
        public int ProjectedSegments = 0;

        /// <summary>把各部件轮廓的段数汇总进 ProjectedSegments（不变式的「段数」）。</summary>
        public void RecountProjectedSegments()
        {
            int n = 0;
            for (int i = 0; i < Parts.Count; i++) n += Parts[i].SegmentCount;
            ProjectedSegments = n;
        }

        /// <summary>各部件轮廓净面积之和（应当与 ProjectedArea 一致，用于交叉校验）。</summary>
        public double ContourArea
        {
            get
            {
                double a = 0;
                for (int i = 0; i < Parts.Count; i++) a += Parts[i].Contour.NetArea;
                return a;
            }
        }

        public List<ClassProp> Classes = new List<ClassProp>();
        public List<PartRef> Parts = new List<PartRef>();

        public ClassProp FindClass(string code)
        {
            for (int i = 0; i < Classes.Count; i++)
                if (Classes[i].Code == code) return Classes[i];
            return null;
        }

        /// <summary>XY 投影面积 = 各部件「材料净面积」之和（空腔已减掉）。任何 Z 向加工都不改变它。</summary>
        public double ProjectedArea
        {
            get
            {
                double a = 0;
                for (int i = 0; i < Parts.Count; i++) a += Parts[i].MaterialArea;
                return a;
            }
        }

        /// <summary>整个资产里被挖掉的空腔面积合计（诊断用）。</summary>
        public double VoidArea
        {
            get
            {
                double a = 0;
                for (int i = 0; i < Parts.Count; i++) a += Parts[i].VoidArea;
                return a;
            }
        }

        /// <summary>整个资产里的空腔个数（诊断用）。</summary>
        public int VoidLoopCount()
        {
            int n = 0;
            for (int i = 0; i < Parts.Count; i++) n += Parts[i].VoidLoopCount;
            return n;
        }

        /// <summary>只出实体的部件（供 CAD 端生成几何）。</summary>
        public List<PartRef> SolidParts()
        {
            List<PartRef> list = new List<PartRef>();
            for (int i = 0; i < Parts.Count; i++)
            {
                ClassProp p = FindClass(Parts[i].ClassCode);
                if (p == null || p.GeneratesSolid) list.Add(Parts[i]);
            }
            return list;
        }

        /// <summary>仅记录、不出实体的部件（如毛条、隔音棉）：几何不拉，但仍参与算料/报价。</summary>
        public int RecordOnlyCount()
        {
            int n = 0;
            for (int i = 0; i < Parts.Count; i++)
            {
                ClassProp p = FindClass(Parts[i].ClassCode);
                if (p != null && !p.GeneratesSolid) n++;
            }
            return n;
        }
    }

    /// <summary>端部加工方式。全部限定为「沿 Z 的柱状去料」——这正是 2.5D 不变式允许的唯一一类操作。</summary>
    public enum CutMode
    {
        None = 0,
        Angle = 1,   // 角度 + 位置 + 基准边
        Plane = 2,   // 直接给一个切面（铰边 + 绕它转的角度）
        Shape = 3,   // 给一个闭合多边形轮廓（沿 Z 拉伸成刀体）→ 同时覆盖挖槽
        Quad = 4     // 用户拖出来的四边形窗口：平面 = 切面，窗口 = 只削这一块（v3）
    }

    /// <summary>一端上的加工描述（功能清单 B2/B3/B4）。</summary>
    public sealed class CutSpec
    {
        public CutMode Mode = CutMode.None;
        public double AngleDeg = 0;    // 角度模式：斜面与 Z 轴的夹角
        public double Depth = 0;       // 沿 Z 切掉多少（mm）
        public string RefEdge = "";    // 基准边（清单里倾向的 A 方案：选剖面某条边当底，决定往哪边倒）
        public bool AluOnly = true;    // 只切铝材（按分类表的 ParticipatesCut）

        public bool IsActive { get { return Mode != CutMode.None; } }

        // ---- 切面模式（Plane）用：铰边的位置 ----
        // 为什么是「剖面上的一条直线」而不是一个矩形：矩形只是把这条直线可视化出来的
        // 载体，切面只取决于这条直线（铰边）和绕它转的角度。直线在剖面平面内，
        // 所以两个数就够 —— 边上一点 (EdgeU, EdgeV) + 方向角 EdgeDirDeg。
        // 用户能看到的矩形是「以这条边为底、贴在 XY 平面上」的那个；绕底一转，
        // 它的平面就是切面。
        public double EdgeU = 0;        // 铰边经过的一点（剖面坐标 u）
        public double EdgeV = 0;        // 同上（剖面坐标 v）
        public double EdgeDirDeg = 0;   // 铰边方向角（度，剖面内，0 = +U 方向）
        public string EdgeLabel = "";   // 给用户看的边名（如「第 3 条边」），只用于回报

        // ---- 四边形模式（Quad）用：切口的四个角点 ----
        // 局部坐标 (u, v, z) 三连，共 12 个数。四角定义两件事：
        //   ① 它们所在的平面 = 切面；
        //   ② 四边形那一圈 = 切口的**窗口**（只把窗口范围内的料按这个平面削掉）。
        // 把窗口拉大到盖住整个剖面，结果就等于整端斜切（Angle/Plane 模式）——
        // 所以这是前两种模式的推广，而不是又一门并列的刀法。
        public double[] Quad;           // null = 没有；否则长度 12
        public bool HasQuad { get { return Quad != null && Quad.Length == 12; } }
    }

    /// <summary>构件实例：资产的一个具体用法。位姿是参数，几何永远沿自己的局部 Z 轴。</summary>
    public sealed class MemberInst
    {
        public string AssetCode = "";
        public double Length = 0;
        public CutSpec Left = new CutSpec();
        public CutSpec Right = new CutSpec();
        public double[] Pos = new double[] { 0, 0, 0 };
        public double RotZDeg = 0;
    }
}
