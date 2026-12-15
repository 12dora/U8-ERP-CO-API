using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;
using System.Threading;

namespace U8Co
{
    // 账套维护任务请求参数（经 AccountOpsRoute 解析校验）。
    internal sealed class AccountOpRequest
    {
        public string Action;
        public string Source;
        public string Target;
        public string JobId;
        public string Name;
        public bool DryRun;
        public string[] KeepOperators = new string[0];
        public string Caller;
    }

    // 账套维护入口编排：负责 dry_run 同步预演、异步后台任务（断开不中断）、失败任务清理、收编与列表读取。
    internal static class AccountOpsRunner
    {
        static readonly object WorkerGate = new object();
        static Thread _activeWorker;

        // 服务停止时等待正在运行的后台维护线程（最多等待 timeoutMs），避免中途强杀 RESTORE。
        public static void WaitForIdle(int timeoutMs)
        {
            Thread worker;
            lock (WorkerGate)
            {
                worker = _activeWorker;
            }
            if (worker != null && worker.IsAlive)
            {
                try
                {
                    worker.Join(timeoutMs);
                }
                catch (Exception)
                {
                }
            }
        }

        public static Dictionary<string, object> StartOrDryRun(BridgeConfig cfg, AccountOpRequest req)
        {
            AccountRange.CheckTargetAllowed(cfg, req.Target);
            if (req.Action == "copy")
            {
                if (string.Equals(req.Source, req.Target, StringComparison.Ordinal))
                {
                    throw BridgeException.BadField("target", "来源账套与目标账套不能相同");
                }
                if (!string.IsNullOrEmpty(req.Name))
                {
                    req.Name = AccountNamePolicy.ValidateRequestName(cfg.AccountOps, req.Name, 0);
                }
            }
            if (req.DryRun)
            {
                return RunDrySynchronously(cfg, req);
            }
            return StartAsyncJob(cfg, req, null);
        }

        public static Dictionary<string, object> CleanupJob(BridgeConfig cfg, AccountOpRequest req)
        {
            AccountOpsConfig ops = cfg == null ? null : cfg.AccountOps;
            if (ops == null || !ops.Enabled)
            {
                throw new BridgeException(403, "feature_disabled", "账套维护功能未启用");
            }
            AccountJob srcJob = AccountJobStore.Load(req.JobId);
            AccountJob newerSuccess = srcJob == null
                ? null
                : AccountJobStore.FindNewerSucceededJob(srcJob.Target, srcJob.UpdatedAt);
            AccountJobStore.ValidateJobForCleanup(srcJob, newerSuccess, null);
            AccountRange.CheckTargetAllowed(cfg, srcJob.Target);
            req.Target = srcJob.Target;
            req.Source = srcJob.Source;
            if (req.DryRun)
            {
                return RunCleanupDry(cfg, req, srcJob);
            }
            return StartAsyncJob(cfg, req, srcJob);
        }

        public static Dictionary<string, object> Adopt(BridgeConfig cfg, AccountOpRequest req)
        {
            AccountRange.CheckTargetAllowed(cfg, req.Target);
            if (string.Equals(req.Source, req.Target, StringComparison.Ordinal))
            {
                throw BridgeException.BadField("source", "来源账套与目标账套不能相同");
            }
            string connStr = AccConnStore.ResolveServerConn(cfg, PreferredAcc(req));
            string lockId = "adopt_" + req.Target + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            AcquireOrBusy(lockId);
            try
            {
                return ExecuteAdopt(connStr, cfg.AccountOps, req);
            }
            finally
            {
                AccountJobStore.Release(lockId);
            }
        }

