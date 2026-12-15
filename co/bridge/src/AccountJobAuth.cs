using System;
using System.Collections.Generic;
using System.IO;

namespace U8Co
{
    // 维护任务记录的清理授权校验、可恢复任务查找与清理提示构造（纯逻辑拆出，--selftest 直接覆盖）。
    internal static class AccountJobAuth
    {
        // 按目标账套查找最近一个带未清理产物的失败/中断 copy 任务（且晚于任意已成功任务），作为无标记时 accounts/delete 的产物证明。
        public static AccountJob FindRecoverableJob(string target)
        {
            if (!AccountRange.IsAccountCode(target))
            {
                return null;
            }
            string dir = AccountJobStore.Dir;
            if (!Directory.Exists(dir))
            {
                return null;
            }
            string newestSuccessAt = FindNewestSuccessStamp(dir, target);
            AccountJob best = null;
            string[] files = Directory.GetFiles(dir, "*.json");
            for (int i = 0; i < files.Length; i++)
            {
                AccountJob candidate = TryLoadRecoverable(files[i], target, newestSuccessAt);
                if (candidate != null && IsNewer(candidate, best))
                {
                    best = candidate;
                }
            }
            return best;
        }

        // 查找目标账套是否存在晚于指定时间戳的已成功任务（若存在，则旧任务记录不能再授权任何清理）。
        public static AccountJob FindNewerSucceededJob(string target, string sinceUpdatedAt)
        {
            string dir = AccountJobStore.Dir;
            if (!AccountRange.IsAccountCode(target) || !Directory.Exists(dir))
            {
                return null;
            }
            string[] files = Directory.GetFiles(dir, "*.json");
            for (int i = 0; i < files.Length; i++)
            {
                AccountJob job = AccountJobStore.TryParseFile(files[i]);
                if (IsNewerSuccessForTarget(job, target, sinceUpdatedAt))
                {
                    return job;
                }
            }
            return null;
        }

        static bool IsNewerSuccessForTarget(AccountJob job, string target, string sinceUpdatedAt)
        {
            return job != null
                && string.Equals(job.Target, target, StringComparison.Ordinal)
                && string.Equals(job.Status, AccountJobStore.Succeeded, StringComparison.Ordinal)
                && string.Compare(job.UpdatedAt ?? "", sinceUpdatedAt ?? "", StringComparison.Ordinal) > 0;
        }

        // 纯授权校验（--selftest 直接覆盖）：已结束/已清理/非 copy 任务、存在更新成功任务或目标带其他任务标记时一律拒绝。
        public static void ValidateJobForCleanup(
            AccountJob srcJob, AccountJob newerSuccess, AccountMarkerInfo liveMarker)
        {
            if (srcJob == null)
            {
                throw new BridgeException(404, "not_found", "未找到该账套维护任务");
            }
            if (string.Equals(srcJob.Status, AccountJobStore.Running, StringComparison.Ordinal))
            {
                throw new BridgeException(409, "job_busy", "该任务仍在运行中，禁止清理");
            }
            if (string.Equals(srcJob.Status, AccountJobStore.Succeeded, StringComparison.Ordinal))
            {
                throw new BridgeException(409, "state_mismatch", "已成功的任务记录不能授权清理");
            }
            ValidateCleanupActionAndState(srcJob);
            ValidateCleanupFreshness(srcJob, newerSuccess, liveMarker);
        }

        static void ValidateCleanupActionAndState(AccountJob srcJob)
        {
            if (srcJob.Artifacts != null && !string.IsNullOrEmpty(srcJob.Artifacts.CleanedBy))
            {
                throw new BridgeException(409, "state_mismatch", "该任务产物已完成清理，不能重复授权");
            }
            if (string.Equals(srcJob.Action, "refresh", StringComparison.Ordinal))
            {
                throw new BridgeException(409, "state_mismatch", "刷新任务不支持 cleanup，请重新执行 refresh，或先 delete 再 copy");
            }
            if (!string.Equals(srcJob.Action, "copy", StringComparison.Ordinal))
            {
                throw new BridgeException(409, "state_mismatch", "仅失败或中断的 copy 任务记录可授权清理");
            }
            if (srcJob.Artifacts == null || !srcJob.Artifacts.HasAny())
            {
                throw new BridgeException(409, "state_mismatch", "该任务未记录含创建证明的可清理产物");
            }
        }

        static void ValidateCleanupFreshness(AccountJob srcJob, AccountJob newerSuccess, AccountMarkerInfo liveMarker)
        {
            if (newerSuccess != null)
            {
                throw new BridgeException(409, "state_mismatch", "目标账套存在更新的成功任务，旧任务记录已失效");
            }
            if (liveMarker != null && !MarkerBelongsToJob(liveMarker, srcJob.Id))
            {
                throw new BridgeException(409, "state_mismatch", "目标账套携带其他任务的标记，拒绝按旧任务记录清理");
            }
        }

