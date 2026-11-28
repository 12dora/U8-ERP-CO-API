using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的成本明细报表 cost_finished、cost_wip（不连库）：接线与登录子系统、参数校验与缺省、游标往返、
    // SQL 的 ? 与参数一一对应、取数条件和数据权限的位置、按期间分段取页、合计只在第一页、行和合计的组装。
    internal static class CaDetailSelfTest
    {
        public static void Run()
        {
            CheckRoutes();
            CheckParse();
            CheckRefused();
            CheckCursor();
            CheckCursorRefused();
            CheckPageSql();
            CheckSeekSql();
            CheckTotalsSql();
            CheckTotalsPage();
            CheckCollect();
            CheckItems();
            CheckFold();
        }

        static void CheckRoutes()
        {
            Expect("names", All(ReportsCaDetailReq.Names.Length == 2, ReportsCaDetailReq.Owns("cost_finished"),
                ReportsCaDetailReq.Owns("cost_wip"), !ReportsCaDetailReq.Owns("cost_unit")));
            Expect("specs", All(ReportsCaDetailReq.Specs[0][0] == "/u8co/v1/reports/cost_finished",
                ReportsCaDetailReq.Specs[1][0] == "/u8co/v1/reports/cost_wip",
                Array.IndexOf(ReportsCaDetailReq.Specs[0], "include_zero") > 0,
                Array.IndexOf(ReportsCaDetailReq.Specs[1], "after") > 0));
            Dictionary<string, object> none = new Dictionary<string, object>();
            Expect("sub", All(ReportsCaDetailReq.SubOf("cost_finished", none) == "GL",
                ReportsCaDetailReq.SubOf("cost_wip", none) == "GL", ReportsCaDetailReq.SubOf("cost_unit", none) == null));
            Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>> map =
                new Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>>();
            ReportsCaDetailReq.AddRunners(map);
            Expect("runners", All(map.Count == 2, map.ContainsKey("cost_finished"), map.ContainsKey("cost_wip")));
            Expect("family", All(ReportsFamilies.Owns("cost_finished"), ReportsFamilies.Owns("cost_wip")));
        }

        static void CheckParse()
        {
            CaDetailArgs q = ReportsCaDetailReq.Parse(Base());
            Expect("defaults", All(q.Year == 2026, q.From == 6, q.To == 8, q.Inv.Length == 0, q.MoCode == "",
                q.CostCenter == "", !q.ByElement, !q.IncludeZero, q.Limit == 500, q.After == null));
            Dictionary<string, object> body = With(Base(), "inv", new object[] { " 9909001 " });
            body["mo_code"] = " MO-001 ";
            body["cost_center"] = "D901";
            body["by"] = "element";
            body["include_zero"] = true;
            body["limit"] = 2000;
            q = ReportsCaDetailReq.Parse(body);
            Expect("values", All(q.Inv.Length == 1, q.Inv[0] == "9909001", q.MoCode == "MO-001", q.CostCenter == "D901",
                q.ByElement, q.IncludeZero, q.Limit == 2000));
            Expect("by item", !ReportsCaDetailReq.Parse(With(Base(), "by", "item")).ByElement);
        }

        static void CheckRefused()
        {
            Refused("no year", Without("fiscal_year"), "fiscal_year");
            Refused("no from", Without("period_from"), "period_from");
            Refused("no to", Without("period_to"), "period_to");
            Refused("year text", With(Base(), "fiscal_year", "2026"), "fiscal_year");
            Refused("from 0", With(Base(), "period_from", 0), "period_from");
            Refused("to 13", With(Base(), "period_to", 13), "period_to");
            Refused("from > to", With(Base(), "period_from", 9), "period_from");
            Refused("four periods", With(Base(), "period_from", 5), "period_to");
            Refused("inv text", With(Base(), "inv", "9909001"), "inv");
            Refused("mo blank", With(Base(), "mo_code", "  "), "mo_code");
            Refused("mo number", With(Base(), "mo_code", 1), "mo_code");
            Refused("center long", With(Base(), "cost_center", new string('D', 41)), "cost_center");
            Refused("by other", With(Base(), "by", "month"), "by");
            Refused("zero text", With(Base(), "include_zero", "true"), "include_zero");
            Refused("limit 0", With(Base(), "limit", 0), "limit");
            Refused("limit 2001", With(Base(), "limit", 2001), "limit");
        }

        static void CheckCursor()
        {
            CaDetailCursor c = Back(Cursor(202607, 12, "B 1 ", "M01 ", 3), false);
            Expect("cursor item", All(c.Period == 202607, c.ObjectId == 12, c.Batch == "B 1 ", c.Item == "M01 ", c.Element == 3));
            c = Back(Cursor(202606, 1, "", null, 0), false);
            Expect("cursor no item", All(c.Batch == "", c.Item == null, c.Element == 0));
            c = Back(Cursor(202606, 1, "", "", -1), false);
            Expect("cursor empty item", All(c.Item == "", c.Element == -1));
            c = Back(Cursor(202608, 7, "", null, 2), true);
            Expect("cursor element", All(c.Period == 202608, c.ObjectId == 7, c.Item == null, c.Element == 2));
            Dictionary<string, object> row = Row("per", "202606");
            row["obj"] = "5";
            row["batch"] = "";
            row["typ"] = "1";
            Expect("next null item", Back(ReportsCaDetail.Next(row, false), false).Item == null);
            row["item_id"] = "M901 ";
            Expect("next item", Back(ReportsCaDetail.Next(row, false), false).Item == "M901 ");
        }

        static void CheckCursorRefused()
        {
            Refused("cursor garbage", With(Base(), "after", "!!!!"), null);
            Refused("cursor other mode", With(Base(), "after", ToText(Cursor(202607, 1, "", null, 0), true)), null);
            Refused("cursor before range", With(Base(), "after", ToText(Cursor(202605, 1, "", null, 0), false)), "after");
            Refused("cursor after range", With(Base(), "after", ToText(Cursor(202609, 1, "", null, 0), false)), "after");
            Refused("cursor object", With(Base(), "after", Reports.Cursor("202607", "x", "", "N", "0")), "after");
            Refused("cursor item flag", With(Base(), "after", Reports.Cursor("202607", "1", "", "M01", "0")), "after");
        }

        // 每种组合：? 个数等于参数个数；取数条件、数据权限在 GROUP BY / ORDER BY 之前。
        static void CheckPageSql()
        {
            for (int mask = 0; mask < 8; mask++)
            {
                CheckPage((mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0);
            }
        }

        static void CheckPage(bool wip, bool element, bool zero)
        {
            CaStatement s = ReportsCaDetailSql.Page(Query(wip, element, zero), 202607, null, 11);
            string name = "page " + wip.ToString() + element.ToString() + zero.ToString();
            Expect(name + " marks", All(Marks(s.Sql) == s.Args.Length, (int)s.Args[0] == 11, (int)s.Args[1] == 202607));
            string nonZero = wip ? ReportsCaDetailSql.WipNonZero : ReportsCaDetailSql.FinNonZero;
            Expect(name + " zero", Has(s.Sql, nonZero) != zero);
            int opening = s.Sql.IndexOf(" AND a.bQC=0", StringComparison.Ordinal);
            Expect(name + " opening", All(opening > 0, opening < s.Sql.IndexOf(" AND scope=?", StringComparison.Ordinal)));
            Expect(name + " group", All(Has(s.Sql, " GROUP BY ") == element, Has(s.Sql, " item_name") != element));
            int scope = s.Sql.IndexOf(" AND scope=?", StringComparison.Ordinal);
            int tail = s.Sql.IndexOf(element ? " GROUP BY " : " ORDER BY a.cPPID", StringComparison.Ordinal);
            Expect(name + " scope", All(scope > 0, tail > scope));
            Expect(name + " head", All(Has(s.Sql, "CA_EnMOP") == wip, Has(s.Sql, " wip_hours") == wip, Has(s.Sql, " fin_amt") != wip));
        }

        static void CheckSeekSql()
        {
            CaDetailQuery q = Query(false, false, false);
            CaStatement s = ReportsCaDetailSql.Page(q, 202607, Cursor(202607, 12, "B1", "M01", 3), 11);
            object[] want = new object[]
            {
                11, 202607, "9909001", "MO-001", "D901", "scope", 12, 12, "B1", "B1", "M01", "M01", 3
            };
            Expect("seek args", All(Marks(s.Sql) == s.Args.Length, Same(s.Args, want)));
            Expect("seek lower bound", Has(s.Sql, " AND a.cPPID>=? AND ("));
            s = ReportsCaDetailSql.Page(q, 202607, Cursor(202607, 12, "B1", null, 3), 11);
            Expect("seek null item", All(Marks(s.Sql) == s.Args.Length, s.Args.Length == 11, Has(s.Sql, "a.cAmoID IS NOT NULL")));
            s = ReportsCaDetailSql.Page(Query(true, true, false), 202607, Cursor(202607, 12, "B1", null, 3), 11);
            int type = s.Sql.IndexOf("a.cAmotype>?", StringComparison.Ordinal);
            Expect("seek element", All(Marks(s.Sql) == s.Args.Length, s.Args.Length == 11, !Has(s.Sql, "cAmoID IS NOT NULL"),
                type > 0, type < s.Sql.IndexOf(" GROUP BY ", StringComparison.Ordinal)));
        }

        static void CheckTotalsSql()
        {
            CheckTotals(false, false);
            CheckTotals(false, true);
            CheckTotals(true, false);
            CheckTotals(true, true);
        }

        static void CheckTotals(bool wip, bool zero)
        {
            CaDetailQuery q = Query(wip, false, zero);
            CaStatement amounts = ReportsCaDetailSql.Amounts(q);
            CaStatement qty = ReportsCaDetailSql.Quantity(q);
            string name = "totals " + wip.ToString() + zero.ToString();
            Expect(name + " marks", All(Marks(amounts.Sql) == amounts.Args.Length, Marks(qty.Sql) == qty.Args.Length,
                (int)amounts.Args[0] == 202606, (int)amounts.Args[1] == 202608, (int)qty.Args[1] == 202608));
            Expect(name + " filters", All(Has(amounts.Sql, " AND scope=?"), Has(qty.Sql, " AND scope=?"),
                !Has(amounts.Sql, "a.cPPID>=?")));
            Expect(name + " opening", All(Has(amounts.Sql, " AND a.bQC=0"), Has(qty.Sql, " AND a.bQC=0")));
            bool join = wip && !zero;
            Expect(name + " head", All(Has(amounts.Sql, "CA_EnMOP") == join, Has(qty.Sql, "CA_EnMOP") == wip));
        }

        // 合计只在第一页算：带 after 的请求（任一取数方式）都不算。
        static void CheckTotalsPage()
        {
            Expect("totals first page", ReportsCaDetail.WantsTotals(ReportsCaDetailReq.Parse(Base())));
            Dictionary<string, object> body = With(Base(), "after", ToText(Cursor(202606, 1, "", null, 0), false));
            Expect("totals later page", !ReportsCaDetail.WantsTotals(ReportsCaDetailReq.Parse(body)));
            body = With(Base(), "after", ToText(Cursor(202608, 1, "", null, 0), true));
            body["by"] = "element";
            Expect("totals later element page", !ReportsCaDetail.WantsTotals(ReportsCaDetailReq.Parse(body)));
        }

        // 逐个期间取，凑够 limit+1 行就停；游标只用在它所在的期间。
        static void CheckCollect()
        {
            CaDetailQuery q = Query(false, false, false);
            q.Args.Limit = 3;
            List<CaStatement> seen = new List<CaStatement>();
            Func<CaStatement, int, List<Dictionary<string, object>>> two = delegate(CaStatement s, int take)
            {
                seen.Add(s);
                List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
                rows.Add(Row("per", "1"));
                rows.Add(Row("per", "2"));
                return rows;
            };
            Expect("collect full rows", ReportsCaDetail.Collect(q, two).Count == 4);
            Expect("collect full", All(seen.Count == 2, (int)seen[0].Args[0] == 4, (int)seen[1].Args[0] == 2,
                (int)seen[1].Args[1] == 202607, !Has(seen[0].Sql, "a.cPPID>=?")));
            q.Args.Limit = 10;
            q.Args.After = Cursor(202607, 1, "", "M01", 0);
            seen.Clear();
            Expect("collect after rows", ReportsCaDetail.Collect(q, two).Count == 4);
            Expect("collect after", All(seen.Count == 2, (int)seen[0].Args[1] == 202607, Has(seen[0].Sql, "a.cPPID>=?"),
                (int)seen[1].Args[1] == 202608, !Has(seen[1].Sql, "a.cPPID>=?")));
        }

        static void CheckItems()
        {
            Dictionary<string, object> row = Row("per", "202608");
            row["obj"] = "12";
            row["typ"] = "0";
            row["inv_code"] = "9909001";
            row["item_code"] = "9909002";
            row["fin_qty"] = "10.000000";
            row["fin_amt"] = "25.50";
            row["unit_amt"] = "2.550000";
            row["mo_line"] = "0";
            Dictionary<string, object> item = ReportsCaDetail.Item(row, false, false);
            Expect("item head", All((string)item["period"] == "2026-08", (int)item["object_id"] == 12, (string)item["element"] == "0",
                item["mo_code"] == null, item["mo_line"] == null, (string)item["item_code"] == "9909002"));
            Expect("item fin", All((decimal)item["fin_amt"] == 25.50m, (decimal)item["unit_amt"] == 2.55m,
                (decimal)item["adj_amt"] == 0m, !item.ContainsKey("wip_amt")));
            row.Remove("unit_amt");
            row["mo_code"] = "MO-001";
            row["mo_line"] = "2";
            item = ReportsCaDetail.Item(row, false, true);
            Expect("item element", All(item["unit_amt"] == null, (int)item["mo_line"] == 2, !item.ContainsKey("item_code")));
            row["wip_amt"] = "3.00";
            row["wip_qty"] = "4.000000";
            item = ReportsCaDetail.Item(row, true, false);
            Expect("item wip", All((decimal)item["wip_amt"] == 3m, (decimal)item["wip_qty"] == 4m, item["labor_hours"] == null,
                item.ContainsKey("other_hours"), !item.ContainsKey("fin_amt")));
        }

        static void CheckFold()
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Sum("0", "5", "2", "10.004000", "1.000000"));
            rows.Add(Sum("1", "3", "3", "0.004000", "0.000000"));
            Dictionary<string, object> totals = ReportsCaDetail.Fold(rows, Row("qty", "7.5"), false, false);
            Dictionary<string, object> elements = (Dictionary<string, object>)totals["elements"];
            Expect("fold fin", All((int)totals["count"] == 8, (decimal)totals["fin_amt"] == 10.01m, (decimal)totals["adj_amt"] == 1m,
                (decimal)totals["fin_qty"] == 7.5m, (decimal)elements["0"] == 10m, (decimal)elements["1"] == 0m));
            totals = ReportsCaDetail.Fold(rows, new Dictionary<string, object>(), true, true);
            Expect("fold wip", All((int)totals["count"] == 5, (decimal)totals["wip_amt"] == 10.01m, (decimal)totals["wip_qty"] == 0m,
                !totals.ContainsKey("adj_amt")));
            totals = ReportsCaDetail.Fold(new List<Dictionary<string, object>>(), null, false, false);
            Expect("fold empty", All((int)totals["count"] == 0, (decimal)totals["fin_amt"] == 0m,
                ((Dictionary<string, object>)totals["elements"]).Count == 0));
        }

        static Dictionary<string, object> Sum(string typ, string n, string grp, string amt, string adj)
        {
            Dictionary<string, object> row = Row("typ", typ);
            row["n"] = n;
            row["grp"] = grp;
            row["amt"] = amt;
            row["adj"] = adj;
            return row;
        }

        // 2026 年 6 到 8 期，带全部过滤条件；数据权限用一个固定条件代替。
        static CaDetailQuery Query(bool wip, bool element, bool zero)
        {
            Dictionary<string, object> body = With(Base(), "inv", new object[] { "9909001" });
            body["mo_code"] = "MO-001";
            body["cost_center"] = "D901";
            body["by"] = element ? "element" : "item";
            body["include_zero"] = zero;
            return new CaDetailQuery(ReportsCaDetailReq.Parse(body), wip, delegate(StringBuilder sql, List<object> ps)
            {
                sql.Append(" AND scope=?");
                ps.Add("scope");
            });
        }

        static CaDetailCursor Cursor(int period, int obj, string batch, string item, int element)
        {
            CaDetailCursor c = new CaDetailCursor();
            c.Period = period;
            c.ObjectId = obj;
            c.Batch = batch;
            c.Item = item;
            c.Element = element;
            return c;
        }

        static string ToText(CaDetailCursor c, bool element)
        {
            return ReportsCaDetailReq.Cursor(c, element);
        }

        static CaDetailCursor Back(CaDetailCursor c, bool element)
        {
            return Back(ToText(c, element), element);
        }

        static CaDetailCursor Back(string text, bool element)
        {
            Dictionary<string, object> body = With(Base(), "after", text);
            body["by"] = element ? "element" : "item";
            return ReportsCaDetailReq.Parse(body).After;
        }

        static Dictionary<string, object> Base()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["fiscal_year"] = 2026;
            body["period_from"] = 6;
            body["period_to"] = 8;
            return body;
        }

        static Dictionary<string, object> Without(string key)
        {
            Dictionary<string, object> body = Base();
            body.Remove(key);
            return body;
        }

        static Dictionary<string, object> With(Dictionary<string, object> body, string key, object value)
        {
            body[key] = value;
            return body;
        }

        static Dictionary<string, object> Row(string key, string value)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row[key] = value;
            return row;
        }

        // 校验被拒绝：400，field 等于 field。
        static void Refused(string name, Dictionary<string, object> body, string field)
        {
            try
            {
                ReportsCaDetailReq.Check("cost_finished", body);
            }
            catch (BridgeException ex)
            {
                Expect(name, All(ex.Status == 400, ex.Field == field));
                return;
            }
            throw new InvalidOperationException("ca detail " + name);
        }

        static bool Has(string text, string part)
        {
            return text.IndexOf(part, StringComparison.Ordinal) >= 0;
        }

        // SQL 里 ? 的个数。
        static int Marks(string sql)
        {
            int n = 0;
            for (int i = 0; i < sql.Length; i++)
            {
                n += sql[i] == '?' ? 1 : 0;
            }
            return n;
        }

        static bool Same(object[] got, object[] want)
        {
            if (got.Length != want.Length)
            {
                return false;
            }
            for (int i = 0; i < got.Length; i++)
            {
                if (!object.Equals(got[i], want[i]))
                {
                    return false;
                }
            }
            return true;
        }

        static bool All(params bool[] checks)
        {
            return Array.IndexOf(checks, false) < 0;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("ca detail " + name);
            }
        }
    }
}
