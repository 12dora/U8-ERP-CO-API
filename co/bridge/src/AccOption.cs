using System;

namespace U8Co
{
    // 账套选项（AccInformation）读取的唯一属主：cValue 为空串或 NULL 时回退 cDefault；
    // 找不到选项行或两列均为空时取调用方给出的 missing。
    internal static class AccOption
    {
        internal const string ValueSql = "select top 1 ltrim(rtrim(isnull(nullif(ltrim(rtrim(cValue)), N''), isnull(cDefault, N'')))) "
            + "from AccInformation where cSysID=? and cName=?";

        public static string Text(object conn, string sys, string name)
        {
            string raw = Rows.Scalar(conn, ValueSql, new object[] { sys, name });
            return raw == null ? null : raw.Trim();
        }

        public static bool Bool(object conn, string sys, string name, bool missing)
        {
            return ParseBool(Text(conn, sys, name), missing);
        }

        public static int Int(object conn, string sys, string name, int missing)
        {
            return ParseInt(Text(conn, sys, name), missing);
        }

        internal static bool ParseBool(string raw, bool missing)
        {
            if (raw == null)
            {
                return missing;
            }
            string text = raw.Trim();
            if (text.Length == 0)
            {
                return missing;
            }
            return text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        internal static int ParseInt(string raw, int missing)
        {
            if (raw == null)
            {
                return missing;
            }
            string text = raw.Trim();
            if (text.Length == 0)
            {
                return missing;
            }
            int value;
            if (int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out value))
            {
                return value;
            }
            return text.Equals("true", StringComparison.OrdinalIgnoreCase) ? 1 : missing;
        }
    }
}
