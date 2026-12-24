using System;
using System.Collections.Generic;
using System.IO;

namespace U8Co
{
    // --selftest 的组合写入事务护栏：强制开事务与 transaction_id 哨兵、提交阶段失败透传、
    // 库存单据先写后改拦截、自阻塞看门狗判定与审计。
    // 放弃任务审计、按步切子系统登录、预演模式与 [field=value] 选择器在 ComposeSelfTestSteps。
    internal static class ComposeSelfTestTran
    {
        public static void Run()
        {
            try
            {
                CheckTranLostAndSentinel();
                CheckCommitPassThrough();
                CheckStUpdateAfterWrite();
                CheckSelfBlockWatchdog();
                ComposeSelfTestSteps.Run();
                ComposeSelfTestWatch.Run();
            }
            finally
            {
                ResetAll();
            }
        }

        internal static void ResetAll()
        {
            ComposeSelfTest.ResetHooks();
            DryRun.End();
            IdemMark.End();
            IdemLedger.Reset();
            LoginCache.Opener = null;
            LoginCache.Drain();
        }

        // 首步后 @@TRANCOUNT 归零、transaction_id 变化、提交前哨兵变化 → 504 + claimed（非 nonatomic），不跑后续步骤。
        static void CheckTranLostAndSentinel()
        {
            CheckDropTranCount();
            CheckChangedTranId();
            CheckChangedBeforeCommit();
        }

        static void CheckDropTranCount()
        {
            IdemFakeLedger fake = UseFakeLedger("tran-drop", 1);
            int tc = 1;
            int stepRuns = 0;
            SetupTranHooks(delegate { return tc; }, delegate { return "tx-100"; }, delegate(object c, string op) { });
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                stepRuns++;
                tc = 0;
                return ApiResult.Ok(ComposeSelfTest.Map("id", 10));
            };
            try
            {
                WorkContext ctx = FakeCtx(TwoStepPlan("vouchers/delete", "sale_order", 1, "vouchers/delete", "sale_order", 2));
                IdemMark.Start(ComposeRun.TestConnHook, IdemMarkSelfTest.Item("tran-drop", "sale_order", "create"));
                BridgeException ex = CatchRun(ctx);
                ComposeSelfTest.ExpectAll("tc drop",
                    ex != null, ex.Status == 504, ex.Code == "outcome_unknown",
                    !ex.RolledBack.HasValue, stepRuns == 1,
                    fake.StateOf("tran-drop") == IdemMark.ClaimedState);
            }
            finally
            {
                ResetAll();
            }
        }

