using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的存货核算账表部分（不连库）：接线、参数校验与缺省、游标、SQL 的 ? 与参数一一对应、
    // 明细行与结存的组装、发出商品分组行、字段权限遮蔽。接线、权限规则键另见 ReportsFamiliesSelfTest、PermSelfTest。
    internal static class ReportsIaSelfTest
    {
        public static void Run()
        {
            CheckRoutes();
            CheckParse();
            CheckRefused();
            CheckCursor();
            CheckBookSql();
            CheckEnSql();
            CheckRows();
            CheckEnRow();
            CheckMask();
        }

        static void CheckRoutes()
        {
            Expect("ia names", All(ReportsIaReq.Names.Length == 3, ReportsIaReq.Owns("ia_journal"),
                ReportsIaReq.Owns("ia_ledger"), ReportsIaReq.Owns("ia_en_summary"),
                !ReportsIaReq.Owns("ia_anomalies")));
            for (int i = 0; i < ReportsIaReq.Specs.Length; i++)
            {
                string[] spec = ReportsIaReq.Specs[i];
                Expect("ia spec " + i.ToString(), All(spec[0] == Requests.ReportRoot + ReportsIaReq.Names[i],
                    Array.IndexOf(spec, "after") > 0, Array.IndexOf(spec, "limit") > 0,
                    Array.IndexOf(spec, "fiscal_year") > 0));
            }
            Dictionary<string, object> none = new Dictionary<string, object>();
            Expect("ia sub", All(ReportsIaReq.SubOf("ia_ledger", none) == "IA", ReportsIaReq.SubOf("cost_unit", none) == null));
            Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>> map =
                new Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>>();
            ReportsIaReq.AddRunners(map);
            Expect("ia runners", map.Count == 3);
        }

        static void CheckParse()
        {
            IaReportArgs q = ReportsIaParse.Parse("ia_journal", Base(3, 3));
            Expect("journal default", All(q.Year == 2026, q.From == 3, q.To == 3, q.Limit == 200, q.Inv == "", q.After == null,
                ReportsIaJournal.HasBalance(q) == false));
            q = ReportsIaParse.Parse("ia_journal", With(Base(1, 12), "inv", " 9909001 "));
            Expect("journal inv", All(q.Inv == "9909001", ReportsIaJournal.HasBalance(q)));
            Dictionary<string, object> filtered = With(With(Base(1, 12), "inv", "9909001"), "vou_type", "01");
            Expect("journal typed", !ReportsIaJournal.HasBalance(ReportsIaParse.Parse("ia_journal", filtered)));
            filtered = With(With(Base(1, 12), "inv", "9909001"), "date_to", "2026-03-31");
            Expect("journal dated", !ReportsIaJournal.HasBalance(ReportsIaParse.Parse("ia_journal", filtered)));
            q = ReportsIaParse.Parse("ia_ledger", With(With(Base(1, 12), "inv", "9909001"), "limit", 1000));
            Expect("ledger values", All(q.Limit == 1000, q.Batch == ""));
            q = ReportsIaParse.Parse("ia_en_summary", Base(1, 12));
            Expect("en default", All(q.ByWh, q.ByCustomer, q.NonZero, q.GroupAfter == null, q.Limit == 200));
            q = ReportsIaParse.Parse("ia_en_summary", With(With(Base(1, 2), "by_customer", false), "customer", "C900001"));
            Expect("en flags", All(!q.ByCustomer, q.ByWh, q.Customer == "C900001"));
        }

        static void CheckRefused()
        {
            Dictionary<string, object> noYear = Base(1, 1);
            noYear.Remove("fiscal_year");
            Refused("year missing", "ia_journal", noYear, "fiscal_year");
            Dictionary<string, object> noFrom = Base(1, 1);
            noFrom.Remove("period_from");
            Refused("from missing", "ia_en_summary", noFrom, "period_from");
            Refused("from > to", "ia_en_summary", Base(5, 4), "period_from");
            Refused("period 13", "ia_en_summary", Base(1, 13), "period_to");
            Refused("journal wide", "ia_journal", Base(1, 2), "period_to");
            Refused("journal wide wh", "ia_journal", With(Base(1, 2), "wh", "01"), "period_to");
            Refused("journal dates", "ia_journal", With(With(Base(1, 1), "date_from", "2026-02-01"), "date_to", "2026-01-01"),
                "date_from");
            Refused("journal old date", "ia_journal", With(Base(1, 1), "date_from", "1000-01-01"), "date_from");
            Refused("journal type long", "ia_journal", With(Base(1, 1), "vou_type", "12345"), "vou_type");
            Refused("ledger no inv", "ia_ledger", Base(1, 1), "inv");
            Refused("ledger blank inv", "ia_ledger", With(Base(1, 1), "inv", "  "), "inv");
            Refused("limit", "ia_ledger", With(With(Base(1, 1), "inv", "9909001"), "limit", 1001), "limit");
            Refused("en flag", "ia_en_summary", With(Base(1, 1), "by_wh", "yes"), "by_wh");
            Refused("inv control", "ia_ledger", With(Base(1, 1), "inv", "\n9909001"), "inv");
            Refused("wh padded long", "ia_en_summary", With(Base(1, 1), "wh", "   1234567890   "), "wh");
            Refused("customer wide blank", "ia_en_summary", With(Base(1, 1), "customer", "\u3000"), "customer");
        }

        static void CheckCursor()
        {
            string after = Reports.Cursor("3", "2026-03-05 00:00:00.000", "17");
            IaReportArgs q = ReportsIaParse.Parse("ia_journal", With(Base(3, 3), "after", after));
            Expect("cursor", All(q.After.Month == 3, q.After.Stamp == "2026-03-05 00:00:00.000", q.After.Id == 17));
            q = ReportsIaParse.Parse("ia_journal", With(Base(3, 3), "after", Reports.Cursor("3", "", "17")));
            Expect("cursor undated", q.After.Stamp == "");
            BadCursor("ia_journal", Reports.Cursor("4", "", "1"));
            BadCursor("ia_journal", Reports.Cursor("3", "2026-03-05", "1"));
            BadCursor("ia_journal", Reports.Cursor("3", "", "x"));
            BadCursor("ia_journal", Reports.Cursor("3", "9999-12-31 23:59:59.999", "1"));
            BadCursor("ia_journal", Reports.Cursor("3", "2100-01-01 00:00:00.000", "1"));
            BadCursor("ia_journal", Reports.Cursor("3", "1"));
            BadCursor("ia_en_summary", Reports.Cursor("a", "b"));
            q = ReportsIaParse.Parse("ia_en_summary", With(Base(1, 1), "after", Reports.Cursor("9909001", "", "")));
            Expect("cursor group", All(q.GroupAfter.Length == 3, q.GroupAfter[1] == ""));
        }

        static void BadCursor(string route, string after)
        {
            bool threw = false;
            try
            {
                ReportsIaParse.Parse(route, With(Base(3, 3), "after", after));
            }
            catch (BridgeException ex)
            {
                threw = ex.Status == 400;
            }
            Expect("cursor refused " + route, threw);
        }

        static void CheckBookSql()
        {
            Expect("book marks", All(Marks(ReportsIaSql.BookRows) == 4, Marks(ReportsIaSql.BookSum) == 3,
                Marks(ReportsIaSql.NoOpeningEstimate) == 0, Marks(ReportsIaSql.InvSql) == 1,
                Marks(ReportsIaSql.SaleCostingSql) == 0));
            Expect("book opening", All(ReportsIaSql.NoOpeningEstimate.IndexOf("s.cVouType<>N'33'") > 0,
                ReportsIaSql.NoOpeningEstimate.IndexOf("OR s.cVouType IS NULL OR") > 0));
            IaReportArgs q = new IaReportArgs();
            q.Inv = "9909001";
            q.Wh = "01";
            q.Batch = "B1";
            q.VouType = "01";
            q.DateFrom = "2026-01-01";
            q.DateTo = "2026-01-31";
            StringBuilder sql = new StringBuilder();
            List<object> ps = new List<object>();
            ReportsIaSql.BookFilter(sql, ps, null, q);
            Expect("book filter", All(ps.Count == 6, Marks(sql.ToString()) == 6));
            CheckKeyset("2026-01-02 00:00:00.000", 5);
            CheckKeyset("", 3);
        }

        static void CheckKeyset(string stamp, int count)
        {
            IaCursor c = new IaCursor();
            c.Month = 1;
            c.Stamp = stamp;
            c.Id = 9;
            StringBuilder after = new StringBuilder();
            List<object> a = new List<object>();
            ReportsIaSql.After(after, a, c);
            StringBuilder upTo = new StringBuilder();
            List<object> u = new List<object>();
            ReportsIaSql.UpTo(upTo, u, c);
            Expect("keyset " + count.ToString(), All(a.Count == count, Marks(after.ToString()) == count, u.Count == count,
                Marks(upTo.ToString()) == count, (int)a[count - 1] == 9, (int)u[0] == 1));
        }

        static void CheckEnSql()
        {
            IaReportArgs q = ReportsIaParse.Parse("ia_en_summary",
                With(With(With(Base(2, 4), "inv", "9909001"), "customer", "C900001"), "bus_type", "示例类型"));
            List<object> ps = new List<object>();
            string sql = ReportsIaSql.EnWith(ps, null, q).ToString();
            Expect("en marks", All(ps.Count == 11, Marks(sql) == 11, (int)ps[0] == 2, (int)ps[6] == 2026, (int)ps[7] == 4));
            Expect("en opening", All(sql.IndexOf("WHEN e.iMonth=0 THEN ISNULL(e.iAInQuantity,0)") > 0, sql.IndexOf("{") < 0));
            q.ByWh = false;
            q.ByCustomer = false;
            sql = ReportsIaSql.EnWith(new List<object>(), null, q).ToString();
            Expect("en ungrouped", All(sql.IndexOf("N'' wh") > 0, sql.IndexOf("N'' cus") > 0,
                sql.EndsWith("GROUP BY ISNULL(e.cInvCode, N''))")));
            Expect("en select", All(Marks(ReportsIaSql.EnPageSelect()) == 1, Marks(ReportsIaSql.EnTotalSelect()) == 0,
                Marks(ReportsIaSql.EnAfter) == 6,
                ReportsIaSql.EnTotalSelect().IndexOf("ISNULL(SUM(g.opq),0)") > 0));
            Expect("en nonzero", All(ReportsIaSql.EnNonZero(false, false) == "",
                ReportsIaSql.EnNonZero(true, false).IndexOf("g.opa") > 0,
                ReportsIaSql.EnNonZero(true, true).IndexOf("g.opa") < 0));
        }

        static void CheckRows()
        {
            Dictionary<string, object> row = Row("line_id", "7");
            row["period"] = "3";
            row["dt"] = "2026-03-05";
            row["ts"] = "2026-03-05 00:00:00.000";
            row["vt"] = "01";
            row["inv"] = "9909001";
            row["in_qty"] = "5.000000";
            row["in_amt"] = "10.0050";
            IaBalance running = new IaBalance(2m, 1m);
            Dictionary<string, object> item = ReportsIaBook.Item(row, true, running);
            Expect("book item", All((string)item["inv_code"] == "9909001", (decimal)item["in_qty"] == 5m,
                (decimal)item["out_qty"] == 0m, (decimal)item["in_amt"] == 10.01m,
                item["unit_cost"] == null, (decimal)item["balance"] == 7m,
                (decimal)item["balance_amt"] == 11.01m, (int)item["line_id"] == 7));
            item = ReportsIaBook.Item(row, false, null);
            Expect("book plain", All(!item.ContainsKey("inv_code"), !item.ContainsKey("balance"), !item.ContainsKey("balance_amt")));
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>> { row, row };
            Expect("book page", All(ReportsIaBook.Items(rows, 1, false, null).Count == 1, ReportsIaBook.Next(rows, 2) == null,
                ReportsIaBook.Next(rows, 1) == Reports.Cursor("3", "2026-03-05 00:00:00.000", "7")));
            CheckTotals();
        }

        static void CheckTotals()
        {
            Dictionary<string, object> row = Row("n", "2");
            row["in_qty"] = "3";
            row["out_qty"] = "1";
            row["in_amt"] = "30.0000";
            row["out_amt"] = "12.5000";
            IaSum s = ReportsIaBook.Read(row);
            IaBalance b = new IaBalance(0m, 0m);
            b.Add(s);
            Dictionary<string, object> totals = ReportsIaJournal.Totals(s);
            Dictionary<string, object> body = new Dictionary<string, object>();
            ReportsIaLedger.PeriodTotals(body, s);
            Expect("book totals", All(b.Qty == 2m, b.Amt == 17.5m, (int)totals["count"] == 2, (decimal)totals["out_amt"] == 12.5m,
                (decimal)body["period_in_qty"] == 3m, (decimal)body["period_in_amt"] == 30m,
                (decimal)b.ToMap()["amt"] == 17.5m));
        }

        static void CheckEnRow()
        {
            Dictionary<string, object> item = ReportsIaEn.Item(EnSource());
            Expect("en item", All(item["wh_code"] == null, item["cus_code"] == null, (decimal)item["opening"] == 4m,
                (decimal)item["closing"] == 2m, (decimal)item["closing_amt"] == 20m));
        }

        // 报表对象上拒绝任一字段：金额（含结存金额、单价、期初金额）置空，数量保留。
        static void CheckMask()
        {
            for (int i = 0; i < ReportsIaReq.Names.Length; i++)
            {
                List<ColScope> plan = PermColumnMap.Plan(Item(ReportsIaReq.Names[i]));
                Expect("ia plan " + ReportsIaReq.Names[i], All(plan.Count == 1, plan[0].Strict.Length > 0,
                    Array.IndexOf(plan[0].Keys, "0303") >= 0, Array.IndexOf(plan[0].Keys, plan[0].Strict[0]) >= 0));
            }
            PermContext p = new PermContext();
            p.Columns["463aeba9-82f2-4631-8266-a7c591efefb6"] =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "iAInPrice" };
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["opening"] = 4m;
            row["opening_amt"] = 40m;
            row["balance_amt"] = 40m;
            row["unit_cost"] = 10m;
            row["amt"] = 40m;
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["items"] = new List<object> { row };
            PermMask.Mask(p, Requests.ReportRoot + "ia_en_summary", PermColumnMap.Plan(Item("ia_en_summary")), body);
            Expect("ia masked", All(row["opening_amt"] == null, row["balance_amt"] == null, row["unit_cost"] == null,
                row["amt"] == null, (decimal)row["opening"] == 4m));
            CheckMaskLedger();
            CheckMaskEn();
            CheckMaskStock();
        }

        // 明细账的实际响应形状：期初、本页前结存、期末、明细行、本期合计的金额置空，数量保留。
        static void CheckMaskLedger()
        {
            PermContext p = Denied("5a981275-adff-473e-b77a-a42f22cad8fb", "示例栏目");
            List<ColScope> plan = PermColumnMap.Plan(Item("ia_ledger"));
            Expect("ledger will mask", PermMask.WillMaskAmounts(p, plan));
            Dictionary<string, object> body = LedgerBody();
            int n = PermMask.Mask(p, Requests.ReportRoot + "ia_ledger", plan, body);
            Dictionary<string, object> item = First(body);
            Expect("ledger balances", All(MaskedBalance(body, "opening"), MaskedBalance(body, "carry"),
                MaskedBalance(body, "closing")));
            Expect("ledger item", All(item["in_amt"] == null, item["out_amt"] == null, item["balance_amt"] == null,
                item["unit_cost"] == null, (decimal)item["in_qty"] == 3m, (decimal)item["balance"] == 6m,
                (int)item["line_id"] == 7));
            Expect("ledger period", All(body["period_in_amt"] == null, body["period_out_amt"] == null,
                (decimal)body["period_in_qty"] == 3m, (decimal)body["period_out_qty"] == 1m));
            Expect("ledger fields", All(n == 7, string.Join(",", ((List<string>)body[PermMask.Key]).ToArray())
                == "amt,balance_amt,in_amt,out_amt,period_in_amt,period_out_amt,unit_cost"));
        }

        // 发出商品汇总表的实际响应形状：分组行和 totals 的金额置空，数量和行数保留。
        static void CheckMaskEn()
        {
            PermContext p = Denied("463aeba9-82f2-4631-8266-a7c591efefb6", "示例栏目");
            List<ColScope> plan = PermColumnMap.Plan(Item("ia_en_summary"));
            Expect("en will mask", PermMask.WillMaskAmounts(p, plan));
            Dictionary<string, object> totals = ReportsIaEn.Item(EnSource());
            totals["count"] = 1;
            Dictionary<string, object> body = ReportsStockSql.Page(new List<object> { ReportsIaEn.Item(EnSource()) }, null);
            body["totals"] = totals;
            int n = PermMask.Mask(p, Requests.ReportRoot + "ia_en_summary", plan, body);
            Expect("en item masked", MaskedFigures(First(body)));
            Expect("en totals masked", All(MaskedFigures(totals), (int)totals["count"] == 1));
            Expect("en fields", All(n == 4, string.Join(",", ((List<string>)body[PermMask.Key]).ToArray())
                == "closing_amt,in_amt,opening_amt,out_amt"));
        }

        // 出入库单对象（并集里的 0303）：拒绝金额字段才遮金额；只拒绝非金额字段、没有拒绝或主管时不遮。
        static void CheckMaskStock()
        {
            List<ColScope> plan = PermColumnMap.Plan(Item("ia_en_summary"));
            Expect("stock money", PermMask.WillMaskAmounts(Denied("0303", "iPrice"), plan));
            PermContext other = Denied("0303", "cMemo");
            Dictionary<string, object> body = LedgerBody();
            int n = PermMask.Mask(other, Requests.ReportRoot + "ia_ledger", PermColumnMap.Plan(Item("ia_ledger")), body);
            Expect("stock other", All(!PermMask.WillMaskAmounts(other, plan), n == 0, !body.ContainsKey(PermMask.Key),
                (decimal)body["period_in_amt"] == 30m, (decimal)First(body)["in_amt"] == 30m));
            PermContext boss = Denied("0303", "iPrice");
            boss.Supervisor = true;
            Expect("stock exempt", All(!PermMask.WillMaskAmounts(new PermContext(), plan),
                !PermMask.WillMaskAmounts(boss, plan)));
        }

        static PermContext Denied(string key, string field)
        {
            PermContext p = new PermContext();
            p.Columns[key] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { field };
            return p;
        }

        // 一行明细的明细账响应，用账表自己的组装函数拼出。
        static Dictionary<string, object> LedgerBody()
        {
            Dictionary<string, object> row = Row("line_id", "7");
            row["in_qty"] = "3";
            row["out_qty"] = "1";
            row["in_amt"] = "30.0000";
            row["out_amt"] = "10.0000";
            row["unit_cost"] = "10";
            IaBalance running = new IaBalance(4m, 40m);
            Dictionary<string, object> opening = running.ToMap();
            Dictionary<string, object> carry = running.ToMap();
            List<object> items = new List<object> { ReportsIaBook.Item(row, false, running) };
            Dictionary<string, object> body = ReportsStockSql.Page(items, null);
            body["opening"] = opening;
            body["carry"] = carry;
            body["closing"] = running.ToMap();
            ReportsIaLedger.PeriodTotals(body, ReportsIaBook.Read(row));
            return body;
        }

        static Dictionary<string, object> EnSource()
        {
            Dictionary<string, object> row = Row("inv", "9909001");
            row["opq"] = "4";
            row["inq"] = "3";
            row["outq"] = "5";
            row["opa"] = "40.0000";
            row["ina"] = "30.0000";
            row["outa"] = "50.0000";
            return row;
        }

        static Dictionary<string, object> First(Dictionary<string, object> body)
        {
            return (Dictionary<string, object>)((List<object>)body["items"])[0];
        }

        static bool MaskedBalance(Dictionary<string, object> body, string key)
        {
            Dictionary<string, object> map = (Dictionary<string, object>)body[key];
            return map["amt"] == null && map["qty"] != null;
        }

        static bool MaskedFigures(Dictionary<string, object> map)
        {
            return All(map["opening_amt"] == null, map["in_amt"] == null, map["out_amt"] == null, map["closing_amt"] == null,
                (decimal)map["opening"] == 4m, (decimal)map["in_qty"] == 3m, (decimal)map["out_qty"] == 5m,
                (decimal)map["closing"] == 2m);
        }

        static WorkItem Item(string name)
        {
            WorkItem item = new WorkItem();
            item.Path = Requests.ReportRoot + name;
            item.Body = new Dictionary<string, object>();
            return item;
        }

        static Dictionary<string, object> Base(int from, int to)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["fiscal_year"] = 2026;
            body["period_from"] = from;
            body["period_to"] = to;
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
        static void Refused(string name, string route, Dictionary<string, object> body, string field)
        {
            try
            {
                ReportsIaReq.Check(route, body);
            }
            catch (BridgeException ex)
            {
                Expect("refused " + name, All(ex.Status == 400, ex.Field == field));
                return;
            }
            Expect("refused " + name, false);
        }

        static bool All(params bool[] checks)
        {
            for (int i = 0; i < checks.Length; i++)
            {
                if (!checks[i])
                {
                    return false;
                }
            }
            return true;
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

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
