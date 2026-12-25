using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 生成单据上的自定义项（表头 cdefine1–16、表体 cdefine22–37）：键名、取值校验、来源列、写进新行，都在这里。
    // 请求给了的字段以请求为准（空串即留空），没给的取来源单据的同名列，与 U8 参照生单一致。类型由 U8 固定：日期、整数、数值、文本。
    internal static class GenDefines
    {
        const string Prefix = "cdefine";
        const int HeadFrom = 1;
        const int HeadTo = 16;
        const int LineFrom = 22;
        const int LineTo = 37;
        static readonly int[] Dates = new int[] { 4, 6, 36, 37 };
        static readonly int[] Ints = new int[] { 5, 15, 34, 35 };
        static readonly int[] Floats = new int[] { 7, 16, 26, 27 };

        internal static bool HeadKey(string low)
        {
            return Within(low, HeadFrom, HeadTo);
        }

        internal static bool LineKey(string low)
        {
            return Within(low, LineFrom, LineTo);
        }

        // 来源查询的列（以逗号开头），取出的都是文本：日期 yyyy-MM-dd HH:mm:ss，数值不用本机格式。
        internal static string HeadCols(string alias)
        {
            return Cols(alias, HeadFrom, HeadTo);
        }

        internal static string LineCols(string alias)
        {
            return Cols(alias, LineFrom, LineTo);
        }

        // 登录前的取值校验；at 是出错字段的前缀（head / lines）。不是自定义项的键不管。
        internal static void Check(Dictionary<string, object> map, string at)
        {
            if (map == null)
            {
                return;
            }
            foreach (KeyValuePair<string, object> kv in map)
            {
                string low = kv.Key == null ? "" : kv.Key.ToLowerInvariant();
                if (HeadKey(low) || LineKey(low))
                {
                    CheckValue(FieldPath.Join(at, kv.Key), int.Parse(low.Substring(Prefix.Length), CultureInfo.InvariantCulture),
                        MfgReq.Text(map, low));
                }
            }
        }

        internal static void StampHead(object dom, object row, List<string> schema, Dictionary<string, object> caller,
            Dictionary<string, object> source)
        {
            Stamp(dom, row, schema, Pick(caller, source, HeadFrom, HeadTo));
        }

        internal static void StampLine(object dom, object row, List<string> schema, Dictionary<string, object> caller,
            Dictionary<string, object> source)
        {
            Stamp(dom, row, schema, Pick(caller, source, LineFrom, LineTo));
        }

        // 请求优先，其次来源；都没有值的不写。
        internal static Dictionary<string, string> Pick(Dictionary<string, object> caller, Dictionary<string, object> source,
            int from, int to)
        {
            Dictionary<string, string> found = new Dictionary<string, string>();
            for (int n = from; n <= to; n++)
            {
                string key = Name(n);
                string value = MfgReq.Raw(caller, key) != null ? MfgReq.Text(caller, key) : CoRows.Col(source, key);
                if (value.Length > 0)
                {
                    found[key] = value;
                }
            }
            return found;
        }

        static void Stamp(object dom, object row, List<string> schema, Dictionary<string, string> values)
        {
            foreach (KeyValuePair<string, string> kv in values)
            {
                StockDom.SetCell(dom, row, kv.Key, kv.Value, schema);
            }
        }

        static void CheckValue(string field, int n, string text)
        {
            if (text.Length == 0)
            {
                return;
            }
            DateTime day;
            decimal number;
            if (Array.IndexOf(Dates, n) >= 0 && !DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out day))
            {
                throw BridgeException.BadField(field, "日期型自定义项必须是 yyyy-MM-dd");
            }
            if (Array.IndexOf(Floats, n) >= 0 && !StockUnits.Dec(text, out number))
            {
                throw BridgeException.BadField(field, "数值型自定义项必须是数");
            }
            if (Array.IndexOf(Ints, n) >= 0 && (!StockUnits.Dec(text, out number) || number != decimal.Truncate(number)
                || Math.Abs(number) > int.MaxValue))
            {
                throw BridgeException.BadField(field, "整数型自定义项必须是整数");
            }
        }

        static string Cols(string alias, int from, int to)
        {
            StringBuilder text = new StringBuilder();
            for (int n = from; n <= to; n++)
            {
                string col = alias + ".cDefine" + n.ToString(CultureInfo.InvariantCulture);
                text.Append(", ").Append(Expr(col, n)).Append(" as ").Append(Name(n));
            }
            return text.ToString();
        }

        static string Expr(string col, int n)
        {
            if (Array.IndexOf(Dates, n) >= 0)
            {
                return "convert(varchar(19), " + col + ", 120)";
            }
            if (Array.IndexOf(Floats, n) >= 0)
            {
                // 浮点先转 decimal 再转文本，不出科学计数。
                return "convert(varchar(60), convert(decimal(38,10), " + col + "))";
            }
            return Array.IndexOf(Ints, n) >= 0 ? "convert(varchar(20), " + col + ")" : col;
        }

        static string Name(int n)
        {
            return Prefix + n.ToString(CultureInfo.InvariantCulture);
        }

        static bool Within(string low, int from, int to)
        {
            return ArapReq.Span(low, Prefix, from, to);
        }
    }
}
