using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 从本项目自己的 SQL 常量里取「响应键读了哪些物理列」：选择列表按顶层逗号拆成（表达式，别名），表达式里取限定列名。
    // 只处理桥内常量的写法（列都带表别名），不是通用的 SQL 解析。字段权限的列名对应（PermColumnKeys）由此得出。
    internal static class PermColumnSql
    {
        const string As = " AS ";
        const string From = " FROM ";
        static readonly Regex Literal = new Regex("N?'[^']*'");
        static readonly Regex Column = new Regex(@"\b([A-Za-z_]\w*)\.([A-Za-z_]\w*)");
        static readonly Regex Derived = new Regex(@"^\s*([A-Za-z_]\w*)");

        // 选择列表（不含 SELECT，可以带后面的 FROM）→ { 表达式, 别名 }；没有别名的列不返回。
        internal static List<string[]> Items(string list)
        {
            List<string[]> items = new List<string[]>();
            string text = Literal.Replace(list ?? "", "''");
            int end = Find(text, From, 0);
            text = end < 0 ? text : text.Substring(0, end);
            int start = 0;
            while (start <= text.Length)
            {
                int comma = Find(text, ",", start);
                string part = text.Substring(start, (comma < 0 ? text.Length : comma) - start).Trim();
                int at = LastAs(part);
                if (at > 0)
                {
                    items.Add(new string[] { part.Substring(0, at).Trim(), part.Substring(at + As.Length).Trim() });
                }
                if (comma < 0)
                {
                    break;
                }
                start = comma + 1;
            }
            return items;
        }

        // 表达式读的限定列 { 表别名, 列 }。子查询只看它的选择列表：连接、筛选用的列不是响应的内容。
        internal static List<string[]> Refs(string expr)
        {
            List<string[]> refs = new List<string[]>();
            foreach (Match one in Column.Matches(Heads(Literal.Replace(expr ?? "", "''"))))
            {
                refs.Add(new string[] { one.Groups[1].Value, one.Groups[2].Value });
            }
            return refs;
        }

        // APPLY 子查询「(SELECT … ) 名」给出的列：「名.别名」→ 子查询里的表达式。
        internal static Dictionary<string, string> Applied(string apply)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string text = Literal.Replace(apply ?? "", "''");
            const string open = "APPLY (SELECT ";
            for (int at = text.IndexOf(open, StringComparison.Ordinal); at >= 0; at = text.IndexOf(open, at + 1, StringComparison.Ordinal))
            {
                int left = at + "APPLY ".Length;
                int right = Close(text, left);
                Match name = Derived.Match(text.Substring(right + 1));
                foreach (string[] item in Items(text.Substring(at + open.Length, right - at - open.Length)))
                {
                    map[name.Groups[1].Value + "." + item[1]] = item[0];
                }
            }
            return map;
        }

        // 去掉每个子查询从 FROM 到右括号的部分。
        static string Heads(string text)
        {
            const string open = "(SELECT ";
            StringBuilder sb = new StringBuilder();
            int from = 0;
            for (int at = text.IndexOf(open, StringComparison.Ordinal); at >= 0; at = text.IndexOf(open, from, StringComparison.Ordinal))
            {
                int right = Close(text, at);
                string inner = text.Substring(at + open.Length, right - at - open.Length);
                int cut = Find(inner, From, 0);
                sb.Append(text, from, at - from).Append('(').Append(Heads(cut < 0 ? inner : inner.Substring(0, cut))).Append(')');
                from = right + 1;
            }
            return sb.Append(text, from, text.Length - from).ToString();
        }

        // 括号外第一次出现 word 的位置；没有返回 -1。
        static int Find(string text, string word, int start)
        {
            int depth = 0;
            for (int i = start; i < text.Length; i++)
            {
                if (depth == 0 && string.CompareOrdinal(text, i, word, 0, word.Length) == 0)
                {
                    return i;
                }
                depth += text[i] == '(' ? 1 : (text[i] == ')' ? -1 : 0);
            }
            return -1;
        }

        static int LastAs(string part)
        {
            int last = -1;
            for (int at = Find(part, As, 0); at >= 0; at = Find(part, As, at + 1))
            {
                last = at;
            }
            return last;
        }

        // 与 left 处左括号配对的右括号。
        static int Close(string text, int left)
        {
            int depth = 0;
            for (int i = left; i < text.Length; i++)
            {
                depth += text[i] == '(' ? 1 : (text[i] == ')' ? -1 : 0);
                if (depth == 0)
                {
                    return i;
                }
            }
            throw new BridgeException(500, "internal", "查询片段括号不配对");
        }
    }
}
