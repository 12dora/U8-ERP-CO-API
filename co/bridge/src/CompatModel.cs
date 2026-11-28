using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 兼容性自检的一个范围：服务器侧的一节（CompatSections.Names）或一个账套库（Name 为库名，如 UFDATA_801_2024、UFSystem）。
    // Items 为 null 表示这一轮没有结果（探测失败或没跑），Error 是原因，CheckedAt 是这次尝试的时间，Previous 是最近一次成功的那份
    // （差异照它算，状态仍是 unknown）。值是字符串或对象（文件事实，见 CompatFacts）。发布后不再修改。
    internal sealed class CompatScope
    {
        public string Name;
        public SortedDictionary<string, object> Items;
        public string Error;
        public string CheckedAt;
        // 只对账套库：探测时登录的账套号、年度。UFSystem 是全服务器的，两项都为空（Year 为 0）。
        public string Acc;
        public int Year;
        // 只对账套库：探测时用的引用清单版本（CompatRefs.Version）；旧文件里没有为 null。
        public string Refs;
        // 只对 signatures：SigCheck 自己报了不匹配或缺失（不看基线）。
        public bool Absolute;
        public CompatScope Previous;

        public static SortedDictionary<string, object> NewItems()
        {
            return new SortedDictionary<string, object>(StringComparer.Ordinal);
        }

        public static CompatScope Failed(string name, string error)
        {
            CompatScope scope = new CompatScope();
            scope.Name = name;
            scope.Error = error;
            scope.CheckedAt = CompatTime.Now();
            return scope;
        }

        // 有结果的这一份；这一轮失败时为最近一次成功的那份，都没有为 null。
        public CompatScope Good
        {
            get { return Items != null ? this : Previous; }
        }

        // 失败的一份接上同名的旧范围：保留最近一次成功的清单。
        public void Follow(CompatScope old)
        {
            if (Items == null && old != null)
            {
                Previous = old.Good;
            }
        }

        // 两份账套库范围是不是同一个归属：UFSystem 不属于任何账套；普通库的账套号必须相同（都非空）。
        // 归属不同的旧范围不拿来比较、也不沿用它的清单。
        public static bool SameOwner(CompatScope a, CompatScope b)
        {
            if (a == null || b == null)
            {
                return false;
            }
            if (IsSystemDb(a.Name) && IsSystemDb(b.Name))
            {
                return true;
            }
            return !string.IsNullOrEmpty(a.Acc) && string.Equals(a.Acc, b.Acc, StringComparison.Ordinal);
        }

        // 库名是不是系统库 UFSystem（不区分大小写）；它是全服务器的，不属于任何账套。
        public static bool IsSystemDb(string name)
        {
            return string.Equals(name, CompatDbProbe.UfSystem, StringComparison.OrdinalIgnoreCase);
        }
    }

    // latest.json / baseline.json 的内容。CheckedAt 是最近一次服务器侧探测（成功或失败）的时间；后三项只有基线有。
    // Dropped 是读文件时因为缺少账套号而丢掉的账套库个数。发布后不再修改，变动先 Copy。
    internal sealed class CompatInventory
    {
        public string CheckedAt;
        public Dictionary<string, CompatScope> Sections = new Dictionary<string, CompatScope>(StringComparer.Ordinal);
        public Dictionary<string, CompatScope> Databases = new Dictionary<string, CompatScope>(StringComparer.OrdinalIgnoreCase);
        public string AcceptedAt;
        public string Note;
        public string BridgeVersion;
        public int Dropped;

        public CompatInventory Copy()
        {
            CompatInventory inv = new CompatInventory();
            inv.CheckedAt = CheckedAt;
            inv.AcceptedAt = AcceptedAt;
            inv.Note = Note;
            inv.BridgeVersion = BridgeVersion;
            foreach (KeyValuePair<string, CompatScope> pair in Sections)
            {
                inv.Sections[pair.Key] = pair.Value;
            }
            foreach (KeyValuePair<string, CompatScope> pair in Databases)
            {
                inv.Databases[pair.Key] = pair.Value;
            }
            return inv;
        }
    }

    internal static class CompatTime
    {
        public static string Now()
        {
            return Format(DateTime.UtcNow);
        }

        const string Pattern = "yyyy-MM-ddTHH:mm:ssZ";

        public static string Format(DateTime utc)
        {
            return utc.ToString(Pattern, CultureInfo.InvariantCulture);
        }

        // 是不是桥写的 ISO 8601 UTC 时间（yyyy-MM-ddTHH:mm:ssZ）。
        public static bool Valid(string iso)
        {
            DateTime utc;
            return TryParse(iso, out utc);
        }

        static bool TryParse(string iso, out DateTime utc)
        {
            utc = DateTime.MinValue;
            return iso != null && DateTime.TryParseExact(iso, Pattern, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc);
        }

        // ISO 8601 UTC 文本 → 桥所在机器的本地日期；解析不了返回 DateTime.MinValue。
        public static DateTime LocalDate(string iso)
        {
            DateTime utc;
            if (!TryParse(iso, out utc))
            {
                return DateTime.MinValue;
            }
            return DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().Date;
        }
    }
}
