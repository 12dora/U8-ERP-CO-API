using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的待制单清单、系统选项续（不连库）：游标往返、SQL 的 ? 与参数个数、数据权限条件、口令类选项遮蔽。
    internal static class WorkSqlSelfTest
    {
        public static void Run()
        {
            CheckCursor();
            CheckPageSql();
            CheckSideSql();
            CheckDateSql();
            CheckFactSql();
            CheckPerm();
            CheckOptionsSql();
            CheckRedaction();
        }

        static void CheckCursor()
        {
            Dictionary<string, object> row = WorkSelfTest.Body("rd", "2024-03-05");
            row["cls"] = "2";
            row["k1"] = "HRAR0000001";
            row["k2"] = "9N";
            string next = ReportsArapPend.Next(PendEntry.Of("AR", row));
            Dictionary<string, object> body = WorkSelfTest.Body("flag", "AR");
            body["after"] = next;
            string[] after = ReportsArapPendReq.Parse(body).After;
            WorkSelfTest.Expect("cursor round", after != null && string.Join("|", after) == "2024-03-05|2|HRAR0000001|9N");
        }

        static PendListArgs Args(string flag, string kind, bool filtered)
        {
            PendListArgs a = new PendListArgs();
            a.Flag = flag;
            a.Kind = kind;
            a.DateFrom = "2024-01-01";
            a.DateTo = "2024-01-31";
            a.Limit = 50;
            if (filtered)
            {
                a.Partner = "C900001";
                a.After = new string[] { "2024-01-02", "1", "26", "A1" };
            }
            return a;
        }

        static void CheckPageSql()
        {
            foreach (string flag in new string[] { "AR", "AP" })
            {
                foreach (string kind in new string[] { "", "bill", "process", "writeoff" })
                {
                    Marks("page " + flag + kind, Args(flag, kind, false));
                    Marks("page filtered " + flag + kind, Args(flag, kind, true));
                }
            }
        }

        static void Marks(string name, PendListArgs a)
        {
            List<object> args = new List<object>();
            string sql = ArapPendSql.PageSql(null, a, args);
            WorkSelfTest.Expect(name + " marks", Count(sql) == args.Count);
            WorkSelfTest.Expect(name + " sargable", sql.Contains("cPZid IS NULL") && !sql.Contains("ISNULL(d.cPZid")
                && !sql.Contains("YEAR(d.dRegDate)"));
        }

        // 计提坏账只在应收且不按往来单位筛选时列；另一侧前缀的批次排除；类别只出现请求的那几段。
        static void CheckSideSql()
        {
            string ar = Sql(Args("AR", "", false));
            string ap = Sql(Args("AP", "", false));
            WorkSelfTest.Expect("side provision", ar.Contains("Ar_BadPara") && !ap.Contains("Ar_BadPara")
                && !Sql(Args("AR", "", true)).Contains("Ar_BadPara"));
            WorkSelfTest.Expect("side table", ar.Contains("FROM Ar_Detail d") && ap.Contains("FROM Ap_Detail d")
                && !ap.Contains("FROM Ar_Detail d"));
            string bill = Sql(Args("AR", "bill", false));
            WorkSelfTest.Expect("side bill only", !bill.Contains("UNION ALL") && !bill.Contains("NOT LIKE"));
            List<object> args = new List<object>();
            ArapPendSql.PageSql(null, Args("AR", "process", false), args);
            WorkSelfTest.Expect("side prefixes", args.Contains("FCYAR%") && args.Contains("BZAP%") && !args.Contains("YCFAP%"));
        }

        // 单据按最早登记日期归段（分组条件），批次按行过滤。
        static void CheckDateSql()
        {
            string bill = Sql(Args("AR", "bill", false));
            WorkSelfTest.Expect("date bill", bill.Contains("HAVING MIN(d.dRegDate)>=") && !bill.Contains("d.dRegDate>=CONVERT"));
            string filtered = Sql(Args("AR", "bill", true));
            WorkSelfTest.Expect("date bill partner", filtered.Contains(" AND MAX(CASE WHEN d.cDwCode=?")
                && filtered.IndexOf("HAVING", StringComparison.Ordinal) == filtered.LastIndexOf("HAVING", StringComparison.Ordinal));
            foreach (string kind in new string[] { "process", "writeoff" })
            {
                string batch = Sql(Args("AP", kind, false));
                WorkSelfTest.Expect("date " + kind, batch.Contains("AND d.dRegDate>=CONVERT") && !batch.Contains("HAVING"));
            }
        }

        static string Sql(PendListArgs a)
        {
            return ArapPendSql.PageSql(null, a, new List<object>());
        }

        static void CheckFactSql()
        {
            List<object> args = new List<object>();
            List<string[]> keys = new List<string[]>();
            keys.Add(new string[] { "26", "A1" });
            keys.Add(new string[] { "R0", "A2" });
            string sql = ArapPendSql.BillSql("AR", keys, args);
            WorkSelfTest.Expect("bill facts marks", Count(sql) == args.Count && args.Count == 5);
            args = new List<object>();
            sql = ArapPendSql.BatchSql(new List<string>(new string[] { "HRAR1", "BZAR1" }), args);
            WorkSelfTest.Expect("batch facts marks", Count(sql) == args.Count
                && args.Count == 3 * 2 + 2 * ArapProcVoucherReq.Styles.Length);
        }

        // 数据权限：整张（整批）每一行都放行才列出；往来单位必控。
        static void CheckPerm()
        {
            PermContext p = new PermContext();
            p.On.Add(PermObj.Customer);
            p.SetOption(PermModuleOptions.AR, PermObj.Customer, true);
            p.Codes[PermObj.Customer] = new HashSet<string>(new string[] { "C900001" });
            PermRule rule = PermRegistry.ForKey("report:arap_pending_vouchers:ar");
            StringBuilder sql = new StringBuilder();
            List<object> args = new List<object>();
            ArapPendSql.AllRows(sql, args, p, rule, "FROM Ar_Detail pd WHERE pd.cCancelNo=d.cCancelNo");
            string text = sql.ToString();
            WorkSelfTest.Expect("perm rows", Count(text) == args.Count && args.Count == 1
                && text.StartsWith(" AND NOT EXISTS (SELECT 1 FROM Ar_Detail pd", StringComparison.Ordinal)
                && text.Contains("pd.cDwCode"));
            WorkSelfTest.Expect("perm optional", rule.Objs.Length == 3 && !rule.Objs[0].Optional && rule.Objs[1].Optional
                && rule.Objs[2].Optional);
        }

        static void CheckOptionsSql()
        {
            OptionsArgs a = new OptionsArgs();
            List<object> args = new List<object>();
            string sql = ReportsOptions.Sql(a, args);
            WorkSelfTest.Expect("options sql", Count(sql) == 1 && args.Count == 1 && sql.Contains("FROM AccInformation WHERE"));
            a.Year = 2024;
            a.Names = new string[] { "bXJLL", "bMakShtSort", "bProofSign" };
            args = new List<object>();
            sql = ReportsOptions.Sql(a, args);
            WorkSelfTest.Expect("options year sql", Count(sql) == args.Count && args.Count == 5
                && sql.Contains("FROM AccInformation_Year WHERE") && sql.Contains("cName IN (?, ?, ?)"));
        }

        static void CheckRedaction()
        {
            string[] secrets = new string[] { "cAccArchiveFtpPwd", "cAccArchiveAppSecret", "MaxCostPSW", "XPASSWORDX", "passwd",
                "AppKey" };
            foreach (string name in secrets)
            {
                Dictionary<string, object> item = ReportsOptions.Item(Option(name));
                WorkSelfTest.Expect("redact " + name, item["value"] == null && item["default"] == null
                    && true.Equals(item["redacted"]) && (string)item["name"] == name);
            }
            Dictionary<string, object> plain = ReportsOptions.Item(Option("bXJLL"));
            WorkSelfTest.Expect("option raw", (string)plain["value"] == " true " && (string)plain["default"] == "0"
                && !plain.ContainsKey("redacted") && true.Equals(plain["visible"]) && false.Equals(plain["enabled"]));
            WorkSelfTest.Expect("option null", plain["caption"] == null);
        }

        static Dictionary<string, object> Option(string name)
        {
            Dictionary<string, object> row = WorkSelfTest.Body("name", name);
            row["value"] = " true ";
            row["def"] = "0";
            row["visible"] = "1";
            row["enabled"] = "0";
            return row;
        }

        static int Count(string sql)
        {
            return sql.Split('?').Length - 1;
        }
    }
}
