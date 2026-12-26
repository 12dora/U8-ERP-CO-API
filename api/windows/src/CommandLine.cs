using System.Collections.Generic;
using System.Text;

namespace U8Co.ServiceHost
{
    // 按 CommandLineToArgvW 的规则拼命令行，以及 CreateProcessW 的环境块。
    internal static class CommandLine
    {
        public static string Join(string exe, IEnumerable<string> args)
        {
            StringBuilder text = new StringBuilder();
            text.Append('"').Append(exe).Append('"');
            foreach (string arg in args)
            {
                text.Append(' ');
                text.Append(Quote(arg));
            }
            return text.ToString();
        }

        public static string Args(IEnumerable<string> args)
        {
            List<string> parts = new List<string>();
            foreach (string arg in args)
            {
                parts.Add(Quote(arg));
            }
            return string.Join(" ", parts.ToArray());
        }

        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
            {
                return arg;
            }
            StringBuilder text = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\')
                {
                    slashes++;
                    continue;
                }
                // 引号前的反斜杠要加倍，引号本身再加一个。
                text.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                slashes = 0;
                text.Append(c);
            }
            return text.Append('\\', slashes * 2).Append('"').ToString();
        }

        public static string EnvironmentBlock(IEnumerable<KeyValuePair<string, string>> env)
        {
            StringBuilder text = new StringBuilder();
            foreach (KeyValuePair<string, string> pair in env)
            {
                text.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
            }
            return text.Append('\0').ToString();
        }
    }
}
