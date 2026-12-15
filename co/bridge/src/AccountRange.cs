using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 账套号区间（闭区间 [Start, End]，均为 0..999 的 3 位数字）。
    internal sealed class AccountSpan
    {
        public int Start;
        public int End;

        public AccountSpan(int start, int end)
        {
            Start = start;
            End = end;
        }

        public bool Contains(int value)
        {
            return value >= Start && value <= End;
        }

        public string Label()
        {
            string a = Start.ToString("000", CultureInfo.InvariantCulture);
            if (Start == End)
            {
                return a;
            }
            return a + "-" + End.ToString("000", CultureInfo.InvariantCulture);
        }
    }

    // 账套号范围解析与结构性目标保护检查（纯函数，无 IO / 数据库，--selftest 直接覆盖）。
    internal static class AccountRange
    {
        public static bool IsAccountCode(string text)
        {
            return ConfigRules.AccountDigits(text);
        }

        // 解析范围串："801-803"、"801,802,803"、"801-802,998"。空或非法直接抛 InvalidOperationException。
        public static AccountSpan[] ParseTargets(string raw, string fieldName)
        {
            if (string.IsNullOrEmpty(raw) || raw.Trim().Length == 0)
            {
                throw new InvalidOperationException(fieldName + " 不能为空，应写成 801-803 或 801,802");
            }
            string[] parts = raw.Split(',');
            List<AccountSpan> list = new List<AccountSpan>(parts.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                list.Add(ParseToken(parts[i], fieldName));
            }
            return list.ToArray();
        }

        // 支持字符串数组形式：["801-802", "998"]。
        public static AccountSpan[] ParseTargetsList(string[] items, string fieldName)
        {
            if (items == null || items.Length == 0)
            {
                throw new InvalidOperationException(fieldName + " 不能为空");
            }
            List<AccountSpan> list = new List<AccountSpan>(items.Length);
            for (int i = 0; i < items.Length; i++)
            {
                AccountSpan[] one = ParseTargets(items[i], fieldName);
                for (int j = 0; j < one.Length; j++)
                {
                    list.Add(one[j]);
                }
            }
            return list.ToArray();
        }

        static AccountSpan ParseToken(string raw, string fieldName)
        {
            string token = raw == null ? "" : raw.Trim();
            if (token.Length == 0)
            {
                throw new InvalidOperationException(fieldName + " 含空项");
            }
            int dash = token.IndexOf('-');
            if (dash < 0)
            {
                int single = ParseCode(token, fieldName);
                return new AccountSpan(single, single);
            }
            if (token.IndexOf('-', dash + 1) >= 0)
            {
                throw new InvalidOperationException(fieldName + " 的范围写法无效：" + token);
            }
            int start = ParseCode(token.Substring(0, dash).Trim(), fieldName);
            int end = ParseCode(token.Substring(dash + 1).Trim(), fieldName);
            if (end < start)
            {
                throw new InvalidOperationException(fieldName + " 的起止账套号反了：" + token);
            }
            return new AccountSpan(start, end);
        }

        static int ParseCode(string token, string fieldName)
        {
            if (!IsAccountCode(token))
            {
                throw new InvalidOperationException(fieldName + " 里的账套号必须是 3 位数字：" + token);
            }
            return int.Parse(token, NumberStyles.None, CultureInfo.InvariantCulture);
        }

        public static bool Contains(AccountSpan[] spans, string acc)
        {
            if (spans == null || spans.Length == 0 || !IsAccountCode(acc))
            {
                return false;
            }
            int num = int.Parse(acc, NumberStyles.None, CultureInfo.InvariantCulture);
            for (int i = 0; i < spans.Length; i++)
            {
                if (spans[i].Contains(num))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool InList(string[] list, string acc)
        {
            if (list == null || acc == null)
            {
                return false;
            }
            for (int i = 0; i < list.Length; i++)
            {
                if (string.Equals(list[i], acc, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        public static string FormatTargets(AccountSpan[] spans)
        {
            if (spans == null || spans.Length == 0)
            {
                return "";
            }
            string[] parts = new string[spans.Length];
            for (int i = 0; i < spans.Length; i++)
            {
                parts[i] = spans[i].Label();
            }
            return string.Join(",", parts);
        }

        // 启动配置核对：accountOps.targets 不得覆盖 allowedAccounts 中非 testAccounts 且未列入 protect/readOnlyAccounts 的正式账套。
        public static void CheckNoProductionOverlap(BridgeConfig cfg, AccountOpsConfig ops)
        {
            if (cfg == null || ops == null || !ops.Enabled || cfg.AllowedAccounts == null)
            {
                return;
            }
            for (int i = 0; i < cfg.AllowedAccounts.Length; i++)
            {
                string acc = cfg.AllowedAccounts[i];
                if (IsUnprotectedProdTarget(cfg, ops, acc))
                {
                    throw new InvalidOperationException(
                        "accountOps.targets 包含生产业务账套 " + acc + "（位于 allowedAccounts 且不在 testAccounts 或 protect 中）");
                }
            }
        }

        static bool IsUnprotectedProdTarget(BridgeConfig cfg, AccountOpsConfig ops, string acc)
        {
            if (BridgeConfig.IsTestAccount(cfg, acc) || BridgeConfig.IsReadOnlyAccount(cfg, acc))
            {
                return false;
            }
            return !InList(ops.Protect, acc) && Contains(ops.Targets, acc);
        }

        // 校验账套维护功能开关及目标账套的结构性保护（第 1、3 层保护）：
        // 1) accountOps.enabled 必须为 true；2) readOnlyAccounts 及非 testAccounts 的 allowedAccounts 永不能作为目标；
        // 3) 目标必须在 accountOps.targets 范围内；4) 目标不能在 accountOps.protect 中。
        public static void CheckTargetAllowed(BridgeConfig cfg, string target)
        {
            AccountOpsConfig ops = cfg == null ? null : cfg.AccountOps;
            if (ops == null || !ops.Enabled)
            {
                throw new BridgeException(403, "feature_disabled", "账套维护功能未启用");
            }
            if (!IsAccountCode(target))
            {
                throw BridgeException.BadField("target", "目标账套号必须是 3 位数字");
            }
            CheckTargetNotProtected(cfg, ops, target);
        }

        static void CheckTargetNotProtected(BridgeConfig cfg, AccountOpsConfig ops, string target)
        {
            if (BridgeConfig.IsReadOnlyAccount(cfg, target))
            {
                throw new BridgeException(403, "account_protected", "只读账套禁止作为账套维护目标", "target");
            }
            if (BridgeConfig.AllowsAccount(cfg, target) && !BridgeConfig.IsTestAccount(cfg, target))
            {
                throw new BridgeException(403, "account_protected", "生产业务账套禁止作为账套维护目标", "target");
            }
            if (InList(ops.Protect, target))
            {
                throw new BridgeException(403, "account_protected", "目标账套在受保护名单中，禁止维护操作", "target");
            }
            if (!Contains(ops.Targets, target))
            {
                throw new BridgeException(403, "account_protected", "目标账套不在允许维护的账套范围内", "target");
            }
        }
    }
}
