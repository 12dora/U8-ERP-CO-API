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
                else if (c == ' ' && !quoted)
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

        /// <summary>取 name 后面的值，没有返回 null。</summary>
        public static string Option(string[] args, string name)
        {
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (args[i] == name)
                {
                    return args[i + 1];
                }
            }
            return null;
        }
    }
}
