using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;

namespace U8Co
{
    // 账套维护路由（独立维护类，不走 U8 操作员登录与 STA 写队列）：
    // POST /u8co/v1/accounts/copy|refresh|delete|cleanup|adopt
    // GET  /u8co/v1/accounts/list
    // GET  /u8co/v1/accounts/jobs/{id}
    internal static class AccountOpsRoute
    {
        public const string CopyPath = "/u8co/v1/accounts/copy";
        public const string RefreshPath = "/u8co/v1/accounts/refresh";
        public const string DeletePath = "/u8co/v1/accounts/delete";
        public const string CleanupPath = "/u8co/v1/accounts/cleanup";
        public const string AdoptPath = "/u8co/v1/accounts/adopt";
        public const string ListPath = "/u8co/v1/accounts/list";
        public const string JobsPrefix = "/u8co/v1/accounts/jobs/";

        static readonly string[] CopyKeys = new string[] { "source", "target", "name", "dry_run", "keep_operators", "caller" };
        static readonly string[] RefreshKeys = new string[] { "target", "dry_run", "keep_operators", "caller" };
        static readonly string[] DeleteKeys = new string[] { "target", "dry_run", "caller" };
        static readonly string[] CleanupKeys = new string[] { "job_id", "dry_run", "caller" };
        static readonly string[] AdoptKeys = new string[] { "target", "source", "confirm", "caller" };

        public static bool OwnsGet(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            return path == ListPath || path.StartsWith(JobsPrefix, StringComparison.Ordinal);
        }

        public static bool OwnsPost(string path)
        {
            return path == CopyPath || path == RefreshPath || path == DeletePath
                || path == CleanupPath || path == AdoptPath;
        }

        public static void ServeGet(BridgeConfig cfg, HttpListenerContext ctx, AuditDraft draft)
        {
            if (draft.Path == ListPath)
            {
                draft.Action = "accounts_list";
                Dictionary<string, object> listBody = AccountOpsRunner.ListMarked(cfg);
                Respond(cfg, ctx, draft, listBody);
                return;
            }
            string jobId = ExtractJobId(draft.Path);
            draft.Action = "accounts_job";
            AccountOpsConfig ops = cfg == null ? null : cfg.AccountOps;
            if (ops == null || !ops.Enabled)
            {
                throw new BridgeException(403, "feature_disabled", "账套维护功能未启用");
            }
            AccountJob job = AccountJobStore.Load(jobId);
            if (job == null)
            {
                throw new BridgeException(404, "not_found", "未找到该账套维护任务");
            }
            draft.Acc = job.Target;
            Respond(cfg, ctx, draft, job.ToDict());
        }

        public static void ServePost(BridgeConfig cfg, HttpListenerContext ctx, AuditDraft draft, byte[] body)
        {
            Dictionary<string, object> map = Json.Parse(body);
            AccountOpsConfig ops = cfg == null ? null : cfg.AccountOps;
            AccountOpRequest req = ParsePost(draft.Path, map, ops);
            draft.Action = "accounts_" + req.Action;
            draft.Acc = req.Target;
            draft.Caller = req.Caller;
            if (req.DryRun)
            {
                draft.DryRun = "rollback";
            }
            Dictionary<string, object> result = DispatchPost(cfg, req);
            if (string.IsNullOrEmpty(draft.Acc) && !string.IsNullOrEmpty(req.Target))
            {
                draft.Acc = req.Target;
            }
            Respond(cfg, ctx, draft, result);
        }

        static Dictionary<string, object> DispatchPost(BridgeConfig cfg, AccountOpRequest req)
        {
            if (req.Action == "adopt")
            {
                return AccountOpsRunner.Adopt(cfg, req);
            }
            if (req.Action == "cleanup")
            {
                return AccountOpsRunner.CleanupJob(cfg, req);
            }
            return AccountOpsRunner.StartOrDryRun(cfg, req);
        }

        static void Respond(BridgeConfig cfg, HttpListenerContext ctx, AuditDraft draft, Dictionary<string, object> body)
        {
            Json.Write(ctx.Response, 200, body);
            draft.Responded = true;
            AuditLog.Write(cfg, draft, "ok", "", null);
        }

        // 纯路径提取（--selftest 直接测）。
        internal static string ExtractJobId(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith(JobsPrefix, StringComparison.Ordinal))
            {
                throw new BridgeException(404, "not_found", "未知路径");
            }
            string id = path.Substring(JobsPrefix.Length);
            if (!AccountJobStore.IsValidJobId(id))
            {
                throw BridgeException.BadField("id", "任务标识格式无效");
            }
            return id;
        }

        // 纯请求体解析（--selftest 直接测）。
        internal static AccountOpRequest ParsePost(string path, Dictionary<string, object> map)
        {
            return ParsePost(path, map, (AccountOpsConfig)null);
        }

        internal static AccountOpRequest ParsePost(string path, Dictionary<string, object> map, AccountOpsConfig ops)
        {
            if (path == CopyPath)
            {
                return ParseCopy(map, ops);
            }
            if (path == RefreshPath)
            {
                return ParseRefresh(map);
            }
            if (path == DeletePath)
            {
                return ParseDelete(map);
            }
            if (path == CleanupPath)
            {
                return ParseCleanup(map);
            }
            if (path == AdoptPath)
            {
                return ParseAdopt(map);
            }
            throw new BridgeException(404, "not_found", "未知路径");
        }

