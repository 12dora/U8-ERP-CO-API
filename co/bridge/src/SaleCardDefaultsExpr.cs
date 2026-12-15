using System;
using System.Globalization;

namespace U8Co
{
    // U8 单据元数据条件与计算表达式求值（纯函数，不连 COM、不查库；SQL 参数化见 SaleCardDefaultsSql.cs）。
    internal static partial class SaleCardDefaultsExpr
    {
        const NumberStyles PlainNum = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

        static readonly string[] DateFormats = new string[]
        {
            "yyyy-MM-dd", "yyyy-M-d", "yyyy/MM/dd", "yyyy/M/d",
            "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy/MM/dd HH:mm:ss"
        };

        // 求值 SA_VoucherCellCheck 的 checkcondition；含未支持记号或语法时返回 false。
        internal static bool EvalCondition(string cond, Func<string, string, string> lookup, out bool matched, out string reason)
        {
            matched = false;
            reason = "";
            string text = cond == null ? "" : cond.Trim();
            if (text.Length == 0)
            {
                matched = true;
                return true;
            }
            if (text.IndexOf('@') >= 0)
            {
                reason = "条件含未支持变量";
                return false;
            }
            CondParser parser = new CondParser(text, lookup);
            bool ok = parser.Eval(out matched);
            if (!ok)
            {
                reason = parser.Error.Length > 0 ? parser.Error : "条件表达式无法解析";
            }
            return ok;
        }

        // 求值 calc 的 cellcheck 右值：仅支持 Date("[S,col]")、字段引用、纯字面量，其余跳过并报告。
        internal static bool EvalCalcExpr(string expr, Func<string, string, string> lookup, out string value, out string reason)
        {
            value = "";
            reason = "";
            string text = expr == null ? "" : expr.Trim();
            if (text.Length == 0 || text.IndexOf('@') >= 0)
            {
                reason = "计算表达式为空或含未支持变量";
                return false;
            }
            string sec;
            string col;
            if (TryReadDateCall(text, out sec, out col))
            {
                return ResolveDateRef(lookup, sec, col, out value, out reason);
            }
            if (TryParseFieldRef(text, out sec, out col))
            {
                value = ReadLookup(lookup, sec, col);
                return true;
            }
            if (IsSingleQuotedString(text))
            {
                return EvalQuotedCalc(text.Substring(1, text.Length - 2), lookup, out value, out reason);
            }
            decimal num;
            if (decimal.TryParse(text, PlainNum, CultureInfo.InvariantCulture, out num))
            {
                value = text;
                return true;
            }
            reason = "未支持的计算表达式";
            return false;
        }

        static bool IsSingleQuotedString(string text)
        {
            return text.Length >= 2 && text[0] == '"' && text[text.Length - 1] == '"'
                && text.IndexOf('"', 1) == text.Length - 1;
        }

        static string ReadLookup(Func<string, string, string> lookup, string sec, string col)
        {
            return lookup == null ? "" : (lookup(sec, col) ?? "");
        }

        internal static bool TryParseDate(string text, out DateTime value)
        {
            value = DateTime.MinValue;
            string t = text == null ? "" : text.Trim();
            if (t.Length == 0)
            {
                return false;
            }
            // 仅接受年-月-日或年/月/日顺序，避免把 05/10/2026 按美式月/日误读。
            return DateTime.TryParseExact(t, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
        }

        // 按 VB Val() 语义解析前导十进制数（不认千分位、货币符号、括号或科学计数法）："1,000"→1、"12abc"→12。
        internal static decimal ParseVbVal(string text)
        {
            string s = text == null ? "" : text.TrimStart();
            if (s.Length == 0)
            {
                return 0m;
            }
            int i = (s[0] == '+' || s[0] == '-') ? 1 : 0;
            bool hasDigit;
            int end = ScanVbDigits(s, i, out hasDigit);
            decimal num;
            return hasDigit && decimal.TryParse(s.Substring(0, end), PlainNum, CultureInfo.InvariantCulture, out num) ? num : 0m;
        }

        static int ScanVbDigits(string s, int i, out bool hasDigit)
        {
            hasDigit = false;
            bool hasDot = false;
            while (i < s.Length)
            {
                if (char.IsDigit(s[i])) { hasDigit = true; i++; continue; }
                if (s[i] == '.' && !hasDot) { hasDot = true; i++; continue; }
                break;
            }
            return i;
        }

        internal static string FormatDate(DateTime dt)
        {
            return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        internal static bool DateLater(string a, string b)
        {
            DateTime da;
            DateTime db;
            return TryParseDate(a, out da) && TryParseDate(b, out db) && da.Date > db.Date;
        }

        static bool EvalQuotedCalc(string inner, Func<string, string, string> lookup, out string value, out string reason)
        {
            value = "";
            reason = "";
            string sec;
            string col;
            if (TryParseFieldRef(inner, out sec, out col))
            {
                value = lookup == null ? "" : (lookup(sec, col) ?? "");
                return true;
            }
            if (inner.IndexOf('[') >= 0 || inner.IndexOf(']') >= 0)
            {
                reason = "未支持的字符串计算表达式";
                return false;
            }
            value = inner;
            return true;
        }

        static bool ResolveDateRef(Func<string, string, string> lookup, string sec, string col, out string value, out string reason)
        {
            value = "";
            reason = "";
            string raw = lookup == null ? "" : (lookup(sec, col) ?? "").Trim();
            if (raw.Length == 0)
            {
                return true;
            }
            DateTime dt;
            if (!TryParseDate(raw, out dt))
            {
                reason = "日期值无法解析";
                return false;
            }
            value = FormatDate(dt);
            return true;
        }

        static bool TryReadDateCall(string text, out string sec, out string col)
        {
            sec = "";
            col = "";
            if (!text.StartsWith("date(", StringComparison.OrdinalIgnoreCase) || !text.EndsWith(")", StringComparison.Ordinal))
            {
                return false;
            }
            string inner = text.Substring(5, text.Length - 6).Trim();
            if (inner.Length >= 2 && inner[0] == '"' && inner[inner.Length - 1] == '"')
            {
                inner = inner.Substring(1, inner.Length - 2).Trim();
            }
            return TryParseFieldRef(inner, out sec, out col);
        }
    }
}
