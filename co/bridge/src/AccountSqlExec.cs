using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;

namespace U8Co
{
    // 来源账套基础信息（来自 UFSystem）。
    internal sealed class AccountSourceInfo
    {
        public string Acc;
        public string Name;
        public int BeginYear;
        public string DataDb;
        public string MetaDb;
    }

    // 暂存的 UA_Identity 行（在来源库 COPY_ONLY 备份完成后立即读取）。
    internal sealed class IdentityRow
    {
        public string VouchType;
        public long FatherId;
        public long ChildId;
    }

    // 账套维护 SQL 执行层（复用 AccConnStore.ResolveServerConn 的 U8 数据库连接并切换至 master 库，绝不落盘、审计或返回连接串）。
    internal static class AccountSqlExec
    {
        const string AppLockResource = "u8co_account_ops_global";

        public static SqlConnection Open(string connStr)
        {
            SqlConnection conn = new SqlConnection(connStr);
            conn.Open();
            return conn;
        }

        // 在 SQL Server 上占用会话级排他应用锁（防止不同桥实例同时对同一 SQL Server 执行账套维护）。
        public static void AcquireAppLock(SqlConnection conn, AccountOpsConfig ops)
        {
            using (SqlCommand cmd = Cmd(conn, null, "master.dbo.sp_getapplock", ops.ShortTimeoutSeconds))
            {
                cmd.CommandType = CommandType.StoredProcedure;
                cmd.Parameters.Add(GlPostSql.P("@Resource", AppLockResource));
                cmd.Parameters.Add(GlPostSql.P("@LockMode", "Exclusive"));
                cmd.Parameters.Add(GlPostSql.P("@LockOwner", "Session"));
                cmd.Parameters.Add(GlPostSql.P("@LockTimeout", 0));
                SqlParameter ret = new SqlParameter("@RETURN_VALUE", SqlDbType.Int);
                ret.Direction = ParameterDirection.ReturnValue;
                cmd.Parameters.Add(ret);
                cmd.ExecuteNonQuery();
                int code = ret.Value == null || ret.Value is DBNull
                    ? -999
                    : Convert.ToInt32(ret.Value, CultureInfo.InvariantCulture);
                if (code < 0)
                {
                    throw new BridgeException(409, "job_busy", "数据库侧已有账套维护任务正在执行，同一时刻只允许一个任务");
                }
            }
        }

        public static void ReleaseAppLock(SqlConnection conn, AccountOpsConfig ops)
        {
            try
            {
                if (conn == null || conn.State != ConnectionState.Open)
                {
                    return;
                }
                using (SqlCommand cmd = Cmd(conn, null, "master.dbo.sp_releaseapplock", ops.ShortTimeoutSeconds))
                {
                    cmd.CommandType = CommandType.StoredProcedure;
                    cmd.Parameters.Add(GlPostSql.P("@Resource", AppLockResource));
                    cmd.Parameters.Add(GlPostSql.P("@LockOwner", "Session"));
                    cmd.ExecuteNonQuery();
                }
            }
            catch (Exception)
            {
            }
        }

        // 事务级排他应用锁：替代对大表（如 UA_HoldAuth / UA_Message）全量加 UPDLOCK 导致的表锁升级。
        public static void AcquireTxnAppLock(SqlConnection conn, SqlTransaction tx, AccountOpsConfig ops, string target)
        {
            using (SqlCommand cmd = Cmd(conn, tx, "master.dbo.sp_getapplock", ops.ShortTimeoutSeconds))
            {
                cmd.CommandType = CommandType.StoredProcedure;
                cmd.Parameters.Add(GlPostSql.P("@Resource", "u8co_acct_ufsys_" + target));
                cmd.Parameters.Add(GlPostSql.P("@LockMode", "Exclusive"));
                cmd.Parameters.Add(GlPostSql.P("@LockOwner", "Transaction"));
                cmd.Parameters.Add(GlPostSql.P("@LockTimeout", ops.LockTimeoutMs));
                SqlParameter ret = new SqlParameter("@RETURN_VALUE", SqlDbType.Int);
                ret.Direction = ParameterDirection.ReturnValue;
                cmd.Parameters.Add(ret);
                cmd.ExecuteNonQuery();
                int code = ret.Value == null || ret.Value is DBNull
                    ? -999
                    : Convert.ToInt32(ret.Value, CultureInfo.InvariantCulture);
                if (code < 0)
                {
                    throw new BridgeException(409, "job_busy", "目标账套 UFSystem 写入事务锁正被占用，请稍后重试");
                }
            }
        }

