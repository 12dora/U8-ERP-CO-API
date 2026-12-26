using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的组合写入请求校验、闸门 AND、单据锁并集、配额计步与错误体部分（由 ComposeSelfTest 调用）。
    internal static class ComposeSelfTestReq
    {
        public static void Run()
        {
            WritePolicy.ResetForTest();
            WriteQuota.ResetForTest();
            try
            {
                CheckShapeErrors();
                CheckValidParseAndLocks();
                CheckSaleOutLines("", "dispatch:1");
                CheckSaleOutLines(",\"source_type\":\"sale_return\"", "sale_return:1");
                CheckGatesAnd();
                CheckQuotaSteps();
                CheckErrorShapeAndTestSteps();
            }
            finally
            {
                WritePolicy.ResetForTest();
                WriteQuota.ResetForTest();
                WriteQuota.Now = null;
                WriteQuota.Limits = null;
                WriteQuota.Active = null;
            }
        }

        static void CheckShapeErrors()
        {
            BridgeConfig cfg = Cfg(false);
            ExpectCode("missing steps", 400, "bad_request", delegate { ParseJson(cfg, "{}"); });
            ExpectCode("empty steps", 400, "bad_request", delegate { ParseJson(cfg, "\"steps\":[]"); });
            ExpectCode("over cap", 400, "bad_request", delegate
            {
                BridgeConfig c = Cfg(false);
                c.ComposeMaxSteps = 1;
                ParseJson(c, "\"steps\":[{\"path\":\"vouchers/delete\",\"body\":{\"type\":\"sale_order\",\"id\":1}},"
                    + "{\"path\":\"vouchers/delete\",\"body\":{\"type\":\"sale_order\",\"id\":2}}]");
            });
            ExpectCode("nested transactions", 400, "bad_request", delegate
            {
                ParseJson(cfg, "\"steps\":[{\"path\":\"transactions\",\"body\":{}}]");
            });
            ExpectCode("dry + idem", 400, "bad_request", delegate
            {
                ParseJson(cfg, "\"dry_run\":true,\"idempotency_key\":\"k1\",\"steps\":[{\"path\":\"vouchers/delete\",\"body\":{\"type\":\"sale_order\",\"id\":1}}]");
            });
            CheckStepErrors(cfg);
        }

        static void CheckStepErrors(BridgeConfig cfg)
        {
            ExpectCode("envelope in step", 400, "bad_request", delegate
            {
                ParseJson(cfg, "\"steps\":[{\"path\":\"vouchers/delete\",\"body\":{\"acc\":\"801\",\"type\":\"sale_order\",\"id\":1}}]");
            });
            ExpectCode("dry_run in step", 400, "bad_request", delegate
            {
                ParseJson(cfg, "\"steps\":[{\"path\":\"vouchers/delete\",\"body\":{\"dry_run\":true,\"type\":\"sale_order\",\"id\":1}}]");
            });
            ExpectCode("bad as name", 400, "bad_request", delegate
            {
                ParseJson(cfg, "\"steps\":[{\"path\":\"vouchers/delete\",\"as\":\"Bad1\",\"body\":{\"type\":\"sale_order\",\"id\":1}}]");
            });
            ExpectCode("dup as name", 400, "bad_request", delegate
            {
                ParseJson(cfg, "\"steps\":[{\"path\":\"vouchers/delete\",\"as\":\"s1\",\"body\":{\"type\":\"sale_order\",\"id\":1}},"
                    + "{\"path\":\"vouchers/delete\",\"as\":\"s1\",\"body\":{\"type\":\"sale_order\",\"id\":2}}]");
            });
            ExpectCode("excluded route", 400, ComposeRegistry.NotComposableCode, delegate
            {
                ParseJson(cfg, "\"steps\":[{\"path\":\"gl/vouchers/cash_flow\",\"body\":{\"period\":1,\"sign\":\"记\",\"no\":1,\"lines\":[]}}]");
            });
            ExpectCode("read route", 400, ComposeRegistry.NotComposableCode, delegate
            {
                ParseJson(cfg, "\"steps\":[{\"path\":\"vouchers/load\",\"body\":{\"type\":\"sale_order\",\"id\":1}}]");
            });
        }

        static void CheckValidParseAndLocks()
        {
            BridgeConfig cfg = Cfg(false);
            string steps = "\"steps\":["
                + "{\"path\":\"vouchers/delete\",\"as\":\"d1\",\"body\":{\"type\":\"sale_order\",\"id\":10}},"
                + "{\"path\":\"vouchers/verify\",\"body\":{\"type\":\"sale_order\",\"action\":\"verify\",\"id\":{\"$ref\":\"d1.id\"}}},"
                + "{\"path\":\"vouchers/generate\",\"body\":{\"type\":\"dispatch\",\"id\":{\"$ref\":\"d1.id\"},\"lines\":[{\"source_line_id\":{\"$ref\":\"d1.id\"},\"quantity\":1}]}}"
                + "]";
            AuditDraft draft = new AuditDraft();
            draft.Path = ComposeReq.Path;
            draft.Auth = AuthCheck.Passed;
            WorkItem item = Requests.ForPath(cfg, ComposeReq.Path, BuildBytes("801", steps), draft);
            string[] keys = DocLocks.KeysOf(item);
            ComposeSelfTest.ExpectAll("valid parse",
                item != null,
                item.Action == ComposeReq.AuditOp,
                draft.Op == ComposeReq.AuditOp,
                WorkRun.DraftOf(item).Auth == AuthCheck.Passed,
                item.Compose != null && item.Compose.Steps.Count == 3,
                item.Compose.Steps[0].Item != null,
                item.Compose.Steps[1].HasRefs && item.Compose.Steps[1].Item == null,
                HasKey(keys, "sale_order:10"),
                HasKey(keys, "new:dispatch"),
                HasKey(keys, WriteGate.Key),
                IdemMark.AtomicRoute(item),
                IdemFlow.StateOf(503, ComposeRun.TimeCapCode) == null);
        }

        // 按行销售出库（蓝字、红字）生单后用 $ref 审核：解析通过，来源单据和新增键都在并集锁里。
        static void CheckSaleOutLines(string source, string sourceKey)
        {
            WorkItem item = ParseJson(Cfg(false), "\"steps\":["
                + "{\"path\":\"vouchers/generate\",\"as\":\"rd\",\"body\":{\"type\":\"sale_out\",\"id\":1" + source
                + ",\"lines\":[{\"source_line_id\":1,\"quantity\":1}]}},"
                + "{\"path\":\"vouchers/verify\",\"body\":{\"type\":\"sale_out\",\"action\":\"verify\",\"id\":{\"$ref\":\"rd.id\"}}}]");
            string[] keys = DocLocks.KeysOf(item);
            ComposeSelfTest.ExpectAll("sale_out lines + verify " + sourceKey,
                item.Compose.Steps.Count == 2, HasKey(keys, "new:sale_out"), HasKey(keys, sourceKey));
        }

        static void CheckGatesAnd()
        {
            WritePolicy.ResetForTest();
            try
            {
                // 只放行 sale_order delete，不放行 sale_order verify：第 2 步必须拦下整笔组合请求。
                WritePolicy.Apply(
                    "{\"version\":1,\"unlisted\":\"deny\",\"accounts\":{\"801\":{\"allow\":[{\"type\":\"sale_order\",\"ops\":[\"delete\"]}]}}}",
                    DateTime.UtcNow);
                BridgeConfig cfg = Cfg(false);
                BridgeException ex = CatchParse(cfg, "801",
                    "\"steps\":[{\"path\":\"vouchers/delete\",\"body\":{\"type\":\"sale_order\",\"id\":1}},"
                    + "{\"path\":\"vouchers/verify\",\"body\":{\"type\":\"sale_order\",\"id\":2,\"action\":\"verify\"}}]");
                ComposeSelfTest.ExpectAll("policy AND refuses step 1",
                    ex != null, ex.Status == 403, ex.Code == "write_not_allowed",
                    ex.ComposeStep.HasValue && ex.ComposeStep.Value == 1,
                    ex.ComposePath == "vouchers/verify");
                ExpectAudit("policy refusal audited", cfg,
                    "\"steps\":[{\"path\":\"vouchers/delete\",\"body\":{\"type\":\"sale_order\",\"id\":1}},"
                    + "{\"path\":\"vouchers/verify\",\"body\":{\"type\":\"sale_order\",\"id\":2,\"action\":\"verify\"}}]",
                    "write_not_allowed", "");
            }
            finally
            {
                WritePolicy.ResetForTest();
            }
            CheckReadOnlyAnd();
        }

        static void CheckReadOnlyAnd()
        {
            BridgeConfig cfg = Cfg(false);
            cfg.ReadOnlyAccounts = new string[] { "801" };
            ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
            rule.Accounts = new string[] { "801" };
            rule.Operators = new string[] { "op001" };
            rule.Type = ReadOnlyOldForms.Vouchers;
            rule.Op = "verify";
            rule.Voucher = "sale_order";
            cfg.ReadOnlyExceptions = new ReadOnlyExceptionRule[] { rule };
            // 仅步 0 命中例外、步 1 未命中 → 整笔 403 account_read_only。
            BridgeException ex = CatchParse(cfg, "801",
                "\"steps\":[{\"path\":\"vouchers/verify\",\"body\":{\"type\":\"sale_order\",\"id\":1,\"action\":\"verify\"}},"
                + "{\"path\":\"vouchers/delete\",\"body\":{\"type\":\"sale_order\",\"id\":2}}]");
            ComposeSelfTest.ExpectAll("readonly AND refuses step 1",
                ex != null, ex.Status == 403, ex.Code == ReadOnlyGate.Code,
                ex.ComposeStep.HasValue && ex.ComposeStep.Value == 1);
            ExpectAudit("readonly refusal audited", cfg,
                "\"steps\":[{\"path\":\"vouchers/verify\",\"body\":{\"type\":\"sale_order\",\"id\":1,\"action\":\"verify\"}},"
                + "{\"path\":\"vouchers/delete\",\"body\":{\"type\":\"sale_order\",\"id\":2}}]",
                ReadOnlyGate.Code, "");
            // 两步都命中例外 → 放行且 PostGate 通过。
            AuditDraft draft = new AuditDraft();
            draft.Path = ComposeReq.Path;
            WorkItem ok = Requests.ForPath(cfg, ComposeReq.Path, BuildBytes("801",
                "\"steps\":[{\"path\":\"vouchers/verify\",\"body\":{\"type\":\"sale_order\",\"id\":1,\"action\":\"verify\"}},"
                + "{\"path\":\"vouchers/verify\",\"body\":{\"type\":\"sale_order\",\"id\":2,\"action\":\"unverify\"}}]"), draft);
            WriteClassGate.Post(ok);
            ComposeSelfTest.ExpectAll("readonly AND allows both", ok != null, ok.Policy == ReadOnlyGate.ExceptionCode);
            CheckQueuedRefusal(ok);
        }

        // 排队期间冻结生效：任务上记被拒步骤的判定。
        static void CheckQueuedRefusal(WorkItem admitted)
        {
            WritePolicy.Apply("{\"version\":1,\"unlisted\":\"allow\",\"freeze\":{\"global\":true}}", DateTime.UtcNow);
            try
            {
                ExpectCode("queued freeze", 503, "write_frozen", delegate { WriteClassGate.Post(admitted); });
                ComposeSelfTest.ExpectAll("queued refusal audited",
                    admitted.Policy == "write_frozen", admitted.ReadOnlyMatch == "operator");
            }
            finally
            {
                WritePolicy.ResetForTest();
            }
        }

        static void CheckQuotaSteps()
        {
            WriteQuota.ResetForTest();
            DateTime now = new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Local);
            WriteQuota.Now = delegate { return now; };
            WriteQuota.Active = delegate { return true; };
            WriteQuota.Limits = delegate(string acc) { return new int[] { 5, 5 }; };
            WorkItem three = ComposeItem(3);
            WriteQuota.Require(three);
            three.Result = ApiResult.Ok(new Dictionary<string, object>());
            WriteQuota.Settle(three);
            ComposeSelfTest.Expect("quota counts 3", WriteQuota.DayCount("801") == 3);
            // 余下 2 次，再来一个 3 步组合 → 429 write_quota。
            ExpectCode("quota refuses 3 when 2 left", 429, WriteQuota.Code, delegate { WriteQuota.Require(ComposeItem(3)); });
            // 单步写入仍占 1 次（非组合路径不变）。
            WorkItem single = new WorkItem();
            single.Acc = "801";
            single.Path = "/u8co/v1/vouchers/delete";
            WriteQuota.Require(single);
            single.Result = ApiResult.Ok(new Dictionary<string, object>());
            WriteQuota.Settle(single);
            ComposeSelfTest.Expect("quota single counts 1", WriteQuota.DayCount("801") == 4);
        }

        static void CheckErrorShapeAndTestSteps()
        {
            // 非组合错误不带 step / path / rolled_back。
            ApiResult plain = ApiResult.From(new BridgeException(409, "u8_rejected", "单路由拒绝"));
            ComposeSelfTest.ExpectAll("plain error unchanged",
                !plain.Body.ContainsKey("step"), !plain.Body.ContainsKey("path"), !plain.Body.ContainsKey("rolled_back"));
            // 组合错误带 step / path / rolled_back。
            ApiResult cmp = ApiResult.From(new BridgeException(409, "u8_rejected", "失败").WithCompose(2, "vouchers/verify", true));
            ComposeSelfTest.ExpectAll("compose error fields",
                (int)cmp.Body["step"] == 2, (string)cmp.Body["path"] == "vouchers/verify", (bool)cmp.Body["rolled_back"]);
            // compose/fail 在测试账套上抛 409 compose_test_fail。
            WorkContext ctx = new WorkContext();
            ctx.Config = Cfg(true);
            ctx.Item = new WorkItem();
            ctx.Item.Config = ctx.Config;
            ctx.Item.Acc = "801";
            ExpectCode("compose/fail throws 409", 409, ComposeTestSteps.FailCode,
                delegate { ComposeTestSteps.Run(ctx, ComposeTestSteps.FailShort); });
        }

        static WorkItem ComposeItem(int steps)
        {
            WorkItem item = new WorkItem();
            item.Acc = "801";
            item.Path = ComposeReq.Path;
            item.Compose = new ComposePlan();
            for (int i = 0; i < steps; i++)
            {
                item.Compose.Steps.Add(new ComposeStep());
            }
            return item;
        }

        static WorkItem ParseJson(BridgeConfig cfg, string extra)
        {
            AuditDraft draft = new AuditDraft();
            draft.Path = ComposeReq.Path;
            return Requests.ForPath(cfg, ComposeReq.Path, BuildBytes("801", extra), draft);
        }

        static BridgeException CatchParse(BridgeConfig cfg, string acc, string extra)
        {
            AuditDraft draft = new AuditDraft();
            draft.Path = ComposeReq.Path;
            try
            {
                Requests.ForPath(cfg, ComposeReq.Path, BuildBytes(acc, extra), draft);
                return null;
            }
            catch (BridgeException ex)
            {
                return ex;
            }
        }

        static void ExpectAudit(string name, BridgeConfig cfg, string extra, string policy, string match)
        {
            AuditDraft draft = new AuditDraft();
            draft.Path = ComposeReq.Path;
            ExpectCode(name, 403, policy, delegate { Requests.ForPath(cfg, ComposeReq.Path, BuildBytes("801", extra), draft); });
            ComposeSelfTest.ExpectAll(name, draft.Policy == policy, (draft.ReadOnlyMatch ?? "") == match);
        }

        static byte[] BuildBytes(string acc, string extra)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"acc\":\"").Append(acc).Append("\",\"year\":\"2026\",\"operator\":\"op001\",\"date\":\"2026-12-14\"");
            sb.Append(",\"password_enc\":\"").Append(SelfTest.PasswordEnc).Append("\"");
            if (!string.IsNullOrEmpty(extra) && extra != "{}")
            {
                sb.Append(",").Append(extra);
            }
            sb.Append("}");
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        static BridgeConfig Cfg(bool testEnabled)
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.EncKey = Crypto.EncKey(Crypto.ParseHexLower(SelfTest.SecretHex));
            cfg.AllowedAccounts = new string[] { "801", "802" };
            cfg.TestAccounts = new string[] { "801" };
            cfg.EnableReplicatedWrites = testEnabled;
            return cfg;
        }

        static bool HasKey(string[] keys, string key)
        {
            return keys != null && Array.IndexOf(keys, key) >= 0;
        }

        static void ExpectCode(string name, int status, string code, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                ComposeSelfTest.Expect(name, ex.Status == status && ex.Code == code);
                return;
            }
            throw new InvalidOperationException("expected " + status + " " + code + ": " + name);
        }
    }
}
