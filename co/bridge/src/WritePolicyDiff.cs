using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一项差异：widens 为 true 表示比原来放得多，写入新文件前要在确认清单里点名。id 不含逗号。
    internal sealed class PolicyDifference
    {
        public readonly string Id;
        public readonly bool Widens;
        public readonly string Text;

        public PolicyDifference(string id, bool widens, string text)
        {
            Id = id;
            Widens = widens;
            Text = text;
        }

        public Dictionary<string, object> Body()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["id"] = Id;
            body["widens"] = Widens;
            body["text"] = Text;
            return body;
        }
    }

    // 两份写入策略的差异与是否放宽，与 API write_policy_diff 同一套规则（共用向量 res/write-policy-diff-vectors.json）。
    // 账套的比较见 WritePolicyDiffAccounts.cs。
    internal sealed partial class WritePolicyDiff
    {
        // 没有启用策略时的等价文档：全部放行，没有任何限制。首次冻结也从它起步。
        public const string OpenDocument = "{\"version\": 1, \"unlisted\": \"allow\"}";
        const int DaySeconds = 86400;

        readonly WritePolicySnapshot _old;
        readonly WritePolicySnapshot _new;
        readonly List<PolicyDifference> _found = new List<PolicyDifference>();

        WritePolicyDiff(WritePolicySnapshot old, WritePolicySnapshot next)
        {
            _old = old;
            _new = next;
        }

        // old 为 null 表示现有策略缺失或无效（写入全部拒绝）；没有启用策略时传 OpenDocument 的快照。
        public static List<PolicyDifference> Of(WritePolicySnapshot old, WritePolicySnapshot next)
        {
            WritePolicyDiff diff = new WritePolicyDiff(old, next);
            if (old == null)
            {
                // 重新有可用策略一律算放宽：换成冻结的文档后，解除冻结只会列出冻结这一项。
                diff.Add("policy.unavailable", true, "当前没有可用的策略（写入全部拒绝），换成这份后按新内容放行");
                return diff._found;
            }
            diff.Freeze();
            diff.Reload();
            diff.Windows();
            diff.Dates();
            diff.License();
            diff.Unlisted();
            diff.Defaults();
            diff.Accounts();
            diff.SameMonth();
            return diff._found;
        }

        void Add(string id, bool widens, string text)
        {
            _found.Add(new PolicyDifference(id, widens, text));
        }

        // 只在一边出现的项，按序数排序。
        static List<string> Changed(IEnumerable<string> before, IEnumerable<string> after)
        {
            HashSet<string> set = new HashSet<string>(before, StringComparer.Ordinal);
            set.SymmetricExceptWith(after);
            return Sorted(set);
        }

        internal static List<string> Sorted(IEnumerable<string> items)
        {
            List<string> list = new List<string>(new HashSet<string>(items, StringComparer.Ordinal));
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        void Freeze()
        {
            if (_old.FreezeGlobal != _new.FreezeGlobal)
            {
                Add("freeze.global", !_new.FreezeGlobal, _new.FreezeGlobal ? "全部账套的写入被冻结" : "全部账套的写入冻结解除");
            }
            foreach (string acc in Changed(_old.FreezeAccounts, _new.FreezeAccounts))
            {
                bool added = Array.IndexOf(_new.FreezeAccounts, acc) >= 0;
                if (added)
                {
                    Add("freeze." + acc, false, "账套 " + acc + " 的写入被冻结");
                }
                else if (_new.FreezeGlobal)
                {
                    Add("freeze." + acc, false, "账套 " + acc + " 从冻结名单去掉（全部账套仍然冻结）");
                }
                else
                {
                    Add("freeze." + acc, true, "账套 " + acc + " 的写入冻结解除");
                }
            }
            if (_old.FreezeReason != _new.FreezeReason)
            {
                Add("freeze.reason", false, _new.FreezeReason == null ? "冻结原因删除" : "冻结原因改为：" + _new.FreezeReason);
            }
        }

        void Reload()
        {
            if (_old.ReloadSeconds != _new.ReloadSeconds)
            {
                Add("reloadSeconds", false, "策略重读间隔由 " + Text(_old.ReloadSeconds) + " 秒改为 " + Text(_new.ReloadSeconds) + " 秒");
            }
        }

        static string Text(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        // 星期 day（1 是星期一）可写的秒数区间，相接和重叠的并在一起。
        static List<int[]> OpenSpans(WritePolicySnapshot snap, int day)
        {
            List<int[]> spans = new List<int[]>();
            if (snap.Windows == null)
            {
                spans.Add(new int[] { 0, DaySeconds });
                return spans;
            }
            foreach (PolicyWindow window in snap.Windows)
            {
                if (window.On(day))
                {
                    spans.Add(new int[] { window.Start, window.End });
                }
            }
            spans.Sort(delegate(int[] a, int[] b) { return a[0] != b[0] ? a[0].CompareTo(b[0]) : a[1].CompareTo(b[1]); });
            List<int[]> merged = new List<int[]>();
            foreach (int[] span in spans)
            {
                int[] last = merged.Count == 0 ? null : merged[merged.Count - 1];
                if (last != null && span[0] <= last[1])
                {
                    last[1] = Math.Max(last[1], span[1]);
                }
                else
                {
                    merged.Add(new int[] { span[0], span[1] });
                }
            }
            return merged;
        }

        // 星期 {1,2,3,5} 写成 1-3,5。
        internal static string DaysText(PolicyWindow window)
        {
            List<string> runs = new List<string>();
            int day = 1;
            while (day <= 7)
            {
                if (!window.On(day))
                {
                    day++;
                    continue;
                }
                int last = day;
                while (last < 7 && window.On(last + 1))
                {
                    last++;
                }
                runs.Add(last == day ? Text(day) : Text(day) + "-" + Text(last));
                day = last + 1;
            }
            return string.Join(",", runs.ToArray());
        }

        internal static string ClockText(int seconds)
        {
            return (seconds / 3600).ToString("00", CultureInfo.InvariantCulture) + ":"
                + (seconds % 3600 / 60).ToString("00", CultureInfo.InvariantCulture);
        }

        static string WindowsText(WritePolicySnapshot snap)
        {
            if (snap.Windows == null)
            {
                return "不限";
            }
            List<string> parts = new List<string>();
            foreach (PolicyWindow w in snap.Windows)
            {
                parts.Add("星期" + DaysText(w) + " " + ClockText(w.Start) + "-" + ClockText(w.End));
            }
            return string.Join("；", parts.ToArray());
        }

        void Windows()
        {
            bool changed = false;
            bool widens = false;
            for (int day = 1; day <= 7; day++)
            {
                List<int[]> before = OpenSpans(_old, day);
                List<int[]> after = OpenSpans(_new, day);
                changed = changed || !SameSpans(before, after);
                widens = widens || Exceeds(after, before);
            }
            if (changed)
            {
                Add("windows", widens, "可写时段由「" + WindowsText(_old) + "」改为「" + WindowsText(_new) + "」");
            }
        }

        static bool SameSpans(List<int[]> a, List<int[]> b)
        {
            if (a.Count != b.Count)
            {
                return false;
            }
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i][0] != b[i][0] || a[i][1] != b[i][1])
                {
                    return false;
                }
            }
            return true;
        }

        // spans 里有没有 within 盖不住的时间。
        static bool Exceeds(List<int[]> spans, List<int[]> within)
        {
            foreach (int[] span in spans)
            {
                if (!within.Exists(delegate(int[] w) { return w[0] <= span[0] && span[1] <= w[1]; }))
                {
                    return true;
                }
            }
            return false;
        }

        void Dates()
        {
            foreach (string day in Changed(_old.DenyDates, _new.DenyDates))
            {
                bool added = Array.IndexOf(_new.DenyDates, day) >= 0;
                Add("denyDates." + day, !added, day + (added ? " 整天禁止写入" : " 不再禁止写入"));
            }
        }

        // 0 表示不限。
        static bool Raised(decimal old, decimal next)
        {
            return old != 0m && (next == 0m || next > old);
        }

        static string Number(decimal value)
        {
            return value == 0m ? "不限" : value.ToString("0.############################", CultureInfo.InvariantCulture);
        }

        void License()
        {
            int before = _old.License.MaxConcurrentLogins;
            int after = _new.License.MaxConcurrentLogins;
            if (before != after)
            {
                Add("license.maxConcurrentLogins", Raised(before, after),
                    "接口同时登录上限由 " + Number(before) + " 改为 " + Number(after));
            }
            foreach (string state in Changed(_old.License.HoldWritesWhen, _new.License.HoldWritesWhen))
            {
                bool added = _new.License.Holds(state);
                Add("license.holdWritesWhen." + state, !added,
                    "许可状态为 " + state + " 时" + (added ? "暂停写入" : "不再暂停写入"));
            }
        }

        void Unlisted()
        {
            if (_old.UnlistedAllow == _new.UnlistedAllow)
            {
                return;
            }
            string before = _new.UnlistedAllow ? "一律不放行" : "放行全部写入";
            string after = _new.UnlistedAllow ? "放行全部写入" : "一律不放行";
            Add("unlisted", _new.UnlistedAllow, "未列出的账套由" + before + "改为" + after);
        }
    }
}
