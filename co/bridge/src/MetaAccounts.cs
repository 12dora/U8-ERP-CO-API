using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;
using System.Net;

namespace U8Co
{
    // POST /u8co/v1/meta/accounts：账套清单（账套号、名称、启用年度、本位币、各年度的会计期间、是否只读）。
    // 请求体 accounts 是调用方可用的账套；只列其中在本桥 allowedAccounts 里、且 UFSYSTEM..UA_Account 有记录的。
    // 只读系统库，用桥已有的数据库连接（AccConnStore，同 meta/settings_fingerprint）：不要操作员、不登录 U8、不进 STA 队列。
    internal static class MetaAccounts
    {
        internal const string Path = "/u8co/v1/meta/accounts";
        internal const string Action = "meta_accounts";
        internal static readonly string[] Keys = new string[] { "accounts" };
        const int MaxAccounts = 999;
        const int CommandTimeoutSeconds = 30;

        internal static void Serve(BridgeConfig cfg, HttpListenerContext ctx, AuditDraft draft, byte[] body)
        {
            draft.Action = Action;
            string[] accounts = Allowed(cfg, Parse(Json.Parse(body)));
            draft.Detail = "accounts=" + string.Join(",", accounts);
            List<object> items = accounts.Length == 0 ? new List<object>() : Read(cfg, accounts, draft);
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["ok"] = true;
            result["accounts"] = items;
            Json.Write(ctx.Response, 200, result);
            draft.Responded = true;
            AuditLog.Write(cfg, draft, "ok", "", null);
        }

        // 纯参数校验（--selftest 直接测）。
        internal static string[] Parse(Dictionary<string, object> body)
        {
            foreach (string key in body.Keys)
            {
                if (Array.IndexOf(Keys, key) < 0)
                {
                    throw BridgeException.BadField(FieldPath.Clean(key), "含未知字段");
                }
            }
            object[] items = Requests.Field(body, "accounts") as object[];
            if (items == null || items.Length == 0 || items.Length > MaxAccounts)
            {
                throw BridgeException.BadField("accounts", "accounts 必须是非空的账套号数组");
            }
            return Array.ConvertAll<object, string>(items, Code);
        }

        static string Code(object raw)
        {
            string acc = raw as string;
            if (!ConfigRules.AccountDigits(acc))
            {
                throw BridgeException.BadField("accounts", "账套号是三位数字");
            }
            return acc;
        }

        // 只留本桥允许的账套，去重、排序。
        internal static string[] Allowed(BridgeConfig cfg, string[] asked)
        {
            SortedDictionary<string, bool> set = new SortedDictionary<string, bool>(StringComparer.Ordinal);
            for (int i = 0; i < asked.Length; i++)
            {
                if (BridgeConfig.AllowsAccount(cfg, asked[i]))
                {
                    set[asked[i]] = true;
                }
            }
            return new List<string>(set.Keys).ToArray();
        }

        // 账套库连接按账套解析；某个账套没有可用连接时换下一个，查的都是系统库。
        static string Connection(BridgeConfig cfg, string[] accounts)
        {
            for (int i = 0; i < accounts.Length - 1; i++)
            {
                try
                {
                    return AccConnStore.ResolveSqlClient(cfg, accounts[i]);
                }
                catch (BridgeException)
                {
                }
            }
            return AccConnStore.ResolveSqlClient(cfg, accounts[accounts.Length - 1]);
        }

        static List<object> Read(BridgeConfig cfg, string[] accounts, AuditDraft draft)
        {
            string connStr = Connection(cfg, accounts);
            StaWorker.BeginBgSql();
            try
            {
                using (SqlConnection conn = new SqlConnection(connStr))
                {
                    conn.Open();
                    List<string[]> heads = Query(conn, HeadSql(accounts.Length), accounts);
                    List<string[]> periods = Query(conn, PeriodSql(accounts.Length), accounts);
                    return Items(cfg, heads, periods);
                }
            }
            catch (SqlException ex)
            {
                draft.Detail += " sql_error " + ex.Number.ToString(CultureInfo.InvariantCulture);
                throw new BridgeException(503, "unavailable", "读取账套清单失败");
            }
            finally
            {
                StaWorker.EndBgSql();
            }
        }

        static string In(int count)
        {
            string[] names = new string[count];
            for (int i = 0; i < count; i++)
            {
                names[i] = "@a" + i.ToString(CultureInfo.InvariantCulture);
            }
            return "(" + string.Join(",", names) + ")";
        }

        internal static string HeadSql(int count)
        {
            return "SELECT cAcc_Id, cAcc_Name, iYear, cCurName FROM UFSYSTEM..UA_Account WHERE cAcc_Id IN " + In(count)
                + " ORDER BY cAcc_Id";
        }

        internal static string PeriodSql(int count)
        {
            return "SELECT cAcc_Id, iYear, iId, CONVERT(varchar(10), dBegin, 23), CONVERT(varchar(10), dEnd, 23)"
                + " FROM UFSYSTEM..UA_Period WHERE cAcc_Id IN " + In(count)
                + " AND (bIsDelete=0 OR bIsDelete IS NULL) ORDER BY cAcc_Id, iYear, iId";
        }

        static List<string[]> Query(SqlConnection conn, string sql, string[] accounts)
        {
            List<string[]> rows = new List<string[]>();
            using (SqlCommand cmd = new SqlCommand(sql, conn))
            {
                cmd.CommandTimeout = CommandTimeoutSeconds;
                for (int i = 0; i < accounts.Length; i++)
                {
                    cmd.Parameters.AddWithValue("@a" + i.ToString(CultureInfo.InvariantCulture), accounts[i]);
                }
                using (SqlDataReader reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        rows.Add(Row(reader));
                    }
                }
            }
            return rows;
        }

        // 各列转成去掉两端空格的文本，NULL 仍是 null。
        static string[] Row(SqlDataReader reader)
        {
            string[] row = new string[reader.FieldCount];
            for (int i = 0; i < row.Length; i++)
            {
                if (!reader.IsDBNull(i))
                {
                    row[i] = Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture).Trim();
                }
            }
            return row;
        }

        // heads：账套号、名称、启用年度、本位币；periods：账套号、年度、期间、起、止（按账套、年度、期间排序）。纯函数。
        internal static List<object> Items(BridgeConfig cfg, List<string[]> heads, List<string[]> periods)
        {
            List<object> items = new List<object>();
            for (int i = 0; i < heads.Count; i++)
            {
                string[] head = heads[i];
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["acc"] = head[0];
                item["name"] = head[1];
                item["first_year"] = Number(head[2]);
                item["currency"] = head[3];
                item["read_only"] = BridgeConfig.IsReadOnlyAccount(cfg, head[0]);
                item["years"] = Years(head[0], periods);
                items.Add(item);
            }
            return items;
        }

        static List<object> Years(string acc, List<string[]> periods)
        {
            List<object> years = new List<object>();
            List<object> current = null;
            string year = null;
            for (int i = 0; i < periods.Count; i++)
            {
                string[] row = periods[i];
                if (row[0] != acc)
                {
                    continue;
                }
                if (row[1] != year)
                {
                    year = row[1];
                    current = new List<object>();
                    Dictionary<string, object> one = new Dictionary<string, object>();
                    one["year"] = Number(year);
                    one["periods"] = current;
                    years.Add(one);
                }
                Dictionary<string, object> period = new Dictionary<string, object>();
                period["period"] = Number(row[2]);
                period["begin"] = row[3];
                period["end"] = row[4];
                current.Add(period);
            }
            return years;
        }

        static object Number(string text)
        {
            int value;
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? (object)value : null;
        }
    }
}
