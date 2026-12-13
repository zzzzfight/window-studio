// ===========================================================================
// MiniTest.cs —— 只为定位 PanelDraft.exe --selftest 崩溃原因的极小复现器
//   用法： MiniTest.exe --refl    <acadDir> <pluginRoot>   只反射调 Core（不写任何 Core 类型）
//          MiniTest.exe --direct  <acadDir> <pluginRoot>   编译期直接引用 Core 调一遍
//   两套编译：
//     MiniTest.exe  = 引用 WindowStudio.dll + 三个 acad dll（与 PanelDraft 同）
//     MiniTest2.exe = 只引用 WindowStudio.dll（不引用 acad），用来判断是不是 acad 引用引入的
// ===========================================================================
using System;
using System.IO;
using System.Reflection;

namespace MiniTestNs
{
    public static class MiniTest
    {
        static string _pluginRoot;

        public static int Main(string[] args)
        {
            string mode = (args.Length > 0) ? args[0] : "--refl";
            string acad = (args.Length > 1) ? args[1] : @"D:\program\CAD_PROGREAM\AutoCAD 2020";
            _pluginRoot = (args.Length > 2) ? args[2] : @"C:\Users\张洪峰\Documents\deepseek-harness\default-workspace\window-studio\cad-plugin";

            T("mode=" + mode + " acad=" + acad);
            Install(acad);
            T("resolver installed");

            int rc;
            try
            {
                rc = (mode == "--direct") ? Direct() : Refl(acad);
            }
            catch (Exception ex)
            {
                T("EXCEPTION " + Safe(ex));
                rc = 9;
            }
            T("exit " + rc);
            try { Console.Out.Flush(); } catch { }
            Environment.Exit(rc);   // 载入 acad 程序集后进程常不自己退出（历史坑），强制退出
            return rc;
        }

        static int Refl(string acad)
        {
            T("LoadFrom acdbmgd/acmgd/accoremgd ...");
            foreach (string n in new string[] { "acdbmgd", "acmgd", "accoremgd" })
            {
                try { Assembly a = Assembly.LoadFrom(Path.Combine(acad, n + ".dll")); T("  " + n + " -> " + a.GetTypes().Length + " types"); }
                catch (Exception ex) { T("  " + n + " FAIL " + Safe(ex)); }
            }

            T("LoadFrom WindowStudio.dll ...");
            Assembly ws;
            try { ws = Assembly.LoadFrom(Path.Combine(_pluginRoot, "build", "WindowStudio.dll")); T("  ok: " + ws.FullName); }
            catch (Exception ex) { T("  FAIL " + Safe(ex)); return 8; }

            T("反射 WindowStudio.Core.Classify.DefaultProps() ...");
            try
            {
                Type t = ws.GetType("WindowStudio.Core.Classify", false);
                T("  type = " + (t == null ? "(null)" : t.FullName));
                MethodInfo mi = t.GetMethod("DefaultProps", BindingFlags.Public | BindingFlags.Static);
                T("  method = " + (mi == null ? "(null)" : mi.ToString()));
                object rows = mi.Invoke(null, null);
                System.Collections.ICollection c = rows as System.Collections.ICollection;
                T("  rows = " + (c == null ? "(not ICollection)" : c.Count.ToString()));
            }
            catch (Exception ex) { T("  FAIL " + Safe(ex)); }

            T("反射 WindowStudio.Core.Materials.Appearance(\"铝\",\"\",false) ...");
            try
            {
                Type t = ws.GetType("WindowStudio.Core.Materials", false);
                MethodInfo mi = t.GetMethod("Appearance", BindingFlags.Public | BindingFlags.Static);
                object v = mi.Invoke(null, new object[] { "铝", "", false });
                T("  = " + v);
            }
            catch (Exception ex) { T("  FAIL " + Safe(ex)); }

            T("反射 new AssetDef() ...");
            try
            {
                Type t = ws.GetType("WindowStudio.Core.AssetDef", false);
                object v = Activator.CreateInstance(t);
                T("  ok: " + v.GetType().FullName);
            }
            catch (Exception ex) { T("  FAIL " + Safe(ex)); }

            T("反射 Report.Fmt(85.0, 1) ...");
            try
            {
                Type t = ws.GetType("WindowStudio.Core.Report", false);
                MethodInfo mi = t.GetMethod("Fmt", BindingFlags.Public | BindingFlags.Static, null, new Type[] { typeof(double), typeof(int) }, null);
                T("  = " + mi.Invoke(null, new object[] { 85.0, 1 }));
            }
            catch (Exception ex) { T("  FAIL " + Safe(ex)); }

            T("REFL DONE");
            return 0;
        }

        static int Direct()
        {
            T("direct: Classify.DefaultProps()");
            var rows = WindowStudio.Core.Classify.DefaultProps();
            T("  count = " + rows.Count);

            T("direct: Materials.Appearance(...)");
            T("  = " + WindowStudio.Core.Materials.Appearance("铝", "", false));

            T("direct: new AssetDef()");
            WindowStudio.Core.AssetDef a = new WindowStudio.Core.AssetDef();
            a.Code = "T";
            T("  ok " + a.Code);

            T("direct: Report.Fmt");
            T("  = " + WindowStudio.Core.Report.Fmt(85.0, 1));

            T("DIRECT DONE");
            return 0;
        }

        static void Install(string acadDir)
        {
            // 照抄 tests\ManifestCheck.cs 的 proven 写法：插件本体用 Assembly.Load(byte[])
            // 载入 Load 上下文 —— 直接 Assembly.LoadFrom 插件 dll 在本机会
            // FileLoadException "不支持操作 (0x80131515)"（PanelDraft --selftest 崩溃的真因）。
            string wsPath = Path.Combine(_pluginRoot, "build", "WindowStudio.dll");
            if (File.Exists(wsPath)) { try { _wsAsm = Assembly.Load(File.ReadAllBytes(wsPath)); T("preload WindowStudio via Load(byte[]) ok: " + _wsAsm.FullName); } catch (Exception ex) { T("preload FAIL " + Safe(ex)); } }

            AppDomain.CurrentDomain.AssemblyResolve += delegate(object s, ResolveEventArgs e)
            {
                string simple = new AssemblyName(e.Name).Name;
                if (string.Equals(simple, "WindowStudio", StringComparison.OrdinalIgnoreCase)) return _wsAsm;
                string p = Path.Combine(acadDir, simple + ".dll");
                if (File.Exists(p)) { try { return Assembly.LoadFrom(p); } catch { } }
                return null;
            };
        }

        static Assembly _wsAsm;

        static void T(string s)
        {
            try { Console.WriteLine("[T] " + s); Console.Out.Flush(); } catch { }
        }

        static string Safe(Exception ex)
        {
            try { return ex.GetType().FullName + ": " + ex.Message; } catch { return "(exception unprintable)"; }
        }
    }
}
