using System;
using System.Collections.Generic;
using System.Threading;

namespace U8Co
{
    // --selftest 的组合写入修复项（C1F 第二部分）：放弃任务审计、P1-4 按步切子系统登录、P2-1 ScrubEx、
    // P2-3 完好事务步骤 504 回滚释键、P2-4 长时步骤拒绝、P2-5 预演模式检查、P2-6 哨兵推导 DocLocks、
    // P2-7 同卡片二次自动编号拒绝、P3-1..P3-7 与 [field=value] 选择器。
    internal static class ComposeSelfTestFixMore
    {
        public static void Run()
        {
            CheckAbandonedAudit();
            CheckPerStepSubLogin();
            CheckP2ScrubEx();
            CheckP2IntactStep504();
            CheckP2LongWaitAndStBillNo();
            CheckP2DryModeAndSentinelLocks();
            CheckP3CreatedAndQuotaAndSecrets();
            CheckP3TouchedAndDryPhaseGuard();
            CheckRefSelectors();
        }

        // 放弃的组合任务（HTTP 75s 超时关闭 Done）：STA 结束时 WorkRun 仍写恰好一条含 op=compose、outcome 与 steps 的审计行。
        static void CheckAbandonedAudit()
        {
            string dir = ComposeSelfTestFix.TempDir("abandoned");
            try
            {
                BridgeConfig cfg = ComposeSelfTestFix.TestCfg(false);
                cfg.AuditLog = dir;
                WorkItem item = new WorkItem();
                item.Config = cfg;
                item.Acc = "801";
                item.Year = "2026";
                item.Operator = "op001";
                item.Date = "2026-12-14";
                item.Path = ComposeReq.Path;
                item.Route = ComposeReq.Path;
                item.Action = ComposeReq.AuditOp;
                item.Started = DateTime.UtcNow;
                item.DeadlineUtcTicks = DateTime.UtcNow.AddMinutes(5).Ticks;
                item.Compose = ComposeSelfTestFix.OneStepPlan("vouchers/delete", "sale_order", 1);
                item.Done = new ManualResetEvent(false);
                WorkRun.Run(item, delegate(WorkItem w)
                {
                    AuditDraft httpDraft = new AuditDraft();
                    BridgeException waitErr = HttpServer.WaitError(w, httpDraft);
                    ComposeSelfTest.Expect("abandoned wait 504", waitErr.Status == 504 && httpDraft.Audited);
                    w.Done.Close();
                    w.ComposeAuditSteps = new List<object> { ComposeSelfTest.Map("path", "vouchers/delete") };
                    return ApiResult.Ok(ComposeSelfTest.Map("ok", true));
                }, Watchdog.SelfTestSlot);
                string[] lines = ComposeSelfTestFix.ReadAuditLines(dir);
                ComposeSelfTest.ExpectAll("abandoned writes one audit line",
                    lines.Length == 1,
                    lines[0].IndexOf("\"op\":\"compose\"", StringComparison.Ordinal) >= 0,
                    lines[0].IndexOf("\"outcome\":\"ok\"", StringComparison.Ordinal) >= 0,
                    lines[0].IndexOf("\"steps\":[", StringComparison.Ordinal) >= 0);
            }
            finally
            {
                ComposeSelfTestFix.CleanDir(dir);
            }
        }

