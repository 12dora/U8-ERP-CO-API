using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;

namespace U8Co
{
    // 目标账套标记信息（来自目标 UFDATA 的 dbo.u8co_test_account）。
    internal sealed class AccountMarkerInfo
    {
        public int Version;
        public string TargetAcc;
        public string SourceAcc;
        public DateTime CreatedAt;
        public DateTime UpdatedAt;
        public string CreatedBy;
        public string UpdatedBy;
        public string ProvenanceKind = "";
        public string ProvenanceDetail = "";
    }

    // 账套维护的标记读写、通道会话占用检测、msdb 还原历史查询与已标记测试账套清单读取。
    internal static class AccountSqlRead
    {
        // 校验目标账套没有未关闭的 e2e/通道会话（快照库、非 MULTI_USER、会话标记文件）。
        public static void CheckNoLaneSession(SqlConnection conn, AccountOpsConfig ops, string target, string dataDb, string metaDb)
        {
            List<object[]> rows = AccountSqlExec.QueryRows(
                conn, null, "SELECT name, source_database_id, user_access_desc FROM sys.databases;", ops.ShortTimeoutSeconds, null);
            LaneProbe probe = new LaneProbe();
            probe.Target = target;
            probe.DataDb = dataDb;
            probe.MetaDb = metaDb;
            probe.DataId = DbId(conn, ops, dataDb);
            probe.MetaId = DbId(conn, ops, metaDb);
            probe.SnapMarker = ops.EffectiveLaneSnapshotMarker();
            for (int i = 0; i < rows.Count; i++)
            {
                CheckLaneDbRow(rows[i], probe);
            }
            CheckLaneMarkerFile(conn, ops, target);
        }

        sealed class LaneProbe
        {
            public string Target;
            public string DataDb;
            public string MetaDb;
            public int DataId;
            public int MetaId;
            public string SnapMarker;
        }

        static void CheckLaneDbRow(object[] row, LaneProbe p)
        {
            string name = Convert.ToString(row[0], CultureInfo.InvariantCulture);
            int srcId = NullableInt(row[1]);
            string access = Convert.ToString(row[2], CultureInfo.InvariantCulture);
            if (IsTargetSnapshot(name, srcId, p))
            {
                throw new BridgeException(409, "lane_busy", "目标账套存在未关闭的测试通道快照：" + name);
            }
            if (IsTargetDbName(name, p.DataDb, p.MetaDb) && !string.Equals(access, "MULTI_USER", StringComparison.OrdinalIgnoreCase))
            {
                throw new BridgeException(409, "lane_busy", "目标账套数据库处于独占访问状态：" + name);
            }
        }

        static int NullableInt(object raw)
        {
            return (raw == null || raw is DBNull) ? 0 : Convert.ToInt32(raw, CultureInfo.InvariantCulture);
        }

        static bool IsTargetSnapshot(string name, int srcId, LaneProbe p)
        {
            if (srcId > 0 && (srcId == p.DataId || srcId == p.MetaId))
            {
                return true;
            }
            return AccountSql.IsLaneSnapshotName(name, p.Target, p.SnapMarker);
        }

        static bool IsTargetDbName(string name, string dataDb, string metaDb)
        {
            return string.Equals(name, dataDb, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, metaDb, StringComparison.OrdinalIgnoreCase);
        }

        static void CheckLaneMarkerFile(SqlConnection conn, AccountOpsConfig ops, string target)
        {
            string marker = ResolveLaneSessionPath(ops, target);
            if (string.IsNullOrEmpty(marker))
            {
                return;
            }
            bool exists = File.Exists(marker) || AccountSqlExec.FileExistsOnSqlHost(conn, ops, marker);
            if (exists)
            {
                throw new BridgeException(409, "lane_busy", "目标账套存在未关闭的通道会话标记");
            }
        }

        internal static string ResolveLaneSessionPath(AccountOpsConfig ops, string target)
        {
            string sessionFile = ops.EffectiveLaneSessionFile();
            string mapped;
            if (ops.LaneRoots != null && ops.LaneRoots.TryGetValue(target, out mapped) && !string.IsNullOrEmpty(mapped))
            {
                return Path.Combine(mapped, sessionFile);
            }
            string laneRoot = string.IsNullOrEmpty(ops.LaneRoot) ? Path.GetDirectoryName(Paths.Root) : ops.LaneRoot;
            if (string.IsNullOrEmpty(laneRoot))
            {
                return "";
            }
            string dirName = ops.EffectiveLaneDirPattern().Replace("{acc}", target);
            return Path.Combine(Path.Combine(laneRoot, dirName), sessionFile);
        }

