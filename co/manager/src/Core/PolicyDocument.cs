using System;
using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>由现有的规则文件生成改动后的文件内容，只改对应的段，其余内容保留。纯函数。</summary>
    public static class PolicyDocument
    {
        /// <summary>启用规则但不改变任何写入的最小内容。</summary>
        public const string Open = "{\"version\": 1, \"unlisted\": \"allow\"}";

        public static string Account(string document, PolicyAccount before, PolicyAccount after)
        {
            Dictionary<string, object> root = JsonText.Parse(document);
            Dictionary<string, object> accounts = Section(root, "accounts");
            bool listed = accounts.ContainsKey(before.Account);
            Dictionary<string, object> account = Section(accounts, before.Account);
            if (!listed || !new HashSet<Grant>(before.Allow).SetEquals(after.Allow))
            {
                account["allow"] = Rules(account, after.Allow);
            }
            Operators(account, before, after);
            Limits(account, before.Limits, after.Limits);
            return JsonText.Write(root);
        }

        static Dictionary<string, object> Section(Dictionary<string, object> parent, string key)
        {
            object value;
            Dictionary<string, object> section = parent.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
            if (section == null)
            {
                section = new Dictionary<string, object>();
                parent[key] = section;
            }
            return section;
        }

        // 已有的规则按类型沿用原来的顺序和注释，只换操作；没有放行内容的规则去掉。
        static object[] Rules(Dictionary<string, object> account, List<Grant> grants)
        {
            Dictionary<string, List<object>> ops = new Dictionary<string, List<object>>();
            List<string> order = new List<string>();
            foreach (Grant grant in grants)
            {
                if (!ops.ContainsKey(grant.Type))
                {
                    ops[grant.Type] = new List<object>();
                    order.Add(grant.Type);
                }
                ops[grant.Type].Add(grant.Op);
            }
            List<object> rules = new List<object>();
            object old;
            account.TryGetValue("allow", out old);
            foreach (object item in old as object[] ?? new object[0])
            {
                Dictionary<string, object> rule = item as Dictionary<string, object>;
                object type;
                if (rule != null && rule.TryGetValue("type", out type) && order.Remove(Convert.ToString(type).Trim()))
                {
                    rule["ops"] = ops[Convert.ToString(type).Trim()].ToArray();
                    rules.Add(rule);
                }
            }
            foreach (string type in order)
            {
                rules.Add(new Dictionary<string, object> { { "type", type }, { "ops", ops[type].ToArray() } });
            }
            return rules.ToArray();
        }

        static void Operators(Dictionary<string, object> account, PolicyAccount before, PolicyAccount after)
        {
            bool allow = SameCodes(before.AllowOperators, after.AllowOperators);
            bool deny = SameCodes(before.DenyOperators, after.DenyOperators);
            if (allow && deny)
            {
                return;
            }
            Dictionary<string, object> operators = Section(account, "operators");
            operators["allow"] = after.AllowOperators;
            operators["deny"] = after.DenyOperators;
        }

        static bool SameCodes(string[] one, string[] other)
        {
            return new HashSet<string>(Array.ConvertAll<string, string>(one, Fold)).SetEquals(Array.ConvertAll<string, string>(other, Fold));
        }

        // 与两个服务比较操作员编码的规则相同：去首尾空白，只忽略 ASCII 字母的大小写。
        static string Fold(string code)
        {
            return new string(Array.ConvertAll<char, char>(code.Trim().ToCharArray(), delegate(char c) { return c >= 'A' && c <= 'Z' ? (char)(c + 32) : c; }));
        }

        static void Limits(Dictionary<string, object> account, PolicyLimits before, PolicyLimits after)
        {
            Limit(account, "writesPerMinute", before.PerMinute, after.PerMinute);
            Limit(account, "writesPerDay", before.PerDay, after.PerDay);
            Limit(account, "maxLines", before.Lines, after.Lines);
            Limit(account, "maxAmount", before.Amount, after.Amount);
        }

        static void Limit(Dictionary<string, object> account, string key, decimal before, decimal after)
        {
            if (before != after)
            {
                Section(account, "quotas")[key] = after;
            }
        }

        public static string Times(string document, IEnumerable<PolicyWindow> windows, string[] denyDates)
        {
            Dictionary<string, object> root = JsonText.Parse(document);
            List<object> items = new List<object>();
            foreach (PolicyWindow window in windows)
            {
                items.Add(new Dictionary<string, object> { { "days", window.Days }, { "start", window.Start }, { "end", window.End } });
            }
            Put(root, "windows", items.ToArray());
            Put(root, "denyDates", denyDates);
            return JsonText.Write(root);
        }

        // 不限时去掉这个键。
        static void Put(Dictionary<string, object> root, string key, object[] items)
        {
            if (items.Length > 0)
            {
                root[key] = items;
            }
            else
            {
                root.Remove(key);
            }
        }

        public static string Unlisted(string document, bool allow)
        {
            Dictionary<string, object> root = JsonText.Parse(document);
            root["unlisted"] = allow ? "allow" : "deny";
            return JsonText.Write(root);
        }
    }
}