        public static void CheckSysAdmin(SqlConnection conn, AccountOpsConfig ops)
        {
            using (SqlCommand cmd = Cmd(conn, null, "SELECT IS_SRVROLEMEMBER(N'sysadmin');", ops.ShortTimeoutSeconds))
            {
                object val = cmd.ExecuteScalar();
                int ok = (val == null || val is DBNull) ? 0 : Convert.ToInt32(val, CultureInfo.InvariantCulture);
                if (ok != 1)
                {
                    throw new BridgeException(503, "unavailable", "账套维护所用的 U8 数据库连接缺少 sysadmin 权限")
                        .WithHint("请确认 U8 应用服务器数据库登录具备 sysadmin 权限");
                }
            }
        }

        public static AccountSourceInfo LoadAccountInfo(SqlConnection conn, AccountOpsConfig ops, string acc)
        {
            string name = QueryAccountName(conn, ops, acc);
            if (name == null)
            {
                throw new BridgeException(404, "not_found", "账套不存在：" + acc);
            }
            List<object[]> dbs = QueryRows(
                conn,
                null,
                "SELECT iBeginYear, cDatabase FROM UFSystem.dbo.UA_AccountDatabase WHERE cAcc_Id = @acc ORDER BY iBeginYear ASC;",
                ops.ShortTimeoutSeconds,
                new SqlParameter[] { GlPostSql.P("@acc", acc) });
            if (dbs.Count == 0)
            {
                throw new BridgeException(409, "state_mismatch", "账套缺少数据库登记：" + acc);
            }
            if (dbs.Count > 1)
            {
                throw new BridgeException(409, "state_mismatch", "暂不支持多年度分库账套的自动维护：" + acc);
            }
            int beginYear = Convert.ToInt32(dbs[0][0], CultureInfo.InvariantCulture);
            string dataDb = Convert.ToString(dbs[0][1], CultureInfo.InvariantCulture).Trim();
            string metaDb = AccountSql.MetaDbName(acc);
            VerifyDbOnline(conn, ops, dataDb);
            VerifyDbOnline(conn, ops, metaDb);
            AccountSourceInfo info = new AccountSourceInfo();
            info.Acc = acc;
            info.Name = name;
            info.BeginYear = beginYear;
            info.DataDb = dataDb;
            info.MetaDb = metaDb;
            return info;
        }

        // 尝试读取目标账套登记信息（不要求数据库在线或存在，供删除/清理恢复路径使用）。
        public static AccountSourceInfo TryLoadAccountInfo(SqlConnection conn, AccountOpsConfig ops, string acc)
        {
            string name = QueryAccountName(conn, ops, acc);
            if (name == null)
            {
                return null;
            }
            List<object[]> dbs = QueryRows(
                conn,
                null,
                "SELECT iBeginYear, cDatabase FROM UFSystem.dbo.UA_AccountDatabase WHERE cAcc_Id = @acc ORDER BY iBeginYear ASC;",
                ops.ShortTimeoutSeconds,
                new SqlParameter[] { GlPostSql.P("@acc", acc) });
            if (dbs.Count != 1)
            {
                return null;
            }
            AccountSourceInfo info = new AccountSourceInfo();
            info.Acc = acc;
            info.Name = name;
            info.BeginYear = Convert.ToInt32(dbs[0][0], CultureInfo.InvariantCulture);
            info.DataDb = Convert.ToString(dbs[0][1], CultureInfo.InvariantCulture).Trim();
            info.MetaDb = AccountSql.MetaDbName(acc);
            return info;
        }

        public static string QueryAccountName(SqlConnection conn, AccountOpsConfig ops, string acc)
        {
            using (SqlCommand cmd = Cmd(
                conn, null, "SELECT TOP 1 cAcc_Name FROM UFSystem.dbo.UA_Account WHERE cAcc_Id = @acc;", ops.ShortTimeoutSeconds))
            {
                cmd.Parameters.Add(GlPostSql.P("@acc", acc));
                object val = cmd.ExecuteScalar();
                if (val == null || val is DBNull)
                {
                    return null;
                }
                return Convert.ToString(val, CultureInfo.InvariantCulture).Trim();
            }
        }