        public static int DbId(SqlConnection conn, AccountOpsConfig ops, string dbName)
        {
            if (string.IsNullOrEmpty(dbName))
            {
                return 0;
            }
            using (SqlCommand cmd = AccountSqlExec.Cmd(conn, null, "SELECT ISNULL(DB_ID(@db), 0);", ops.ShortTimeoutSeconds))
            {
                cmd.Parameters.Add(GlPostSql.P("@db", dbName));
                return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
        }

        // 读取数据库的实时创建证明（database_id + create_date + 最近一次完整还原记录 id），供创建留证与删库前复核。
        public static AccountDbProof QueryDbProof(SqlConnection conn, AccountOpsConfig ops, string dbName)
        {
            if (string.IsNullOrEmpty(dbName))
            {
                return null;
            }
            List<object[]> rows = AccountSqlExec.QueryRows(
                conn,
                null,
                "SELECT database_id, create_date FROM sys.databases WHERE name = @db;",
                ops.ShortTimeoutSeconds,
                new SqlParameter[] { GlPostSql.P("@db", dbName) });
            if (rows.Count == 0)
            {
                return null;
            }
            AccountDbProof proof = new AccountDbProof();
            proof.Name = dbName;
            proof.DatabaseId = Convert.ToInt32(rows[0][0], CultureInfo.InvariantCulture);
            proof.CreateDateUtc = Convert.ToDateTime(rows[0][1], CultureInfo.InvariantCulture)
                .ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture);
            RestoreHistoryRecord hist = QueryLatestRestoreHistory(conn, ops, dbName);
            if (hist != null)
            {
                proof.RestoreHistoryId = hist.RestoreHistoryId;
            }
            return proof;
        }

        // 收编改名失败时的补偿：尽力清除刚写入的标记行，避免残留半收编态。
        public static void TryDeleteMarker(SqlConnection conn, AccountOpsConfig ops, string dataDb, string target)
        {
            try
            {
                AccountSql.AssertDbBelongsToTarget(dataDb, target);
                string tbl = "[" + dataDb + "].dbo.[" + AccountSql.MarkerTable + "]";
                if (!ObjectExists(conn, ops, tbl))
                {
                    return;
                }
                string sql = "DELETE FROM " + tbl + " WHERE [target_acc] = N'" + target + "';";
                AccountSqlExec.ExecNonQuery(conn, null, sql, ops.ShortTimeoutSeconds, null);
            }
            catch (Exception)
            {
            }
        }

        // 查询 msdb.dbo.restorehistory 中目标库最近一次完整还原（restore_type='D'）的来源库记录。
        public static RestoreHistoryRecord QueryLatestRestoreHistory(
            SqlConnection conn, AccountOpsConfig ops, string targetDb)
        {
            string sql = "SELECT TOP 1 r.restore_history_id, r.restore_date, b.database_name, b.backup_finish_date "
                + "FROM msdb.dbo.restorehistory r "
                + "JOIN msdb.dbo.backupset b ON b.backup_set_id = r.backup_set_id "
                + "WHERE r.destination_database_name = @db AND r.restore_type = 'D' "
                + "ORDER BY r.restore_date DESC, r.restore_history_id DESC;";
            List<object[]> rows = AccountSqlExec.QueryRows(
                conn, null, sql, ops.ShortTimeoutSeconds, new SqlParameter[] { GlPostSql.P("@db", targetDb) });
            if (rows.Count == 0)
            {
                return null;
            }
            RestoreHistoryRecord rec = new RestoreHistoryRecord();
            rec.RestoreHistoryId = Convert.ToInt64(rows[0][0], CultureInfo.InvariantCulture);
            rec.RestoreDate = Convert.ToDateTime(rows[0][1], CultureInfo.InvariantCulture);
            rec.SourceDatabaseName = rows[0][2] == null || rows[0][2] is DBNull
                ? ""
                : Convert.ToString(rows[0][2], CultureInfo.InvariantCulture).Trim();
            if (rows[0][3] != null && !(rows[0][3] is DBNull))
            {
                rec.BackupFinishDate = Convert.ToDateTime(rows[0][3], CultureInfo.InvariantCulture);
            }
            return rec;
        }

