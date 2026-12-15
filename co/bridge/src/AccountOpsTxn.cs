using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;
using System.Threading;

namespace U8Co
{
    // UFSystem 单事务写入：复制、刷新、删除的统一事务层（第 4 层结构性保护）。
    // 原理：不再全表扫描非目标行指纹（避免与生产实时业务冲突或锁死登录），而是在单事务内：
    // 1) 每条写入 DML 经 AccountSqlGuard 词法语法解析，强制限定目标账套字面量 N'<target>'；
    // 2) 对每张触及表仅按目标过滤条件加行级更新锁并精确 COUNT 目标行数；
    // 3) 每条 DELETE（UA_HoldAuth 按小批量 ROWLOCK）与 INSERT 必须报告 @@ROWCOUNT 严格等于预期目标行数，
    //    提交前再核对目标行最终计数；任一偏差即 ROLLBACK 并抛 409 rowcount_mismatch；
    // 4) 短 LOCK_TIMEOUT + 1222/1205 自动回滚重试。
    internal static class AccountOpsTxn
    {
        sealed class TxnCtx
        {
            public SqlConnection Conn;
            public SqlTransaction Tx;
            public AccountOpsConfig Ops;
            public AccountPlan Plan;
        }

        public static void RunCopyOrRefresh(
            SqlConnection conn,
            AccountOpsConfig ops,
            AccountPlan plan,
            List<IdentityRow> stagedIdentity,
            bool isRefresh,
            bool dryRun)
        {
            string[] authCols = AccountSqlExec.LoadWritableColumns(conn, null, ops, "UA_HoldAuth");
            AccountHoldAuthStage.PrepareSource(conn, ops, authCols, plan);
            CopyTxnArgs args = new CopyTxnArgs();
            args.StagedIdentity = stagedIdentity;
            args.AuthCols = authCols;
            args.IsRefresh = isRefresh;
            args.DryRun = dryRun;
            try
            {
                RunWithRetry(ops, delegate
                {
                    RunCopyTxn(conn, ops, plan, args);
                });
            }
            finally
            {
                AccountHoldAuthStage.Cleanup(conn, ops);
            }
        }

        public static void RunDelete(SqlConnection conn, AccountOpsConfig ops, AccountPlan plan, bool dryRun)
        {
            RunWithRetry(ops, delegate
            {
                ExecuteDeleteAttempt(conn, ops, plan, dryRun);
            });
        }

        // adopt 专用：在 UFSystem 单事务内定向改名为带测试前缀的名称，提交前回读校验前缀否则回滚。
        public static void RunAdoptRename(SqlConnection conn, AccountOpsConfig ops, string target, string testName)
        {
            RunWithRetry(ops, delegate
            {
                ExecuteAdoptRenameAttempt(conn, ops, target, testName);
            });
        }