        // 从 UFSystem 目录实测 UA_Account.cAcc_Name 的字符上限（nvarchar 按字节数折半）。
        public static int QueryAccountNameMaxLength(SqlConnection conn, SqlTransaction tx, AccountOpsConfig ops)
        {
            const string sql = "SELECT c.max_length, t.name FROM UFSystem.sys.columns c "
                + "JOIN UFSystem.sys.types t ON t.user_type_id = c.user_type_id "
                + "WHERE c.object_id = OBJECT_ID(N'UFSystem.dbo.UA_Account') AND c.name = N'cAcc_Name';";
            List<object[]> rows = QueryRows(conn, tx, sql, ops.ShortTimeoutSeconds, null);
            if (rows.Count == 0 || rows[0][0] == null || rows[0][0] is DBNull)
            {
                return AccountCopyData.Current.Naming.AccountNameMaxLength;
            }
            int rawLen = Convert.ToInt32(rows[0][0], CultureInfo.InvariantCulture);
            string typ = Convert.ToString(rows[0][1], CultureInfo.InvariantCulture);
            if (rawLen <= 0)
            {
                return AccountCopyData.Current.Naming.AccountNameMaxLength;
            }
            bool isUnicode = typ.StartsWith("n", StringComparison.OrdinalIgnoreCase);
            return isUnicode ? (rawLen / 2) : rawLen;
        }

        // 事务提交前回读目标账套的 cAcc_Name（须严格只有 1 行）。
        public static string QueryTargetAccountNameInTxn(
            SqlConnection conn, SqlTransaction tx, AccountOpsConfig ops, string target)
        {
            List<object[]> rows = QueryRows(
                conn, tx, AccountSql.BuildSelectAccountNameSql(target), ops.ShortTimeoutSeconds, null);
            if (rows.Count != 1 || rows[0][0] == null || rows[0][0] is DBNull)
            {
                return null;
            }
            return Convert.ToString(rows[0][0], CultureInfo.InvariantCulture).Trim();
        }

        public static bool IsDbOnline(SqlConnection conn, AccountOpsConfig ops, string dbName)
        {
            using (SqlCommand cmd = Cmd(conn, null, "SELECT state_desc FROM sys.databases WHERE name = @db;", ops.ShortTimeoutSeconds))
            {
                cmd.Parameters.Add(GlPostSql.P("@db", dbName));
                object val = cmd.ExecuteScalar();
                return val != null && !(val is DBNull)
                    && string.Equals(Convert.ToString(val, CultureInfo.InvariantCulture), "ONLINE", StringComparison.OrdinalIgnoreCase);
            }
        }

        static void VerifyDbOnline(SqlConnection conn, AccountOpsConfig ops, string dbName)
        {
            using (SqlCommand cmd = Cmd(conn, null, "SELECT state_desc FROM sys.databases WHERE name = @db;", ops.ShortTimeoutSeconds))
            {
                cmd.Parameters.Add(GlPostSql.P("@db", dbName));
                object val = cmd.ExecuteScalar();
                if (val == null || val is DBNull)
                {
                    throw new BridgeException(409, "state_mismatch", "数据库不存在：" + dbName);
                }
                string state = Convert.ToString(val, CultureInfo.InvariantCulture);
                if (!string.Equals(state, "ONLINE", StringComparison.OrdinalIgnoreCase))
                {
                    throw new BridgeException(409, "state_mismatch", "数据库未处于 ONLINE 状态：" + dbName);
                }
            }
        }

        // 复制前核对：目标账套在 UFSystem 全部核心表 + 运行期表与 sys.databases 均完全不存在。
        public static void CheckTargetAbsent(
            SqlConnection conn, SqlTransaction tx, AccountOpsConfig ops, string target, string dataDb, string metaDb)
        {
            Dictionary<string, object> residue = FindTargetResidue(conn, tx, ops, target);
            if (residue.Count > 0)
            {
                Dictionary<string, object> detail = new Dictionary<string, object>();
                detail["residue"] = residue;
                throw new BridgeException(409, "account_exists", "目标账套在 UFSystem 仍有残留记录").WithDetail(detail);
            }
            if (tx != null)
            {
                return;
            }
            string prefix = AccountCopyData.Current.DataDbPrefix(target) + "%";
            List<object[]> found = QueryRows(
                conn,
                null,
                "SELECT name FROM sys.databases WHERE name = @d OR name = @m OR name LIKE @p;",
                ops.ShortTimeoutSeconds,
                new SqlParameter[] { GlPostSql.P("@d", dataDb), GlPostSql.P("@m", metaDb), GlPostSql.P("@p", prefix) });
            if (found.Count > 0)
            {
                throw new BridgeException(409, "account_exists", "目标账套数据库已存在：" + Convert.ToString(found[0][0], CultureInfo.InvariantCulture));
            }
        }