        // 读取目标账套的桥标记行（兼容 v1/v2 表结构）；不存在或 target_acc 不匹配返回 null。
        public static AccountMarkerInfo ReadMarker(SqlConnection conn, AccountOpsConfig ops, string dataDb, string target)
        {
            if (string.IsNullOrEmpty(dataDb) || DbId(conn, ops, dataDb) == 0 || !AccountSqlExec.IsDbOnline(conn, ops, dataDb))
            {
                return null;
            }
            AccountSql.AssertDbBelongsToTarget(dataDb, target);
            string tbl = "[" + dataDb + "].dbo.[" + AccountSql.MarkerTable + "]";
            if (!ObjectExists(conn, ops, tbl))
            {
                return null;
            }
            bool hasProv = HasColumn(conn, ops, tbl, "provenance_kind");
            string readSql = hasProv
                ? ("SELECT [version], [target_acc], [source_acc], [created_at], [updated_at], [created_by], [updated_by], "
                    + "[provenance_kind], [provenance_detail] FROM " + tbl + ";")
                : ("SELECT [version], [target_acc], [source_acc], [created_at], [updated_at], [created_by], [updated_by] "
                    + "FROM " + tbl + ";");
            List<object[]> rows = AccountSqlExec.QueryRows(conn, null, readSql, ops.ShortTimeoutSeconds, null);
            if (rows.Count != 1)
            {
                return null;
            }
            string markedTarget = Convert.ToString(rows[0][1], CultureInfo.InvariantCulture).Trim();
            if (!string.Equals(markedTarget, target, StringComparison.Ordinal))
            {
                return null;
            }
            return BuildMarker(rows[0], hasProv);
        }

        static bool ObjectExists(SqlConnection conn, AccountOpsConfig ops, string fullObjName)
        {
            string sql = "SELECT OBJECT_ID(N'" + AccountSql.EscapeLiteral(fullObjName) + "', N'U');";
            using (SqlCommand cmd = AccountSqlExec.Cmd(conn, null, sql, ops.ShortTimeoutSeconds))
            {
                object obj = cmd.ExecuteScalar();
                return obj != null && !(obj is DBNull);
            }
        }

        static bool HasColumn(SqlConnection conn, AccountOpsConfig ops, string fullObjName, string colName)
        {
            string sql = "SELECT COL_LENGTH(N'" + AccountSql.EscapeLiteral(fullObjName)
                + "', N'" + AccountSql.EscapeLiteral(colName) + "');";
            using (SqlCommand cmd = AccountSqlExec.Cmd(conn, null, sql, ops.ShortTimeoutSeconds))
            {
                object obj = cmd.ExecuteScalar();
                return obj != null && !(obj is DBNull);
            }
        }

        static AccountMarkerInfo BuildMarker(object[] row, bool hasProv)
        {
            AccountMarkerInfo m = new AccountMarkerInfo();
            m.Version = Convert.ToInt32(row[0], CultureInfo.InvariantCulture);
            m.TargetAcc = Convert.ToString(row[1], CultureInfo.InvariantCulture).Trim();
            m.SourceAcc = Convert.ToString(row[2], CultureInfo.InvariantCulture).Trim();
            m.CreatedAt = Convert.ToDateTime(row[3], CultureInfo.InvariantCulture);
            m.UpdatedAt = Convert.ToDateTime(row[4], CultureInfo.InvariantCulture);
            m.CreatedBy = Convert.ToString(row[5], CultureInfo.InvariantCulture);
            m.UpdatedBy = Convert.ToString(row[6], CultureInfo.InvariantCulture);
            if (hasProv && row.Length >= 9)
            {
                m.ProvenanceKind = row[7] == null || row[7] is DBNull ? "" : Convert.ToString(row[7], CultureInfo.InvariantCulture);
                m.ProvenanceDetail = row[8] == null || row[8] is DBNull ? "" : Convert.ToString(row[8], CultureInfo.InvariantCulture);
            }
            return m;
        }

