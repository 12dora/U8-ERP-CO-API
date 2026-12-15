using System;
using System.Collections.Generic;
using System.Threading;

namespace U8Co
{
    // --selftest 的组合写入第三轮修复项（C1I）：
    // P2-1 组合 SQL 忙碌绝不中止 vs 空闲阻塞才动作、P2-2 TranLost 优先于自杀自身 SPID、
    // P3-1 Stop 等待在途轮询与每轮至多 KILL 一个目标、P3-2 偶发查询失败重连重试与连续失败停用、
    // P3-3 权限检查判定、P3-4 后台 SQL 线程计入 SqlRunningCount、P3-6 单调时钟、P3-10 干净消息下 Detail 仍擦除令牌。
    internal static class ComposeSelfTestFixI
    {
        public static void Run()
        {
            CheckP2BusyVsIdleAndSql();
            CheckP2TranLostBeatsKillSelf();
            CheckP3SelfKillTranMismatchAndFreshClaim();
            CheckP3EagerStartCheck();
            CheckP3StopWaitsInFlightAndOneKillPerTick();
            CheckP3TransientErrorRetryAndDisable();
            CheckP3PermsAndBgSqlAndClock();
            CheckP3CleanMessageDetailScrub();
        }

        static void CheckP2BusyVsIdleAndSql()
        {
            List<BlockedSession> rows = new List<BlockedSession> { ComposeSelfTestFix.Row(54, 50, 4500, 1234, "APP01") };
            WatchDecision busySolo = ComposeWatch.Decide(rows,
                ComposeSelfTestFix.WatchCheckOf(50, "APP01", 4500, false, false));
            WatchDecision busyOther = ComposeWatch.Decide(rows,
                ComposeSelfTestFix.WatchCheckOf(50, "APP01", 4500, true, false));
            WatchDecision idleSolo = ComposeWatch.Decide(rows,
                ComposeSelfTestFix.WatchCheckOf(50, "APP01", 4500, false, true));
            WatchDecision idleOther = ComposeWatch.Decide(rows,
                ComposeSelfTestFix.WatchCheckOf(50, "APP01", 4500, true, true));
            BridgeException ownErr = ComposeWatch.SelfBlockError(1, "vouchers/verify", true);
            string killOtherSql = ComposeWatch.BuildKillSql(54, false);
            string killSelfSql = ComposeWatch.BuildKillSql(50, true);
            ComposeSelfTest.ExpectAll("c1i p2-1 busy never killed vs idle blocked",
                busySolo.Targets.Count == 0 && !busySolo.KillSelf,
                busyOther.Targets.Count == 0 && !busyOther.KillSelf,
                !idleSolo.KillSelf && idleSolo.Targets.Count == 1 && idleSolo.Targets[0] == 54,
                idleOther.KillSelf && idleOther.Targets.Count == 1 && idleOther.Targets[0] == 50,
                ownErr.Status == 409 && ownErr.Code == ComposeWatch.Code,
                ownErr.Message.IndexOf("第 2 步（vouchers/verify）", StringComparison.Ordinal) == 0,
                ownErr.Message.IndexOf("阻塞了本进程的其它会话", StringComparison.Ordinal) > 0,
                ComposeWatch.QuerySql.IndexOf("NOT EXISTS (SELECT 1 FROM sys.dm_exec_requests", StringComparison.Ordinal) > 0,
                ComposeWatch.QuerySql.IndexOf("last_request_end_time", StringComparison.Ordinal) > 0,
                ComposeWatch.QuerySql.IndexOf("u8co-%", StringComparison.Ordinal) > 0,
                killOtherSql.IndexOf("tr.session_id = @target", StringComparison.Ordinal) > 0,
                killOtherSql.IndexOf("last_request_end_time", StringComparison.Ordinal) > 0,
                killSelfSql.IndexOf("tr.session_id = @target", StringComparison.Ordinal) < 0,
                killSelfSql.IndexOf("tr.wait_time > @threshold", StringComparison.Ordinal) > 0);
        }

