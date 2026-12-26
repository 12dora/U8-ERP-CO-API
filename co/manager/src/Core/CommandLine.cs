using System;
using System.Collections.Generic;
using System.Text;

namespace U8CoManager
{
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

        /// <summary>打开窗口的参数：--guide 打开「开始使用」，--installation 选择一套安装；服务名至多一个，写在任何一个后面。不是这种写法时返回 false。</summary>
        public static bool Window(string[] args, out bool guide, out string service)
        {
            List<string> rest = new List<string>(args);
            guide = rest.Remove("--guide");
            bool named = rest.Remove("--installation");
            service = rest.Count == 1 && !rest[0].StartsWith("--", StringComparison.Ordinal) ? rest[0] : null;
            return service == null ? rest.Count == 0 && !named : guide || named;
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
