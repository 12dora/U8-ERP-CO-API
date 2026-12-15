using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;

namespace U8Co
{
    // 账套维护 SQL 物理库与文件操作（磁盘空间、文件清单、安全删库、属主恢复与建目录），拆出保持单文件 <= 500 行。
    internal static class AccountSqlDbOps
    {
        public static Dictionary<string, long> QueryFixedDrivesMb(SqlConnection conn, AccountOpsConfig ops)
        {
            List<object[]> rows = AccountSqlExec.QueryRows(conn, null, "EXEC master.dbo.xp_fixeddrives;", ops.ShortTimeoutSeconds, null);
            Dictionary<string, long> map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rows.Count; i++)
            {
                string drive = Convert.ToString(rows[i][0], CultureInfo.InvariantCulture).Trim().ToUpperInvariant();
                long mb = Convert.ToInt64(rows[i][1], CultureInfo.InvariantCulture);
                if (drive.Length > 0)
                {
                    map[drive] = mb;
                }
            }
            return map;
        }

        public static DbFileMeta[] ReadDbFiles(SqlConnection conn, AccountOpsConfig ops, string dbName)
        {
            List<object[]> rows = AccountSqlExec.QueryRows(
                conn,
                null,
                "SELECT name, physical_name, type, (CAST(size AS bigint) * 8) / 1024 "
                    + "FROM sys.master_files WHERE database_id = DB_ID(@db) ORDER BY file_id ASC;",
                ops.ShortTimeoutSeconds,
                new SqlParameter[] { GlPostSql.P("@db", dbName) });
            DbFileMeta[] result = new DbFileMeta[rows.Count];
            for (int i = 0; i < rows.Count; i++)
            {
                result[i] = new DbFileMeta(
                    Convert.ToString(rows[i][0], CultureInfo.InvariantCulture),
                    Convert.ToString(rows[i][1], CultureInfo.InvariantCulture),
                    Convert.ToInt32(rows[i][2], CultureInfo.InvariantCulture),
                    Convert.ToInt64(rows[i][3], CultureInfo.InvariantCulture));
            }
            return result;
        }

        // 从备份文件头（RESTORE FILELISTONLY）读取逻辑文件清单与类型（D=数据，L=日志，其余拒绝）。
        public static DbFileMeta[] ReadBackupFileList(SqlConnection conn, AccountOpsConfig ops, string bakPath)
        {
            List<DbFileMeta> list = new List<DbFileMeta>();
            using (SqlCommand cmd = AccountSqlExec.Cmd(conn, null, AccountSql.BuildRestoreFileListSql(bakPath), ops.TxnTimeoutSeconds))
            using (SqlDataReader r = cmd.ExecuteReader())
            {
                int iLogical = r.GetOrdinal("LogicalName");
                int iPhysical = r.GetOrdinal("PhysicalName");
                int iType = r.GetOrdinal("Type");
                int iSize = r.GetOrdinal("Size");
                while (r.Read())
                {
                    string logical = Convert.ToString(r.GetValue(iLogical), CultureInfo.InvariantCulture);
                    string physical = Convert.ToString(r.GetValue(iPhysical), CultureInfo.InvariantCulture);
                    string typeFlag = Convert.ToString(r.GetValue(iType), CultureInfo.InvariantCulture).Trim().ToUpperInvariant();
                    long bytes = Convert.ToInt64(r.GetValue(iSize), CultureInfo.InvariantCulture);
                    int code = typeFlag == "D" ? 0 : (typeFlag == "L" ? 1 : 2);
                    list.Add(new DbFileMeta(logical, physical, code, bytes / (1024L * 1024L)));
                }
            }
            return list.ToArray();
        }

        public static string[] AllMasterFilePaths(SqlConnection conn, AccountOpsConfig ops)
        {
            List<object[]> rows = AccountSqlExec.QueryRows(
                conn, null, "SELECT physical_name FROM sys.master_files;", ops.ShortTimeoutSeconds, null);
            string[] paths = new string[rows.Count];
            for (int i = 0; i < rows.Count; i++)
            {
                paths[i] = Convert.ToString(rows[i][0], CultureInfo.InvariantCulture);
            }
            return paths;
        }

        // 安全删库：先 SET SINGLE_USER 再 DROP；若 DROP 失败且库仍在，尝试恢复 MULTI_USER，避免卡死在单用户态。
        public static bool DropDatabaseSafe(SqlConnection conn, AccountOpsConfig ops, string dbName, string target)
        {
            AccountSql.AssertDbBelongsToTarget(dbName, target);
            if (AccountSqlRead.DbId(conn, ops, dbName) == 0)
            {
                return false;
            }
            bool singleSet = false;
            try
            {
                if (AccountSqlExec.IsDbOnline(conn, ops, dbName))
                {
                    AccountSqlExec.ExecNonQuery(
                        conn, null, AccountSql.BuildSetSingleUserSql(dbName, target), ops.TxnTimeoutSeconds, null);
                    singleSet = true;
                }
                AccountSqlExec.ExecNonQuery(
                    conn, null, AccountSql.BuildDropOnlySql(dbName, target), ops.BackupTimeoutSeconds, null);
                return true;
            }
            catch (Exception)
            {
                if (singleSet)
                {
                    TryRestoreMultiUser(conn, ops, dbName, target);
                }
                throw;
            }
        }

