using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8CoManager
{
    /// <summary>确认清单里的一行，可以包含几处放宽。</summary>
    public sealed class PolicyChangeGroup
    {
        public PolicyChangeGroup(string text)
        {
            Text = text;
            Ids = new List<string>();
        }

        public string Text { get; set; }
        public List<string> Ids { get; private set; }
    }

    /// <summary>写入规则的显示文字和用户填写的换算，纯函数。</summary>
    public static class PolicyTexts
    {
        const string DayNames = "一二三四五六日";
        const string DateForm = "yyyy-MM-dd";

        // decimal 最多 28 位小数，按原值显示，不四舍五入。
        const string Decimals = "0.############################";

        public static string Limits(PolicyLimits limits)
        {
            List<string> parts = new List<string>();
            Add(parts, "每天 ", limits.PerDay, " 次");
            Add(parts, "每分钟 ", limits.PerMinute, " 次");
            Add(parts, "单张 ", limits.Amount, " 元");
            Add(parts, "单张 ", limits.Lines, " 行");
            return parts.Count == 0 ? "不限" : string.Join(Texts.Separator, parts.ToArray());
        }

        static void Add(List<string> parts, string before, decimal value, string after)
        {
            if (value > 0)
            {
                parts.Add(before + value.ToString("#,##" + Decimals, CultureInfo.InvariantCulture) + after);
            }
        }

        /// <summary>输入框里的上限：0 显示为空。没有改动时读回的值与原值相同。</summary>
        public static string Limit(decimal value)
        {
            return value == 0 ? "" : value.ToString(Decimals, CultureInfo.InvariantCulture);
        }

        public static decimal ReadLimit(string text, string name, bool whole)
        {
            decimal value;
            string typed = (text ?? "").Trim();
            if (typed.Length == 0)
            {
                return 0;
            }
            if (!decimal.TryParse(typed, NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
                || (whole && value != decimal.Truncate(value)))
            {
                throw new ToolException(name + "请填写" + (whole ? "整数" : "数字") + "，留空表示不限制。");
            }
            // 去掉末尾的零，整数写成整数。
            return value == decimal.Truncate(value) ? decimal.Truncate(value) : value;
        }

        public static string Times(PolicyView view)
        {
            List<string> parts = new List<string>();
            foreach (PolicyWindow window in view.Windows)
            {
                parts.Add(Days(window.Days) + " " + window.Start + "–" + window.End);
            }
            string text = parts.Count == 0 ? "不限" : string.Join("；", parts.ToArray());
            return view.DenyDates.Length == 0 ? text : text + "；" + string.Join(Texts.Separator, view.DenyDates) + " 不允许写入";
        }

        /// <summary>「1-3,6」显示为「周一至周三、周六」。</summary>
        public static string Days(string days)
        {
            List<string> parts = new List<string>();
            bool[] on = ReadDays(days);
            for (int i = 0; i < on.Length; i++)
            {
                if (!on[i])
                {
                    continue;
                }
                int last = i;
                while (last + 1 < on.Length && on[last + 1])
                {
                    last++;
                }
                parts.Add(last == i ? Day(i) : Day(i) + (last == i + 1 ? Texts.Separator : "至") + Day(last));
                i = last;
            }
            return string.Join(Texts.Separator, parts.ToArray());
        }

        static string Day(int index)
        {
            return "周" + DayNames[index];
        }

        public static bool[] ReadDays(string days)
        {
            bool[] on = new bool[DayNames.Length];
            foreach (string part in (days ?? "").Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] ends = part.Split('-');
                for (int day = int.Parse(ends[0], CultureInfo.InvariantCulture); day <= int.Parse(ends[ends.Length - 1], CultureInfo.InvariantCulture); day++)
                {
                    on[day - 1] = true;
                }
            }
            return on;
        }

        public static string WriteDays(bool[] on)
        {
            List<string> days = new List<string>();
            for (int i = 0; i < on.Length; i++)
            {
                if (on[i])
                {
                    days.Add((i + 1).ToString(CultureInfo.InvariantCulture));
                }
            }
            return string.Join(",", days.ToArray());
        }

        public static string ReadTime(string text)
        {
            DateTime time;
            if (!DateTime.TryParseExact((text ?? "").Trim().Replace('：', ':'), new string[] { "H:mm", "HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
            {
                throw new ToolException("时间请按 08:00 的形式填写。");
            }
            return time.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        public static string[] ReadDates(string text)
        {
            return Array.ConvertAll(Texts.Split(text), delegate(string part)
            {
                DateTime date;
                if (!DateTime.TryParseExact(part, new string[] { "yyyy-M-d", "yyyy/M/d" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                {
                    throw new ToolException("日期请按 2026-01-01 的形式填写。");
                }
                return date.ToString(DateForm, CultureInfo.InvariantCulture);
            });
        }

        /// <summary>放宽的内容逐条确认；同一账套、同一单据新放行的几项操作合成一条。</summary>
        public static List<PolicyChangeGroup> Widening(IEnumerable<PolicyChange> changes, PolicyView view)
        {
            Dictionary<string, PolicyChangeGroup> byType = new Dictionary<string, PolicyChangeGroup>();
            Dictionary<string, List<string>> ops = new Dictionary<string, List<string>>();
            List<PolicyChangeGroup> groups = new List<PolicyChangeGroup>();
            foreach (PolicyChange change in changes)
            {
                if (!change.Widens)
                {
                    continue;
                }
                string[] parts = change.Id.Split('.');
                bool added = parts.Length == 4 && parts[1] == "add";
                string key = added ? parts[0] + "." + parts[2] : change.Id;
                PolicyChangeGroup group;
                if (!byType.TryGetValue(key, out group))
                {
                    group = new PolicyChangeGroup(change.Text);
                    byType[key] = group;
                    ops[key] = new List<string>();
                    groups.Add(group);
                }
                group.Ids.Add(change.Id);
                if (added)
                {
                    ops[key].Add(Label(view.Ops, parts[3], "全部操作"));
                    group.Text = "账套 " + parts[0] + "：允许" + Label(view.Types, parts[2], "全部单据") + "的" + string.Join(Texts.Separator, ops[key].ToArray());
                }
            }
            return groups;
        }

        static string Label(List<Named> names, string code, string any)
        {
            Named found = names.Find(delegate(Named x) { return x.Code == code; });
            return code == Grant.Any ? any : found == null ? code : found.Label;
        }

        public static string[] Narrowing(IEnumerable<PolicyChange> changes)
        {
            List<string> lines = new List<string>();
            foreach (PolicyChange change in changes)
            {
                if (!change.Widens)
                {
                    lines.Add(change.Text);
                }
            }
            return lines.ToArray();
        }

        public static string Paused(PolicyView view)
        {
            string who = view.FrozenAll ? "全部账套" : "账套 " + string.Join(Texts.Separator, view.FrozenAccounts) + " ";
            return who + "已暂停写入" + (view.FreezeReason == null ? "。" : "：" + view.FreezeReason.TrimEnd('。') + "。") + "查询不受影响。";
        }
    }
}