        static void CheckP2TranLostBeatsKillSelf()
        {
            IdemFakeLedger fake = ComposeSelfTestFix.UseFakeLedger("c1i-p2-2", 1);
            int tc = 1;
            string tid = "tx-orig";
            bool dead = false;
            ComposeWatch fakeWatch = new ComposeWatch("", "801", ComposeSelfTestFix.SessionInfo(50, "APP01"), 1234, 3000);
            object freshConn = new object();
            int freshOpened = 0;
            ComposeSelfTestFix.SetupTranHooks(
                delegate { if (dead) throw new InvalidOperationException("dead"); return tc; },
                delegate { if (dead) throw new InvalidOperationException("dead"); return tid; },
                delegate(object c, string op) { if (dead) throw new InvalidOperationException("dead"); });
            ComposeRun.WatchFactoryHook = delegate(WorkContext c, ComposeSessionInfo info, int ms) { return fakeWatch; };
            ComposeRun.FreshClaimConnHook = delegate(WorkContext c) { freshOpened++; return freshConn; };
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                tid = "tx-new";
                try
                {
                    Compose.OnCommit(ComposeRun.TestConnHook);
                }
                catch (BridgeException)
                {
                }
                List<BlockedSession> rows = new List<BlockedSession> { ComposeSelfTestFix.Row(77, 50, 5000, 1234, "APP01") };
                fakeWatch.PollOnce(delegate { return rows; }, delegate(int sid) { return sid == 50; }, 5000, true, true);
                dead = true;
                fake.DeadConn = ComposeRun.TestConnHook;
                throw new InvalidOperationException("transport error after kill");
            };
            try
            {
                WorkContext ctx = ComposeSelfTestFix.FakeCtx(ComposeSelfTestFix.OneStepPlan("vouchers/delete", "sale_order", 1));
                IdemMarkState ms = IdemMark.Start(ComposeRun.TestConnHook, IdemMarkSelfTest.Item("c1i-p2-2", "sale_order", "create"));
                BridgeException ex = ComposeSelfTestFix.CatchRun(ctx);
                ComposeSelfTest.ExpectAll("c1i p2-2 tranlost beats killself",
                    fakeWatch.KilledSelf,
                    freshOpened == 1,
                    ex != null, ex.Status == 504, ex.Code == "outcome_unknown",
                    !ex.RolledBack.HasValue,
                    !ctx.KeepLogin,
                    ms.Lost,
                    fake.StateOf("c1i-p2-2") == IdemMark.ClaimedState,
                    IdemFlow.StateOf(504, "outcome_unknown", false) != null);
            }
            finally
            {
                ComposeSelfTestFix.ResetAll();
            }
        }

