using System;
using System.Collections.Generic;
using System.Text;

namespace U8CoManager
{
    /// <summary>窗口启动开关的解析结果。</summary>
    public sealed class WindowOptions
    {
        public bool Guide { get; set; }
        public bool ConnectLinux { get; set; }
        public string ConnectAddress { get; set; }
        public string Service { get; set; }
    }

    /// <summary>Windows 命令行参数的拼接与拆分（CommandLineToArgvW 规则），纯函数。</summary>
    public static class CommandLine
    {
        public static string Join(IEnumerable<string> args)
        {
            StringBuilder line = new StringBuilder();
            foreach (string arg in args)
            {
                if (line.Length > 0)
                {
                    line.Append(' ');
                }
                Append(line, arg);
            }
            return line.ToString();
        }

        static void Append(StringBuilder line, string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new char[] { ' ', '\t', '\n', '\v', '"' }) < 0)
            {
                line.Append(arg);
                return;
            }
            line.Append('"');
            int slashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\')
                {
                    slashes++;
                    continue;
                }
                // 引号前的反斜杠要成对，引号本身再加一个。
                line.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                slashes = 0;
                line.Append(c);
            }
            line.Append('\\', slashes * 2);
            line.Append('"');
        }

        /// <summary>
        /// powershell.exe -File 的脚本参数。值为 -（从标准输入读）时写成 -参数:-：
        /// Windows PowerShell 5.1 把单独的 - 当成没有名称的参数，脚本不会运行。
        /// </summary>
        public static IList<string> ScriptParameters(IEnumerable<string> parameters)
        {
            List<string> args = new List<string>();
            foreach (string one in parameters)
            {
                if (one == "-" && args.Count > 0)
                {
                    args[args.Count - 1] += ":-";
                }
                else
                {
                    args.Add(one);
                }
            }
            return args;
        }

        /// <summary>拆分服务的 ImagePath。这里的路径和参数不含转义引号。</summary>
        public static string[] Split(string line)
        {
            List<string> args = new List<string>();
            StringBuilder current = new StringBuilder();
            bool quoted = false;
            bool any = false;
            foreach (char c in line ?? "")
            {
                if (c == '"')
                {
                    quoted = !quoted;
                    any = true;
                }
                else if ((c == ' ' || c == '\t') && !quoted)
                {
                    if (any)
                    {
                        args.Add(current.ToString());
                    }
                    current.Length = 0;
                    any = false;
                }
                else
                {
                    current.Append(c);
                    any = true;
                }
            }
            if (any)
            {
                args.Add(current.ToString());
            }
            return args.ToArray();
        }

        /// <summary>打开窗口的参数：--installation 选择一套安装；--guide 打开「开始使用」；--connect-linux 打开「连接 Linux 主机」。不是这些写法时返回 null。</summary>
        public static WindowOptions Window(string[] args)
        {
            WindowOptions options = new WindowOptions();
            for (int i = 0; i < args.Length; i++)
            {
                if (!TakeWindowOption(options, args, ref i))
                {
                    return null;
                }
            }
            return options;
        }

        static bool TakeWindowOption(WindowOptions options, string[] args, ref int i)
        {
            string arg = args[i];
            if (arg == "--installation")
            {
                return TakeInstallation(options, args, ref i);
            }
            if (arg == "--guide")
            {
                return TakeGuide(options, args, ref i);
            }
            if (arg == "--connect-linux")
            {
                return TakeConnectLinux(options, args, ref i);
            }
            return false;
        }

        static bool TakeInstallation(WindowOptions options, string[] args, ref int i)
        {
            string value = TakeValue(args, ref i);
            if (options.Service != null || value == null)
            {
                return false;
            }
            options.Service = value;
            return true;
        }

        static bool TakeGuide(WindowOptions options, string[] args, ref int i)
        {
            if (options.Guide || options.ConnectLinux)
            {
                return false;
            }
            options.Guide = true;
            string value = TakeValue(args, ref i);
            if (value == null)
            {
                return true;
            }
            if (options.Service != null)
            {
                return false;
            }
            options.Service = value;
            return true;
        }

        static bool TakeConnectLinux(WindowOptions options, string[] args, ref int i)
        {
            if (options.ConnectLinux || options.Guide)
            {
                return false;
            }
            options.ConnectLinux = true;
            options.ConnectAddress = TakeValue(args, ref i);
            return true;
        }

        static string TakeValue(string[] args, ref int i)
        {
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                return null;
            }
            i++;
            return args[i];
        }

        /// <summary>取 name 后面的值，没有返回 null。开关名不分大小写，与服务程序一致。</summary>
        public static string Option(string[] args, string name)
        {
            int at = IndexOf(args, name);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        }

        public static bool Has(string[] args, string name)
        {
            return IndexOf(args, name) >= 0;
        }

        static int IndexOf(string[] args, string name)
        {
            return Array.FindIndex(args, delegate(string x) { return string.Equals(x, name, StringComparison.OrdinalIgnoreCase); });
        }
    }
}
