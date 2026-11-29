using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 总账选项的登录后校验（只读 SQL）。U8 的 AccInformationDao.SaveOptions 把值直接拼进 update … cvalue=N'<值>'，
    // 也不看 bEnable，所以桥在调用前把名字和值都查清楚：名字必须是 AccInformation（cSysID=GL）里 bEnable=1 的行；
    // 多币种核算（IsUseMultiCurrency，关掉会改写科目、凭证、总账的币种列）和含口令、密钥的项一律不收；
    // bcdefineass* 存在 AccInformation_Year，登录年度必须有这一行。值按 cType：Boolean 只收布尔或 True / False，
    // Long / Integer / byte 只收 int32 范围的整数，其余是 0 到 50 个字母、数字、汉字、空格、点、连字符或下划线。
    internal static class GlOptionsCheck
    {
        const string RowSql = "SELECT cName, ISNULL(cType,N'') t, CONVERT(varchar(1), ISNULL(bEnable,0)) e, ISNULL(cValue,N'') v,"
            + " ISNULL(cCaption,N'') c FROM AccInformation WHERE cSysID=N'GL' AND cName=?";
        const string YearSql = "SELECT cName, ISNULL(cType,N'') t, ISNULL(cValue,N'') v FROM AccInformation_Year"
            + " WHERE cSysID=N'GL' AND iYear=? AND cName=?";
        const string YearPrefix = "bcdefineass";
        // 同 reports/options 不返回值的口令、密钥类选项（ReportsOptions.SecretParts）：读不回来，也不收。
        static readonly string[] Secret = new string[] { "pwd", "password", "passwd", "psw", "secret", "key" };
        // 总账启用日期 / 期间（dGLStartDatePeriod、dGLStartDate、dGLFirstDate 等）和科目编码结构、级次类的项：改了会动账簿结构，不收。
        static readonly string[] FixedNames = new string[] { "startdate", "startperiod", "firstdate", "codegrade", "grade", "codelen", "struct" };
        static readonly string[] FixedCaptions = new string[] { "启用日期", "启用期间", "启用会计期", "编码方案", "编码级次", "科目级次", "结构" };
        static readonly string[] Integers = new string[] { "long", "integer", "byte" };
        static readonly Regex TextPattern = new Regex("^[\\w\\u4e00-\\u9fff .\\-]{0,50}\\z", RegexOptions.CultureInvariant);

        public static void Resolve(object conn, GlOptionsAsk ask)
        {
            foreach (GlOptionItem item in ask.Items)
            {
                Lookup(conn, ask.Year, item);
                item.Value = Normal(item);
            }
        }

        static void Lookup(object conn, int year, GlOptionItem item)
        {
            if (string.Equals(item.Name, "IsUseMultiCurrency", StringComparison.OrdinalIgnoreCase))
            {
                throw GlState.Refuse("多币种核算不能经接口修改");
            }
            Dictionary<string, object> row = Hidden(item.Name) ? null : Rows.One(conn, RowSql, new object[] { item.Name });
            if (row == null || GlSql.Col(row, "e").Trim() != "1")
            {
                throw NotAllowed(item.Name);
            }
            if (Fixed(item.Name, GlSql.Col(row, "c")))
            {
                throw GlState.Refuse("该选项不能经接口修改：" + item.Name);
            }
            item.Name = GlSql.Col(row, "cName").Trim();
            item.Type = GlSql.Col(row, "t").Trim();
            item.Before = GlSql.Col(row, "v");
            if (!item.Name.StartsWith(YearPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            Dictionary<string, object> y = Rows.One(conn, YearSql, new object[] { year, item.Name });
            if (y == null)
            {
                throw NotAllowed(item.Name);
            }
            item.YearRow = true;
            item.Type = GlSql.Col(y, "t").Trim();
            item.Before = GlSql.Col(y, "v");
        }

        internal static bool Hidden(string name)
        {
            string lower = (name ?? "").ToLowerInvariant();
            foreach (string s in Secret)
            {
                if (lower.IndexOf(s, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        // 启用日期 / 期间、编码结构类：按名字片段或标题片段认（不区分大小写）。
        internal static bool Fixed(string name, string caption)
        {
            string lower = (name ?? "").ToLowerInvariant();
            foreach (string s in FixedNames)
            {
                if (lower.IndexOf(s, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            string text = caption ?? "";
            foreach (string s in FixedCaptions)
            {
                if (text.IndexOf(s, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        internal static BridgeException NotAllowed(string name)
        {
            return GlState.Refuse("选项不存在或不允许修改：" + name);
        }

        internal static bool IsBool(string type)
        {
            return string.Equals(type, "Boolean", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsInt(string type)
        {
            return Array.IndexOf(Integers, (type ?? "").ToLowerInvariant()) >= 0;
        }

        // 按类型规整成交给 U8 的文本；不合类型 400（field items.<名字>）。
        internal static string Normal(GlOptionItem item)
        {
            string field = "items." + item.Name;
            if (IsBool(item.Type))
            {
                bool flag;
                if (!Bool(item.Raw, out flag))
                {
                    throw GlReq.Bad("选项 " + item.Name + " 是布尔型，值只能是 true / false", field);
                }
                return flag ? "True" : "False";
            }
            if (IsInt(item.Type))
            {
                return IntText(item, field);
            }
            string text = item.Raw as string;
            if (text == null || !TextPattern.IsMatch(text))
            {
                throw GlReq.Bad("选项 " + item.Name + " 的值必须是 0 到 50 个字母、数字、汉字、空格、点、连字符或下划线", field);
            }
            return text;
        }

        static string IntText(GlOptionItem item, string field)
        {
            long number;
            bool isByte = string.Equals(item.Type, "byte", StringComparison.OrdinalIgnoreCase);
            long low = isByte ? 0 : int.MinValue;
            long high = isByte ? 255 : int.MaxValue;
            if (!Long(item.Raw, out number) || number < low || number > high)
            {
                throw GlReq.Bad("选项 " + item.Name + " 是整数型，值必须是 " + low.ToString(CultureInfo.InvariantCulture) + " 到 "
                    + high.ToString(CultureInfo.InvariantCulture) + " 的整数", field);
            }
            return number.ToString(CultureInfo.InvariantCulture);
        }

        // JSON 布尔，或字符串 True / False（不区分大小写）。
        internal static bool Bool(object raw, out bool flag)
        {
            flag = false;
            if (raw is bool)
            {
                flag = (bool)raw;
                return true;
            }
            string text = raw as string;
            if (text == null)
            {
                return false;
            }
            text = text.Trim();
            flag = text.Equals("true", StringComparison.OrdinalIgnoreCase);
            return flag || text.Equals("false", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool Long(object raw, out long number)
        {
            number = 0;
            if (raw is int || raw is long)
            {
                number = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
                return true;
            }
            string text = raw as string;
            return text != null && text.Length <= 11 && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number);
        }

        // 库里的值与要写的值是否一致：布尔型认 1 / 0 和 True / False，整数型按数值，其余去掉首尾空格逐字比较。
        internal static bool Same(GlOptionItem item, string stored)
        {
            string text = (stored ?? "").Trim();
            if (IsBool(item.Type))
            {
                bool flag;
                return Stored(text, out flag) && (flag ? "True" : "False") == item.Value;
            }
            if (IsInt(item.Type))
            {
                long number;
                return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number)
                    && number.ToString(CultureInfo.InvariantCulture) == item.Value;
            }
            return text == item.Value.Trim();
        }

        static bool Stored(string text, out bool flag)
        {
            flag = text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase);
            return flag || text == "0" || text.Equals("false", StringComparison.OrdinalIgnoreCase);
        }

        // 响应里的值：布尔型 bool，整数型 int，其余字符串。
        internal static object Typed(GlOptionItem item)
        {
            if (IsBool(item.Type))
            {
                return item.Value == "True";
            }
            if (IsInt(item.Type))
            {
                return int.Parse(item.Value, CultureInfo.InvariantCulture);
            }
            return item.Value;
        }

        // 回读：登录年度的年度表或 AccInformation。
        internal static string Read(object conn, int year, GlOptionItem item)
        {
            if (item.YearRow)
            {
                Dictionary<string, object> y = Rows.One(conn, YearSql, new object[] { year, item.Name });
                return y == null ? null : GlSql.Col(y, "v");
            }
            Dictionary<string, object> row = Rows.One(conn, RowSql, new object[] { item.Name });
            return row == null ? null : GlSql.Col(row, "v");
        }
    }
}