        static void CheckChangedTranId()
        {
            IdemFakeLedger fake = UseFakeLedger("tran-tid", 1);
            string tid = "tx-100";
            int stepRuns = 0;
            SetupTranHooks(delegate { return 1; }, delegate { return tid; }, delegate(object c, string op) { });
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                stepRuns++;
                tid = "tx-200";
                return ApiResult.Ok(ComposeSelfTest.Map("id", 10));
            };
            try
            {
                WorkContext ctx = FakeCtx(TwoStepPlan("vouchers/delete", "sale_order", 1, "vouchers/delete", "sale_order", 2));
                IdemMark.Start(ComposeRun.TestConnHook, IdemMarkSelfTest.Item("tran-tid", "sale_order", "create"));
                BridgeException ex = CatchRun(ctx);
                ComposeSelfTest.ExpectAll("tid changed",
                    ex != null, ex.Status == 504, ex.Code == "outcome_unknown",
                    !ex.RolledBack.HasValue, stepRuns == 1,
                    fake.StateOf("tran-tid") == IdemMark.ClaimedState);
            }
            finally
            {
                ResetAll();
            }
        }

        static void CheckChangedBeforeCommit()
        {
            IdemFakeLedger fake = UseFakeLedger("tran-precommit", 1);
            int tidCalls = 0;
            int commits = 0;
            SetupTranHooks(delegate { return 1; },
                delegate { tidCalls++; return tidCalls >= 3 ? "tx-999" : "tx-100"; },
                delegate(object c, string op) { if (op == "commit") commits++; });
            ComposeRun.StepDispatchHook = delegate(WorkContext c) { return ApiResult.Ok(ComposeSelfTest.Map("id", 10)); };
            try
            {
                WorkContext ctx = FakeCtx(OneStepPlan("vouchers/delete", "sale_order", 1));
                IdemMark.Start(ComposeRun.TestConnHook, IdemMarkSelfTest.Item("tran-precommit", "sale_order", "create"));
                BridgeException ex = CatchRun(ctx);
                ComposeSelfTest.ExpectAll("precommit sentinel",
                    ex != null, ex.Status == 504, ex.Code == "outcome_unknown",
                    !ex.RolledBack.HasValue, commits == 0,
                    fake.StateOf("tran-precommit") == IdemMark.ClaimedState);
            }
            finally
            {
                ResetAll();
            }
        }

        // 提交阶段 IdemMark.AtCommit 封存/不可用失败原样透传（已回滚），不变成 504，不标 nonatomic。
        static void CheckCommitPassThrough()
        {
            CheckCommitCode("commit-fenced", true, 409, "key_fenced");
            CheckCommitCode("commit-down", false, 503, "ledger_unavailable");
        }

        static void CheckCommitCode(string key, bool fenced, int expectStatus, string expectCode)
        {
            IdemFakeLedger fake = UseFakeLedger(key, 1);
            int tc = 1;
            SetupTranHooks(delegate { return tc; }, delegate { return "tx-1"; },
                delegate(object c, string op) { if (op == "rollback") tc = 0; });
            ComposeRun.StepDispatchHook = delegate(WorkContext c) { return ApiResult.Ok(ComposeSelfTest.Map("ok", true)); };
            try
            {
                WorkContext ctx = FakeCtx(OneStepPlan("vouchers/delete", "sale_order", 1));
                IdemMark.Start(ComposeRun.TestConnHook, IdemMarkSelfTest.Item(key, "sale_order", "create"));
                if (fenced)
                {
                    fake.Put(ComposeRun.TestConnHook, IdemMarkSelfTest.FenceRow(key));
                }
                else
                {
                    fake.PutDown = true;
                }
                BridgeException ex = CatchRun(ctx);
                ComposeSelfTest.ExpectAll("commit " + expectCode,
                    ex != null, ex.Status == expectStatus, ex.Code == expectCode,
                    fake.Rollbacks == 1,
                    fake.StateOf(key) != IdemMark.NonAtomic);
            }
            finally
            {
                ResetAll();
            }
        }

        // 库存单据先写后改——解析期（字面 id）和运行期（$ref 新建 id）均 400 not_composable。
        static void CheckStUpdateAfterWrite()
        {
            BridgeConfig cfg = TestCfg(false);
            BridgeException parseEx = CatchParse(cfg,
                "\"steps\":[{\"path\":\"vouchers/verify\",\"body\":{\"type\":\"other_in\",\"action\":\"unverify\",\"id\":55}},"
                + "{\"path\":\"vouchers/update\",\"body\":{\"type\":\"other_in\",\"id\":55,\"head\":{\"cMemo\":\"x\"}}}]");
            ComposeSelfTest.ExpectAll("parse literal",
                parseEx != null, parseEx.Status == 400, parseEx.Code == ComposeRegistry.NotComposableCode,
                parseEx.Message == ComposeGuard.StUpdateAfterWriteMsg,
                parseEx.ComposeStep.HasValue && parseEx.ComposeStep.Value == 1);
            CheckStUpdateRuntime(cfg, "other_in",
                "{\"path\":\"vouchers/create\",\"as\":\"oi\",\"body\":{\"type\":\"other_in\",\"head\":{\"cWhCode\":\"01\",\"dDate\":\"2026-12-14\"},\"lines\":[{\"cInvCode\":\"A\",\"iQuantity\":1}]}},");
            CheckStUpdateRuntime(cfg, "sale_out",
                "{\"path\":\"vouchers/generate\",\"as\":\"oi\",\"body\":{\"type\":\"sale_out\",\"id\":1,\"lines\":[{\"source_line_id\":1,\"quantity\":1}]}},");
        }

        static void CheckStUpdateRuntime(BridgeConfig cfg, string type, string first)
        {
            int tc = 1;
            SetupTranHooks(delegate { return tc; }, delegate { return "tx-st"; },
                delegate(object c, string op) { if (op == "rollback") tc = 0; });
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                return ApiResult.Ok(ComposeSelfTest.Map("id", 77));
            };
            try
            {
                AuditDraft draft = new AuditDraft();
                draft.Path = ComposeReq.Path;
                string steps = "\"steps\":[" + first
                    + "{\"path\":\"vouchers/update\",\"body\":{\"type\":\"" + type + "\",\"id\":{\"$ref\":\"oi.id\"},\"head\":{\"cMemo\":\"x\"}}}"
                    + "]";
                WorkItem outer = Requests.ForPath(cfg, ComposeReq.Path, BuildBytes("801", steps), draft);
                WorkContext ctx = new WorkContext();
                ctx.Config = cfg;
                ctx.Item = outer;
                BridgeException ex = CatchRun(ctx);
                ComposeSelfTest.ExpectAll("runtime ref " + type,
                    ex != null, ex.Status == 400, ex.Code == ComposeRegistry.NotComposableCode,
                    ex.Message == ComposeGuard.StUpdateAfterWriteMsg,
                    ex.RolledBack.HasValue && ex.RolledBack.Value, tc == 0);
            }
            finally
            {
                ResetAll();
            }
        }

        // 自阻塞看门狗：纯判定逻辑（Decide）、KILL 拒绝写审计事件、以及触发后返回 409 compose_self_block。
        static void CheckSelfBlockWatchdog()
        {
            List<BlockedSession> rows = new List<BlockedSession>();
            rows.Add(Row(50, 50, 5000, 1234, "APP01"));   // 组合自身会话：绝不 KILL
            rows.Add(Row(51, 50, 5000, 9999, "APP01"));   // 其他进程（如 U8 客户端）：绝不 KILL
            rows.Add(Row(52, 60, 5000, 1234, "APP01"));   // 不是被本组合阻塞：绝不 KILL
            rows.Add(Row(53, 50, 3000, 1234, "APP01"));   // 未超过阈值（等于不算）：不 KILL
            rows.Add(Row(56, 50, 5000, 1234, "PC-CLERK")); // 其他主机同 PID：绝不 KILL
            rows.Add(Row(54, 50, 3001, 1234, "APP01"));   // 命中
            rows.Add(Row(54, 50, 4000, 1234, "APP01"));   // 重复会话去重
            rows.Add(Row(55, 50, 8000, 1234, "app01"));   // 命中（主机名不区分大小写）
            WatchCheck chk = WatchCheckOf(50, "APP01", 3001, false, true);
            WatchDecision dec = ComposeWatch.Decide(rows, chk);
            ComposeSelfTest.ExpectAll("watch decide kills",
                !dec.KillSelf, dec.Targets.Count == 2, dec.Targets[0] == 54, dec.Targets[1] == 55);
            CheckWatchKillFailedEvent();
            CheckWatchEngine409();
        }

        static void CheckWatchKillFailedEvent()
        {
            string dir = TempDir("watch");
            try
            {
                AuditEvent.SetDir(dir);
                ComposeWatch w = new ComposeWatch("", "801", SessionInfo(50, "APP01"), 1234, 3000);
                w.PollOnce(
                    delegate { return new List<BlockedSession> { Row(61, 50, 4000, 1234, "APP01") }; },
                    delegate(int sid) { throw new InvalidOperationException("denied"); },
                    4000, false, true);
                string text = ReadAuditAll(dir);
                ComposeSelfTest.ExpectAll("watch kill failed event",
                    !w.Triggered,
                    text.IndexOf(ComposeWatch.KillFailedEvent, StringComparison.Ordinal) >= 0,
                    text.IndexOf("\"target_spid\":61", StringComparison.Ordinal) >= 0);
            }
            finally
            {
                AuditEvent.SetDir(null);
                CleanDir(dir);
            }
        }

        static void CheckWatchEngine409()
        {
            int tc = 1;
            ComposeWatch fakeWatch = new ComposeWatch("", "801", SessionInfo(50, "APP01"), 1234, 3000);
            SetupTranHooks(delegate { return tc; }, delegate { return "tx-w"; },
                delegate(object c, string op) { if (op == "rollback") tc = 0; });
            ComposeRun.WatchFactoryHook = delegate(WorkContext c, ComposeSessionInfo info, int ms) { return fakeWatch; };
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                fakeWatch.PollOnce(
                    delegate { return new List<BlockedSession> { Row(77, 50, 5000, 1234, "APP01") }; },
                    delegate(int sid) { return true; },
                    5000, false, true);
                throw new BridgeException(500, "internal", "session killed");
            };
            try
            {
                WorkContext ctx = FakeCtx(OneStepPlan("vouchers/delete", "sale_order", 1));
                BridgeException ex = CatchRun(ctx);
                ComposeSelfTest.ExpectAll("watch engine 409",
                    ex != null, ex.Status == 409, ex.Code == ComposeWatch.Code,
                    ex.RolledBack.HasValue && ex.RolledBack.Value,
                    ex.Message == "第 1 步（vouchers/delete）读取被本事务挡住（U8 组件另开连接），已回滚；请拆成单独调用",
                    tc == 0);
            }
            finally
            {
                ResetAll();
            }
        }

        internal static IdemFakeLedger UseFakeLedger(string key, int tran)
        {
            IdemFakeLedger fake = new IdemFakeLedger();
            fake.Tran = tran;
            IdemLedger.Use(fake, IdemLedger.DefaultName);
            return fake;
        }

        internal static void SetupTranHooks(Func<object, int> tc, Func<object, string> tid, Action<object, string> op)
        {
            ComposeRun.TestConnHook = new object();
            Compose.ForceOpenHook = delegate(object c) { };
            Compose.TranCountHook = tc;
            Compose.TranIdHook = tid;
            Compose.SpidHook = delegate(object c) { return 50; };
            ComposeRun.OuterTranHook = op;
        }

        internal static WorkContext FakeCtx(ComposePlan plan)
        {
            WorkItem outer = new WorkItem();
            outer.Config = TestCfg(false);
            outer.Acc = "801";
            outer.Year = "2026";
            outer.Operator = "op001";
            outer.Password = "secret-outer";
            outer.Date = "2026-12-14";
            outer.Path = ComposeReq.Path;
            outer.Route = ComposeReq.Path;
            outer.SubId = ComposeGuard.PickSubId(plan);
            outer.Compose = plan;
            WorkContext ctx = new WorkContext();
            ctx.Config = outer.Config;
            ctx.Item = outer;
            return ctx;
        }

        internal static ComposePlan OneStepPlan(string shortPath, string type, int id)
        {
            ComposePlan plan = new ComposePlan();
            plan.Steps.Add(MakeParsedStep(0, shortPath, type, id));
            return plan;
        }

        internal static ComposePlan TwoStepPlan(string p0, string t0, int id0, string p1, string t1, int id1)
        {
            ComposePlan plan = new ComposePlan();
            plan.Steps.Add(MakeParsedStep(0, p0, t0, id0));
            plan.Steps.Add(MakeParsedStep(1, p1, t1, id1));
            return plan;
        }

        static ComposeStep MakeParsedStep(int idx, string shortPath, string type, int id)
        {
            ComposeStep step = new ComposeStep();
            step.Index = idx;
            step.ShortPath = shortPath;
            step.FullPath = ComposeReq.RoutePrefix + shortPath;
            step.RawBody = ComposeSelfTest.Map("type", type);
            step.RawBody["id"] = id;
            if (shortPath == "vouchers/verify")
            {
                step.RawBody["action"] = "verify";
            }
            WorkItem item = new WorkItem();
            item.Path = step.FullPath;
            item.Route = step.FullPath;
            item.Type = Kinds.Find(type);
            item.HasId = true;
            item.Id = id;
            item.Password = "step-secret";
            item.Body = step.RawBody;
            item.WriteInfo = WriteClass.Of(step.FullPath, step.RawBody);
            step.Item = item;
            return step;
        }

        internal static BridgeException CatchRun(WorkContext ctx)
        {
            try
            {
                ComposeRun.Run(ctx);
                return null;
            }
            catch (BridgeException ex)
            {
                return ex;
            }
        }

        internal static BridgeException CatchParse(BridgeConfig cfg, string extra)
        {
            AuditDraft draft = new AuditDraft();
            draft.Path = ComposeReq.Path;
            try
            {
                Requests.ForPath(cfg, ComposeReq.Path, BuildBytes("801", extra), draft);
                return null;
            }
            catch (BridgeException ex)
            {
                return ex;
            }
        }

        internal static byte[] BuildBytes(string acc, string extra)
        {
            string json = "{\"acc\":\"" + acc + "\",\"year\":\"2026\",\"operator\":\"op001\",\"date\":\"2026-12-14\""
                + ",\"password_enc\":\"" + SelfTest.PasswordEnc + "\"," + extra + "}";
            return System.Text.Encoding.UTF8.GetBytes(json);
        }

        internal static BridgeConfig TestCfg(bool testEnabled)
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.EncKey = Crypto.EncKey(Crypto.ParseHexLower(SelfTest.SecretHex));
            cfg.AllowedAccounts = new string[] { "801", "802" };
            cfg.TestAccounts = new string[] { "801" };
            cfg.EnableReplicatedWrites = testEnabled;
            return cfg;
        }

        internal static BlockedSession Row(int sid, int blk, int wait, int pid, string host)
        {
            BlockedSession r = new BlockedSession();
            r.SessionId = sid;
            r.BlockingSessionId = blk;
            r.WaitTimeMs = wait;
            r.HostProcessId = pid;
            r.HostName = host;
            return r;
        }

        internal static ComposeSessionInfo SessionInfo(int spid, string host)
        {
            ComposeSessionInfo info = new ComposeSessionInfo();
            info.Spid = spid;
            info.LoginTime = "2026-12-14 10:00:00.000";
            info.HostName = host;
            return info;
        }

        internal static WatchCheck WatchCheckOf(
            int spid, string host, long stepElapsedMs, bool otherRunning, bool idle)
        {
            WatchCheck c = new WatchCheck();
            c.CompositeSpid = spid;
            c.CurrentPid = 1234;
            c.CurrentHost = host;
            c.ThresholdMs = 3000;
            c.StepElapsedMs = stepElapsedMs;
            c.OtherTaskRunning = otherRunning;
            c.CompositeIdle = idle;
            return c;
        }

        internal static string TempDir(string tag)
        {
            // 审计只写桥运行目录之下（Paths.UnderRoot），自检目录放在根下，用完即删。
            string name = "selftest-compose-" + tag + "-" + Guid.NewGuid().ToString("N");
            try
            {
                string dir = Path.Combine(Paths.Root, name);
                Directory.CreateDirectory(dir);
                return dir;
            }
            catch (Exception)
            {
                string dir = Path.Combine(Path.GetTempPath(), name);
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        internal static void CleanDir(string dir)
        {
            try
            {
                Directory.Delete(dir, true);
            }
            catch (Exception)
            {
            }
        }

        static string ReadAuditAll(string dir)
        {
            return string.Join("\n", ReadAuditLines(dir));
        }

        internal static string[] ReadAuditLines(string dir)
        {
            string[] files = Directory.GetFiles(dir, "u8co-*.log");
            List<string> lines = new List<string>();
            for (int i = 0; i < files.Length; i++)
            {
                string[] part = File.ReadAllLines(files[i]);
                for (int j = 0; j < part.Length; j++)
                {
                    if (!string.IsNullOrEmpty(part[j]))
                    {
                        lines.Add(part[j]);
                    }
                }
            }
            return lines.ToArray();
        }
    }
}