        public static Dictionary<string, object> ListMarked(BridgeConfig cfg)
        {
            AccountOpsConfig ops = cfg == null ? null : cfg.AccountOps;
            if (ops == null || !ops.Enabled)
            {
                throw new BridgeException(403, "feature_disabled", "账套维护功能未启用");
            }
            string connStr = AccConnStore.ResolveServerConn(cfg, null);
            using (SqlConnection conn = AccountSqlExec.Open(connStr))
            {
                List<Dictionary<string, object>> items = AccountSqlRead.ListMarkedAccounts(conn, ops);
                Dictionary<string, object> body = new Dictionary<string, object>();
                body["ok"] = true;
                body["items"] = items;
                return body;
            }
        }

        static Dictionary<string, object> ExecuteAdopt(string connStr, AccountOpsConfig ops, AccountOpRequest req)
        {
            using (SqlConnection conn = AccountSqlExec.Open(connStr))
            {
                AccountSqlExec.AcquireAppLock(conn, ops);
                try
                {
                    AccountSqlExec.CheckSysAdmin(conn, ops);
                    AccountSourceInfo srcInfo = AccountSqlExec.LoadAccountInfo(conn, ops, req.Source);
                    AccountSourceInfo targetInfo = AccountSqlExec.LoadAccountInfo(conn, ops, req.Target);
                    AccountSqlRead.CheckNoLaneSession(conn, ops, req.Target, targetInfo.DataDb, targetInfo.MetaDb);
                    if (AccountSqlRead.ReadMarker(conn, ops, targetInfo.DataDb, req.Target) != null)
                    {
                        throw new BridgeException(409, "state_mismatch", "目标账套已带测试账套标记，不能重复收编");
                    }
                    RestoreHistoryRecord hist = AccountSqlRead.QueryLatestRestoreHistory(conn, ops, targetInfo.DataDb);
                    ProvenanceProof proof = AccountRowGuard.VerifyAdoptProvenance(
                        targetInfo.DataDb, req.Target, req.Source, hist);
                    int nameMaxLen = AccountSqlExec.QueryAccountNameMaxLength(conn, null, ops);
                    string testName = AccountNamePolicy.ResolveForAdopt(ops, srcInfo.Acc, srcInfo.Name, req.Target, nameMaxLen);
                    AccountMarkerInfo marker = NewMarker(req.Target, req.Source, req.Caller, DateTime.UtcNow, req.Caller);
                    marker.ProvenanceKind = proof.Kind;
                    marker.ProvenanceDetail = proof.Detail;
                    // 先写标记再改名；若改名失败尽力撤回标记，避免留下已改名但无标记的孤立账套。
                    AccountSqlRead.WriteMarker(conn, ops, marker, targetInfo.DataDb);
                    try
                    {
                        AccountOpsTxn.RunAdoptRename(conn, ops, req.Target, testName);
                    }
                    catch (Exception)
                    {
                        AccountSqlRead.TryDeleteMarker(conn, ops, targetInfo.DataDb, req.Target);
                        throw;
                    }
                    targetInfo.Name = testName;
                    return AdoptBody(targetInfo, marker, proof);
                }
                finally
                {
                    AccountSqlExec.ReleaseAppLock(conn, ops);
                }
            }
        }

        static Dictionary<string, object> AdoptBody(
            AccountSourceInfo targetInfo, AccountMarkerInfo marker, ProvenanceProof proof)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["target"] = targetInfo.Acc;
            body["source"] = marker.SourceAcc;
            body["name"] = targetInfo.Name;
            body["data_db"] = targetInfo.DataDb;
            body["meta_db"] = targetInfo.MetaDb;
            body["marker_table"] = targetInfo.DataDb + ".dbo." + AccountSql.MarkerTable;
            body["adopted_at"] = marker.CreatedAt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            body["provenance"] = proof.ToDict();
            return body;
        }

        static Dictionary<string, object> RunDrySynchronously(BridgeConfig cfg, AccountOpRequest req)
        {
            string connStr = AccConnStore.ResolveServerConn(cfg, PreferredAcc(req));
            string lockId = "dry_" + req.Action + "_" + req.Target + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            AcquireOrBusy(lockId);
            AccountJob job = NewJob(lockId, req);
            try
            {
                AccountPlan plan = AccountOpsPipeline.Execute(connStr, cfg.AccountOps, req, job, true);
                return DryRunBody(req, plan, job);
            }
            finally
            {
                AccountJobStore.Release(lockId);
            }
        }

