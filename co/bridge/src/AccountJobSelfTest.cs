using System;
using System.Collections.Generic;
using System.IO;

namespace U8Co
{
    // 维护连接种子解析与任务产物清理授权的离线自检（由 AccountOpsSelfTest.Run 调用，拆出保持单文件 <= 500 行）。
    internal static class AccountJobSelfTest
    {
        public static void Run()
        {
            CheckServerConnResolution();
            CheckJobStoreLockAndArtifacts();
            CheckAutoCleanupCommittedGuard();
        }

        static void CheckServerConnResolution()
        {
            AccConnStore.Clear();
            try
            {
                CheckServerConnNoSeedAndFallback();
                CheckServerConnSkipsNonSysAdminSqlJson();
            }
            finally
            {
                AccConnStore.Clear();
            }
        }

        static void CheckServerConnNoSeedAndFallback()
        {
            BridgeConfig empty = new BridgeConfig();
            ExpectUnavailableHint("no seed", AccConnStore.NoMaintenanceSeedHint, delegate
            {
                AccConnStore.ResolveSysAdminServerConn(empty, "801", delegate { return true; });
            });

            string seed801 = "Provider=SQLOLEDB;Data Source=u8.example;Initial Catalog=UFDATA_801_2026;User ID=sa;Password=p1";
            string seed802 = "Provider=SQLOLEDB;Data Source=u8-b.example;Initial Catalog=UFDATA_802_2026;User ID=sa;Password=p2";
            AccConnStore.Note("801", seed801);
            string fromAny = AccConnStore.ResolveSysAdminServerConn(empty, "802", delegate { return true; });
            System.Data.SqlClient.SqlConnectionStringBuilder sb1 = new System.Data.SqlClient.SqlConnectionStringBuilder(fromAny);
            Assert(sb1.InitialCatalog == "master" && sb1.DataSource == "u8.example" && !sb1.Pooling && !sb1.Enlist,
                "fallback to any cached seed on master");

            AccConnStore.Note("802", seed802);
            string fromOwn = AccConnStore.ResolveSysAdminServerConn(empty, "802", delegate { return true; });
            System.Data.SqlClient.SqlConnectionStringBuilder sb2 = new System.Data.SqlClient.SqlConnectionStringBuilder(fromOwn);
            Assert(sb2.InitialCatalog == "master" && sb2.DataSource == "u8-b.example", "preferred acc seed");
        }

        static void CheckServerConnSkipsNonSysAdminSqlJson()
        {
            BridgeConfig withSql = new BridgeConfig();
            withSql.U8Server = "sqlcfg.example";
            withSql.SqlUser = "u8co_sql";
            withSql.SqlPassword = "p3";
            string chosen = AccConnStore.ResolveSysAdminServerConn(withSql, "802", delegate(string c)
            {
                System.Data.SqlClient.SqlConnectionStringBuilder b = new System.Data.SqlClient.SqlConnectionStringBuilder(c);
                return string.Equals(b.UserID, "sa", StringComparison.OrdinalIgnoreCase);
            });
            System.Data.SqlClient.SqlConnectionStringBuilder sb = new System.Data.SqlClient.SqlConnectionStringBuilder(chosen);
            Assert(sb.DataSource == "u8-b.example" && sb.UserID == "sa", "skip non-sysadmin sql.json");

            AccConnStore.Clear();
            ExpectUnavailableHint("only non-sysadmin sql.json", AccConnStore.NeedLoginForSysAdminHint, delegate
            {
                AccConnStore.ResolveSysAdminServerConn(withSql, "802", delegate { return false; });
            });
        }

        static void CheckJobStoreLockAndArtifacts()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "u8co-acct-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDir);
            AccountJobStore.UseDirForTest(tempDir);
            try
            {
                string busy;
                Assert(AccountJobStore.TryAcquire("job_one_12345678", out busy), "acquire 1");
                Assert(File.Exists(Path.Combine(tempDir, "active.lock")), "persistent lock file created");
                Assert(!AccountJobStore.TryAcquire("job_two_12345678", out busy) && busy == "job_one_12345678", "busy lock");

                AccountJob job = MakeRunningCopyJob();
                AccountJobStore.Save(job, true);
                AccountJobStore.UseDirForTest(tempDir);
                int marked = AccountJobStore.MarkInterruptedOnStartup();
                Assert(marked == 1 && !File.Exists(Path.Combine(tempDir, "active.lock")), "startup clears stale lock");
                AccountJob rec = AccountJobStore.FindRecoverableJob("802");
                Assert(rec != null && rec.Id == job.Id && rec.Artifacts.DatabaseProofs.Count == 1, "recoverable job proof roundtrip");
                CheckCleanupAuthorizationRules(rec);

                rec.Artifacts.CleanedBy = "auto";
                AccountJobStore.Save(rec, false);
                Assert(AccountJobStore.FindRecoverableJob("802") == null, "cleaned job no longer recoverable");
                Assert(AccountJobAuth.CleanupHint(rec, "").IndexOf("无需再次清理", StringComparison.Ordinal) >= 0, "auto cleaned hint");
            }
            finally
            {
                AccountJobStore.UseDirForTest(null);
                try { Directory.Delete(tempDir, true); } catch (Exception) { }
            }
        }

