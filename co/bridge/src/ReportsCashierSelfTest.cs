using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的出纳账部分（不连库）：接线、参数校验、SQL 的 ? 与参数一一对应、数据权限、游标、逐行余额、资金日报汇总。
    internal static class ReportsCashierSelfTest
    {
        const string Bank = "bank_diary";
        const string Cash = "cash_diary";
        const string Funds = "funds_daily";

        public static void Run()
        {
            CheckWiring();
            CheckDiaryParse();
            CheckFundsParse();
            CheckRefused();
            CheckHead();
            CheckDiarySql();
            CheckOpeningSql();
            CheckFundsSql();
            CheckPermission(true);
            CheckPermission(false);
            CheckCursor();
            CheckBalance();
            CheckFundsLines();
            CheckFundsCap();
            ReportsCashierAccessSelfTest.Run();
        }

        static void CheckWiring()
        {
            string[] names = new string[] { Bank, Cash, Funds };
            for (int i = 0; i < names.Length; i++)
            {
                WorkItem item = Context(names[i], false).Item;
                PermRule rule = PermRegistry.Find(item);
                Expect("cashier route " + names[i], All(Array.IndexOf(Reports.Names, names[i]) >= 0,
                    ReportsCashierReq.Specs[i][0] == Requests.ReportRoot + names[i], Reports.SubOf(names[i], item.Body) == "GL",
                    PermRegistry.IsRead(item.Path), RouteClass.IsSqlRead(item), !WriteGate.IsWrite(item)));
                Expect("cashier rule " + names[i], All(rule != null, rule.Key == "report:" + names[i], rule.Objs.Length == 6));
            }
            Expect("cashier not others", All(!ReportsCashierReq.Owns("gl_detail"),
                ReportsCashierReq.SubOf("gl_detail", Body()) == null));
        }

        static void CheckDiaryParse()
        {
            CashierDiaryArgs q = ReportsCashierReq.Diary(Bank, Body("code", "801", "period_from", 3, "period_to", 4));
            Expect("diary default", All(q.Flag == "bbank", q.Range.IncludeSub, !q.Range.Unposted, !q.SignedOnly, !q.Adjust,
                q.Range.Limit == 200, q.Range.PeriodFrom == 3, q.Range.PeriodTo == 4, q.Range.DateFrom == ""));
            Dictionary<string, object> body = Body("code", "801", "date_from", "2026-03-05", "date_to", "2026-04-02");
            body["include_adjust"] = true;
            body["cashier_signed_only"] = true;
            body["limit"] = 1000;
            q = ReportsCashierReq.Diary(Cash, body);
            Expect("diary dates", All(q.Flag == "bcash", q.Adjust, q.SignedOnly, q.Range.Limit == 1000,
                q.Range.PeriodFrom == 3, q.Range.PeriodTo == 4, q.Range.DateTo == "2026-04-02"));
        }

        static void CheckFundsParse()
        {
            CashierFundsArgs q = ReportsCashierReq.Funds(Body("date", "2026-03-05"));
            Expect("funds default", All(q.Date == "2026-03-05", !q.Unposted, q.Kind == "both", q.GradeFrom == 1, q.GradeTo == 9,
                q.Activity == "moved"));
            Dictionary<string, object> body = Body("date", "2026-03-05", "kind", "cash", "activity", "nonzero");
            body["grade_from"] = 2;
            body["grade_to"] = 3;
            body["include_unposted"] = true;
            q = ReportsCashierReq.Funds(body);
            Expect("funds values", All(q.Unposted, q.Kind == "cash", q.Activity == "nonzero", q.GradeFrom == 2, q.GradeTo == 3));
        }

        static void CheckRefused()
        {
            Refused(Bank, Body("period_from", 1, "period_to", 2), "code");
            Refused(Bank, Body("code", "801"), "period_from");
            Refused(Cash, Body("code", "801", "period_from", 1, "period_to", 13), "period_to");
            Refused(Cash, Body("code", "801", "date_from", "2026-01-01"), "date_from");
            Refused(Bank, Body("code", "801", "period_from", 1, "period_to", 1, "limit", 1001), "limit");
            Refused(Bank, Body("code", "801", "period_from", 1, "period_to", 1, "include_adjust", "yes"), "include_adjust");
            Refused(Funds, Body(), "date");
            Refused(Funds, Body("date", "2026-3-5"), "date");
            Refused(Funds, Body("date", "2026-03-05", "kind", "all"), "kind");
            Refused(Funds, Body("date", "2026-03-05", "activity", "any"), "activity");
            Refused(Funds, Body("date", "2026-03-05", "grade_from", 3, "grade_to", 2), "grade_from");
        }

        static void Refused(string name, Dictionary<string, object> body, string field)
        {
            try
            {
                ReportsCashierReq.Check(name, body);
            }
            catch (BridgeException ex)
            {
                Expect("cashier refused " + name + " " + field, ex.Status == 400 && ex.Field == field);
                return;
            }
            throw new InvalidOperationException("cashier accepted " + name + " " + field);
        }

        // 科目不存在、没有本账的标志、不含下级时不是末级：400。
        static void CheckHead()
        {
            CashierDiaryArgs q = Diary(Bank);
            Expect("head missing", HeadField(null, q) == "code");
            Expect("head flag", HeadField(Row("bbank", "0", "bcash", "1", "bend", "1"), q) == "code");
            Expect("head ok", HeadField(Row("bbank", "1", "bend", "0"), q) == null);
            q.Range.IncludeSub = false;
            Expect("head leaf", HeadField(Row("bbank", "1", "bend", "0"), q) == "include_sub");
            Expect("head cash", HeadField(Row("bbank", "1", "bcash", "0", "bend", "1"), Diary(Cash)) == "code");
        }

        static string HeadField(Dictionary<string, object> head, CashierDiaryArgs q)
        {
            try
            {
                ReportsCashier.CheckHead(head, q, 2026);
            }
            catch (BridgeException ex)
            {
                return ex.Status == 400 ? ex.Field : "status";
            }
            return null;
        }

        static void CheckDiarySql()
        {
            CashierDiaryArgs q = Diary(Bank);
            List<object> ps = new List<object>();
            string sql = ReportsCashierSql.DiaryInner(null, ReportsCashier.Scope(q, 2026), q, ps);
            Expect("diary sql", All(Marks(sql) == ps.Count, ps.Count == 5, sql.Contains("c.bbank=1"), !sql.Contains("c.bcash"),
                sql.Contains("v.ccode LIKE ?"), (string)ps[4] == "801%", !sql.Contains("iperiod>12"),
                !sql.Contains("ccashier IS NOT NULL"), sql.Contains("v.iflag<>1")));
            q = Diary(Cash);
            q.Adjust = true;
            q.SignedOnly = true;
            q.Range.IncludeSub = false;
            q.Range.DateFrom = "2026-03-05";
            q.Range.DateTo = "2026-03-06";
            ps = new List<object>();
            sql = ReportsCashierSql.DiaryInner(null, ReportsCashier.Scope(q, 2026), q, ps);
            Expect("diary sql options", All(Marks(sql) == ps.Count, ps.Count == 7, sql.Contains("c.bcash=1"),
                sql.Contains("v.ccode=?"), sql.Contains("OR v.iperiod>12"), sql.Contains("ccashier IS NOT NULL")));
            CheckPaging(q);
        }

        static void CheckPaging(CashierDiaryArgs q)
        {
            CashierScope scope = ReportsCashier.Scope(q, 2026);
            object[] after = new object[] { "801", 3, "2026-03-05", 1, 12, 2, 77 };
            List<object> ps = new List<object>();
            string sql = ReportsCashierSql.PageQuery(null, scope, q, after, ps);
            Expect("page sql", All(Marks(sql) == ps.Count, (int)ps[0] == 201, sql.Contains("r.i_id>?"),
                sql.Contains("ORDER BY r.ccode, r.iperiod, r.dt, r.sq, r.vno, r.inid, r.i_id")));
            ps = new List<object>();
            sql = ReportsCashierSql.TotalsQuery(null, scope, q, after, ps);
            Expect("totals sql", All(Marks(sql) == ps.Count, sql.Contains("CASE WHEN NOT (r.ccode>?"), (string)ps[0] == "801"));
            ps = new List<object>();
            sql = ReportsCashierSql.TotalsQuery(null, scope, q, null, ps);
            Expect("totals first", All(Marks(sql) == ps.Count, sql.Contains("CASE WHEN 1=0 THEN")));
        }

        // 期初：只含已记账且按期间时不读凭证；含未记账或按日期时各加一段；资金科目只按标志认定。
        static void CheckOpeningSql()
        {
            CashierScope scope = ReportsCashier.Scope(Diary(Bank), 2026);
            List<object> ps = new List<object>();
            string sql = ReportsCashierSql.OpeningQuery(null, scope, 3, "", ps);
            Expect("opening plain", All(Marks(sql) == ps.Count, ps.Count == 6, !sql.Contains("GL_accvouch"),
                sql.Contains("GL_accsum"), sql.Contains("GL_accass"), !sql.Contains("1001"), !sql.Contains("1002")));
            scope.Unposted = true;
            ps = new List<object>();
            sql = ReportsCashierSql.OpeningQuery(null, scope, 3, "", ps);
            Expect("opening unposted", All(Marks(sql) == ps.Count, sql.Contains("v.ibook=0 AND v.iperiod<?"),
                !sql.Contains("v.dbill_date<")));
            ps = new List<object>();
            sql = ReportsCashierSql.OpeningQuery(null, scope, 3, "2026-03-05", ps);
            Expect("opening date", All(Marks(sql) == ps.Count, sql.Contains(" OR (v.iperiod=? AND v.dbill_date<")));
            scope.Unposted = false;
            ps = new List<object>();
            sql = ReportsCashierSql.OpeningQuery(null, scope, 3, "2026-03-05", ps);
            Expect("opening posted date", All(Marks(sql) == ps.Count, !sql.Contains("v.ibook=0"), ps.Contains("2026-03-05")));
        }

        static void CheckFundsSql()
        {
            CashierFundsArgs q = ReportsCashierReq.Funds(Body("date", "2026-03-05"));
            CashierScope scope = ReportsCashierFunds.Scope(q, 2026);
            List<object> ps = new List<object>();
            string sql = ReportsCashierSql.AccountsQuery(null, scope, false, ps);
            Expect("funds accounts", All(Marks(sql) == ps.Count, ps.Count == 1, sql.Contains("(c.bbank=1 OR c.bcash=1)"),
                !sql.Contains("c.bend=1"), !sql.Contains("ww_RBB")));
            ps = new List<object>();
            sql = ReportsCashierSql.MovementQuery(null, scope, 3, q.Date, ps);
            Expect("funds movement", All(Marks(sql) == ps.Count, ps.Count == 5, sql.Contains("(v.iflag IS NULL OR v.iflag=2)"),
                sql.Contains("CASE WHEN v.iflag IS NULL AND v.md<>0"), sql.EndsWith(" GROUP BY v.ccode", StringComparison.Ordinal)));
            ps = new List<object>();
            sql = ReportsCashierSql.OpeningQuery(null, scope, 3, q.Date, ps);
            Expect("funds opening", All(Marks(sql) == ps.Count, sql.Contains("v.iflag=2")));
            q.Kind = "cash";
            Expect("funds kind", ReportsCashierFunds.Scope(q, 2026).FlagCond == "c.bcash=1");
        }

        // 总账选项「明细账查询权限控制到科目」打开时科目清单、总账、辅助账、分录都按科目过滤；关着时不过滤。
        static void CheckPermission(bool option)
        {
            WorkContext ctx = Context(Funds, option);
            CashierScope scope = ReportsCashierFunds.Scope(ReportsCashierReq.Funds(Body("date", "2026-03-05")), 2026);
            List<object> ps = new List<object>();
            string sql = ReportsCashierSql.OpeningQuery(ctx, scope, 3, "2026-03-05", ps);
            Expect("perm opening " + option, All(Marks(sql) == ps.Count, sql.Contains("s.ccode IN (?)") == option,
                sql.Contains("x.ccode IN (?)") == option, sql.Contains("v.ccode IN (?)") == option, ps.Contains("801") == option));
            ps = new List<object>();
            sql = ReportsCashierSql.MovementQuery(ctx, scope, 3, "2026-03-05", ps);
            Expect("perm movement " + option, All(Marks(sql) == ps.Count, sql.Contains("v.ccode IN (?)") == option));
            ps = new List<object>();
            sql = ReportsCashierSql.AccountsQuery(ctx, scope, false, ps);
            Expect("perm accounts " + option, All(Marks(sql) == ps.Count, sql.Contains("c.ccode IN (?)") == option));
            ps = new List<object>();
            CashierDiaryArgs q = Diary(Bank);
            sql = ReportsCashierSql.PageQuery(Context(Bank, option), ReportsCashier.Scope(q, 2026), q, null, ps);
            Expect("perm page " + option, All(Marks(sql) == ps.Count, sql.Contains("v.ccode IN (?)") == option));
        }

        static void CheckCursor()
        {
            Dictionary<string, object> row = Line("801", "12", "10", "0");
            string next = ReportsCashier.Next(row);
            object[] after = ReportsCashier.CursorValues(Reports.Uncursor(next, ReportsCashierSql.CursorCols.Length));
            Expect("cursor", All(after.Length == 7, (string)after[0] == "801", (int)after[1] == 3,
                (string)after[2] == "2026-03-05", (int)after[3] == 1, (int)after[4] == 12, (int)after[5] == 2, (int)after[6] == 12));
            Expect("cursor empty", ReportsCashier.CursorValues(null) == null);
            BadCursor(Reports.Cursor("801", "x", "2026-03-05", "1", "12", "2", "77"));
            BadCursor(Reports.Cursor("801", "3", "20260305", "1", "12", "2", "77"));
            BadCursor(Reports.Cursor("", "3", "2026-03-05", "1", "12", "2", "77"));
            BadCursor(Reports.Cursor("3", "2026-03-05", "1", "12", "2"));
        }

        static void BadCursor(string text)
        {
            try
            {
                ReportsCashier.CursorValues(Reports.Uncursor(text, ReportsCashierSql.CursorCols.Length));
            }
            catch (BridgeException ex)
            {
                Expect("cursor 400", ex.Status == 400);
                return;
            }
            throw new InvalidOperationException("cashier cursor accepted");
        }

        // 两个科目：续页从各自期初加游标之前的发生额起算；超出 limit 的一行不输出。
        static void CheckBalance()
        {
            List<CashierAccount> accounts = ReportsCashier.Accounts(
                Rows3(Row("ccode", "80101"), Row("ccode", "80102", "cexch_name", "美元")),
                Rows3(Row("ccode", "80101", "ob", "100.00"), Row("ccode", "80102", "ob", "-20.00")),
                Rows3(Row("ccode", "80101", "td", "30.00", "tc", "5.00", "carry", "30.00", "n", "2")));
            List<Dictionary<string, object>> rows = Rows3(Line("80101", "1", "0", "5"), Line("80102", "2", "0", "1"),
                Line("80102", "3", "9", "0"));
            List<object> items = ReportsCashier.Items(rows, accounts, 2);
            Dictionary<string, object> first = (Dictionary<string, object>)items[0];
            Dictionary<string, object> second = (Dictionary<string, object>)items[1];
            Expect("balance first", All(items.Count == 2, (decimal)first["balance"] == 125m, (string)first["dir"] == "借",
                first["currency"] == null, first["debit_fc"] == null, first["rate"] == null));
            Expect("balance second", All((decimal)second["balance"] == 21m, (string)second["dir"] == "贷"));
            Dictionary<string, object> body = new Dictionary<string, object>();
            ReportsCashier.Summary(body, accounts);
            List<object> list = (List<object>)body["accounts"];
            Expect("summary", All(list.Count == 2, (decimal)body["open_debit"] == 80m, (decimal)body["total_debit"] == 30m,
                (decimal)body["close_debit"] == 105m, (int)body["line_count"] == 2));
            CheckForeign(accounts);
        }

        static void CheckForeign(List<CashierAccount> accounts)
        {
            Dictionary<string, object> row = Line("80102", "1", "7", "0");
            row["acct_cur"] = "美元";
            row["md_f"] = "1.0000";
            row["nfrat"] = "7";
            Dictionary<string, object> item = (Dictionary<string, object>)ReportsCashier.Items(Rows3(row), accounts, 5)[0];
            Expect("foreign", All((string)item["currency"] == "美元", (decimal)item["debit_fc"] == 1m,
                (decimal)item["credit_fc"] == 0m, (decimal)item["rate"] == 7m));
        }

        static List<FundsLine> SampleLines()
        {
            List<FundsLine> lines = ReportsCashierFunds.Lines(Rows3(
                Row("ccode", "801", "igrade", "1", "bend", "0", "bcash", "1"),
                Row("ccode", "80101", "igrade", "2", "bend", "1", "bcash", "1"),
                Row("ccode", "80102", "igrade", "2", "bend", "1", "bbank", "1", "cexch_name", "美元"),
                Row("ccode", "802", "igrade", "1", "bend", "1", "bbank", "1")));
            ReportsCashierFunds.Opening(lines, Rows3(Row("ccode", "80101", "ob", "100.00"),
                Row("ccode", "80102", "ob", "50.00", "obf", "7.00")));
            ReportsCashierFunds.Movement(lines,
                Rows3(Row("ccode", "80101", "td", "10.00", "tc", "4.00", "nd", "1", "nc", "2")));
            ReportsCashierFunds.RollUp(lines);
            return lines;
        }

        static void CheckFundsLines()
        {
            List<FundsLine> lines = SampleLines();
            Expect("rollup", All(lines[0].Open == 150m, lines[0].Close == 156m, lines[0].DebitCount == 1,
                lines[0].CreditCount == 2, lines[3].Open == 0m));
            Dictionary<string, object> totals = ReportsCashierFunds.Totals(lines);
            Expect("totals leaf only", All((decimal)totals["opening"] == 150m, (decimal)totals["closing"] == 156m,
                (int)totals["credit_count"] == 2));
            Expect("activity moved", Shown(lines, "moved", 1, 9) == "801,80101");
            Expect("activity nonzero", Shown(lines, "nonzero", 1, 9) == "801,80101,80102");
            Expect("activity all", Shown(lines, "all", 1, 9) == "801,80101,80102,802");
            Expect("grades", Shown(lines, "all", 2, 2) == "80101,80102");
            Dictionary<string, object> plain = ReportsCashierFunds.Item(lines[1]);
            Dictionary<string, object> foreign = ReportsCashierFunds.Item(lines[2]);
            Expect("funds item", All(plain["currency"] == null, plain["opening_fc"] == null, plain["closing_fc"] == null,
                (decimal)foreign["opening_fc"] == 7m, (decimal)foreign["closing_fc"] == 7m));
        }

        static string Shown(List<FundsLine> lines, string activity, int from, int to)
        {
            CashierFundsArgs q = ReportsCashierReq.Funds(Body("date", "2026-03-05", "activity", activity));
            q.GradeFrom = from;
            q.GradeTo = to;
            List<string> codes = new List<string>();
            foreach (FundsLine line in ReportsCashierFunds.Select(lines, q))
            {
                codes.Add(line.Code);
            }
            return string.Join(",", codes.ToArray());
        }

        static void CheckFundsCap()
        {
            List<FundsLine> lines = new List<FundsLine>();
            for (int i = 0; i <= ReportsCashierFunds.MaxRows; i++)
            {
                FundsLine line = new FundsLine();
                line.Code = "801";
                line.Grade = 1;
                lines.Add(line);
            }
            try
            {
                Shown(lines, "all", 1, 9);
            }
            catch (BridgeException ex)
            {
                Expect("funds cap", ex.Status == 400 && ex.Field == "grade_to");
                return;
            }
            throw new InvalidOperationException("funds cap not applied");
        }

        static CashierDiaryArgs Diary(string name)
        {
            return ReportsCashierReq.Diary(name, Body("code", "801", "period_from", 3, "period_to", 3));
        }

        static Dictionary<string, object> Line(string code, string no, string debit, string credit)
        {
            return Row("ccode", code, "iperiod", "3", "dt", "2026-03-05", "sq", "1", "vno", no, "inid", "2", "i_id", no,
                "md", debit, "mc", credit);
        }

        static Dictionary<string, object> Row(params string[] pairs)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                row[pairs[i]] = pairs[i + 1];
            }
            return row;
        }

        static List<Dictionary<string, object>> Rows3(params Dictionary<string, object>[] rows)
        {
            return new List<Dictionary<string, object>>(rows);
        }

        static Dictionary<string, object> Body(params object[] pairs)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                body[(string)pairs[i]] = pairs[i + 1];
            }
            return body;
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

        static int Marks(string sql)
        {
            return sql.Length - sql.Replace("?", "").Length;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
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
    }
}
