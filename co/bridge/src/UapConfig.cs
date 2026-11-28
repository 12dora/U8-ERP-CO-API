using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // 通用报表（UAP，reports/uap/*）的设置：config.json 的 uapReports 对象，进程启动时读一次。
    internal sealed class UapSettings
    {
        // 缺省关闭：生产与测试通道在 config.json 里打开。
        public bool Enabled;
        // 每个调用方 + 账套每分钟最多执行几次报表组件（结果缓存命中、翻页不计）。
        public int RatePerMinute = 6;
        // 一次报表组件调用（含复制结果）的时间预算（秒，5–70）。组件调用本身不能中断，超出后丢弃结果并回 504。
        // run 的 HTTP 等待是预算 + 75 秒（排队与登录），API 的读取超时 150 秒，预算上限因此是 70。
        public int TimeBudgetSeconds = 60;
        // 结果缓存（桥自己的 tempdb 表）保留分钟数。
        public int CacheMinutes = 10;
        // 稀缺产品包：登录这些包里的子系统时登录、执行、立即注销，不复用登录。
        public string[] ScarcePacks = new string[] { "HK" };
        // 在只读账套上允许执行的报表组件（ClassName）：已用库版本号与索引更新计数证明不写账套库。
        public string[] ReadonlyVerifiedFamilies = new string[]
        {
            "IARep.ClsWtInfo", "SaleReport.ClsReportDaoConsignment", "U8CAReport.clsRptMxFin", "U8MReportShow.clsDataAccess"
        };
        // 调试：run 响应带 U8 根据条件拼出的 WHERE 文本（where）。
        public bool DebugWhere;
    }

    internal static class UapConfig
    {
        internal const string Key = "uapReports";

        // 调用方没给的条件项：true 时用过滤定义里的 defaultvalue（没有缺省或是 OLE 空日期时为空串），false 时一律空串。
        // 只此一处开关（commander 用实际数据核对后再定）。
        internal static readonly bool ApplyXmlDefaults = true;

        // 结果表复制方式：true = SELECT IDENTITY(int,1,1) … INTO；false = 先 SELECT * INTO 再 ALTER TABLE ADD IDENTITY。
        // 两种都实现，commander 实测后定；SELECT INTO 失败（结果表自带标识列）时自动改用第二种。
        internal static readonly bool CopyBySelectInto = true;

        static readonly string[] Keys = new string[]
        {
            "enabled", "ratePerMinute", "timeBudgetSeconds", "cacheMinutes", "scarcePacks", "readonlyVerifiedFamilies",
            "debugWhere"
        };

        static UapSettings _current = new UapSettings();

        public static UapSettings Current
        {
            get { return _current; }
        }

        // 自检用：换一套设置，用完设回。
        internal static void Use(UapSettings settings)
        {
            _current = settings ?? new UapSettings();
        }

        public static void Load(Dictionary<string, object> map)
        {
            object raw;
            if (map == null || !map.TryGetValue(Key, out raw))
            {
                _current = new UapSettings();
                return;
            }
            _current = Parse(raw);
        }

        internal static UapSettings Parse(object raw)
        {
            Dictionary<string, object> sec = raw as Dictionary<string, object>;
            if (sec == null)
            {
                throw new InvalidOperationException(Key + " 必须是对象");
            }
            foreach (string k in sec.Keys)
            {
                if (Array.IndexOf(Keys, k) < 0)
                {
                    throw new InvalidOperationException(Key + " 含未知字段 " + k);
                }
            }
            UapSettings s = new UapSettings();
            s.Enabled = ConfigRules.OptionalBool(sec, "enabled", false);
            s.RatePerMinute = BridgeConfig.OptionalInt(sec, "ratePerMinute", 6, 1, 120);
            s.TimeBudgetSeconds = BridgeConfig.OptionalInt(sec, "timeBudgetSeconds", 60, 5, 70);
            s.CacheMinutes = BridgeConfig.OptionalInt(sec, "cacheMinutes", 10, 1, 60);
            s.ScarcePacks = Names(sec, "scarcePacks", s.ScarcePacks, 8);
            s.ReadonlyVerifiedFamilies = Names(sec, "readonlyVerifiedFamilies", s.ReadonlyVerifiedFamilies, 200);
            s.DebugWhere = ConfigRules.OptionalBool(sec, "debugWhere", false);
            return s;
        }

        // 字符串数组：每项 1–200 个可见字符，不含空白和引号。
        static string[] Names(Dictionary<string, object> sec, string key, string[] fallback, int max)
        {
            object raw;
            if (!sec.TryGetValue(key, out raw))
            {
                return fallback;
            }
            IList list = raw as IList;
            if (list == null || list.Count > max)
            {
                throw new InvalidOperationException(Key + "." + key + " 必须是不超过 " + max + " 项的字符串数组");
            }
            string[] names = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                string text = list[i] as string;
                if (!Plain(text))
                {
                    throw new InvalidOperationException(Key + "." + key + " 的第 " + (i + 1) + " 项无效");
                }
                names[i] = text;
            }
            return names;
        }

        static bool Plain(string text)
        {
            if (text == null || text.Length == 0 || text.Length > 200)
            {
                return false;
            }
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '"' || c == '\'')
                {
                    return false;
                }
            }
            return true;
        }

        public static bool Verified(string className)
        {
            string[] list = _current.ReadonlyVerifiedFamilies;
            for (int i = 0; i < list.Length; i++)
            {
                if (string.Equals(list[i], (className ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
