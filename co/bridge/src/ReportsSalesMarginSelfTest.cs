using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的销售毛利分析 sales_margin：参数校验、族接线、SQL 占位符个数与口径（复核、成本取法、分组、排序）、合计与毛利计算。不连库。
    internal static class ReportsSalesMarginSelfTest
    {
        public static void Run()
        {
            CheckParse();
            CheckRefused();
            CheckWiring();
            CheckSql();
            CheckSums();
        }

        static void CheckParse()
        {
            SalesMarginArgs a = ReportsSalesMarginReq.Parse(Body("{\"date_from\":\"2026-01-01\"}"));
            Expect("defaults", All(a.DateFrom == "2026-01-01", a.DateTo.Length == 0, a.GroupBy.Length == 1, a.GroupBy[0] == "customer",
                a.Customers.Length == 0, a.Invs.Length == 0, a.InvClass.Length == 0, a.Departments.Length == 0, a.Persons.Length == 0,
                !a.Unverified, a.Limit == 200));
            a = ReportsSalesMarginReq.Parse(Body("{\"date_from\":\"2026-01-01\",\"date_to\":\"2026-03-31\","
                + "\"group_by\":[\"inventory\",\"person\",\"department\",\"customer\"],\"customer\":[\"C900001\"],\"inv\":[\"I0001\"],"
                + "\"inv_class\":\"01\",\"department\":[\"D901\"],\"person\":[\"P001\"],\"include_unverified\":true,\"limit\":1000}"));
            Expect("full", All(a.GroupBy.Length == 4, a.GroupBy[0] == "inventory", a.GroupBy[3] == "customer", a.Customers[0] == "C900001",
                a.Invs[0] == "I0001", a.InvClass == "01", a.Departments[0] == "D901", a.Persons[0] == "P001", a.Unverified,
                a.Limit == 1000, a.DateTo == "2026-03-31"));
            a = ReportsSalesMarginReq.Parse(Body("{\"date_from\":\"2026-01-01\",\"group_by\":[]}"));
            Expect("total only", a.GroupBy.Length == 0);
        }

        static void CheckRefused()
        {
            Refused("no date_from", "{}");
            Refused("date_from format", "{\"date_from\":\"2026-1-1\"}");
            Refused("date_to format", "{\"date_from\":\"2026-01-01\",\"date_to\":\"x\"}");
            Refused("range", "{\"date_from\":\"2026-02-01\",\"date_to\":\"2026-01-01\"}");
            Refused("group unknown", "{\"date_from\":\"2026-01-01\",\"group_by\":[\"warehouse\"]}");
            Refused("group dup", "{\"date_from\":\"2026-01-01\",\"group_by\":[\"customer\",\"customer\"]}");
            Refused("group scalar", "{\"date_from\":\"2026-01-01\",\"group_by\":\"customer\"}");
            Refused("group text item", "{\"date_from\":\"2026-01-01\",\"group_by\":[1]}");
            Refused("customer empty", "{\"date_from\":\"2026-01-01\",\"customer\":[]}");
            Refused("inv scalar", "{\"date_from\":\"2026-01-01\",\"inv\":\"I0001\"}");
            Refused("class wildcard", "{\"date_from\":\"2026-01-01\",\"inv_class\":\"0%\"}");
            Refused("unverified text", "{\"date_from\":\"2026-01-01\",\"include_unverified\":\"true\"}");
            Refused("limit 0", "{\"date_from\":\"2026-01-01\",\"limit\":0}");
            Refused("limit 1001", "{\"date_from\":\"2026-01-01\",\"limit\":1001}");
        }

        static void CheckWiring()
        {
            Expect("owns", ReportsSalesMarginReq.Owns("sales_margin") && !ReportsSalesMarginReq.Owns("open_orders"));
            Expect("sub", ReportsSalesMarginReq.SubOf("sales_margin", Body("{}")) == "SA" && ReportsSalesMarginReq.SubOf("bom", Body("{}")) == null);
            Expect("spec", ReportsSalesMarginReq.Specs.Length == 1 && ReportsSalesMarginReq.Specs[0][0] == "/u8co/v1/reports/sales_margin"
                && Array.IndexOf(ReportsSalesMarginReq.Specs[0], "group_by") > 0);
            ReportsSalesMarginReq.Check("bom", Body("{\"limit\":0}"));
            Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>> map =
                new Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>>();
            ReportsSalesMarginReq.AddRunners(map);
            Expect("runner", map.ContainsKey("sales_margin") && map.Count == 1);
        }

        static void CheckSql()
        {
            SalesMarginArgs a = ReportsSalesMarginReq.Parse(Body("{\"date_from\":\"2026-01-01\"}"));
            List<object> ps = new List<object>();
            string sql = ReportsSalesMarginSql.Build(null, a, "2026-03-31", true, ps);
            Expect("plain", All(Count(sql, '?') == ps.Count, ps.Count == 2, (string)ps[0] == "2026-01-01", (string)ps[1] == "2026-03-31",
                !sql.Contains("{"), sql.Contains("FROM SaleBillVouch h JOIN SaleBillVouchs b ON b.SBVID = h.SBVID"),
                sql.Contains("ISNULL(h.bFirst, 0) = 0"), sql.Contains("NULLIF(LTRIM(RTRIM(h.cChecker)), N'') IS NOT NULL"),
                sql.Contains("s.bSale = 1 AND s.bRdFlag = 0"), sql.Contains("s.cVouType IN (N'32', N'3201')"),
                sql.Contains("GROUP BY q.cCusCode"), sql.Contains("ORDER BY g.rev DESC, g.k_customer"),
                sql.Contains("LEFT JOIN Customer cu ON cu.cCusCode = g.k_customer"), !sql.Contains("icostsum")));
            sql = ReportsSalesMarginSql.Build(null, a, "2026-03-31", false, new List<object>());
            Expect("masked order", sql.Contains("ORDER BY g.k_customer") && !sql.Contains("g.rev DESC"));
            a = ReportsSalesMarginReq.Parse(Body("{\"date_from\":\"2026-01-01\",\"group_by\":[\"inventory\",\"department\"],"
                + "\"customer\":[\"C900001\",\"C900002\"],\"inv\":[\"I0001\"],\"inv_class\":\"01\",\"department\":[\"D901\"],"
                + "\"person\":[\"P001\"],\"include_unverified\":true}"));
            ps = new List<object>();
            sql = ReportsSalesMarginSql.Build(null, a, "2026-03-31", true, ps);
            Expect("filtered", All(Count(sql, '?') == ps.Count, ps.Count == 2 + 2 + 1 + 1 + 1 + 1, (string)ps[2] == "C900001",
                (string)ps[4] == "I0001", (string)ps[5] == "01%", (string)ps[6] == "D901", (string)ps[7] == "P001",
                !sql.Contains("h.cChecker"), sql.Contains("h.cCusCode IN (?, ?)"), sql.Contains("h.cDepCode IN (?)"),
                sql.Contains("GROUP BY q.cInvCode, q.cDepCode"), sql.Contains("LEFT JOIN Department de ON de.cDepCode = g.k_department"),
                sql.Contains("ORDER BY g.rev DESC, g.k_inventory, g.k_department")));
            Expect("values not inlined", !sql.Contains("C900001") && !sql.Contains("I0001") && !sql.Contains("D901"));
            a = ReportsSalesMarginReq.Parse(Body("{\"date_from\":\"2026-01-01\",\"group_by\":[]}"));
            sql = ReportsSalesMarginSql.Build(null, a, "2026-03-31", true, new List<object>());
            Expect("total only", !sql.Contains("GROUP BY q.") && !sql.Contains("ORDER BY") && sql.Contains("FROM g"));
        }

        static void CheckSums()
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["lines"] = "3";
            row["costed_lines"] = "2";
            row["qty"] = "10";
            row["rev"] = "100";
            row["rev_tax"] = "113";
            row["crev"] = "80";
            row["cogs"] = "50";
            Dictionary<string, object> map = ReportsSalesMargin.Sums.Of(row).ToMap();
            Expect("sums", All((decimal)map["amount"] == 100m, (decimal)map["amount_tax"] == 113m, (decimal)map["costed_amount"] == 80m,
                (decimal)map["cogs"] == 50m, (decimal)map["gross"] == 30m, (decimal)map["gross_pct"] == 37.5m,
                (int)map["uncosted_lines"] == 1, (decimal)map["uncosted_amount"] == 20m, !(bool)map["complete"]));
            ReportsSalesMargin.Sums total = ReportsSalesMargin.Sums.Of(row);
            total.Add(ReportsSalesMargin.Sums.Of(row));
            map = total.ToMap();
            Expect("sums added", (int)map["lines"] == 6 && (decimal)map["amount"] == 200m && (decimal)map["gross"] == 60m);
            row["costed_lines"] = "0";
            row["crev"] = "0";
            row["cogs"] = "0";
            map = ReportsSalesMargin.Sums.Of(row).ToMap();
            Expect("uncosted", All(map["cogs"] == null, map["gross"] == null, map["gross_pct"] == null, (int)map["uncosted_lines"] == 3,
                (decimal)map["uncosted_amount"] == 100m));
            map = ReportsSalesMargin.Sums.Of(new Dictionary<string, object>()).ToMap();
            Expect("empty", All((int)map["lines"] == 0, map["cogs"] == null, (bool)map["complete"], (decimal)map["amount"] == 0m));
            CheckRounding();
            CheckFold();
        }

        // 分别取整会让 amount 与 costed_amount + uncosted_amount 差 0.01，所以 uncosted_amount 用取整后的差。
        static void CheckRounding()
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["lines"] = "2";
            row["costed_lines"] = "1";
            row["rev"] = "0.0080";
            row["crev"] = "0.0040";
            row["cogs"] = "0.0010";
            Dictionary<string, object> map = ReportsSalesMargin.Sums.Of(row).ToMap();
            Expect("rounding sum", All((decimal)map["amount"] == 0.01m, (decimal)map["costed_amount"] == 0m,
                (decimal)map["uncosted_amount"] == 0.01m,
                (decimal)map["amount"] == (decimal)map["costed_amount"] + (decimal)map["uncosted_amount"]));
            row["crev"] = "0.0060";
            map = ReportsSalesMargin.Sums.Of(row).ToMap();
            Expect("rounding sum 2", All((decimal)map["amount"] == 0.01m, (decimal)map["costed_amount"] == 0.01m,
                (decimal)map["uncosted_amount"] == 0m));
        }

        // 不分组且没有符合的发票行：数据库返回一行全零汇总，不能算一组；有行时照常。
        static void CheckFold()
        {
            SalesMarginArgs a = ReportsSalesMarginReq.Parse(Body("{\"date_from\":\"2026-01-01\",\"group_by\":[]}"));
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(new Dictionary<string, object>());
            List<object> items = new List<object>();
            ReportsSalesMargin.Sums total = new ReportsSalesMargin.Sums();
            int groups = ReportsSalesMargin.Fold(rows, a, items, total);
            Expect("fold empty", All(groups == 0, items.Count == 0, total.Lines == 0));
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["lines"] = "2";
            row["costed_lines"] = "2";
            row["rev"] = "10";
            row["crev"] = "10";
            row["cogs"] = "6";
            rows[0] = row;
            groups = ReportsSalesMargin.Fold(rows, a, items, total);
            Expect("fold one", All(groups == 1, items.Count == 1, total.Lines == 2));
        }

        static void Refused(string name, string json)
        {
            try
            {
                ReportsSalesMarginReq.Check("sales_margin", Body(json));
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static bool All(params bool[] checks)
        {
            return Array.IndexOf(checks, false) < 0;
        }

        static int Count(string text, char c)
        {
            int n = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == c)
                {
                    n++;
                }
            }
            return n;
        }

        static Dictionary<string, object> Body(string json)
        {
            return Json.Parse(Encoding.UTF8.GetBytes(json));
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