        static Dictionary<string, object> FindTargetResidue(
            SqlConnection conn, SqlTransaction tx, AccountOpsConfig ops, string target)
        {
            Dictionary<string, object> residue = new Dictionary<string, object>(StringComparer.Ordinal);
            AccountCopyData data = AccountCopyData.Current;
            CollectResidue(conn, tx, ops, data.CoreTables, target, residue);
            CollectResidue(conn, tx, ops, data.RuntimeTables, target, residue);
            return residue;
        }

        static void CollectResidue(
            SqlConnection conn, SqlTransaction tx, AccountOpsConfig ops,
            AccountTableSpec[] specs, string target, Dictionary<string, object> residue)
        {
            for (int i = 0; i < specs.Length; i++)
            {
                long cnt = CountTargetRows(conn, tx, specs[i], target, false, ops.ShortTimeoutSeconds);
                if (cnt > 0)
                {
                    residue[specs[i].Table] = cnt;
                }
            }
        }

        public static long CountTargetRows(
            SqlConnection conn, SqlTransaction tx, AccountTableSpec spec, string target, bool locked, int timeoutSec)
        {
            string sql = locked
                ? AccountSql.BuildCountTargetLockedSql(spec, target)
                : AccountSql.BuildCountTargetSql(spec, target);
            using (SqlCommand cmd = Cmd(conn, tx, sql, timeoutSec))
            {
                object val = cmd.ExecuteScalar();
                return (val == null || val is DBNull) ? 0L : Convert.ToInt64(val, CultureInfo.InvariantCulture);
            }
        }

        public static Dictionary<string, long> QueryFixedDrivesMb(SqlConnection conn, AccountOpsConfig ops)
        {
            return AccountSqlDbOps.QueryFixedDrivesMb(conn, ops);
        }

        public static DbFileMeta[] ReadDbFiles(SqlConnection conn, AccountOpsConfig ops, string dbName)
        {
            return AccountSqlDbOps.ReadDbFiles(conn, ops, dbName);
        }

        public static DbFileMeta[] ReadBackupFileList(SqlConnection conn, AccountOpsConfig ops, string bakPath)
        {
            return AccountSqlDbOps.ReadBackupFileList(conn, ops, bakPath);
        }

        public static string[] AllMasterFilePaths(SqlConnection conn, AccountOpsConfig ops)
        {
            return AccountSqlDbOps.AllMasterFilePaths(conn, ops);
        }

        public static string[] LoadWritableColumns(SqlConnection conn, SqlTransaction tx, AccountOpsConfig ops, string table)
        {
            string sql = "SELECT name FROM UFSystem.sys.columns "
                + "WHERE object_id = OBJECT_ID(N'UFSystem.dbo.[' + @t + N']') "
                + "AND is_computed = 0 AND is_identity = 0 AND system_type_id <> 189 ORDER BY column_id ASC;";
            List<object[]> rows = QueryRows(conn, tx, sql, ops.ShortTimeoutSeconds, new SqlParameter[] { GlPostSql.P("@t", table) });
            string[] cols = new string[rows.Count];
            for (int i = 0; i < rows.Count; i++)
            {
                cols[i] = Convert.ToString(rows[i][0], CultureInfo.InvariantCulture);
            }
            AccountTableSpec spec = AccountCopyData.Current.FindTable(table);
            return spec == null ? cols : AccountCopySchema.FilterWritableColumns(spec, cols);
        }

