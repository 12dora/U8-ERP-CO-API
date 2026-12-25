using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的 purchase_price_history、inspection_pending、unbilled_receipts、purchase_receipts_daily 部分：
    // 参数缺省与拒绝、权限规则键、SQL 的 ? 个数与参数一致、游标、行转换，以及订单执行的 inv_code 过滤。不连库。
    internal static class PuListSelfTest
    {
        public static void Run()
        {
            Defaults();
            ReceiptDefaults();
            Refusals();
            RuleKeys();
            Sql();
            Paging();
            CursorBinding();
            PuListPermSelfTest.Run();
            Rows();
            OrderByItem();
        }

        static void Defaults()
        {
            PuListArgs h = ReportsPuListReq.History(With(Range(), "vendor", new object[] { "S900001" }));
            Expect("history default", h.Source == "invoice" && h.Limit == 500 && !h.Unverified && h.Inv.Length == 0);
            PuListArgs i = ReportsPuListReq.Inspection(new Dictionary<string, object>());
            Expect("inspect default", i.Kind == "incoming" && i.Stage == "declare" && i.Limit == 200 && i.AfterDate == "");
        }

        static void ReceiptDefaults()
        {
            PuListArgs u = ReportsPuListReq.Unbilled(new Dictionary<string, object>());
            Expect("unbilled default", u.Basis == "invoice" && u.Limit == 200 && u.DateFrom == "" && u.Wh.Length == 0);
            PuListArgs d = ReportsPuListReq.Daily(Range());
            Expect("daily default", d.GroupBy == "day" && d.By == "material" && d.Limit == 1000 && !d.Unverified);
        }

        static void Refusals()
        {
            Refused("history no filter", "purchase_price_history", Range(), "inv");
            Refused("history no date", "purchase_price_history", With(null, "inv", new object[] { "I0001" }), "date_from");
            Refused("history source", "purchase_price_history", With(Range(), "source", "quote"), "source");
            Refused("inspect kind", "inspection_pending", With(null, "kind", "other"), "kind");
            Refused("inspect stage", "inspection_pending", With(null, "stage", "done"), "stage");
            Refused("inspect product vendor", "inspection_pending",
                With(With(null, "kind", "product"), "vendor", new object[] { "S900001" }), "vendor");
            Refused("inspect limit", "inspection_pending", With(null, "limit", 1001), "limit");
            Refused("unbilled basis", "unbilled_receipts", With(null, "basis", "paid"), "basis");
            Refused("unbilled after", "unbilled_receipts", With(null, "after", Reports.Cursor("x", "1")), "after");
            Refused("unbilled dates", "unbilled_receipts", With(Range(), "date_to", "2026-08-31"), "date_from");
            Refused("daily no date", "purchase_receipts_daily", new Dictionary<string, object>(), "date_from");
            Refused("daily by", "purchase_receipts_daily", With(Range(), "by", "class"), "by");
            Refused("daily group", "purchase_receipts_daily", With(Range(), "group_by", "week"), "group_by");
        }

        static void RuleKeys()
        {
            string[][] cases = new string[][]
            {
                new string[] { null, "invoice" }, new string[] { "order", "order" }, new string[] { "receipt", "receipt" },
                new string[] { "x", "invoice" }
            };
            for (int i = 0; i < cases.Length; i++)
            {
                WorkItem item = new WorkItem();
                item.Path = Requests.ReportRoot + "purchase_price_history";
                item.Body = With(null, "source", cases[i][0]);
                PermRule rule = PermRegistry.Find(item);
                Expect("history rule " + cases[i][1], rule != null && rule.Key == "report:purchase_price_history:" + cases[i][1]);
            }
        }

        static void Sql()
        {
            PuListArgs h = ReportsPuListReq.History(With(With(Range(), "vendor", new object[] { "S900001" }),
                "inv", new object[] { "I0001", "I0002" }));
            string[] sources = new string[] { "order", "receipt", "invoice" };
            for (int i = 0; i < sources.Length; i++)
            {
                h.Source = sources[i];
                List<object> ps = new List<object>();
                string sql = ReportsPuPrice.Lines(h, "2026-09-30", ps);
                Expect("history marks " + sources[i], Marks(sql) == ps.Count && ps.Count == 5);
                // 仓库数据权限加在派生表列上。
                Expect("history wh " + sources[i], Has(sql, "h.cWhCode cWhCode") == (sources[i] == "receipt"));
            }
            PuListArgs u = ReportsPuListReq.Unbilled(With(Range(), "wh", new object[] { "01" }));
            u.Basis = "settle";
            List<object> up = new List<object>();
            string lines = ReportsPuUnbilled.Lines(u, "2026-09-30", up);
            Expect("unbilled marks", Marks(lines) == up.Count && up.Count == 3);
            Expect("unbilled opening", u.Opening && Has(lines, "OR ISNULL(h.bpufirst,0)=1)"));
            u.Opening = false;
            Expect("unbilled no opening", Has(ReportsPuUnbilled.Lines(u, "2026-09-30", new List<object>()),
                ReportsPuUnbilledSql.Audited + " AND " + ReportsPuSql.NotOpening));
            Expect("unbilled settle", lines.EndsWith("AND r.iQuantity-ISNULL(r.iSQuantity,0)<>0", StringComparison.Ordinal));
            Expect("ia shares definition", Has(ReportsAcctIaSql.Unbilled, ReportsPuUnbilledSql.Lines(
                ReportsPuUnbilledSql.Audited, ReportsPuUnbilledSql.BilledQty, " AND h.dDate<CONVERT(date, ?, 23)")));
            InspectSql();
        }

        static void InspectSql()
        {
            string merged = ReportsPuInspectSql.Lines("product", "receipt");
            Expect("merged qty", Has(merged, "CASE WHEN c.BMERGECHECKFLAG=1 THEN g.qty") && Has(merged, "g.qty IS NOT NULL"));
            string incoming = ReportsPuInspectSql.Lines("incoming", "receipt");
            Expect("incoming merged qty", Has(incoming, "CASE WHEN c.BMERGECHECKFLAG=1 THEN g.qty") && Has(incoming, "g.qty IS NOT NULL")
                && Has(incoming, "s.Autoid=m.SOURCEAUTOID") && Has(incoming, "ISNULL(m.BPUINFLAG,0)=0"));
            string[] kinds = new string[] { "incoming", "product" };
            string[] stages = new string[] { "declare", "check", "receipt" };
            for (int i = 0; i < kinds.Length; i++)
            {
                for (int j = 0; j < stages.Length; j++)
                {
                    string one = ReportsPuInspectSql.Lines(kinds[i], stages[j]);
                    Expect("inspect " + kinds[i] + stages[j], Marks(one) == 0 && one.IndexOf("{0}", StringComparison.Ordinal) < 0
                        && one.IndexOf(" done", StringComparison.Ordinal) > 0);
                }
            }
        }

        static void Paging()
        {
            string mark = ReportsPuListReq.Inspection(new Dictionary<string, object>()).Mark;
            Dictionary<string, object> body = With(null, "after", Reports.Cursor("2026-09-03", "15", mark));
            PuListArgs a = ReportsPuListReq.Inspection(body);
            Expect("cursor parsed", a.AfterDate == "2026-09-03" && a.AfterId == 15);
            System.Text.StringBuilder sql = new System.Text.StringBuilder();
            List<object> ps = new List<object>();
            ReportsPuPage.After(sql, ps, a, "x.dt", "x.aid");
            Expect("cursor marks", Marks(sql.ToString()) == 3 && ps.Count == 3);
            ReportsPuPage.OrderBy(sql, "x.dt", "x.aid");
            Expect("cursor by day", Has(sql.ToString(), "CONVERT(date, x.dt)>")
                && sql.ToString().EndsWith("ORDER BY CONVERT(date, x.dt), x.aid", StringComparison.Ordinal));
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Map("d", "2026-09-01", "lid", "1"));
            rows.Add(Map("d", "2026-09-02", "lid", "2"));
            a.Limit = 2;
            Expect("last page", ReportsPuPage.Next(rows, a) == null && rows.Count == 2);
            a.Limit = 1;
            string next = ReportsPuPage.Next(rows, a);
            Expect("next page", rows.Count == 1 && next == Reports.Cursor("2026-09-01", "1", mark));
        }

        // 游标换了报表、阶段、口径或过滤条件就无效；编码顺序和 limit 不算。
        static void CursorBinding()
        {
            Dictionary<string, object> first = With(With(null, "vendor", new object[] { "S900001", "S900002" }), "stage", "check");
            string cursor = Reports.Cursor("2026-09-03", "15", ReportsPuListReq.Inspection(first).Mark);
            Dictionary<string, object> same = With(With(null, "stage", "check"), "vendor", new object[] { "S900002", "S900001" });
            same["limit"] = 5;
            same["after"] = cursor;
            Expect("cursor kept", ReportsPuListReq.Inspection(same).AfterId == 15);
            Refused("cursor stage", "inspection_pending", With(With(null, "vendor", same["vendor"]), "after", cursor), "after");
            Refused("cursor filter", "inspection_pending", With(With(null, "stage", "check"), "after", cursor), "after");
            Refused("cursor report", "unbilled_receipts", With(With(null, "vendor", same["vendor"]), "after", cursor), "after");
            string open = Reports.Cursor("2026-09-03", "15", ReportsPuListReq.Unbilled(new Dictionary<string, object>()).Mark);
            Refused("cursor basis", "unbilled_receipts", With(With(null, "basis", "settle"), "after", open), "after");
            Refused("cursor opening", "unbilled_receipts", With(With(null, "include_opening", false), "after", open), "after");
        }

        static void Rows()
        {
            Dictionary<string, object> price = ReportsPuPrice.Item(Map("qty", "4", "amt", "10", "amt_tax", ""));
            Expect("price row", (decimal)price["unit_price"] == 2.5m && price["amount_tax"] == null
                && price["unit_price_tax"] == null);
            Dictionary<string, object> open = ReportsPuUnbilled.Item(Map("qty", "10", "billed", "4", "settled", "0"), "invoice");
            Expect("unbilled row", (decimal)open["qty"] == 10m && (decimal)open["residual_qty"] == 6m);
            Dictionary<string, object> wait = ReportsPuInspect.Item(Map("qty", "10", "done", "3", "verified", "1"));
            Expect("inspect row", (decimal)wait["pending_qty"] == 7m);
            Dictionary<string, object> day = ReportsPuDaily.Item(Map("wh_code", "01", "qty", "3"), "warehouse");
            Expect("daily row", (string)day["wh_code"] == "01" && day["qty"] == null && !day.ContainsKey("inv_code"));
        }

        static void OrderByItem()
        {
            Dictionary<string, object> body = With(With(null, "type", "purchase_order"), "inv_code", "I0001");
            Expect("order inv", ReportsTraceReq.ParseExec(body).Inv == "I0001");
            body["ids"] = new object[] { 1 };
            try
            {
                ReportsTraceReq.ParseExec(body);
            }
            catch (BridgeException)
            {
                return;
            }
            throw new InvalidOperationException("order inv with ids");
        }

        static Dictionary<string, object> Range()
        {
            return With(null, "date_from", "2026-09-01");
        }

        static Dictionary<string, object> With(Dictionary<string, object> body, string key, object value)
        {
            Dictionary<string, object> map = body ?? new Dictionary<string, object>();
            if (value != null)
            {
                map[key] = value;
            }
            return map;
        }

        static Dictionary<string, object> Map(params string[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static bool Has(string sql, string part)
        {
            return sql.IndexOf(part, StringComparison.Ordinal) >= 0;
        }

        static int Marks(string sql)
        {
            return sql.Length - sql.Replace("?", "").Length;
        }

        static void Refused(string name, string report, Dictionary<string, object> body, string field)
        {
            try
            {
                ReportsPuReq.Check(report, body);
            }
            catch (BridgeException ex)
            {
                Expect(name + " status", ex.Status == 400 && ex.Message.IndexOf(field, StringComparison.Ordinal) >= 0);
                return;
            }
            throw new InvalidOperationException(name);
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
