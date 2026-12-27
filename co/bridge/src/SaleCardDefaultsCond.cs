using System;
using System.Globalization;

namespace U8Co
{
    // U8 单据元数据条件表达式递归下降求值器（与 SaleCardDefaultsExpr.cs 同属一个 partial 类）。
    internal static partial class SaleCardDefaultsExpr
    {
        // 轻量递归下降条件求值器，只支持 U8 元数据里的 |、&、()、比较运算符、Date(...)、val(...)、字面量与 [S,col]。
        sealed class CondParser
        {
            const int MaxDepth = 64;
            readonly string src;
            readonly Func<string, string, string> lookup;
            int pos;
            int depth;
            bool depthExceeded;
            internal string Error = "";

            internal CondParser(string src, Func<string, string, string> lookup)
            {
                this.src = src;
                this.lookup = lookup;
            }

            internal bool Eval(out bool result)
            {
                result = false;
                bool val;
                if (!ParseOr(out val))
                {
                    return false;
                }
                SkipWs();
                if (pos < src.Length)
                {
                    Error = "条件尾部有多余字符";
                    return false;
                }
                result = val;
                return true;
            }

            bool ParseOr(out bool val)
            {
                if (!ParseAnd(out val)) { return false; }
                while (Consume('|'))
                {
                    bool rhs;
                    if (!ParseAnd(out rhs)) { return false; }
                    val = val || rhs;
                }
                return true;
            }

            bool ParseAnd(out bool val)
            {
                if (!ParseAtom(out val)) { return false; }
                while (Consume('&'))
                {
                    bool rhs;
                    if (!ParseAtom(out rhs)) { return false; }
                    val = val && rhs;
                }
                return true;
            }

            bool ParseAtom(out bool val)
            {
                val = false;
                SkipWs();
                if (pos < src.Length && src[pos] == '(')
                {
                    bool hit;
                    if (!TryParseParenAtom(out hit, out val))
                    {
                        return false;
                    }
                    if (hit)
                    {
                        return true;
                    }
                }
                return ParseCompare(out val);
            }

            bool TryParseParenAtom(out bool hit, out bool val)
            {
                hit = false;
                val = false;
                if (depth >= MaxDepth)
                {
                    depthExceeded = true;
                    Error = "条件嵌套层数过多";
                    return false;
                }
                int saved = pos;
                pos++;
                depth++;
                bool inner;
                bool ok = ParseOr(out inner) && Consume(')');
                depth--;
                if (ok)
                {
                    hit = true;
                    val = inner;
                    return true;
                }
                if (depthExceeded)
                {
                    return false;
                }
                pos = saved;
                Error = "";
                return true;
            }

            bool ParseCompare(out bool val)
            {
                val = false;
                Operand left;
                if (!ParseOperand(out left)) { return false; }
                string op = ReadOp();
                if (op.Length == 0)
                {
                    Error = "缺少比较运算符";
                    return false;
                }
                Operand right;
                if (!ParseOperand(out right)) { return false; }
                return EvalCompare(left, op, right, out val);
            }

            bool ParseOperand(out Operand op)
            {
                op = new Operand();
                SkipWs();
                if (pos >= src.Length)
                {
                    Error = "条件不完整";
                    return false;
                }
                if (src[pos] == '"') { return ReadStringOperand(out op); }
                if (TryKeyword("date(") || TryKeyword("val(")) { return ReadFuncOperand(out op); }
                return ReadNumberOperand(out op);
            }

            bool ReadStringOperand(out Operand op)
            {
                op = new Operand();
                string raw;
                if (!ReadQuoted(out raw)) { return false; }
                op.Kind = "S";
                op.Str = ExpandRefs(raw);
                return true;
            }

            bool ReadFuncOperand(out Operand op)
            {
                op = new Operand();
                bool isDate = TryKeyword("date(");
                pos += isDate ? 5 : 4;
                SkipWs();
                string arg;
                if (pos >= src.Length || src[pos] != '"' || !ReadQuoted(out arg))
                {
                    Error = "函数参数格式不支持";
                    return false;
                }
                if (!Consume(')'))
                {
                    Error = "函数缺少右括号";
                    return false;
                }
                arg = ExpandRefs(arg);
                if (isDate)
                {
                    op.Kind = "D";
                    op.HasDate = TryParseDate(arg, out op.Date);
                    return true;
                }
                op.Kind = "N";
                op.Num = ParseVbVal(arg);
                return true;
            }