        public static List<IdentityRow> StageIdentity(SqlConnection conn, AccountOpsConfig ops, string source)
        {
            AccountTableSpec spec = AccountCopyData.Current.FindTable("UA_Identity");
            string vtCol = spec.RoleColumn("vouchType", "cVouchType");
            string fatherCol = spec.RoleColumn("fatherId", "iFatherId");
            string childCol = spec.RoleColumn("childId", "iChildId");
            string sql = "SELECT [" + vtCol + "], [" + fatherCol + "], [" + childCol + "] "
                + "FROM UFSystem.dbo.[" + spec.Table + "] WHERE [" + spec.AccColumn + "] = @src;";
            List<object[]> rows = QueryRows(
                conn,
                null,
                sql,
                ops.ShortTimeoutSeconds,
                new SqlParameter[] { GlPostSql.P("@src", source) });
            List<IdentityRow> list = new List<IdentityRow>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                IdentityRow r = new IdentityRow();
                r.VouchType = Convert.ToString(rows[i][0], CultureInfo.InvariantCulture);
                r.FatherId = Convert.ToInt64(rows[i][1], CultureInfo.InvariantCulture);
                r.ChildId = Convert.ToInt64(rows[i][2], CultureInfo.InvariantCulture);
                list.Add(r);
            }
            return list;
        }

        public static bool DropDatabaseSafe(SqlConnection conn, AccountOpsConfig ops, string dbName, string target)
        {
            return AccountSqlDbOps.DropDatabaseSafe(conn, ops, dbName, target);
        }

        public static bool FileExistsOnSqlHost(SqlConnection conn, AccountOpsConfig ops, string path)
        {
            return AccountSqlDbOps.FileExistsOnSqlHost(conn, ops, path);
        }

        public static string QueryDbOwner(SqlConnection conn, AccountOpsConfig ops, string dbName)
        {
            return AccountSqlDbOps.QueryDbOwner(conn, ops, dbName);
        }

        public static void TryRestoreDbOwner(SqlConnection conn, AccountOpsConfig ops, string dbName, string owner)
        {
            AccountSqlDbOps.TryRestoreDbOwner(conn, ops, dbName, owner);
        }

        public static void EnsureSqlDir(SqlConnection conn, AccountOpsConfig ops, string dir)
        {
            AccountSqlDbOps.EnsureSqlDir(conn, ops, dir);
        }

        public static int ExecBackupOrRestore(SqlConnection conn, AccountOpsConfig ops, string sql)
        {
            return ExecNonQuery(conn, null, sql, ops.BackupTimeoutSeconds, null);
        }

        // 执行经词法守卫校验的单条 UFSystem DML，并在同一批内 SELECT @@ROWCOUNT 返回（不受触发器行数干扰）。
        public static long ExecDmlRowCount(
            SqlConnection conn, SqlTransaction tx, string guardedDml, string target, int timeoutSec, SqlParameter[] args)
        {
            string batch = AccountSql.WrapDmlRowCount(guardedDml, target);
            using (SqlCommand cmd = Cmd(conn, tx, batch, timeoutSec))
            {
                if (args != null)
                {
                    cmd.Parameters.AddRange(args);
                }
                object val = cmd.ExecuteScalar();
                if (val == null || val is DBNull)
                {
                    throw new BridgeException(409, "rowcount_mismatch", "UFSystem 写入未返回 @@ROWCOUNT，事务已回滚");
                }
                return Convert.ToInt64(val, CultureInfo.InvariantCulture);
            }
        }

        public static int ExecNonQuery(
            SqlConnection conn, SqlTransaction tx, string sql, int timeoutSec, SqlParameter[] args)
        {
            using (SqlCommand cmd = Cmd(conn, tx, sql, timeoutSec))
            {
                if (args != null)
                {
                    cmd.Parameters.AddRange(args);
                }
                return cmd.ExecuteNonQuery();
            }
        }

        public static List<object[]> QueryRows(
            SqlConnection conn, SqlTransaction tx, string sql, int timeoutSec, SqlParameter[] args)
        {
            List<object[]> list = new List<object[]>();
            using (SqlCommand cmd = Cmd(conn, tx, sql, timeoutSec))
            {
                if (args != null)
                {
                    cmd.Parameters.AddRange(args);
                }
                using (SqlDataReader r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        object[] row = new object[r.FieldCount];
                        r.GetValues(row);
                        list.Add(row);
                    }
                }
            }
            return list;
        }

        internal static SqlCommand Cmd(SqlConnection conn, SqlTransaction tx, string sql, int timeoutSec)
        {
            SqlCommand cmd = new SqlCommand(sql, conn, tx);
            cmd.CommandTimeout = timeoutSec;
            return cmd;
        }
    }
}
