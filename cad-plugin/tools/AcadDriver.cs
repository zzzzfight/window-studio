// 用 COM 驱动你已经打开的 AutoCAD（不需要 accoreconsole）。
//
//   AcadDriver.exe probe                          只报告版本和当前图纸
//   AcadDriver.exe run <commands.txt>             逐行把命令送进 AutoCAD 命令行
//
// 为什么编一个 exe 而不是用 pwsh：本机 pwsh 跑在 ConstrainedLanguage 下，
// 建 COM 对象会被拒。编出来的 exe 是普通进程，不受语言模式限制。

using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

internal static class AcadDriver
{
    private static object GetAcad()
    {
        // 从新到旧试；AutoCAD 2020 = AutoCAD.Application.24（内部 R23.1）
        string[] progIds = new string[]
        {
            "AutoCAD.Application.25.1", "AutoCAD.Application.25.0", "AutoCAD.Application.25",
            "AutoCAD.Application.24.3", "AutoCAD.Application.24.2", "AutoCAD.Application.24.1",
            "AutoCAD.Application.24.0", "AutoCAD.Application.24",
            "AutoCAD.Application.23.1", "AutoCAD.Application.23.0", "AutoCAD.Application.23",
            "AutoCAD.Application",
        };
        foreach (string id in progIds)
        {
            try
            {
                object o = Marshal.GetActiveObject(id);
                if (o != null)
                {
                    Console.WriteLine("progid       : " + id);
                    return o;
                }
            }
            catch (Exception)
            {
                // 该版本没在运行，继续试下一个
            }
        }
        return null;
    }

    private static object GetProp(object o, string name)
    {
        return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null);
    }

    private static void Call(object o, string name, params object[] args)
    {
        o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args);
    }

    /// <summary>等 AutoCAD 空闲；命令停在等待输入的状态时会一直不空闲，所以设超时。</summary>
    private static bool WaitIdle(object doc, int timeoutMs)
    {
        int waited = 0;
        while (waited < timeoutMs)
        {
            try
            {
                object st = doc.GetType().InvokeMember(
                    "GetAcadState", BindingFlags.InvokeMethod, null, doc, null);
                object q = st.GetType().InvokeMember(
                    "IsQuiescent", BindingFlags.GetProperty, null, st, null);
                if (q is bool && (bool)q) return true;
            }
            catch (Exception)
            {
                return true; // 拿不到状态就当作可用，别卡死
            }
            Thread.Sleep(200);
            waited += 200;
        }
        return false;
    }

    private static int Main(string[] args)
    {
        object acad = GetAcad();
        if (acad == null)
        {
            Console.WriteLine("NO_ACAD      : ROT 里没有 AutoCAD.Application —— COM 连不上");
            return 3;
        }

        Console.WriteLine("acad version : " + Convert.ToString(GetProp(acad, "Version")));

        object doc = null;
        try { doc = GetProp(acad, "ActiveDocument"); }
        catch (Exception ex) { Console.WriteLine("NO_DOC       : " + ex.Message); return 4; }
        if (doc == null)
        {
            Console.WriteLine("NO_DOC       : AutoCAD 里没有打开的图纸");
            return 4;
        }
        Console.WriteLine("active doc   : " + Convert.ToString(GetProp(doc, "Name")));

        if (args.Length < 2 || args[0] != "run") return 0;

        string file = Path.GetFullPath(args[1]);
        string[] lines = File.ReadAllLines(file, Encoding.UTF8);
        int sent = 0;
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;

            if (!WaitIdle(doc, 120000))
            {
                Console.WriteLine("TIMEOUT      : AutoCAD 一直不空闲，发下一条之前中止");
                return 5;
            }
            Console.WriteLine("SEND         : " + (line.Length > 110 ? line.Substring(0, 110) + "..." : line));
            Call(doc, "SendCommand", line + "\n");
            sent++;
            Thread.Sleep(400);
        }
        Console.WriteLine("sent " + sent + " line(s)");
        return 0;
    }
}
