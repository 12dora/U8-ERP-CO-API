using System;

namespace U8Co
{
    // 测试账套命名规则的唯一属主（纯函数，--selftest 直接覆盖）：
    // 1) accountOps.enabled=true 时强制要求配置 namePrefix；nameTemplate 可选，缺省取 res/account-copy.json；
    // 2) 所有新建/刷新/收编测试账套的 UA_Account.cAcc_Name 必须以 namePrefix 开头且不超过目录列长度；
    // 3) 请求传入的 name 若未以 namePrefix 开头或超长，立即返回 400；
    // 4) UFSystem 事务提交前回读校验，不符合前缀或预期即回滚。
    internal static class AccountNamePolicy
    {
        public static int EffectiveMaxLength(AccountOpsConfig ops, int catalogMaxLen)
        {
            int limit = AccountCopyData.Current.Naming.AccountNameMaxLength;
            if (catalogMaxLen > 0 && catalogMaxLen < limit)
            {
                limit = catalogMaxLen;
            }
            if (ops != null && ops.MaxNameLength > 0 && ops.MaxNameLength < limit)
            {
                limit = ops.MaxNameLength;
            }
            return limit;
        }

        public static string EffectiveTemplate(AccountOpsConfig ops)
        {
            if (ops != null && !string.IsNullOrEmpty(ops.NameTemplate))
            {
                return ops.NameTemplate;
            }
            return AccountCopyData.Current.Naming.DefaultNameTemplate;
        }

        public static void ValidateConfig(AccountOpsConfig ops)
        {
            if (ops == null)
            {
                return;
            }
            ValidatePrefix(ops);
            ValidateTemplate(ops);
        }

        static void ValidatePrefix(AccountOpsConfig ops)
        {
            string prefix = ops.NamePrefix ?? "";
            if (ops.Enabled && prefix.Length == 0)
            {
                throw new InvalidOperationException("accountOps.enabled 为 true 时必须配置 accountOps.namePrefix");
            }
            if (prefix.Length == 0)
            {
                return;
            }
            if (HasControlChars(prefix))
            {
                throw new InvalidOperationException("accountOps.namePrefix 不能包含控制字符");
            }
            int maxLen = EffectiveMaxLength(ops, 0);
            if (prefix.Length >= maxLen)
            {
                throw new InvalidOperationException("accountOps.namePrefix 长度必须小于账套名称上限（" + maxLen + "）");
            }
        }

        static void ValidateTemplate(AccountOpsConfig ops)
        {
            string tpl = ops.NameTemplate ?? "";
            if (tpl.Length == 0)
            {
                return;
            }
            if (HasControlChars(tpl))
            {
                throw new InvalidOperationException("accountOps.nameTemplate 不能包含控制字符");
            }
            if (!tpl.StartsWith("{prefix}", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("accountOps.nameTemplate 必须以 {prefix} 开头");
            }
        }

        public static string RenderTemplate(
            AccountOpsConfig ops, string source, string sourceName, string target, int catalogMaxLen)
        {
            string prefix = ops == null ? "" : (ops.NamePrefix ?? "");
            if (prefix.Length == 0)
            {
                throw new InvalidOperationException("缺少测试账套名称前缀 accountOps.namePrefix");
            }
            int maxLen = EffectiveMaxLength(ops, catalogMaxLen);
            if (prefix.Length >= maxLen)
            {
                throw new InvalidOperationException("accountOps.namePrefix 长度达到或超过账套名称上限");
            }
            string tpl = EffectiveTemplate(ops);
            string rendered = tpl
                .Replace("{prefix}", prefix)
                .Replace("{target}", target ?? "")
                .Replace("{source}", source ?? "")
                .Replace("{sourceName}", (sourceName ?? "").Trim())
                .TrimEnd();
            if (rendered.Length > maxLen)
            {
                rendered = rendered.Substring(0, maxLen).TrimEnd();
            }
            if (!HasRequiredPrefix(rendered, prefix))
            {
                throw new InvalidOperationException("渲染后的测试账套名称未以规定前缀开头");
            }
            return rendered;
        }

        public static string ValidateRequestName(AccountOpsConfig ops, string rawName, int catalogMaxLen)
        {
            if (string.IsNullOrEmpty(rawName))
            {
                return "";
            }
            string text = rawName.Trim();
            int maxLen = EffectiveMaxLength(ops, catalogMaxLen);
            if (text.Length == 0 || text.Length > maxLen)
            {
                throw BridgeException.BadField("name", "name 长度必须在 1 到 " + maxLen + " 个字符之间");
            }
            if (HasControlChars(text))
            {
                throw BridgeException.BadField("name", "name 不能包含控制字符");
            }
            string prefix = ops == null ? "" : (ops.NamePrefix ?? "");
            if (prefix.Length > 0 && !HasRequiredPrefix(text, prefix))
            {
                throw BridgeException.BadField("name", "测试账套名称必须以 " + prefix + " 开头");
            }
            return text;
        }

        public static string ResolveForCopy(
            AccountOpsConfig ops, string requestedName, string source, string sourceName, string target, int catalogMaxLen)
        {
            if (!string.IsNullOrEmpty(requestedName))
            {
                return ValidateRequestName(ops, requestedName, catalogMaxLen);
            }
            return RenderTemplate(ops, source, sourceName, target, catalogMaxLen);
        }

        public static string ResolveForRefresh(
            AccountOpsConfig ops, string currentTargetName, string source, string sourceName, string target, int catalogMaxLen)
        {
            string prefix = ops == null ? "" : (ops.NamePrefix ?? "");
            int maxLen = EffectiveMaxLength(ops, catalogMaxLen);
            string trimmed = (currentTargetName ?? "").Trim();
            if (trimmed.Length > 0 && trimmed.Length <= maxLen
                && !HasControlChars(trimmed) && HasRequiredPrefix(trimmed, prefix))
            {
                return trimmed;
            }
            return RenderTemplate(ops, source, sourceName, target, catalogMaxLen);
        }

        public static string ResolveForAdopt(
            AccountOpsConfig ops, string source, string sourceName, string target, int catalogMaxLen)
        {
            return RenderTemplate(ops, source, sourceName, target, catalogMaxLen);
        }

        public static bool HasRequiredPrefix(string name, string prefix)
        {
            return !string.IsNullOrEmpty(name)
                && !string.IsNullOrEmpty(prefix)
                && name.StartsWith(prefix, StringComparison.Ordinal);
        }

        // UFSystem 事务提交前强校验：名称必须以 namePrefix 开头且与预期一致，否则抛 409 触发回滚。
        public static void VerifyStoredName(string actualName, string requiredPrefix, string expectedName)
        {
            string actual = (actualName ?? "").Trim();
            if (!HasRequiredPrefix(actual, requiredPrefix))
            {
                throw new BridgeException(409, "name_prefix_mismatch", "提交前校验失败：目标账套名称未以规定测试前缀开头，事务已回滚");
            }
            if (!string.IsNullOrEmpty(expectedName)
                && !string.Equals(actual, expectedName.Trim(), StringComparison.Ordinal))
            {
                throw new BridgeException(409, "name_prefix_mismatch", "提交前校验失败：目标账套名称与预期不一致，事务已回滚");
            }
        }

        static bool HasControlChars(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsControl(text[i]))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
