using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Diagnostics;

namespace U8Co
{
    // 复制 / 刷新流水线的运行上下文，收拢步骤间传递的状态。
    internal sealed class CopyRunCtx
    {
        public string ConnStr;
        public AccountOpsConfig Ops;
        public AccountOpRequest Req;
        public AccountJob Job;
        public bool IsRefresh;
        public bool DryRun;
        public AccountPlan Plan;
        public AccountMarkerInfo ExistingMarker;
        public string[] SelfPaths = new string[0];
        public string PrevDataOwner = "";
        public string PrevMetaOwner = "";
        public string PrevDataDb = "";
        public string PrevMetaDb = "";
        public List<IdentityRow> StagedIdentity;
        public bool RestoreStarted;
    }

    // 复制 / 刷新 / 删除 / 清理的逐步流水线执行器（每步记耗时、产物与审计事件）。
    internal static class AccountOpsPipeline
    {
        public static AccountPlan Execute(
            string connStr, AccountOpsConfig ops, AccountOpRequest req, AccountJob job, bool dryRun)
        {
            if (req.Action == "delete")
            {
                return AccountOpsCleanup.RunDelete(connStr, ops, req, job, dryRun);
            }
            CopyRunCtx rc = new CopyRunCtx();
            rc.ConnStr = connStr;
            rc.Ops = ops;
            rc.Req = req;
            rc.Job = job;
            rc.IsRefresh = req.Action == "refresh";
            rc.DryRun = dryRun;
            return RunCopyOrRefresh(rc);
        }

        static AccountPlan RunCopyOrRefresh(CopyRunCtx rc)
        {
            using (SqlConnection conn = AccountSqlExec.Open(rc.ConnStr))
            {
                AccountSqlExec.AcquireAppLock(conn, rc.Ops);
                try
                {
                    RunStep(rc.Job, rc.DryRun, "preflight", delegate
                    {
                        PreflightCopyOrRefresh(conn, rc);
                        return "source=" + rc.Plan.Source + " target=" + rc.Plan.Target + " begin_year=" + rc.Plan.BeginYear;
                    });
                    if (rc.DryRun)
                    {
                        RunCopyDryTail(conn, rc);
                        return rc.Plan;
                    }
                    RunRealCopyOrRefresh(conn, rc);
                    return rc.Plan;
                }
                finally
                {
                    AccountSqlExec.ReleaseAppLock(conn, rc.Ops);
                }
            }
        }

        static void RunRealCopyOrRefresh(SqlConnection conn, CopyRunCtx rc)
        {
            try
            {
                RunBackupAndStage(conn, rc);
                RunInspectBackupFiles(conn, rc);
                RunRestoreAndRegister(conn, rc);
            }
            catch (Exception)
            {
                bool commitAttempted = rc.Plan != null && rc.Plan.UfsystemCommitAttempted;
                if (AccountOpsCleanup.ShouldAutoCleanupCopyDbs(rc.IsRefresh, rc.RestoreStarted, commitAttempted, rc.Job))
                {
                    string auto = AccountOpsCleanup.TryAutoCleanupCopyDbs(conn, rc.Ops, rc.Job);
                    if (auto.Length > 0)
                    {
                        AccountJobStore.AuditJobEvent("account_ops_auto_cleanup", rc.Job, auto);
                    }
                }
                throw;
            }
            finally
            {
                // 无论成功或失败都清理本次产生的临时来源备份文件，避免撑满备份盘。
                AccountOpsCleanup.RemoveBackupFiles(
                    conn, rc.Ops, new string[] { rc.Plan.DataBakPath, rc.Plan.MetaBakPath });
            }
        }

        static void RunCopyDryTail(SqlConnection conn, CopyRunCtx rc)
        {
            RunStep(rc.Job, true, "stage_identity", delegate
            {
                rc.StagedIdentity = AccountSqlExec.StageIdentity(conn, rc.Ops, rc.Plan.Source);
                return "rows=" + rc.StagedIdentity.Count;
            });
            RunStep(rc.Job, true, "ufsystem_dry_run", delegate
            {
                AccountOpsTxn.RunCopyOrRefresh(conn, rc.Ops, rc.Plan, rc.StagedIdentity, rc.IsRefresh, true);
                return "rollback_ok";
            });
        }