        static void RunWithRetry(AccountOpsConfig ops, Action attemptBody)
        {
            int maxRetries = Math.Max(0, ops.TxnRetries);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    attemptBody();
                    return;
                }
                catch (Exception ex)
                {
                    if (attempt >= maxRetries || !AccountRowGuard.IsRetryableLockException(ex))
                    {
                        BridgeException concurrent = AccountRowGuard.ConcurrentWriteError(ex);
                        if (concurrent != null)
                        {
                            throw concurrent;
                        }
                        throw;
                    }
                    Thread.Sleep(ops.TxnRetryDelayMs * (attempt + 1));
                }
            }
        }

        sealed class CopyTxnArgs
        {
            public List<IdentityRow> StagedIdentity;
            public string[] AuthCols;
            public bool IsRefresh;
            public bool DryRun;
        }

        static void RunCopyTxn(SqlConnection conn, AccountOpsConfig ops, AccountPlan plan, CopyTxnArgs args)
        {
            plan.RowCounts.Clear();
            using (SqlTransaction tx = conn.BeginTransaction())
            {
                TxnCtx tc = NewCtx(conn, tx, ops, plan);
                try
                {
                    InitSession(tc, plan.Target);
                    if (!args.IsRefresh)
                    {
                        AccountSqlExec.CheckTargetAbsent(conn, tx, ops, plan.Target, plan.TargetDataDb, plan.TargetMetaDb);
                    }
                    List<AccountTableSpec> touched = TouchedTables(tc, args.IsRefresh);
                    Dictionary<string, long> expectedDel = LockAndCountTargets(tc, touched);
                    long expectedAuth = AccountHoldAuthStage.BuildFinalForCopyOrRefresh(
                        conn, tx, ops, args.AuthCols, plan, args.IsRefresh);
                    if (args.IsRefresh)
                    {
                        DeleteAllTargetRows(tc, touched, expectedDel, false);
                    }
                    Dictionary<string, long> expectedIns = InsertAllCore(tc, args.StagedIdentity, args.AuthCols, expectedAuth);
                    VerifyFinalCounts(tc, touched, expectedIns);
                    VerifyTargetNameBeforeCommit(tc);
                    FinishTxn(tx, plan, args.DryRun);
                }
                catch (Exception)
                {
                    SafeRollback(tx);
                    throw;
                }
            }
        }

        static void ExecuteDeleteAttempt(SqlConnection conn, AccountOpsConfig ops, AccountPlan plan, bool dryRun)
        {
            plan.RowCounts.Clear();
            using (SqlTransaction tx = conn.BeginTransaction())
            {
                TxnCtx tc = NewCtx(conn, tx, ops, plan);
                try
                {
                    InitSession(tc, plan.Target);
                    List<AccountTableSpec> touched = TouchedTables(tc, true);
                    Dictionary<string, long> expectedDel = LockAndCountTargets(tc, touched);
                    DeleteAllTargetRows(tc, touched, expectedDel, true);
                    VerifyFinalCounts(tc, touched, null);
                    FinishTxn(tx, plan, dryRun);
                }
                catch (Exception)
                {
                    SafeRollback(tx);
                    throw;
                }
            }
        }

        static void ExecuteAdoptRenameAttempt(SqlConnection conn, AccountOpsConfig ops, string target, string testName)
        {
            using (SqlTransaction tx = conn.BeginTransaction())
            {
                TxnCtx tc = NewCtx(conn, tx, ops, null);
                try
                {
                    InitSession(tc, target);
                    AccountTableSpec accSpec = AccountCopyData.Current.FindTable("UA_Account");
                    long locked = AccountSqlExec.CountTargetRows(
                        conn, tx, accSpec, target, true, ops.TxnTimeoutSeconds);
                    AccountRowGuard.AssertRowCount("UA_Account", "LOCK", 1, locked);
                    long updated = AccountSqlExec.ExecDmlRowCount(
                        conn, tx, AccountSql.BuildUpdateAccountNameSql(target), target, ops.TxnTimeoutSeconds,
                        new SqlParameter[] { GlPostSql.P("@accName", testName) });
                    AccountRowGuard.AssertRowCount("UA_Account", "UPDATE", 1, updated);
                    string actual = AccountSqlExec.QueryTargetAccountNameInTxn(conn, tx, ops, target);
                    AccountNamePolicy.VerifyStoredName(actual, ops.NamePrefix, testName);
                    tx.Commit();
                }
                catch (Exception)
                {
                    SafeRollback(tx);
                    throw;
                }
            }
        }

        static void VerifyTargetNameBeforeCommit(TxnCtx tc)
        {
            string actual = AccountSqlExec.QueryTargetAccountNameInTxn(tc.Conn, tc.Tx, tc.Ops, tc.Plan.Target);
            AccountNamePolicy.VerifyStoredName(actual, tc.Ops.NamePrefix, tc.Plan.AccountName);
        }

        static TxnCtx NewCtx(SqlConnection conn, SqlTransaction tx, AccountOpsConfig ops, AccountPlan plan)
        {
            TxnCtx tc = new TxnCtx();
            tc.Conn = conn;
            tc.Tx = tx;
            tc.Ops = ops;
            tc.Plan = plan;
            return tc;
        }

        static void InitSession(TxnCtx tc, string target)
        {
            string sql = "SET XACT_ABORT ON; SET LOCK_TIMEOUT "
                + tc.Ops.LockTimeoutMs.ToString(CultureInfo.InvariantCulture) + ";";
            AccountSqlExec.ExecNonQuery(tc.Conn, tc.Tx, sql, tc.Ops.ShortTimeoutSeconds, null);
            AccountSqlExec.AcquireTxnAppLock(tc.Conn, tc.Tx, tc.Ops, target);
        }

        static List<AccountTableSpec> TouchedTables(TxnCtx tc, bool includeRuntime)
        {
            AccountCopyData data = AccountCopyData.Current;
            List<AccountTableSpec> list = new List<AccountTableSpec>(data.CoreTables);
            if (!includeRuntime)
            {
                return list;
            }
            for (int i = 0; i < data.RuntimeTables.Length; i++)
            {
                if (AccountSqlExec.CountTargetRows(
                    tc.Conn, tc.Tx, data.RuntimeTables[i], tc.Plan.Target, false, tc.Ops.ShortTimeoutSeconds) > 0)
                {
                    list.Add(data.RuntimeTables[i]);
                }
            }
            return list;
        }

        // 仅对小型核心表加 ROWLOCK+UPDLOCK；UA_HoldAuth 及运行期表不做全量 UPDLOCK 以避免 >=5000 行锁升级。
        // 说明：master 事务级 applock 仅串行化桥自身维护事务，不阻塞 U8（Admin.exe、登录写 UA_Task/UA_Message）；
        // 非目标行靠每条 DML 字面量目标过滤保证安全，目标行若被 U8 并发改动则由逐句 @@ROWCOUNT 与提交前计数校验发现并回滚。
        static Dictionary<string, long> LockAndCountTargets(TxnCtx tc, List<AccountTableSpec> touched)
        {
            Dictionary<string, long> counts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < touched.Count; i++)
            {
                AccountTableSpec spec = touched[i];
                bool useRowUpdLock = !spec.Batched && AccountCopyData.Current.IsCoreTableName(spec.Table);
                counts[spec.Table] = AccountSqlExec.CountTargetRows(
                    tc.Conn, tc.Tx, spec, tc.Plan.Target, useRowUpdLock, tc.Ops.TxnTimeoutSeconds);
            }
            return counts;
        }

        static void DeleteAllTargetRows(
            TxnCtx tc, List<AccountTableSpec> touched, Dictionary<string, long> expectedDel, bool recordCounts)
        {
            int coreCount = AccountCopyData.Current.CoreTables.Length;
            for (int i = coreCount; i < touched.Count; i++)
            {
                DeleteOneVerified(tc, touched[i], expectedDel[touched[i].Table], recordCounts);
            }
            AccountTableSpec[] order = AccountCopyData.Current.CoreDeleteOrder;
            for (int i = 0; i < order.Length; i++)
            {
                DeleteOneVerified(tc, order[i], expectedDel[order[i].Table], recordCounts);
            }
        }

        static void DeleteOneVerified(TxnCtx tc, AccountTableSpec spec, long expected, bool recordCounts)
        {
            long deleted = 0;
            if (expected > 0)
            {
                bool useBatch = spec.Batched || expected > tc.Ops.HoldAuthBatchSize;
                deleted = useBatch
                    ? ExecDeleteBatched(tc, spec, expected)
                    : AccountSqlExec.ExecDmlRowCount(
                        tc.Conn, tc.Tx, AccountSql.BuildDeleteTargetSql(spec, tc.Plan.Target),
                        tc.Plan.Target, tc.Ops.TxnTimeoutSeconds, null);
            }
            AccountRowGuard.AssertRowCount(spec.Table, "DELETE", expected, deleted);
            if (recordCounts)
            {
                tc.Plan.RowCounts[spec.Table] = (int)deleted;
            }
        }

        static long ExecDeleteBatched(TxnCtx tc, AccountTableSpec spec, long expected)
        {
            string sql = AccountSql.BuildDeleteTargetBatchSql(spec, tc.Plan.Target, tc.Ops.HoldAuthBatchSize);
            long maxIter = AccountRowGuard.MaxBatchIterations(expected, tc.Ops.HoldAuthBatchSize);
            long total = 0;
            for (long iter = 0; iter < maxIter; iter++)
            {
                long n = AccountSqlExec.ExecDmlRowCount(
                    tc.Conn, tc.Tx, sql, tc.Plan.Target, tc.Ops.TxnTimeoutSeconds, null);
                if (n <= 0)
                {
                    return total;
                }
                total += n;
            }
            throw new BridgeException(
                409,
                "rowcount_mismatch",
                "UFSystem 表 " + spec.Table + " 分批删除超出预期批数上限，事务已回滚");
        }

        static Dictionary<string, long> InsertAllCore(
            TxnCtx tc, List<IdentityRow> stagedIdentity, string[] authCols, long expectedAuth)
        {
            Dictionary<string, long> expected = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            InsertAccountAndDb(tc, expected);
            InsertPeriodAndSub(tc, expected);
            InsertIdentityVerified(tc, stagedIdentity, expected);
            InsertHoldAuthBatched(tc, authCols, expectedAuth, expected);
            return expected;
        }

        static void InsertAccountAndDb(TxnCtx tc, Dictionary<string, long> expected)
        {
            string[] accCols = AccountSqlExec.LoadWritableColumns(tc.Conn, tc.Tx, tc.Ops, "UA_Account");
            string accSql = AccountSql.BuildInsertAccountSql(accCols, tc.Plan.Source, tc.Plan.Target);
            long accN = AccountSqlExec.ExecDmlRowCount(
                tc.Conn, tc.Tx, accSql, tc.Plan.Target, tc.Ops.TxnTimeoutSeconds,
                new SqlParameter[] { GlPostSql.P("@accName", tc.Plan.AccountName), GlPostSql.P("@accPath", tc.Plan.AccPath) });
            AccountRowGuard.AssertRowCount("UA_Account", "INSERT", 1, accN);
            expected["UA_Account"] = 1;
            tc.Plan.RowCounts["UA_Account"] = (int)accN;

            string dbSql = AccountSql.BuildInsertAccountDbSql(tc.Plan.Target);
            long dbN = AccountSqlExec.ExecDmlRowCount(
                tc.Conn, tc.Tx, dbSql, tc.Plan.Target, tc.Ops.TxnTimeoutSeconds,
                new SqlParameter[] { GlPostSql.P("@beginYear", tc.Plan.BeginYear), GlPostSql.P("@dataDb", tc.Plan.TargetDataDb) });
            AccountRowGuard.AssertRowCount("UA_AccountDatabase", "INSERT", 1, dbN);
            expected["UA_AccountDatabase"] = 1;
            tc.Plan.RowCounts["UA_AccountDatabase"] = (int)dbN;
        }

        static void InsertPeriodAndSub(TxnCtx tc, Dictionary<string, long> expected)
        {
            AccountTableSpec periodSpec = AccountCopyData.Current.FindTable("UA_Period");
            long expPeriod = AccountSqlExec.CountTargetRows(tc.Conn, tc.Tx, periodSpec, tc.Plan.Source, false, tc.Ops.ShortTimeoutSeconds);
            string[] periodCols = AccountSqlExec.LoadWritableColumns(tc.Conn, tc.Tx, tc.Ops, "UA_Period");
            long periodN = AccountSqlExec.ExecDmlRowCount(
                tc.Conn, tc.Tx, AccountSql.BuildInsertPeriodSql(periodCols, tc.Plan.Source, tc.Plan.Target),
                tc.Plan.Target, tc.Ops.TxnTimeoutSeconds, null);
            AccountRowGuard.AssertRowCount("UA_Period", "INSERT", expPeriod, periodN);
            expected["UA_Period"] = expPeriod;
            tc.Plan.RowCounts["UA_Period"] = (int)periodN;

            AccountTableSpec subSpec = AccountCopyData.Current.FindTable("UA_Account_sub");
            long expSub = CountSourceSubRows(tc, subSpec);
            string[] subCols = AccountSqlExec.LoadWritableColumns(tc.Conn, tc.Tx, tc.Ops, "UA_Account_sub");
            long subN = AccountSqlExec.ExecDmlRowCount(
                tc.Conn, tc.Tx, AccountSql.BuildInsertAccountSubSql(subCols, tc.Plan.Source, tc.Plan.Target),
                tc.Plan.Target, tc.Ops.TxnTimeoutSeconds, null);
            AccountRowGuard.AssertRowCount("UA_Account_sub", "INSERT", expSub, subN);
            expected["UA_Account_sub"] = expSub;
            tc.Plan.RowCounts["UA_Account_sub"] = (int)subN;
        }

        static long CountSourceSubRows(TxnCtx tc, AccountTableSpec subSpec)
        {
            string where = "[" + subSpec.AccColumn + "] = N'" + tc.Plan.Source + "'";
            string excl = AccountSql.BuildNullSafeNotIn(subSpec.ExcludeColumn, subSpec.ExcludeValues);
            if (!string.IsNullOrEmpty(excl))
            {
                where += " AND " + excl;
            }
            string sql = "SELECT COUNT_BIG(*) FROM UFSystem.dbo.[" + subSpec.Table + "] WHERE " + where + ";";
            using (SqlCommand cmd = AccountSqlExec.Cmd(tc.Conn, tc.Tx, sql, tc.Ops.ShortTimeoutSeconds))
            {
                object val = cmd.ExecuteScalar();
                return (val == null || val is DBNull) ? 0L : Convert.ToInt64(val, CultureInfo.InvariantCulture);
            }
        }

        static void InsertIdentityVerified(TxnCtx tc, List<IdentityRow> rows, Dictionary<string, long> expected)
        {
            string sql = AccountSql.BuildInsertIdentityRowSql(tc.Plan.Target);
            long total = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                IdentityRow r = rows[i];
                long n = AccountSqlExec.ExecDmlRowCount(
                    tc.Conn, tc.Tx, sql, tc.Plan.Target, tc.Ops.TxnTimeoutSeconds,
                    new SqlParameter[]
                    {
                        GlPostSql.P("@vouchType", r.VouchType),
                        GlPostSql.P("@fatherId", r.FatherId),
                        GlPostSql.P("@childId", r.ChildId)
                    });
                AccountRowGuard.AssertRowCount("UA_Identity", "INSERT", 1, n);
                total += n;
            }
            AccountRowGuard.AssertRowCount("UA_Identity", "INSERT", rows.Count, total);
            expected["UA_Identity"] = rows.Count;
            tc.Plan.RowCounts["UA_Identity"] = (int)total;
        }

        static void InsertHoldAuthBatched(TxnCtx tc, string[] authCols, long expectedAuth, Dictionary<string, long> expected)
        {
            string batchSql = AccountSql.BuildInsertHoldAuthBatchSql(authCols, tc.Plan.Target, AccountHoldAuthStage.FinalTempTable);
            int batchSize = tc.Ops.HoldAuthBatchSize;
            long total = 0;
            for (long lo = 0; lo < expectedAuth; lo += batchSize)
            {
                long hi = Math.Min(expectedAuth, lo + batchSize);
                long want = hi - lo;
                long n = AccountSqlExec.ExecDmlRowCount(
                    tc.Conn, tc.Tx, batchSql, tc.Plan.Target, tc.Ops.TxnTimeoutSeconds,
                    new SqlParameter[] { GlPostSql.P("@lo", (int)lo), GlPostSql.P("@hi", (int)hi) });
                AccountRowGuard.AssertRowCount("UA_HoldAuth", "INSERT", want, n);
                total += n;
            }
            AccountRowGuard.AssertRowCount("UA_HoldAuth", "INSERT", expectedAuth, total);
            expected["UA_HoldAuth"] = expectedAuth;
            tc.Plan.RowCounts["UA_HoldAuth"] = (int)total;
        }

        static void VerifyFinalCounts(TxnCtx tc, List<AccountTableSpec> touched, Dictionary<string, long> expectedIns)
        {
            for (int i = 0; i < touched.Count; i++)
            {
                long want = 0;
                if (expectedIns != null)
                {
                    expectedIns.TryGetValue(touched[i].Table, out want);
                }
                long actual = AccountSqlExec.CountTargetRows(
                    tc.Conn, tc.Tx, touched[i], tc.Plan.Target, false, tc.Ops.ShortTimeoutSeconds);
                AccountRowGuard.AssertRowCount(touched[i].Table, "VERIFY", want, actual);
            }
        }

        static void FinishTxn(SqlTransaction tx, AccountPlan plan, bool dryRun)
        {
            if (dryRun)
            {
                tx.Rollback();
            }
            else
            {
                if (plan != null)
                {
                    plan.UfsystemCommitAttempted = true;
                }
                tx.Commit();
            }
        }

        static void SafeRollback(SqlTransaction tx)
        {
            try
            {
                if (tx != null && tx.Connection != null)
                {
                    tx.Rollback();
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
