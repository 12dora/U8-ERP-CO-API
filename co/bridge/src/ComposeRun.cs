using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 组合写入 STA 执行引擎（DESIGN §4）：外层 CoTrans.Begin 一次并强制开启 SQL 事务、记录 transaction_id 哨兵，
    // 后台启动自阻塞看门狗（ComposeWatch），逐步骤按各自子系统经与单路由相同的 Dispatch.Handle（含 DocMonthGate）执行；
    // 全部成功才关掉环境状态并真正提交（预演时由 DryRun 回滚），任一步失败且事务完好即整笔回滚，事务断开/变化则 504 + claimed。
    // 辅助函数（审计拼装、错误复制、外层事务钩子、密钥清理等）在 ComposeRunHelpers.cs。
    internal static partial class ComposeRun
    {
        public const string TimeCapCode = "compose_time_cap";
        public const string LockCode = "compose_lock";

        // 自检用（仅 ComposeRun 内部使用，不动 CoTrans 非组合路径）。用完设回 null。
        internal static Func<WorkContext, ApiResult> StepDispatchHook;
        internal static Action<object, string> OuterTranHook;
        internal static Func<WorkContext, ComposeSessionInfo, int, ComposeWatch> WatchFactoryHook;
        internal static object TestConnHook;

        sealed class RunState
        {
            public WorkItem Outer;
            public ComposePlan Plan;
            public object Conn;
            public ComposeSession Session;
            public ComposeWatch Watch;
            public long StartTicks;
            public int MaxMs;
            public int CurStep = -1;
            public string CurPath = "";
            public WorkItem CurStepItem;
            public long CurStepStart;
            public bool StepAudited;
            public bool StepDetailMerged;
            public bool Committing;
            // 有步骤让 U8 取过单号（预演的提醒 number_may_skip）。
            public bool NumberMaySkip;
            public readonly List<object> Outputs = new List<object>();
            public readonly List<object> AuditSteps = new List<object>();
            public readonly Dictionary<string, Dictionary<string, object>> Named =
                new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            public readonly HashSet<string> HeldLocks = new HashSet<string>(StringComparer.Ordinal);
            public readonly HashSet<string> CreatedLocks = new HashSet<string>(StringComparer.Ordinal);
            public readonly HashSet<string> WrittenDocLocks = new HashSet<string>(StringComparer.Ordinal);
        }

        public static ApiResult Run(WorkContext ctx)
        {
            WorkItem outer = ctx == null ? null : ctx.Item;
            ComposePlan plan = outer == null ? null : outer.Compose;
            if (plan == null)
            {
                throw new BridgeException(500, "internal", "缺少组合写入执行计划");
            }
            RunState rs = InitState(ctx, outer, plan);
            outer.ComposeAuditSteps = rs.AuditSteps;
            DropLoginIfNeeded(ctx, plan);
            outer.TranBefore = TryTranCountText(rs.Conn);
            try
            {
                OpenOuterTran(ctx, rs);
                RunAllSteps(ctx, rs);
                return FinishOk(ctx, rs);
            }
            catch (DryRunDone)
            {
                if (rs.Committing)
                {
                    throw;
                }
                throw WarnNumber(rs, HandleFailure(ctx, rs, new BridgeException(500, "internal", "组合步骤意外提前结束预演")));
            }
            catch (Exception ex)
            {
                throw WarnNumber(rs, HandleFailure(ctx, rs, ex));
            }
            finally
            {
                StopWatch(rs);
                Compose.End();
                ctx.Item = outer;
                ClearStepSecrets(plan, rs);
            }
        }

        static RunState InitState(WorkContext ctx, WorkItem outer, ComposePlan plan)
        {
            RunState rs = new RunState();
            rs.Outer = outer;
            rs.Plan = plan;
            rs.Conn = TestConnHook ?? ctx.Conn;
            rs.StartTicks = DateTime.UtcNow.Ticks;
            rs.MaxMs = outer.Config == null ? ComposeConfig.DefaultMaxMs : outer.Config.ComposeMaxMs;
            AddLocks(rs.HeldLocks, outer.LockKeys);
            AddLocks(rs.HeldLocks, plan.UnionLocks);
            return rs;
        }

        // 外层 Begin 后立即执行强制开事务 DDL、要求 @@TRANCOUNT=1 并记录 transaction_id 哨兵，再启动自阻塞看门狗。
        static void OpenOuterTran(WorkContext ctx, RunState rs)
        {
            OuterBegin(rs.Conn);
            Compose.ForceOpenTran(rs.Conn);
            int tc = Compose.ReadTranCount(rs.Conn);
            if (tc != 1)
            {
                QuietOuterRollback(rs.Conn);
                throw new BridgeException(500, "internal", "组合事务未能开启（@@TRANCOUNT=" + tc.ToString() + "）");
            }
            string tranId = Compose.ReadTranId(rs.Conn);
            if (string.IsNullOrEmpty(tranId))
            {
                QuietOuterRollback(rs.Conn);
                throw new BridgeException(500, "internal", "无法读取组合事务标识");
            }
            rs.Session = Compose.Begin(rs.Conn, tranId);
            StartWatch(ctx, rs);
        }

        static void StartWatch(WorkContext ctx, RunState rs)
        {
            ComposeSessionInfo info = TrySessionInfo(rs.Conn);
            if (info != null && rs.Session != null)
            {
                info.TranId = rs.Session.TranId;
            }
            int sbMs = rs.Outer.Config == null ? ComposeConfig.DefaultSelfBlockMs : rs.Outer.Config.ComposeSelfBlockMs;
            Func<WorkContext, ComposeSessionInfo, int, ComposeWatch> hook = WatchFactoryHook;
            rs.Watch = hook != null ? hook(ctx, info, sbMs) : ComposeWatch.Start(ctx, info, sbMs);
        }

        static void RunAllSteps(WorkContext ctx, RunState rs)
        {
            for (int i = 0; i < rs.Plan.Steps.Count; i++)
            {
                ComposeStep step = rs.Plan.Steps[i];
                rs.CurStep = i;
                rs.CurPath = step.ShortPath;
                rs.CurStepItem = null;
                rs.StepAudited = false;
                rs.StepDetailMerged = false;
                rs.CurStepStart = DateTime.UtcNow.Ticks;
                CheckTimeCap(rs);
                RunOneStep(ctx, rs, step);
            }
        }

        static void CheckTimeCap(RunState rs)
        {
            if (ElapsedMs(rs.StartTicks) >= rs.MaxMs)
            {
                throw new BridgeException(503, TimeCapCode,
                    "组合写入总耗时超过上限（" + rs.MaxMs.ToString() + " 毫秒），已回滚");
            }
        }

        static void RunOneStep(WorkContext ctx, RunState rs, ComposeStep step)
        {
            WorkItem stepItem = PrepareStepItem(rs, step);
            rs.CurStepItem = stepItem;
            ResetPerStepContext(ctx, stepItem);
            Compose.StartStep();
            ApiResult res;
            if (rs.Watch != null)
            {
                rs.Watch.BeginStep();
            }
            try
            {
                res = InvokeStep(ctx, rs.Outer, step, stepItem);
            }
            finally
            {
                if (rs.Watch != null)
                {
                    rs.Watch.EndStep();
                }
            }
            SaleParity.AttachWarnings(ctx, res);
            ctx.ParityWarnings = null;
            ctx.Item = rs.Outer;
            MergeStepDetail(rs, step, stepItem);
            if (step.HasRefs)
            {
                stepItem.Password = null;
            }
            int status = res == null ? 500 : res.Status;
            RecordAudit(rs, step, stepItem, status);
            if (status != 200)
            {
                throw ResultAsError(res);
            }
            CheckStepIntegrity(rs, step);
            ComposeLocks.RecordCreated(stepItem, res.Body, rs.CreatedLocks);
            ComposeGuard.RecordWrittenDocs(stepItem, rs.WrittenDocLocks);
            CollectOutput(rs, step, res.Body);
            rs.CurStepItem = null;
        }

        static ApiResult InvokeStep(WorkContext ctx, WorkItem outer, ComposeStep step, WorkItem stepItem)
        {
            if (step.IsTestStep)
            {
                return ComposeTestSteps.Run(ctx, step.ShortPath);
            }
            return ComposeGuard.WithStepSubLogin(ctx, outer, stepItem, delegate
            {
                Func<WorkContext, ApiResult> hook = StepDispatchHook;
                return hook != null ? hook(ctx) : Dispatch.Handle(ctx);
            });
        }

        static WorkItem PrepareStepItem(RunState rs, ComposeStep step)
        {
            if (step.IsTestStep)
            {
                return MakeTestStepItem(rs.Outer, step);
            }
            if (!step.HasRefs)
            {
                CheckRuntimeRegistry(step, step.Item.WriteInfo, step.RawBody, rs.Outer.DryRun);
                ComposeGuard.CheckRuntimeStUpdate(step.Item, rs.CreatedLocks, rs.WrittenDocLocks);
                return step.Item;
            }
            Dictionary<string, object> resolved = ComposeRef.ResolveBody(step.RawBody, rs.Named);
            WorkItem item = ComposeReq.ParseResolvedStep(rs.Outer, step, resolved);
            CheckRuntimeRegistry(step, item.WriteInfo, resolved, rs.Outer.DryRun);
            CheckRuntimeLocks(rs, item);
            ComposeGuard.CheckRuntimeStUpdate(item, rs.CreatedLocks, rs.WrittenDocLocks);
            return item;
        }

        static void CheckRuntimeRegistry(ComposeStep step, WriteRequestInfo info, Dictionary<string, object> body, bool dry)
        {
            string type = info == null ? "" : info.Type;
            string op = info == null ? "" : info.Op;
            string refused = ComposeRegistry.Check(step.ShortPath, type, op, body, dry);
            if (refused != null)
            {
                throw new BridgeException(400, ComposeRegistry.NotComposableCode,
                    StepLabel(step.Index, step.ShortPath) + "不能参与组合：" + refused);
            }
        }

        static void CheckRuntimeLocks(RunState rs, WorkItem stepItem)
        {
            string[] needed = DocLocks.DocKeys(stepItem);
            for (int i = 0; i < needed.Length; i++)
            {
                string key = needed[i];
                if (!rs.HeldLocks.Contains(key) && !rs.CreatedLocks.Contains(key))
                {
                    throw new BridgeException(409, LockCode,
                        "组合步骤引用了未预先锁定且非本事务新建的单据（锁键：" + key + "）");
                }
            }
        }

        static void CheckStepIntegrity(RunState rs, ComposeStep step)
        {
            if (rs.Session.TouchedSelfCommit)
            {
                throw new BridgeException(504, "outcome_unknown",
                    StepLabel(step.Index, step.ShortPath) + "触及自提交路径，结果未知");
            }
            if (rs.Session.TranLost || (rs.Watch != null && rs.Watch.TranMismatch))
            {
                rs.Session.TranLost = true;
                throw new BridgeException(504, "outcome_unknown",
                    StepLabel(step.Index, step.ShortPath) + "执行后事务已断开或变化，U8 组件可能已自行提交，结果未知");
            }
            if (rs.Watch != null && rs.Watch.Triggered)
            {
                throw ComposeWatch.SelfBlockError(step.Index, step.ShortPath, rs.Watch.KilledSelf);
            }
            if (rs.Session.StepRolledBack)
            {
                throw new BridgeException(500, "internal",
                    StepLabel(step.Index, step.ShortPath) + "回滚了事务却返回成功");
            }
            if (!TryTranIntact(rs))
            {
                rs.Session.TranLost = true;
                throw new BridgeException(504, "outcome_unknown",
                    StepLabel(step.Index, step.ShortPath) + "执行后事务已断开或变化，U8 组件可能已自行提交，结果未知");
            }
        }

        static ApiResult FinishOk(WorkContext ctx, RunState rs)
        {
            StopWatch(rs);
            if (rs.Watch != null && rs.Watch.Triggered)
            {
                throw ComposeWatch.SelfBlockError(rs.CurStep, rs.CurPath, rs.Watch.KilledSelf);
            }
            if (!TryTranIntact(rs))
            {
                rs.Session.TranLost = true;
                throw new BridgeException(504, "outcome_unknown", "组合写入提交前事务已断开或变化，结果未知");
            }
            ctx.Item = rs.Outer;
            Compose.End();
            rs.Committing = true;
            if (rs.Outer.DryRun)
            {
                Dictionary<string, object> dryBody = BuildBody(rs);
                DryRun.SetComposeBody(dryBody);
                rs.Outer.TranAfter = TryTranCountText(rs.Conn);
                OuterCommit(rs.Conn);
                return ApiResult.Ok(dryBody);
            }
            rs.Outer.TranAfter = TryTranCountText(rs.Conn);
            OuterCommit(rs.Conn);
            return ApiResult.Ok(BuildBody(rs));
        }

        static BridgeException HandleFailure(WorkContext ctx, RunState rs, Exception ex)
        {
            StopWatch(rs);
            ctx.Item = rs.Outer;
            Compose.End();
            NoteWatchIfTriggered(rs);
            BridgeException bex = ToBridge(ex);
            AuditFailedStep(rs, bex);
            if (rs.Committing)
            {
                return HandleCommitFailure(rs, ex, bex);
            }
            if (rs.Session == null)
            {
                return bex;
            }
            if (rs.Session.TouchedSelfCommit)
            {
                DropLoginIfKilledSelf(ctx, rs);
                return HandleSelfCommitTouched(ctx, rs);
            }
            if (rs.Session.TranLost || (rs.Watch != null && rs.Watch.TranMismatch))
            {
                rs.Session.TranLost = true;
                DropLoginIfKilledSelf(ctx, rs);
                return HandleTranLost(ctx, rs);
            }
            if (rs.Watch != null && rs.Watch.KilledSelf)
            {
                ctx.DropLogin();
                return ComposeWatch.SelfBlockError(rs.CurStep, rs.CurPath, true)
                    .WithCompose(rs.CurStep, rs.CurPath, true);
            }
            return RollbackOrUnknown(ctx, rs, bex);
        }

        static void DropLoginIfKilledSelf(WorkContext ctx, RunState rs)
        {
            if (rs.Watch != null && rs.Watch.KilledSelf)
            {
                ctx.DropLogin();
            }
        }

        static BridgeException HandleTranLost(WorkContext ctx, RunState rs)
        {
            CleanupAndClaimLost(ctx, rs);
            return new BridgeException(504, "outcome_unknown",
                StepLabel(rs.CurStep, rs.CurPath) + "失败前事务已断开或变化，无法回滚，结果未知")
                .WithCompose(rs.CurStep, rs.CurPath, null);
        }

        static BridgeException HandleCommitFailure(RunState rs, Exception raw, BridgeException bex)
        {
            // 提交阶段 IdemMark.AtCommit（key_fenced/ledger_unavailable）和 DryRun 失败已回滚，原样透传。
            if (raw is BridgeException)
            {
                return bex;
            }
            if (TryTranCount(rs.Conn) > 0)
            {
                QuietOuterRollback(rs.Conn);
                if (TryTranCount(rs.Conn) == 0)
                {
                    return bex;
                }
            }
            IdemMark.ClaimLost(rs.Conn);
            return new BridgeException(504, "outcome_unknown", "组合事务提交结果未知");
        }

        static BridgeException HandleSelfCommitTouched(WorkContext ctx, RunState rs)
        {
            CoRows.Note(rs.Outer, "self-commit inside composite");
            CleanupAndClaimLost(ctx, rs);
            return new BridgeException(504, "outcome_unknown",
                StepLabel(rs.CurStep, rs.CurPath) + "触及自提交路径，结果未知")
                .WithCompose(rs.CurStep, rs.CurPath, null);
        }

        static BridgeException RollbackOrUnknown(WorkContext ctx, RunState rs, BridgeException bex)
        {
            if (rs.Session.TranLost || !TryTranIntact(rs))
            {
                return HandleTranLost(ctx, rs);
            }
            try
            {
                OuterRollback(rs.Conn);
            }
            catch (Exception)
            {
                IdemMark.ClaimLost(rs.Conn);
                return new BridgeException(504, "outcome_unknown", "组合事务回滚失败，结果未知")
                    .WithCompose(rs.CurStep, rs.CurPath, null);
            }
            int left = TryTranCount(rs.Conn);
            rs.Outer.TranAfter = left >= 0 ? left.ToString(CultureInfo.InvariantCulture) : "";
            if (left != 0)
            {
                IdemMark.ClaimLost(rs.Conn);
                return new BridgeException(504, "outcome_unknown",
                    "组合事务回滚后 @@TRANCOUNT=" + left.ToString() + "，结果未知").WithCompose(rs.CurStep, rs.CurPath, null);
            }
            if (rs.Watch != null && rs.Watch.Triggered)
            {
                return ComposeWatch.SelfBlockError(rs.CurStep, rs.CurPath, false).WithCompose(rs.CurStep, rs.CurPath, true);
            }
            return bex.WithCompose(rs.CurStep, rs.CurPath, true);
        }
    }
}
