using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 按数据库列的类型校验一个值（项目额外栏目、批次属性）：类型取 sys.columns，校验沿用 ArcCusValue。
    // 空串表示清空，由调用处按列是否可空处理；整数、小数给出规范写法，日期 yyyy-MM-dd，布尔 0 / 1。
    // 整数、定点数按列类型的范围和小数位数校验，float / real 沿用 ArcCusValue 的位数上限。
    internal static class ArcColType
    {
        // {0} 是连接 sys.columns（别名 c）的来源和条件；参数随来源而定。
        internal const string Select = "SELECT c.name AS col, TYPE_NAME(c.system_type_id) AS type, CONVERT(int, c.max_length) AS bytes,"
            + " CONVERT(int, c.precision) AS prec, CONVERT(int, c.scale) AS scale, CONVERT(int, c.is_nullable) AS nul FROM {0}";
        const int MaxText = 2000;
        static readonly string[] Wholes = new string[] { "tinyint", "smallint", "int", "bigint" };
        static readonly string[] Reals = new string[] { "float", "real" };
        static readonly string[] Exacts = new string[] { "decimal", "numeric", "money", "smallmoney" };
        // 整数、货币类型的取值范围（含两端）；decimal / numeric 按精度另算。
        static readonly Dictionary<string, decimal[]> Ranges = new Dictionary<string, decimal[]>(StringComparer.Ordinal)
        {
            { "tinyint", new decimal[] { byte.MinValue, byte.MaxValue } },
            { "smallint", new decimal[] { short.MinValue, short.MaxValue } },
            { "int", new decimal[] { int.MinValue, int.MaxValue } },
            { "bigint", new decimal[] { long.MinValue, long.MaxValue } },
            { "smallmoney", new decimal[] { -214748.3648m, 214748.3647m } },
            { "money", new decimal[] { -922337203685477.5808m, 922337203685477.5807m } }
        };
        const string PlainFormat = "0.############################";
        const string LastSmallDay = "2079-06-06";
        const NumberStyles Plain = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

        // 不支持的类型返回 null。key 是调用方用的字段名（错误路径 fields.<key>）。
        internal static ArcColDef Of(Dictionary<string, object> row, string key)
        {
            string column = CoRows.Col(row, "col");
            ArcCusCol col = new ArcCusCol();
            col.Key = key;
            col.Column = column;
            col.Label = column;
            string type = CoRows.Col(row, "type").ToLowerInvariant();
            if (!Text(col, type, CoRows.AsId(CoRows.Col(row, "bytes"))) && !Number(col, type) && !Other(col, type))
            {
                return null;
            }
            ArcColDef def = new ArcColDef();
            def.Col = col;
            def.Type = type;
            def.Nullable = CoRows.Col(row, "nul") == "1";
            def.Precision = CoRows.AsId(CoRows.Col(row, "prec"));
            def.Scale = CoRows.AsId(CoRows.Col(row, "scale"));
            return def;
        }

        static bool Text(ArcCusCol col, string type, int bytes)
        {
            bool wide = type == "nvarchar" || type == "nchar" || type == "ntext";
            if (!wide && type != "varchar" && type != "char" && type != "text")
            {
                return false;
            }
            col.Kind = ArcCusCol.KText;
            int length = wide ? bytes / 2 : bytes;
            // max_length：-1 是 (max)，ntext / text 是指针长度 16。
            col.Max = bytes <= 0 || type.EndsWith("text", StringComparison.Ordinal) ? MaxText : length;
            return true;
        }

        static bool Number(ArcCusCol col, string type)
        {
            if (Array.IndexOf(Wholes, type) >= 0)
            {
                col.Kind = ArcCusCol.KInt;
                return true;
            }
            col.Kind = ArcCusCol.KNum;
            return Array.IndexOf(Reals, type) >= 0 || Array.IndexOf(Exacts, type) >= 0;
        }

        // 整数、定点列：不带指数；小数位数按列（末尾的 0 不计），取值在列类型范围内。
        static string Exact(ArcColDef def, string text, string path)
        {
            string t = text.Trim();
            decimal v = Held(t, path);
            bool whole = def.Col.Kind == ArcCusCol.KInt;
            int scale = whole ? 0 : def.Type.EndsWith("money", StringComparison.Ordinal) ? 4 : def.Scale;
            int places = t.IndexOf('.') < 0 ? 0 : ArcCusValue.Fraction(t.TrimEnd('0'));
            if (places > scale)
            {
                string rule = whole ? " 必须是整数" : " 最多 " + scale.ToString(CultureInfo.InvariantCulture) + " 位小数";
                throw ArcReq.Bad(path + rule, path);
            }
            if (!InRange(def, v))
            {
                throw ArcReq.Bad(path + " 超出列类型 " + def.Type + " 的取值范围", path);
            }
            return (v == 0m ? 0m : v).ToString(PlainFormat, CultureInfo.InvariantCulture);
        }

        // 写入值经 C# decimal 传给 U8；表示不下的数（超出范围或会被舍入）拒绝。
        static decimal Held(string text, string path)
        {
            string written = Canon(text);
            if (written == null)
            {
                throw ArcReq.Bad(path + " 必须是数字", path);
            }
            decimal v;
            if (!decimal.TryParse(written, Plain, CultureInfo.InvariantCulture, out v)
                || v.ToString(PlainFormat, CultureInfo.InvariantCulture) != written)
            {
                throw ArcReq.Bad(path + " 超出可精确写入的精度：小数最多 28 位，去掉小数点后的整数不超过 79228162514264337593543950335", path);
            }
            return v;
        }

        // 去掉正号、整数前导零和小数末尾零后的写法；不是不带指数的十进制数返回 null。
        static string Canon(string text)
        {
            bool negative = text.StartsWith("-", StringComparison.Ordinal);
            bool signed = negative || text.StartsWith("+", StringComparison.Ordinal);
            string[] parts = text.Substring(signed ? 1 : 0).Split('.');
            if (!Digits(parts))
            {
                return null;
            }
            string whole = parts[0].TrimStart('0');
            string fraction = parts.Length == 2 ? parts[1].TrimEnd('0') : "";
            string number = (whole.Length == 0 ? "0" : whole) + (fraction.Length == 0 ? "" : "." + fraction);
            return negative && number != "0" ? "-" + number : number;
        }

        // 整数和小数两段：至少有一位数字，没有别的字符。
        static bool Digits(string[] parts)
        {
            string digits = string.Concat(parts);
            return parts.Length <= 2 && digits.Length > 0 && digits.Trim("0123456789".ToCharArray()).Length == 0;
        }

        static bool InRange(ArcColDef def, decimal v)
        {
            decimal[] range;
            return Ranges.TryGetValue(def.Type, out range) ? v >= range[0] && v <= range[1] : Fits(v, def.Precision - def.Scale);
        }

        // decimal(p,s)：整数部分最多 p-s 位；超过 C# decimal 能表示的位数时不必再查。
        static bool Fits(decimal v, int digits)
        {
            if (digits > 28)
            {
                return true;
            }
            decimal limit = 1m;
            for (int i = 0; i < digits; i++)
            {
                limit *= 10m;
            }
            return Math.Abs(v) < limit;
        }

        // 读回值与写入值是否相同：定点按数值，float / real 按各自精度，定长文本不计尾部空格。
        internal static bool Same(ArcColDef def, string stored, string wanted)
        {
            if (def.Col.Kind == ArcCusCol.KText)
            {
                bool padded = def.Type == "char" || def.Type == "nchar";
                return padded ? stored.TrimEnd(' ') == wanted.TrimEnd(' ') : stored == wanted;
            }
            if (def.Col.Kind != ArcCusCol.KNum && def.Col.Kind != ArcCusCol.KInt)
            {
                return stored == wanted;
            }
            if (Array.IndexOf(Reals, def.Type) >= 0)
            {
                return Rounded(def.Type, stored) == Rounded(def.Type, wanted);
            }
            decimal a;
            decimal b;
            return decimal.TryParse(stored, NumberStyles.Float, CultureInfo.InvariantCulture, out a)
                && decimal.TryParse(wanted, NumberStyles.Float, CultureInfo.InvariantCulture, out b) ? a == b : stored == wanted;
        }

        static string Rounded(string type, string text)
        {
            double v;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
            {
                return text;
            }
            return type == "real" ? ((float)v).ToString("G7", CultureInfo.InvariantCulture)
                : v.ToString("G15", CultureInfo.InvariantCulture);
        }

        static bool Other(ArcCusCol col, string type)
        {
            if (type == "bit")
            {
                col.Kind = ArcCusCol.KBit;
                return true;
            }
            col.Kind = ArcCusCol.KDate;
            return type == "datetime" || type == "smalldatetime" || type == "date" || type == "datetime2";
        }

        // 调用方的值 → 写入值；null 表示写 NULL。
        internal static string Parse(ArcColDef def, string text)
        {
            string path = FieldPath.Join("fields", def.Col.Key);
            if (text.Length == 0)
            {
                if (def.Nullable)
                {
                    return null;
                }
                if (def.Col.Kind == ArcCusCol.KText)
                {
                    return "";
                }
                throw ArcReq.Bad(path + " 不能为空", path);
            }
            bool numeric = def.Col.Kind == ArcCusCol.KNum || def.Col.Kind == ArcCusCol.KInt;
            if (numeric && Array.IndexOf(Reals, def.Type) < 0)
            {
                return Exact(def, text, path);
            }
            string value = ArcCusValue.Parse(def.Col, text, path, false);
            if (def.Type == "smalldatetime" && string.CompareOrdinal(value, LastSmallDay) > 0)
            {
                throw ArcReq.Bad(path + " 不能晚于 " + LastSmallDay, path);
            }
            return value;
        }

        // 参数占位：日期按 ODBC 规范样式转换，不受会话语言影响。
        internal static string Placeholder(ArcColDef def)
        {
            return def.Col.Kind == ArcCusCol.KDate ? "CONVERT(datetime, ?, 120)" : "?";
        }

        internal static string Quote(string column)
        {
            return "[" + column.Replace("]", "]]") + "]";
        }
    }

    // 一列的校验定义：取值种类（ArcCusCol）、SQL 类型与精度、是否可空。固定栏目没有 SQL 类型。
    internal sealed class ArcColDef
    {
        public ArcCusCol Col;
        public string Type;
        public bool Nullable;
        public int Precision;
        public int Scale;
    }
}
