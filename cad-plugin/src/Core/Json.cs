// WindowStudio 插件 · 内核层
// 极简 JSON 读写。为什么手写而不用库：
//   .NET Framework 4.8 的 in-box 里没有 System.Text.Json，而插件不能给设计人员额外装 NuGet 依赖；
//   而这份实现只有几百行、完全离线可测，「.wsasset.json 往返一致」可以当作硬测试。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WindowStudio.Core
{
    public enum JsonKind { Null, Bool, Number, String, Array, Object }

    public sealed class JsonValue
    {
        public JsonKind Kind = JsonKind.Null;
        public bool Bool;
        public double Number;
        public string Str;
        public List<JsonValue> Items;   // Array
        public List<string> Keys;       // Object
        public List<JsonValue> Values;  // Object

        public static JsonValue NewNull() { return new JsonValue(); }

        public static JsonValue Of(string s)
        {
            JsonValue v = new JsonValue();
            v.Kind = JsonKind.String;
            v.Str = s == null ? "" : s;
            return v;
        }

        public static JsonValue Of(double d)
        {
            JsonValue v = new JsonValue();
            v.Kind = JsonKind.Number;
            v.Number = d;
            return v;
        }

        public static JsonValue Of(bool b)
        {
            JsonValue v = new JsonValue();
            v.Kind = JsonKind.Bool;
            v.Bool = b;
            return v;
        }

        public static JsonValue NewObject()
        {
            JsonValue v = new JsonValue();
            v.Kind = JsonKind.Object;
            v.Keys = new List<string>();
            v.Values = new List<JsonValue>();
            return v;
        }

        public static JsonValue NewArray()
        {
            JsonValue v = new JsonValue();
            v.Kind = JsonKind.Array;
            v.Items = new List<JsonValue>();
            return v;
        }

        public void Set(string key, JsonValue val)
        {
            if (Kind != JsonKind.Object) throw new InvalidOperationException("JsonValue is not an object");
            for (int i = 0; i < Keys.Count; i++)
                if (Keys[i] == key) { Values[i] = val; return; }
            Keys.Add(key);
            Values.Add(val);
        }

        public void Add(JsonValue val)
        {
            if (Kind != JsonKind.Array) throw new InvalidOperationException("JsonValue is not an array");
            Items.Add(val);
        }

        public JsonValue Get(string key)
        {
            if (Kind != JsonKind.Object) return null;
            for (int i = 0; i < Keys.Count; i++)
                if (Keys[i] == key) return Values[i];
            return null;
        }

        public string Text(string key, string def)
        {
            JsonValue v = Get(key);
            return (v != null && v.Kind == JsonKind.String) ? v.Str : def;
        }

        public double Num(string key, double def)
        {
            JsonValue v = Get(key);
            return (v != null && v.Kind == JsonKind.Number) ? v.Number : def;
        }

        public bool Flag(string key, bool def)
        {
            JsonValue v = Get(key);
            return (v != null && v.Kind == JsonKind.Bool) ? v.Bool : def;
        }

        public List<JsonValue> Arr(string key)
        {
            JsonValue v = Get(key);
            if (v != null && v.Kind == JsonKind.Array) return v.Items;
            return new List<JsonValue>();
        }
    }

    public static class Json
    {
        // ---------------------------------------------------------------- write

        public static string Write(JsonValue v)
        {
            StringBuilder sb = new StringBuilder();
            WriteValue(sb, v, 0);
            sb.Append('\n');
            return sb.ToString();
        }

        static void WriteValue(StringBuilder sb, JsonValue v, int depth)
        {
            if (v == null) { sb.Append("null"); return; }

            switch (v.Kind)
            {
                case JsonKind.Null:
                    sb.Append("null");
                    break;

                case JsonKind.Bool:
                    sb.Append(v.Bool ? "true" : "false");
                    break;

                case JsonKind.Number:
                    sb.Append(NumberText(v.Number));
                    break;

                case JsonKind.String:
                    sb.Append('"');
                    sb.Append(Escape(v.Str));
                    sb.Append('"');
                    break;

                case JsonKind.Array:
                    if (v.Items.Count == 0) { sb.Append("[]"); break; }
                    sb.Append("[\n");
                    for (int i = 0; i < v.Items.Count; i++)
                    {
                        Indent(sb, depth + 1);
                        WriteValue(sb, v.Items[i], depth + 1);
                        if (i < v.Items.Count - 1) sb.Append(',');
                        sb.Append('\n');
                    }
                    Indent(sb, depth);
                    sb.Append(']');
                    break;

                case JsonKind.Object:
                    if (v.Keys.Count == 0) { sb.Append("{}"); break; }
                    sb.Append("{\n");
                    for (int i = 0; i < v.Keys.Count; i++)
                    {
                        Indent(sb, depth + 1);
                        sb.Append('"');
                        sb.Append(Escape(v.Keys[i]));
                        sb.Append("\": ");
                        WriteValue(sb, v.Values[i], depth + 1);
                        if (i < v.Keys.Count - 1) sb.Append(',');
                        sb.Append('\n');
                    }
                    Indent(sb, depth);
                    sb.Append('}');
                    break;
            }
        }

        static void Indent(StringBuilder sb, int depth)
        {
            for (int i = 0; i < depth; i++) sb.Append("  ");
        }

        /// <summary>数字文本用 R（round-trip），保证 double 写出再读回完全相等。</summary>
        public static string NumberText(double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d)) return "0";
            if (d == Math.Floor(d) && Math.Abs(d) < 1e15)
                return ((long)d).ToString(CultureInfo.InvariantCulture);
            return d.ToString("R", CultureInfo.InvariantCulture);
        }

        public static string Escape(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        // ---------------------------------------------------------------- parse

        public static JsonValue Parse(string text)
        {
            int i = 0;
            JsonValue v = ParseValue(text, ref i);
            SkipWs(text, ref i);
            if (i < text.Length) throw new FormatException("JSON 尾部有多余内容，位置 " + i);
            return v;
        }

        static void SkipWs(string s, ref int i)
        {
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\r') i++;
                else break;
            }
        }

        static JsonValue ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON 意外结束");

            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return JsonValue.Of(ParseString(s, ref i));
            if (c == 't' || c == 'f') return JsonValue.Of(ParseBool(s, ref i));
            if (c == 'n') { Expect(s, ref i, "null"); return JsonValue.NewNull(); }
            return JsonValue.Of(ParseNumber(s, ref i));
        }

        static JsonValue ParseObject(string s, ref int i)
        {
            JsonValue v = JsonValue.NewObject();
            i++; // {
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return v; }

            while (true)
            {
                SkipWs(s, ref i);
                string key = ParseString(s, ref i);
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("JSON 对象缺少 ':'，位置 " + i);
                i++;
                JsonValue val = ParseValue(s, ref i);
                v.Set(key, val);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; return v; }
                throw new FormatException("JSON 对象格式错误，位置 " + i);
            }
        }

        static JsonValue ParseArray(string s, ref int i)
        {
            JsonValue v = JsonValue.NewArray();
            i++; // [
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return v; }

            while (true)
            {
                JsonValue val = ParseValue(s, ref i);
                v.Add(val);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; return v; }
                throw new FormatException("JSON 数组格式错误，位置 " + i);
            }
        }

        static string ParseString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') throw new FormatException("JSON 期望字符串，位置 " + i);
            i++;
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                if (i >= s.Length) throw new FormatException("JSON 字符串未闭合");
                char c = s[i];
                if (c == '"') { i++; return sb.ToString(); }
                if (c == '\\')
                {
                    i++;
                    if (i >= s.Length) throw new FormatException("JSON 转义未完成");
                    char e = s[i];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 >= s.Length) throw new FormatException("JSON \\u 转义长度不足");
                            sb.Append((char)int.Parse(s.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            i += 4;
                            break;
                        default: throw new FormatException("JSON 未知转义 \\" + e);
                    }
                    i++;
                    continue;
                }
                sb.Append(c);
                i++;
            }
        }

        static bool ParseBool(string s, ref int i)
        {
            if (i + 4 <= s.Length && s.Substring(i, 4) == "true") { i += 4; return true; }
            if (i + 5 <= s.Length && s.Substring(i, 5) == "false") { i += 5; return false; }
            throw new FormatException("JSON 期望 true/false，位置 " + i);
        }

        static double ParseNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length)
            {
                char c = s[i];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E') i++;
                else break;
            }
            if (i == start) throw new FormatException("JSON 期望数字，位置 " + i);
            return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        static void Expect(string s, ref int i, string word)
        {
            if (i + word.Length > s.Length || s.Substring(i, word.Length) != word)
                throw new FormatException("JSON 期望 " + word + "，位置 " + i);
            i += word.Length;
        }
    }
}
