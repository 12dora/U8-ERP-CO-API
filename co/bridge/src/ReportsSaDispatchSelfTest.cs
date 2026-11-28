using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的发货单开票收款勾对 dispatch_match 部分（不连库）：参数缺省与边界、366 天上限、游标往返、
    // SQL 的 ? 与参数一一对应且值不拼进 SQL、过滤开关。接线（名单、路由、权限）在 ReportsFamiliesSelfTest。
    internal static class ReportsSaDispatchSelfTest
    {
        public static void Run()
        {
            CheckParse();
            CheckRefused();
            CheckSpan();
            CheckCursor();
            CheckSql();
        }

        static void CheckParse()
        {
            DispatchMatchArgs a = ReportsSaDispatch.Parse(Range());
            Expect("defaults", a.DateFrom == "2026-08-01", a.DateTo == "", a.Partner == null, a.Invs.Length == 0,
                !a.Unverified, a.Closed, !a.OpenOnly, a.InvoiceFrom == "", a.InvoiceTo == "", a.Cursor == null, a.Limit == 200);
            Dictionary<string, object> body = Range();
            body["date_to"] = "2026-08-31";
            body["partner"] = " C900001 ";
            body["inv"] = new ArrayList(new object[] { "9909001", "9909002" });
            body["include_unverified"] = true;
            body["include_closed"] = false;
            body["open_only"] = true;
            body["invoice_date_from"] = "2026-09-01";
            body["invoice_date_to"] = "2026-09-30";
            body["limit"] = 1000;
            a = ReportsSaDispatch.Parse(body);
            Expect("full", a.DateTo == "2026-08-31", a.Partner == "C900001", a.Invs.Length == 2, a.Unverified, !a.Closed,
                a.OpenOnly, a.InvoiceFrom == "2026-09-01", a.InvoiceTo == "2026-09-30", a.Limit == 1000);
        }

        static void CheckRefused()
        {
            Refused("no date_from", new Dictionary<string, object>(), "date_from");
            Refused("bad date", With("date_from", "2026-8-1"), "date_from");
            Refused("range", With("date_to", "2026-07-31"), "date_from");
            Refused("partner blank", With("partner", "  "), "partner");
            Refused("partner type", With("partner", 1), "partner");
            Refused("inv 21", With("inv", new object[21]), "inv");
            Refused("inv text", With("inv", "9909001"), "inv");
            Refused("closed text", With("include_closed", "no"), "include_closed");
            Refused("open number", With("open_only", 1), "open_only");
            Refused("limit 0", With("limit", 0), "limit");
            Refused("limit 1001", With("limit", 1001), "limit");
            Refused("invoice date", With("invoice_date_from", "2026-13-01"), "invoice_date_from");
            Dictionary<string, object> body = With("invoice_date_from", "2026-09-02");
            body["invoice_date_to"] = "2026-09-01";
            Refused("invoice range", body, "invoice_date_from");
        }

        static void CheckSpan()
        {
            Dictionary<string, object> body = Range();
            body["date_to"] = "2027-08-01";
            Expect("span 366", ReportsSaDispatch.Parse(body).DateTo == "2027-08-01");
            Refused("span 367", With("date_to", "2027-08-02"), "date_to");
        }

        static void CheckCursor()
        {
            string next = DescPaging.Encode("2026-08-05 00:00:00.000", 11, 22);
            DispatchMatchArgs a = ReportsSaDispatch.Parse(With("after", next));
            Expect("cursor", a.Cursor.Date == "2026-08-05 00:00:00.000", a.Cursor.Ids[0] == 11, a.Cursor.Ids[1] == 22);
            Refused("cursor garbage", With("after", "!!!"), "after");
            Refused("cursor parts", With("after", DescPaging.Encode("2026-08-05 00:00:00.000", 11)), "after");
            Refused("cursor no date", With("after", DescPaging.Encode("", 11, 22)), "after");
            Refused("cursor type", With("after", 5), "after");
        }

        static void CheckSql()
        {
            DispatchMatchArgs a = ReportsSaDispatch.Parse(Range());
            List<object> ps = new List<object>();
            string sql = ReportsSaDispatchSql.Page(a, "2026-08-31", ps, null);
            Expect("page default", Count(sql) == ps.Count, ps.Count == 3, (int)ps[0] == 201, (string)ps[1] == "2026-08-01",
                sql.Contains("h.cVerifier <> N''"), !sql.Contains(" AND (h.cCloser IS NULL"),
                !sql.Contains("EXISTS (SELECT 1 FROM SaleBillVouchs"), !sql.Contains("2026-08"),
                sql.EndsWith("ORDER BY h.dDate, h.DLID, d.iDLsID", StringComparison.Ordinal));
            Dictionary<string, object> body = Range();
            body["partner"] = "C900001";
            body["inv"] = new object[] { "9909001", "9909002" };
            body["include_unverified"] = true;
            body["include_closed"] = false;
            body["open_only"] = true;
            body["invoice_date_from"] = "2026-09-01";
            body["invoice_date_to"] = "2026-09-30";
            body["after"] = DescPaging.Encode("2026-08-05 00:00:00.000", 11, 22);
            a = ReportsSaDispatch.Parse(body);
            ps = new List<object>();
            sql = ReportsSaDispatchSql.Page(a, "2026-08-31", ps, null);
            Expect("page full", Count(sql) == ps.Count, ps.Count == 13, (string)ps[3] == "C900001", (string)ps[6] == "2026-09-01",
                (int)ps[12] == 22, sql.Contains("w.open_qty <> 0 OR w.open_receipt <> 0"),
                sql.Contains("EXISTS (SELECT 1 FROM SaleBillVouchs"), !sql.Contains("h.cVerifier <> N''"),
                sql.Contains(" AND (h.cCloser IS NULL OR h.cCloser = N'')"), !sql.Contains("C900001"));
            ps = new List<object>();
            sql = ReportsSaDispatchSql.Totals(a, "2026-08-31", ps, null);
            Expect("totals", Count(sql) == ps.Count, ps.Count == 7, !sql.Contains("TOP (?)"), !sql.Contains("ORDER BY"),
                !sql.Contains("h.DLID > ?"), sql.Contains("AS received_nat_amount"));
        }

        static Dictionary<string, object> Range()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["date_from"] = "2026-08-01";
            return body;
        }

        static Dictionary<string, object> With(string key, object value)
        {
            Dictionary<string, object> body = Range();
            body[key] = value;
            return body;
        }

        static int Count(string sql)
        {
            int n = 0;
            for (int i = 0; i < sql.Length; i++)
            {
                n += sql[i] == '?' ? 1 : 0;
            }
            return n;
        }

        static void Refused(string name, Dictionary<string, object> body, string field)
        {
            try
            {
                ReportsSaReq.Check(ReportsSaReq.DispatchMatch, body);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400, ex.Field == field || (ex.Field != null && ex.Field.StartsWith(field + ".",
                    StringComparison.Ordinal)));
                return;
            }
            throw new InvalidOperationException("dispatch selftest: " + name);
        }

        static void Expect(string name, params bool[] checks)
        {
            if (!Array.TrueForAll(checks, delegate(bool ok) { return ok; }))
            {
                throw new InvalidOperationException("dispatch selftest: " + name);
            }
        }
    }
}
