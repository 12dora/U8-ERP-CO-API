using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;
using System.Net;

namespace U8Co
{
    // perm/check_operations 的请求：账套 × 操作员 × 操作编号。
    internal sealed class PermOpsAsk
    {
        public int Year;
        public string[] Accounts;
        public string[] Operators;
        public string[] Operations;
    }

    // 一个操作员在一个账套的自检结果：State 是 active / disabled / missing，后两种没有 Perm。
    internal sealed class PermOpsUser
    {
        public string Operator;
        public string State;
        public PermContext Perm;
    }

    // POST /u8co/v1/perm/check_operations：操作员是否持有写入操作所需的 U8 功能权限（只读自检，与写入前的检查 WritePermGate 同一判断）。
    // 只读 UFSYSTEM 的授权表，用桥已有的数据库连接（AccConnStore，同 meta/settings_fingerprint）：不要操作员口令、不登录 U8、不进 STA 队列。
    // 不要口令就能看到操作员的状态和缺的权限，所以要在 config.json 里打开（permCheckOperations，缺省关闭）。
    // 每个操作员只列缺权限的操作；没有登记依据的操作（WritePermCatalog）与操作员无关，每个账套列一次。
    // 账套主管、停用或不存在的操作员不列操作。
    // 功能权限齐全不代表单据一定能写：数据权限、字段权限和单据状态不在这里判断。
    internal static class PermCheckOps
    {
        internal const string Path = "/u8co/v1/perm/check_operations";
        internal const string Action = "perm_check_operations";
        internal static readonly string[] Keys = new string[] { "year", "accounts", "operators", "operations" };
        internal const int MaxAccounts = 32;
        internal const int MaxOperators = 200;
        internal const int MaxOperations = 600;
        internal const int MaxPairs = 1000;
        // 账套 × 操作员 × 操作编号的上限。一项结果按不超过 1000 字节计（操作编号加各组权限的编码和名称），
        // 响应最大约 8 MB，不超过 8 MiB 的响应上限（Json.ResponseLimit）。API 按 MaxOperators 和它分批（co_perm_ops）。
        internal const int MaxChecks = 8000;
        internal const string ConfigKey = "permCheckOperations";
        const int MaxIdLength = 120;

        public static void Serve(BridgeConfig cfg, HttpListenerContext ctx, AuditDraft draft, byte[] body)
        {
            draft.Action = Action;
            RequireEnabled(cfg);
            PermOpsAsk ask = Parse(Json.Parse(body), DateTime.Now.Year);
            draft.Acc = ask.Accounts.Length == 1 ? ask.Accounts[0] : null;
            draft.Year = ask.Year.ToString(CultureInfo.InvariantCulture);
            draft.Detail = "accounts=" + string.Join(",", ask.Accounts) + " operators=" + Text(ask.Operators.Length)
                + " operations=" + Text(ask.Operations.Length);
            for (int i = 0; i < ask.Accounts.Length; i++)
            {
                if (!BridgeConfig.AllowsAccount(cfg, ask.Accounts[i]))
                {
                    throw new BridgeException(403, "account_not_allowed", "账套不在允许列表内");
                }
            }
            Json.Write(ctx.Response, 200, Execute(AccConnStore.ResolveSqlClient(cfg, ask.Accounts[0]), ask, draft));
            draft.Responded = true;
            AuditLog.Write(cfg, draft, "ok", "", null);
        }

        // 开关关闭（缺省）时 403，不解析请求、不读库。
        internal static void RequireEnabled(BridgeConfig cfg)
        {
            if (cfg == null || !cfg.PermCheckOperations)
            {
                throw new BridgeException(403, TestAccountGate.FeatureCode, "操作员权限自检未启用")
                    .WithHint("桥 config.json 的 " + ConfigKey + " 设为 true 并重启桥");
            }
        }

        // --check-config 的说明行。
        internal static string Describe(BridgeConfig cfg)
        {
            return ConfigKey + "（写入操作的权限自检，不要操作员口令）: " + (cfg != null && cfg.PermCheckOperations ? "true" : "false");
        }

        // 纯参数校验（--selftest 直接测）。
        internal static PermOpsAsk Parse(Dictionary<string, object> body, int thisYear)
        {
            foreach (string key in body.Keys)
            {
                if (Array.IndexOf(Keys, key) < 0)
                {
                    throw BridgeException.BadField(FieldPath.Clean(key), "含未知字段");
                }
            }
            PermOpsAsk ask = new PermOpsAsk();
            ask.Year = YearOf(Requests.Field(body, "year"), thisYear);
            ask.Accounts = Texts(body, "accounts", MaxAccounts, ConfigRules.AccountDigits);
            ask.Operators = Texts(body, "operators", MaxOperators, ConfigRules.OperatorCode);
            ask.Operations = Texts(body, "operations", MaxOperations,
                delegate(string id) { return id.Length > 0 && id.Length <= MaxIdLength; });
            if (ask.Accounts.Length * ask.Operators.Length > MaxPairs)
            {
                throw BridgeException.BadField("operators", "账套数乘操作员数不能超过 " + Text(MaxPairs));
            }
            if (ask.Accounts.Length * ask.Operators.Length * ask.Operations.Length > MaxChecks)
            {
                throw BridgeException.BadField("operations", "账套数、操作员数、操作编号数的乘积不能超过 " + Text(MaxChecks));
            }
            return ask;
        }