        static void RunBackupAndStage(SqlConnection conn, CopyRunCtx rc)
        {
            if (rc.Ops.SystemBackup && !string.IsNullOrEmpty(rc.Plan.SystemBakPath))
            {
                RunStep(rc.Job, false, "system_backup", delegate
                {
                    AccountSqlExec.EnsureSqlDir(conn, rc.Ops, rc.Ops.BackupRoot);
                    AccountSqlExec.ExecBackupOrRestore(conn, rc.Ops, AccountSql.BuildBackupCopyOnlySql("UFSystem", rc.Plan.SystemBakPath));
                    return "ufsystem_copy_only_ok";
                });
            }
            RunStep(rc.Job, false, "source_backup", delegate
            {
                rc.Job.Artifacts.AddBackupFile(rc.Plan.DataBakPath);
                rc.Job.Artifacts.AddBackupFile(rc.Plan.MetaBakPath);
                AccountJobStore.Save(rc.Job, false);
                AccountSqlExec.EnsureSqlDir(conn, rc.Ops, rc.Ops.BackupRoot);
                AccountSqlExec.ExecBackupOrRestore(conn, rc.Ops, AccountSql.BuildBackupCopyOnlySql(rc.Plan.SourceDataDb, rc.Plan.DataBakPath));
                AccountSqlExec.ExecBackupOrRestore(conn, rc.Ops, AccountSql.BuildBackupCopyOnlySql(rc.Plan.SourceMetaDb, rc.Plan.MetaBakPath));
                return "copy_only_ok";
            });
            // UA_Identity 必须在来源库 COPY_ONLY 备份完成后立即读取，确保目标计数器不低于备份镜像内的最大主键。
            RunStep(rc.Job, false, "stage_identity", delegate
            {
                rc.StagedIdentity = AccountSqlExec.StageIdentity(conn, rc.Ops, rc.Plan.Source);
                return "rows=" + rc.StagedIdentity.Count;
            });
        }

        static void RunInspectBackupFiles(SqlConnection conn, CopyRunCtx rc)
        {
            RunStep(rc.Job, false, "inspect_backups", delegate
            {
                AccountNamingSpec naming = AccountCopyData.Current.Naming;
                DbFileMeta[] dataFiles = AccountSqlExec.ReadBackupFileList(conn, rc.Ops, rc.Plan.DataBakPath);
                DbFileMeta[] metaFiles = AccountSqlExec.ReadBackupFileList(conn, rc.Ops, rc.Plan.MetaBakPath);
                rc.Plan.DataMoves = AccountPlanBuilder.BuildMoves(dataFiles, rc.Plan.TargetDir, naming.DataFileBase);
                rc.Plan.MetaMoves = AccountPlanBuilder.BuildMoves(metaFiles, rc.Plan.TargetDir, naming.MetaFileBase);
                string[] allPaths = AccountSqlExec.AllMasterFilePaths(conn, rc.Ops);
                AccountPlanBuilder.AssertNoFileCollision(rc.Plan.DataMoves, allPaths, rc.SelfPaths);
                AccountPlanBuilder.AssertNoFileCollision(rc.Plan.MetaMoves, allPaths, rc.SelfPaths);
                return "files=" + (rc.Plan.DataMoves.Length + rc.Plan.MetaMoves.Length);
            });
        }

