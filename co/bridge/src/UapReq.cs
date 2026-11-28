using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 通用报表 reports/uap/catalog|describe|run 的请求参数。登录前只校验形状、定登录子系统，过滤条件的取值在登录后按过滤定义校验。
    internal sealed class UapArgs
    {
        public string Name;
        public string Sub;
        public string Query;
        public string Report;
        public string View;
        public Dictionary<string, object> Filters;
        public string After;
        public int Limit;
        public bool VerifyReadonly;
    }

    internal static class UapReq
    {
        internal const string CatalogName = "uap/catalog";
        internal const string DescribeName = "uap/describe";
        internal const string RunName = "uap/run";
        internal const string CatalogPath = Requests.ReportRoot + CatalogName;
        internal const string DescribePath = Requests.ReportRoot + DescribeName;
        internal const string RunPath = Requests.ReportRoot + RunName;

        // { 路径, 允许的请求字段… }，并入 Requests.ReportSpecs（RequestsReports.cs）。
        internal static readonly string[] CatalogSpec = new string[] { CatalogPath, "sub", "q", "after", "limit" };
        internal static readonly string[] DescribeSpec = new string[] { DescribePath, "report", "view" };
        internal static readonly string[] RunSpec = new string[]
        {
            RunPath, "report", "view", "filters", "after", "limit", "verify_readonly"
        };

        const int MaxFilters = 200;
        const int MaxText = 400;

        public static bool Owns(string name)
        {
            return name == CatalogName || name == DescribeName || name == RunName;
        }

        // 登录前（RequestsReports.ApplyReport）：总开关、参数形状、只读校验的账套限制、登录子系统。只抛 4xx。
        public static void Apply(Dictionary<string, object> body, WorkItem item, string name)
        {
            if (!UapConfig.Current.Enabled)
            {
                throw new BridgeException(403, "feature_disabled", "通用报表接口未启用");
            }
            UapArgs a = Parse(name, body);
            if (a.VerifyReadonly && !BridgeConfig.IsTestAccount(item.Config, item.Acc))
            {
                throw new BridgeException(403, "no_permission", "verify_readonly 只能用于测试账套");
            }
            item.SubId = LoginSub(a);
            // 执行：HTTP 等待覆盖排队、登录和组件的时间预算。
            if (name == RunName)
            {
                item.WaitMs = Math.Max(WorkItem.HttpWaitMs, (UapConfig.Current.TimeBudgetSeconds + 75) * 1000);
            }
        }

        public static UapArgs Parse(string name, Dictionary<string, object> body)
        {
            UapArgs a = new UapArgs();
            a.Name = name;
            bool catalog = name == CatalogName;
            a.Sub = OptText(body, "sub", 50);
            a.Query = OptText(body, "q", 60);
            a.View = OptText(body, "view", 200);
            a.After = OptText(body, "after", 512);
            // 翻页可以只带 after（游标里有结果的位置）；第一页必须给 report。
            bool page = name == RunName && a.After != null;
            a.Report = catalog ? null : (page ? OptText(body, "report", MaxText) : NeedText(body, "report"));
            int max = catalog ? 500 : 1000;
            a.Limit = Limit(body, max);
            a.VerifyReadonly = Flag(body, "verify_readonly");
            a.Filters = name == RunName ? FiltersOf(body) : new Dictionary<string, object>();
            if (a.Sub != null && !Word(a.Sub))
            {
                throw BridgeException.BadField("sub", "sub 只能含字母、数字和下划线");
            }
            return a;
        }

        // 目录、说明一律用 SA 登录（只读元数据，不占别的产品包）。执行时报表号形如「SA[__]…」取前缀作登录子系统，
        // 没有前缀（GUID、菜单号）或属于稀缺产品包时用 SA；UAP_Report.SubID 不同时处理函数另开一次登录（UapLogin，稀缺产品包用完即注销）。
        internal static string LoginSub(UapArgs a)
        {
            string sub = a.Name == RunName ? SubOfReport(a.Report) : null;
            return sub == null || UapGuard.IsScarce(sub) ? "SA" : sub;
        }

        // 只认「两位字母[__]」前缀；GUID 开头的十六进制字母不是子系统号。
        internal static string SubOfReport(string report)
        {
            int mark = report == null ? -1 : report.IndexOf("[__]", StringComparison.Ordinal);
            if (mark != 2 || !Letters(report.Substring(0, 2)))
            {
                return null;
            }
            return report.Substring(0, 2).ToUpperInvariant();
        }

        static bool Letters(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')))
                {
                    return false;
                }
            }
            return text.Length == 2;
        }

        static bool Word(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (!(char.IsLetterOrDigit(c) && c < 128) && c != '_')
                {
                    return false;
                }
            }
            return true;
        }

        static string NeedText(Dictionary<string, object> body, string key)
        {
            string text = OptText(body, key, MaxText);
            if (text == null)
            {
                throw BridgeException.BadField(key, "缺少 " + key);
            }
            return text;
        }

        static string OptText(Dictionary<string, object> body, string key, int max)
        {
            object raw = Requests.Field(body, key);
            if (raw == null)
            {
                return null;
            }
            string text = raw as string;
            if (text == null)
            {
                throw BridgeException.BadField(key, key + " 必须是字符串");
            }
            text = text.Trim();
            if (text.Length > max)
            {
                throw BridgeException.BadField(key, key + " 过长");
            }
            return text.Length == 0 ? null : text;
        }

        static int Limit(Dictionary<string, object> body, int max)
        {
            object raw = Requests.Field(body, "limit");
            if (raw == null)
            {
                return 200;
            }
            if (!(raw is int) || (int)raw < 1 || (int)raw > max)
            {
                throw BridgeException.BadField("limit", "limit 必须是 1 到 " + max.ToString(CultureInfo.InvariantCulture) + " 的整数");
            }
            return (int)raw;
        }

        static bool Flag(Dictionary<string, object> body, string key)
        {
            object raw = Requests.Field(body, key);
            if (raw == null)
            {
                return false;
            }
            if (!(raw is bool))
            {
                throw BridgeException.BadField(key, key + " 必须是 true 或 false");
            }
            return (bool)raw;
        }

        // filters：{条件项: 值 | [起, 止] | [多选值…]}。这里只查形状；条件项名、范围、枚举在登录后对照过滤定义（UapFilters）。
        static Dictionary<string, object> FiltersOf(Dictionary<string, object> body)
        {
            object raw = Requests.Field(body, "filters");
            Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (raw == null)
            {
                return result;
            }
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null || map.Count > MaxFilters)
            {
                throw new BridgeException(400, "bad_filter", "filters 必须是对象，且不超过 200 项", "filters");
            }
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (pair.Key.Length == 0 || pair.Key.Length > 200 || result.ContainsKey(pair.Key))
                {
                    throw new BridgeException(400, "bad_filter", "条件项名无效或重复", "filters");
                }
                CheckShape(pair.Key, pair.Value);
                result[pair.Key] = pair.Value;
            }
            return result;
        }

        static void CheckShape(string key, object value)
        {
            if (Scalar(value))
            {
                return;
            }
            IList list = value as IList;
            if (list == null || list.Count == 0 || list.Count > 200)
            {
                throw new BridgeException(400, "bad_filter", "条件 " + key + " 的取值形状不对", "filters." + key);
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (!Scalar(list[i]) || list[i] is bool)
                {
                    throw new BridgeException(400, "bad_filter", "条件 " + key + " 的取值形状不对", "filters." + key);
                }
            }
        }

        static bool Scalar(object value)
        {
            string text = value as string;
            if (text != null)
            {
                return text.Length <= 4000;
            }
            return value is int || value is long || value is decimal || value is double || value is bool;
        }

        // JSON 标量转成 U8 条件值文本（数字按不变区域，布尔 1 / 0）。
        internal static string ValueText(object value)
        {
            if (value == null)
            {
                return "";
            }
            if (value is bool)
            {
                return (bool)value ? "1" : "0";
            }
            IFormattable fmt = value as IFormattable;
            if (fmt != null)
            {
                return fmt.ToString(null, CultureInfo.InvariantCulture);
            }
            return Convert.ToString(value, CultureInfo.InvariantCulture).Trim();
        }
    }
}
