using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 显示模板的一行（voucheritems，ShowIt=1）：字段名、表头 / 表体、标题、位置（TabIndex、COX、COY）、枚举。
    internal sealed class ViewItem
    {
        public string Name;
        public bool Body;
        public string Label;
        public int Tab;
        public int X;
        public int Y;
        public int Row;
        public bool IsEnum;
        public string EnumType = "";

        internal ViewItem Copy()
        {
            return (ViewItem)MemberwiseClone();
        }
    }

    // 视图的一列：库里的写法和基础类型（TYPE_NAME(system_type_id)，userdecimal 这类自定义类型给出 decimal）。
    internal sealed class ViewCol
    {
        public string Name;
        public string Type;
    }

    // vouchers/view 的纯函数：标识符校验、cDefWhere 安全检查、模板项排序、值格式化、枚举显示。不连库，--selftest 用。
    internal static class VoucherViewShape
    {
        // 表头两项的 COY 相差不超过这个数（缇）算同一行：U8 表头行距 300 缇以上，模板设计器里同一行的控件常有一两百缇的错位。
        internal const int RowGap = 150;
        const int IdentMax = 128;
        const int WhereMax = 400;
        static readonly string[] WhereBanned = new string[] { ";", "--", "/*", "*/", "[", "]", "\"", "@", "#", "\\" };
        static readonly HashSet<string> WhereWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "and", "or", "not", "null", "is", "in", "like", "between"
        };
        static readonly HashSet<string> IntTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "tinyint", "smallint", "int", "bigint"
        };
        static readonly HashSet<string> DecTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "decimal", "numeric", "money", "smallmoney", "float", "real"
        };

        // 视图名、列名只收字母、数字和下划线（来自 U8 的 vouchers / voucheritems / sys.columns，不来自调用方）。
        internal static bool Ident(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > IdentMax)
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
            if (c == '_' || (c >= '0' && c <= '9'))
            {
                return true;
            }
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        }

        // 校验过的标识符加方括号；不合格时 500（元数据异常，不是调用方的错）。
        internal static string Quote(string name)
        {
            if (!Ident(name))
            {
                throw new BridgeException(500, "internal", "U8 元数据里的视图名或列名无效");
            }
            return "[" + name + "]";
        }

        // 回执号列 ReceiptNOFieldName（如 ccheckcode、cdlcode{##}irowno）的表头部分；不合格返回 null。
        internal static string CodeField(string raw)
        {
            string text = (raw ?? "").Trim();
            int at = text.IndexOf("{##}", StringComparison.Ordinal);
            if (at >= 0)
            {
                text = text.Substring(0, at).Trim();
            }
            return Ident(text) ? text : null;
        }

        // vouchers.cDefWhere（如 cvouchtype='QM04'）能否原样加在显示视图上：只含列名（必须是该视图的列）、少数关键字、
        // 单引号常量、数字和比较符，没有注释、分号、方括号、变量；括号必须配对（否则 "1=1) OR (1=1" 会跳出外面的
        // " AND (…)"，让主键条件失效），列名后面不能紧跟 "("（不能当函数调用）。能用返回去掉首尾空白的文本，否则 null（不加这个条件）。
        internal static string SafeWhere(string text, IDictionary<string, ViewCol> cols)
        {
            string w = (text ?? "").Trim();
            if (w.Length == 0 || w.Length > WhereMax || cols == null || Banned(w))
            {
                return null;
            }
            return Scan(w, cols) ? w : null;
        }

        static bool Banned(string w)
        {
            for (int i = 0; i < WhereBanned.Length; i++)
            {
                if (w.IndexOf(WhereBanned[i], StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        // 逐个记号读完且括号配对返回 true。
        static bool Scan(string w, IDictionary<string, ViewCol> cols)
        {
            int at = 0;
            int depth = 0;
            bool afterColumn = false;
            while (at >= 0 && at < w.Length)
            {
                char c = w[at];
                int next = c == '(' || c == ')' ? Paren(c, afterColumn, ref depth, at) : WhereToken(w, at, cols);
                if (next > at && !char.IsWhiteSpace(c))
                {
                    afterColumn = IsColumn(w, at, next);
                }
                at = next;
            }
            return at >= 0 && depth == 0;
        }

        // 括号：深度加减，")" 多于 "(" 或 "(" 紧跟列名（中间只有空白）时返回 -1。
        static int Paren(char c, bool afterColumn, ref int depth, int at)
        {
            if (c == '(' && afterColumn)
            {
                return -1;
            }
            depth += c == '(' ? 1 : -1;
            return depth < 0 ? -1 : at + 1;
        }

        // [at, next) 是不是列名（字母开头且不是关键字；N'…' 的前缀 N 后面是引号，不会再接括号）。
        static bool IsColumn(string w, int at, int next)
        {
            char c = w[at];
            return (char.IsLetter(c) || c == '_') && !WhereWords.Contains(w.Substring(at, next - at));
        }

        // 读一个记号（括号以外），返回下一个位置；不允许的记号返回 -1。
        static int WhereToken(string w, int at, IDictionary<string, ViewCol> cols)
        {
            char c = w[at];
            if (c == '\'')
            {
                return Quoted(w, at);
            }
            if (char.IsLetter(c) || c == '_')
            {
                int end = Run(w, at);
                return WordOk(w, at, end, cols) ? end : -1;
            }
            if (c >= '0' && c <= '9')
            {
                return Digits(w, at);
            }
            return char.IsWhiteSpace(c) || " =<>!,.".IndexOf(c) >= 0 ? at + 1 : -1;
        }

        // 字母开头的记号：N'...' 的前缀 N、允许的关键字，或该视图的列名。
        static bool WordOk(string w, int at, int end, IDictionary<string, ViewCol> cols)
        {
            string word = w.Substring(at, end - at);
            if (string.Equals(word, "N", StringComparison.OrdinalIgnoreCase) && end < w.Length && w[end] == '\'')
            {
                return true;
            }
            return WhereWords.Contains(word) || (Ident(word) && cols.ContainsKey(word));
        }

        // 数字常量：只收数字和小数点（1union 这样的写法拆成 1 和 union，union 再被拒绝）。
        static int Digits(string w, int at)
        {
            int end = at;
            while (end < w.Length && ((w[end] >= '0' && w[end] <= '9') || w[end] == '.'))
            {
                end++;
            }
            return end;
        }

        static int Run(string w, int at)
        {
            int end = at;
            while (end < w.Length && (char.IsLetterOrDigit(w[end]) || w[end] == '_' || w[end] == '.'))
            {
                end++;
            }
            return end;
        }

        // 单引号常量（'' 是一个引号）：返回结束引号之后的位置，没有结束引号返回 -1。
        static int Quoted(string w, int at)
        {
            int i = at + 1;
            while (i < w.Length)
            {
                if (w[i] != '\'')
                {
                    i++;
                    continue;
                }
                if (i + 1 < w.Length && w[i + 1] == '\'')
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            return -1;
        }

        // 表头按 U8 客户端的版面：COY 分行（相差不超过 RowGap 算同一行），行内按 COX，再按 TabIndex、字段名。
        // TabIndex 只是焦点顺序，与版面不一致（产品检验单默认模板的 CCHKCONCLUSION TabIndex 为 0，却在第五行右侧）。
        internal static List<ViewItem> OrderHead(List<ViewItem> items)
        {
            List<ViewItem> list = new List<ViewItem>(items);
            list.Sort(ByY);
            int row = -1;
            int top = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (row < 0 || list[i].Y - top > RowGap)
                {
                    row++;
                    top = list[i].Y;
                }
                list[i].Row = row;
            }
            list.Sort(ByRow);
            return list;
        }

        // 表体按网格列序：表体项的 COY 是列号（销售订单默认模板：cinvcode 2、cinvname 3、cinvstd 5、iquantity 9、itaxunitprice 13……），
        // 相同时按 TabIndex、COX、字段名。
        internal static List<ViewItem> OrderBody(List<ViewItem> items)
        {
            List<ViewItem> list = new List<ViewItem>(items);
            list.Sort(ByColumn);
            return list;
        }

        static int ByY(ViewItem a, ViewItem b)
        {
            int c = a.Y.CompareTo(b.Y);
            return c != 0 ? c : Then(a.X.CompareTo(b.X), a, b);
        }

        static int ByRow(ViewItem a, ViewItem b)
        {
            int c = a.Row.CompareTo(b.Row);
            return c != 0 ? c : Then(a.X.CompareTo(b.X), a, b);
        }

        static int ByColumn(ViewItem a, ViewItem b)
        {
            int c = a.Y.CompareTo(b.Y);
            if (c != 0)
            {
                return c;
            }
            c = a.Tab.CompareTo(b.Tab);
            return c != 0 ? c : Then(a.X.CompareTo(b.X), a, b);
        }

        static int Then(int first, ViewItem a, ViewItem b)
        {
            if (first != 0)
            {
                return first;
            }
            int c = a.Tab.CompareTo(b.Tab);
            return c != 0 ? c : string.CompareOrdinal(a.Name.ToLowerInvariant(), b.Name.ToLowerInvariant());
        }

        // 视图里的一个值（Rows 读出的文本）按列类型给成 JSON：bit 为 true / false，整数为整数，小数去掉尾部的 0，
        // 日期保持 Rows 的 yyyy-MM-dd（非零点时带 HH:mm:ss），定长字符去掉尾部空格；null、空白串为 null。
        internal static object Value(string raw, string type)
        {
            if (raw == null)
            {
                return null;
            }
            string t = type ?? "";
            if (string.Equals(t, "bit", StringComparison.OrdinalIgnoreCase))
            {
                return Bit(raw);
            }
            object number = Number(raw, t);
            if (number != null)
            {
                return number;
            }
            bool fixedLen = string.Equals(t, "char", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "nchar", StringComparison.OrdinalIgnoreCase);
            string text = fixedLen ? raw.TrimEnd() : raw;
            return text.Trim().Length == 0 ? null : text;
        }

        static object Bit(string raw)
        {
            string text = raw.Trim();
            if (text == "1" || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (text == "0" || string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return text.Length == 0 ? null : (object)text;
        }

        // 整数、小数类型且能解析时返回数值，否则 null（照文本处理）；NaN、无穷大不是合法 JSON 数值，也照文本处理。
        static object Number(string raw, string type)
        {
            string text = raw.Trim();
            if (IntTypes.Contains(type))
            {
                long n;
                if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
                {
                    return n;
                }
                return null;
            }
            if (!DecTypes.Contains(type))
            {
                return null;
            }
            decimal d;
            if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
            {
                return Trim(d);
            }
            double f;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out f)
                && !double.IsNaN(f) && !double.IsInfinity(f))
            {
                return f;
            }
            return null;
        }

        // 去掉小数尾部的 0，数值不变（21000.000000 → 21000）。
        internal static decimal Trim(decimal value)
        {
            return value / 1.0000000000000000000000000000m;
        }

        // 枚举的显示名：先按原文本找 EnumCode（不分大小写），再按格式化后的数值文本（1.000000 → 1）找；找不到为 null。
        internal static string Display(string raw, object value, Dictionary<string, string> names)
        {
            if (raw == null || names == null || names.Count == 0)
            {
                return null;
            }
            string name;
            if (names.TryGetValue(raw.Trim(), out name))
            {
                return name;
            }
            // bit 列：Rows 读出 "1" / "0"，Value 给 true / false；AA_Enum 的编码可能是 True / False（如 QM.BOOLEAN）。
            bool formatted = value is decimal || value is long || value is bool;
            if (formatted && names.TryGetValue(Convert.ToString(value, CultureInfo.InvariantCulture), out name))
            {
                return name;
            }
            return null;
        }

        // MetaFieldsTpl.Enums 的结果（EnumType → [{code, name}]）换成 EnumType → (code → name)。
        internal static Dictionary<string, Dictionary<string, string>> EnumNames(Dictionary<string, List<object>> raw)
        {
            Dictionary<string, Dictionary<string, string>> map =
                new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            if (raw == null)
            {
                return map;
            }
            foreach (KeyValuePair<string, List<object>> pair in raw)
            {
                Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < pair.Value.Count; i++)
                {
                    Dictionary<string, object> item = pair.Value[i] as Dictionary<string, object>;
                    string code = item == null ? "" : Convert.ToString(item["code"], CultureInfo.InvariantCulture).Trim();
                    if (code.Length > 0 && !names.ContainsKey(code))
                    {
                        names[code] = Convert.ToString(item["name"], CultureInfo.InvariantCulture);
                    }
                }
                map[pair.Key] = names;
            }
            return map;
        }

        // 逗号分隔的 [列] 清单。
        internal static string Columns(List<string> names)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < names.Count; i++)
            {
                sb.Append(i == 0 ? "" : ", ").Append(Quote(names[i]));
            }
            return sb.ToString();
        }
    }
}
