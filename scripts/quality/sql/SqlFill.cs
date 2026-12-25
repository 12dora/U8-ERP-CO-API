// SQL 门禁：把带空位的拼接文本补成能交给 ScriptDom 的一种读法。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace U8CoSqlGate
{
    public sealed class Hole
    {
        public int Seg;
        public string Label;
        public bool InString;
        public List<string> Options;
        public int Pick;
    }

    // 一段交给数据库的文本：常量段和空位相间；段记着它来自输入的第几块、块内偏移。
    public sealed class Piece
    {
        public string Text;
        public Hole Hole;
        public int Part;
        public int Offset;
    }

    public sealed class Reading
    {
        public TSqlFragment Tree;
        public List<Piece> Pieces;
        public List<int> Starts;
        public string Error;
        public int ErrorPart = -1;
        public int ErrorOffset;
        // 为得到这个结果解析了多少次。
        public int Tries;

        // 报错处之前有多少个常量字符。
        public int Reached;

        // 报错处在常量里，前面不远没有空位、后面还有内容：不是填法或外壳造成的，就是语句本身写错了。
        public bool Sure
        {
            get
            {
                Piece at = Pieces[ErrorPart];
                bool near = ErrorPart + 1 < Pieces.Count && Pieces[ErrorPart + 1].Hole != null && at.Hole == null && at.Text.Length - ErrorOffset <= 3;
                int distance = ErrorOffset;
                for (int i = ErrorPart - 1; i >= 0 && distance < NearHole; i--)
                {
                    near |= Pieces[i].Hole != null;
                    distance += Pieces[i].Hole == null ? Pieces[i].Text.Length : 0;
                }
                Piece last = Pieces.Last(p => p.Part >= 0);
                return at.Hole == null && at.Part >= 0 && !near && Reached >= NearHole && (at != last || ErrorOffset < last.Text.TrimEnd().Length - 2);
            }
        }

        const int NearHole = 20;

        // 有空位当成空白：那里可能还连着别的表，找不到别名、列都不能下结论。
        public bool Open
        {
            get { return OpenIn(0, int.MaxValue); }
        }

        public bool OpenIn(int from, int to)
        {
            return Pieces.Where((p, i) => p.Hole != null && !p.Hole.InString && Starts[i] >= from && Starts[i] <= to
                && p.Hole.Options[p.Hole.Pick].Trim().Length == 0).Any();
        }
    }

    public static class Filler
    {
        public const string Mark = "hole_";

        // 名字里有拼接进来的部分（hole_ 加编号）；外壳自己的名字是 hole_ 加字母。
        public static bool IsSpliced(string name)
        {
            int at = name.IndexOf(Mark, StringComparison.Ordinal) + Mark.Length;
            return at >= Mark.Length && at < name.Length && char.IsDigit(name[at]);
        }

        static readonly HashSet<string> Objects = Words("FROM JOIN INTO UPDATE TABLE EXEC EXECUTE USING APPLY DELETE MERGE");
        static readonly HashSet<string> Conditions = Words("WHERE AND OR ON HAVING NOT WHEN IF");
        static readonly HashSet<string> Values = Words("SELECT BY DISTINCT THEN ELSE LIKE BETWEEN CASE IN TOP VALUES ESCAPE IS AS RETURN ALL");

        static HashSet<string> Words(string text)
        {
            return new HashSet<string>(text.Split(' '), StringComparer.OrdinalIgnoreCase);
        }

        public static Reading Read(List<Piece> raw, int limit)
        {
            List<Piece> pieces = Split(raw);
            Prepare(pieces);
            Reading best = Parse(pieces);
            int tries = 0;
            while (best.Tree == null && tries < limit)
            {
                Reading next = Improve(pieces, best, limit, ref tries);
                if (next == null)
                {
                    break;
                }
                best = next;
            }
            best.Tries = tries + 1;
            return best;
        }

        // 从报错处往前找最近的空位，逐个换填法；报错位置后移（或解析通过）就采用。
        static Reading Improve(List<Piece> pieces, Reading now, int limit, ref int tries)
        {
            int at = Position(now);
            List<Piece> near = pieces.Where(p => p.Hole != null && p.Hole.Options.Count > 1)
                .OrderBy(p => Distance(pieces, now, p, at)).Take(12).ToList();
            foreach (Piece piece in near)
            {
                int keep = piece.Hole.Pick;
                for (int i = 0; i < piece.Hole.Options.Count && tries < limit; i++)
                {
                    if (i == keep)
                    {
                        continue;
                    }
                    tries++;
                    piece.Hole.Pick = i;
                    Reading next = Parse(pieces);
                    if (next.Tree != null || next.Reached > now.Reached)
                    {
                        return next;
                    }
                }
                piece.Hole.Pick = keep;
            }
            return null;
        }

        static int Position(Reading r)
        {
            return r.ErrorPart < 0 ? int.MaxValue : r.Starts[r.ErrorPart] + r.ErrorOffset;
        }

        static int Distance(List<Piece> pieces, Reading now, Piece piece, int at)
        {
            int start = now.Starts[pieces.IndexOf(piece)];
            return start <= at ? at - start : (start - at) * 4 + 1000;
        }

        // 报错处之前的常量字符数：和空位填了多长无关。
        static int Progress(List<Piece> pieces, Reading r)
        {
            int sum = 0;
            for (int i = 0; i < r.ErrorPart; i++)
            {
                sum += pieces[i].Hole == null && pieces[i].Part >= 0 ? pieces[i].Text.Length : 0;
            }
            return sum + (r.ErrorPart >= 0 && pieces[r.ErrorPart].Hole == null && pieces[r.ErrorPart].Part >= 0 ? r.ErrorOffset : 0);
        }

        static Reading Parse(List<Piece> pieces)
        {
            StringBuilder sql = new StringBuilder();
            List<int> starts = new List<int>();
            foreach (Piece p in pieces)
            {
                starts.Add(sql.Length);
                sql.Append(p.Hole == null ? p.Text : p.Hole.Options[p.Hole.Pick]);
            }
            Reading result = new Reading { Pieces = pieces, Starts = starts };
            IList<ParseError> errors;
            TSqlFragment tree = new TSql120Parser(true).Parse(new StringReader(sql.ToString()), out errors);
            if (errors.Count == 0)
            {
                result.Tree = tree;
                return result;
            }
            result.Error = errors[0].Message;
            int at = Math.Min(errors[0].Offset, Math.Max(0, sql.Length - 1));
            int i = Locate(starts, at);
            result.ErrorPart = i;
            result.ErrorOffset = at - starts[i];
            result.Reached = Progress(pieces, result);
            return result;
        }

        public static int Locate(List<int> starts, int at)
        {
            int i = starts.BinarySearch(at);
            if (i < 0)
            {
                return Math.Max(0, ~i - 1);
            }
            while (i + 1 < starts.Count && starts[i + 1] == at)
            {
                i++;
            }
            return i;
        }

        // 把常量段里的 ?（ADO 参数）换成 @p、{名字} 换成空位；字符串、注释、标识符引号里的 ? 不动。
        static List<Piece> Split(List<Piece> raw)
        {
            List<Piece> result = new List<Piece>();
            char state = ' ';
            int count = 0;
            foreach (Piece piece in raw)
            {
                if (piece.Hole != null)
                {
                    piece.Hole.InString = state == '\'';
                    if (state == '-' || state == '*')
                    {
                        piece.Hole.Options = new List<string> { "" };
                    }
                    result.Add(piece);
                    continue;
                }
                state = SplitText(piece, state, result, ref count);
            }
            return result;
        }

        static char SplitText(Piece piece, char state, List<Piece> result, ref int count)
        {
            string s = piece.Text;
            int from = 0;
            int i = 0;
            while (i < s.Length)
            {
                int close = s[i] == '{' ? Placeholder(s, i) : -1;
                if (close > 0)
                {
                    Cut(piece, from, i, result);
                    result.Add(new Piece { Part = piece.Part, Offset = i, Hole = new Hole { Label = s.Substring(i, close - i), InString = state == '\'' } });
                    from = i = close;
                    continue;
                }
                if (s[i] == '?' && state == ' ')
                {
                    Cut(piece, from, i, result);
                    result.Add(new Piece { Part = piece.Part, Offset = i, Text = "@p" + (++count) });
                    from = ++i;
                    continue;
                }
                int step;
                state = Next(state, s, i, out step);
                i += step;
            }
            Cut(piece, from, s.Length, result);
            return state;
        }

        static void Cut(Piece piece, int from, int to, List<Piece> result)
        {
            if (to > from)
            {
                result.Add(new Piece { Part = piece.Part, Offset = piece.Offset + from, Text = piece.Text.Substring(from, to - from) });
            }
        }

        static int Placeholder(string s, int i)
        {
            int open = i + 1 < s.Length && s[i + 1] == '{' ? 2 : 1;
            int j = i + open;
            while (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] == '_' || s[j] == ':'))
            {
                j++;
            }
            bool closed = j + open <= s.Length && s.IndexOf('}', j) == j && (open == 1 || s[j + 1] == '}');
            return closed && j - i < 30 ? j + open : -1;
        }

        // 词法状态：' 字符串、[ 标识符、- 行注释、* 块注释、空格为普通文本。
        static char Next(char state, string s, int i, out int step)
        {
            step = 1;
            char c = s[i];
            char d = i + 1 < s.Length ? s[i + 1] : '\0';
            switch (state)
            {
                case '\'':
                    return c == '\'' ? ' ' : state;
                case '[':
                    return c == ']' ? ' ' : state;
                case '-':
                    return c == '\n' ? ' ' : state;
                case '*':
                    step = c == '*' && d == '/' ? 2 : 1;
                    return step == 2 ? ' ' : state;
            }
            if (c == '\'' || c == '[')
            {
                return c;
            }
            if (c == '-' && d == '-' || c == '/' && d == '*')
            {
                step = 2;
                return c == '-' ? '-' : '*';
            }
            return ' ';
        }

        static void Prepare(List<Piece> pieces)
        {
            Dictionary<string, string> names = new Dictionary<string, string>();
            for (int i = 0; i < pieces.Count; i++)
            {
                Hole hole = pieces[i].Hole;
                if (hole == null || hole.Options != null)
                {
                    continue;
                }
                string name;
                if (!names.TryGetValue(hole.Label ?? "", out name))
                {
                    names[hole.Label ?? ""] = name = Mark + names.Count;
                }
                string before = Around(pieces, i, -1);
                string after = Around(pieces, i, 1);
                hole.Options = hole.InString ? new List<string> { "1", "" } : Choices(before, after, name);
            }
        }

        static string Around(List<Piece> pieces, int i, int step)
        {
            int j = i + step;
            if (j < 0 || j >= pieces.Count)
            {
                return "";
            }
            if (pieces[j].Hole == null)
            {
                return pieces[j].Text;
            }
            return step < 0 && pieces[j].Hole.Options != null ? pieces[j].Hole.Options[0] : "";
        }

        static bool IsWord(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_' || c == '#' || c == '@' || c == '$';
        }

        static List<string> Choices(string before, string after, string name)
        {
            bool glued = before.Length > 0 && (IsWord(before[before.Length - 1]) || before[before.Length - 1] == '.' || before[before.Length - 1] == '[');
            bool gluedAfter = after.Length > 0 && (IsWord(after[0]) || after[0] == '.' || after[0] == ']');
            if (glued || gluedAfter)
            {
                return List(name, "", " " + name, "1", name + ".dbo.", name + " ", " AND 1=1", "1=1");
            }
            string word = LastWord(before);
            if (Objects.Contains(word))
            {
                return List(name, "", name + " AS " + name);
            }
            if (Conditions.Contains(word))
            {
                return List("1=1", name, "", "EXISTS (SELECT 1)", name + " = 1");
            }
            if (word.Equals("SET", StringComparison.OrdinalIgnoreCase))
            {
                return List(name + " = 1", name);
            }
            if (word.Equals("WITH", StringComparison.OrdinalIgnoreCase))
            {
                return List(name + " AS (SELECT 1 AS hole_c)", name + " AS (SELECT 1 AS hole_c),", name);
            }
            if (word.Equals("KILL", StringComparison.OrdinalIgnoreCase))
            {
                return List("1");
            }
            if (Values.Contains(word))
            {
                return List(name, "(hole_1)", "1", "", "1=1", name + ",");
            }
            char last = LastChar(before);
            if (last == '\0' || last == ';')
            {
                return List("", "SELECT 1", name, "WITH " + name + " AS (SELECT 1 AS hole_c)", "SELECT 1 AS hole_c FROM " + name);
            }
            if (",(=+-*/<>%".IndexOf(last) >= 0)
            {
                return List(name, "1=1", name + ", 1", name + " = 1", "SELECT 1 AS hole_c", "", name + " int", "1", "SELECT 1 AS hole_c FROM " + name);
            }
            return List("", " AND 1=1", ", " + name, " " + name, " WHERE 1=1", " (hole_1)", " = 1", " CROSS JOIN " + name, ", " + name + " = 1",
                " UNION ALL SELECT 1", " ORDER BY 1", " + 1", " AS " + name);
        }

        static List<string> List(params string[] items)
        {
            return new List<string>(items);
        }

        static char LastChar(string text)
        {
            string t = text.TrimEnd();
            return t.Length == 0 ? '\0' : t[t.Length - 1];
        }

        static string LastWord(string text)
        {
            string t = text.TrimEnd();
            int i = t.Length;
            while (i > 0 && IsWord(t[i - 1]))
            {
                i--;
            }
            return t.Substring(i);
        }
    }
}