        static void TryRestoreMultiUser(SqlConnection conn, AccountOpsConfig ops, string dbName, string target)
        {
            try
            {
                if (AccountSqlRead.DbId(conn, ops, dbName) > 0)
                {
                    AccountSqlExec.ExecNonQuery(
                        conn, null, AccountSql.BuildSetMultiUserSql(dbName, target), ops.ShortTimeoutSeconds, null);
                }
            }
            catch (Exception)
            {
            }
        }

        public static bool FileExistsOnSqlHost(SqlConnection conn, AccountOpsConfig ops, string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            try
            {
                List<object[]> rows = AccountSqlExec.QueryRows(
                    conn, null, "EXEC master.dbo.xp_fileexist @p;", ops.ShortTimeoutSeconds,
                    new SqlParameter[] { GlPostSql.P("@p", path) });
                return rows.Count > 0 && Convert.ToInt32(rows[0][0], CultureInfo.InvariantCulture) == 1;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static string QueryDbOwner(SqlConnection conn, AccountOpsConfig ops, string dbName)
        {
            using (SqlCommand cmd = AccountSqlExec.Cmd(
                conn, null, "SELECT SUSER_SNAME(owner_sid) FROM sys.databases WHERE name = @db;", ops.ShortTimeoutSeconds))
            {
                cmd.Parameters.Add(GlPostSql.P("@db", dbName));
                object val = cmd.ExecuteScalar();
                return (val == null || val is DBNull) ? "" : Convert.ToString(val, CultureInfo.InvariantCulture);
            }
        }

        public static void TryRestoreDbOwner(SqlConnection conn, AccountOpsConfig ops, string dbName, string owner)
        {
            if (string.IsNullOrEmpty(owner) || string.Equals(owner, "sa", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            using (SqlCommand check = AccountSqlExec.Cmd(
                conn, null, "SELECT TOP 1 1 FROM sys.server_principals WHERE name = @p;", ops.ShortTimeoutSeconds))
            {
                check.Parameters.Add(GlPostSql.P("@p", owner));
                object found = check.ExecuteScalar();
                if (found == null || found is DBNull)
                {
                    return;
                }
            }
            string escapedOwner = owner.Replace("]", "]]");
            AccountSqlExec.ExecNonQuery(
                conn, null, "ALTER AUTHORIZATION ON DATABASE::[" + dbName + "] TO [" + escapedOwner + "];",
                ops.ShortTimeoutSeconds, null);
        }

        public static void EnsureSqlDir(SqlConnection conn, AccountOpsConfig ops, string dir)
        {
            using (SqlCommand cmd = AccountSqlExec.Cmd(conn, null, "EXEC master.sys.xp_create_subdir @dir;", ops.ShortTimeoutSeconds))
            {
                cmd.Parameters.Add(GlPostSql.P("@dir", dir));
                cmd.ExecuteNonQuery();
            }
        }
    }

    internal static partial class AccountSql
    {
        // 在目标 UFDATA 库内建/升级标记表并写入唯一标记行（含来源证明 provenance_kind / provenance_detail）。
        public static string BuildMarkerUpsertSql(string dataDb, string target)
        {
            AssertAccount(target, "target");
            AssertDbBelongsToTarget(dataDb, target);
            string tbl = "[" + dataDb + "].dbo.[" + MarkerTable + "]";
            string objLiteral = EscapeLiteral(tbl);
            return "IF OBJECT_ID(N'" + objLiteral + "', N'U') IS NULL "
                + "CREATE TABLE " + tbl + " ("
                + "[version] int NOT NULL, [target_acc] nvarchar(3) NOT NULL, [source_acc] nvarchar(3) NOT NULL, "
                + "[created_at] datetime2(0) NOT NULL, [updated_at] datetime2(0) NOT NULL, "
                + "[created_by] nvarchar(128) NOT NULL, [updated_by] nvarchar(128) NOT NULL, "
                + "[provenance_kind] nvarchar(32) NOT NULL DEFAULT N'', "
                + "[provenance_detail] nvarchar(512) NOT NULL DEFAULT N'', "
                + "CONSTRAINT [PK_" + MarkerTable + "] PRIMARY KEY ([target_acc])); "
                + "IF COL_LENGTH(N'" + objLiteral + "', N'provenance_kind') IS NULL "
                + "ALTER TABLE " + tbl + " ADD [provenance_kind] nvarchar(32) NOT NULL DEFAULT N''; "
                + "IF COL_LENGTH(N'" + objLiteral + "', N'provenance_detail') IS NULL "
                + "ALTER TABLE " + tbl + " ADD [provenance_detail] nvarchar(512) NOT NULL DEFAULT N''; "
                + "DELETE FROM " + tbl + " WHERE [target_acc] <> N'" + target + "'; "
                + "IF EXISTS (SELECT 1 FROM " + tbl + " WHERE [target_acc] = N'" + target + "') "
                + "UPDATE " + tbl + " "
                + "SET [version] = @version, [source_acc] = @source, [updated_at] = @updatedAt, "
                + "[updated_by] = @updatedBy, [provenance_kind] = @provKind, [provenance_detail] = @provDetail "
                + "WHERE [target_acc] = N'" + target + "'; "
                + "ELSE INSERT INTO " + tbl + " "
                + "([version], [target_acc], [source_acc], [created_at], [updated_at], [created_by], [updated_by], "
                + "[provenance_kind], [provenance_detail]) "
                + "VALUES (@version, N'" + target + "', @source, @createdAt, @updatedAt, @createdBy, @updatedBy, "
                + "@provKind, @provDetail);";
        }
    }
}
