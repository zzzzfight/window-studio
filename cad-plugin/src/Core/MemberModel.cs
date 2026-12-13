// WindowStudio 插件 · 内核层
// 构件参数：一根构件 = 资产编号 + 料长 + 两端切角 + 简化档位。
//
// 为什么参数要能「编码成一行字符串」再「解码回来」：
//   参数最终挂在 CAD 里的块参照的 XData 上（AutoCAD 的扩展实体数据，每条字符串
//   最多 255 字节，所以要能切块拼回去）。XData 存 JSON 当然也能存，但这一层
//   是纯逻辑、要能离线测，多引一个 JSON 解析器不划算 —— 一行竖线分隔的文本
//   肉眼可读、出错时也能直接打在命令行上给用户看。
//
// 为什么参数不能只存在块定义里：
//   块定义是「按参数哈希命名」的几何缓存，同一个参数组合可能被很多个块参照共享；
//   而「这一根构件是什么资产、多长」是**实例**的事实。反过来，块定义名里也带着
//   哈希，所以把参数挂在实例上、用参数算出定义名，两边永远一致。
//
// 为什么长 / 切角都必须在参数里、而不是从实体上反算：
//   实体一旦烘焙出来，「原来多长」就没了 —— 被切角削掉的那一截不会留下痕迹。
//   所以参数是唯一真相，几何永远由参数重新生成（见方案文档「重算而非拉伸」）。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WindowStudio.Core
{
    /// <summary>
    /// 构件参数。单位 mm / 度。
    ///
    /// 这是「一根构件」的全部自由度中**与几何有关**的那部分；
    /// 位姿（平移 + 绕 Z 旋转）**不在这里** —— 它由块参照的变换携带。
    /// 分开存的原因：改长度前后位姿必须一个字都不动，混在一起就迟早会互相覆写。
    /// </summary>
    public sealed class MemberParams
    {
        /// <summary>编码格式版本。格式变了就把这个数字加一，老数据能识别出来。</summary>
        public const int FormatVersion = 3;

        /// <summary>XData 里认这个应用名。改了它，图纸里已存的构件就全都读不出来了。</summary>
        public const string RegAppName = "WS_MEMBER";

        /// <summary>块定义名前缀。所有本插件生成的几何缓存都以它开头，便于清理。</summary>
        public const string BlockPrefix = "WSM_";

        public string AssetCode = "";
        public double Length = 1500;

        // 两端加工。Angle = 绕剖面 U 轴按角度斜切（v1 的隐式切面）；
        // Plane = 由「剖面一条边当铰边 + 绕它转一个角度」显式定义的切面（v2）。
        public CutMode LeftMode = CutMode.None;
        public double LeftAngleDeg = 0;
        public CutMode RightMode = CutMode.None;
        public double RightAngleDeg = 0;

        // ---- v2：切面模式的铰边（剖面坐标，单位 mm / 度）----
        // 只在对应端点的 Mode == CutMode.Plane 时才有意义；其它时候恒为 0，
        // 这样「同一组参数」永远算出同一个块定义名，不会因为残留值多造一份几何。
        public double LeftEdgeU = 0, LeftEdgeV = 0, LeftEdgeDirDeg = 0;
        public double RightEdgeU = 0, RightEdgeV = 0, RightEdgeDirDeg = 0;

        // ---- v3：四边形切口的四个角点（局部 u,v,z 三连 × 4 = 12 个数）----
        // 同样只在 Mode == CutMode.Quad 时有意义，其它时候为 null，
        // 保证「同一组参数 → 同一个块定义名」不被残留值污染。
        public double[] LeftQuad;
        public double[] RightQuad;

        /// <summary>剖面简化档位：0 = 原始轮廓，1 = 结构（外环 + 全部内腔，丢掉小圆角/碎边）。</summary>
        public int Lod = 0;

        public bool HasCut { get { return LeftMode != CutMode.None || RightMode != CutMode.None; } }

        public MemberParams Clone()
        {
            MemberParams p = new MemberParams();
            p.AssetCode = AssetCode;
            p.Length = Length;
            p.LeftMode = LeftMode;
            p.LeftAngleDeg = LeftAngleDeg;
            p.RightMode = RightMode;
            p.RightAngleDeg = RightAngleDeg;
            p.LeftEdgeU = LeftEdgeU;
            p.LeftEdgeV = LeftEdgeV;
            p.LeftEdgeDirDeg = LeftEdgeDirDeg;
            p.RightEdgeU = RightEdgeU;
            p.RightEdgeV = RightEdgeV;
            p.RightEdgeDirDeg = RightEdgeDirDeg;
            p.LeftQuad = CopyQuad(LeftQuad);
            p.RightQuad = CopyQuad(RightQuad);
            p.Lod = Lod;
            return p;
        }

        static double[] CopyQuad(double[] q)
        {
            if (q == null || q.Length != 12) return null;
            double[] c = new double[12];
            for (int i = 0; i < 12; i++) c[i] = q[i];
            return c;
        }

        // ------------------------------------------------------------ 编码 / 解码

        static string Num(double v)
        {
            // "R" = 往返格式：既是人能读的短串，又能原样解析回来，不会因为四舍五入
            // 让「同样的参数」算出两个不同的块定义名。
            return v.ToString("R", CultureInfo.InvariantCulture);
        }

        static double ParseNum(string s)
        {
            double v;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
            return 0.0;
        }

        /// <summary>资产编号里不能出现分隔符和换行 —— 否则编码会歧义、XData 也会断。</summary>
        static string CleanCode(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder b = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '|' || c == '\r' || c == '\n' || c < 32) b.Append('_');
                else b.Append(c);
            }
            return b.ToString();
        }

        /// <summary>
        /// 编码成一行：`WSM2|资产编号|料长|左端模式|左端角|右端模式|右端角|档位|左铰U|左铰V|左铰角|右铰U|右铰V|右铰角`
        /// 模式用数字（CutMode 的 int 值），角度只在模式为角度/切面时才有意义。
        /// v2 在 v1 尾巴上追加 6 个字段；v1 的串仍然能解码（追加字段按 0 处理），
        /// 因为老图纸里已经存了 v1 的构件，读不出来就等于把人家的图毁了。
        /// </summary>
        public string Encode()
        {
            StringBuilder b = new StringBuilder();
            b.Append("WSM").Append(FormatVersion.ToString(CultureInfo.InvariantCulture));
            b.Append('|').Append(CleanCode(AssetCode));
            b.Append('|').Append(Num(Length));
            b.Append('|').Append(((int)LeftMode).ToString(CultureInfo.InvariantCulture));
            b.Append('|').Append(Num(LeftAngleDeg));
            b.Append('|').Append(((int)RightMode).ToString(CultureInfo.InvariantCulture));
            b.Append('|').Append(Num(RightAngleDeg));
            b.Append('|').Append(Lod.ToString(CultureInfo.InvariantCulture));
            b.Append('|').Append(Num(LeftEdgeU));
            b.Append('|').Append(Num(LeftEdgeV));
            b.Append('|').Append(Num(LeftEdgeDirDeg));
            b.Append('|').Append(Num(RightEdgeU));
            b.Append('|').Append(Num(RightEdgeV));
            b.Append('|').Append(Num(RightEdgeDirDeg));
            b.Append('|').Append(QuadText(LeftQuad));
            b.Append('|').Append(QuadText(RightQuad));
            return b.ToString();
        }

        /// <summary>四角 → 一个字段：`Q:u,v,z;u,v,z;u,v,z;u,v,z`；没有就是空串。</summary>
        static string QuadText(double[] q)
        {
            if (q == null || q.Length != 12) return "";
            StringBuilder b = new StringBuilder("Q:");
            for (int i = 0; i < 4; i++)
            {
                if (i > 0) b.Append(';');
                b.Append(Num(q[i * 3 + 0])).Append(',')
                 .Append(Num(q[i * 3 + 1])).Append(',')
                 .Append(Num(q[i * 3 + 2]));
            }
            return b.ToString();
        }

        static double[] ParseQuad(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            if (s.StartsWith("Q:", StringComparison.Ordinal)) s = s.Substring(2);
            string[] pts = s.Split(';');
            if (pts.Length != 4) return null;
            double[] q = new double[12];
            for (int i = 0; i < 4; i++)
            {
                string[] c = pts[i].Split(',');
                if (c.Length != 3) return null;
                q[i * 3 + 0] = ParseNum(c[0]);
                q[i * 3 + 1] = ParseNum(c[1]);
                q[i * 3 + 2] = ParseNum(c[2]);
            }
            return q;
        }

        /// <summary>解码。解不出来返回 null —— 调用方要能区分「不是本插件的构件」和「是但坏了」。</summary>
        public static MemberParams Decode(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string[] f = text.Split('|');
            if (f.Length < 8) return null;

            int ver;
            if (f[0] == "WSM1") ver = 1;
            else if (f[0] == "WSM2") ver = 2;
            else if (f[0] == "WSM3") ver = 3;
            else return null;

            MemberParams p = new MemberParams();
            p.AssetCode = f[1] ?? "";
            p.Length = ParseNum(f[2]);
            p.LeftMode = (CutMode)(int)ParseNum(f[3]);
            p.LeftAngleDeg = ParseNum(f[4]);
            p.RightMode = (CutMode)(int)ParseNum(f[5]);
            p.RightAngleDeg = ParseNum(f[6]);
            p.Lod = (int)ParseNum(f[7]);

            if (ver >= 2 && f.Length >= 14)
            {
                p.LeftEdgeU = ParseNum(f[8]);
                p.LeftEdgeV = ParseNum(f[9]);
                p.LeftEdgeDirDeg = ParseNum(f[10]);
                p.RightEdgeU = ParseNum(f[11]);
                p.RightEdgeV = ParseNum(f[12]);
                p.RightEdgeDirDeg = ParseNum(f[13]);
            }
            if (ver >= 3 && f.Length >= 16)
            {
                p.LeftQuad = ParseQuad(f[14]);
                p.RightQuad = ParseQuad(f[15]);
            }
            // 老图纸（v1）里不可能有切面模式；万一有人手改了模式值又没给铰边，
            // 铰边退化到「(0,0) 沿 +U」，等价于老的角度切角，不至于造出畸形的刀。
            return p;
        }

        // ------------------------------------------------------------ 块定义名

        /// <summary>
        /// 参数 -> 块定义名。同一组参数永远得到同一个名字，所以几何只存一份；
        /// 参数一变名字就变，所以改长度的构件会自动落到另一个定义上，互不影响。
        ///
        /// 名字里带可读的资产编号（方便用户在块列表里认人）+ 32 位 FNV-1a 哈希
        /// （保证不同参数不会撞名）。哈希只取低 32 位、8 个十六进制字符。
        /// </summary>
        public string BlockName()
        {
            string code = SafeNamePart(AssetCode);
            return BlockPrefix + code + "_" + Hash8(Encode());
        }

        static string SafeNamePart(string s)
        {
            s = CleanCode(s);
            StringBuilder b = new StringBuilder();
            for (int i = 0; i < s.Length && b.Length < 20; i++)
            {
                char c = s[i];
                // 块名禁用字符：<>/\":;?*|= 以及逗号（有些老命令按逗号切名字）
                if (c == '<' || c == '>' || c == '/' || c == '\\' || c == '"' || c == ':' ||
                    c == ';' || c == '?' || c == '*' || c == '|' || c == '=' || c == ',' ||
                    c == ' ')
                    b.Append('_');
                else b.Append(c);
            }
            string r = b.ToString().Trim('.');
            return (r.Length == 0) ? "A" : r;
        }

        /// <summary>FNV-1a 32 位，转 8 位十六进制小写。只用它的「稳定 + 分散」两个性质。</summary>
        public static string Hash8(string s)
        {
            if (s == null) s = "";
            uint h = 2166136261u;
            for (int i = 0; i < s.Length; i++)
            {
                h ^= (uint)s[i];
                h *= 16777619u;
            }
            return h.ToString("x8", CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------ 与几何层互转

        /// <summary>参数 -> 生成几何用的 MemberInst（CutPlanner 的输入形状）。</summary>
        public MemberInst ToInst()
        {
            MemberInst m = new MemberInst();
            m.AssetCode = AssetCode;
            m.Length = Length;
            m.Left = ToSpec(LeftMode, LeftAngleDeg, LeftEdgeU, LeftEdgeV, LeftEdgeDirDeg, LeftQuad);
            m.Right = ToSpec(RightMode, RightAngleDeg, RightEdgeU, RightEdgeV, RightEdgeDirDeg, RightQuad);
            return m;
        }

        /// <summary>组一份切角规格（旧签名：没有四边形）。</summary>
        public static CutSpec ToSpec(CutMode mode, double angle, double eu, double ev, double ed)
        {
            return ToSpec(mode, angle, eu, ev, ed, null);
        }

        /// <summary>组一份切角规格（公开给测试与诊断用：不改状态、只算出该切什么）。</summary>
        public static CutSpec ToSpec(CutMode mode, double angle, double eu, double ev, double ed, double[] quad)
        {
            CutSpec c = new CutSpec();
            c.Mode = mode;
            c.AngleDeg = angle;
            // 铰边只在切面模式下有意义；其它模式一律归零，免得规划器拿残留值当输入。
            if (mode == CutMode.Plane || mode == CutMode.Quad)
            {
                c.EdgeU = eu;
                c.EdgeV = ev;
                c.EdgeDirDeg = ed;
            }
            if (mode == CutMode.Quad && quad != null && quad.Length == 12)
                c.Quad = CopyQuad(quad);
            c.AluOnly = true;
            return c;
        }

        /// <summary>给命令行看的一行摘要。</summary>
        public string Describe()
        {
            StringBuilder b = new StringBuilder();
            b.Append("资产 ").Append(AssetCode.Length > 0 ? AssetCode : "(未命名)");
            b.Append(" · 料长 ").Append(Length.ToString("0.###", CultureInfo.InvariantCulture)).Append(" mm");
            b.Append(" · 左端 ").Append(EndText(LeftMode, LeftAngleDeg, LeftEdgeU, LeftEdgeV, LeftEdgeDirDeg, LeftQuad));
            b.Append(" · 右端 ").Append(EndText(RightMode, RightAngleDeg, RightEdgeU, RightEdgeV, RightEdgeDirDeg, RightQuad));
            b.Append(" · 轮廓 ").Append(Lod == 0 ? "原始" : ("L" + Lod.ToString(CultureInfo.InvariantCulture)));
            return b.ToString();
        }

        static string EndText(CutMode m, double angle, double eu, double ev, double ed, double[] quad)
        {
            if (m == CutMode.Quad)
                return angle.ToString("0.###", CultureInfo.InvariantCulture) + "° 四边形切口（4 点）";
            if (m != CutMode.Plane) return CutText(m, angle);
            return angle.ToString("0.###", CultureInfo.InvariantCulture) + "° 切面（铰边 "
                 + eu.ToString("0.#", CultureInfo.InvariantCulture) + ","
                 + ev.ToString("0.#", CultureInfo.InvariantCulture) + " @"
                 + ed.ToString("0.#", CultureInfo.InvariantCulture) + "°）";
        }

        public static string CutText(CutMode m, double angle)
        {
            switch (m)
            {
                case CutMode.None: return "直切";
                case CutMode.Angle: return angle.ToString("0.###", CultureInfo.InvariantCulture) + "° 斜切";
                case CutMode.Plane: return angle.ToString("0.###", CultureInfo.InvariantCulture) + "° 切面";
                case CutMode.Quad: return angle.ToString("0.###", CultureInfo.InvariantCulture) + "° 四边形切口";
                case CutMode.Shape: return "异形";
                default: return m.ToString();
            }
        }
    }

    /// <summary>
    /// 界面上「锚定端」的三个选择：改长度时另一端动不动。
    ///
    /// 这三个不是几何参数，只是改长度那一刻的一次性决策 —— 决定块参照沿自身 Z 轴
    /// 挪多少（起点端 0 / 对称 −ΔL/2 / 末端 −ΔL）。挪完就忘了，不存进参数，
    /// 否则下次改长度会拿着上次的偏移再挪一次。
    /// </summary>
    public enum AnchorMode
    {
        Start = 0,   // 起点端不动，往 +Z 长（默认 —— 门窗里贴着已经排好的位置改料长，这个最不意外）
        Center = 1,  // 两端对称伸缩
        End = 2      // 末端不动，往 −Z 长
    }

    public static class MemberAnchor
    {
        /// <summary>改长度时位姿要沿构件自身 Z 轴平移的量（mm）。正值 = 往 +Z 挪。</summary>
        public static double OffsetMm(AnchorMode mode, double oldLength, double newLength)
        {
            double d = newLength - oldLength;
            if (mode == AnchorMode.Center) return -d / 2.0;
            if (mode == AnchorMode.End) return -d;
            return 0.0;
        }
    }
}
