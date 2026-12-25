// SQL 门禁：片段和没有写完的语句单独拼不成 SQL，前后补上外壳再解析。
using System;
using System.Collections.Generic;
using System.Linq;

namespace U8CoSqlGate
{
    public static class Shells
    {
        const string From = " FROM hole_t";
        const string Row = "SELECT 1 AS hole_c";
        const string First = "SELECT TOP 1 1 AS hole_c ";
        const string Rows = Row + From;

        // 片段：条件、列清单、来源、排序、赋值、CTE、列定义、CASE 的分支。
        static readonly string[][] Pieces = Pairs(
            Rows + " WHERE 1=1 ", "", "SELECT ", From, Rows + " WHERE ", "", Row + " ", From, Row + " ", "", Rows + " GROUP BY hole_c", "", Rows + " ORDER BY ", "", Rows + " ", "", Row + ", ", From,
            Rows + " WHERE hole_c ", "", "UPDATE hole_t SET ", "", "UPDATE hole_t SET hole_c = 1", "", "WITH ", " " + Row, "WITH hole_w AS (" + Row + ") ", " " + Row, "", " (" + Row + ")",
            "CREATE TABLE hole_t (", ")", "SELECT CASE WHEN 1=1 ", " END" + From, "SELECT CASE WHEN 1=1 THEN 1 ", From, Row + " FROM ", "");

        // 后半段缺的内容：还没有闭合的括号、列清单的后续、关联的来源。
        static readonly string[] Tails = { "", " 1", " 1=1", " = 1", " hole_c = 1", " (1)", " " + Row, " hole_t", From, " 1" + From, " hole_t hole_a ON 1=1", " hole_w AS (" + Row + ") " + Row };

        static readonly Dictionary<string, string> FirstWords = Words(Rows + " WHERE 1=1 ", "AND OR")
            .Concat(Words(Row + " ", "FROM")).Concat(Words(Rows + " ", "WHERE GROUP ORDER UNION JOIN INNER LEFT CROSS OUTER"))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);

        static IEnumerable<KeyValuePair<string, string>> Words(string head, string words)
        {
            return words.Split(' ').Select(w => new KeyValuePair<string, string>(w, head));
        }

        static string[][] Pairs(params string[] flat)
        {
            return Enumerable.Range(0, flat.Length / 2).Select(i => new string[] { flat[2 * i], flat[2 * i + 1] }).ToArray();
        }

        public static IEnumerable<string[]> For(Job job)
        {
            int low = 0;
            int depth = Depth(job.Raw, ref low);
            if (low < 0)
            {
                // ) q LEFT JOIN … 接在派生表后面。
                string inner = string.Concat(Enumerable.Repeat(First + From + " WHERE 1 IN (", -low - 1)) + First;
                yield return new string[] { Row + " FROM (" + inner, Close(depth - low, "") };
                yield return new string[] { Row + " FROM (" + inner + From, Close(depth - low, "") };
                yield return new string[] { "WITH hole_w AS (" + inner + From, Close(depth - low, "") };
            }
            string open = string.Concat(Enumerable.Repeat(Rows + " WHERE 1 IN (", -low));
            string[][] heads = job.Whole ? Pairs(open, "") : Pieces.OrderBy(p => p[0] == Likely(job.Raw[0].Text) ? 0 : 1).ToArray();
            if (job.Whole)
            {
                yield return new string[] { "", "" };
            }
            foreach (string[] head in heads)
            {
                // 多出来的右括号：前半段在别处，补一个子查询的开头。
                string left = job.Whole || low == 0 ? head[0] : open + head[0];
                yield return new string[] { left, Close(depth - low, "") + head[1] };
            }
            yield return new string[] { open, string.Concat(Enumerable.Repeat(" ) hole_a", Math.Max(0, depth - low))).Insert(0, " " + Row) };
            yield return new string[] { open, Close(depth - low, "") + " " + Row };
            foreach (string tail in Tails.Skip(1))
            {
                foreach (string[] head in job.Whole ? heads : heads.Take(9))
                {
                    yield return new string[] { job.Whole ? head[0] : open + head[0], Close(depth - low, tail) + head[1] };
                }
            }
        }

        // 按第一个词猜最可能的外壳，先试它。
        static string Likely(string text)
        {
            string trimmed = (text ?? "").TrimStart();
            string word = new string(trimmed.TakeWhile(char.IsLetter).ToArray());
            string head;
            return FirstWords.TryGetValue(word, out head) ? head : trimmed.StartsWith(",", StringComparison.Ordinal) ? Row + " " : "SELECT ";
        }

        static string Close(int count, string inner)
        {
            return count <= 0 ? inner : inner + new string(')', count);
        }

        // 常量里括号的净深度；low 是途中到过的最低深度。字符串里的不算。
        static int Depth(List<Piece> raw, ref int low)
        {
            int depth = 0;
            bool quoted = false;
            foreach (char c in raw.Where(p => p.Text != null).SelectMany(p => p.Text))
            {
                quoted ^= c == '\'';
                depth += quoted ? 0 : c == '(' ? 1 : c == ')' ? -1 : 0;
                low = Math.Min(low, depth);
            }
            return depth;
        }
    }
}
