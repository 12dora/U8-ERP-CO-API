using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 兼容性自检里名字（条目键、对象名、库名、节名、文件名、ProgID）的唯一比较规则：不区分大小写，显示用原来的写法。
    internal static class CompatNames
    {
        public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

        public static HashSet<string> Set(params IEnumerable<string>[] lists)
        {
            HashSet<string> set = new HashSet<string>(Comparer);
            for (int i = 0; i < lists.Length; i++)
            {
                set.UnionWith(lists[i]);
            }
            return set;
        }

        public static bool IsPattern(string line)
        {
            return line.IndexOf('%') >= 0;
        }

        // 名单里写了这个名字，或有名字模式匹配它。
        public static bool Covers(IEnumerable<string> lines, string name)
        {
            foreach (string line in lines)
            {
                if (IsPattern(line) ? Like(name, line) : Comparer.Equals(line, name))
                {
                    return true;
                }
            }
            return false;
        }

        // 名字是否匹配模式：% 是任意长度，其余按原字符比。
        internal static bool Like(string name, string pattern)
        {
            string[] parts = pattern.Split('%');
            string first = parts[0];
            string last = parts[parts.Length - 1];
            if (name.Length < first.Length + last.Length || !name.StartsWith(first, StringComparison.OrdinalIgnoreCase)
                || !name.EndsWith(last, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            int at = first.Length;
            int end = name.Length - last.Length;
            for (int i = 1; i < parts.Length - 1; i++)
            {
                int found = name.IndexOf(parts[i], at, end - at, StringComparison.OrdinalIgnoreCase);
                if (found < 0)
                {
                    return false;
                }
                at = found + parts[i].Length;
            }
            return true;
        }
    }

    // 账套库里一个对象的全部内容，键是这一项相对对象名的写法：kind、.<列>、(params)、#body、#deps、#trigger.<触发器>。
    // 对象名是目录里的原名，单独作范围条目的键，不从拼好的键里拆。
    internal sealed class CompatParts : SortedDictionary<string, object>
    {
        public const string Kind = "kind";
        public const string Params = "(params)";
        public const string Body = "#body";
        public const string Deps = "#deps";

        public CompatParts()
            : base(CompatNames.Comparer)
        {
        }

        // 输出用的键：对象本身为对象名，其余是对象名后接这一项的写法。对象名里有分隔符的写成 [名字]（] 写两个），
        // 所以不同对象的键不会相同。
        public static string KeyOf(string obj, string part)
        {
            string name = obj.IndexOfAny(new char[] { '.', '(', '#', '[' }) < 0 ? obj : "[" + obj.Replace("]", "]]") + "]";
            return part == Kind ? name : name + part;
        }
    }

    // 兼容性自检的一个范围：服务器侧的一节（CompatSections.Names）或一个账套库（Name 为库名，如 UFDATA_801_2024、UFSystem）。
    // Items、CheckedAt 是最近一次成功的探测（没有为 null）；Error 是最近一次探测失败的原因，成功为 null。
    // 服务器侧各节的值是字符串或文件事实（CompatFacts），账套库的值是 CompatParts。发布后不再修改，变动先 Copy。
    internal sealed class CompatScope
    {
        public string Name;
        public SortedDictionary<string, object> Items;
        public string Error;
        public string CheckedAt;
        // 只对账套库：探测时登录的账套号、年度。UFSystem 是全服务器的，两项都为空（Year 为 0）。
        public string Acc;
        public int Year;
        // 只对账套库：这一份监控的对象名和名字模式（CompatRefs），在库里不存在的也在内。
        public HashSet<string> Watched = CompatNames.Set();

        public static SortedDictionary<string, object> NewItems()
        {
            return new SortedDictionary<string, object>(CompatNames.Comparer);
        }

        public static CompatScope Failed(string name, string error)
        {
            CompatScope scope = new CompatScope();
            scope.Name = name;
            scope.Error = error;
            return scope;
        }

        // 最近一次探测的内容；最近一次失败为 null。
        public SortedDictionary<string, object> Current
        {
            get { return Error == null ? Items : null; }
        }

        // 条目数；账套库按对象里的各项计。
        public int Size
        {
            get
            {
                int n = 0;
                if (Items != null)
                {
                    foreach (object value in Items.Values)
                    {
                        CompatParts parts = value as CompatParts;
                        n += parts == null ? 1 : parts.Count;
                    }
                }
                return n;
            }
        }

        public CompatScope Copy()
        {
            return (CompatScope)MemberwiseClone();
        }

        // 同一个范围的另一份内容，没有错误。
        public CompatScope With(SortedDictionary<string, object> items, HashSet<string> watched)
        {
            CompatScope scope = Copy();
            scope.Items = items;
            scope.Watched = watched;
            scope.Error = null;
            return scope;
        }

        // 新的一份接在旧的一份后面：失败的保留最近一次成功的内容；单独没读到的条目沿用上次读到的内容。
        // 所以偶发的失败不产生差异，也不掩盖已有的差异。
        public CompatScope After(CompatScope old)
        {
            if (old == null || old.Items == null)
            {
                return this;
            }
            CompatScope next = Copy();
            if (Items == null)
            {
                next.Items = old.Items;
                next.Watched = old.Watched;
                next.CheckedAt = old.CheckedAt;
                return next;
            }
            next.Items = NewItems();
            foreach (KeyValuePair<string, object> pair in Items)
            {
                object known;
                next.Items[pair.Key] = CompatFacts.Unread(pair.Value) && old.Items.TryGetValue(pair.Key, out known)
                    ? CompatFacts.Carry(pair.Value, known) : pair.Value;
            }
            return next;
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

        // 库名是不是系统库 UFSystem；它是全服务器的，不属于任何账套。
        public static bool IsSystemDb(string name)
        {
            return CompatNames.Comparer.Equals(name, CompatDbProbe.UfSystem);
        }
    }

    // baseline.json 或 state.json 的内容，也用作其中自动记录的那部分（Recorded）。CheckedAt 是最近一次各节都成功的服务器侧
    // 探测的时间。Id：基线自己的编号；在 Recorded 上是它所补充的那份基线的编号。AcceptedAt、Note、BridgeVersion 只有基线有，
    // Recorded 只有 state.json 有。发布后不再修改，变动先 Copy。
    internal sealed class CompatInventory
    {
        public string Id;
        public string CheckedAt;
        public Dictionary<string, CompatScope> Sections = new Dictionary<string, CompatScope>(CompatNames.Comparer);
        public Dictionary<string, CompatScope> Databases = new Dictionary<string, CompatScope>(CompatNames.Comparer);
        public string AcceptedAt;
        public string Note;
        public string BridgeVersion;
        public CompatInventory Recorded;

        public static CompatInventory NewState()
        {
            CompatInventory state = new CompatInventory();
            state.Recorded = new CompatInventory();
            return state;
        }

        public CompatInventory Copy()
        {
            CompatInventory inv = (CompatInventory)MemberwiseClone();
            inv.Sections = new Dictionary<string, CompatScope>(Sections, CompatNames.Comparer);
            inv.Databases = new Dictionary<string, CompatScope>(Databases, CompatNames.Comparer);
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
