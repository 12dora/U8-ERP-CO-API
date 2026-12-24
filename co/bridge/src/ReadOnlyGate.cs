using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 只读账套（config.json 的 readOnlyAccounts）：名单里的账套只开放读取。WriteGate 登记的每条写路由一律
    // 403 account_read_only，含预演与幂等重放；写入策略文件、测试账套名单都不能放行。
    // 例外（readOnlyExceptions，ConfigRulesReadOnly）：请求执行的每个写入操作（WriteOperationIds）都有一条规则命中才放行，审计 policy 记
    // read_only_exception。规则命中 = 账套在规则里、操作 id 在规则里、操作员（只忽略 ASCII 大小写）或调用系统（caller_trust）在规则里；
    // 各个操作可以由不同的规则命中。制单带 with_arap_verify: true 时还必须是预演。组合写入逐步判定（ComposeReq、ComposeGateMerge）。
    // 登录前在 WriteClassGate.Pre（账套名单之后、解密之前，先于写入策略）查，入队后在 WriteClassGate.Post（登录 U8 之前）再查一次。
    internal static class ReadOnlyGate
    {
        public const string Code = "account_read_only";
        public const string ExceptionCode = "read_only_exception";
        // 审计 read_only_match：命中的是按操作员的规则还是按调用系统的规则。
        public const string MatchOperator = "operator";
        public const string MatchCaller = "caller";
        public const string Text = "该账套只开放读取";
        public const string Hint = "这个账套在桥的 config.json 的 readOnlyAccounts 里，只能调用读取接口";

        static volatile string[] _accounts = new string[0];
        static volatile ReadOnlyExceptionRule[] _rules = new ReadOnlyExceptionRule[0];

        public static void Configure(BridgeConfig cfg)
        {
            string[] list = cfg == null ? null : cfg.ReadOnlyAccounts;
            _accounts = list == null ? new string[0] : (string[])list.Clone();
            ReadOnlyExceptionRule[] rules = cfg == null ? null : cfg.ReadOnlyExceptions;
            _rules = rules == null ? new ReadOnlyExceptionRule[0] : (ReadOnlyExceptionRule[])rules.Clone();
        }

        public static string[] Accounts()
        {
            return (string[])_accounts.Clone();
        }

        // 健康检查与 meta 用的例外摘要（非机密）。
        public static object[] ExceptionSummaries()
        {
            ReadOnlyExceptionRule[] rules = _rules;
            object[] list = new object[rules.Length];
            for (int i = 0; i < rules.Length; i++)
            {
                list[i] = Summary(rules[i]);
            }
            return list;
        }

        // 登录前：写路由且账套在只读名单里时，例外匹配则记 read_only_exception，否则记审计并抛出。
        public static void Pre(
            BridgeConfig cfg, AuditDraft draft, string acc, string user, Dictionary<string, object> body,
            WriteRequestInfo info)
        {
            if (draft == null || !WriteGate.IsWrite(draft.Path) || !BridgeConfig.IsReadOnlyAccount(cfg, acc))
            {
                return;
            }
            string kind = Judge(cfg, new Caller(acc, user, draft.Trust), draft.Path, body, info);
            draft.ReadOnlyMatch = kind ?? "";
            if (kind != null)
            {
                draft.Policy = ExceptionCode;
                return;
            }
            draft.Policy = Code;
            throw Refused();
        }

        // 入队后：同样的判断，审计 policy 记在任务上。
        public static void Post(WorkItem item)
        {
            if (item == null || !WriteGate.IsWrite(item.Path) || !BridgeConfig.IsReadOnlyAccount(item.Config, item.Acc))
            {
                return;
            }
            item.WriteInfo = item.WriteInfo ?? WriteClass.Of(item);
            string kind = Judge(item.Config, new Caller(item.Acc, item.Operator, item.Trust), item.Path, WriteClass.BodyOf(item), item.WriteInfo);
            item.ReadOnlyMatch = kind ?? "";
            if (kind != null)
            {
                item.Policy = ExceptionCode;
                return;
            }
            item.Policy = Code;
            throw Refused();
        }

        // 只读例外的 open 是否逐个写明了这个请求的全部操作（测试账套闸门 TestAccountGate 用）。没有判定过、旧写法放行的都是 false。
        internal static bool OpenedByName(WorkItem item)
        {
            return item != null && item.WriteInfo != null && item.WriteInfo.OpenedByName;
        }

        // 命中种类（operator / caller）；不放行为 null。结果里的 OpenedByName 记在 info 上。
        internal static string Judge(BridgeConfig cfg, Caller who, string path, Dictionary<string, object> body, WriteRequestInfo info)
        {
            bool named;
            string kind = MatchOf(cfg.ReadOnlyExceptions, who, WriteOperationIds.Of(path, body), out named);
            if (kind != null && WriteOperationIds.DryOnly(path, body) && (info == null || !info.DryRun))
            {
                kind = null;
            }
            if (info != null)
            {
                info.OpenedByName = kind != null && named;
            }
            return kind;
        }

        // 命中种类：每个 id 都有规则命中时，取第一个 id（主操作）的种类，operator 优先于 caller（与 API match_of 一致）；否则为 null。
        // named：每个 id 都有写明它的 open 规则命中。
        internal static string MatchOf(ReadOnlyExceptionRule[] rules, Caller who, string[] ids, out bool named)
        {
            named = true;
            string found = null;
            for (int i = 0; i < ids.Length; i++)
            {
                string kind = Best(rules, who, ids[i], false);
                if (kind == null)
                {
                    named = false;
                    return null;
                }
                found = found ?? kind;
                named = named && Best(rules, who, ids[i], true) != null;
            }
            return found;
        }

        static string Best(ReadOnlyExceptionRule[] rules, Caller who, string id, bool openOnly)
        {
            string found = null;
            for (int i = 0; rules != null && i < rules.Length; i++)
            {
                ReadOnlyExceptionRule rule = rules[i];
                if ((openOnly && rule.Open == null) || !Contains(rule.Accounts, who.Acc) || !Contains(rule.Ids, id))
                {
                    continue;
                }
                string kind = IdentityMatch(rule, who);
                if (kind == MatchOperator)
                {
                    return kind;
                }
                found = found ?? kind;
            }
            return found;
        }

        // callers 规则看 caller_trust，operators 规则看操作员；两个都有的规则（配置加载已拒绝）不命中。
        static string IdentityMatch(ReadOnlyExceptionRule rule, Caller who)
        {
            if (rule.Callers != null)
            {
                return rule.Operators == null && Contains(rule.Callers, who.Trust) ? MatchCaller : null;
            }
            return ContainsOperator(rule.Operators, who.User) ? MatchOperator : null;
        }

        // 操作员只忽略 ASCII 大小写（AsciiIgnoreCase，与 API ascii_fold 一致），不去首尾空白。
        static bool ContainsOperator(string[] list, string user)
        {
            if (list == null || user == null)
            {
                return false;
            }
            for (int i = 0; i < list.Length; i++)
            {
                if (AsciiIgnoreCase.Instance.Equals(list[i], user))
                {
                    return true;
                }
            }
            return false;
        }

        static bool Contains(string[] list, string value)
        {
            return list != null && value != null && Array.IndexOf(list, value) >= 0;
        }

        // 组合写入在只读账套上没有可逐步核对的步骤（steps 缺失或不合法）时，与其它写路由一样按只读拒绝。
        internal static BridgeException RefuseWhole(BridgeConfig cfg, AuditDraft draft, string acc)
        {
            if (!BridgeConfig.IsReadOnlyAccount(cfg, acc))
            {
                return null;
            }
            draft.Policy = Code;
            return Refused();
        }

        static BridgeException Refused()
        {
            return new BridgeException(403, Code, Text).WithHint(Hint);
        }

        // 追加到健康检查 JSON：,"read_only_accounts":[...],"read_only_exceptions":[...]。
        public static string HealthFragment()
        {
            JavaScriptSerializer json = new JavaScriptSerializer();
            return ",\"read_only_accounts\":" + json.Serialize(_accounts)
                + ",\"read_only_exceptions\":" + json.Serialize(ExceptionSummaries());
        }

        static Dictionary<string, object> Summary(ReadOnlyExceptionRule rule)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["accounts"] = rule.Accounts;
            if (rule.Callers != null)
            {
                map["callers"] = rule.Callers;
            }
            else
            {
                map["operators"] = rule.Operators;
            }
            if (rule.Open != null)
            {
                map["open"] = rule.Open;
                return map;
            }
            map["type"] = rule.Type;
            map["op"] = rule.Op;
            if (rule.Archives != null)
            {
                map["archives"] = rule.Archives;
            }
            if (rule.Voucher != null)
            {
                map["voucher"] = rule.Voucher;
            }
            return map;
        }

        // --check-config 的说明行（账套名单与例外各一行）。
        public static string Describe(BridgeConfig cfg)
        {
            string[] list = cfg == null || cfg.ReadOnlyAccounts == null ? new string[0] : cfg.ReadOnlyAccounts;
            string accounts = "readOnlyAccounts（只开放读取的账套）: "
                + (list.Length == 0 ? "无" : string.Join(",", list) + "（这些账套的写入返回 403 account_read_only，含预演；readOnlyExceptions 放行的操作除外，含 open 写明的操作）");
            return accounts + Environment.NewLine + DescribeExceptions(cfg);
        }

        static string DescribeExceptions(BridgeConfig cfg)
        {
            ReadOnlyExceptionRule[] rules = cfg == null || cfg.ReadOnlyExceptions == null
                ? new ReadOnlyExceptionRule[0] : cfg.ReadOnlyExceptions;
            if (rules.Length == 0)
            {
                return "readOnlyExceptions（只读账套允许的写入）: 无";
            }
            return "readOnlyExceptions（只读账套允许的写入）: " + rules.Length.ToString()
                + " 条，其中按调用系统（callers）" + CallerRules(rules).ToString()
                + " 条（匹配的写入放行，审计 policy 记 read_only_exception、read_only_match 记 operator 或 caller，其余仍 403 account_read_only）";
        }

        static int CallerRules(ReadOnlyExceptionRule[] rules)
        {
            int n = 0;
            for (int i = 0; i < rules.Length; i++)
            {
                if (rules[i] != null && rules[i].Callers != null)
                {
                    n++;
                }
            }
            return n;
        }

        // 请求的账套与身份。
        internal sealed class Caller
        {
            public readonly string Acc;
            public readonly string User;
            // 请求体 caller_trust（IdemReq.TrustField）；没有或不合写法时为 null。
            public readonly string Trust;

            public Caller(string acc, string user, string trust)
            {
                Acc = acc;
                User = user;
                Trust = IdemReq.IsTrustName(trust) ? trust : null;
            }
        }
    }
}
