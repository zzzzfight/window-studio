// WindowStudio 插件 · 内核层
// 资产 ↔ .wsasset.json 的映射。
//
// 这份文件就是 CAD 与 WorkBuddy 之间的「唯一契约」在代码里的落点：
// 两个软件不交换网格，只交换**参数**；参数是引擎无关的，所以同一份资产
// 在 CAD 里能生成精确实体，在 WorkBuddy 里也能按同一套次序重算并渲染。
using System;
using System.Collections.Generic;

namespace WindowStudio.Core
{
    public static class AssetJson
    {
        // ---------------------------------------------------------------- CutMode ↔ text

        public static string ModeToText(CutMode m)
        {
            if (m == CutMode.Angle) return "angle";
            if (m == CutMode.Plane) return "plane";
            if (m == CutMode.Shape) return "shape";
            return "none";
        }

        public static CutMode ModeFromText(string s)
        {
            if (s == "angle") return CutMode.Angle;
            if (s == "plane") return CutMode.Plane;
            if (s == "shape") return CutMode.Shape;
            return CutMode.None;
        }

        // ---------------------------------------------------------------- 剖面轮廓

        /// <summary>
        /// 轮廓序列化。顶点存成两个扁平数组（xy 与 bulges）而不是每点一个 [x,y,b] 对象：
        /// 一副真窗型材的剖面动辄几百个顶点，扁平数组省掉的是每一个顶点的对象开销。
        /// </summary>
        public static JsonValue ContourToJson(ContourData cd)
        {
            JsonValue o = JsonValue.NewObject();
            o.Set("segmentCount", JsonValue.Of((double)cd.SegmentCount));
            o.Set("outerArea", JsonValue.Of(cd.OuterArea));
            o.Set("holeArea", JsonValue.Of(cd.HoleArea));
            o.Set("netArea", JsonValue.Of(cd.NetArea));
            o.Set("isValid", JsonValue.Of(cd.IsValid));

            JsonValue ls = JsonValue.NewArray();
            for (int i = 0; i < cd.Loops.Count; i++)
            {
                ContourLoop L = cd.Loops[i];
                JsonValue lo = JsonValue.NewObject();
                lo.Set("closed", JsonValue.Of(L.Closed));
                lo.Set("hole", JsonValue.Of(L.IsHole));
                lo.Set("depth", JsonValue.Of((double)L.Depth));      // 嵌套深度（诊断用）
                lo.Set("parent", JsonValue.Of((double)L.Parent));    // 本部件内的父环下标，-1 = 外环
                lo.Set("area", JsonValue.Of(L.Area));
                lo.Set("perimeter", JsonValue.Of(L.Perimeter));
                // 这一圈在 CAD 里的显式颜色（空串不写，文件小一点、也和旧版本互通）
                if (!string.IsNullOrEmpty(L.Color)) lo.Set("color", JsonValue.Of(L.Color));

                JsonValue xy = JsonValue.NewArray();
                JsonValue bs = JsonValue.NewArray();
                for (int k = 0; k < L.Count; k++)
                {
                    xy.Add(JsonValue.Of(L.X(k)));
                    xy.Add(JsonValue.Of(L.Y(k)));
                    bs.Add(JsonValue.Of(L.B(k)));
                }
                lo.Set("xy", xy);
                lo.Set("bulges", bs);
                ls.Add(lo);
            }
            o.Set("loops", ls);
            return o;
        }

        public static ContourData ContourFromJson(JsonValue o)
        {
            ContourData cd = new ContourData();
            if (o == null || o.Kind != JsonKind.Object) return cd;

            List<JsonValue> ls = o.Arr("loops");
            List<bool> fileHole = new List<bool>();
            for (int i = 0; i < ls.Count; i++)
            {
                JsonValue lo = ls[i];
                ContourLoop L = new ContourLoop();
                L.Closed = lo.Flag("closed", true);
                L.IsHole = lo.Flag("hole", false);
                L.Kind = L.IsHole ? "hole" : "outer";
                L.Color = lo.Text("color", "");
                fileHole.Add(L.IsHole);

                List<JsonValue> xy = lo.Arr("xy");
                List<JsonValue> bs = lo.Arr("bulges");
                int n = xy.Count / 2;
                for (int k = 0; k < n; k++)
                {
                    double x = xy[k * 2].Number;
                    double y = xy[k * 2 + 1].Number;
                    double b = (k < bs.Count) ? bs[k].Number : 0;
                    L.Add(x, y, b);
                }
                cd.Loops.Add(L);
            }
            // 面积/周长/嵌套先按几何重算，不信任文件里的数字 —— 文件可能被别的软件改过。
            cd.Recompute();
            // 但 `hole` 是【参数】，几何判定只是默认值：文件里显式写了的，参数要赢。
            // 否则用户在文件（或以后的 WorkBuddy 面板）里把某个环改成/取消空腔，一存一读就没了。
            bool overridden = false;
            for (int i = 0; i < cd.Loops.Count && i < fileHole.Count; i++)
            {
                if (cd.Loops[i].IsHole == fileHole[i]) continue;
                cd.Loops[i].IsHole = fileHole[i];
                cd.Loops[i].Kind = fileHole[i] ? "hole" : "outer";
                overridden = true;
            }
            if (overridden) cd.Recompute(false);
            return cd;
        }

