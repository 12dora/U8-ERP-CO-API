using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 账套维护任务的持久化存储、跨重启文件锁与失败产物证明查找。
    internal static class AccountJobStore
    {
        public const string Running = "running";
        public const string Succeeded = "succeeded";
        public const string Failed = "failed";
        public const string Interrupted = "interrupted";

        static readonly Regex JobIdPattern = new Regex("^[A-Za-z0-9_-]{8,64}\\z", RegexOptions.CultureInvariant);
        static readonly object Gate = new object();
        static string _activeJobId;
        static string _overrideDir;

        public static string Dir
        {
            get
            {
                if (!string.IsNullOrEmpty(_overrideDir))
                {
                    return _overrideDir;
                }
                return Paths.UnderRoot(Path.Combine(Paths.Root, "account-jobs"));
            }
        }

        static string LockFilePath
        {
            get { return Path.Combine(Dir, "active.lock"); }
        }

        // 仅用于 --selftest 指向临时目录。
        internal static void UseDirForTest(string dir)
        {
            lock (Gate)
            {
                _overrideDir = dir;
                _activeJobId = null;
            }
        }

        public static bool IsValidJobId(string id)
        {
            return !string.IsNullOrEmpty(id) && JobIdPattern.IsMatch(id);
        }

        public static string NewJobId(string action, string target)
        {
            string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            string rand = Guid.NewGuid().ToString("N").Substring(0, 8);
            return action + "_" + target + "_" + stamp + "_" + rand;
        }

        public static string UtcNow()
        {
            return DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        }

        // 原子占用持久化文件锁（<root>\account-jobs\active.lock）+ 进程内锁；与 SQL sp_getapplock 双层防并发。
        public static bool TryAcquire(string jobId, out string busyJobId)
        {
            lock (Gate)
            {
                if (!string.IsNullOrEmpty(_activeJobId))
                {
                    busyJobId = _activeJobId;
                    return false;
                }
                if (!TryCreateLockFile(jobId, out busyJobId))
                {
                    return false;
                }
                _activeJobId = jobId;
                busyJobId = null;
                return true;
            }
        }

        public static void Release(string jobId)
        {
            lock (Gate)
            {
                if (!string.Equals(_activeJobId, jobId, StringComparison.Ordinal))
                {
                    return;
                }
                _activeJobId = null;
                TryDeleteLockFile();
            }
        }

        static bool TryCreateLockFile(string jobId, out string holderId)
        {
            holderId = null;
            string dir = Dir;
            Directory.CreateDirectory(dir);
            string path = LockFilePath;
            Dictionary<string, object> info = new Dictionary<string, object>();
            info["job_id"] = jobId;
            info["pid"] = Process.GetCurrentProcess().Id;
            info["started_at"] = UtcNow();
            byte[] data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(info));
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                {
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                }
                return true;
            }
            catch (IOException)
            {
                holderId = ReadLockHolder(path);
                return false;
            }
        }

        static string ReadLockHolder(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return "unknown";
                }
                object raw = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path, Encoding.UTF8));
                Dictionary<string, object> map = raw as Dictionary<string, object>;
                string id = Str(map, "job_id");
                return string.IsNullOrEmpty(id) ? "unknown" : id;
            }
            catch (Exception)
            {
                return "unknown";
            }
        }

        static void TryDeleteLockFile()
        {
            try
            {
                string path = LockFilePath;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
            }
        }

        public static void Save(AccountJob job, bool isNew)
        {
            if (job == null || !IsValidJobId(job.Id))
            {
                throw new InvalidOperationException("任务标识无效");
            }
            job.UpdatedAt = UtcNow();
            string dir = Dir;
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, job.Id + ".json");
            string json = new JavaScriptSerializer().Serialize(job.ToDict());
            byte[] data = Encoding.UTF8.GetBytes(json);
            lock (Gate)
            {
                WriteAtomic(path, data, isNew);
            }
        }

        static void WriteAtomic(string path, byte[] data, bool isNew)
        {
            if (isNew)
            {
                IdemFile.CreateNew(path, data);
            }
            else if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                IdemFile.Replace(path, data);
            }
            else
            {
                File.WriteAllBytes(path, data);
            }
        }

        public static AccountJob Load(string jobId)
        {
            if (!IsValidJobId(jobId))
            {
                return null;
            }
            string path = Path.Combine(Dir, jobId + ".json");
            string text;
            lock (Gate)
            {
                if (!File.Exists(path))
                {
                    return null;
                }
                text = File.ReadAllText(path, Encoding.UTF8);
            }
            return Parse(text);
        }

        public static AccountJob FindRecoverableJob(string target)
        {
            return AccountJobAuth.FindRecoverableJob(target);
        }

        public static AccountJob FindNewerSucceededJob(string target, string sinceUpdatedAt)
        {
            return AccountJobAuth.FindNewerSucceededJob(target, sinceUpdatedAt);
        }

        public static void ValidateJobForCleanup(
            AccountJob srcJob, AccountJob newerSuccess, AccountMarkerInfo liveMarker)
        {
            AccountJobAuth.ValidateJobForCleanup(srcJob, newerSuccess, liveMarker);
        }

        internal static AccountJob TryParseFile(string file)
        {
            try
            {
                return Parse(File.ReadAllText(file, Encoding.UTF8));
            }
            catch (Exception)
            {
                return null;
            }
        }

        // 桥重启时清理上次遗留的锁文件，并把运行中的任务标为 interrupted、生成精确清理状态。
        public static int MarkInterruptedOnStartup()
        {
            lock (Gate)
            {
                TryDeleteLockFile();
            }
            string dir = Dir;
            if (!Directory.Exists(dir))
            {
                return 0;
            }
            int count = 0;
            string[] files = Directory.GetFiles(dir, "*.json");
            for (int i = 0; i < files.Length; i++)
            {
                if (MarkOneInterrupted(files[i]))
                {
                    count++;
                }
            }
            return count;
        }

        static bool MarkOneInterrupted(string file)
        {
            try
            {
                AccountJob job = Parse(File.ReadAllText(file, Encoding.UTF8));
                if (job == null || !string.Equals(job.Status, Running, StringComparison.Ordinal))
                {
                    return false;
                }
                ApplyInterruptState(job);
                Save(job, false);
                AuditJobEvent("account_ops_interrupted", job, "桥重启中断运行中的任务");
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // 纯状态转换（--selftest 直接覆盖）：把运行中步骤标为 interrupted，生成精确清理状态。
        internal static void ApplyInterruptState(AccountJob job)
        {
            string now = UtcNow();
            string interruptedStep = "";
            for (int i = 0; i < job.Steps.Count; i++)
            {
                if (string.Equals(job.Steps[i].Status, Running, StringComparison.Ordinal))
                {
                    job.Steps[i].Status = Interrupted;
                    job.Steps[i].FinishedAt = now;
                    interruptedStep = job.Steps[i].Name;
                }
            }
            job.Status = Interrupted;
            job.FinishedAt = now;
            job.ErrorCode = "interrupted";
            job.ErrorMessage = "桥进程重启，任务在执行途中中断";
            job.Cleanup = BuildCleanupState(job, interruptedStep);
        }

        internal static Dictionary<string, object> BuildCleanupState(AccountJob job, string interruptedStep)
        {
            return AccountJobAuth.BuildCleanupState(job, interruptedStep);
        }

        public static void AuditJobEvent(string eventName, AccountJob job, string detail)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            fields["job_id"] = job.Id;
            fields["action"] = job.Action;
            fields["source"] = job.Source ?? "";
            fields["target"] = job.Target ?? "";
            fields["status"] = job.Status ?? "";
            fields["last_completed_step"] = job.LastCompletedStep ?? "";
            if (!string.IsNullOrEmpty(job.Caller))
            {
                fields["caller"] = job.Caller;
            }
            if (!string.IsNullOrEmpty(detail))
            {
                fields["detail"] = detail;
            }
            AuditEvent.Write(eventName, fields);
        }

        public static void AuditStepEvent(AccountJob job, AccountJobStep step)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            fields["job_id"] = job.Id;
            fields["action"] = job.Action;
            fields["source"] = job.Source ?? "";
            fields["target"] = job.Target ?? "";
            fields["step"] = step.Name ?? "";
            fields["status"] = step.Status ?? "";
            fields["duration_ms"] = step.DurationMs;
            if (!string.IsNullOrEmpty(step.Detail))
            {
                fields["detail"] = step.Detail;
            }
            AuditEvent.Write("account_ops_step", fields);
        }

        internal static AccountJob Parse(string text)
        {
            object raw = new JavaScriptSerializer().DeserializeObject(text ?? "");
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                return null;
            }
            AccountJob job = new AccountJob();
            job.Id = Str(map, "id");
            job.Action = Str(map, "action");
            job.Status = Str(map, "status");
            job.Source = Str(map, "source");
            job.Target = Str(map, "target");
            job.Caller = Str(map, "caller");
            job.CreatedAt = Str(map, "created_at");
            job.UpdatedAt = Str(map, "updated_at");
            job.FinishedAt = Str(map, "finished_at");
            job.LastCompletedStep = Str(map, "last_completed_step");
            LoadNested(job, map);
            return job;
        }

        static void LoadNested(AccountJob job, Dictionary<string, object> map)
        {
            object rawSteps;
            IList steps = map.TryGetValue("steps", out rawSteps) ? rawSteps as IList : null;
            if (steps != null)
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    Dictionary<string, object> item = steps[i] as Dictionary<string, object>;
                    if (item != null)
                    {
                        job.Steps.Add(AccountJobStep.FromDict(item));
                    }
                }
            }
            job.Artifacts = AccountJobArtifacts.FromDict(Dict(map, "artifacts"));
            job.Plan = Dict(map, "plan");
            job.Result = Dict(map, "result");
            job.Cleanup = Dict(map, "cleanup");
            Dictionary<string, object> err = Dict(map, "error");
            if (err != null)
            {
                job.ErrorCode = Str(err, "code");
                job.ErrorMessage = Str(err, "message");
            }
        }

        internal static string Str(Dictionary<string, object> map, string key)
        {
            object raw;
            if (map != null && map.TryGetValue(key, out raw) && raw is string)
            {
                return (string)raw;
            }
            return "";
        }

        internal static long Num(Dictionary<string, object> map, string key)
        {
            object raw;
            if (map == null || !map.TryGetValue(key, out raw) || raw == null)
            {
                return 0;
            }
            return Convert.ToInt64(raw, CultureInfo.InvariantCulture);
        }

        static Dictionary<string, object> Dict(Dictionary<string, object> map, string key)
        {
            object raw;
            return map != null && map.TryGetValue(key, out raw) ? raw as Dictionary<string, object> : null;
        }
    }
}