        static int YearOf(object raw, int fallback)
        {
            if (raw == null)
            {
                return fallback;
            }
            int year = raw is int ? (int)raw : PermLoad.YearOr(raw as string, 0);
            if (year < 1990 || year > 2099)
            {
                throw BridgeException.BadField("year", "year 必须是四位年度");
            }
            return year;
        }

        // 非空字符串数组，去掉重复项。
        static string[] Texts(Dictionary<string, object> body, string key, int max, Predicate<string> valid)
        {
            object[] items = Requests.Field(body, key) as object[];
            if (items == null || items.Length == 0 || items.Length > max)
            {
                throw BridgeException.BadField(key, key + " 必须是 1 到 " + Text(max) + " 项的数组");
            }
            List<string> list = new List<string>();
            for (int i = 0; i < items.Length; i++)
            {
                string text = items[i] as string;
                if (text == null || !valid(text))
                {
                    throw BridgeException.BadField(key + "." + Text(i), key + " 的写法不对");
                }
                if (!list.Contains(text))
                {
                    list.Add(text);
                }
            }
            return list.ToArray();
        }

        static Dictionary<string, object> Execute(string sqlConn, PermOpsAsk ask, AuditDraft draft)
        {
            StaWorker.BeginBgSql();
            try
            {
                using (SqlConnection conn = new SqlConnection(sqlConn))
                {
                    conn.Open();
                    Dictionary<string, List<PermOpsUser>> found = PermFuncLoad.Users(conn, ask);
                    return Body(ask, found, PermFuncLoad.Titles(conn, MissingCodes(ask, found)));
                }
            }
            catch (SqlException ex)
            {
                draft.Detail += " sql_error " + Text(ex.Number);
                throw new BridgeException(503, "unavailable", "读取操作员功能权限失败");
            }
            finally
            {
                StaWorker.EndBgSql();
            }
        }

        // 结果里要给名称的功能 id。
        internal static List<string> MissingCodes(PermOpsAsk ask, Dictionary<string, List<PermOpsUser>> found)
        {
            HashSet<string> codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (List<PermOpsUser> users in found.Values)
            {
                foreach (PermOpsUser user in users)
                {
                    if (user.Perm == null)
                    {
                        continue;
                    }
                    for (int i = 0; i < ask.Operations.Length; i++)
                    {
                        foreach (PermNeed need in WritePermCatalog.Missing(user.Perm, WritePermCatalog.Of(ask.Operations[i])))
                        {
                            codes.UnionWith(need.Any);
                        }
                    }
                }
            }
            return new List<string>(codes);
        }

        internal static Dictionary<string, object> Body(PermOpsAsk ask, Dictionary<string, List<PermOpsUser>> found,
            Dictionary<string, string> titles)
        {
            List<object> accounts = new List<object>();
            string[] undeclared = Array.FindAll(ask.Operations, delegate(string id) { return WritePermCatalog.Of(id).Length == 0; });
            for (int i = 0; i < ask.Accounts.Length; i++)
            {
                List<object> users = new List<object>();
                foreach (PermOpsUser user in found[ask.Accounts[i]])
                {
                    users.Add(UserBody(user, ask.Operations, titles));
                }
                Dictionary<string, object> account = new Dictionary<string, object>();
                account["acc"] = ask.Accounts[i];
                account["operators"] = users;
                if (undeclared.Length > 0)
                {
                    account["undeclared"] = undeclared;
                }
                accounts.Add(account);
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["year"] = ask.Year;
            body["accounts"] = accounts;
            return body;
        }

        static Dictionary<string, object> UserBody(PermOpsUser user, string[] operations, Dictionary<string, string> titles)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["operator"] = user.Operator;
            row["user"] = user.State;
            row["supervisor"] = user.Perm != null && user.Perm.Supervisor;
            List<object> issues = new List<object>();
            for (int i = 0; user.Perm != null && !user.Perm.Supervisor && i < operations.Length; i++)
            {
                Dictionary<string, object> issue = Issue(user.Perm, operations[i], titles);
                if (issue != null)
                {
                    issues.Add(issue);
                }
            }
            row["operations"] = issues;
            return row;
        }

        // 不缺权限（或没有登记依据）时返回 null。
        static Dictionary<string, object> Issue(PermContext p, string id, Dictionary<string, string> titles)
        {
            List<PermNeed> missing = WritePermCatalog.Missing(p, WritePermCatalog.Of(id));
            if (missing.Count == 0)
            {
                return null;
            }
            Dictionary<string, object> issue = new Dictionary<string, object>();
            issue["id"] = id;
            issue["missing"] = missing.ConvertAll<object>(delegate(PermNeed need) { return NeedBody(need, titles); });
            return issue;
        }

        static Dictionary<string, object> NeedBody(PermNeed need, Dictionary<string, string> titles)
        {
            List<object> any = new List<object>();
            for (int i = 0; i < need.Any.Length; i++)
            {
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["code"] = need.Any[i];
                string title = TitleOf(need, need.Any[i], titles);
                if (title != null)
                {
                    one["title"] = title;
                }
                any.Add(one);
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["any_of"] = any;
            body["source"] = need.Source;
            return body;
        }

        // U8 授权目录里的名称；按子类型分开的权限在前面写明子类型（名称里已有时不重复）。都没有时返回 null。
        internal static string TitleOf(PermNeed need, string code, Dictionary<string, string> titles)
        {
            string title;
            if (!titles.TryGetValue(code, out title) || title.Length == 0)
            {
                return need.Subtype;
            }
            return need.Subtype == null || title.Contains(need.Subtype) ? title : need.Subtype + "：" + title;
        }

        static string Text(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
