using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;

namespace U8Co
{
    // 账套删除与失败任务产物清理流水线（证明依据 = 目标库标记 或 失败/中断任务记录 + 名称匹配；未记录的产物绝不删除）。
    internal static class AccountOpsCleanup
    {
        sealed class CleanupCtx
        {
            public SqlConnection Conn;
            public AccountOpsConfig Ops;
            public AccountPlan Plan;
            public AccountJob Job;
            public bool DryRun;
            public bool VerifiedByMarker;
            public string MarkerDataDb = "";
            public AccountJob RecoveredJob;
            public List<AccountDbProof> VerifiedProofs = new List<AccountDbProof>();
        }

        public static AccountPlan RunDelete(
            string connStr, AccountOpsConfig ops, AccountOpRequest req, AccountJob job, bool dryRun)
        {
            AccountPlan plan = new AccountPlan();
            plan.Action = "delete";
            plan.Target = req.Target;
            using (SqlConnection conn = AccountSqlExec.Open(connStr))
            {
                AccountSqlExec.AcquireAppLock(conn, ops);
                try
                {
                    CleanupCtx cc = NewCtx(conn, ops, plan, job, dryRun);
                    AccountOpsPipeline.RunStep(job, dryRun, "preflight", delegate
                    {
                        PreflightDelete(cc, req);
                        return "target=" + plan.Target + " dbs=" + string.Join(",", plan.DropDatabases);
                    });
                    ExecuteCleanupBody(cc);
                    return plan;
                }
                finally
                {
                    AccountSqlExec.ReleaseAppLock(conn, ops);
                }
            }
        }

        public static AccountPlan RunJobCleanup(
            string connStr, AccountOpsConfig ops, AccountJob srcJob, AccountJob job, bool dryRun)
        {
            AccountPlan plan = new AccountPlan();
            plan.Action = "cleanup";
            plan.Target = srcJob.Target;
            plan.Source = srcJob.Source;
            plan.SourceJobId = srcJob.Id;
            using (SqlConnection conn = AccountSqlExec.Open(connStr))
            {
                AccountSqlExec.AcquireAppLock(conn, ops);
                try
                {
                    CleanupCtx cc = NewCtx(conn, ops, plan, job, dryRun);
                    cc.RecoveredJob = srcJob;
                    AccountOpsPipeline.RunStep(job, dryRun, "preflight", delegate
                    {
                        AccountSqlExec.CheckSysAdmin(conn, ops);
                        BuildPlanFromArtifacts(cc, srcJob);
                        return "source_job=" + srcJob.Id + " dbs=" + string.Join(",", plan.DropDatabases);
                    });
                    ExecuteCleanupBody(cc);
                    return plan;
                }
                finally
                {
                    AccountSqlExec.ReleaseAppLock(conn, ops);
                }
            }
        }

        static CleanupCtx NewCtx(
            SqlConnection conn, AccountOpsConfig ops, AccountPlan plan, AccountJob job, bool dryRun)
        {
            CleanupCtx cc = new CleanupCtx();
            cc.Conn = conn;
            cc.Ops = ops;
            cc.Plan = plan;
            cc.Job = job;
            cc.DryRun = dryRun;
            return cc;
        }

        // 判断复制失败后是否允许自动删库：一旦 UFSystem 事务已尝试提交或已登记提交，绝不允许自动删库，避免留下无库注册。
        internal static bool ShouldAutoCleanupCopyDbs(
            bool isRefresh, bool restoreStarted, bool commitAttempted, AccountJob job)
        {
            if (isRefresh || !restoreStarted || commitAttempted)
            {
                return false;
            }
            if (job == null || job.Artifacts == null || job.Artifacts.UfsystemRegistered)
            {
                return false;
            }
            return job.Artifacts.DatabaseProofs.Count > 0;
        }

        // 复制失败后的同任务自动清理：仅删除本任务 RESTORE 成功后登记了创建证明且实时核对一致的数据库，并标记 CleanedBy=auto。
        public static string TryAutoCleanupCopyDbs(SqlConnection conn, AccountOpsConfig ops, AccountJob job)
        {
            if (!ShouldAutoCleanupCopyDbs(false, true, false, job))
            {
                return "";
            }
            List<string> dropped = new List<string>();
            bool allCleared = true;
            for (int i = 0; i < job.Artifacts.DatabaseProofs.Count; i++)
            {
                if (!TryDropOneProvenDb(conn, ops, job.Target, job.Artifacts.DatabaseProofs[i], dropped))
                {
                    allCleared = false;
                }
            }
            if (allCleared && !job.Artifacts.UfsystemRegistered)
            {
                job.Artifacts.CleanedBy = "auto";
                AccountJobStore.Save(job, false);
            }
            return dropped.Count == 0 ? "" : ("auto_dropped=" + string.Join(",", dropped.ToArray()));
        }

