using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的生产订单明细 mo_lines 部分（不连库）：参数缺省与边界、366 天上限、状态条件、游标（含日期口径标记）、
    // SQL 的 ? 与参数一一对应且值不拼进 SQL、两种日期口径的连接方式。接线（名单、路由、权限）在 ReportsFamiliesSelfTest。
    internal static class ReportsMoLinesSelfTest
    {
        const string Day = "2026-09-05 00:00:00.000";

        public static void Run()
        {
            CheckParse();
            CheckRefused();
            CheckStatus();
            CheckCursor();
            CheckSql();
        }

        static void CheckParse()
        {
            MoLinesArgs a = ReportsMfgMoLines.Parse(Range());
            Expect("defaults", a.DateField == "create", a.DateTo == "", a.Invs.Length == 0, a.MoCode == null, a.Dept == null,
                a.Statuses.Length == 0, !a.IncludeIssued, a.Cursor == null, a.Limit == 200);
            Dictionary<string, object> body = Range();
            body["date_to"] = "2026-09-30";
            body["date_field"] = "start";
            body["inv"] = new object[] { "9909001" };
            body["mo_code"] = " MO0001 ";
            body["dept"] = "D901";
            body["status"] = new ArrayList(new object[] { "open", "closed", "open" });
            body["include_issued"] = true;
            body["limit"] = 1000;
            a = ReportsMfgMoLines.Parse(body);
            Expect("full", a.DateField == "start", a.DateTo == "2026-09-30", a.Invs.Length == 1, a.MoCode == "MO0001",
                a.Dept == "D901", a.Statuses.Length == 2, a.IncludeIssued, a.Limit == 1000);
            Expect("sub", ReportsMfgReq.SubOf("mo_lines", null) == "MO", ReportsMfgReq.Owns("mo_lines"));
        }

        static void CheckRefused()
        {
            Refused("no date_from", new Dictionary<string, object>(), "date_from");
            Refused("range", With("date_to", "2026-08-31"), "date_from");
            Refused("span", With("date_to", "2027-09-02"), "date_to");
            Refused("date_field", With("date_field", "due"), "date_field");
            Refused("inv empty", With("inv", new object[0]), "inv");
            Refused("mo_code blank", With("mo_code", " "), "mo_code");
            Refused("dept type", With("dept", 901), "dept");
            Refused("status text", With("status", "open"), "status");
            Refused("status empty", With("status", new object[0]), "status");
            Refused("status value", With("status", new object[] { "locked" }), "status");
            Refused("status 4", With("status", new object[] { "open", "open", "open", "open" }), "status");
            Refused("issued text", With("include_issued", "yes"), "include_issued");
            Refused("limit 1001", With("limit", 1001), "limit");
            Refused("limit 0", With("limit", 0), "limit");
        }

        static void CheckStatus()
        {
            Expect("status none", ReportsMfgMoLinesSql.StatusFilter(new string[0]) == "");
            Expect("status open", ReportsMfgMoLinesSql.StatusFilter(new string[] { "open" }) == " AND d.Status IN (3)");
            Expect("status both", ReportsMfgMoLinesSql.StatusFilter(new string[] { "closed", "open" })
                == " AND d.Status IN (3, 4)");
            Expect("status planned", ReportsMfgMoLinesSql.StatusFilter(new string[] { "planned" })
                == " AND (d.Status IS NULL OR d.Status IN (0, 1, 2))");
        }

        static void CheckCursor()
        {
            string byCreate = DescPaging.Encode(Day, 5, 6, ReportsMfgMoLines.FieldMark("create"));
            MoLinesArgs a = ReportsMfgMoLines.Parse(With("after", byCreate));
            Expect("cursor", a.Cursor.Date == Day, a.Cursor.Ids[0] == 5, a.Cursor.Ids[1] == 6);
            Dictionary<string, object> other = With("after", byCreate);
            other["date_field"] = "start";
            Refused("cursor other field", other, "after");
            Refused("cursor garbage", With("after", "!!!"), "after");
            Refused("cursor parts", With("after", DescPaging.Encode(Day, 5, 6)), "after");
            Refused("cursor no date", With("after", DescPaging.Encode("", 5, 6, 1)), "after");
        }

        static void CheckSql()
        {
            MoLinesArgs a = ReportsMfgMoLines.Parse(Range());
            List<object> ps = new List<object>();
            string sql = ReportsMfgMoLinesSql.Page(a, "2026-09-30", ps, null);
            Expect("sql create", Count(sql) == ps.Count, ps.Count == 3, (int)ps[0] == 201,
                sql.Contains("o.CreateDate >= CONVERT(date, ?, 23)"), sql.Contains("LEFT JOIN mom_morder m"),
                !sql.Contains("mom_moallocate"), !sql.Contains("{"), !sql.Contains("2026-09"),
                sql.EndsWith("ORDER BY o.CreateDate, d.MoId, d.MoDId", StringComparison.Ordinal));
            Dictionary<string, object> body = Range();
            body["date_field"] = "start";
            body["inv"] = new object[] { "9909001", "9909002" };
            body["mo_code"] = "MO0001";
            body["dept"] = "D901";
            body["include_issued"] = true;
            body["after"] = DescPaging.Encode(Day, 5, 6, ReportsMfgMoLines.FieldMark("start"));
            a = ReportsMfgMoLines.Parse(body);
            ps = new List<object>();
            sql = ReportsMfgMoLinesSql.Page(a, "2026-09-30", ps, null);
            Expect("sql start", Count(sql) == ps.Count, ps.Count == 12, (string)ps[3] == "9909001", (string)ps[5] == "MO0001",
                (string)ps[6] == "D901", (int)ps[11] == 6, sql.Contains("m.StartDate >= CONVERT(date, ?, 23)"),
                !sql.Contains("LEFT JOIN mom_morder"), sql.Contains("mom_moallocate"), !sql.Contains("D901"),
                sql.EndsWith("ORDER BY m.StartDate, d.MoId, d.MoDId", StringComparison.Ordinal));
        }

        static Dictionary<string, object> Range()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["date_from"] = "2026-09-01";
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
                ReportsMfgReq.Check(ReportsMfgReq.LinesName, body);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400, ex.Field == field || (ex.Field != null && ex.Field.StartsWith(field + ".",
                    StringComparison.Ordinal)));
                return;
            }
            throw new InvalidOperationException("mo lines selftest: " + name);
        }

        static void Expect(string name, params bool[] checks)
        {
            if (!Array.TrueForAll(checks, delegate(bool ok) { return ok; }))
            {
                throw new InvalidOperationException("mo lines selftest: " + name);
            }
        }
    }
}
