using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace U8Co
{
    // 交给 U8 过滤对象的一项值（FilterItem key, value1[, value2]）。
    internal sealed class UapValue
    {
        public string Key;
        public string V1 = "";
        public string V2 = "";
        public bool Range;
    }

    // 调用方的 filters 对照过滤定义：未知项、形状、枚举取值、必填；没给的项按 UapConfig.ApplyXmlDefaults 取缺省或空串。
    internal static class UapFilters
    {
        public static List<UapValue> Normalize(List<UapFilterItem> items, Dictionary<string, object> filters)
        {
            Dictionary<string, UapFilterItem> byName = new Dictionary<string, UapFilterItem>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Count; i++)
            {
                byName[items[i].Name] = items[i];
            }
            foreach (string key in filters.Keys)
            {
                if (!byName.ContainsKey(key))
                {
                    throw Bad(key, "没有过滤项 " + key);
                }
            }
            List<UapValue> values = new List<UapValue>();
            for (int i = 0; i < items.Count; i++)
            {
                object raw;
                UapValue v = filters.TryGetValue(items[i].Name, out raw) ? Given(items[i], raw) : Omitted(items[i]);
                if (items[i].Required && v.V1.Length == 0 && v.V2.Length == 0)
                {
                    throw Missing(items[i]);
                }
                values.Add(v);
            }
            return values;
        }

        static UapValue Omitted(UapFilterItem it)
        {
            UapValue v = new UapValue();
            v.Key = it.Name;
            v.Range = it.Range;
            if (UapConfig.ApplyXmlDefaults && it.Default != null)
            {
                v.V1 = it.Default;
            }
            return v;
        }

        static UapValue Given(UapFilterItem it, object raw)
        {
            UapValue v = new UapValue();
            v.Key = it.Name;
            v.Range = it.Range;
            IList list = raw as IList;
            if (it.Range)
            {
                if (list != null && list.Count != 2)
                {
                    throw Bad(it.Name, "过滤项 " + it.Name + " 是区间，传 [起, 止]");
                }
                v.V1 = Checked(it, list == null ? raw : list[0]);
                v.V2 = list == null ? "" : Checked(it, list[1]);
                return v;
            }
            if (list != null && !it.Multi)
            {
                throw Bad(it.Name, "过滤项 " + it.Name + " 不能多选");
            }
            v.V1 = list == null ? Checked(it, raw) : Joined(it, list);
            return v;
        }

        static string Joined(UapFilterItem it, IList list)
        {
            List<string> parts = new List<string>();
            for (int i = 0; i < list.Count; i++)
            {
                string one = Checked(it, list[i]);
                if (one.IndexOf(',') >= 0)
                {
                    throw Bad(it.Name, "过滤项 " + it.Name + " 的多选值不能含逗号");
                }
                if (one.Length > 0)
                {
                    parts.Add(one);
                }
            }
            return string.Join(",", parts.ToArray());
        }

        static string Checked(UapFilterItem it, object raw)
        {
            string text = UapReq.ValueText(raw);
            if (text.Length == 0)
            {
                return text;
            }
            if (it.RefType == 2 && !IsDate(text))
            {
                throw Bad(it.Name, "过滤项 " + it.Name + " 的日期格式是 yyyy-MM-dd");
            }
            if (it.RefType == 3 && !IsNumber(text))
            {
                throw Bad(it.Name, "过滤项 " + it.Name + " 须为数字");
            }
            string period = it.RefType == 22 ? Period(text) : null;
            if (period != null)
            {
                return period;
            }
            if (it.Options != null && !InOptions(it.Options, text, it.Multi))
            {
                throw Bad(it.Name, "过滤项 " + it.Name + " 的取值不在可选值内");
            }
            return text;
        }

        // 期间项：U8 组件要 yyyyMM（过滤定义里的 1–12 可选值只是界面上的月份）。yyyyMM 原样、yyyy-MM 去掉横线；
        // 其他写法（如月份数字）返回 null，照常按可选值校验。
        internal static string Period(string text)
        {
            string t = text.Length == 7 && text[4] == '-' ? text.Substring(0, 4) + text.Substring(5) : text;
            DateTime d;
            if (t.Length != 6 || !DateTime.TryParseExact(t + "01", "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
            {
                return null;
            }
            return t;
        }

        static bool IsDate(string text)
        {
            DateTime d;
            return DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
        }

        static bool IsNumber(string text)
        {
            decimal d;
            return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
        }

        // 可选值按值比较（区分大小写同 U8）；多选项的单个字符串可以是逗号连起来的几个值。
        internal static bool InOptions(List<string[]> options, string text, bool multi)
        {
            string[] parts = multi ? text.Split(',') : new string[] { text };
            for (int i = 0; i < parts.Length; i++)
            {
                bool hit = false;
                for (int j = 0; j < options.Count && !hit; j++)
                {
                    hit = options[j][0] == parts[i].Trim();
                }
                if (!hit)
                {
                    return false;
                }
            }
            return true;
        }

        static BridgeException Bad(string name, string message)
        {
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["name"] = name;
            return new BridgeException(400, "bad_filter", message, "filters." + name).WithDetail(detail);
        }

        static BridgeException Missing(UapFilterItem it)
        {
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["name"] = it.Name;
            detail["caption"] = it.Caption;
            return new BridgeException(400, "missing_filter", "缺少必填过滤项 " + it.Caption + "（" + it.Name + "）",
                "filters." + it.Name).WithDetail(detail);
        }

        // 结果缓存的键：账套、年度、操作员、报表、视图和规范化后的条件（只含非空值，项名小写、按序号排序）。
        public static string CacheKey(string[] scope, List<UapValue> values)
        {
            List<string> parts = new List<string>();
            for (int i = 0; i < values.Count; i++)
            {
                UapValue v = values[i];
                if (v.V1.Length > 0 || v.V2.Length > 0)
                {
                    parts.Add(v.Key.ToLowerInvariant() + "\u001e" + v.V1 + "\u001e" + v.V2);
                }
            }
            parts.Sort(StringComparer.Ordinal);
            return Hash(string.Join("\u001f", scope) + "\u001d" + string.Join("\u001f", parts.ToArray()));
        }

        // 翻页游标里核对的请求摘要：报表、视图和调用方原样给的 filters（项名不分大小写排序），不查库。
        public static string RequestKey(string report, string view, Dictionary<string, object> filters)
        {
            List<string> keys = new List<string>(filters.Keys);
            keys.Sort(StringComparer.OrdinalIgnoreCase);
            StringBuilder sb = new StringBuilder();
            sb.Append(report ?? "").Append('\u001f').Append(view ?? "");
            for (int i = 0; i < keys.Count; i++)
            {
                sb.Append('\u001f').Append(keys[i].ToLowerInvariant()).Append('\u001e');
                IList list = filters[keys[i]] as IList;
                if (list == null)
                {
                    sb.Append(UapReq.ValueText(filters[keys[i]]));
                    continue;
                }
                for (int j = 0; j < list.Count; j++)
                {
                    sb.Append(j == 0 ? "" : "\u001d").Append(UapReq.ValueText(list[j]));
                }
            }
            return Hash(sb.ToString()).Substring(0, 16);
        }

        static string Hash(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] raw = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < raw.Length; i++)
                {
                    sb.Append(raw[i].ToString("x2", CultureInfo.InvariantCulture));
                }
                return sb.ToString();
            }
        }
    }
}