            bool ReadNumberOperand(out Operand op)
            {
                op = new Operand();
                int start = pos;
                if (pos < src.Length && IsSignChar(src[pos])) { pos++; }
                while (pos < src.Length && IsNumChar(src[pos])) { pos++; }
                decimal n;
                if (pos == start || !decimal.TryParse(src.Substring(start, pos - start), PlainNum, CultureInfo.InvariantCulture, out n))
                {
                    Error = "未支持的操作数";
                    return false;
                }
                op.Kind = "N";
                op.Num = n;
                return true;
            }

            static bool IsSignChar(char c) { return c == '-' || c == '+'; }
            static bool IsNumChar(char c) { return char.IsDigit(c) || c == '.'; }

            bool ReadQuoted(out string text)
            {
                text = "";
                pos++;
                int start = pos;
                while (pos < src.Length && src[pos] != '"') { pos++; }
                if (pos >= src.Length)
                {
                    Error = "引号未闭合";
                    return false;
                }
                text = src.Substring(start, pos - start);
                pos++;
                return true;
            }

            string ExpandRefs(string raw)
            {
                string sec;
                string col;
                if (TryParseFieldRef(raw, out sec, out col))
                {
                    return lookup == null ? "" : (lookup(sec, col) ?? "");
                }
                return raw;
            }

            string ReadOp()
            {
                SkipWs();
                if (pos + 1 < src.Length)
                {
                    string two = src.Substring(pos, 2);
                    if (IsTwoCharOp(two))
                    {
                        pos += 2;
                        return two;
                    }
                }
                if (pos < src.Length && IsOneCharOp(src[pos]))
                {
                    return src[pos++].ToString();
                }
                return "";
            }

            static bool IsTwoCharOp(string s) { return s == "<>" || s == "<=" || s == ">="; }
            static bool IsOneCharOp(char c) { return c == '=' || c == '<' || c == '>'; }

            bool EvalCompare(Operand a, string op, Operand b, out bool val)
            {
                val = false;
                if (a.Kind == "D" && b.Kind == "D")
                {
                    val = CompareDates(a, op, b);
                    return true;
                }
                if (a.Kind == "N" || b.Kind == "N")
                {
                    return CompareNums(a, op, b, out val);
                }
                val = ApplyCmp(string.Compare(a.Str.Trim(), b.Str.Trim(), StringComparison.OrdinalIgnoreCase), op);
                return true;
            }

            static bool CompareDates(Operand a, string op, Operand b)
            {
                if (!a.HasDate || !b.HasDate)
                {
                    return op == "=" ? (!a.HasDate && !b.HasDate) : (op == "<>" && a.HasDate != b.HasDate);
                }
                return ApplyCmp(a.Date.Date.CompareTo(b.Date.Date), op);
            }

            bool CompareNums(Operand a, string op, Operand b, out bool val)
            {
                val = false;
                decimal na;
                decimal nb;
                if (!ToNum(a, out na) || !ToNum(b, out nb))
                {
                    Error = "数值比较类型不匹配";
                    return false;
                }
                val = ApplyCmp(na.CompareTo(nb), op);
                return true;
            }

            static bool ToNum(Operand op, out decimal num)
            {
                if (op.Kind == "N") { num = op.Num; return true; }
                string t = op.Str == null ? "" : op.Str.Trim();
                if (t.Length == 0) { num = 0m; return true; }
                return decimal.TryParse(t, PlainNum, CultureInfo.InvariantCulture, out num);
            }

            static bool ApplyCmp(int cmp, string op)
            {
                if (op == "=") { return cmp == 0; }
                if (op == "<>") { return cmp != 0; }
                if (op == "<") { return cmp < 0; }
                if (op == ">") { return cmp > 0; }
                return op == "<=" ? cmp <= 0 : cmp >= 0;
            }

            bool TryKeyword(string kw)
            {
                return pos + kw.Length <= src.Length
                    && string.Compare(src, pos, kw, 0, kw.Length, StringComparison.OrdinalIgnoreCase) == 0;
            }

            bool Consume(char ch)
            {
                SkipWs();
                if (pos < src.Length && src[pos] == ch)
                {
                    pos++;
                    return true;
                }
                return false;
            }

            void SkipWs()
            {
                while (pos < src.Length && char.IsWhiteSpace(src[pos])) { pos++; }
            }
        }

        sealed class Operand
        {
            public string Kind = "S";
            public string Str = "";
            public decimal Num;
            public DateTime Date;
            public bool HasDate;
        }
    }
}