        static void RunRestoreAndRegister(SqlConnection conn, CopyRunCtx rc)
        {
            if (rc.IsRefresh)
            {
                RunStep(rc.Job, false, "drop_target_dbs", delegate
                {
                    // 删库前再次校验通道会话与目标标记，避免 TOCTOU。
                    AccountSqlRead.CheckNoLaneSession(conn, rc.Ops, rc.Plan.Target, rc.PrevDataDb, rc.PrevMetaDb);
                    RequireMarker(conn, rc.Ops, rc.PrevDataDb, rc.Plan.Target);
                    AccountSqlExec.DropDatabaseSafe(conn, rc.Ops, rc.PrevDataDb, rc.Plan.Target);
                    AccountSqlExec.DropDatabaseSafe(conn, rc.Ops, rc.PrevMetaDb, rc.Plan.Target);
                    return "dropped=" + rc.PrevDataDb + "," + rc.PrevMetaDb;
                });
            }
            RunStep(rc.Job, false, "restore_dbs", delegate
            {
                rc.Job.Artifacts.TargetDir = rc.Plan.TargetDir;
                AccountJobStore.Save(rc.Job, false);
                rc.RestoreStarted = true;
                RestoreTargetDbs(conn, rc);
                return "restored=" + rc.Plan.TargetDataDb + "," + rc.Plan.TargetMetaDb;
            });
            RunStep(rc.Job, false, "write_marker", delegate
            {
                WriteTargetMarker(conn, rc);
                rc.Job.Artifacts.MarkerWritten = true;
                AccountJobStore.Save(rc.Job, false);
                return rc.Plan.TargetDataDb + ".dbo." + AccountSql.MarkerTable;
            });
            RunStep(rc.Job, false, "ufsystem_register", delegate
            {
                AccountOpsTxn.RunCopyOrRefresh(conn, rc.Ops, rc.Plan, rc.StagedIdentity, rc.IsRefresh, false);
                rc.Job.Artifacts.UfsystemRegistered = true;
                AccountJobStore.Save(rc.Job, false);
                return "committed";
            });
            RunStep(rc.Job, false, "cleanup_temp_backups", delegate
            {
                return AccountOpsCleanup.RemoveBackupFiles(
                    conn, rc.Ops, new string[] { rc.Plan.DataBakPath, rc.Plan.MetaBakPath });
            });
        }

        static void WriteTargetMarker(SqlConnection conn, CopyRunCtx rc)
        {
            DateTime createdAt = rc.ExistingMarker != null ? rc.ExistingMarker.CreatedAt : DateTime.UtcNow;
            string createdBy = rc.ExistingMarker != null ? rc.ExistingMarker.CreatedBy : rc.Req.Caller;
            AccountMarkerInfo marker = AccountOpsRunner.NewMarker(
                rc.Plan.Target, rc.Plan.Source, createdBy, createdAt, rc.Req.Caller);
            marker.ProvenanceKind = rc.IsRefresh ? "refresh" : "copy";
            marker.ProvenanceDetail = "job_id=" + rc.Job.Id + ";source_db=" + rc.Plan.SourceDataDb;
            AccountSqlRead.WriteMarker(conn, rc.Ops, marker, rc.Plan.TargetDataDb);
        }

        static void RestoreTargetDbs(SqlConnection conn, CopyRunCtx rc)
        {
            AccountSqlExec.EnsureSqlDir(conn, rc.Ops, rc.Plan.TargetDir);
            AccountSqlExec.ExecBackupOrRestore(
                conn, rc.Ops, AccountSql.BuildRestoreMoveSql(rc.Plan.TargetDataDb, rc.Plan.DataBakPath, rc.Plan.DataMoves));
            RecordRestoredProof(conn, rc, rc.Plan.TargetDataDb);
            AccountSqlExec.ExecBackupOrRestore(
                conn, rc.Ops, AccountSql.BuildRestoreMoveSql(rc.Plan.TargetMetaDb, rc.Plan.MetaBakPath, rc.Plan.MetaMoves));
            RecordRestoredProof(conn, rc, rc.Plan.TargetMetaDb);
            string cfgOwner = "";
            if (rc.Ops.DbOwners != null)
            {
                rc.Ops.DbOwners.TryGetValue(rc.Plan.Target, out cfgOwner);
            }
            string dataOwner = !string.IsNullOrEmpty(cfgOwner) ? cfgOwner : rc.PrevDataOwner;
            string metaOwner = !string.IsNullOrEmpty(cfgOwner) ? cfgOwner : rc.PrevMetaOwner;
            AccountSqlExec.TryRestoreDbOwner(conn, rc.Ops, rc.Plan.TargetDataDb, dataOwner);
            AccountSqlExec.TryRestoreDbOwner(conn, rc.Ops, rc.Plan.TargetMetaDb, metaOwner);
        }

