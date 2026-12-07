using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售报价单（sale_quote）新增、修改的可写字段。名单取 SA_QuoMain / SA_QuoDetails 的标准列（不含扩展自定义项，
    // 报价单没有预发货日期和仓库）；字段必须在本账套卡片 16 的模板里，否则 400。
    internal static class SaleQuoteFields
    {
        internal const string HeadExact = "ccuscode,cstcode,cbustype,cdepcode,cpersoncode,cexch_name,iexchrate,itaxrate,"
            + "ddate,cmemo,ccusoaddress,csccode,cpaycode,cgatheringplan,caddcode,ccuspersoncode";
        internal const string LineExact = "cinvcode,iquantity,inum,cunitid,cgroupcode,igrouptype,ccomunitcode,iinvexchrate,"
            + "iquotedprice,iunitprice,itaxunitprice,imoney,itax,isum,inatunitprice,inatmoney,inattax,inatsum,"
            + "inatdiscount,idiscount,kl,kl2,itaxrate,cmemo";
        // 新增必填（MetaWritable 与登录后的校验同口径）。
        internal static readonly string[] RequiredHead = new string[] { "ccuscode", "cstcode" };
        internal static readonly string[] RequiredLine = new string[] { "cinvcode", "iquantity" };

        internal static bool Allowed(string key, bool head)
        {
            if (head)
            {
                return Listed(key, HeadExact) || Span(key, "cdefine", 1, 16);
            }
            return Listed(key, LineExact) || Span(key, "cfree", 1, 10) || Span(key, "cdefine", 22, 37);
        }

        // 请求字段 → 模板写法（不分大小写）的字符串值；null 值跳过。
        internal static Dictionary<string, string> Map(object raw, Dictionary<string, string> fields, bool head)
        {
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw BridgeException.BadField(FieldPath.Side(head), head ? "表头必须是对象" : "表体行必须是对象");
            }
            Dictionary<string, string> clean = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, object> pair in map)
            {
                try
                {
                    Put(clean, fields, pair.Key, pair.Value, head);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Under(ex, FieldPath.Join(FieldPath.Side(head), pair.Key));
                }
            }
            return clean;
        }

        // 新增时表头、各行的必填字段（空串算没给）。
        internal static void RequireCreate(Dictionary<string, object> head, object[] lines)
        {
            for (int i = 0; i < RequiredHead.Length; i++)
            {
                if (Text(head, RequiredHead[i]).Length == 0)
                {
                    throw BridgeException.BadField("head." + RequiredHead[i], "必填");
                }
            }
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                if (line != null)
                {
                    RequireLine(line, "lines." + i + ".");
                }
            }
        }

        // 一行的必填字段；at 是字段路径前缀（如 lines.0.），修改时的新增行由调用方再套行号。
        internal static void RequireLine(Dictionary<string, object> line, string at)
        {
            for (int k = 0; k < RequiredLine.Length; k++)
            {
                if (Text(line, RequiredLine[k]).Length == 0)
                {
                    throw BridgeException.BadField(at + RequiredLine[k], "必填");
                }
            }
            decimal qty;
            if (!decimal.TryParse(Text(line, "iquantity"), NumberStyles.Float, CultureInfo.InvariantCulture, out qty) || qty <= 0m)
            {
                throw BridgeException.BadField(at + "iquantity", "必须是大于 0 的数");
            }
        }

        static string Text(Dictionary<string, object> map, string key)
        {
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    string text = Cell(pair.Value);
                    return text == null ? "" : text.Trim();
                }
            }
            return "";
        }

        static void Put(Dictionary<string, string> clean, Dictionary<string, string> fields, string key, object value, bool head)
        {
            string lower = key == null ? "" : key.ToLowerInvariant();
            if (!Allowed(lower, head))
            {
                throw new BridgeException(400, "bad_request", "不能设置字段 " + key).WithHint(FieldPath.WritableHint);
            }
            string canon;
            if (!fields.TryGetValue(key, out canon))
            {
                throw new BridgeException(400, "bad_request", "未知字段 " + key).WithHint(FieldPath.WritableHint);
            }
            if (clean.ContainsKey(canon))
            {
                throw new BridgeException(400, "bad_request", "字段重复 " + key);
            }
            string text = Cell(value);
            if (text != null)
            {
                clean[canon] = text;
            }
        }

        static bool Listed(string key, string csv)
        {
            return ("," + csv + ",").IndexOf("," + key + ",", StringComparison.Ordinal) >= 0;
        }

        static bool Span(string key, string prefix, int from, int to)
        {
            if (key.Length <= prefix.Length || !key.StartsWith(prefix, StringComparison.Ordinal) || key[prefix.Length] == '0')
            {
                return false;
            }
            int n;
            if (!int.TryParse(key.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out n))
            {
                return false;
            }
            return n >= from && n <= to;
        }

        static string Cell(object value)
        {
            if (value == null || value is DBNull)
            {
                return null;
            }
            string text = value as string;
            if (text != null)
            {
                return text;
            }
            if (value is bool)
            {
                return (bool)value ? "1" : "0";
            }
            IFormattable fmt = value as IFormattable;
            if (fmt == null)
            {
                throw new BridgeException(400, "bad_request", "字段值类型不正确");
            }
            return fmt.ToString(null, CultureInfo.InvariantCulture);
        }
    }
}
