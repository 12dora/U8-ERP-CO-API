using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // ComposeRun 的审计、结果/错误组装、密钥清理与外层事务调用辅助。
    internal static partial class ComposeRun
    {
        static void AuditFailedStep(RunState rs, BridgeException bex)
        {
            if (rs.CurStep < 0 || rs.CurStep >= rs.Plan.Steps.Count)
            {
                return;
            }
            ComposeStep step = rs.Plan.Steps[rs.CurStep];
            WorkItem item = rs.CurStepItem ?? step.Item;
            MergeStepDetail(rs, step, item);
            if (!rs.StepAudited)
            {
                int status = AuditFailStatus(rs, bex);
                RecordAudit(rs, step, item, status);
            }
        }

        // 自检用：模拟在死连接上无法写台账时另开一条新鲜连接写 claimed。用完设回 null。
        internal static Func<WorkContext, object> FreshClaimConnHook;

        static int AuditFailStatus(RunState rs, BridgeException bex)
        {
            if (rs.Session != null && (rs.Session.TouchedSelfCommit || rs.Session.TranLost))
            {
                return 504;
            }
            if (rs.Watch != null && rs.Watch.TranMismatch)
            {
                return 504;
            }
            if (rs.Watch != null && rs.Watch.Triggered)
            {
                return 409;
            }
            return bex.Status;
        }

        static void NoteWatchIfTriggered(RunState rs)
        {
            if (rs.Watch != null && rs.Watch.Triggered)
            {
                CoRows.Note(rs.Outer, "self_block_killed=" + rs.Watch.KilledSummary());
            }
        }

        static void MergeStepDetail(RunState rs, ComposeStep step, WorkItem stepItem)
        {
            if (rs.StepDetailMerged || stepItem == null || string.IsNullOrEmpty(stepItem.Detail))
            {
                return;
            }
            rs.StepDetailMerged = true;
            CoRows.Note(rs.Outer, "[" + step.Index.ToString(CultureInfo.InvariantCulture) + "] " + stepItem.Detail);
        }

        static void CollectOutput(RunState rs, ComposeStep step, Dictionary<string, object> resultBody)
        {
            Dictionary<string, object> entry = new Dictionary<string, object>();
            entry["path"] = step.ShortPath;
            if (!string.IsNullOrEmpty(step.As))
            {
                entry["as"] = step.As;
                rs.Named[step.As] = resultBody;
            }
            entry["result"] = resultBody ?? new Dictionary<string, object>();
            rs.Outputs.Add(entry);
            NoteNumber(rs);
        }

        // 当前步骤可能占用了单号时记下。失败的新增、生单不知道走到了哪里，同样按可能占用算（核对过没占的除外）。
        static void NoteNumber(RunState rs)
        {
            WorkItem item = rs.CurStepItem;
            rs.NumberMaySkip = rs.NumberMaySkip || (item != null && DryRunRun.TakesNumber(item.Action) && !item.NumberKept);
        }

        // 预演失败时也提醒已占用的单号：单号不随回滚退回。
        static BridgeException WarnNumber(RunState rs, BridgeException bex)
        {
            NoteNumber(rs);
            return rs.Outer.DryRun && rs.NumberMaySkip
                ? bex.WithWarnings(new List<object> { DryRunRun.NumberMaySkip })
                : bex;
        }

        static void RecordAudit(RunState rs, ComposeStep step, WorkItem stepItem, int status)
        {
            rs.StepAudited = true;
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["path"] = step.ShortPath;
            row["type"] = AuditTypeOf(step, stepItem);
            row["op"] = AuditOpOf(step, stepItem);
            row["status"] = status;
            row["ms"] = (int)ElapsedMs(rs.CurStepStart);
            rs.AuditSteps.Add(row);
        }

        static string AuditTypeOf(ComposeStep step, WorkItem stepItem)
        {
            if (step.IsTestStep)
            {
                return ComposeTestSteps.AuditType;
            }
            WriteRequestInfo info = stepItem != null ? stepItem.WriteInfo : step.PreInfo;
            return info == null || info.Type == null ? "" : info.Type;
        }

        static string AuditOpOf(ComposeStep step, WorkItem stepItem)
        {
            if (step.IsTestStep)
            {
                return ComposeTestSteps.OpOf(step.ShortPath);
            }
            WriteRequestInfo info = stepItem != null ? stepItem.WriteInfo : step.PreInfo;
            return info == null || info.Op == null ? "" : info.Op;
        }

        static Dictionary<string, object> BuildBody(RunState rs)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["steps"] = rs.Outputs;
            if (rs.Outer.DryRun)
            {
                body["dry_run"] = DryRunModes.Rollback;
                body["warnings"] = DryRunRun.Warnings(DryRunModes.Rollback, rs.NumberMaySkip);
            }
            return body;
        }

        internal static void ResetPerStepContext(WorkContext ctx, WorkItem stepItem)
        {
            ctx.Item = stepItem;
            ctx.WfBefore = null;
            ctx.WfNote = null;
            ctx.PermRule = null;
            ctx.PuInitType = null;
            ctx.SaleTaxDom = null;
            ctx.SaleTaxSchema = null;
            ctx.ParityWarnings = null;
            ctx.Projects = null;
        }

        static WorkItem MakeTestStepItem(WorkItem outer, ComposeStep step)
        {
            WorkItem item = new WorkItem();
            item.Config = outer.Config;
            item.Acc = outer.Acc;
            item.Year = outer.Year;
            item.Operator = outer.Operator;
            item.Date = outer.Date;
            item.Path = step.FullPath;
            item.Route = step.FullPath;
            item.Action = ComposeTestSteps.OpOf(step.ShortPath);
            return item;
        }

        static void DropLoginIfNeeded(WorkContext ctx, ComposePlan plan)
        {
            for (int i = 0; i < plan.Steps.Count; i++)
            {
                WorkItem item = plan.Steps[i].Item;
                string sub = item == null ? "" : WorkRun.SubOf(item);
                if (ComposeGuard.IsNoReuseSub(sub))
                {
                    ctx.DropLogin();
                    return;
                }
            }
        }

        static void ClearStepSecrets(ComposePlan plan, RunState rs)
        {
            plan.ClearSecret();
            for (int i = 0; i < plan.Steps.Count; i++)
            {
                if (plan.Steps[i].Item != null)
                {
                    plan.Steps[i].Item.Password = null;
                }
            }
            if (rs != null && rs.CurStepItem != null)
            {
                rs.CurStepItem.Password = null;
            }
        }

        static void StopWatch(RunState rs)
        {
            if (rs != null && rs.Watch != null)
            {
                rs.Watch.Stop();
            }
        }

        static void OuterBegin(object conn)
        {
            Action<object, string> hook = OuterTranHook;
            if (hook != null)
            {
                DryRun.BeforeBegin();
                hook(conn, "begin");
                return;
            }
            CoTrans.Begin(conn);
        }

        static void OuterCommit(object conn)
        {
            Action<object, string> hook = OuterTranHook;
            if (hook != null)
            {
                if (DryRun.Active)
                {
                    throw DryRun.AtCommit(conn);
                }
                IdemMark.AtCommit(conn);
                hook(conn, "commit");
                return;
            }
            CoTrans.CommitSeen(conn);
        }

        static void OuterRollback(object conn)
        {
            Action<object, string> hook = OuterTranHook;
            if (hook != null)
            {
                hook(conn, "rollback");
                return;
            }
            CoTrans.Rollback(conn);
        }

        static void QuietOuterRollback(object conn)
        {
            try
            {
                OuterRollback(conn);
            }
            catch (Exception)
            {
            }
        }

        // 失守路径若组合自身 SPID 已被 KILL，请求连接已死，必须另开一条新鲜连接写 claimed；
        // 否则若连接上仍有残留事务（transaction_id 已变或 @@TRANCOUNT >= 2），先安静回滚再写 claimed。
        static void CleanupAndClaimLost(WorkContext ctx, RunState rs)
        {
            if (rs.Watch != null && rs.Watch.KilledSelf)
            {
                ClaimLostOnFresh(ctx, rs.Conn);
                return;
            }
            if (TryTranCount(rs.Conn) > 0)
            {
                QuietOuterRollback(rs.Conn);
            }
            IdemMark.ClaimLost(rs.Conn);
        }

        static void ClaimLostOnFresh(WorkContext ctx, object fallbackConn)
        {
            if (IdemMark.Current == null)
            {
                return;
            }
            object fresh = OpenFreshClaimConn(ctx);
            if (fresh == null)
            {
                IdemMark.ClaimLost(fallbackConn);
                return;
            }
            try
            {
                IdemMark.ClaimLost(fresh);
            }
            finally
            {
                if (FreshClaimConnHook == null)
                {
                    AdoXml.Close(fresh);
                }
            }
        }

        static object OpenFreshClaimConn(WorkContext ctx)
        {
            try
            {
                Func<WorkContext, object> hook = FreshClaimConnHook;
                if (hook != null)
                {
                    return hook(ctx);
                }
                return ctx == null ? null : ctx.OpenFresh();
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static string StepLabel(int index, string shortPath)
        {
            return "第 " + (index + 1).ToString(CultureInfo.InvariantCulture) + " 步（" + (shortPath ?? "") + "）";
        }

        static bool TryTranIntact(RunState rs)
        {
            try
            {
                return Compose.IsTranIntact(rs.Conn, rs.Session);
            }
            catch (Exception)
            {
                return false;
            }
        }

        static int TryTranCount(object conn)
        {
            try
            {
                return Compose.ReadTranCount(conn);
            }
            catch (Exception)
            {
                return -1;
            }
        }

        static string TryTranCountText(object conn)
        {
            int n = TryTranCount(conn);
            return n >= 0 ? n.ToString(CultureInfo.InvariantCulture) : "";
        }

        static ComposeSessionInfo TrySessionInfo(object conn)
        {
            try
            {
                return Compose.ReadSessionInfo(conn);
            }
            catch (Exception)
            {
                return null;
            }
        }

        static BridgeException ResultAsError(ApiResult res)
        {
            if (res == null)
            {
                return new BridgeException(500, "internal", "步骤未返回结果");
            }
            string msg = Requests.Field(res.Body, "message") as string ?? res.AuditMessage;
            BridgeException ex = new BridgeException(res.Status, res.Code ?? "internal", msg ?? "");
            CopyErrorExtras(res.Body, ex);
            return ex;
        }

        static void CopyErrorExtras(Dictionary<string, object> body, BridgeException ex)
        {
            if (body == null)
            {
                return;
            }
            string field = Requests.Field(body, "field") as string;
            if (!string.IsNullOrEmpty(field))
            {
                ex.WithField(field);
            }
            string hint = Requests.Field(body, "hint") as string;
            if (!string.IsNullOrEmpty(hint))
            {
                ex.WithHint(hint);
            }
            Dictionary<string, object> detail = Requests.Field(body, "detail") as Dictionary<string, object>;
            if (detail != null)
            {
                ex.WithDetail(detail);
            }
        }

        static BridgeException ToBridge(Exception ex)
        {
            BridgeException bex = ex as BridgeException;
            return bex != null ? bex : new BridgeException(500, "internal", ex == null ? "内部错误" : ex.Message);
        }

        static long ElapsedMs(long startTicks)
        {
            long ms = (DateTime.UtcNow.Ticks - startTicks) / TimeSpan.TicksPerMillisecond;
            return ms < 0 ? 0 : ms;
        }

        static void AddLocks(HashSet<string> set, string[] keys)
        {
            for (int i = 0; keys != null && i < keys.Length; i++)
            {
                if (!string.IsNullOrEmpty(keys[i]))
                {
                    set.Add(keys[i]);
                }
            }
        }
    }
}
