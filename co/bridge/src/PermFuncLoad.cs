using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 不登录 U8 时读操作员的功能权限（PermCheckOps 用）：SQL、年度窗口和账套主管的判断与 PermLoad 是同一份，
    // 只读 UFSYSTEM，不读数据权限和字段权限。
    internal static class PermFuncLoad
    {
        const int TimeoutSeconds = 30;
        internal const string TitleSql = "SELECT LTRIM(RTRIM(l.cAuth_ID)) AS id, l.cAuth_Name AS title FROM UFSYSTEM..UA_Auth_lang l"
            + " WHERE l.localeid=N'zh-CN' AND l.cAuth_ID IN (";

        // 账套 → 各操作员（顺序同请求）。
        internal static Dictionary<string, List<PermOpsUser>> Users(SqlConnection conn, PermOpsAsk ask)
        {
            Dictionary<string, string> states = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < ask.Operators.Length; i++)
            {
                states[ask.Operators[i]] = StateOf(Scalar(conn, PermEvaluate.UserSql, ask.Operators[i]));
            }
            Dictionary<string, List<PermOpsUser>> found = new Dictionary<string, List<PermOpsUser>>(StringComparer.Ordinal);
            for (int i = 0; i < ask.Accounts.Length; i++)
            {
                string acc = ask.Accounts[i];
                int dbYear = PermLoad.YearOr(Scalar(conn, PermLoad.DbYearSql, acc, ask.Year), ask.Year);
                List<PermOpsUser> users = new List<PermOpsUser>();
                for (int j = 0; j < ask.Operators.Length; j++)
                {
                    PermOpsUser user = new PermOpsUser();
                    user.Operator = ask.Operators[j];
                    user.State = states[user.Operator];
                    if (user.State == "active")
                    {
                        user.Perm = new PermContext();
                        user.Perm.Acc = acc;
                        user.Perm.Operator = user.Operator;
                        user.Perm.Year = ask.Year;
                        user.Perm.DbYear = dbYear;
                        Fill(conn, user.Perm);
                    }
                    users.Add(user);
                }
                found[acc] = users;
            }
            return found;
        }

        // UA_User.nState：查不到是 missing，0 是 active，其他是 disabled（同 PermEvaluate.RequireKnown）。
        internal static string StateOf(string state)
        {
            if (state == null)
            {
                return "missing";
            }
            return state.Trim() == "0" ? "active" : "disabled";
        }

        static void Fill(SqlConnection conn, PermContext p)
        {
            p.Supervisor = Scalar(conn, PermLoad.SupervisorSql, PermLoad.SupervisorArgs(p)) == "1";
            if (p.Supervisor)
            {
                return;
            }
            using (SqlCommand cmd = Command(conn, PermLoad.FuncSql, PermLoad.FuncArgs(p)))
            using (SqlDataReader reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    p.Funcs.Add(Text(reader[0]).Trim());
                }
            }
        }

        // 功能 id → U8 授权目录里的中文名称；读不到名称时不影响自检，只是不带名称。
        internal static Dictionary<string, string> Titles(SqlConnection conn, List<string> codes)
        {
            Dictionary<string, string> titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (codes.Count == 0)
            {
                return titles;
            }
            string marks = string.Join(",", codes.ConvertAll(delegate(string code) { return "?"; }).ToArray());
            try
            {
                using (SqlCommand cmd = Command(conn, TitleSql + marks + ")", codes.ConvertAll<object>(delegate(string code) { return code; }).ToArray()))
                using (SqlDataReader reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        titles[Text(reader[0])] = Text(reader[1]).Trim();
                    }
                }
            }
            catch (SqlException)
            {
                titles.Clear();
            }
            return titles;
        }

        // 同上，用请求的 U8 连接（WritePermGate 拒绝时的说明）。
        internal static Dictionary<string, string> Titles(WorkContext ctx, List<PermNeed> needs)
        {
            Dictionary<string, string> titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<object> codes = new List<object>();
            foreach (PermNeed need in needs)
            {
                codes.AddRange(need.Any);
            }
            string marks = string.Join(",", codes.ConvertAll(delegate(object code) { return "?"; }).ToArray());
            try
            {
                foreach (Dictionary<string, object> row in Rows.Query(ctx.Conn, TitleSql + marks + ")", codes.ToArray(), codes.Count))
                {
                    titles[Values.Text(row["id"])] = Values.Text(row["title"]).Trim();
                }
            }
            catch (Exception)
            {
                titles.Clear();
            }
            return titles;
        }

        static string Scalar(SqlConnection conn, string sql, params object[] args)
        {
            using (SqlCommand cmd = Command(conn, sql, args))
            {
                object value = cmd.ExecuteScalar();
                return value == null || value is DBNull ? null : Text(value);
            }
        }

        static SqlCommand Command(SqlConnection conn, string sql, object[] args)
        {
            SqlCommand cmd = new SqlCommand(Named(sql), conn);
            cmd.CommandTimeout = TimeoutSeconds;
            for (int i = 0; i < args.Length; i++)
            {
                SqlParameter p = cmd.Parameters.Add("@p" + i.ToString(CultureInfo.InvariantCulture),
                    args[i] is int ? SqlDbType.Int : SqlDbType.NVarChar);
                p.Value = args[i];
            }
            return cmd;
        }

        // ADO 的 ? 占位换成 SqlClient 的 @p0、@p1……（PermLoad 的 SQL 里没有带 ? 的字符串常量）。
        internal static string Named(string sql)
        {
            StringBuilder sb = new StringBuilder();
            int n = 0;
            for (int i = 0; i < sql.Length; i++)
            {
                if (sql[i] == '?')
                {
                    sb.Append("@p").Append((n++).ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.Append(sql[i]);
                }
            }
            return sb.ToString();
        }

        static string Text(object value)
        {
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }
    }
}
