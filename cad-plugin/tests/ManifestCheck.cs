// ManifestCheck —— 校验 AutoCAD Autoloader 清单与 DLL 里实际注册的命令是否一致。
//
// 为什么需要它：Autoloader 的 LoadOnCommandInvocation 只会为 <Commands> 里声明过的
// 命令去加载 DLL。清单漏写一条，用户敲那个命令就只得到「未知命令 WS_X」，而 DLL
// 本身完全正常（2026-12-12 就是这么被 WS_VOID 咬了一次）。
// 这个坑在 blind-write 流程里（我无法运行 AutoCAD）必然反复踩，所以做成硬闸。
//
// 只读元数据，不实例化任何 AutoCAD 类型：
//   - 命令名走 CustomAttributeData.GetCustomAttributes（不构造特性）
//   - 载入 acmgd/acdbmgd/accoremgd 只为让 AttributeType 能解析（照抄 PluginProbe 的做法）
//
// 用法: ManifestCheck.exe <WindowStudio.dll> <PackageContents.xml> [AutoCAD目录]
// 退出码: 0 = 一致；1 = 清单漏了命令；2 = 参数/读取失败

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;   // List<T>.Contains(value, comparer)
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

static class ManifestCheck
{
    static int Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        if (args.Length < 2)
        {
            Console.WriteLine("用法: ManifestCheck.exe <WindowStudio.dll> <PackageContents.xml> [AutoCAD目录]");
            return 2;
        }

        string dllPath = args[0];
        string xmlPath = args[1];
        string acadDir = args.Length >= 3 ? args[2] : @"D:\program\CAD_PROGREAM\AutoCAD 2020";

        if (!File.Exists(dllPath)) { Console.WriteLine("[ERROR] 找不到 DLL: " + dllPath); return 2; }
        if (!File.Exists(xmlPath)) { Console.WriteLine("[ERROR] 找不到清单: " + xmlPath); return 2; }

        // Assembly.Load(byte[]) 把插件放在 Load 上下文里；解析它的依赖时既不查
        // LoadFrom 上下文、也不查应用目录，所以必须自己接管解析 —— 否则读
        // CustomAttributeData 会 FileNotFoundException: accoremgd 23.1.0.0。
        // （单独 Assembly.LoadFrom(acmgd) 并不能满足 Load 上下文的依赖。）
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e)
        {
            try
            {
                AssemblyName asked = new AssemblyName(e.Name);
                string p = Path.Combine(acadDir, asked.Name + ".dll");
                if (File.Exists(p)) return Assembly.LoadFrom(p);
            }
            catch { }
            return null;
        };

        try
        {
            // 让 Autodesk.AutoCAD.Runtime.CommandMethodAttribute 能被解析。
            foreach (string name in new string[] { "acmgd.dll", "acdbmgd.dll", "accoremgd.dll" })
            {
                string p = Path.Combine(acadDir, name);
                if (!File.Exists(p)) { Console.WriteLine("[WARN] 缺 " + p); continue; }
                try { Assembly.LoadFrom(p); }
                catch (Exception ex) { Console.WriteLine("[WARN] 载入 " + name + " 失败: " + ex.Message); }
            }

            List<string> inCode = CommandsInCode(dllPath);
            List<string> inXml = CommandsInManifest(xmlPath);
            inCode.Sort(StringComparer.OrdinalIgnoreCase);
            inXml.Sort(StringComparer.OrdinalIgnoreCase);

            Console.WriteLine("DLL  : " + Path.GetFileName(dllPath) + "  (" + new FileInfo(dllPath).Length + " bytes)");
            Console.WriteLine("清单 : " + Path.GetFileName(xmlPath) + "  (" + new FileInfo(xmlPath).Length + " bytes)");
            Console.WriteLine("DLL 注册命令 (" + inCode.Count + "): " + string.Join(", ", inCode.ToArray()));
            Console.WriteLine("清单声明命令 (" + inXml.Count + "): " + string.Join(", ", inXml.ToArray()));

            int missing = 0;
            foreach (string c in inCode)
            {
                if (!inXml.Contains(c, StringComparer.OrdinalIgnoreCase))
                {
                    Console.WriteLine("[MISSING] DLL 里有 " + c + "，清单里没写 -> 敲这个命令只会得到「未知命令 " + c + "」。");
                    missing++;
                }
            }
            foreach (string c in inXml)
            {
                if (!inCode.Contains(c, StringComparer.OrdinalIgnoreCase))
                    Console.WriteLine("[EXTRA]   清单声明了 " + c + "，DLL 里没有（无害，建议删掉）。");
            }

            Console.WriteLine(missing == 0 ? "RESULT ok" : "RESULT " + missing + " missing");
            return missing == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("[ERROR] " + ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine(ex.StackTrace);
            return 2;
        }
    }

    static List<string> CommandsInCode(string dllPath)
    {
        List<string> found = new List<string>();
        Assembly asm = Assembly.Load(File.ReadAllBytes(dllPath));

        Type[] types;
        try { types = asm.GetTypes(); }
        catch (ReflectionTypeLoadException ex)
        {
            List<Type> keep = new List<Type>();
            foreach (Type t in ex.Types) if (t != null) keep.Add(t);
            types = keep.ToArray();
        }

        foreach (Type t in types)
        {
            MethodInfo[] methods;
            try
            {
                methods = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic
                                     | BindingFlags.Static | BindingFlags.Instance
                                     | BindingFlags.DeclaredOnly);
            }
            catch { continue; }

            foreach (MethodInfo m in methods)
            {
                foreach (CustomAttributeData cad in CustomAttributeData.GetCustomAttributes(m))
                {
                    if (cad.AttributeType.Name != "CommandMethodAttribute") continue;
                    if (cad.ConstructorArguments.Count == 0) continue;
                    string v = cad.ConstructorArguments[0].Value as string;
                    if (!string.IsNullOrEmpty(v) && !found.Contains(v)) found.Add(v);
                }
            }
        }
        return found;
    }

    static List<string> CommandsInManifest(string xmlPath)
    {
        string xml = File.ReadAllText(xmlPath);
        // 先剥掉 XML 注释：本文件的说明注释里会引用 Command 写法做示范，
        // 不剥的话会被当成真声明（第一版就在这里误报出一个叫 X 的命令）。
        xml = Regex.Replace(xml, "<!--.*?-->", "", RegexOptions.Singleline);
        List<string> found = new List<string>();
        foreach (Match m in Regex.Matches(xml, "<Command\\s+Local=\"([^\"]+)\"", RegexOptions.IgnoreCase))
        {
            string v = m.Groups[1].Value;
            if (!found.Contains(v)) found.Add(v);
        }
        return found;
    }
}