        // 仅在单库 RESTORE 成功后读取并持久化其创建证明（database_id + create_date + restore_history_id）。
        static void RecordRestoredProof(SqlConnection conn, CopyRunCtx rc, string dbName)
        {
            if (rc.IsRefresh)
            {
                return;
            }
            AccountDbProof proof = AccountSqlRead.QueryDbProof(conn, rc.Ops, dbName);
            if (proof != null)
            {
                rc.Job.Artifacts.AddDatabaseProof(proof);
                AccountJobStore.Save(rc.Job, false);
            }
        }

        static void PreflightCopyOrRefresh(SqlConnection conn, CopyRunCtx rc)
        {
            AccountSqlExec.CheckSysAdmin(conn, rc.Ops);
            if (!rc.IsRefresh && rc.Req.KeepOperators != null && rc.Req.KeepOperators.Length > 0
                && string.IsNullOrEmpty(rc.Ops.ReferenceAccount))
            {
                throw BridgeException.BadField("keep_operators", "copy 指定 keep_operators 时须先在桥配置 accountOps.referenceAccount");
            }
            string sourceAcc = rc.Req.Source;
            string accountName = rc.Req.Name;
            if (rc.IsRefresh)
            {
                rc.SelfPaths = PreflightRefreshTarget(conn, rc, out sourceAcc, out accountName);
            }
            AccountSourceInfo srcInfo = AccountSqlExec.LoadAccountInfo(conn, rc.Ops, sourceAcc);
            int nameMaxLen = AccountSqlExec.QueryAccountNameMaxLength(conn, null, rc.Ops);
            accountName = rc.IsRefresh
                ? AccountNamePolicy.ResolveForRefresh(rc.Ops, accountName, srcInfo.Acc, srcInfo.Name, rc.Req.Target, nameMaxLen)
                : AccountNamePolicy.ResolveForCopy(rc.Ops, accountName, srcInfo.Acc, srcInfo.Name, rc.Req.Target, nameMaxLen);
            AccountPlan plan = AccountPlanBuilder.BuildCopyOrRefresh(
                rc.Ops, rc.Req.Action, srcInfo, rc.Req.Target, accountName);
            plan.KeepOperators = AccountPlanBuilder.MergeOperators(rc.Ops.KeepOperators, rc.Req.KeepOperators);
            if (!rc.IsRefresh)
            {
                AccountSqlRead.CheckNoLaneSession(conn, rc.Ops, rc.Req.Target, plan.TargetDataDb, plan.TargetMetaDb);
                AccountSqlExec.CheckTargetAbsent(conn, null, rc.Ops, rc.Req.Target, plan.TargetDataDb, plan.TargetMetaDb);
            }
            CheckDiskAndPreviewMoves(conn, rc, plan, srcInfo);
            rc.Plan = plan;
            rc.Job.Source = plan.Source;
            rc.Job.Plan = plan.ToDict();
        }

        static string[] PreflightRefreshTarget(
            SqlConnection conn, CopyRunCtx rc, out string sourceAcc, out string accountName)
        {
            AccountSourceInfo targetInfo = AccountSqlExec.LoadAccountInfo(conn, rc.Ops, rc.Req.Target);
            AccountSqlRead.CheckNoLaneSession(conn, rc.Ops, rc.Req.Target, targetInfo.DataDb, targetInfo.MetaDb);
            rc.ExistingMarker = RequireMarker(conn, rc.Ops, targetInfo.DataDb, rc.Req.Target);
            rc.PrevDataDb = targetInfo.DataDb;
            rc.PrevMetaDb = targetInfo.MetaDb;
            rc.PrevDataOwner = AccountSqlExec.QueryDbOwner(conn, rc.Ops, targetInfo.DataDb);
            rc.PrevMetaOwner = AccountSqlExec.QueryDbOwner(conn, rc.Ops, targetInfo.MetaDb);
            sourceAcc = rc.ExistingMarker.SourceAcc;
            accountName = targetInfo.Name;
            return PathsOf(
                AccountSqlExec.ReadDbFiles(conn, rc.Ops, targetInfo.DataDb),
                AccountSqlExec.ReadDbFiles(conn, rc.Ops, targetInfo.MetaDb));
        }

