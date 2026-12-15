using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;

namespace U8Co
{
    // UA_HoldAuth 权限行会话临时表暂存器：
    // 在 tempdb 内整理来源权限、excludeOperators、refresh 保留操作员或 copy 来源账套操作员，
    // 为事务内行锁小批量插入提供精确行数与自增序号 _rn（避免单句超过 5000 锁升级为表锁）。
    internal static class AccountHoldAuthStage
    {
        public const string FinalTempTable = "#u8co_hold_final";
        const string SrcTempTable = "#u8co_hold_src";
        const string KeepTempTable = "#u8co_hold_keep";

        // 事务外只读准备：暂存来源账套的 UA_HoldAuth（排除 excludeOperators）。
        public static void PrepareSource(
            SqlConnection conn, AccountOpsConfig ops, string[] authCols, AccountPlan plan)
        {
            AccountTableSpec spec = HoldSpec();
            DropIfExists(conn, null, ops, SrcTempTable);
            string colList = JoinCols(authCols);
            string where = "[" + spec.AccColumn + "] = N'" + plan.Source + "'";
            string excl = AccountSql.BuildNotInClause(spec.UserColumn, plan.ExcludeOperators);
            if (!string.IsNullOrEmpty(excl))
            {
                where += " AND " + excl;
            }
            string sql = "SELECT " + colList + " INTO " + SrcTempTable
                + " FROM UFSystem.dbo.[" + spec.Table + "] WHERE " + where + ";";
            AccountSqlExec.ExecNonQuery(conn, null, sql, ops.TxnTimeoutSeconds, null);
        }

        // 事务内构建带 _rn 主键的最终待插入表，并返回精确待插入行数（用于 @@ROWCOUNT 强校验）。
        public static long BuildFinalForCopyOrRefresh(
            SqlConnection conn, SqlTransaction tx, AccountOpsConfig ops, string[] authCols, AccountPlan plan, bool isRefresh)
        {
            AccountTableSpec spec = HoldSpec();
            DropIfExists(conn, tx, ops, KeepTempTable);
            DropIfExists(conn, tx, ops, FinalTempTable);
            string keepSourceAcc = isRefresh ? plan.Target : ops.ReferenceAccount;
            int keptCount = 0;
            if (!string.IsNullOrEmpty(keepSourceAcc) && plan.KeepOperators != null && plan.KeepOperators.Length > 0)
            {
                keptCount = StageKeepRows(conn, tx, ops, authCols, keepSourceAcc, plan.KeepOperators);
            }
            plan.KeptHoldAuthRows = keptCount;
            string colList = JoinCols(authCols);
            CreateFinalTable(conn, tx, ops, spec.UserColumn, colList, keptCount > 0);
            return QueryTempCount(conn, tx, ops, FinalTempTable);
        }

        public static void Cleanup(SqlConnection conn, AccountOpsConfig ops)
        {
            TryDrop(conn, ops, FinalTempTable);
            TryDrop(conn, ops, KeepTempTable);
            TryDrop(conn, ops, SrcTempTable);
        }

        static AccountTableSpec HoldSpec()
        {
            AccountTableSpec spec = AccountCopyData.Current.FindTable("UA_HoldAuth");
            if (spec == null || string.IsNullOrEmpty(spec.UserColumn))
            {
                throw new InvalidOperationException("数据文件缺少 UA_HoldAuth 或 userColumn 定义");
            }
            return spec;
        }

        static int StageKeepRows(
            SqlConnection conn, SqlTransaction tx, AccountOpsConfig ops,
            string[] authCols, string sourceAcc, string[] keepOperators)
        {
            AccountTableSpec spec = HoldSpec();
            string colList = JoinCols(authCols);
            string inClause = BuildInClause(spec.UserColumn, keepOperators);
            string sql = "SELECT " + colList + " INTO " + KeepTempTable
                + " FROM UFSystem.dbo.[" + spec.Table + "] WHERE [" + spec.AccColumn + "] = N'" + sourceAcc
                + "' AND " + inClause + ";";
            AccountSqlExec.ExecNonQuery(conn, tx, sql, ops.TxnTimeoutSeconds, null);
            return (int)QueryTempCount(conn, tx, ops, KeepTempTable);
        }

        static void CreateFinalTable(
            SqlConnection conn, SqlTransaction tx, AccountOpsConfig ops, string userCol, string colList, bool hasKeep)
        {
            // 先从 #u8co_hold_src 取未被保留操作员覆盖的行，再并入 #u8co_hold_keep，保证无主键重复。
            string uCol = "[" + userCol + "]";
            string selectSql = hasKeep
                ? ("SELECT IDENTITY(int, 1, 1) AS [_rn], " + colList + " INTO " + FinalTempTable + " FROM ("
                    + "SELECT " + colList + " FROM " + SrcTempTable
                    + " WHERE " + uCol + " IS NULL OR " + uCol + " NOT IN (SELECT DISTINCT " + uCol + " FROM " + KeepTempTable + " WHERE " + uCol + " IS NOT NULL)"
                    + " UNION ALL "
                    + "SELECT " + colList + " FROM " + KeepTempTable
                    + ") AS t;")
                : ("SELECT IDENTITY(int, 1, 1) AS [_rn], " + colList + " INTO " + FinalTempTable
                    + " FROM " + SrcTempTable + ";");
            AccountSqlExec.ExecNonQuery(conn, tx, selectSql, ops.TxnTimeoutSeconds, null);
            AccountSqlExec.ExecNonQuery(
                conn, tx, "CREATE UNIQUE CLUSTERED INDEX IX_u8co_hold_rn ON " + FinalTempTable + " ([_rn]);",
                ops.TxnTimeoutSeconds, null);
        }

        static long QueryTempCount(SqlConnection conn, SqlTransaction tx, AccountOpsConfig ops, string tempTable)
        {
            using (SqlCommand cmd = AccountSqlExec.Cmd(conn, tx, "SELECT COUNT_BIG(*) FROM " + tempTable + ";", ops.ShortTimeoutSeconds))
            {
                object val = cmd.ExecuteScalar();
                return (val == null || val is DBNull) ? 0L : Convert.ToInt64(val, CultureInfo.InvariantCulture);
            }
        }

        static void DropIfExists(SqlConnection conn, SqlTransaction tx, AccountOpsConfig ops, string tempTable)
        {
            string sql = "IF OBJECT_ID(N'tempdb.." + tempTable + "', N'U') IS NOT NULL DROP TABLE " + tempTable + ";";
            AccountSqlExec.ExecNonQuery(conn, tx, sql, ops.ShortTimeoutSeconds, null);
        }

        static void TryDrop(SqlConnection conn, AccountOpsConfig ops, string tempTable)
        {
            try
            {
                DropIfExists(conn, null, ops, tempTable);
            }
            catch (Exception)
            {
            }
        }

        static string JoinCols(string[] cols)
        {
            string[] wrapped = new string[cols.Length];
            for (int i = 0; i < cols.Length; i++)
            {
                wrapped[i] = "[" + cols[i] + "]";
            }
            return string.Join(", ", wrapped);
        }

        static string BuildInClause(string col, string[] users)
        {
            List<string> items = new List<string>(users.Length);
            for (int i = 0; i < users.Length; i++)
            {
                if (!ConfigRules.OperatorCode(users[i]))
                {
                    throw new InvalidOperationException("无效操作员编码：" + users[i]);
                }
                items.Add("N'" + AccountSql.EscapeLiteral(users[i]) + "'");
            }
            return "[" + col + "] IN (" + string.Join(", ", items.ToArray()) + ")";
        }
    }
}
