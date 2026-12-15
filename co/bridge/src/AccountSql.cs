using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 账套维护的全部 T-SQL 构造（纯函数，--selftest 直接覆盖）。
    // 表结构与命名模式来自内嵌数据文件 AccountCopyData；所有 UFSystem 写入语句经 AccountSqlGuard 词法解析断言；
    // 所有 RESTORE 均不带 REPLACE。
    internal static partial class AccountSql
    {
        static readonly Regex SafeIdent = new Regex("^[A-Za-z_][A-Za-z0-9_]*\\z", RegexOptions.CultureInvariant);
        static readonly Regex SafeTempTable = new Regex("^#[A-Za-z_][A-Za-z0-9_]*\\z", RegexOptions.CultureInvariant);
        static readonly Regex SafeDbName = new Regex("^[A-Za-z0-9_]+\\z", RegexOptions.CultureInvariant);
        static readonly Regex ReplaceClause = new Regex("\\bREPLACE\\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string MarkerTable
        {
            get { return AccountCopyData.Current.MarkerTable; }
        }

        public static int MarkerVersion
        {
            get { return AccountCopyData.Current.MarkerVersion; }
        }

        public static string DataDbName(string acc, int beginYear)
        {
            return AccountCopyData.Current.FormatDataDb(acc, beginYear);
        }

        public static string MetaDbName(string acc)
        {
            return AccountCopyData.Current.FormatMetaDb(acc);
        }

        public static string BuildBackupCopyOnlySql(string dbName, string bakPath)
        {
            AssertDbName(dbName);
            string escapedPath = EscapeLiteral(bakPath);
            return "BACKUP DATABASE [" + dbName + "] TO DISK = N'" + escapedPath
                + "' WITH COPY_ONLY, CHECKSUM, COMPRESSION, INIT;";
        }

        public static string BuildRestoreFileListSql(string bakPath)
        {
            if (string.IsNullOrEmpty(bakPath))
            {
                throw new InvalidOperationException("备份路径为空");
            }
            return "RESTORE FILELISTONLY FROM DISK = N'" + EscapeLiteral(bakPath) + "';";
        }

        // RESTORE WITH MOVE（严格不带 REPLACE，避免覆盖已有数据库）。
        public static string BuildRestoreMoveSql(string dbName, string bakPath, FileMove[] moves)
        {
            AssertDbName(dbName);
            if (moves == null || moves.Length == 0)
            {
                throw new InvalidOperationException("缺少数据库文件迁移清单");
            }
            StringBuilder sb = new StringBuilder();
            sb.Append("RESTORE DATABASE [").Append(dbName).Append("] FROM DISK = N'")
              .Append(EscapeLiteral(bakPath)).Append("' WITH ");
            for (int i = 0; i < moves.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }
                sb.Append("MOVE N'").Append(EscapeLiteral(moves[i].LogicalName))
                  .Append("' TO N'").Append(EscapeLiteral(moves[i].TargetPath)).Append("'");
            }
            sb.Append(", CHECKSUM, RECOVERY;");
            string sql = sb.ToString();
            if (ReplaceClause.IsMatch(sql))
            {
                throw new InvalidOperationException("RESTORE 语句禁止出现 REPLACE");
            }
            return sql;
        }

        public static string BuildSetSingleUserSql(string dbName, string target)
        {
            AssertAccount(target, "target");
            AssertDbBelongsToTarget(dbName, target);
            return "ALTER DATABASE [" + dbName + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;";
        }

        public static string BuildSetMultiUserSql(string dbName, string target)
        {
            AssertAccount(target, "target");
            AssertDbBelongsToTarget(dbName, target);
            return "ALTER DATABASE [" + dbName + "] SET MULTI_USER;";
        }

        public static string BuildDropOnlySql(string dbName, string target)
        {
            AssertAccount(target, "target");
            AssertDbBelongsToTarget(dbName, target);
            return "DROP DATABASE [" + dbName + "];";
        }

        public static string BuildDropDatabaseSql(string dbName, string target)
        {
            return BuildSetSingleUserSql(dbName, target) + " " + BuildDropOnlySql(dbName, target);
        }

        // 事务内按目标账套加行级更新锁并统计目标行数（不碰非目标行）。
        public static string BuildCountTargetLockedSql(AccountTableSpec spec, string target)
        {
            AssertAccount(target, "target");
            AssertIdent(spec.Table);
            AssertIdent(spec.AccColumn);
            return "SELECT COUNT_BIG(*) FROM UFSystem.dbo.[" + spec.Table + "] WITH (ROWLOCK, UPDLOCK) "
                + "WHERE [" + spec.AccColumn + "] = N'" + target + "';";
        }

        public static string BuildCountTargetSql(AccountTableSpec spec, string target)
        {
            AssertAccount(target, "target");
            AssertIdent(spec.Table);
            AssertIdent(spec.AccColumn);
            return "SELECT COUNT_BIG(*) FROM UFSystem.dbo.[" + spec.Table + "] "
                + "WHERE [" + spec.AccColumn + "] = N'" + target + "';";
        }

        // 非目标行谓词（显式包含 NULL 账套列，避免漏掉如 UA_SupAuths 的 NULL 行）。
        public static string BuildNonTargetPredicate(AccountTableSpec spec, string target)
        {
            AssertAccount(target, "target");
            AssertIdent(spec.AccColumn);
            return "([" + spec.AccColumn + "] IS NULL OR [" + spec.AccColumn + "] <> N'" + target + "')";
        }

        public static string BuildDeleteTargetSql(AccountTableSpec spec, string target)
        {
            AssertAccount(target, "target");
            AssertIdent(spec.Table);
            AssertIdent(spec.AccColumn);
            string sql = "DELETE FROM UFSystem.dbo.[" + spec.Table + "] WITH (ROWLOCK) "
                + "WHERE [" + spec.AccColumn + "] = N'" + target + "';";
            AssertTargetFiltered(sql, target);
            return sql;
        }

        public static string BuildDeleteTargetBatchSql(AccountTableSpec spec, string target, int batchSize)
        {
            AssertAccount(target, "target");
            AssertIdent(spec.Table);
            AssertIdent(spec.AccColumn);
            if (batchSize <= 0 || batchSize >= 5000)
            {
                throw new InvalidOperationException("批量大小必须在 1 到 4999 之间");
            }
            string sql = "DELETE TOP (" + batchSize.ToString(CultureInfo.InvariantCulture) + ") "
                + "FROM UFSystem.dbo.[" + spec.Table + "] WITH (ROWLOCK) "
                + "WHERE [" + spec.AccColumn + "] = N'" + target + "';";
            AssertTargetFiltered(sql, target);
            return sql;
        }

        public static string BuildInsertAccountSql(string[] columns, string source, string target)
        {
            AssertPair(source, target);
            AccountTableSpec spec = NeedSpec("UA_Account");
            Dictionary<string, string> overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            overrides[spec.AccColumn] = "N'" + target + "'";
            overrides[spec.RoleColumn("name", "cAcc_Name")] = "@accName";
            overrides[spec.RoleColumn("path", "cAcc_Path")] = "@accPath";
            string sql = BuildCopySelect(spec.Table, columns, overrides, spec.AccColumn, source, null);
            AssertTargetFiltered(sql, target);
            return sql;
        }

        // 仅用于 adopt 等场景在 UFSystem 事务内将目标账套名改为带测试前缀的名称。
        public static string BuildUpdateAccountNameSql(string target)
        {
            AssertAccount(target, "target");
            AccountTableSpec spec = NeedSpec("UA_Account");
            string nameCol = spec.RoleColumn("name", "cAcc_Name");
            string sql = "UPDATE UFSystem.dbo.[" + spec.Table + "] WITH (ROWLOCK) "
                + "SET [" + nameCol + "] = @accName WHERE [" + spec.AccColumn + "] = N'" + target + "';";
            AssertTargetFiltered(sql, target);
            return sql;
        }

        public static string BuildSelectAccountNameSql(string target)
        {
            AssertAccount(target, "target");
            AccountTableSpec spec = NeedSpec("UA_Account");
            string nameCol = spec.RoleColumn("name", "cAcc_Name");
            return "SELECT [" + nameCol + "] FROM UFSystem.dbo.[" + spec.Table + "] "
                + "WHERE [" + spec.AccColumn + "] = N'" + target + "';";
        }

        public static string BuildInsertAccountDbSql(string target)
        {
            AssertAccount(target, "target");
            AccountTableSpec spec = NeedSpec("UA_AccountDatabase");
            string beginCol = spec.RoleColumn("beginYear", "iBeginYear");
            string endCol = spec.RoleColumn("endYear", "iEndYear");
            string dbCol = spec.RoleColumn("database", "cDatabase");
            string sql = "INSERT INTO UFSystem.dbo.[" + spec.Table + "] WITH (ROWLOCK) "
                + "([" + spec.AccColumn + "], [" + beginCol + "], [" + endCol + "], [" + dbCol + "]) "
                + "VALUES (N'" + target + "', @beginYear, NULL, @dataDb);";
            AssertTargetFiltered(sql, target);
            return sql;
        }

        public static string BuildInsertPeriodSql(string[] columns, string source, string target)
        {
            AssertPair(source, target);
            AccountTableSpec spec = NeedSpec("UA_Period");
            Dictionary<string, string> overrides = TargetAccOverride(spec.AccColumn, target);
            string sql = BuildCopySelect(spec.Table, columns, overrides, spec.AccColumn, source, null);
            AssertTargetFiltered(sql, target);
            return sql;
        }

        public static string BuildInsertAccountSubSql(string[] columns, string source, string target)
        {
            AssertPair(source, target);
            AccountTableSpec spec = NeedSpec("UA_Account_sub");
            Dictionary<string, string> overrides = TargetAccOverride(spec.AccColumn, target);
            string extra = BuildNullSafeNotIn(spec.ExcludeColumn, spec.ExcludeValues);
            string sql = BuildCopySelect(spec.Table, columns, overrides, spec.AccColumn, source, extra);
            AssertTargetFiltered(sql, target);
            return sql;
        }

        public static string BuildInsertIdentityRowSql(string target)
        {
            AssertAccount(target, "target");
            AccountTableSpec spec = NeedSpec("UA_Identity");
            string vtCol = spec.RoleColumn("vouchType", "cVouchType");
            string fatherCol = spec.RoleColumn("fatherId", "iFatherId");
            string childCol = spec.RoleColumn("childId", "iChildId");
            string sql = "INSERT INTO UFSystem.dbo.[" + spec.Table + "] WITH (ROWLOCK) "
                + "([" + spec.AccColumn + "], [" + vtCol + "], [" + fatherCol + "], [" + childCol + "]) "
                + "VALUES (N'" + target + "', @vouchType, @fatherId, @childId);";
            AssertTargetFiltered(sql, target);
            return sql;
        }

        // 复制 UA_HoldAuth：来源账套权限行排除 excludeOps 与 skipOps（NULL 安全 NOT IN）。
        public static string BuildInsertHoldAuthSql(
            string[] columns, string source, string target, string[] skipUsers)
        {
            AssertPair(source, target);
            AccountTableSpec spec = NeedSpec("UA_HoldAuth");
            Dictionary<string, string> overrides = TargetAccOverride(spec.AccColumn, target);
            string extra = BuildNotInClause(spec.UserColumn, skipUsers);
            string sql = BuildCopySelect(spec.Table, columns, overrides, spec.AccColumn, source, extra);
            AssertTargetFiltered(sql, target);
            return sql;
        }

        // 从已暂存的会话临时表分批插入 UA_HoldAuth（行锁、小批量，避免表级锁升级）。
        public static string BuildInsertHoldAuthBatchSql(string[] columns, string target, string tempTable)
        {
            AssertAccount(target, "target");
            AssertTempTable(tempTable);
            CheckColumns(columns);
            AccountTableSpec spec = NeedSpec("UA_HoldAuth");
            List<string> cols = new List<string>(columns.Length);
            List<string> exprs = new List<string>(columns.Length);
            for (int i = 0; i < columns.Length; i++)
            {
                string col = columns[i];
                cols.Add("[" + col + "]");
                exprs.Add(string.Equals(col, spec.AccColumn, StringComparison.OrdinalIgnoreCase)
                    ? ("N'" + target + "'")
                    : ("[" + col + "]"));
            }
            string sql = "INSERT INTO UFSystem.dbo.[" + spec.Table + "] WITH (ROWLOCK) ("
                + string.Join(", ", cols.ToArray()) + ") "
                + "SELECT " + string.Join(", ", exprs.ToArray())
                + " FROM " + tempTable + " WHERE [_rn] > @lo AND [_rn] <= @hi;";
            AssertTargetFiltered(sql, target);
            return sql;
        }

        // 结构性断言：转交词法与语法守卫 AccountSqlGuard。
        public static void AssertTargetFiltered(string sql, string target)
        {
            AccountSqlGuard.AssertTargetFiltered(sql, target);
        }

        // 将已通过词法语法守卫的单条 DML 包装为同批捕获 @@ROWCOUNT 的 T-SQL（避免触发器影响 ExecuteNonQuery 计数）。
        public static string WrapDmlRowCount(string guardedDml, string target)
        {
            AccountSqlGuard.AssertTargetFiltered(guardedDml, target);
            string trimmed = guardedDml.TrimEnd();
            if (!trimmed.EndsWith(";", StringComparison.Ordinal))
            {
                trimmed += ";";
            }
            return "SET NOCOUNT ON; " + trimmed + " SELECT CAST(@@ROWCOUNT AS bigint);";
        }

        // 检测库名是否属于目标账套的通道快照（快照特征串来自配置或数据文件缺省值）。
        public static bool IsLaneSnapshotName(string dbName, string target, string snapshotMarker)
        {
            if (string.IsNullOrEmpty(dbName) || !AccountRange.IsAccountCode(target))
            {
                return false;
            }
            string marker = string.IsNullOrEmpty(snapshotMarker)
                ? AccountCopyData.Current.Naming.DefaultLaneSnapshotMarker
                : snapshotMarker;
            string lower = dbName.ToLowerInvariant();
            if (lower.IndexOf(marker.ToLowerInvariant(), StringComparison.Ordinal) < 0)
            {
                return false;
            }
            string dataPrefix = AccountCopyData.Current.DataDbPrefix(target).ToLowerInvariant();
            string metaPrefix = AccountCopyData.Current.FormatMetaDb(target).ToLowerInvariant();
            return lower.StartsWith(dataPrefix, StringComparison.Ordinal)
                || lower.StartsWith(metaPrefix, StringComparison.Ordinal);
        }

        public static void AssertDbBelongsToTarget(string dbName, string target)
        {
            AssertAccount(target, "target");
            AssertDbName(dbName);
            string upper = dbName.ToUpperInvariant();
            string dataPrefix = AccountCopyData.Current.DataDbPrefix(target).ToUpperInvariant();
            string metaName = AccountCopyData.Current.FormatMetaDb(target).ToUpperInvariant();
            if (!upper.StartsWith(dataPrefix, StringComparison.Ordinal)
                && !string.Equals(upper, metaName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("数据库名与目标账套不匹配：" + dbName);
            }
        }

        static AccountTableSpec NeedSpec(string table)
        {
            AccountTableSpec spec = AccountCopyData.Current.FindTable(table);
            if (spec == null)
            {
                throw new InvalidOperationException("数据文件缺少表定义：" + table);
            }
            return spec;
        }

        static Dictionary<string, string> TargetAccOverride(string accCol, string target)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            map[accCol] = "N'" + target + "'";
            return map;
        }

        static string BuildCopySelect(
            string table,
            string[] columns,
            Dictionary<string, string> overrides,
            string accCol,
            string source,
            string extraWhere)
        {
            AssertIdent(table);
            AssertIdent(accCol);
            CheckColumns(columns);
            List<string> cols = new List<string>(columns.Length);
            List<string> exprs = new List<string>(columns.Length);
            for (int i = 0; i < columns.Length; i++)
            {
                string col = columns[i];
                cols.Add("[" + col + "]");
                string custom;
                exprs.Add(overrides.TryGetValue(col, out custom) ? custom : ("[" + col + "]"));
            }
            string where = "[" + accCol + "] = N'" + source + "'";
            if (!string.IsNullOrEmpty(extraWhere))
            {
                where += " AND " + extraWhere;
            }
            return "INSERT INTO UFSystem.dbo.[" + table + "] WITH (ROWLOCK) (" + string.Join(", ", cols.ToArray()) + ") "
                + "SELECT " + string.Join(", ", exprs.ToArray())
                + " FROM UFSystem.dbo.[" + table + "] WHERE " + where + ";";
        }

        public static string BuildNullSafeNotIn(string col, string[] values)
        {
            if (string.IsNullOrEmpty(col) || values == null || values.Length == 0)
            {
                return null;
            }
            AssertIdent(col);
            List<string> items = new List<string>(values.Length);
            for (int i = 0; i < values.Length; i++)
            {
                items.Add("N'" + EscapeLiteral(values[i]) + "'");
            }
            return "([" + col + "] IS NULL OR [" + col + "] NOT IN (" + string.Join(", ", items.ToArray()) + "))";
        }

        public static string BuildNotInClause(string col, string[] users)
        {
            if (string.IsNullOrEmpty(col) || users == null || users.Length == 0)
            {
                return null;
            }
            for (int i = 0; i < users.Length; i++)
            {
                if (!ConfigRules.OperatorCode(users[i]))
                {
                    throw new InvalidOperationException("无效操作员编码：" + users[i]);
                }
            }
            return BuildNullSafeNotIn(col, users);
        }

        static void CheckColumns(string[] columns)
        {
            if (columns == null || columns.Length == 0)
            {
                throw new InvalidOperationException("列清单为空");
            }
            for (int i = 0; i < columns.Length; i++)
            {
                AssertIdent(columns[i]);
            }
        }

        static void AssertPair(string source, string target)
        {
            AssertAccount(source, "source");
            AssertAccount(target, "target");
            if (string.Equals(source, target, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("来源账套与目标账套不能相同");
            }
        }

        static void AssertAccount(string acc, string field)
        {
            if (!AccountRange.IsAccountCode(acc))
            {
                throw new InvalidOperationException(field + " 必须是 3 位数字账套号");
            }
        }

        static void AssertIdent(string ident)
        {
            if (string.IsNullOrEmpty(ident) || !SafeIdent.IsMatch(ident))
            {
                throw new InvalidOperationException("非法 SQL 标识符：" + ident);
            }
        }

        static void AssertTempTable(string name)
        {
            if (string.IsNullOrEmpty(name) || !SafeTempTable.IsMatch(name))
            {
                throw new InvalidOperationException("非法临时表名：" + name);
            }
        }

        static void AssertDbName(string dbName)
        {
            if (string.IsNullOrEmpty(dbName) || !SafeDbName.IsMatch(dbName))
            {
                throw new InvalidOperationException("非法数据库名：" + dbName);
            }
        }

        public static string EscapeLiteral(string text)
        {
            return (text ?? "").Replace("'", "''");
        }
    }
}
