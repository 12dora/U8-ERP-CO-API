using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的现金流报表族 CashFlow 部分（不连库）：接线与权限规则、参数与游标校验、SQL 的 ? 与参数一一对应、
    // 与 cash_flow 同一套范围条件、科目数据权限、明细行与凭证的组装。
    internal static class CashFlowSelfTest
    {
        const string RangeStart = " WHERE c.iyear=?";
        const string Detail = "cash_flow_detail";
        const string Voucher = "cash_flow_vouchers";

        public static void Run()
        {
            CheckRoutes();
            CheckRules();
            CheckParse();
            CheckRefused();
            CheckSameRange(false);
            CheckSameRange(true);
            CheckPaging();
            CheckVoucherPaging();
            CheckPermission(true);
            CheckPermission(false);
            CheckDetailItem();
            CheckSameAmounts();
            CheckVoucherFold();
        }

        static void CheckRoutes()
        {
            Expect("names", All(ReportsCashFlowReq.Names.Length == 2, ReportsCashFlowReq.Specs.Length == 2,
                ReportsFamilies.Owns(Detail), ReportsFamilies.Owns(Voucher), !ReportsCashFlowReq.Owns("cash_flow")));
            Expect("specs", All(ReportsCashFlowReq.Specs[0][0] == Requests.ReportRoot + Detail,
                ReportsCashFlowReq.Specs[1][0] == Requests.ReportRoot + Voucher,
                Array.IndexOf(ReportsCashFlowReq.Specs[0], "after") > 0, Array.IndexOf(ReportsCashFlowReq.Specs[1], "item") > 0));
            Expect("sub", All(Reports.SubOf(Detail, Body()) == "GL", Reports.SubOf(Voucher, Body()) == "GL",
                ReportsCashFlowReq.SubOf("cash_flow", Body()) == null));
            Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>> map =
                new Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>>();
            ReportsCashFlowReq.AddRunners(map);
            Expect("runners", All(map.Count == 2, map.ContainsKey(Detail), map.ContainsKey(Voucher)));
        }

        static void CheckRules()
        {
            string[][] rows = new string[][] { new string[] { Detail, "GL1301" }, new string[] { Voucher, "GL0214" } };
            for (int i = 0; i < rows.Length; i++)
            {
                PermRule rule = PermRegistry.ForKey("report:" + rows[i][0]);
                Expect("rule " + rows[i][0], All(rule != null, rule.Auths.Length == 1, rule.Auths[0] == rows[i][1],
                    rule.Objs.Length == 1, rule.Objs[0].Obj == PermObj.Account, rule.Objs[0].Column == "ccode"));
            }
        }

        static void CheckParse()
        {
            CashLineArgs q = ReportsCashFlowReq.Parse(Detail, Body());
            Expect("defaults", All(q.From == 1, q.To == 0, !q.Unposted, q.Item == "", q.Limit == 200, q.After == null));
            Dictionary<string, object> body = Body("period_from", 2);
            body["period_to"] = 8;
            body["include_unposted"] = true;
            body["item"] = " 01 ";
            body["limit"] = 1000;
            q = ReportsCashFlowReq.Parse(Voucher, body);
            Expect("fields", All(q.From == 2, q.To == 8, q.Unposted, q.Item == "01", q.Limit == 1000));
        }

        static void CheckRefused()
        {
            Dictionary<string, object> order = Body("period_from", 9);
            order["period_to"] = 8;
            Refused("period order", Detail, order);
            Refused("period range", Detail, Body("period_to", 13));
            Refused("limit low", Detail, Body("limit", 0));
            Refused("limit high", Voucher, Body("limit", 1001));
            Refused("item empty", Detail, Body("item", " "));
            Refused("item long", Detail, Body("item", new string('1', 61)));
            Refused("item type", Voucher, Body("item", 1));
            Refused("unposted type", Detail, Body("include_unposted", "true"));
            Refused("after type", Detail, Body("after", 1));
            Refused("after text", Detail, Body("after", "!!!!"));
            Refused("after other report", Detail, Body("after", Reports.Cursor("1", "2", "3")));
            Refused("after int", Voucher, Body("after", Reports.Cursor("1", "x", "3")));
            Refused("after date", Detail, Body("after", Reports.Cursor("1", "2026/01/05", "1", "2", "3", "01", "4")));
        }

        static void Refused(string name, string report, Dictionary<string, object> body)
        {
            try
            {
                ReportsCashFlowReq.Check(report, body);
            }
            catch (BridgeException ex)
            {
                Expect(name + " status", ex.Status == 400);
                return;
            }
            throw new InvalidOperationException(name);
        }

        // 明细、凭证查询与 cash_flow 的关联和范围条件逐字相同：同样的参数下按项目、期间的金额一致。
        static void CheckSameRange(bool unposted)
        {
            List<object> ps = new List<object>();
            string totals = ReportsFinCashSql.Items(unposted, 2026, 2, 8, ps);
            string range = Cut(totals, totals.IndexOf(RangeStart, StringComparison.Ordinal), " GROUP BY");
            Expect("range text", All(range.Contains("g.iflag<>1"), range.Contains("g.ibook=1") != unposted,
                totals.Contains(ReportsFinCashSql.LineJoin), ps.Count == 3));
            CashLineArgs q = Args(unposted);
            ps = new List<object>();
            string sql = ReportsCashFlowSql.Detail(null, q, ps);
            Expect("detail range", All(Cut(sql, sql.IndexOf(RangeStart, StringComparison.Ordinal), " ORDER BY") == range,
                sql.Contains(ReportsFinCashSql.LineJoin), Count(sql) == ps.Count, ps.Count == 4, (int)ps[0] == 201,
                (int)ps[1] == 2026, (int)ps[2] == 2, (int)ps[3] == 8, !sql.Contains("ccode IN"), !sql.Contains("{")));
            ps = new List<object>();
            sql = ReportsCashFlowSql.Vouchers(null, q, ps);
            int first = sql.IndexOf(RangeStart, StringComparison.Ordinal);
            int last = sql.LastIndexOf(RangeStart, StringComparison.Ordinal);
            Expect("voucher range", All(first < last, Cut(sql, first, " GROUP BY") == range, Cut(sql, last, " GROUP BY") == range));
            Expect("voucher params", All(Count(sql) == ps.Count, ps.Count == 7, (int)ps[0] == 201, (int)ps[1] == 2026,
                (int)ps[4] == 2026, (int)ps[5] == 2, (int)ps[6] == 8, !sql.Contains("{")));
        }

        static void CheckPaging()
        {
            CashLineArgs q = Args(false);
            q.Item = "01";
            Dictionary<string, object> body = Body("after", Reports.Cursor("3", "2026-03-05", "1", "12", "2", "01", "77"));
            q.After = ReportsCashFlowReq.Parse(Detail, body).After;
            List<object> ps = new List<object>();
            string sql = ReportsCashFlowSql.Detail(null, q, ps);
            // 行数、年度、起止期间、项目，之后是 7 段游标（前 6 段各两次）。
            Expect("detail page", All(Count(sql) == ps.Count, ps.Count == 18, (int)ps[2] == 3, (int)ps[3] == 8,
                (string)ps[4] == "01", (int)ps[5] == 3, (string)ps[7] == "20260305", (int)ps[17] == 77,
                sql.Contains("AND c.cCashItem=?"), sql.Contains("(c.iPeriod>? OR (c.iPeriod=? AND "),
                sql.Contains("c.i_id>?"), sql.EndsWith("c.inid, c.cCashItem, c.i_id", StringComparison.Ordinal)));
        }

        static void CheckVoucherPaging()
        {
            CashLineArgs q = Args(false);
            q.After = ReportsCashFlowReq.Parse(Voucher, Body("after", Reports.Cursor("5", "2", "40"))).After;
            List<object> ps = new List<object>();
            string sql = ReportsCashFlowSql.Vouchers(null, q, ps);
            // 游标只在取凭证键时用一次；两处范围条件都从游标期间开始。
            Expect("voucher page", All(Count(sql) == ps.Count, ps.Count == 12, (int)ps[2] == 5, (int)ps[4] == 5,
                (int)ps[8] == 40, (int)ps[10] == 5, sql.IndexOf("c.iNo_id>?", StringComparison.Ordinal) > 0,
                sql.IndexOf("c.iNo_id>?", StringComparison.Ordinal) == sql.LastIndexOf("c.iNo_id>?", StringComparison.Ordinal)));
        }

        // 总账选项「明细账查询权限控制到科目」打开时按分录科目过滤；关着时不过滤。
        static void CheckPermission(bool option)
        {
            CashLineArgs q = Args(false);
            List<object> ps = new List<object>();
            string sql = ReportsCashFlowSql.Detail(Context(Detail, option), q, ps);
            Expect("detail perm " + option, All(Count(sql) == ps.Count, sql.Contains("g.ccode IN (?)") == option,
                ps.Contains("801") == option));
            ps = new List<object>();
            sql = ReportsCashFlowSql.Vouchers(Context(Voucher, option), q, ps);
            Expect("voucher perm " + option, All(Count(sql) == ps.Count, Times(sql, "g.ccode IN (?)") == (option ? 2 : 0),
                Times(sql, "x.ccode IN (?)") == (option ? 1 : 0), ps.Count == (option ? 10 : 7)));
        }

        static WorkContext Context(string report, bool option)
        {
            PermContext p = new PermContext();
            p.Acc = "999";
            p.Operator = "op001";
            p.GlSubjCtl = option;
            p.On.Add(PermObj.Account);
            HashSet<string> codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            codes.Add("801");
            p.Codes[PermObj.Account] = codes;
            WorkContext ctx = new WorkContext();
            ctx.Item = new WorkItem();
            ctx.Item.Path = Requests.ReportRoot + report;
            ctx.Item.Body = Body();
            ctx.Perm = p;
            return ctx;
        }

        static void CheckDetailItem()
        {
            Dictionary<string, object> row = Line("3", "04", "流出", "100.5000", "0.0000");
            Dictionary<string, object> item = ReportsCashFlowDetail.Item(row);
            Expect("detail item", All(item.Count == 15, (int)item["period"] == 3, (string)item["date"] == "2026-03-05",
                (string)item["account"] == "801", (string)item["item"] == "04", (string)item["direction"] == "out",
                (decimal)item["debit"] == 100.50m, (decimal)item["credit"] == 0m, (decimal)item["amount"] == 100.50m,
                (bool)item["posted"], item["class_code"] == null));
            string next = ReportsCashFlowDetail.Next(row);
            object[] after = ReportsCashFlowReq.Parse(Detail, Body("after", next)).After;
            Expect("detail next", All(after.Length == 7, (int)after[0] == 3, (string)after[1] == "20260305", (int)after[2] == 1,
                (int)after[3] == 12, (int)after[4] == 2, (string)after[5] == "04", (int)after[6] == 77));
        }

        // 明细行 amount 按项目、期间相加等于 cash_flow 对同一批行（按借贷汇总后）算出的分期金额。
        static void CheckSameAmounts()
        {
            string[][] lines = new string[][] { new string[] { "10.10", "0" }, new string[] { "0", "3.30" } };
            string[] directions = new string[] { "流入", "流出", "" };
            for (int d = 0; d < directions.Length; d++)
            {
                decimal sum = 0m;
                for (int i = 0; i < lines.Length; i++)
                {
                    Dictionary<string, object> line = Line("3", "01", directions[d], lines[i][0], lines[i][1]);
                    sum += (decimal)ReportsCashFlowDetail.Item(line)["amount"];
                }
                List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
                rows.Add(Line("3", "01", directions[d], "10.10", "3.30"));
                Dictionary<string, object> total = (Dictionary<string, object>)ReportsFinCash.Fold(rows, 3, 3)[0];
                Expect("same amount " + d, (decimal)total["amount"] == sum);
            }
        }

        static void CheckVoucherFold()
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Line("3", "01", "流入", "0", "50"));
            rows.Add(Line("3", "04", "流出", "20", "0"));
            Dictionary<string, object> other = Line("3", "01", "流入", "0", "7");
            other["vno"] = "13";
            rows.Add(other);
            List<object> items = new List<object>();
            string next = ReportsCashFlowVouchers.Fold(rows, 2, items);
            Dictionary<string, object> first = (Dictionary<string, object>)items[0];
            List<object> cash = (List<object>)first["cash_items"];
            Dictionary<string, object> entry = (Dictionary<string, object>)cash[1];
            Expect("fold all", All(next == null, items.Count == 2, first.Count == 7, (int)first["no"] == 12, cash.Count == 2,
                entry.Count == 4, (string)entry["item"] == "04", (decimal)entry["amount"] == 20m));
            items = new List<object>();
            next = ReportsCashFlowVouchers.Fold(rows, 1, items);
            object[] after = ReportsCashFlowReq.Parse(Voucher, Body("after", next)).After;
            Expect("fold page", All(items.Count == 1, after.Length == 3, (int)after[0] == 3, (int)after[1] == 1,
                (int)after[2] == 12));
            items = new List<object>();
            Expect("fold empty", All(ReportsCashFlowVouchers.Fold(new List<Dictionary<string, object>>(), 1, items) == null,
                items.Count == 0));
        }

        static Dictionary<string, object> Line(string period, string item, string direction, string md, string mc)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["per"] = period;
            row["dt"] = "2026-03-05";
            row["csign"] = "记";
            row["sq"] = "1";
            row["vno"] = "12";
            row["inid"] = "2";
            row["rid"] = "77";
            row["ccode"] = "801";
            row["code"] = item;
            row["direction"] = direction;
            row["md"] = md;
            row["mc"] = mc;
            row["posted"] = "1";
            return row;
        }

        static CashLineArgs Args(bool unposted)
        {
            CashLineArgs q = new CashLineArgs();
            q.Year = 2026;
            q.From = 2;
            q.To = 8;
            q.Unposted = unposted;
            q.Item = "";
            q.Limit = 200;
            return q;
        }

        // 从 start 起到下一个 end 之前的文字。
        static string Cut(string sql, int start, string end)
        {
            return sql.Substring(start, sql.IndexOf(end, start, StringComparison.Ordinal) - start);
        }

        static int Times(string text, string part)
        {
            return (text.Length - text.Replace(part, "").Length) / part.Length;
        }

        static int Count(string sql)
        {
            return Times(sql, "?");
        }

        static Dictionary<string, object> Body()
        {
            return new Dictionary<string, object>();
        }

        static Dictionary<string, object> Body(string key, object value)
        {
            Dictionary<string, object> body = Body();
            body[key] = value;
            return body;
        }

        static bool All(params bool[] checks)
        {
            return Array.IndexOf(checks, false) < 0;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("cash flow " + name);
            }
        }
    }
}
