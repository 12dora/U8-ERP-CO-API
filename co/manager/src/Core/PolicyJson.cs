using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8CoManager
{
    /// <summary>写入规则命令的 JSON 输出换成界面用的数据，纯函数。</summary>
    public static class PolicyJson
    {
        public static PolicyView View(JsonMap map)
        {
            JsonMap freeze = map.Map("freeze") ?? JsonMap.Parse("{}");
            PolicyView view = new PolicyView
            {
                State = State(map.Text("state")), Error = map.Text("error"), Document = map.Text("document"), Revision = map.Text("revision"), HasPrevious = map.Flag("has_previous"),
                FrozenAll = freeze.Flag("global"), FrozenAccounts = freeze.List("accounts") ?? new string[0], FreezeReason = Blank(freeze.Text("reason")),
                WindowOpen = map.Flag("window_open"), DenyDates = map.List("deny_dates") ?? new string[0], UnlistedAllow = map.Text("unlisted") == "allow"
            };
            foreach (JsonMap window in map.Maps("windows"))
            {
                view.Windows.Add(new PolicyWindow { Days = window.Text("days"), Start = window.Text("start"), End = window.Text("end") });
            }
            foreach (JsonMap account in map.Maps("accounts"))
            {
                view.Accounts.Add(Account(account));
            }
            if (view.State == PolicyState.Off)
            {
                // 启用时才写规则文件，之前没有可核对的版本。
                view.Revision = null;
            }
            view.ReadOnly = view.Document != null && !JsonText.Exact(view.Document);
            JsonMap catalog = map.Map("catalog") ?? JsonMap.Parse("{}");
            Names(catalog.Maps("types"), "type", view.Types);
            Names(catalog.Maps("ops"), "op", view.Ops);
            foreach (JsonMap type in catalog.Maps("types"))
            {
                view.TypeOps[type.Text("type")] = type.List("ops") ?? new string[0];
            }
            return view;
        }

        static PolicyState State(string text)
        {
            return text == "on" ? PolicyState.On : text == "off" ? PolicyState.Off : PolicyState.Invalid;
        }

        static string Blank(string text)
        {
            return string.IsNullOrEmpty(text) ? null : text;
        }

        static void Names(List<JsonMap> items, string key, List<Named> target)
        {
            foreach (JsonMap item in items)
            {
                target.Add(new Named(item.Text(key), item.Text("label") ?? item.Text(key)));
            }
        }

        static PolicyAccount Account(JsonMap map)
        {
            JsonMap operators = map.Map("operators") ?? JsonMap.Parse("{}");
            JsonMap limits = map.Map("quotas") ?? JsonMap.Parse("{}");
            PolicyAccount account = new PolicyAccount
            {
                Account = map.Text("acc"), ReadOnly = map.Flag("read_only"), ReadOnlyExceptions = map.Flag("read_only_exceptions"), Frozen = map.Flag("frozen"),
                AllowOperators = operators.List("allow") ?? new string[0], DenyOperators = operators.List("deny") ?? new string[0],
                Limits = new PolicyLimits
                {
                    PerMinute = Number(limits, "writesPerMinute"), PerDay = Number(limits, "writesPerDay"),
                    Lines = Number(limits, "maxLines"), Amount = Number(limits, "maxAmount")
                }
            };
            if (map.Text("used_today") != null)
            {
                account.UsedToday = (int)Number(map, "used_today");
            }
            foreach (JsonMap type in map.Maps("allow"))
            {
                foreach (JsonMap op in type.Maps("ops"))
                {
                    account.Allow.Add(new Grant(type.Text("type"), op.Text("op")));
                }
            }
            return account;
        }

        static decimal Number(JsonMap map, string key)
        {
            decimal value;
            return decimal.TryParse(map.Text(key), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        /// <summary>并入另一个服务的不同；同一处只列一次，任一边放宽就算放宽。</summary>
        public static void Merge(List<PolicyChange> changes, List<PolicyChange> others)
        {
            foreach (PolicyChange other in others)
            {
                int index = changes.FindIndex(delegate(PolicyChange x) { return x.Id == other.Id; });
                if (index < 0)
                {
                    changes.Add(other);
                }
                else if (other.Widens)
                {
                    changes[index] = other;
                }
            }
        }

        public static List<PolicyChange> Changes(JsonMap map)
        {
            return map.Maps("differences").ConvertAll<PolicyChange>(delegate(JsonMap x)
            {
                return new PolicyChange(x.Text("id"), x.Flag("widens"), x.Text("text"));
            });
        }
    }
}
