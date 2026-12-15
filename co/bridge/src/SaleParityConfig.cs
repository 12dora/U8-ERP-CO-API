using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // 单账套（或全局缺省 "*"）的写后一致性校验配置：mode 为 enforce（缺省）/ warn / off，skipRules 为跳过的规则编号。
    internal sealed class ParityRuleConfig
    {
        public const string ModeEnforce = "enforce";
        public const string ModeWarn = "warn";
        public const string ModeOff = "off";

        public string Mode = ModeEnforce;
        public HashSet<string> SkipRules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static ParityRuleConfig Default()
        {
            return new ParityRuleConfig();
        }
    }

    // config.json 的 parity 逃生阀：按账套（或 "*" 全局缺省）配置 mode 与 skipRules，缺省 enforce、不跳过任何规则。
    // 示例：{"801": {"mode": "warn", "skipRules": ["P03"]}, "802": {"mode": "off"}}。
    internal static class SaleParityConfig
    {
        public const string Key = "parity";
        static readonly string[] EntryKeys = new string[] { "mode", "skipRules" };
        static readonly string[] Modes = new string[]
        {
            ParityRuleConfig.ModeEnforce, ParityRuleConfig.ModeWarn, ParityRuleConfig.ModeOff
        };
        static readonly string[] KnownRules = new string[] { "P01", "P02", "P03", "P04", "P05", "P07" };

        public static Dictionary<string, ParityRuleConfig> Load(Dictionary<string, object> map, string[] allowedAccounts)
        {
            Dictionary<string, ParityRuleConfig> result = new Dictionary<string, ParityRuleConfig>(StringComparer.Ordinal);
            object raw;
            if (map == null || !map.TryGetValue(Key, out raw) || raw == null)
            {
                return result;
            }
            Dictionary<string, object> obj = raw as Dictionary<string, object>;
            if (obj == null)
            {
                throw new InvalidOperationException(Key + " 必须是对象，形如 {\"801\":{\"mode\":\"warn\"}}");
            }
            string[] allowed = allowedAccounts ?? new string[0];
            foreach (KeyValuePair<string, object> pair in obj)
            {
                CheckAccountKey(pair.Key, allowed);
                result[pair.Key] = ParseEntry(pair.Key, pair.Value);
            }
            return result;
        }

        // 取某账套生效的配置：账套专属 > "*" 全局缺省 > enforce（不跳过）。
        public static ParityRuleConfig For(BridgeConfig cfg, string acc)
        {
            Dictionary<string, ParityRuleConfig> map = cfg == null ? null : cfg.Parity;
            if (map == null || map.Count == 0)
            {
                return ParityRuleConfig.Default();
            }
            ParityRuleConfig found;
            if (!string.IsNullOrEmpty(acc) && map.TryGetValue(acc, out found))
            {
                return found;
            }
            if (map.TryGetValue("*", out found))
            {
                return found;
            }
            return ParityRuleConfig.Default();
        }

        public static string Describe(BridgeConfig cfg)
        {
            Dictionary<string, ParityRuleConfig> map = cfg == null ? null : cfg.Parity;
            if (map == null || map.Count == 0)
            {
                return Key + "（写后一致性校验）: 缺省 enforce";
            }
            List<string> keys = new List<string>(map.Keys);
            keys.Sort(StringComparer.Ordinal);
            List<string> parts = new List<string>(keys.Count);
            for (int i = 0; i < keys.Count; i++)
            {
                parts.Add(FormatOne(keys[i], map[keys[i]]));
            }
            return Key + "（写后一致性校验）: " + string.Join(", ", parts.ToArray());
        }

        static string FormatOne(string acc, ParityRuleConfig entry)
        {
            if (entry.SkipRules == null || entry.SkipRules.Count == 0)
            {
                return acc + "=" + entry.Mode;
            }
            List<string> skip = new List<string>(entry.SkipRules);
            skip.Sort(StringComparer.Ordinal);
            return acc + "=" + entry.Mode + "(skip:" + string.Join(",", skip.ToArray()) + ")";
        }

        static void CheckAccountKey(string acc, string[] allowed)
        {
            if (acc == "*")
            {
                return;
            }
            if (!ConfigRules.AccountDigits(acc))
            {
                throw new InvalidOperationException(Key + " 的键必须是 3 位数字的账套号或 \"*\"：" + acc);
            }
            if (!Listed(allowed, acc))
            {
                throw new InvalidOperationException(Key + " 的账套必须在 allowedAccounts 里：" + acc);
            }
        }

        static ParityRuleConfig ParseEntry(string acc, object raw)
        {
            Dictionary<string, object> sec = raw as Dictionary<string, object>;
            if (sec == null)
            {
                throw new InvalidOperationException(Key + "." + acc + " 必须是对象");
            }
            CheckEntryKeys(acc, sec);
            ParityRuleConfig entry = new ParityRuleConfig();
            entry.Mode = ParseMode(acc, sec);
            entry.SkipRules = ParseSkipRules(acc, sec);
            return entry;
        }

        static void CheckEntryKeys(string acc, Dictionary<string, object> sec)
        {
            foreach (string key in sec.Keys)
            {
                if (!Listed(EntryKeys, key))
                {
                    throw new InvalidOperationException(Key + "." + acc + " 含未知字段 " + key);
                }
            }
        }

        static string ParseMode(string acc, Dictionary<string, object> sec)
        {
            object raw;
            if (!sec.TryGetValue("mode", out raw))
            {
                return ParityRuleConfig.ModeEnforce;
            }
            string mode = raw as string;
            if (mode == null || !Listed(Modes, mode))
            {
                throw new InvalidOperationException(Key + "." + acc + ".mode 只能是 enforce、warn 或 off");
            }
            return mode;
        }

        static HashSet<string> ParseSkipRules(string acc, Dictionary<string, object> sec)
        {
            HashSet<string> skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            object raw;
            if (!sec.TryGetValue("skipRules", out raw))
            {
                return skip;
            }
            IList list = raw as IList;
            if (list == null || raw is string)
            {
                throw new InvalidOperationException(Key + "." + acc + ".skipRules 必须是规则编号数组");
            }
            for (int i = 0; i < list.Count; i++)
            {
                string rule = list[i] as string;
                if (rule == null || !Listed(KnownRules, rule))
                {
                    throw new InvalidOperationException(Key + "." + acc + ".skipRules 含未知规则：" + (rule ?? ""));
                }
                skip.Add(rule);
            }
            return skip;
        }

        static bool Listed(string[] list, string value)
        {
            for (int i = 0; i < list.Length; i++)
            {
                if (string.Equals(list[i], value, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
