using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace U8Co
{
    // 库结构探测的引用清单：被引用的库对象名（表、视图、存储过程、函数；内嵌资源 res/compat-refs.txt，由 scripts/gen-compat-refs.py
    // 从源码生成，不手工维护）。多收的名字无害：探测只保留在库里真实存在的对象。
    // 含 % 的一行是名字模式（如 abc%、%_xyz，只有 % 是通配符），用于名字由用户的设置决定的一族表。
    internal static class CompatRefs
    {
        public const string Resource = "res/compat-refs.txt";
        static readonly object Gate = new object();
        static string[] _names;
        static string[] _patterns;

        public static string[] Names()
        {
            lock (Gate)
            {
                Ensure();
                return _names;
            }
        }

        public static string[] Patterns()
        {
            lock (Gate)
            {
                Ensure();
                return _patterns;
            }
        }

        // 现在监控的全部名字和名字模式。
        public static HashSet<string> Watched()
        {
            return CompatNames.Set(Names(), Patterns());
        }

        static void Ensure()
        {
            if (_names != null)
            {
                return;
            }
            string[] lines = Parse(Load());
            _patterns = Array.FindAll(lines, CompatNames.IsPattern);
            _names = Array.FindAll(lines, delegate(string line) { return !CompatNames.IsPattern(line); });
        }

        static string Load()
        {
            Stream stream = typeof(CompatRefs).Assembly.GetManifestResourceStream(Resource);
            if (stream == null)
            {
                throw new InvalidOperationException("缺少内嵌资源 " + Resource);
            }
            using (StreamReader reader = new StreamReader(stream, new UTF8Encoding(false), true))
            {
                return reader.ReadToEnd();
            }
        }

        // 一行一个；空行和不是 ASCII 标识符（模式去掉 % 后）的行跳过，按不区分大小写去重。
        internal static string[] Parse(string text)
        {
            List<string> names = new List<string>();
            HashSet<string> seen = CompatNames.Set();
            string[] lines = (text ?? "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string name = lines[i].Trim();
                if (Ident(name.Replace("%", "")) && seen.Add(name))
                {
                    names.Add(name);
                }
            }
            return names.ToArray();
        }

        internal static bool Ident(string name)
        {
            if (name.Length < 3 || name.Length > 128 || (name[0] >= '0' && name[0] <= '9'))
            {
                return false;
            }
            for (int i = 0; i < name.Length; i++)
            {
                if (!IdentChar(name[i]))
                {
                    return false;
                }
            }
            return true;
        }

        static bool IdentChar(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_';
        }

        // 分批的名单：一批是 ",A,B,C,"（大写），每批不超过 maxChars 个字符；CompatProbeRun.KeyTable 再把它装进表变量。
        // 不用 STRING_SPLIT / OPENJSON：U8 的库可能是低兼容级别。名单里只有标识符字符，拼进参数值不会改变语句。
        internal static List<string> Batches(IList<string> values, int maxChars)
        {
            List<string> batches = new List<string>();
            StringBuilder sb = new StringBuilder(",");
            for (int i = 0; i < values.Count; i++)
            {
                string item = values[i].ToUpperInvariant() + ",";
                if (sb.Length > 1 && sb.Length + item.Length > maxChars)
                {
                    batches.Add(sb.ToString());
                    sb = new StringBuilder(",");
                }
                sb.Append(item);
            }
            if (sb.Length > 1)
            {
                batches.Add(sb.ToString());
            }
            return batches;
        }
    }
}