        static void CheckP3SelfKillTranMismatchAndFreshClaim()
        {
            string selfSql = ComposeWatch.BuildKillSql(50, true);
            string otherSql = ComposeWatch.BuildKillSql(54, false);
            IdemFakeLedger fake = ComposeSelfTestFix.UseFakeLedger("c1j-p3-1", 1);
            bool dead = false;
            object freshConn = new object();
            int freshOpened = 0;
            ComposeSessionInfo info = ComposeSelfTestFix.SessionInfo(50, "APP01");
            info.TranId = "tx-orig";
            ComposeWatch fakeWatch = new ComposeWatch("", "801", info, 1234, 3000);
            ComposeSelfTestFix.SetupTranHooks(
                delegate { if (dead) throw new InvalidOperationException("dead"); return 1; },
                delegate { if (dead) throw new InvalidOperationException("dead"); return "tx-orig"; },
                delegate(object c, string op) { if (dead) throw new InvalidOperationException("dead"); });
            ComposeRun.WatchFactoryHook = delegate(WorkContext c, ComposeSessionInfo si, int ms) { return fakeWatch; };
            ComposeRun.FreshClaimConnHook = delegate(WorkContext c) { freshOpened++; return freshConn; };
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                WatchSample sample = new WatchSample();
                sample.CompositeIdle = true;
                sample.Rows.Add(ComposeSelfTestFix.Row(77, 50, 5000, 1234, "APP01"));
                fakeWatch.RunTickWithOutcome(
                    delegate { return sample; },
                    delegate(int sid, bool isSelf) { return isSelf && sid == 50 ? ComposeWatch.KillTranMismatch : ComposeWatch.KillNone; },
                    5000, true);
                dead = true;
                fake.DeadConn = ComposeRun.TestConnHook;
                throw new InvalidOperationException("killed after tran changed");
            };
            try
            {
                WorkContext ctx = ComposeSelfTestFix.FakeCtx(ComposeSelfTestFix.OneStepPlan("vouchers/delete", "sale_order", 1));
                IdemMarkState ms = IdemMark.Start(ComposeRun.TestConnHook, IdemMarkSelfTest.Item("c1j-p3-1", "sale_order", "create"));
                BridgeException ex = ComposeSelfTestFix.CatchRun(ctx);
                ComposeSelfTest.ExpectAll("c1j p3-1 tran mismatch self-kill -> 504 claimed on fresh conn",
                    selfSql.IndexOf("sys.dm_tran_session_transactions", StringComparison.Ordinal) > 0,
                    selfSql.IndexOf("st.transaction_id) = @tid", StringComparison.Ordinal) > 0,
                    selfSql.IndexOf("SET @ok = 2", StringComparison.Ordinal) > 0,
                    otherSql.IndexOf("sys.dm_tran_session_transactions", StringComparison.Ordinal) < 0,
                    fakeWatch.KilledSelf, fakeWatch.TranMismatch, freshOpened == 1,
                    ex != null, ex.Status == 504, ex.Code == "outcome_unknown",
                    !ex.RolledBack.HasValue, !ctx.KeepLogin, ms.Lost,
                    fake.StateOf("c1j-p3-1") == IdemMark.ClaimedState);
            }
            finally
            {
                ComposeSelfTestFix.ResetAll();
            }
        }

        static void CheckP3EagerStartCheck()
        {
            string dir = ComposeSelfTestFix.TempDir("watch-eager");
            try
            {
                AuditEvent.SetDir(dir);
                ComposeWatch wOk = new ComposeWatch("", "801", ComposeSelfTestFix.SessionInfo(50, "APP01"), 1234, 3000);
                int queries = 0;
                int kills = 0;
                WatchSample sample = new WatchSample();
                sample.CompositeIdle = true;
                sample.Rows.Add(ComposeSelfTestFix.Row(54, 50, 4000, 1234, "APP01"));
                wOk.RunTick(
                    delegate { queries++; return sample; },
                    delegate(int s, bool isSelf) { kills++; return true; },
                    0, false);
                wOk.RunTick(
                    delegate { queries++; return sample; },
                    delegate(int s, bool isSelf) { kills++; return true; },
                    0, false);

                ComposeWatch wFail = new ComposeWatch("", "801", ComposeSelfTestFix.SessionInfo(51, "APP01"), 1234, 3000);
                wFail.RunTick(
                    delegate { throw new InvalidOperationException("eager fail"); },
                    delegate(int s, bool isSelf) { return false; },
                    0, false);
                string[] lines = ComposeSelfTestFix.ReadAuditLines(dir);
                ComposeSelfTest.ExpectAll("c1j p3-5 eager start check off STA",
                    queries == 1, kills == 0, !wOk.Triggered, !wOk.Disabled,
                    wFail.Disabled, lines.Length == 1,
                    lines[0].IndexOf(ComposeWatch.UnavailableEvent, StringComparison.Ordinal) >= 0);
            }
            finally
            {
                AuditEvent.SetDir(null);
                ComposeSelfTestFix.CleanDir(dir);
            }
        }

        static void CheckP3StopWaitsInFlightAndOneKillPerTick()
        {
            ComposeWatch w = new ComposeWatch("", "801", ComposeSelfTestFix.SessionInfo(50, "APP01"), 1234, 3000);
            ManualResetEvent entered = new ManualResetEvent(false);
            ManualResetEvent release = new ManualResetEvent(false);
            ManualResetEvent stopDone = new ManualResetEvent(false);
            bool stopReturnedEarly = false;
            int kills = 0;
            WatchSample two = new WatchSample();
            two.CompositeIdle = true;
            two.Rows.Add(ComposeSelfTestFix.Row(54, 50, 4000, 1234, "APP01"));
            two.Rows.Add(ComposeSelfTestFix.Row(55, 50, 5000, 1234, "APP01"));

            Thread tickThread = new Thread(delegate()
            {
                w.RunTick(
                    delegate { return two; },
                    delegate(int sid, bool isSelf)
                    {
                        Interlocked.Increment(ref kills);
                        entered.Set();
                        release.WaitOne(5000);
                        return true;
                    },
                    4500, false);
            });
            tickThread.Start();
            bool didEnter = entered.WaitOne(2000);
            Thread stopThread = new Thread(delegate()
            {
                w.Stop();
                stopDone.Set();
            });
            stopThread.Start();
            stopReturnedEarly = stopDone.WaitOne(60);
            release.Set();
            bool stoppedCleanly = stopDone.WaitOne(2000);
            tickThread.Join(2000);
            stopThread.Join(2000);
            entered.Close();
            release.Close();
            stopDone.Close();
            ComposeSelfTest.ExpectAll("c1i p3-1 stop waits inflight and one kill",
                didEnter, !stopReturnedEarly, stoppedCleanly,
                kills == 1, w.Triggered, w.KilledSummary() == "54");
        }

        static void CheckP3TransientErrorRetryAndDisable()
        {
            string dir = ComposeSelfTestFix.TempDir("watch-retry");
            try
            {
                AuditEvent.SetDir(dir);
                WatchSample okSample = new WatchSample();
                ComposeWatch wFirst = new ComposeWatch("", "801", ComposeSelfTestFix.SessionInfo(50, "APP01"), 1234, 3000);
                wFirst.RunTick(delegate { throw new InvalidOperationException("first fail"); },
                    delegate(int s, bool b) { return false; }, 4000, false);
                bool firstDisabled = wFirst.Disabled;

                ComposeWatch wLater = new ComposeWatch("", "801", ComposeSelfTestFix.SessionInfo(51, "APP01"), 1234, 3000);
                int step = 0;
                Func<WatchSample> flaky = delegate
                {
                    step++;
                    if (step == 1 || step == 3)
                    {
                        return okSample;
                    }
                    throw new InvalidOperationException("transient " + step.ToString());
                };
                wLater.RunTick(flaky, delegate(int s, bool b) { return false; }, 4000, false); // 1: ok
                wLater.RunTick(flaky, delegate(int s, bool b) { return false; }, 4000, false); // 2: fail #1
                bool afterOne = wLater.Disabled;
                wLater.RunTick(flaky, delegate(int s, bool b) { return false; }, 4000, false); // 3: ok (reset)
                wLater.RunTick(flaky, delegate(int s, bool b) { return false; }, 4000, false); // 4: fail #1
                wLater.RunTick(flaky, delegate(int s, bool b) { return false; }, 4000, false); // 5: fail #2
                bool afterTwo = wLater.Disabled;
                wLater.RunTick(flaky, delegate(int s, bool b) { return false; }, 4000, false); // 6: fail #3 -> disable
                bool afterThree = wLater.Disabled;

                string[] lines = ComposeSelfTestFix.ReadAuditLines(dir);
                ComposeSelfTest.ExpectAll("c1i p3-2 transient retry then disable",
                    firstDisabled, !afterOne, !afterTwo, afterThree, lines.Length == 2);
            }
            finally
            {
                AuditEvent.SetDir(null);
                ComposeSelfTestFix.CleanDir(dir);
            }
        }

        static void CheckP3PermsAndBgSqlAndClock()
        {
            string dir = ComposeSelfTestFix.TempDir("watch-perm");
            try
            {
                AuditEvent.SetDir(dir);
                ComposeWatch w = new ComposeWatch("", "801", ComposeSelfTestFix.SessionInfo(50, "APP01"), 1234, 3000);
                w.DisableWithReason("missing_view_server_state");
                w.DisableWithReason("missing_view_server_state");
                string[] lines = ComposeSelfTestFix.ReadAuditLines(dir);
                ComposeSelfTest.ExpectAll("c1i p3-3 perms and single audit",
                    ComposeWatch.EvaluatePerms(false, true, true) == "missing_view_server_state",
                    ComposeWatch.EvaluatePerms(true, true, false) == "spid_not_visible",
                    ComposeWatch.EvaluatePerms(true, false, true) == "missing_alter_any_connection",
                    ComposeWatch.EvaluatePerms(true, true, true) == null,
                    w.Disabled, lines.Length == 1,
                    lines[0].IndexOf("missing_view_server_state", StringComparison.Ordinal) >= 0);
            }
            finally
            {
                AuditEvent.SetDir(null);
                ComposeSelfTestFix.CleanDir(dir);
            }

            int basePool = StaWorker.RunningCount();
            int baseSql = StaWorker.SqlRunningCount();
            StaWorker.BeginBgSql();
            int duringPool = StaWorker.RunningCount();
            int duringSql = StaWorker.SqlRunningCount();
            StaWorker.EndBgSql();
            int afterSql = StaWorker.SqlRunningCount();

            ComposeWatch clk = new ComposeWatch("", "801", ComposeSelfTestFix.SessionInfo(50, "APP01"), 1234, 3000);
            long before = clk.StepElapsedMs();
            clk.BeginStep();
            Thread.Sleep(25);
            long mid = clk.StepElapsedMs();
            clk.EndStep();
            long after = clk.StepElapsedMs();
            string fpCs = AccConnStore.ToSqlClient(
                "Provider=SQLOLEDB;Data Source=127.0.0.1;Initial Catalog=UFDATA_801_2026;User ID=sa;Password=x", null);
            ComposeSelfTest.ExpectAll("c1i p3-4 bgsql and p3-6 monotonic clock",
                duringPool == basePool, duringSql == baseSql + 1, afterSql == baseSql,
                fpCs.IndexOf("u8co-fingerprint", StringComparison.Ordinal) >= 0,
                before == 0, mid >= 10, after == 0);
        }

        static void CheckP3CleanMessageDetailScrub()
        {
            BridgeException inactive = new BridgeException(409, "u8_rejected", "clean message")
                .WithDetail(ComposeSelfTest.Map("raw", "secret TOK_CLEAN_99"));
            Exception resInactive = WorkContext.ScrubExWithToken(inactive, "TOK_CLEAN_99");
            bool inactiveUntouched = object.ReferenceEquals(resInactive, inactive)
                && (string)inactive.Detail["raw"] == "secret TOK_CLEAN_99";

            Compose.Begin(new object(), "tx-scrub-clean");
            try
            {
                BridgeException active = new BridgeException(409, "u8_rejected", "clean message")
                    .WithDetail(ComposeSelfTest.Map("raw", "secret TOK_CLEAN_99"));
                Exception resActive = WorkContext.ScrubExWithToken(active, "TOK_CLEAN_99");
                ComposeSelfTest.ExpectAll("c1i p3-10 clean msg detail scrubbed",
                    inactiveUntouched,
                    object.ReferenceEquals(resActive, active),
                    active.Message == "clean message",
                    (string)active.Detail["raw"] == "secret ***");
            }
            finally
            {
                Compose.End();
            }
        }
    }
}