        // P1-4：跨子系统步骤（SA → PU）按步切换 U8 登录，执行后恢复原会话，同一连接不变。
        static void CheckPerStepSubLogin()
        {
            int tc = 1;
            List<string> openedSubs = new List<string>();
            U8Session saSess = new U8Session();
            U8Session puSess = new U8Session();
            List<U8Session> seenSess = new List<U8Session>();
            LoginCache.Opener = delegate(WorkItem it, string sub)
            {
                openedSubs.Add(sub);
                return puSess;
            };
            ComposeSelfTestFix.SetupTranHooks(delegate { return tc; }, delegate { return "tx-sub"; },
                delegate(object c, string op) { if (op == "rollback") tc = 0; });
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                seenSess.Add(c.Session);
                return ApiResult.Ok(ComposeSelfTest.Map("ok", true));
            };
            try
            {
                WorkContext ctx = ComposeSelfTestFix.FakeCtx(
                    ComposeSelfTestFix.TwoStepPlan("vouchers/delete", "sale_order", 1, "vouchers/delete", "purchase_order", 2));
                ctx.Session = saSess;
                ApiResult res = ComposeRun.Run(ctx);
                ComposeSelfTest.ExpectAll("p1-4 per-step sub swap",
                    res != null && res.Status == 200,
                    openedSubs.Count == 1 && openedSubs[0] == "PU",
                    seenSess.Count == 2,
                    object.ReferenceEquals(seenSess[0], saSess),
                    object.ReferenceEquals(seenSess[1], puSess),
                    object.ReferenceEquals(ctx.Session, saSess),
                    (ctx.Item.Detail ?? "").IndexOf("login_sub=PU", StringComparison.Ordinal) >= 0);
            }
            finally
            {
                ComposeSelfTestFix.ResetAll();
            }
        }

        // P2-1：ScrubEx 仅对组合错误保留 Detail 且擦除其中的 token；非组合错误仍丢弃 Detail。
        static void CheckP2ScrubEx()
        {
            string tok = "TOK_SECRET_99";
            Dictionary<string, object> d1 = ComposeSelfTest.Map("k", "val " + tok);
            BridgeException plain = new BridgeException(409, "u8_rejected", "msg " + tok).WithDetail(d1);
            BridgeException s1 = WorkContext.ScrubExWithToken(plain, tok) as BridgeException;
            ComposeSelfTest.ExpectAll("p2-1 non-compose drops detail",
                s1 != null, s1.Message == "msg ***", s1.Detail == null);

            Dictionary<string, object> d2 = ComposeSelfTest.Map("k", "val " + tok);
            BridgeException cmp = new BridgeException(409, "u8_rejected", "msg " + tok)
                .WithDetail(d2).WithCompose(1, "vouchers/verify", true);
            BridgeException s2 = WorkContext.ScrubExWithToken(cmp, tok) as BridgeException;
            ComposeSelfTest.ExpectAll("p2-1 compose keeps scrubbed detail",
                s2 != null, s2.Message == "msg ***", s2.Detail != null,
                (string)s2.Detail["k"] == "val ***",
                s2.ComposeStep.HasValue && s2.ComposeStep.Value == 1,
                s2.RolledBack.HasValue && s2.RolledBack.Value);
        }