        static void CheckDiskAndPreviewMoves(
            SqlConnection conn, CopyRunCtx rc, AccountPlan plan, AccountSourceInfo srcInfo)
        {
            AccountNamingSpec naming = AccountCopyData.Current.Naming;
            DbFileMeta[] dataFiles = AccountSqlExec.ReadDbFiles(conn, rc.Ops, srcInfo.DataDb);
            DbFileMeta[] metaFiles = AccountSqlExec.ReadDbFiles(conn, rc.Ops, srcInfo.MetaDb);
            long estMb = AccountPlanBuilder.TotalSizeMb(dataFiles, metaFiles);
            plan.DiskCheck = AccountPlanBuilder.CheckDiskSpace(
                AccountSqlExec.QueryFixedDrivesMb(conn, rc.Ops), rc.Ops, estMb);
            plan.DataMoves = AccountPlanBuilder.BuildMoves(dataFiles, plan.TargetDir, naming.DataFileBase);
            plan.MetaMoves = AccountPlanBuilder.BuildMoves(metaFiles, plan.TargetDir, naming.MetaFileBase);
            string[] allPaths = AccountSqlExec.AllMasterFilePaths(conn, rc.Ops);
            AccountPlanBuilder.AssertNoFileCollision(plan.DataMoves, allPaths, rc.SelfPaths);
            AccountPlanBuilder.AssertNoFileCollision(plan.MetaMoves, allPaths, rc.SelfPaths);
        }

        static AccountMarkerInfo RequireMarker(SqlConnection conn, AccountOpsConfig ops, string dataDb, string target)
        {
            AccountMarkerInfo marker = AccountSqlRead.ReadMarker(conn, ops, dataDb, target);
            if (marker == null)
            {
                throw new BridgeException(403, "account_not_marked", "目标账套未携带测试账套标记，拒绝执行刷新或删除");
            }
            return marker;
        }

        internal static void RunStep(AccountJob job, bool dryRun, string name, Func<string> action)
        {
            AccountJobStep step = StartStep(job, dryRun, name);
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                step.Detail = action() ?? "";
                FinishStep(job, dryRun, step, sw, AccountJobStore.Succeeded, step.Detail);
                job.LastCompletedStep = name;
                if (!dryRun)
                {
                    AccountJobStore.Save(job, false);
                }
            }
            catch (Exception ex)
            {
                string code;
                string userMsg;
                AccountRowGuard.ClassifyUserError(ex, out code, out userMsg);
                step.Detail = code + ": " + userMsg;
                FinishStep(job, dryRun, step, sw, AccountJobStore.Failed, ex.Message ?? "");
                throw;
            }
        }

        static AccountJobStep StartStep(AccountJob job, bool dryRun, string name)
        {
            AccountJobStep step = new AccountJobStep();
            step.Name = name;
            step.Status = AccountJobStore.Running;
            step.StartedAt = AccountJobStore.UtcNow();
            job.Steps.Add(step);
            if (!dryRun)
            {
                AccountJobStore.Save(job, false);
                AccountJobStore.AuditStepEvent(job, step);
            }
            return step;
        }

        static void FinishStep(
            AccountJob job, bool dryRun, AccountJobStep step, Stopwatch sw, string status, string auditDetail)
        {
            sw.Stop();
            step.Status = status;
            step.DurationMs = sw.ElapsedMilliseconds;
            step.FinishedAt = AccountJobStore.UtcNow();
            if (!dryRun)
            {
                string saved = step.Detail;
                step.Detail = auditDetail;
                AccountJobStore.AuditStepEvent(job, step);
                step.Detail = saved;
            }
        }

        static string[] PathsOf(DbFileMeta[] a, DbFileMeta[] b)
        {
            List<string> list = new List<string>(a.Length + b.Length);
            for (int i = 0; i < a.Length; i++)
            {
                list.Add(a[i].PhysicalName);
            }
            for (int i = 0; i < b.Length; i++)
            {
                list.Add(b[i].PhysicalName);
            }
            return list.ToArray();
        }
    }
}
