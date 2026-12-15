using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的组合写入第二轮修复项（C1G）：看门狗完整决策表、不可用审计与连接串去重、
    // 自杀自身 SPID 后的死连接收尾、P3-2 事务标识变化回滚后写 claimed、P3-3 @@TRANCOUNT>=2 失守、
    // P3-4 ia/post 与 ia/period_end 移入排除表、P3-9 哨兵交集静态锁键与 P3-10 切换子系统令牌擦除。
    internal static class ComposeSelfTestFixG
    {
        public static void Run()
        {
            CheckWatchDecisionTable();
            CheckWatchUnavailableAndConnStr();
            CheckWatchOwnSpidKillDeadConn();
            CheckLostPathRollbackBeforeClaim();
            CheckTranCountTwoLost();
            CheckIaExcludedInRegistry();
            CheckP3SentinelLocks();
            CheckSwappedLoginTokenScrub();
            ComposeSelfTestFixI.Run();
        }

        static void CheckWatchDecisionTable()
        {
            List<BlockedSession> rows = new List<BlockedSession>();
            rows.Add(ComposeSelfTestFix.Row(54, 50, 4000, 1234, "APP01"));

            WatchDecision shortStep = ComposeWatch.Decide(rows,
                ComposeSelfTestFix.WatchCheckOf(50, "APP01", 3000, false, true));
            ComposeSelfTest.Expect("c1g step elapsed <= threshold", shortStep.Targets.Count == 0 && !shortStep.KillSelf);

            WatchDecision busySpid = ComposeWatch.Decide(rows,
                ComposeSelfTestFix.WatchCheckOf(50, "APP01", 4000, false, false));
            ComposeSelfTest.Expect("c1g composite busy no action", busySpid.Targets.Count == 0 && !busySpid.KillSelf);

            WatchDecision otherHost = ComposeWatch.Decide(
                new List<BlockedSession> { ComposeSelfTestFix.Row(54, 50, 4000, 1234, "OFFICE-PC") },
                ComposeSelfTestFix.WatchCheckOf(50, "APP01", 4000, false, true));
            ComposeSelfTest.Expect("c1g other host not killed", otherHost.Targets.Count == 0 && !otherHost.KillSelf);

            WatchDecision solo = ComposeWatch.Decide(rows,
                ComposeSelfTestFix.WatchCheckOf(50, "APP01", 4000, false, true));
            ComposeSelfTest.ExpectAll("c1g solo kills blocked",
                !solo.KillSelf, solo.Targets.Count == 1, solo.Targets[0] == 54);

            WatchDecision busy = ComposeWatch.Decide(rows,
                ComposeSelfTestFix.WatchCheckOf(50, "APP01", 4000, true, true));
            ComposeSelfTest.ExpectAll("c1g concurrent kills own spid only",
                busy.KillSelf, busy.Targets.Count == 1, busy.Targets[0] == 50);

            ComposeWatch w = new ComposeWatch("", "801", ComposeSelfTestFix.SessionInfo(50, "APP01"), 1234, 3000);
            w.PollOnce(
                delegate { return rows; },
                delegate(int sid) { return false; },
                4000, false, true);
            ComposeSelfTest.Expect("c1g revalidation miss skips trigger", !w.Triggered && !w.KilledSelf);
        }

        static void CheckWatchUnavailableAndConnStr()
        {
            string dir = ComposeSelfTestFix.TempDir("watch-unavail");
            try
            {
                AuditEvent.SetDir(dir);
                WorkContext ctx = ComposeSelfTestFix.FakeCtx(ComposeSelfTestFix.OneStepPlan("vouchers/delete", "sale_order", 1));
                ComposeWatch w1 = ComposeWatch.Start(ctx, null, 3000);
                ComposeWatch w2 = ComposeWatch.Start(ctx, ComposeSelfTestFix.SessionInfo(50, "APP01"), 3000);
                ComposeWatch w3 = new ComposeWatch("", "801", ComposeSelfTestFix.SessionInfo(50, "APP01"), 1234, 3000);
                w3.DisableWithAudit(new InvalidOperationException("open failed"));
                w3.DisableWithAudit(new InvalidOperationException("second ignored"));
                string[] lines = ComposeSelfTestFix.ReadAuditLines(dir);
                ComposeSelfTest.ExpectAll("c1g unavailable audit lines",
                    w1 == null, w2 == null, lines.Length == 3,
                    lines[0].IndexOf(ComposeWatch.UnavailableEvent, StringComparison.Ordinal) >= 0,
                    lines[1].IndexOf("conn_string_unavailable", StringComparison.Ordinal) >= 0,
                    lines[2].IndexOf("InvalidOperationException", StringComparison.Ordinal) >= 0);
            }
            finally
            {
                AuditEvent.SetDir(null);
                ComposeSelfTestFix.CleanDir(dir);
            }
            string cs = ComposeWatch.ToSqlClientConnString(
                "Provider=SQLOLEDB;Data Source=127.0.0.1;Initial Catalog=UFDATA_801_2026;User ID=sa;Password=x");
            ComposeSelfTest.ExpectAll("c1g sqlclient connstr via GlPostSql",
                !string.IsNullOrEmpty(cs),
                cs.IndexOf("u8co-selfblock-watch", StringComparison.Ordinal) >= 0,
                cs.IndexOf("Pooling=False", StringComparison.OrdinalIgnoreCase) >= 0,
                ComposeWatch.ToSqlClientConnString("not valid;Data Source=") == null);
        }

        static void CheckWatchOwnSpidKillDeadConn()
        {
            bool dead = false;
            int sqlAfterDead = 0;
            ComposeWatch fakeWatch = new ComposeWatch("", "801", ComposeSelfTestFix.SessionInfo(50, "APP01"), 1234, 3000);
            ComposeSelfTestFix.SetupTranHooks(
                delegate { if (dead) { sqlAfterDead++; throw new InvalidOperationException("dead conn"); } return 1; },
                delegate { if (dead) { sqlAfterDead++; throw new InvalidOperationException("dead conn"); } return "tx-self"; },
                delegate(object c, string op) { if (dead) { sqlAfterDead++; throw new InvalidOperationException("dead conn"); } });
            ComposeRun.WatchFactoryHook = delegate(WorkContext c, ComposeSessionInfo info, int ms) { return fakeWatch; };
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                List<BlockedSession> rows = new List<BlockedSession> { ComposeSelfTestFix.Row(77, 50, 5000, 1234, "APP01") };
                fakeWatch.PollOnce(delegate { return rows; }, delegate(int sid) { return sid == 50; }, 5000, true, true);
                dead = true;
                throw new InvalidOperationException("transport error after kill");
            };
            try
            {
                WorkContext ctx = ComposeSelfTestFix.FakeCtx(ComposeSelfTestFix.OneStepPlan("vouchers/delete", "sale_order", 1));
                BridgeException ex = ComposeSelfTestFix.CatchRun(ctx);
                ApiResult res = ApiResult.From(ex);
                ComposeSelfTest.ExpectAll("c1g own spid kill dead conn",
                    fakeWatch.KilledSelf, sqlAfterDead == 0,
                    ex != null, ex.Status == 409, ex.Code == ComposeWatch.Code,
                    ex.RolledBack.HasValue && ex.RolledBack.Value,
                    !ctx.KeepLogin,
                    IdemFlow.StateOf(409, ComposeWatch.Code, true) == null,
                    !WriteQuota.Committed(res),
                    (ctx.Item.Detail ?? "").IndexOf("self_block_killed=self:50", StringComparison.Ordinal) >= 0);
            }
            finally
            {
                ComposeSelfTestFix.ResetAll();
            }
        }

        static void CheckLostPathRollbackBeforeClaim()
        {
            IdemFakeLedger fake = ComposeSelfTestFix.UseFakeLedger("p3-2-tid", 1);
            int tc = 1;
            int rollbacks = 0;
            string tid = "tx-100";
            ComposeSelfTestFix.SetupTranHooks(
                delegate { return tc; },
                delegate { return tid; },
                delegate(object c, string op) { if (op == "rollback") { rollbacks++; tc = 0; } });
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                tid = "tx-200";
                return ApiResult.Ok(ComposeSelfTest.Map("id", 10));
            };
            try
            {
                WorkContext ctx = ComposeSelfTestFix.FakeCtx(
                    ComposeSelfTestFix.TwoStepPlan("vouchers/delete", "sale_order", 1, "vouchers/delete", "sale_order", 2));
                IdemMark.Start(ComposeRun.TestConnHook, IdemMarkSelfTest.Item("p3-2-tid", "sale_order", "create"));
                BridgeException ex = ComposeSelfTestFix.CatchRun(ctx);
                ComposeSelfTest.ExpectAll("c1g p3-2 rollback stray tran then claim",
                    ex != null, ex.Status == 504, ex.Code == "outcome_unknown",
                    !ex.RolledBack.HasValue, rollbacks == 1, tc == 0,
                    fake.StateOf("p3-2-tid") == IdemMark.ClaimedState);
            }
            finally
            {
                ComposeSelfTestFix.ResetAll();
            }
        }

        static void CheckTranCountTwoLost()
        {
            IdemFakeLedger fake = ComposeSelfTestFix.UseFakeLedger("p3-3-tc2", 1);
            int tc = 1;
            int rollbacks = 0;
            int stepRuns = 0;
            ComposeSelfTestFix.SetupTranHooks(
                delegate { return tc; },
                delegate { return "tx-100"; },
                delegate(object c, string op) { if (op == "rollback") { rollbacks++; tc = 0; } });
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                stepRuns++;
                tc = 2;
                return ApiResult.Ok(ComposeSelfTest.Map("id", 10));
            };
            try
            {
                WorkContext ctx = ComposeSelfTestFix.FakeCtx(
                    ComposeSelfTestFix.TwoStepPlan("vouchers/delete", "sale_order", 1, "vouchers/delete", "sale_order", 2));
                IdemMark.Start(ComposeRun.TestConnHook, IdemMarkSelfTest.Item("p3-3-tc2", "sale_order", "create"));
                BridgeException ex = ComposeSelfTestFix.CatchRun(ctx);
                ComposeSelfTest.ExpectAll("c1g p3-3 tc>=2 lost",
                    ex != null, ex.Status == 504, ex.Code == "outcome_unknown",
                    !ex.RolledBack.HasValue, stepRuns == 1, rollbacks == 1, tc == 0,
                    fake.StateOf("p3-3-tc2") == IdemMark.ClaimedState);
            }
            finally
            {
                ComposeSelfTestFix.ResetAll();
            }
        }

        static void CheckIaExcludedInRegistry()
        {
            ComposeSelfTest.ExpectAll("c1g p3-4 ia excluded",
                !HasRoute(ComposeRegistry.AdmittedEntries(), "ia/post"),
                !HasRoute(ComposeRegistry.AdmittedEntries(), "ia/period_end"),
                HasRoute(ComposeRegistry.ExcludedEntries(), "ia/post"),
                HasRoute(ComposeRegistry.ExcludedEntries(), "ia/period_end"),
                ComposeRegistry.Check("ia/post", "ia", "post", new Dictionary<string, object>()) != null,
                ComposeRegistry.Check("ia/period_end", "ia", "close", new Dictionary<string, object>()) != null);
        }

        static void CheckP3SentinelLocks()
        {
            Dictionary<string, object> line1 = ComposeSelfTest.Map("source_line_id", 1);
            line1["quantity"] = 1;
            Dictionary<string, object> src1 = ComposeSelfTest.Map("id", 20);
            src1["lines"] = new object[] { line1 };
            Dictionary<string, object> line2 = ComposeSelfTest.Map("source_line_id", ComposeSelfTest.RefObj("d.lines[0].line_id"));
            line2["quantity"] = 1;
            Dictionary<string, object> src2 = ComposeSelfTest.Map("id", ComposeSelfTest.RefObj("d.id"));
            src2["lines"] = new object[] { line2 };
            Dictionary<string, object> gen = ComposeSelfTest.Map("type", "sale_invoice");
            gen["sources"] = new object[] { src1, src2 };
            string[] genKeys = ComposeLocks.StaticKeysFor("/u8co/v1/vouchers/generate", gen, "2026-12-14", false);
            ComposeSelfTest.ExpectAll("c1g p3-9 multi-source sale_invoice static locks",
                genKeys.Length == 2,
                Array.IndexOf(genKeys, "dispatch:20") >= 0,
                Array.IndexOf(genKeys, "new:sale_invoice") >= 0);

            Dictionary<string, object> gl = ComposeSelfTest.Map("period", ComposeSelfTest.RefObj("x.p"));
            gl["sign"] = "记";
            gl["no"] = 1;
            bool prevVia = GlStateConfig.ViaService;
            try
            {
                GlStateConfig.Load(ComposeSelfTest.Map(GlStateConfig.Key, false));
                string[] glSqlKeys = ComposeLocks.StaticKeysFor(Requests.GlRoot + "void", gl, "2026-12-14", false);
                ComposeSelfTest.Expect("c1g p3-9 dynamic period dropped (sql)", glSqlKeys.Length == 0);
                GlStateConfig.Load(ComposeSelfTest.Map(GlStateConfig.Key, true));
                string[] glSvcKeys = ComposeLocks.StaticKeysFor(Requests.GlRoot + "void", gl, "2026-12-14", false);
                ComposeSelfTest.ExpectAll("c1g p3-9 dynamic period dropped (svc)",
                    glSvcKeys.Length == 2,
                    Array.IndexOf(glSvcKeys, "period:gl") >= 0,
                    Array.IndexOf(glSvcKeys, "gl:post") >= 0);
            }
            finally
            {
                GlStateConfig.Load(ComposeSelfTest.Map(GlStateConfig.Key, prevVia));
            }
        }

        static void CheckSwappedLoginTokenScrub()
        {
            int tc = 1;
            U8Session saSess = new U8Session();
            U8Session puSess = new U8Session();
            puSess.SetTokenForTest("PU_SWAP_TOK_88");
            LoginCache.Opener = delegate(WorkItem it, string sub) { return puSess; };
            ComposeSelfTestFix.SetupTranHooks(delegate { return tc; }, delegate { return "tx-scrub"; },
                delegate(object c, string op) { if (op == "rollback") tc = 0; });
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                if (object.ReferenceEquals(c.Session, puSess))
                {
                    throw new BridgeException(409, "u8_rejected", "err PU_SWAP_TOK_88")
                        .WithDetail(ComposeSelfTest.Map("raw", "d PU_SWAP_TOK_88"));
                }
                return ApiResult.Ok(ComposeSelfTest.Map("ok", true));
            };
            try
            {
                WorkContext ctx = ComposeSelfTestFix.FakeCtx(
                    ComposeSelfTestFix.TwoStepPlan("vouchers/delete", "sale_order", 1, "vouchers/delete", "purchase_order", 2));
                ctx.Session = saSess;
                BridgeException ex = ComposeSelfTestFix.CatchRun(ctx);
                ComposeSelfTest.ExpectAll("c1g p3-10 swapped token scrubbed",
                    ex != null, ex.Status == 409,
                    ex.Message == "err ***",
                    ex.Detail != null && (string)ex.Detail["raw"] == "d ***",
                    object.ReferenceEquals(ctx.Session, saSess), tc == 0);
            }
            finally
            {
                ComposeSelfTestFix.ResetAll();
            }
        }

        static bool HasRoute(List<ComposeEntry> list, string route)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Route == route)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