        // P2-3：步骤报 504 但外层事务仍完好 → 显式回滚、返回步骤错误带 rolled_back:true、幂等键与配额均释放。
        static void CheckP2IntactStep504()
        {
            int tc = 1;
            int rollbacks = 0;
            ComposeSelfTestFix.SetupTranHooks(delegate { return tc; }, delegate { return "tx-504"; },
                delegate(object c, string op) { if (op == "rollback") { rollbacks++; tc = 0; } });
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                throw CommitReadback.Mismatch("审核后审核人为空");
            };
            try
            {
                WorkContext ctx = ComposeSelfTestFix.FakeCtx(
                    ComposeSelfTestFix.OneStepPlan("vouchers/verify", "sale_order", 10));
                BridgeException ex = ComposeSelfTestFix.CatchRun(ctx);
                ApiResult res = ApiResult.From(ex);
                ComposeSelfTest.ExpectAll("p2-3 intact step 504 rolled back",
                    ex != null, ex.Status == 504, ex.Code == "outcome_unknown",
                    ex.RolledBack.HasValue && ex.RolledBack.Value,
                    rollbacks == 1, tc == 0,
                    res.RolledBack,
                    IdemFlow.StateOf(504, "outcome_unknown", true) == null,
                    !WriteQuota.Committed(res));
            }
            finally
            {
                ComposeSelfTestFix.ResetAll();
            }
        }

        // P2-4（WaitMs > HttpWaitMs）与 P2-7（同卡片库存二次自动编号新增拒绝，不同卡片放行）。
        static void CheckP2LongWaitAndStBillNo()
        {
            BridgeConfig cfg = ComposeSelfTestFix.TestCfg(true);
            BridgeException iaPost = ComposeSelfTestFix.CatchParse(cfg,
                "\"steps\":[{\"path\":\"ia/post\",\"body\":{\"action\":\"post\",\"fiscal_year\":2026,\"period\":12}}]");
            ComposeSelfTest.ExpectAll("p2-4/p3-4 ia/post excluded",
                iaPost != null, iaPost.Status == 400, iaPost.Code == ComposeRegistry.NotComposableCode,
                iaPost.Message.IndexOf("长时操作", StringComparison.Ordinal) >= 0);

            BridgeException openIa = ComposeSelfTestFix.CatchParse(cfg,
                "\"steps\":[{\"path\":\"openings/post\",\"body\":{\"module\":\"ia\",\"action\":\"post\"}}]");
            ComposeSelfTest.ExpectAll("p2-4 openings/post ia refused",
                openIa != null, openIa.Status == 400, openIa.Code == ComposeRegistry.NotComposableCode,
                openIa.Message == ComposeGuard.LongWaitMsg);

            BridgeException openPu = ComposeSelfTestFix.CatchParse(cfg,
                "\"steps\":[{\"path\":\"openings/post\",\"body\":{\"module\":\"pu\",\"action\":\"post\"}}]");
            ComposeSelfTest.Expect("p2-4 openings/post pu allowed", openPu == null);

            string createIn = "{\"path\":\"vouchers/create\",\"body\":{\"type\":\"other_in\",\"head\":{\"cWhCode\":\"01\",\"dDate\":\"2026-12-14\"},\"lines\":[{\"cInvCode\":\"A\",\"iQuantity\":1}]}}";
            string createOut = "{\"path\":\"vouchers/create\",\"body\":{\"type\":\"other_out\",\"head\":{\"cWhCode\":\"01\",\"dDate\":\"2026-12-14\"},\"lines\":[{\"cInvCode\":\"A\",\"iQuantity\":1}]}}";
            BridgeException dupCard = ComposeSelfTestFix.CatchParse(cfg, "\"steps\":[" + createIn + "," + createIn + "]");
            ComposeSelfTest.ExpectAll("p2-7 dup st card refused",
                dupCard != null, dupCard.Status == 400, dupCard.Code == ComposeRegistry.NotComposableCode,
                dupCard.ComposeStep.HasValue && dupCard.ComposeStep.Value == 1);

            BridgeException diffCard = ComposeSelfTestFix.CatchParse(cfg, "\"steps\":[" + createIn + "," + createOut + "]");
            ComposeSelfTest.Expect("p2-7 diff st cards allowed", diffCard == null);
        }

        // P2-5（预演模式受控集）与 P2-6（哨兵推导 DocLocks 静态键，不含哨兵键）。
        static void CheckP2DryModeAndSentinelLocks()
        {
            ComposeSelfTest.ExpectAll("p2-5 dry allowed",
                ComposeRegistry.DryRunAllowed("vouchers/create", "sale_order", "create", ""),
                ComposeRegistry.DryRunAllowed("vouchers/head_fix", "dispatch", "head_fix", ""),
                ComposeRegistry.DryRunAllowed("vouchers/so_defines", "sale_order", "so_defines", ""),
                ComposeRegistry.DryRunAllowed("vouchers/tax_fix", "sale_invoice", "tax_fix", ""),
                !ComposeRegistry.DryRunAllowed("gl/vouchers/create", "", "", ""),
                !ComposeRegistry.DryRunAllowed("arap/writeoff/auto", "", "", ""));

            Dictionary<string, object> verifyAr = ComposeSelfTest.Map("type", "ar_receipt");
            verifyAr["action"] = "verify";
            verifyAr["id"] = ComposeSelfTest.RefObj("r.id");
            string[] arKeys = ComposeLocks.StaticKeysFor("/u8co/v1/vouchers/verify", verifyAr, "2026-12-14", false);
            ComposeSelfTest.ExpectAll("p2-6 ar_receipt verify static locks",
                Has(arKeys, "note:AR"), Has(arKeys, "arap:writeoff:AR"), arKeys.Length == 2);

            Dictionary<string, object> unwo = ComposeSelfTest.Map("flag", "AR");
            unwo["cancel_no"] = ComposeSelfTest.RefObj("w.cancel_no");
            string[] unwoKeys = ComposeLocks.StaticKeysFor(Requests.WriteoffCancelPath, unwo, "2026-12-14", false);
            ComposeSelfTest.ExpectAll("p2-6 writeoff cancel static locks",
                Has(unwoKeys, "arap:writeoff:AR"), unwoKeys.Length == 1);

            Dictionary<string, object> arcUpd = ComposeSelfTest.Map("archive", "project");
            arcUpd["code"] = ComposeSelfTest.RefObj("p.code");
            string[] arcKeys = ComposeLocks.StaticKeysFor(Requests.ArcRoot + "update", arcUpd, "2026-12-14", false);
            ComposeSelfTest.ExpectAll("p2-6 archive static locks",
                Has(arcKeys, "arc:write"), arcKeys.Length == 1);

            Dictionary<string, object> joint = ComposeSelfTest.Map("type", "sale_out");
            joint["id"] = ComposeSelfTest.RefObj("o.id");
            joint["dispatch"] = ComposeSelfTest.Map("id", 20);
            string[] jointKeys = ComposeLocks.StaticKeysFor("/u8co/v1/vouchers/update", joint, "2026-12-14", false);
            ComposeSelfTest.ExpectAll("p2-6 sale_out joint static locks",
                Has(jointKeys, "new:sale_out"), Has(jointKeys, "dispatch:20"), jointKeys.Length == 2);
        }

        // P3-1（RecordCreated 只登记新建/新号）、P3-2（N > perMinute 明确拒绝）、P3-3（清理步骤口令）与 P3-4（合并 Detail）。
        static void CheckP3CreatedAndQuotaAndSecrets()
        {
            HashSet<string> created = new HashSet<string>(StringComparer.Ordinal);
            WorkItem openVerify = StepItem(OpeningsArapReq.Path, ComposeSelfTest.Map("action", "verify"));
            openVerify.Body["side"] = "ar";
            ComposeLocks.RecordCreated(openVerify, ComposeSelfTest.Map("id", 9), created);
            WorkItem unwo = StepItem(Requests.WriteoffCancelPath, ComposeSelfTest.Map("flag", "AR"));
            ComposeLocks.RecordCreated(unwo, ComposeSelfTest.Map("cancel_no", "HXAR0001"), created);
            ComposeSelfTest.Expect("p3-1 non-create not recorded", created.Count == 0);

            WorkItem openCreate = StepItem(OpeningsArapReq.Path, ComposeSelfTest.Map("action", "create"));
            openCreate.Body["side"] = "ar";
            ComposeLocks.RecordCreated(openCreate, ComposeSelfTest.Map("id", 9), created);
            WorkItem wo = StepItem(Requests.WriteoffPath, ComposeSelfTest.Map("flag", "AR"));
            ComposeLocks.RecordCreated(wo, ComposeSelfTest.Map("cancel_no", "HXAR0002"), created);
            ComposeSelfTest.ExpectAll("p3-1 create recorded",
                created.Contains("ar_bill:9"), created.Contains("arap:proc:HXAR0002"));

            CheckP3QuotaImpossible();
            CheckP3SecretsAndDetail();
        }

        static void CheckP3QuotaImpossible()
        {
            WriteQuota.ResetForTest();
            WriteQuota.Now = delegate { return new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Local); };
            WriteQuota.Active = delegate { return true; };
            WriteQuota.Limits = delegate(string acc) { return new int[] { 2, 100 }; };
            try
            {
                WorkItem three = new WorkItem();
                three.Acc = "801";
                three.Path = ComposeReq.Path;
                three.Compose = new ComposePlan();
                three.Compose.Steps.Add(new ComposeStep());
                three.Compose.Steps.Add(new ComposeStep());
                three.Compose.Steps.Add(new ComposeStep());
                BridgeException ex = null;
                try
                {
                    WriteQuota.Require(three);
                }
                catch (BridgeException caught)
                {
                    ex = caught;
                }
                ComposeSelfTest.ExpectAll("p3-2/p3-7 N>perMinute non-retryable 400",
                    ex != null, ex.Status == 400, ex.Code == "bad_request",
                    ex.Message.IndexOf("超过账套每分钟写入限额", StringComparison.Ordinal) >= 0);
            }
            finally
            {
                WriteQuota.ResetForTest();
                WriteQuota.Now = null;
                WriteQuota.Active = null;
                WriteQuota.Limits = null;
            }
        }

        static void CheckP3SecretsAndDetail()
        {
            int tc = 1;
            ComposeSelfTestFix.SetupTranHooks(delegate { return tc; }, delegate { return "tx-p3"; },
                delegate(object c, string op) { if (op == "rollback") tc = 0; });
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                CoRows.Note(c.Item, "step_note_ok");
                return ApiResult.Ok(ComposeSelfTest.Map("ok", true));
            };
            try
            {
                ComposePlan plan = ComposeSelfTestFix.OneStepPlan("vouchers/delete", "sale_order", 1);
                WorkContext ctx = ComposeSelfTestFix.FakeCtx(plan);
                ComposeRun.Run(ctx);
                ComposeSelfTest.ExpectAll("p3-3 password cleared & p3-4 detail merged",
                    plan.Steps[0].Item.Password == null,
                    (ctx.Item.Detail ?? "").IndexOf("step_note_ok", StringComparison.Ordinal) >= 0);
            }
            finally
            {
                ComposeSelfTestFix.ResetAll();
            }
        }

        // P3-5（步骤调 IdemMark.Touched 作废组合并留键）与 P3-7（非提交阶段 DryRunDone 不放过）。
        static void CheckP3TouchedAndDryPhaseGuard()
        {
            IdemFakeLedger fake = ComposeSelfTestFix.UseFakeLedger("p3-touch", 1);
            int tc = 1;
            ComposeSelfTestFix.SetupTranHooks(delegate { return tc; }, delegate { return "tx-t"; },
                delegate(object c, string op) { if (op == "rollback") tc = 0; });
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                IdemMark.Touched();
                return ApiResult.Ok(ComposeSelfTest.Map("ok", true));
            };
            try
            {
                WorkContext ctx = ComposeSelfTestFix.FakeCtx(
                    ComposeSelfTestFix.OneStepPlan("vouchers/delete", "sale_order", 1));
                IdemMark.Start(ComposeRun.TestConnHook, IdemMarkSelfTest.Item("p3-touch", "sale_order", "create"));
                BridgeException ex = ComposeSelfTestFix.CatchRun(ctx);
                ComposeSelfTest.ExpectAll("p3-5 touched dooms composite",
                    ex != null, ex.Status == 504, ex.Code == "outcome_unknown",
                    !ex.RolledBack.HasValue,
                    (ctx.Item.Detail ?? "").IndexOf("self-commit inside composite", StringComparison.Ordinal) >= 0,
                    fake.StateOf("p3-touch") == IdemMark.ClaimedState);
            }
            finally
            {
                ComposeSelfTestFix.ResetAll();
            }

            tc = 1;
            ComposeSelfTestFix.SetupTranHooks(delegate { return tc; }, delegate { return "tx-dry"; },
                delegate(object c, string op) { if (op == "rollback") tc = 0; });
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                throw new DryRunDone("validate", new Dictionary<string, object>());
            };
            try
            {
                WorkContext ctx = ComposeSelfTestFix.FakeCtx(
                    ComposeSelfTestFix.OneStepPlan("vouchers/delete", "sale_order", 1));
                BridgeException ex = ComposeSelfTestFix.CatchRun(ctx);
                ComposeSelfTest.ExpectAll("p3-7 unexpected DryRunDone caught",
                    ex != null, ex.Status == 500, ex.RolledBack.HasValue && ex.RolledBack.Value, tc == 0);
            }
            finally
            {
                ComposeSelfTestFix.ResetAll();
            }
        }

        // DESIGN §9：$ref 选择器 [field=value]（纯数字、带引号、含特殊字符、首个命中、无匹配/非数组/语法错 400）。
        static void CheckRefSelectors()
        {
            Dictionary<string, object> l0 = ComposeSelfTest.Map("source_line_id", 101);
            l0["line_id"] = 501;
            l0["code"] = "INV-01";
            l0["flag"] = true;
            Dictionary<string, object> l1 = ComposeSelfTest.Map("source_line_id", 101);
            l1["line_id"] = 502;
            l1["code"] = "a.b]\"c";
            Dictionary<string, object> l2 = ComposeSelfTest.Map("source_line_id", "202");
            l2["line_id"] = 503;
            l2["nested"] = ComposeSelfTest.Map("x", 1);
            Dictionary<string, object> so = new Dictionary<string, object>();
            so["lines"] = new object[] { l0, l1, l2 };
            so["scalar"] = 1;
            Dictionary<string, Dictionary<string, object>> results =
                new Dictionary<string, Dictionary<string, object>>();
            results["so"] = so;
            HashSet<string> earlier = new HashSet<string>(StringComparer.Ordinal);
            earlier.Add("so");

            Dictionary<string, object> body = new Dictionary<string, object>();
            body["first"] = ComposeSelfTest.RefObj("so.lines[source_line_id=101].line_id");
            body["strNum"] = ComposeSelfTest.RefObj("so.lines[source_line_id=202].line_id");
            body["quoted"] = ComposeSelfTest.RefObj("so.lines[code=\"INV-01\"].line_id");
            body["special"] = ComposeSelfTest.RefObj("so.lines[code=\"a.b]\\\"c\"].line_id");
            body["boolVal"] = ComposeSelfTest.RefObj("so.lines[flag=\"true\"].line_id");
            ComposeSelfTest.Expect("selector inspect ok", ComposeRef.InspectBody(body, earlier));
            Dictionary<string, object> resolved = ComposeRef.ResolveBody(body, results);
            ComposeSelfTest.ExpectAll("selector resolve values",
                (int)resolved["first"] == 501,
                (int)resolved["strNum"] == 503,
                (int)resolved["quoted"] == 501,
                (int)resolved["special"] == 502,
                (int)resolved["boolVal"] == 501);

            ExpectRef400("selector no match", delegate { ComposeRef.Lookup("so.lines[source_line_id=999].line_id", results); });
            ExpectRef400("selector non-array", delegate { ComposeRef.Lookup("so.scalar[id=1].x", results); });
            ExpectRef400("selector non-scalar field", delegate { ComposeRef.Lookup("so.lines[nested=\"1\"].line_id", results); });
            ExpectRef400("selector bare word", delegate { ComposeRef.InspectBody(ComposeSelfTest.Map("x", ComposeSelfTest.RefObj("so.lines[code=abc].id")), earlier); });
            ExpectRef400("selector empty field", delegate { ComposeRef.InspectBody(ComposeSelfTest.Map("x", ComposeSelfTest.RefObj("so.lines[=1].id")), earlier); });
            ExpectRef400("selector empty val", delegate { ComposeRef.InspectBody(ComposeSelfTest.Map("x", ComposeSelfTest.RefObj("so.lines[id=].id")), earlier); });
            ExpectRef400("selector unclosed quote", delegate { ComposeRef.InspectBody(ComposeSelfTest.Map("x", ComposeSelfTest.RefObj("so.lines[code=\"abc].id")), earlier); });
            ExpectRef400("forbidden ids[].type", delegate
            {
                object[] ids = new object[] { ComposeSelfTest.Map("type", ComposeSelfTest.RefObj("so.scalar")) };
                ComposeRef.InspectBody(ComposeSelfTest.Map("ids", ids), earlier);
            });
        }

        static WorkItem StepItem(string path, Dictionary<string, object> body)
        {
            WorkItem item = new WorkItem();
            item.Path = path;
            item.Route = path;
            item.Body = body;
            return item;
        }

        static bool Has(string[] keys, string key)
        {
            return keys != null && Array.IndexOf(keys, key) >= 0;
        }

        static void ExpectRef400(string name, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                ComposeSelfTest.Expect(name, ex.Status == 400 && ex.Code == ComposeRef.Code);
                return;
            }
            throw new InvalidOperationException("expected compose_ref: " + name);
        }
    }
}