        static Dictionary<string, object> RunCleanupDry(BridgeConfig cfg, AccountOpRequest req, AccountJob srcJob)
        {
            string connStr = AccConnStore.ResolveServerConn(cfg, PreferredAcc(req));
            string lockId = "dry_cleanup_" + srcJob.Target + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            AcquireOrBusy(lockId);
            AccountJob job = NewJob(lockId, req);
            try
            {
                AccountPlan plan = AccountOpsCleanup.RunJobCleanup(connStr, cfg.AccountOps, srcJob, job, true);
                return DryRunBody(req, plan, job);
            }
            finally
            {
                AccountJobStore.Release(lockId);
            }
        }

        static Dictionary<string, object> DryRunBody(AccountOpRequest req, AccountPlan plan, AccountJob job)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["dry_run"] = true;
            body["action"] = req.Action;
            if (!string.IsNullOrEmpty(plan.Source))
            {
                body["source"] = plan.Source;
            }
            if (!string.IsNullOrEmpty(plan.SourceJobId))
            {
                body["source_job_id"] = plan.SourceJobId;
            }
            body["target"] = plan.Target;
            body["rowcount_ok"] = true;
            body["plan"] = plan.ToDict();
            body["steps"] = StepsList(job.Steps);
            return body;
        }

        static Dictionary<string, object> StartAsyncJob(BridgeConfig cfg, AccountOpRequest req, AccountJob cleanupSrcJob)
        {
            string connStr = AccConnStore.ResolveServerConn(cfg, PreferredAcc(req));
            string jobId = AccountJobStore.NewJobId(req.Action, req.Target);
            AcquireOrBusy(jobId);
            AccountJob job = NewJob(jobId, req);
            try
            {
                AccountJobStore.Save(job, true);
                AccountJobStore.AuditJobEvent("account_ops_start", job, "");
                SpawnWorker(connStr, cfg.AccountOps, req, job, cleanupSrcJob);
            }
            catch (Exception)
            {
                AccountJobStore.Release(jobId);
                throw;
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["job_id"] = job.Id;
            body["status"] = AccountJobStore.Running;
            body["action"] = job.Action;
            if (!string.IsNullOrEmpty(job.Source))
            {
                body["source"] = job.Source;
            }
            if (cleanupSrcJob != null)
            {
                body["source_job_id"] = cleanupSrcJob.Id;
            }
            body["target"] = job.Target;
            return body;
        }

        static string PreferredAcc(AccountOpRequest req)
        {
            if (req == null)
            {
                return null;
            }
            return !string.IsNullOrEmpty(req.Source) ? req.Source : req.Target;
        }

        static void SpawnWorker(
            string connStr, AccountOpsConfig ops, AccountOpRequest req, AccountJob job, AccountJob cleanupSrcJob)
        {
            Thread worker = new Thread(new ThreadStart(delegate
            {
                RunBackground(connStr, ops, req, job, cleanupSrcJob);
            }));
            worker.IsBackground = true;
            worker.Name = "u8co-acct-" + job.Target;
            lock (WorkerGate)
            {
                _activeWorker = worker;
            }
            worker.Start();
        }

        static void RunBackground(
            string connStr, AccountOpsConfig ops, AccountOpRequest req, AccountJob job, AccountJob cleanupSrcJob)
        {
            try
            {
                AccountPlan plan = cleanupSrcJob != null
                    ? AccountOpsCleanup.RunJobCleanup(connStr, ops, cleanupSrcJob, job, false)
                    : AccountOpsPipeline.Execute(connStr, ops, req, job, false);
                job.Status = AccountJobStore.Succeeded;
                job.FinishedAt = AccountJobStore.UtcNow();
                job.Plan = plan.ToDict();
                job.Result = BuildResult(plan);
                AccountJobStore.Save(job, false);
                AccountJobStore.AuditJobEvent("account_ops_done", job, "");
            }
            catch (Exception ex)
            {
                RecordFailure(job, ex);
            }
            finally
            {
                lock (WorkerGate)
                {
                    if (ReferenceEquals(_activeWorker, Thread.CurrentThread))
                    {
                        _activeWorker = null;
                    }
                }
                AccountJobStore.Release(job.Id);
            }
        }

        static void RecordFailure(AccountJob job, Exception ex)
        {
            string code;
            string message;
            AccountRowGuard.ClassifyUserError(ex, out code, out message);
            job.Status = AccountJobStore.Failed;
            job.FinishedAt = AccountJobStore.UtcNow();
            job.ErrorCode = code;
            job.ErrorMessage = message;
            job.Cleanup = AccountJobStore.BuildCleanupState(job, "");
            try
            {
                AccountJobStore.Save(job, false);
                AccountJobStore.AuditJobEvent("account_ops_failed", job, code + ": " + (ex.Message ?? ""));
            }
            catch (Exception)
            {
            }
        }

        static void AcquireOrBusy(string lockId)
        {
            string busyId;
            if (!AccountJobStore.TryAcquire(lockId, out busyId))
            {
                Dictionary<string, object> detail = new Dictionary<string, object>();
                detail["active_job_id"] = busyId;
                throw new BridgeException(409, "job_busy", "已有账套维护任务正在执行，同一时刻只允许一个任务").WithDetail(detail);
            }
        }

        static AccountJob NewJob(string jobId, AccountOpRequest req)
        {
            AccountJob job = new AccountJob();
            job.Id = jobId;
            job.Action = req.Action;
            job.Status = AccountJobStore.Running;
            job.Source = req.Source ?? "";
            job.Target = req.Target ?? "";
            job.Caller = req.Caller ?? "";
            job.CreatedAt = AccountJobStore.UtcNow();
            job.UpdatedAt = job.CreatedAt;
            return job;
        }

        internal static AccountMarkerInfo NewMarker(
            string target, string source, string createdBy, DateTime createdAt, string updatedBy)
        {
            AccountMarkerInfo m = new AccountMarkerInfo();
            m.Version = AccountSql.MarkerVersion;
            m.TargetAcc = target;
            m.SourceAcc = source;
            m.CreatedAt = createdAt;
            m.UpdatedAt = DateTime.UtcNow;
            m.CreatedBy = string.IsNullOrEmpty(createdBy) ? "bridge" : createdBy;
            m.UpdatedBy = string.IsNullOrEmpty(updatedBy) ? "bridge" : updatedBy;
            return m;
        }

        static Dictionary<string, object> BuildResult(AccountPlan plan)
        {
            Dictionary<string, object> res = new Dictionary<string, object>();
            res["action"] = plan.Action;
            res["target"] = plan.Target;
            if (!string.IsNullOrEmpty(plan.Source))
            {
                res["source"] = plan.Source;
            }
            if (!string.IsNullOrEmpty(plan.SourceJobId))
            {
                res["source_job_id"] = plan.SourceJobId;
            }
            if (!string.IsNullOrEmpty(plan.SystemBakPath))
            {
                res["system_backup"] = plan.SystemBakPath;
            }
            if (plan.MissingRestoreHistoryDbs != null && plan.MissingRestoreHistoryDbs.Length > 0)
            {
                res["msdb_restore_history_missing"] = plan.MissingRestoreHistoryDbs;
            }
            res["ufsystem_rows"] = plan.RowCounts;
            return res;
        }

        static List<object> StepsList(List<AccountJobStep> steps)
        {
            List<object> list = new List<object>(steps.Count);
            for (int i = 0; i < steps.Count; i++)
            {
                list.Add(steps[i].ToDict());
            }
            return list;
        }
    }
}