        public static void WriteMarker(SqlConnection conn, AccountOpsConfig ops, AccountMarkerInfo marker, string dataDb)
        {
            string sql = AccountSql.BuildMarkerUpsertSql(dataDb, marker.TargetAcc);
            using (SqlCommand cmd = AccountSqlExec.Cmd(conn, null, sql, ops.ShortTimeoutSeconds))
            {
                cmd.Parameters.Add(GlPostSql.P("@version", marker.Version));
                cmd.Parameters.Add(GlPostSql.P("@source", marker.SourceAcc));
                cmd.Parameters.Add(GlPostSql.P("@createdAt", marker.CreatedAt));
                cmd.Parameters.Add(GlPostSql.P("@updatedAt", marker.UpdatedAt));
                cmd.Parameters.Add(GlPostSql.P("@createdBy", marker.CreatedBy ?? ""));
                cmd.Parameters.Add(GlPostSql.P("@updatedBy", marker.UpdatedBy ?? ""));
                cmd.Parameters.Add(GlPostSql.P("@provKind", marker.ProvenanceKind ?? ""));
                cmd.Parameters.Add(GlPostSql.P("@provDetail", marker.ProvenanceDetail ?? ""));
                cmd.ExecuteNonQuery();
            }
        }

        public static List<Dictionary<string, object>> ListMarkedAccounts(SqlConnection conn, AccountOpsConfig ops)
        {
            List<object[]> accounts = AccountSqlExec.QueryRows(
                conn,
                null,
                "SELECT a.cAcc_Id, a.cAcc_Name, d.iBeginYear, d.cDatabase "
                    + "FROM UFSystem.dbo.UA_Account a "
                    + "JOIN UFSystem.dbo.UA_AccountDatabase d ON d.cAcc_Id = a.cAcc_Id "
                    + "WHERE d.iEndYear IS NULL ORDER BY a.cAcc_Id ASC;",
                ops.ShortTimeoutSeconds,
                null);
            List<Dictionary<string, object>> items = new List<Dictionary<string, object>>();
            for (int i = 0; i < accounts.Count; i++)
            {
                Dictionary<string, object> one = TryMarkedItem(conn, ops, accounts[i]);
                if (one != null)
                {
                    items.Add(one);
                }
            }
            return items;
        }

        static Dictionary<string, object> TryMarkedItem(SqlConnection conn, AccountOpsConfig ops, object[] row)
        {
            string acc = Convert.ToString(row[0], CultureInfo.InvariantCulture).Trim();
            string name = Convert.ToString(row[1], CultureInfo.InvariantCulture).Trim();
            int beginYear = Convert.ToInt32(row[2], CultureInfo.InvariantCulture);
            string dataDb = Convert.ToString(row[3], CultureInfo.InvariantCulture).Trim();
            if (!AccountRange.IsAccountCode(acc)
                || !dataDb.StartsWith(AccountCopyData.Current.DataDbPrefix(acc), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            AccountMarkerInfo marker = ReadMarker(conn, ops, dataDb, acc);
            if (marker == null)
            {
                return null;
            }
            string metaDb = AccountSql.MetaDbName(acc);
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["number"] = acc;
            item["name"] = name;
            item["source"] = marker.SourceAcc;
            item["begin_year"] = beginYear;
            item["copied_at"] = marker.CreatedAt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            item["updated_at"] = marker.UpdatedAt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            item["created_by"] = marker.CreatedBy;
            if (!string.IsNullOrEmpty(marker.ProvenanceKind))
            {
                item["provenance_kind"] = marker.ProvenanceKind;
            }
            item["data_db"] = dataDb;
            item["meta_db"] = metaDb;
            item["size_mb"] = TotalSizeMb(conn, ops, dataDb, metaDb);
            return item;
        }

        static long TotalSizeMb(SqlConnection conn, AccountOpsConfig ops, string dataDb, string metaDb)
        {
            using (SqlCommand cmd = AccountSqlExec.Cmd(
                conn,
                null,
                "SELECT ISNULL(SUM(CAST(size AS bigint) * 8) / 1024, 0) FROM sys.master_files "
                    + "WHERE database_id IN (DB_ID(@d), DB_ID(@m));",
                ops.ShortTimeoutSeconds))
            {
                cmd.Parameters.Add(GlPostSql.P("@d", dataDb));
                cmd.Parameters.Add(GlPostSql.P("@m", metaDb));
                return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
        }
    }
}