        static bool TryDropOneProvenDb(
            SqlConnection conn, AccountOpsConfig ops, string target, AccountDbProof proof, List<string> dropped)
        {
            try
            {
                AccountSql.AssertDbBelongsToTarget(proof.Name, target);
                AccountDbProof live = AccountSqlRead.QueryDbProof(conn, ops, proof.Name);
                if (live == null)
                {
                    return true;
                }
                if (!AccountRowGuard.MatchesDbProof(proof, live))
                {
                    return false;
                }
                AccountSqlRead.CheckNoLaneSession(conn, ops, target, proof.Name, proof.Name);
                if (AccountSqlExec.DropDatabaseSafe(conn, ops, proof.Name, target))
                {
                    dropped.Add(proof.Name);
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // 删除属于 ops.BackupRoot 之下的 .bak 文件；通过 SQL 宿主机名判断是否同机，远端时如实回报，不静默宣称已删。
        public static string RemoveBackupFiles(SqlConnection conn, AccountOpsConfig ops, string[] paths)
        {
            if (paths == null || paths.Length == 0)
            {
                return "none";
            }
            bool localSql = IsSqlHostSameMachine(conn, ops);
            int removed = 0;
            int remoteLeft = 0;
            for (int i = 0; i < paths.Length; i++)
            {
                if (!IsSafeBackupPath(ops.BackupRoot, paths[i]))
                {
                    continue;
                }
                if (localSql)
                {
                    if (TryDeleteLocal(paths[i]))
                    {
                        removed++;
                    }
                }
                else if (AccountSqlExec.FileExistsOnSqlHost(conn, ops, paths[i]))
                {
                    remoteLeft++;
                }
            }
            return remoteLeft > 0
                ? ("remote_sql_left=" + remoteLeft)
                : ("removed=" + removed);
        }

        // 向当前 SQL 连接查询宿主机 NetBIOS 名并与本机比对，判定 SQL Server 与桥是否同机（不依赖 DataSource 写法）。
        internal static bool IsSqlHostSameMachine(SqlConnection conn, AccountOpsConfig ops)
        {
            if (conn == null)
            {
                return false;
            }
            try
            {
                int timeout = ops != null && ops.ShortTimeoutSeconds > 0 ? ops.ShortTimeoutSeconds : 30;
                using (SqlCommand cmd = AccountSqlExec.Cmd(
                    conn, null, "SELECT CAST(SERVERPROPERTY('ComputerNamePhysicalNetBIOS') AS nvarchar(128));", timeout))
                {
                    object val = cmd.ExecuteScalar();
                    if (val == null || val is DBNull)
                    {
                        return false;
                    }
                    return IsSameSqlHost(Convert.ToString(val, CultureInfo.InvariantCulture), Environment.MachineName);
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static bool IsSameSqlHost(string sqlHostNetBios, string bridgeMachineName)
        {
            string sqlHost = (sqlHostNetBios ?? "").Trim();
            string bridgeHost = (bridgeMachineName ?? "").Trim();
            if (sqlHost.Length == 0 || bridgeHost.Length == 0)
            {
                return false;
            }
            return string.Equals(sqlHost, bridgeHost, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsSafeBackupPath(string backupRoot, string path)
        {
            if (string.IsNullOrEmpty(backupRoot) || string.IsNullOrEmpty(path))
            {
                return false;
            }
            string root = backupRoot.Trim().Replace('/', '\\').TrimEnd('\\') + "\\";
            string clean = path.Trim().Replace('/', '\\');
            if (clean.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                return false;
            }
            return clean.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                && clean.EndsWith(".bak", StringComparison.OrdinalIgnoreCase);
        }

        static void PreflightDelete(CleanupCtx cc, AccountOpRequest req)
        {
            AccountSqlExec.CheckSysAdmin(cc.Conn, cc.Ops);
            AccountSourceInfo info = AccountSqlExec.TryLoadAccountInfo(cc.Conn, cc.Ops, req.Target);
            if (info != null && AccountSqlExec.IsDbOnline(cc.Conn, cc.Ops, info.DataDb))
            {
                AccountMarkerInfo marker = AccountSqlRead.ReadMarker(cc.Conn, cc.Ops, info.DataDb, req.Target);
                if (marker != null)
                {
                    cc.VerifiedByMarker = true;
                    cc.MarkerDataDb = info.DataDb;
                    PopulateMarkedDeletePlan(cc, info, marker);
                    return;
                }
            }
            AccountJob rec = AccountJobStore.FindRecoverableJob(req.Target);
            if (rec == null)
            {
                throw new BridgeException(403, "account_not_marked", "目标账套未携带测试账套标记，且无待清理的维护任务记录");
            }
            cc.RecoveredJob = rec;
            cc.Plan.SourceJobId = rec.Id;
            BuildPlanFromArtifacts(cc, rec);
        }

        static void PopulateMarkedDeletePlan(CleanupCtx cc, AccountSourceInfo targetInfo, AccountMarkerInfo marker)
        {
            AccountSqlRead.CheckNoLaneSession(cc.Conn, cc.Ops, targetInfo.Acc, targetInfo.DataDb, targetInfo.MetaDb);
            cc.Plan.Source = marker.SourceAcc;
            cc.Plan.AccountName = targetInfo.Name;
            cc.Plan.BeginYear = targetInfo.BeginYear;
            cc.Plan.DropDatabases = ExistingTargetDbs(
                cc.Conn, cc.Ops, targetInfo.Acc, new string[] { targetInfo.DataDb, targetInfo.MetaDb });
            cc.Plan.DropFiles = CollectDropFiles(cc.Conn, cc.Ops, cc.Plan.DropDatabases);
            cc.Plan.CleanUfsystem = true;
            cc.Job.Source = cc.Plan.Source;
            cc.Job.Plan = cc.Plan.ToDict();
        }

        static void BuildPlanFromArtifacts(CleanupCtx cc, AccountJob srcJob)
        {
            AccountMarkerInfo liveMarker = TryReadLiveMarker(cc.Conn, cc.Ops, srcJob.Target);
            AccountJob newerSuccess = AccountJobStore.FindNewerSucceededJob(srcJob.Target, srcJob.UpdatedAt);
            AccountJobStore.ValidateJobForCleanup(srcJob, newerSuccess, liveMarker);
            List<string> verifiedDbs = VerifyRecordedDbProofs(cc, srcJob);
            string[] existingDbs = verifiedDbs.ToArray();
            string d0 = existingDbs.Length > 0 ? existingDbs[0] : "";
            string d1 = existingDbs.Length > 1 ? existingDbs[1] : "";
            AccountSqlRead.CheckNoLaneSession(cc.Conn, cc.Ops, srcJob.Target, d0, d1);
            cc.Plan.Source = srcJob.Source;
            cc.Plan.DropDatabases = existingDbs;
            cc.Plan.DropFiles = CollectDropFiles(cc.Conn, cc.Ops, existingDbs);
            cc.Plan.CleanupBackupFiles = FilterSafeBackups(cc.Ops.BackupRoot, srcJob.Artifacts.BackupFiles);
            cc.Plan.CleanUfsystem = srcJob.Artifacts.UfsystemRegistered;
            cc.Job.Source = cc.Plan.Source;
            cc.Job.Plan = cc.Plan.ToDict();
        }

        static AccountMarkerInfo TryReadLiveMarker(SqlConnection conn, AccountOpsConfig ops, string target)
        {
            AccountSourceInfo info = AccountSqlExec.TryLoadAccountInfo(conn, ops, target);
            if (info == null || !AccountSqlExec.IsDbOnline(conn, ops, info.DataDb))
            {
                return null;
            }
            return AccountSqlRead.ReadMarker(conn, ops, info.DataDb, target);
        }

        static List<string> VerifyRecordedDbProofs(CleanupCtx cc, AccountJob srcJob)
        {
            List<string> verified = new List<string>();
            List<string> missingHistory = new List<string>();
            cc.VerifiedProofs.Clear();
            List<AccountDbProof> proofs = srcJob.Artifacts.DatabaseProofs;
            for (int i = 0; i < proofs.Count; i++)
            {
                AccountDbProof p = proofs[i];
                AccountSql.AssertDbBelongsToTarget(p.Name, srcJob.Target);
                AccountDbProof live = AccountSqlRead.QueryDbProof(cc.Conn, cc.Ops, p.Name);
                if (live == null)
                {
                    continue;
                }
                if (!AccountRowGuard.MatchesDbProof(p, live))
                {
                    throw new BridgeException(
                        409, "state_mismatch", "数据库 " + p.Name + " 的创建证明与任务记录不匹配，拒绝按旧任务记录删除");
                }
                if (AccountRowGuard.IsRestoreHistoryPurged(p, live))
                {
                    missingHistory.Add(p.Name);
                }
                verified.Add(p.Name);
                cc.VerifiedProofs.Add(p);
            }
            cc.Plan.MissingRestoreHistoryDbs = missingHistory.ToArray();
            return verified;
        }

        static void ExecuteCleanupBody(CleanupCtx cc)
        {
            if (cc.Plan.CleanUfsystem)
            {
                AccountOpsPipeline.RunStep(cc.Job, cc.DryRun, cc.DryRun ? "ufsystem_dry_run" : "ufsystem_delete", delegate
                {
                    AccountOpsTxn.RunDelete(cc.Conn, cc.Ops, cc.Plan, cc.DryRun);
                    return cc.DryRun ? "rollback_ok" : "committed";
                });
            }
            if (cc.DryRun)
            {
                return;
            }
            ExecuteRealDropAndFiles(cc);
            if (cc.RecoveredJob != null)
            {
                cc.RecoveredJob.Artifacts.CleanedBy = cc.Job.Id;
                AccountJobStore.Save(cc.RecoveredJob, false);
            }
        }

        static void ExecuteRealDropAndFiles(CleanupCtx cc)
        {
            if (cc.Plan.DropDatabases.Length > 0)
            {
                AccountOpsPipeline.RunStep(cc.Job, false, "drop_target_dbs", delegate
                {
                    string d0 = cc.Plan.DropDatabases[0];
                    string d1 = cc.Plan.DropDatabases.Length > 1 ? cc.Plan.DropDatabases[1] : "";
                    AccountSqlRead.CheckNoLaneSession(cc.Conn, cc.Ops, cc.Plan.Target, d0, d1);
                    RecheckDropAuthorization(cc);
                    for (int i = 0; i < cc.Plan.DropDatabases.Length; i++)
                    {
                        AccountSqlExec.DropDatabaseSafe(cc.Conn, cc.Ops, cc.Plan.DropDatabases[i], cc.Plan.Target);
                    }
                    return "dropped=" + string.Join(",", cc.Plan.DropDatabases);
                });
            }
            if (cc.Plan.CleanupBackupFiles.Length > 0)
            {
                AccountOpsPipeline.RunStep(cc.Job, false, "cleanup_backup_files", delegate
                {
                    return RemoveBackupFiles(cc.Conn, cc.Ops, cc.Plan.CleanupBackupFiles);
                });
            }
        }

        static void RecheckDropAuthorization(CleanupCtx cc)
        {
            if (cc.VerifiedByMarker)
            {
                if (!string.IsNullOrEmpty(cc.MarkerDataDb)
                    && AccountSqlRead.ReadMarker(cc.Conn, cc.Ops, cc.MarkerDataDb, cc.Plan.Target) == null)
                {
                    throw new BridgeException(403, "account_not_marked", "删库前复核目标账套标记失败");
                }
                return;
            }
            for (int i = 0; i < cc.VerifiedProofs.Count; i++)
            {
                AccountDbProof p = cc.VerifiedProofs[i];
                AccountDbProof live = AccountSqlRead.QueryDbProof(cc.Conn, cc.Ops, p.Name);
                if (live != null && !AccountRowGuard.MatchesDbProof(p, live))
                {
                    throw new BridgeException(409, "state_mismatch", "删库前复核数据库创建证明失败：" + p.Name);
                }
            }
        }

        static string[] ExistingTargetDbs(SqlConnection conn, AccountOpsConfig ops, string target, string[] candidates)
        {
            List<string> list = new List<string>();
            for (int i = 0; i < candidates.Length; i++)
            {
                string db = candidates[i];
                if (string.IsNullOrEmpty(db))
                {
                    continue;
                }
                AccountSql.AssertDbBelongsToTarget(db, target);
                if (AccountSqlRead.DbId(conn, ops, db) > 0)
                {
                    list.Add(db);
                }
            }
            return list.ToArray();
        }

        static string[] CollectDropFiles(SqlConnection conn, AccountOpsConfig ops, string[] dbs)
        {
            List<string> files = new List<string>();
            for (int i = 0; i < dbs.Length; i++)
            {
                DbFileMeta[] metas = AccountSqlExec.ReadDbFiles(conn, ops, dbs[i]);
                for (int j = 0; j < metas.Length; j++)
                {
                    files.Add(metas[j].PhysicalName);
                }
            }
            return files.ToArray();
        }

        static string[] FilterSafeBackups(string backupRoot, List<string> paths)
        {
            List<string> safe = new List<string>();
            for (int i = 0; paths != null && i < paths.Count; i++)
            {
                if (IsSafeBackupPath(backupRoot, paths[i]))
                {
                    safe.Add(paths[i]);
                }
            }
            return safe.ToArray();
        }

        static bool TryDeleteLocal(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                    return true;
                }
            }
            catch (Exception)
            {
            }
            return false;
        }
    }
}