        // ---------------------------------------------------------------- AssetDef

        public static JsonValue ToJsonValue(AssetDef a)
        {
            JsonValue o = JsonValue.NewObject();
            o.Set("schema", JsonValue.Of(a.Schema));
            o.Set("code", JsonValue.Of(a.Code));
            o.Set("series", JsonValue.Of(a.Series));
            o.Set("name", JsonValue.Of(a.Name));
            o.Set("defaultLength", JsonValue.Of(a.DefaultLength));
            o.Set("spanU", JsonValue.Of(a.SpanU));
            o.Set("spanV", JsonValue.Of(a.SpanV));
            o.Set("originU", JsonValue.Of(a.OriginU));
            o.Set("originV", JsonValue.Of(a.OriginV));
            o.Set("cutAxis", JsonValue.Of((double)a.CutAxis));
            // 剖面法向。老版本读进来缺省是 (0,0,1)，也就是最普通的情形，所以这里是纯增量。
            o.Set("normalX", JsonValue.Of(a.NormalX));
            o.Set("normalY", JsonValue.Of(a.NormalY));
            o.Set("normalZ", JsonValue.Of(a.NormalZ));
            o.Set("projectedSegments", JsonValue.Of((double)a.ProjectedSegments));
            o.Set("projectedArea", JsonValue.Of(a.ProjectedArea));
            o.Set("contourArea", JsonValue.Of(a.ContourArea));

            JsonValue classes = JsonValue.NewArray();
            for (int i = 0; i < a.Classes.Count; i++)
            {
                ClassProp c = a.Classes[i];
                JsonValue co = JsonValue.NewObject();
                co.Set("code", JsonValue.Of(c.Code));
                co.Set("name", JsonValue.Of(c.Name));
                co.Set("material", JsonValue.Of(c.Material));
                co.Set("faceColor", JsonValue.Of(c.FaceColor));
                co.Set("sectionColor", JsonValue.Of(c.SectionColor));
                co.Set("participatesCut", JsonValue.Of(c.ParticipatesCut));
                co.Set("generatesSolid", JsonValue.Of(c.GeneratesSolid));
                co.Set("pricePerKg", JsonValue.Of(c.PricePerKg));
                classes.Add(co);
            }
            o.Set("classes", classes);

            JsonValue parts = JsonValue.NewArray();
            for (int i = 0; i < a.Parts.Count; i++)
            {
                PartRef p = a.Parts[i];
                JsonValue po = JsonValue.NewObject();
                po.Set("classCode", JsonValue.Of(p.ClassCode));
                po.Set("layer", JsonValue.Of(p.Layer));
                po.Set("handle", JsonValue.Of(p.Handle));
                po.Set("area", JsonValue.Of(p.Area));
                po.Set("perimeter", JsonValue.Of(p.Perimeter));
                po.Set("contour", ContourToJson(p.Contour));
                parts.Add(po);
            }
            o.Set("parts", parts);

            return o;
        }

        public static string ToJson(AssetDef a)
        {
            return Json.Write(ToJsonValue(a));
        }