        public static bool MarkerBelongsToJob(AccountMarkerInfo marker, string jobId)
        {
            if (marker == null || string.IsNullOrEmpty(jobId) || string.IsNullOrEmpty(marker.ProvenanceDetail))
            {
                return false;
            }
            string needle = "job_id=" + jobId;
            int idx = marker.ProvenanceDetail.IndexOf(needle, StringComparison.Ordinal);
            if (idx < 0)
            {
                return false;
            }
            int end = idx + needle.Length;
            bool leftOk = idx == 0 || marker.ProvenanceDetail[idx - 1] == ';';
            bool rightOk = end == marker.ProvenanceDetail.Length || marker.ProvenanceDetail[end] == ';';
            return leftOk && rightOk;
        }

        public static Dictionary<string, object> BuildCleanupState(AccountJob job, string interruptedStep)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["job_id"] = job.Id ?? "";
            map["last_completed_step"] = job.LastCompletedStep ?? "";
            map["interrupted_step"] = interruptedStep ?? "";
            map["target"] = job.Target ?? "";
            bool cleaned = job.Artifacts != null && !string.IsNullOrEmpty(job.Artifacts.CleanedBy);
            bool canClean = !cleaned && string.Equals(job.Action, "copy", StringComparison.Ordinal)
                && job.Artifacts != null && job.Artifacts.HasAny();
            map["can_cleanup"] = canClean;
            AddArtifacts(map, job.Artifacts, cleaned);
            map["hint"] = CleanupHint(job, interruptedStep);
            return map;
        }

        // 已登记产物（库、备份文件、UFSystem 登记）与清理人写进清理状态。
        static void AddArtifacts(Dictionary<string, object> map, AccountJobArtifacts artifacts, bool cleaned)
        {
            if (artifacts == null)
            {
                return;
            }
            map["recorded_databases"] = artifacts.Databases.ToArray();
            map["recorded_backup_files"] = artifacts.BackupFiles.ToArray();
            map["ufsystem_registered"] = artifacts.UfsystemRegistered;
            if (cleaned)
            {
                map["cleaned_by"] = artifacts.CleanedBy;
            }
        }

        public static string CleanupHint(AccountJob job, string interruptedStep)
        {
            if (job.Artifacts != null && !string.IsNullOrEmpty(job.Artifacts.CleanedBy))
            {
                return "已由 " + job.Artifacts.CleanedBy + " 完成清理，无需再次清理";
            }
            if (string.Equals(job.Action, "refresh", StringComparison.Ordinal))
            {
                return "刷新失败可能使目标库与 UFSystem 不一致，请重新执行 accounts/refresh，或先 accounts/delete 再 accounts/copy";
            }
            if (string.Equals(interruptedStep, "restore_dbs", StringComparison.Ordinal))
            {
                return "任务在 RESTORE 阶段中断，若 SQL Server 存在半还原数据库需人工核查并清理；已登记创建证明的产物可通过 accounts/cleanup（job_id="
                    + job.Id + "）清理";
            }
            if (string.Equals(job.Action, "copy", StringComparison.Ordinal)
                && job.Artifacts != null && job.Artifacts.HasAny())
            {
                return "可调用 accounts/cleanup（传 job_id=" + job.Id + "）或 accounts/delete（传 target="
                    + job.Target + "）按任务创建证明定向清理残留";
            }
            return "尚未产生目标库或注册产物，核对报错后可直接重试";
        }

        static string FindNewestSuccessStamp(string dir, string target)
        {
            string newest = "";
            string[] files = Directory.GetFiles(dir, "*.json");
            for (int i = 0; i < files.Length; i++)
            {
                AccountJob job = AccountJobStore.TryParseFile(files[i]);
                if (IsNewerSuccessForTarget(job, target, newest))
                {
                    newest = job.UpdatedAt ?? "";
                }
            }
            return newest;
        }

        static AccountJob TryLoadRecoverable(string file, string target, string newestSuccessAt)
        {
            AccountJob job = AccountJobStore.TryParseFile(file);
            if (!IsRecoverableCandidate(job, target))
            {
                return null;
            }
            if (!string.IsNullOrEmpty(newestSuccessAt)
                && string.Compare(job.UpdatedAt ?? "", newestSuccessAt, StringComparison.Ordinal) <= 0)
            {
                return null;
            }
            return job;
        }

        static bool IsRecoverableCandidate(AccountJob job, string target)
        {
            if (job == null || !string.Equals(job.Target, target, StringComparison.Ordinal))
            {
                return false;
            }
            if (!string.Equals(job.Action, "copy", StringComparison.Ordinal))
            {
                return false;
            }
            if (job.Status != AccountJobStore.Failed && job.Status != AccountJobStore.Interrupted)
            {
                return false;
            }
            return job.Artifacts != null && job.Artifacts.HasAny() && string.IsNullOrEmpty(job.Artifacts.CleanedBy);
        }

        static bool IsNewer(AccountJob a, AccountJob b)
        {
            if (b == null)
            {
                return true;
            }
            return string.Compare(a.UpdatedAt ?? "", b.UpdatedAt ?? "", StringComparison.Ordinal) > 0;
        }
    }
}