        static AccountJob MakeRunningCopyJob()
        {
            AccountJob job = new AccountJob();
            job.Id = "copy_802_20261215120000_12345678";
            job.Action = "copy";
            job.Status = AccountJobStore.Running;
            job.Source = "801";
            job.Target = "802";
            job.LastCompletedStep = "source_backup";
            AccountDbProof proof = new AccountDbProof();
            proof.Name = "UFDATA_802_2024";
            proof.DatabaseId = 15;
            proof.CreateDateUtc = "2026-12-15T00:00:00.000";
            proof.RestoreHistoryId = 77;
            job.Artifacts.AddDatabaseProof(proof);
            job.Artifacts.AddBackupFile(@"D:\U8Backups\UFDATA_801_2024_copyonly_802.bak");
            return job;
        }

        static void CheckCleanupAuthorizationRules(AccountJob rec)
        {
            AccountJobAuth.ValidateJobForCleanup(rec, null, null);
            AccountMarkerInfo otherMarker = new AccountMarkerInfo();
            otherMarker.ProvenanceDetail = "job_id=copy_802_other_00000001;source_db=UFDATA_801_2024";
            ExpectBridge("different job marker", 409, "state_mismatch", delegate
            {
                AccountJobAuth.ValidateJobForCleanup(rec, null, otherMarker);
            });
            AccountJob newerOk = new AccountJob();
            newerOk.Id = "copy_802_20261215130000_99999999";
            newerOk.Status = AccountJobStore.Succeeded;
            ExpectBridge("newer succeeded job", 409, "state_mismatch", delegate
            {
                AccountJobAuth.ValidateJobForCleanup(rec, newerOk, null);
            });
            AccountJob refreshJob = new AccountJob();
            refreshJob.Id = "refresh_802_20261215120000_11111111";
            refreshJob.Action = "refresh";
            refreshJob.Status = AccountJobStore.Failed;
            ExpectBridge("refresh cannot cleanup", 409, "state_mismatch", delegate
            {
                AccountJobAuth.ValidateJobForCleanup(refreshJob, null, null);
            });
            Assert(AccountJobAuth.CleanupHint(refreshJob, "").IndexOf("accounts/refresh", StringComparison.Ordinal) >= 0, "refresh hint");
            Assert(AccountJobAuth.CleanupHint(rec, "restore_dbs").IndexOf("RESTORE", StringComparison.Ordinal) >= 0, "restore interrupt hint");
        }

        // 复制任务的 UFSystem 事务一旦尝试提交或已登记提交，自动清理必须跳过，绝不删除已注册账套的数据库。
        static void CheckAutoCleanupCommittedGuard()
        {
            AccountJob job = MakeRunningCopyJob();
            Assert(AccountOpsCleanup.ShouldAutoCleanupCopyDbs(false, true, false, job), "pre-commit copy allows auto cleanup");
            Assert(!AccountOpsCleanup.ShouldAutoCleanupCopyDbs(true, true, false, job), "refresh never auto cleans");
            Assert(!AccountOpsCleanup.ShouldAutoCleanupCopyDbs(false, false, false, job), "before restore never auto cleans");
            Assert(!AccountOpsCleanup.ShouldAutoCleanupCopyDbs(false, true, true, job), "commit attempted blocks auto cleanup");

            job.Artifacts.UfsystemRegistered = true;
            Assert(!AccountOpsCleanup.ShouldAutoCleanupCopyDbs(false, true, false, job), "committed copy blocks auto cleanup");
            Assert(AccountOpsCleanup.TryAutoCleanupCopyDbs(null, null, job) == "", "TryAutoCleanupCopyDbs skips committed job");
        }

        static void Assert(bool cond, string label)
        {
            if (!cond)
            {
                throw new InvalidOperationException("AccountJobSelfTest: " + label);
            }
        }

        static void ExpectBridge(string label, int status, string code, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                if (ex.Status == status && ex.Code == code)
                {
                    return;
                }
                throw new InvalidOperationException("AccountJobSelfTest " + label + " got " + ex.Status + "/" + ex.Code);
            }
            throw new InvalidOperationException("AccountJobSelfTest expected BridgeException: " + label);
        }

        static void ExpectUnavailableHint(string label, string expectedHint, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                ApiResult res = ApiResult.From(ex);
                object hintObj;
                string bodyHint = res.Body.TryGetValue("hint", out hintObj) ? (hintObj as string) : null;
                if (ex.Status == 503 && ex.Code == "unavailable" && ex.Hint == expectedHint && bodyHint == expectedHint)
                {
                    return;
                }
                throw new InvalidOperationException("AccountJobSelfTest " + label + " got " + ex.Status + "/" + ex.Code);
            }
            throw new InvalidOperationException("AccountJobSelfTest expected 503 unavailable: " + label);
        }
    }
}
