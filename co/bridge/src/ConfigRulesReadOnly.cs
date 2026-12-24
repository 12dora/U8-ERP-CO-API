using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // config.json 的 readOnlyExceptions：只读账套上放行的写入。每项写 accounts（须同时在 readOnlyAccounts 里）、operators 或 callers 恰好一个，
    // 以及放行什么：
    // open：操作 id 列表（WriteOperations），逐个写明，没有通配；目录里没有或不能开放的 id 启动失败并说明原因。
    // 旧写法 type、op 加 voucher 或 archives：长期有效，只收 ReadOnlyOldForms 里的组合，加载时展开成 id；不能和 open 写在同一项。
    // operators 比较只忽略 ASCII 大小写（AsciiIgnoreCase，非 ASCII 逐字比较），且不能含双引号、反斜杠或控制字符。
    // callers 是 API 信任项的 name（调用系统）：命中时任何操作员都放行，按请求体 caller_trust（API 经 HMAC 签名通道发来的已验签信任项 name）逐字比较。
    internal static class ConfigRulesReadOnly
    {
        static readonly string[] Keys = new string[]
        {
            "accounts", "archives", "callers", "op", "open", "operators", "type", "voucher"
        };
        static readonly string[] OldKeys = new string[] { "type", "op", "voucher", "archives" };
        // 带 archives 的 op。
        const string ArchiveOps = "create / delete";
        // API 调用方标识过长时 caller 换成 sha256:<摘要>（co_idem.caller_tag），信任项不能叫这个名字。
        internal const string DigestTag = "sha256";

        public static ReadOnlyExceptionRule[] ReadOnlyExceptions(Dictionary<string, object> map, string[] readOnly)
        {
            object raw;
            if (map == null || !map.TryGetValue("readOnlyExceptions", out raw))
            {
                return new ReadOnlyExceptionRule[0];
            }
            IList list = raw as IList;
            if (list == null || raw is string)
            {
                throw new InvalidOperationException("readOnlyExceptions 必须是对象数组");
            }
            ReadOnlyExceptionRule[] rules = new ReadOnlyExceptionRule[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                string at = "readOnlyExceptions[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                rules[i] = Parse(list[i], at, readOnly ?? new string[0], map);
            }
            return rules;
        }

        // 例外里的账套不在 allowedAccounts 时，请求仍会在白名单被拒。
        internal static void Warn(BridgeConfig cfg, List<string> list)
        {
            string stray = StrayAccount(cfg);
            if (stray != null)
            {
                list.Add("readOnlyExceptions 里的 " + stray + " 不在 allowedAccounts 里：这个账套的请求仍会被拒绝");
            }
        }

        static ReadOnlyExceptionRule Parse(object raw, string at, string[] readOnly, Dictionary<string, object> map)
        {
            Dictionary<string, object> obj = raw as Dictionary<string, object>;
            if (obj == null)
            {
                throw new InvalidOperationException(at + " 必须是对象");
            }
            CheckKeys(obj, at);
            bool hasOperators = obj.ContainsKey("operators");
            bool byCaller = obj.ContainsKey("callers");
            if (hasOperators == byCaller)
            {
                throw new InvalidOperationException(at + " 必须恰好写 operators 或 callers 之一（两个都写或都不写都不行）");
            }
            ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
            rule.Accounts = ExceptionCodes(obj, at, readOnly);
            rule.Operators = byCaller ? null : ExceptionOperators(obj, at);
            if (obj.ContainsKey("open"))
            {
                rule.Open = OpenOf(obj, at, map);
            }
            else
            {
                rule.Type = OneOf(NeedText(obj, "type", at), at + ".type 目前只允许 ", ReadOnlyOldForms.Types);
                rule.Op = OpOf(obj, at, rule.Type);
                rule.Archives = rule.Type == ReadOnlyOldForms.Archives ? ArchivesOf(obj, at, rule.Op) : NoArchives(obj, at);
                rule.Voucher = VoucherOf(obj, at, rule.Type, rule.Op);
            }
            rule.Callers = byCaller ? CallersOf(obj, at) : null;
            return rule;
        }

        // open：每个 id 都必须在写入操作目录里且可以开放。
        static string[] OpenOf(Dictionary<string, object> obj, string at, Dictionary<string, object> map)
        {
            foreach (string key in OldKeys)
            {
                if (obj.ContainsKey(key))
                {
                    throw new InvalidOperationException(at + " 写了 open，不能再写 " + key);
                }
            }
            string[] ids = NeedStrings(obj, "open", at, StringComparer.Ordinal);
            foreach (string id in ids)
            {
                string reason = WriteOperations.ClosedReason(id, map);
                if (reason != null)
                {
                    throw new InvalidOperationException(at + ".open 不能开放 " + id + "：" + reason);
                }
            }
            return ids;
        }

        // callers：每项是信任项 name（字母开头，字母、数字、_、-，1 到 63 个字符，同 API trust._NAME），逐字比较、不能重复、不能是 sha256。
        static string[] CallersOf(Dictionary<string, object> obj, string at)
        {
            string[] list = NeedStrings(obj, "callers", at, StringComparer.Ordinal);
            for (int i = 0; i < list.Length; i++)
            {
                if (!TrustName(list[i]))
                {
                    throw new InvalidOperationException(at + ".callers 的每一项必须是信任项的 name（字母开头，字母、数字、_、-，不能是 "
                        + DigestTag + "）：" + list[i]);
                }
            }
            return list;
        }

        // 写法同 IdemReq.IsTrustName（同 API trust._NAME），另外不能是 sha256。
        internal static bool TrustName(string text)
        {
            return text != DigestTag && IdemReq.IsTrustName(text);
        }

        static void CheckKeys(Dictionary<string, object> obj, string at)
        {
            List<string> extra = new List<string>();
            foreach (string key in obj.Keys)
            {
                if (Array.IndexOf(Keys, key) < 0)
                {
                    extra.Add(key);
                }
            }
            if (extra.Count > 0)
            {
                extra.Sort(StringComparer.Ordinal);
                throw new InvalidOperationException(at + " 含未知字段 " + extra[0] + "；可用的键："
                    + string.Join(", ", Keys));
            }
        }

        static string[] ExceptionCodes(Dictionary<string, object> obj, string at, string[] readOnly)
        {
            string[] list = NeedStrings(obj, "accounts", at, StringComparer.Ordinal);
            ConfigRules.CheckCodes(list, at + ".accounts");
            for (int i = 0; i < list.Length; i++)
            {
                if (!ContainsCode(readOnly, list[i]))
                {
                    throw new InvalidOperationException(at + ".accounts 的账套必须同时在 readOnlyAccounts 里：" + list[i]);
                }
            }
            return list;
        }

        static string[] ExceptionOperators(Dictionary<string, object> obj, string at)
        {
            string[] list = NeedStrings(obj, "operators", at, AsciiIgnoreCase.Instance);
            for (int i = 0; i < list.Length; i++)
            {
                if (!ConfigRules.OperatorCode(list[i]))
                {
                    throw new InvalidOperationException(at + ".operators 的每一项必须是有效的 U8 操作员编码：" + list[i]);
                }
                JsonSafe(list[i], at + ".operators");
            }
            return list;
        }

        static string OneOf(string text, string prefix, string[] allowed)
        {
            if (Array.IndexOf(allowed, text) < 0)
            {
                throw new InvalidOperationException(prefix + string.Join(", ", allowed) + "：" + (text ?? ""));
            }
            return text;
        }

        static string OpOf(Dictionary<string, object> obj, string at, string type)
        {
            string scope = type == ReadOnlyOldForms.Archives ? "" : " 在 type=" + type + " 下";
            return OneOf(NeedText(obj, "op", at), at + ".op" + (scope.Length == 0 ? " " : scope) + "目前只允许 ", ReadOnlyOldForms.OpsOf(type));
        }

        // type=archives：op=create / delete 必须有 archives 且每项可由该 op 开放；其它 op 不能写 archives（返回 null）。
        static string[] ArchivesOf(Dictionary<string, object> obj, string at, string op)
        {
            string[] allowed = ReadOnlyOldForms.KindsOf(ReadOnlyOldForms.Archives, op);
            if (allowed.Length == 0)
            {
                if (obj.ContainsKey("archives"))
                {
                    throw new InvalidOperationException(at + ".archives 只能用于 op=" + ArchiveOps);
                }
                return null;
            }
            string[] list = NeedStrings(obj, "archives", at, StringComparer.Ordinal);
            for (int i = 0; i < list.Length; i++)
            {
                OneOf(list[i], at + ".archives 在 op=" + op + " 下目前只允许 ", allowed);
            }
            return list;
        }

        // 其它 type 不能写 archives。
        static string[] NoArchives(Dictionary<string, object> obj, string at)
        {
            if (obj.ContainsKey("archives"))
            {
                throw new InvalidOperationException(at + ".archives 只能用于 type=archives 的 op=" + ArchiveOps);
            }
            return null;
        }

        // voucher：除单据类型固定的 op 可省外必须给出，且是该 op 的单据类型之一（区分大小写）；type=archives 不能写。
        static string VoucherOf(Dictionary<string, object> obj, string at, string type, string op)
        {
            bool given = obj.ContainsKey("voucher");
            if (type == ReadOnlyOldForms.Archives)
            {
                if (given)
                {
                    throw new InvalidOperationException(at + ".voucher 只能用于 type=" + ReadOnlyOldForms.Vouchers + "、"
                        + ReadOnlyOldForms.Workflow + " 或 " + ReadOnlyOldForms.Arap);
                }
                return null;
            }
            bool byOp = type == ReadOnlyOldForms.Vouchers;
            if (!given)
            {
                if (ReadOnlyOldForms.KindOptional(type, op))
                {
                    return null;
                }
                throw new InvalidOperationException(at + ".voucher 在 " + (byOp ? "op=" + op : "type=" + type) + " 时必须给出");
            }
            return OneOf(obj["voucher"] as string, at + ".voucher 在 " + (byOp ? "" : "type=" + type + " 的 ") + "op=" + op + " 下目前只允许 ",
                ReadOnlyOldForms.KindsOf(type, op));
        }

        static string NeedText(Dictionary<string, object> map, string key, string at)
        {
            object raw;
            if (!map.TryGetValue(key, out raw) || !(raw is string) || ((string)raw).Length == 0)
            {
                throw new InvalidOperationException(at + "." + key + " 必须是非空字符串");
            }
            return (string)raw;
        }

        static string[] NeedStrings(Dictionary<string, object> map, string key, string at, StringComparer cmp)
        {
            object raw;
            if (!map.TryGetValue(key, out raw))
            {
                throw new InvalidOperationException(at + " 缺少 " + key);
            }
            IList list = raw as IList;
            if (list == null || raw is string)
            {
                throw new InvalidOperationException(at + "." + key + " 必须是字符串数组");
            }
            if (list.Count == 0)
            {
                throw new InvalidOperationException(at + "." + key + " 不能为空");
            }
            return UniqueStrings(list, at + "." + key, cmp);
        }

        static string[] UniqueStrings(IList list, string at, StringComparer cmp)
        {
            string[] values = new string[list.Count];
            HashSet<string> seen = new HashSet<string>(cmp);
            for (int i = 0; i < list.Count; i++)
            {
                string item = list[i] as string;
                if (item == null)
                {
                    throw new InvalidOperationException(at + " 含非字符串");
                }
                if (!seen.Add(item))
                {
                    throw new InvalidOperationException(at + " 含重复项：" + item);
                }
                values[i] = item;
            }
            return values;
        }

        static void JsonSafe(string text, string at)
        {
            if (text == null)
            {
                return;
            }
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '"' || c == '\\' || char.IsControl(c))
                {
                    throw new InvalidOperationException(at + " 不能含双引号、反斜杠或控制字符");
                }
            }
        }

        static bool ContainsCode(string[] list, string acc)
        {
            if (list == null)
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

        static string StrayAccount(BridgeConfig cfg)
        {
            ReadOnlyExceptionRule[] rules = cfg.ReadOnlyExceptions ?? new ReadOnlyExceptionRule[0];
            for (int i = 0; i < rules.Length; i++)
            {
                string[] accounts = rules[i].Accounts ?? new string[0];
                for (int j = 0; j < accounts.Length; j++)
                {
                    if (!BridgeConfig.AllowsAccount(cfg, accounts[j]))
                    {
                        return accounts[j];
                    }
                }
            }
            return null;
        }
    }

    // config.json 的 readOnlyExceptions 一项。字段在加载时已校验。Open 与旧写法的 Type / Op 恰好一种，Operators 与 Callers 恰好一个非 null。
    internal sealed class ReadOnlyExceptionRule
    {
        string[] _ids;

        public string[] Accounts;
        public string[] Operators;
        // 按调用系统放行（API 信任项 name）。
        public string[] Callers;
        // 逐个写明的操作 id；旧写法为 null。
        public string[] Open;
        public string Type;
        public string Op;
        // 旧写法 type=archives 的 op=create / delete：放行的档案类型；其它为 null。
        public string[] Archives;
        // 旧写法的单据类型；单据类型固定的 op 省略时为 null。
        public string Voucher;

        // 放行的操作 id。
        public string[] Ids
        {
            get { return _ids ?? (_ids = Open ?? ReadOnlyOldForms.IdsOf(this)); }
        }
    }
}
