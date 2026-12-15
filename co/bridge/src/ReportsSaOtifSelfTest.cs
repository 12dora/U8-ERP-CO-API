using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的销售订单准时交付部分（sales_otif）：登记项、参数解析与拒绝、SQL 的 ? 个数与参数顺序一致、口径片段、
    // 数据权限条件（受控的权限快照，加在 l 上）、行转换（计数、合计、逾期明细）。不连库。
    internal static class ReportsSaOtifSelfTest
    {
        public static void Run()
        {
            Family();
            Values();
            Refused();
            GroupSql();
            OtherSql();
            RuleObjects();
            PermSqlOrder();
            RowItems();
        }

        static void Family()
        {
            Expect("otif owned", ReportsSaReq.Owns("sales_otif"), ReportsSaReq.SubOf("sales_otif", null) == "SA");
            Expect("otif spec", ReportsSaReq.Specs[4][0] == Requests.ReportRoot + "sales_otif",
                Array.IndexOf(ReportsSaReq.Specs[4], "basis") > 0, Array.IndexOf(ReportsSaReq.Specs[4], "overdue_limit") > 0);
            Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>> map =
                new Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>>();
            ReportsSaReq.AddRunners(map);
            Expect("otif runner", map.ContainsKey("sales_otif"));
            ReportsSaReq.Check("sales_otif", With("basis", "out"));
        }

        static void Values()
        {
            SaOtifArgs d = ReportsSaOtif.Parse(With("overdue_limit", 50));
            Expect("otif default", d.Group == "customer", d.Basis == "ship", d.DateTo.Length == 0, d.Customers.Length == 0);
            Dictionary<string, object> body = With("date_to", "2026-09-30");
            body["group_by"] = "none";
            body["basis"] = "out";
            body["overdue_limit"] = 200;
            body["customer"] = new object[] { " C900001 ", "C900001", "C900002" };
            body["inv"] = new object[] { "A0001" };
            SaOtifArgs a = ReportsSaOtif.Parse(body);
            Expect("otif values", a.Group == "none", a.Basis == "out", a.OverdueLimit == 200, a.DateTo == "2026-09-30");
            Expect("otif codes", a.Customers.Length == 2, a.Customers[0] == "C900001", a.Invs.Length == 1);
            Expect("otif material", ReportsSaOtif.Parse(With("group_by", "material")).Group == "material");
        }

        static void Refused()
        {
            Refuse("no date", new Dictionary<string, object>(), "date_from");
            Refuse("date order", With("date_to", "2026-08-31"), "date_from");
            Refuse("group", With("group_by", "inventory"), "group_by");
            Refuse("group array", With("group_by", new object[] { "customer" }), "group_by");
            Refuse("basis", With("basis", "invoice"), "basis");
            Refuse("overdue zero", With("overdue_limit", 0), "overdue_limit");
            Refuse("overdue big", With("overdue_limit", 201), "overdue_limit");
            Refuse("customer text", With("customer", "C900001"), "customer");
            Refuse("inv many", With("inv", new object[21]), "inv");
        }

        static void GroupSql()
        {
            Dictionary<string, object> body = With("date_to", "2026-09-30");
            body["customer"] = new object[] { "C900001", "C900002" };
            body["inv"] = new object[] { "A0001" };
            SaOtifArgs a = ReportsSaOtif.Parse(body);
            List<object> ps = new List<object>();
            string sql = ReportsSaOtifSql.GroupSql(a, "2026-10-15", ps);
            Expect("otif group marks", Marks(sql) == ps.Count, ps.Count == 6, sql.Contains("{PERM}"), !sql.Contains("{FILTER}"),
                !sql.Contains("{WINDOW}"), !sql.Contains("{COL}"), !sql.Contains("{SHIP}"));
            Expect("otif param order", (string)ps[0] == "2026-10-15", (string)ps[1] == "2026-09-01", (string)ps[2] == "2026-09-30",
                (string)ps[3] == "C900001", (string)ps[5] == "A0001", !sql.Contains("d.dPreDate IS NULL AND h.dDate"));
            Expect("otif customer keys", sql.Contains("customer_code"), sql.Contains("JOIN Customer cu"), sql.Contains("WHERE l.dated=1"));
            Expect("otif ship basis", sql.Contains("DispatchLists b"), sql.Contains("bReturnFlag"), sql.Contains("a.bFirst"), sql.Contains("a.cVerifier"),
                sql.Contains("d.iFHQuantity"), !sql.Contains("rdrecords32"));
            Expect("otif buckets", sql.Contains("f.fs IS NULL AND d.dPreDate<o.asof THEN 1 ELSE 0 END overdue"),
                sql.Contains("f.fs IS NULL AND d.dPreDate>=o.asof THEN 1 ELSE 0 END not_due"), sql.Contains("d.dPreDate IS NOT NULL AND f.fs IS NOT NULL AND f.qd>=d.iQuantity"),
                sql.Contains("SUM(t.oq) qd"), !sql.Contains("t.dt<=CONVERT(date, d.dPreDate)"),
                sql.Contains("(c.closed=0 OR f.fs IS NOT NULL)"), sql.Contains("h.cVerifier"));
            a.Group = "material";
            a.Basis = "out";
            string byInv = ReportsSaOtifSql.GroupSql(a, "2026-10-15", new List<object>());
            Expect("otif material sql", byInv.Contains("inv_code"), byInv.Contains("GROUP BY l.cInvCode"),
                byInv.Contains("rdrecords32 s"), byInv.Contains("r.cHandler"), byInv.Contains("d.foutquantity"),
                byInv.Contains("JOIN DispatchList a ON a.DLID=b.DLID AND ISNULL(a.bReturnFlag, 0)=0"));
        }

        static void OtherSql()
        {
            SaOtifArgs a = ReportsSaOtif.Parse(With("overdue_limit", 30));
            List<object> op = new List<object>();
            string overdue = ReportsSaOtifSql.OverdueSql(a, "2026-10-15", op);
            Expect("otif overdue marks", Marks(overdue) == op.Count, op.Count == 3, (int)op[2] == 30, overdue.Contains("l.overdue=1"),
                overdue.EndsWith("ORDER BY l.due, l.so_code, l.line_id", StringComparison.Ordinal));
            List<object> tp = new List<object>();
            string totals = ReportsSaOtifSql.TotalsSql(a, "2026-10-15", tp);
            Expect("otif totals marks", Marks(totals) == tp.Count, tp.Count == 3, totals.Contains("no_due_date"),
                totals.Contains("d.dPreDate IS NULL AND h.dDate>="));
        }

        // 权限规则：五个对象，都按明细行 l 的同名列、都必需（空值不放行）。
        static void RuleObjects()
        {
            PermRule rule = PermRegistry.ForKey("report:sales_otif");
            string[][] want = new string[][]
            {
                new string[] { PermObj.Customer, "cCusCode" }, new string[] { PermObj.Department, "cDepCode" },
                new string[] { PermObj.Person, "cPersonCode" }, new string[] { PermObj.SaleType, "cSTCode" },
                new string[] { PermObj.Inventory, "cInvCode" }
            };
            Expect("otif rule", rule != null, rule != null && rule.Objs.Length == want.Length,
                rule != null && Array.IndexOf(rule.Auths, "SA030105_01") >= 0);
            for (int i = 0; rule != null && i < want.Length; i++)
            {
                PermObj o = rule.Objs[i];
                Expect("otif rule obj " + want[i][0], o.Obj == want[i][0], o.Column == want[i][1], o.Mode == PermObj.Head, !o.Optional);
            }
        }

        // 受控的客户、存货权限加在 l 上：? 个数与参数一致，权限参数在最后（逾期明细的 limit 之后）。
        static void PermSqlOrder()
        {
            PermRule rule = PermRegistry.ForKey("report:sales_otif");
            PermContext p = new PermContext();
            p.Acc = "801";
            p.Operator = "op001";
            p.On.Add(PermObj.Customer);
            p.On.Add(PermObj.Inventory);
            p.SetOption(PermModuleOptions.SA, PermObj.Customer, true);
            p.SetOption(PermModuleOptions.SA, PermObj.Inventory, true);
            p.Codes[PermObj.Customer] = new HashSet<string>(new string[] { "C900001" }, StringComparer.OrdinalIgnoreCase);
            p.Codes[PermObj.Inventory] = new HashSet<string>(new string[] { "A0001" }, StringComparer.OrdinalIgnoreCase);
            SaOtifArgs a = ReportsSaOtif.Parse(With("customer", new object[] { "C900002" }));
            List<object> tp = new List<object>();
            string totals = Perm(ReportsSaOtifSql.TotalsSql(a, "2026-10-15", tp), tp, p, rule);
            List<object> gp = new List<object>();
            string groups = Perm(ReportsSaOtifSql.GroupSql(a, "2026-10-15", gp), gp, p, rule);
            List<object> op = new List<object>();
            string overdue = Perm(ReportsSaOtifSql.OverdueSql(a, "2026-10-15", op), op, p, rule);
            Expect("otif perm totals", Marks(totals) == tp.Count, tp.Count == 6, (string)tp[3] == "C900002", Tail(tp, "C900001", "A0001"));
            Expect("otif perm groups", Marks(groups) == gp.Count, gp.Count == 5, Tail(gp, "C900001", "A0001"));
            Expect("otif perm overdue", Marks(overdue) == op.Count, op.Count == 6, (int)op[3] == 50, Tail(op, "C900001", "A0001"));
            Expect("otif perm columns", overdue.Contains(" AND l.cCusCode IN (?)"), overdue.Contains(" AND l.cInvCode IN (?)"),
                !overdue.Contains("{PERM}"), overdue.IndexOf("l.cInvCode IN", StringComparison.Ordinal)
                    < overdue.IndexOf(" ORDER BY l.due", StringComparison.Ordinal));
        }

        static string Perm(string sql, List<object> ps, PermContext p, PermRule rule)
        {
            StringBuilder perm = new StringBuilder();
            PermSql.AppendRule(perm, ps, p, rule, "l");
            return sql.Replace("{PERM}", perm.ToString());
        }

        static bool Tail(List<object> ps, string customer, string inv)
        {
            return ps.Count >= 2 && (string)ps[ps.Count - 2] == customer && (string)ps[ps.Count - 1] == inv;
        }

        static void RowItems()
        {
            Dictionary<string, object> row = Row("customer_code", "C900001", "customer_name", "客户甲", "inv_code", "A0001",
                "lines", "10", "shipped_lines", "8", "on_time", "6", "late", "2", "in_full_on_time", "5", "open_overdue", "1",
                "not_due", "1", "no_due_date", "3");
            Dictionary<string, object> cus = ReportsSaOtif.Group(row, true);
            Expect("group customer", (string)cus["customer_code"] == "C900001", !cus.ContainsKey("inv_code"),
                (int)cus["lines"] == 10, (int)cus["in_full_on_time"] == 5, !cus.ContainsKey("no_due_date"));
            Dictionary<string, object> inv = ReportsSaOtif.Group(row, false);
            Expect("group material", (string)inv["inv_code"] == "A0001", !inv.ContainsKey("customer_code"), inv["unit"] == null);
            Dictionary<string, object> totals = ReportsSaOtif.Totals(row);
            Expect("totals", totals.Count == 8, (int)totals["no_due_date"] == 3, (int)totals["open_overdue"] == 1);
            Dictionary<string, object> empty = ReportsSaOtif.Totals(null);
            Expect("totals empty", (int)empty["lines"] == 0, (int)empty["no_due_date"] == 0);
            Dictionary<string, object> over = ReportsSaOtif.OverdueItem(Row("so_code", "DEMO-001", "so_date", "2026-09-01",
                "customer_name", "客户甲", "inv_code", "A0001", "qty", "12.0000000000", "shipped_qty", "4.5",
                "due_date", "2026-09-20", "days_overdue", "25"));
            Expect("overdue item", (string)over["so_code"] == "DEMO-001", (decimal)over["qty"] == 12m, (decimal)over["shipped_qty"] == 4.5m,
                (string)over["due_date"] == "2026-09-20", (int)over["days_overdue"] == 25, over["unit"] == null);
        }

        static void Refuse(string name, Dictionary<string, object> body, string field)
        {
            try
            {
                ReportsSaReq.Check("sales_otif", body);
            }
            catch (BridgeException ex)
            {
                Expect("refuse " + name, ex.Status == 400, ex.Field == field);
                return;
            }
            throw new InvalidOperationException("sales otif selftest refuse " + name);
        }

        static int Marks(string sql)
        {
            int count = 0;
            for (int i = 0; i < sql.Length; i++)
            {
                if (sql[i] == '?')
                {
                    count++;
                }
            }
            return count;
        }

        // 带必填的 date_from 再加一个字段。
        static Dictionary<string, object> With(string key, object value)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["date_from"] = "2026-09-01";
            body[key] = value;
            return body;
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

        static void Expect(string name, params bool[] checks)
        {
            if (!Array.TrueForAll(checks, delegate(bool ok) { return ok; }))
            {
                throw new InvalidOperationException("sales otif selftest " + name);
            }
        }
    }
}