        public static AssetDef FromJsonValue(JsonValue o)
        {
            if (o == null || o.Kind != JsonKind.Object) throw new FormatException("资产 JSON 根节点必须是对象");

            AssetDef a = new AssetDef();
            a.Schema = o.Text("schema", AssetDef.SchemaId);
            a.Code = o.Text("code", "");
            a.Series = o.Text("series", "");
            a.Name = o.Text("name", "");
            a.DefaultLength = o.Num("defaultLength", 1500);
            a.SpanU = o.Num("spanU", 0);
            a.SpanV = o.Num("spanV", 0);
            a.OriginU = o.Num("originU", 0);
            a.OriginV = o.Num("originV", 0);
            a.CutAxis = (int)o.Num("cutAxis", 1);
            if (a.CutAxis != 0) a.CutAxis = 1;
            a.NormalX = o.Num("normalX", 0);
            a.NormalY = o.Num("normalY", 0);
            a.NormalZ = o.Num("normalZ", 1);
            a.ProjectedSegments = (int)o.Num("projectedSegments", 0);

            List<JsonValue> cs = o.Arr("classes");
            for (int i = 0; i < cs.Count; i++)
            {
                JsonValue co = cs[i];
                ClassProp c = new ClassProp();
                c.Code = co.Text("code", "");
                c.Name = co.Text("name", "");
                c.Material = co.Text("material", "");
                c.FaceColor = co.Text("faceColor", "");
                c.SectionColor = co.Text("sectionColor", "");
                c.ParticipatesCut = co.Flag("participatesCut", true);
                c.GeneratesSolid = co.Flag("generatesSolid", true);
                c.PricePerKg = co.Num("pricePerKg", 0);
                a.Classes.Add(c);
            }

            List<JsonValue> ps = o.Arr("parts");
            for (int i = 0; i < ps.Count; i++)
            {
                JsonValue po = ps[i];
                PartRef p = new PartRef();
                p.ClassCode = po.Text("classCode", "");
                p.Layer = po.Text("layer", "");
                p.Handle = po.Text("handle", "");
                p.Area = po.Num("area", 0);
                p.Perimeter = po.Num("perimeter", 0);
                p.Contour = ContourFromJson(po.Get("contour"));
                a.Parts.Add(p);
            }

            return a;
        }

        public static AssetDef FromJson(string text)
        {
            return FromJsonValue(Json.Parse(text));
        }

        // ---------------------------------------------------------------- MemberInst

        static JsonValue CutToJson(CutSpec c)
        {
            JsonValue o = JsonValue.NewObject();
            o.Set("mode", JsonValue.Of(ModeToText(c.Mode)));
            o.Set("angleDeg", JsonValue.Of(c.AngleDeg));
            o.Set("depth", JsonValue.Of(c.Depth));
            o.Set("refEdge", JsonValue.Of(c.RefEdge));
            o.Set("aluOnly", JsonValue.Of(c.AluOnly));
            return o;
        }

        static CutSpec CutFromJson(JsonValue o)
        {
            CutSpec c = new CutSpec();
            if (o == null) return c;
            c.Mode = ModeFromText(o.Text("mode", "none"));
            c.AngleDeg = o.Num("angleDeg", 0);
            c.Depth = o.Num("depth", 0);
            c.RefEdge = o.Text("refEdge", "");
            c.AluOnly = o.Flag("aluOnly", true);
            return c;
        }

        public static JsonValue ToJsonValue(MemberInst m)
        {
            JsonValue o = JsonValue.NewObject();
            o.Set("assetCode", JsonValue.Of(m.AssetCode));
            o.Set("length", JsonValue.Of(m.Length));
            o.Set("left", CutToJson(m.Left));
            o.Set("right", CutToJson(m.Right));

            JsonValue pos = JsonValue.NewArray();
            pos.Add(JsonValue.Of(m.Pos[0]));
            pos.Add(JsonValue.Of(m.Pos[1]));
            pos.Add(JsonValue.Of(m.Pos[2]));
            o.Set("pos", pos);

            o.Set("rotZDeg", JsonValue.Of(m.RotZDeg));
            return o;
        }

        public static string ToJson(MemberInst m)
        {
            return Json.Write(ToJsonValue(m));
        }

        public static MemberInst MemberFromJsonValue(JsonValue o)
        {
            if (o == null || o.Kind != JsonKind.Object) throw new FormatException("构件 JSON 根节点必须是对象");

            MemberInst m = new MemberInst();
            m.AssetCode = o.Text("assetCode", "");
            m.Length = o.Num("length", 0);
            m.Left = CutFromJson(o.Get("left"));
            m.Right = CutFromJson(o.Get("right"));

            List<JsonValue> pos = o.Arr("pos");
            for (int i = 0; i < 3; i++)
                m.Pos[i] = (i < pos.Count && pos[i].Kind == JsonKind.Number) ? pos[i].Number : 0;

            m.RotZDeg = o.Num("rotZDeg", 0);
            return m;
        }

        public static MemberInst MemberFromJson(string text)
        {
            return MemberFromJsonValue(Json.Parse(text));
        }
    }
}
