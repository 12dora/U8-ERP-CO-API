using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 账套维护任务的单个步骤及耗时。
    internal sealed class AccountJobStep
    {
        public string Name;
        public string Status;
        public string StartedAt;
        public string FinishedAt;
        public long DurationMs;
        public string Detail;

        public Dictionary<string, object> ToDict()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["name"] = Name ?? "";
            map["status"] = Status ?? "";
            AccountJob.PutIf(map, "started_at", StartedAt);
            AccountJob.PutIf(map, "finished_at", FinishedAt);
            map["duration_ms"] = DurationMs;
            AccountJob.PutIf(map, "detail", Detail);
            return map;
        }

        public static AccountJobStep FromDict(Dictionary<string, object> map)
        {
            AccountJobStep step = new AccountJobStep();
            step.Name = AccountJobStore.Str(map, "name");
            step.Status = AccountJobStore.Str(map, "status");
            step.StartedAt = AccountJobStore.Str(map, "started_at");
            step.FinishedAt = AccountJobStore.Str(map, "finished_at");
            step.DurationMs = AccountJobStore.Num(map, "duration_ms");
            step.Detail = AccountJobStore.Str(map, "detail");
            return step;
        }
    }

    // 单个由任务创建的数据库证明（在 RESTORE 成功完成后读取 sys.databases 与 restorehistory 写入，绝不仅凭库名删库）。
    internal sealed class AccountDbProof
    {
        public string Name = "";
        public int DatabaseId;
        public string CreateDateUtc = "";
        public long RestoreHistoryId;

        public Dictionary<string, object> ToDict()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["name"] = Name ?? "";
            map["database_id"] = DatabaseId;
            map["create_date"] = CreateDateUtc ?? "";
            if (RestoreHistoryId > 0)
            {
                map["restore_history_id"] = RestoreHistoryId;
            }
            return map;
        }

        public static AccountDbProof FromDict(Dictionary<string, object> map)
        {
            if (map == null)
            {
                return null;
            }
            AccountDbProof p = new AccountDbProof();
            p.Name = AccountJobStore.Str(map, "name");
            p.DatabaseId = (int)AccountJobStore.Num(map, "database_id");
            p.CreateDateUtc = AccountJobStore.Str(map, "create_date");
            p.RestoreHistoryId = AccountJobStore.Num(map, "restore_history_id");
            return string.IsNullOrEmpty(p.Name) ? null : p;
        }
    }

    // 任务实际创建的产物记录（清理证明依据：仅含本任务创建证明的数据库、备份文件与已提交的 UFSystem 注册）。
    internal sealed class AccountJobArtifacts
    {
        public List<string> BackupFiles = new List<string>();
        public List<string> Databases = new List<string>();
        public List<AccountDbProof> DatabaseProofs = new List<AccountDbProof>();
        public string TargetDir = "";
        public bool UfsystemRegistered;
        public bool MarkerWritten;
        public string CleanedBy = "";

        public void AddBackupFile(string path)
        {
            AddUnique(BackupFiles, path);
        }

        public void AddDatabaseProof(AccountDbProof proof)
        {
            if (proof == null || string.IsNullOrEmpty(proof.Name))
            {
                return;
            }
            AddUnique(Databases, proof.Name);
            for (int i = 0; i < DatabaseProofs.Count; i++)
            {
                if (string.Equals(DatabaseProofs[i].Name, proof.Name, StringComparison.OrdinalIgnoreCase))
                {
                    DatabaseProofs[i] = proof;
                    return;
                }
            }
            DatabaseProofs.Add(proof);
        }

        public bool HasAny()
        {
            return BackupFiles.Count > 0 || DatabaseProofs.Count > 0 || UfsystemRegistered;
        }

        public Dictionary<string, object> ToDict()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["backup_files"] = BackupFiles.ToArray();
            map["databases"] = Databases.ToArray();
            List<object> proofs = new List<object>(DatabaseProofs.Count);
            for (int i = 0; i < DatabaseProofs.Count; i++)
            {
                proofs.Add(DatabaseProofs[i].ToDict());
            }
            map["database_proofs"] = proofs;
            AccountJob.PutIf(map, "target_dir", TargetDir);
            map["ufsystem_registered"] = UfsystemRegistered;
            map["marker_written"] = MarkerWritten;
            AccountJob.PutIf(map, "cleaned_by", CleanedBy);
            return map;
        }

        public static AccountJobArtifacts FromDict(Dictionary<string, object> map)
        {
            AccountJobArtifacts a = new AccountJobArtifacts();
            if (map == null)
            {
                return a;
            }
            a.BackupFiles = StrList(map, "backup_files");
            a.Databases = StrList(map, "databases");
            a.DatabaseProofs = ProofList(map, "database_proofs");
            a.TargetDir = AccountJobStore.Str(map, "target_dir");
            a.UfsystemRegistered = BoolVal(map, "ufsystem_registered");
            a.MarkerWritten = BoolVal(map, "marker_written");
            a.CleanedBy = AccountJobStore.Str(map, "cleaned_by");
            return a;
        }

        static void AddUnique(List<string> list, string val)
        {
            if (string.IsNullOrEmpty(val))
            {
                return;
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], val, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            list.Add(val);
        }

        static List<string> StrList(Dictionary<string, object> map, string key)
        {
            List<string> list = new List<string>();
            object raw;
            IList arr = map.TryGetValue(key, out raw) ? raw as IList : null;
            for (int i = 0; arr != null && i < arr.Count; i++)
            {
                string s = arr[i] as string;
                if (!string.IsNullOrEmpty(s))
                {
                    list.Add(s);
                }
            }
            return list;
        }

        static List<AccountDbProof> ProofList(Dictionary<string, object> map, string key)
        {
            List<AccountDbProof> list = new List<AccountDbProof>();
            object raw;
            IList arr = map.TryGetValue(key, out raw) ? raw as IList : null;
            for (int i = 0; arr != null && i < arr.Count; i++)
            {
                AccountDbProof one = AccountDbProof.FromDict(arr[i] as Dictionary<string, object>);
                if (one != null)
                {
                    list.Add(one);
                }
            }
            return list;
        }

        static bool BoolVal(Dictionary<string, object> map, string key)
        {
            object raw;
            return map.TryGetValue(key, out raw) && raw is bool && (bool)raw;
        }
    }

    // 账套维护异步任务状态（持久化于 <root>\account-jobs\<id>.json，客户端断开后继续执行）。
    internal sealed class AccountJob
    {
        public string Id;
        public string Action;
        public string Status;
        public string Source;
        public string Target;
        public string Caller;
        public string CreatedAt;
        public string UpdatedAt;
        public string FinishedAt;
        public string LastCompletedStep;
        public string ErrorCode;
        public string ErrorMessage;
        public List<AccountJobStep> Steps = new List<AccountJobStep>();
        public AccountJobArtifacts Artifacts = new AccountJobArtifacts();
        public Dictionary<string, object> Plan;
        public Dictionary<string, object> Result;
        public Dictionary<string, object> Cleanup;

        public Dictionary<string, object> ToDict()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["ok"] = true;
            map["id"] = Id ?? "";
            map["action"] = Action ?? "";
            map["status"] = Status ?? "";
            PutIf(map, "source", Source);
            map["target"] = Target ?? "";
            PutIf(map, "caller", Caller);
            map["created_at"] = CreatedAt ?? "";
            map["updated_at"] = UpdatedAt ?? "";
            PutIf(map, "finished_at", FinishedAt);
            PutIf(map, "last_completed_step", LastCompletedStep);
            AddStepsAndExtras(map);
            return map;
        }

        internal static void PutIf(Dictionary<string, object> map, string key, string val)
        {
            if (!string.IsNullOrEmpty(val))
            {
                map[key] = val;
            }
        }

        void AddStepsAndExtras(Dictionary<string, object> map)
        {
            List<object> list = new List<object>(Steps.Count);
            for (int i = 0; i < Steps.Count; i++)
            {
                list.Add(Steps[i].ToDict());
            }
            map["steps"] = list;
            if (Artifacts != null)
            {
                map["artifacts"] = Artifacts.ToDict();
            }
            if (Plan != null)
            {
                map["plan"] = Plan;
            }
            if (Result != null)
            {
                map["result"] = Result;
            }
            AddErrorAndCleanup(map);
        }

        void AddErrorAndCleanup(Dictionary<string, object> map)
        {
            if (!string.IsNullOrEmpty(ErrorCode) || !string.IsNullOrEmpty(ErrorMessage))
            {
                Dictionary<string, object> err = new Dictionary<string, object>();
                err["code"] = ErrorCode ?? "internal";
                err["message"] = ErrorMessage ?? "";
                map["error"] = err;
            }
            if (Cleanup != null)
            {
                map["cleanup"] = Cleanup;
            }
        }
    }
}