        static AccountOpRequest ParseCopy(Dictionary<string, object> map, AccountOpsConfig ops)
        {
            RejectUnknown(map, CopyKeys);
            AccountOpRequest req = new AccountOpRequest();
            req.Action = "copy";
            req.Source = NeedAcc(map, "source");
            req.Target = NeedAcc(map, "target");
            if (string.Equals(req.Source, req.Target, StringComparison.Ordinal))
            {
                throw BridgeException.BadField("target", "来源账套与目标账套不能相同");
            }
            req.Name = OptionalName(map, ops);
            req.DryRun = OptionalBool(map, "dry_run");
            req.KeepOperators = OptionalOperators(map);
            req.Caller = OptionalCaller(map);
            return req;
        }

        static AccountOpRequest ParseRefresh(Dictionary<string, object> map)
        {
            RejectUnknown(map, RefreshKeys);
            AccountOpRequest req = new AccountOpRequest();
            req.Action = "refresh";
            req.Target = NeedAcc(map, "target");
            req.DryRun = OptionalBool(map, "dry_run");
            req.KeepOperators = OptionalOperators(map);
            req.Caller = OptionalCaller(map);
            return req;
        }

        static AccountOpRequest ParseDelete(Dictionary<string, object> map)
        {
            RejectUnknown(map, DeleteKeys);
            AccountOpRequest req = new AccountOpRequest();
            req.Action = "delete";
            req.Target = NeedAcc(map, "target");
            req.DryRun = OptionalBool(map, "dry_run");
            req.Caller = OptionalCaller(map);
            return req;
        }

        static AccountOpRequest ParseCleanup(Dictionary<string, object> map)
        {
            RejectUnknown(map, CleanupKeys);
            AccountOpRequest req = new AccountOpRequest();
            req.Action = "cleanup";
            string jobId = NeedText(map, "job_id");
            if (!AccountJobStore.IsValidJobId(jobId))
            {
                throw BridgeException.BadField("job_id", "任务标识格式无效");
            }
            req.JobId = jobId;
            req.DryRun = OptionalBool(map, "dry_run");
            req.Caller = OptionalCaller(map);
            return req;
        }

        static AccountOpRequest ParseAdopt(Dictionary<string, object> map)
        {
            RejectUnknown(map, AdoptKeys);
            AccountOpRequest req = new AccountOpRequest();
            req.Action = "adopt";
            req.Target = NeedAcc(map, "target");
            req.Source = NeedAcc(map, "source");
            if (string.Equals(req.Source, req.Target, StringComparison.Ordinal))
            {
                throw BridgeException.BadField("source", "来源账套与目标账套不能相同");
            }
            string confirm = NeedText(map, "confirm");
            if (!string.Equals(confirm, req.Target, StringComparison.Ordinal))
            {
                throw BridgeException.BadField("confirm", "confirm 必须与目标账套号完全一致");
            }
            req.Caller = OptionalCaller(map);
            return req;
        }

        static void RejectUnknown(Dictionary<string, object> map, string[] allowed)
        {
            foreach (string key in map.Keys)
            {
                if (Array.IndexOf(allowed, key) < 0)
                {
                    throw BridgeException.BadField(FieldPath.Clean(key) ?? "", "含未知字段：" + key);
                }
            }
        }

        static string NeedAcc(Dictionary<string, object> map, string key)
        {
            string value = NeedText(map, key);
            if (!AccountRange.IsAccountCode(value))
            {
                throw BridgeException.BadField(key, key + " 必须是 3 位数字账套号");
            }
            return value;
        }

        static string NeedText(Dictionary<string, object> map, string key)
        {
            object raw;
            if (!map.TryGetValue(key, out raw) || !(raw is string))
            {
                throw BridgeException.BadField(key, "缺少字符串字段 " + key);
            }
            string text = ((string)raw).Trim();
            if (text.Length == 0)
            {
                throw BridgeException.BadField(key, key + " 不能为空");
            }
            return text;
        }

        static string OptionalName(Dictionary<string, object> map, AccountOpsConfig ops)
        {
            object raw;
            if (!map.TryGetValue("name", out raw) || raw == null)
            {
                return "";
            }
            string text = raw as string;
            if (text == null)
            {
                throw BridgeException.BadField("name", "name 必须是字符串");
            }
            return AccountNamePolicy.ValidateRequestName(ops, text, 0);
        }

        static bool OptionalBool(Dictionary<string, object> map, string key)
        {
            object raw;
            if (!map.TryGetValue(key, out raw) || raw == null)
            {
                return false;
            }
            if (!(raw is bool))
            {
                throw BridgeException.BadField(key, key + " 必须是 true 或 false");
            }
            return (bool)raw;
        }

        static string[] OptionalOperators(Dictionary<string, object> map)
        {
            object raw;
            if (!map.TryGetValue("keep_operators", out raw) || raw == null)
            {
                return new string[0];
            }
            IList list = raw as IList;
            if (list == null || list.Count > 100)
            {
                throw BridgeException.BadField("keep_operators", "keep_operators 必须是不超过 100 项的字符串数组");
            }
            string[] ops = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                string one = list[i] as string;
                if (!ConfigRules.OperatorCode(one))
                {
                    throw BridgeException.BadField(FieldPath.Item("keep_operators", i), "操作员编码格式无效");
                }
                ops[i] = one;
            }
            return ops;
        }

        static string OptionalCaller(Dictionary<string, object> map)
        {
            object raw;
            if (!map.TryGetValue("caller", out raw) || raw == null)
            {
                return "";
            }
            string text = raw as string;
            if (text == null || text.Length > 128)
            {
                throw BridgeException.BadField("caller", "caller 格式无效");
            }
            return text.Trim();
        }
    }
}
