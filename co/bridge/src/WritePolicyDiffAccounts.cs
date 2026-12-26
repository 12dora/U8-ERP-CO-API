using System;
using System.Collections.Generic;

namespace U8Co
{
    // 账套限额的一项：文件里的键、中文名、取值。
    internal sealed class PolicyQuotaField
    {
        public static readonly PolicyQuotaField[] All = new PolicyQuotaField[]
        {
            new PolicyQuotaField("writesPerMinute", "每分钟写入次数", delegate(WriteQuotaLimits q) { return q.PerMinute; }),
            new PolicyQuotaField("writesPerDay", "每日写入次数", delegate(WriteQuotaLimits q) { return q.PerDay; }),
            new PolicyQuotaField("maxLines", "单次行数", delegate(WriteQuotaLimits q) { return q.MaxLines; }),
            new PolicyQuotaField("maxAmount", "单笔金额", delegate(WriteQuotaLimits q) { return q.MaxAmount; })
        };

        public readonly string Key;
        public readonly string Label;
        public readonly Func<WriteQuotaLimits, decimal> Value;

        PolicyQuotaField(string key, string label, Func<WriteQuotaLimits, decimal> value)
        {
            Key = key;
            Label = label;
            Value = value;
        }

        public static Dictionary<string, object> Body(WriteQuotaLimits quota)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            foreach (PolicyQuotaField field in All)
            {
                body[field.Key] = field.Value(quota);
            }
            return body;
        }
    }

    // 账套生效的内容：放行组合、操作员名单、限额。列出的账套取自己的，未列出的按 unlisted 和 defaults。
    internal sealed class PolicyEffective
    {
        // "类型\n操作"，按序数排序。
        public List<string> Atoms;
        public PolicyOperators Operators;
        public WriteQuotaLimits Quota;

        public static PolicyEffective Of(WritePolicySnapshot snap, string acc)
        {
            PolicyAccount account = snap.Account(acc);
            List<string> atoms = new List<string>();
            PolicyEffective result = new PolicyEffective();
            result.Operators = PolicyOperators.Any;
            result.Quota = snap.Defaults;
            if (account == null)
            {
                if (snap.UnlistedAllow)
                {
                    atoms.Add("*\n*");
                }
            }
            else
            {
                foreach (PolicyRule rule in account.Rules)
                {
                    foreach (string op in rule.Ops)
                    {
                        atoms.Add(rule.Type + "\n" + op);
                    }
                }
                result.Operators = account.Operators;
                result.Quota = account.Quota;
            }
            result.Atoms = WritePolicyDiff.Sorted(atoms);
            return result;
        }

        // 原组合是否已经放行了这一组合；"*" 只被 "*" 覆盖。
        public bool Covers(string atom)
        {
            string[] want = atom.Split('\n');
            foreach (string mine in Atoms)
            {
                string[] have = mine.Split('\n');
                if ((have[0] == "*" || have[0] == want[0]) && (have[1] == "*" || have[1] == want[1]))
                {
                    return true;
                }
            }
            return false;
        }

        internal static List<string> Lower(string[] names)
        {
            List<string> found = new List<string>();
            foreach (string name in names)
            {
                found.Add(PolicyOperators.Fold(name));
            }
            return WritePolicyDiff.Sorted(found);
        }
    }

    internal sealed partial class WritePolicyDiff
    {
        // 名单里没有写到的任意操作员。
        void Defaults()
        {
            bool reach = _old.UnlistedAllow && _new.UnlistedAllow;
            foreach (PolicyQuotaField field in PolicyQuotaField.All)
            {
                decimal before = field.Value(_old.Defaults);
                decimal after = field.Value(_new.Defaults);
                if (before != after)
                {
                    Add("defaults." + field.Key, reach && Raised(before, after),
                        "缺省" + field.Label + "上限由 " + Number(before) + " 改为 " + Number(after));
                }
            }
        }

        void Accounts()
        {
            List<string> codes = new List<string>(_old.AccountCodes);
            codes.AddRange(_new.AccountCodes);
            foreach (string acc in Sorted(codes))
            {
                PolicyEffective before = PolicyEffective.Of(_old, acc);
                PolicyEffective after = PolicyEffective.Of(_new, acc);
                Atoms(acc, after, before, true);
                Atoms(acc, before, after, false);
                Operators(acc, before, after);
                if (before.Atoms.Count > 0 && after.Atoms.Count > 0)
                {
                    Quotas(acc, before.Quota, after.Quota);
                }
            }
        }

        void Atoms(string acc, PolicyEffective source, PolicyEffective other, bool adding)
        {
            string head = "账套 " + acc + (adding ? " 新放行：" : " 不再放行：");
            foreach (string atom in source.Atoms)
            {
                if (other.Covers(atom))
                {
                    continue;
                }
                string[] pair = atom.Split('\n');
                Add(acc + (adding ? ".add." : ".remove.") + pair[0] + "." + pair[1], adding,
                    head + WriteOperations.TypeLabel(pair[0]) + "（" + WriteOperations.OpLabel(pair[1]) + "）");
            }
        }

        void Operators(string acc, PolicyEffective before, PolicyEffective after)
        {
            List<string> allow = PolicyEffective.Lower(after.Operators.Allow);
            List<string> deny = PolicyEffective.Lower(after.Operators.Deny);
            List<string> wasAllow = PolicyEffective.Lower(before.Operators.Allow);
            List<string> wasDeny = PolicyEffective.Lower(before.Operators.Deny);
            if (Changed(wasAllow, allow).Count == 0 && Changed(wasDeny, deny).Count == 0)
            {
                return;
            }
            List<string> names = new List<string>(allow);
            names.AddRange(deny);
            names.AddRange(wasAllow);
            names.AddRange(wasDeny);
            // 代表名单里没有写到的任意操作员：取一个四个名单都没有的串。
            string other = "\u0001";
            while (names.Contains(other))
            {
                other += "\u0001";
            }
            names.Add(other);
            bool newly = names.Exists(delegate(string name)
            {
                return after.Operators.Permits(name) && !before.Operators.Permits(name);
            });
            string text = allow.Count > 0 ? "只允许 " + string.Join("、", allow.ToArray()) : "任何操作员";
            if (deny.Count > 0)
            {
                text += "；禁止 " + string.Join("、", deny.ToArray());
            }
            Add(acc + ".operators", newly && before.Atoms.Count > 0 && after.Atoms.Count > 0, "账套 " + acc + " 的操作员名单改为：" + text);
        }

        void Quotas(string acc, WriteQuotaLimits old, WriteQuotaLimits next)
        {
            foreach (PolicyQuotaField field in PolicyQuotaField.All)
            {
                decimal before = field.Value(old);
                decimal after = field.Value(next);
                if (before != after)
                {
                    Add(acc + ".quota." + field.Key, Raised(before, after),
                        "账套 " + acc + " 的" + field.Label + "上限由 " + Number(before) + " 改为 " + Number(after));
                }
            }
        }

        static List<SameMonthRule> MonthRules(WritePolicySnapshot snap, string type)
        {
            List<SameMonthRule> found = new List<SameMonthRule>();
            if (snap.SameMonth == null)
            {
                return found;
            }
            foreach (SameMonthRule rule in snap.SameMonth.Rules)
            {
                if (rule.Type == type)
                {
                    found.Add(rule);
                }
            }
            found.Sort(delegate(SameMonthRule a, SameMonthRule b)
            {
                int acc = string.CompareOrdinal(a.Acc, b.Acc);
                return acc != 0 ? acc : string.CompareOrdinal(a.Op, b.Op);
            });
            return found;
        }

        static string MonthText(List<SameMonthRule> rules)
        {
            List<string> parts = new List<string>();
            foreach (SameMonthRule rule in rules)
            {
                string who = rule.Acc == "*" ? "所有账套" : "账套 " + rule.Acc + " ";
                string mode = rule.Mode == "block" ? "拒绝" : (rule.Mode == "warn" ? "提示" : "不检查");
                parts.Add(who + "的" + WriteOperations.OpLabel(rule.Op) + "：" + mode);
            }
            return parts.Count == 0 ? "不检查" : string.Join("；", parts.ToArray());
        }

        void SameMonth()
        {
            List<string> types = new List<string>();
            foreach (WritePolicySnapshot snap in new WritePolicySnapshot[] { _old, _new })
            {
                if (snap.SameMonth != null)
                {
                    foreach (SameMonthRule rule in snap.SameMonth.Rules)
                    {
                        types.Add(rule.Type);
                    }
                }
            }
            foreach (string type in Sorted(types))
            {
                MonthDifference(type);
            }
        }

        // 一个类型：账套和操作两两组合后有生效方式不同的就记一项。
        void MonthDifference(string type)
        {
            List<SameMonthRule> before = MonthRules(_old, type);
            List<SameMonthRule> after = MonthRules(_new, type);
            List<string> accs = new List<string>(new string[] { "*" });
            List<string> ops = new List<string>(new string[] { "*" });
            List<SameMonthRule> both = new List<SameMonthRule>(before);
            both.AddRange(after);
            foreach (SameMonthRule rule in both)
            {
                accs.Add(rule.Acc);
                ops.Add(rule.Op);
            }
            bool changed = false;
            bool widens = false;
            foreach (string acc in Sorted(accs))
            {
                foreach (string op in Sorted(ops))
                {
                    string was = Mode(_old, acc, type, op);
                    string now = Mode(_new, acc, type, op);
                    changed = changed || was != now;
                    widens = widens || (was == "block" && now != "block");
                }
            }
            if (changed)
            {
                Add("sameMonth." + type, widens,
                    "跨月检查（" + WriteOperations.TypeLabel(type) + "）由「" + MonthText(before) + "」改为「" + MonthText(after) + "」");
            }
        }

        static string Mode(WritePolicySnapshot snap, string acc, string type, string op)
        {
            return snap.SameMonth == null ? "off" : snap.SameMonth.Mode(acc, type, op);
        }
    }
}
