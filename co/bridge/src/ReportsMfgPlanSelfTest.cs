using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的生产计划类报表部分（不连库）：mo_allocations 参数、SQL 占位符、缺料按需求日期累计；material_check 参数、
    // 按用料需求展开（损耗、固定用量、副产品、虚拟件）、合计和缺料。
    internal static class ReportsMfgPlanSelfTest
    {
        public static void Run()
        {
            CheckAllocParse();
            CheckAllocSql();
            CheckSupplySql();
            CheckQueue();
            CheckMaterialParse();
            CheckExplode();
            CheckPhantoms();
            CheckSlashCodes();
            Expect("supply cutoff", ReportsStockSupply.Cutoff("2026-09-30") == "2026-09-30",
                ReportsStockSupply.Cutoff("9999-12-31") == "9999-12-30");
        }

        // 虚拟件 V 只有副产品：不当成子件；没有清单的虚拟件 N 照计；一长串虚拟件到上限标 truncated。
        static void CheckPhantoms()
        {
            ExplodeWalk w = new ExplodeWalk();
            Kids(w, "P1", Line("V", 1m, 1m, "wip_type", 4), Line("N", 2m, 1m, "wip_type", 4));
            Kids(w, "V", Line("C", 1m, 1m, "byproduct_flag", "True"));
            Kids(w, "N");
            Explode(w, "P1", 100);
            Expect("byproduct phantom", w.Nodes.Count == 1, w.Nodes[0].Comp == "N", !w.Truncated);
            // 清单生效而子件都已失效的虚拟件同样不计自己。
            w = new ExplodeWalk();
            Kids(w, "P", Line("X", 1m, 1m, "wip_type", 4), Line("N", 1m, 1m));
            Kids(w, "X");
            w.Boms.Add("X");
            Explode(w, "P", 100);
            Expect("expired phantom", w.Nodes.Count == 1, w.Nodes[0].Comp == "N");
            w = new ExplodeWalk();
            for (int i = 0; i < 20000; i++)
            {
                Kids(w, "V" + i, Line("V" + (i + 1), 1m, 1m, "wip_type", 4));
            }
            Kids(w, "V20000", Line("D", 1m, 1m));
            Kids(w, "D");
            Explode(w, "V0", 5000);
            Expect("phantom chain bounded", w.Truncated, w.Nodes.Count == 0);
            Explode(w, "V19990", 5000);
            Expect("phantom chain through", !w.Truncated, w.Nodes.Count == 1, w.Nodes[0].Comp == "D",
                (int)w.Nodes[0].Item["level"] == 1);
        }

        // 编码含 "/" 时不能把另一个编码当成环；真正的环仍然不展开。
        static void CheckSlashCodes()
        {
            ExplodeWalk w = new ExplodeWalk();
            Kids(w, "A/B", Line("B", 1m, 1m), Line("a/b", 1m, 1m));
            Kids(w, "B");
            Explode(w, "A/B", 100);
            Expect("slash code", w.Nodes.Count == 1, w.Nodes[0].Comp == "B", w.Nodes[0].Path == "");
        }

        static void Explode(ExplodeWalk w, string parent, int limit)
        {
            PlanItem item = new PlanItem();
            item.Inv = parent;
            item.Qty = 1m;
            w.Ask = ReportsMfgMaterial.Ask(item, "2026-09-01", 1);
            w.Ask.Limit = limit;
            w.Nodes.Clear();
            w.Phantoms = 0;
            w.Truncated = false;
            ReportsBom.Run(w);
        }

        static void CheckAllocParse()
        {
            MoAllocArgs a = ReportsMfgAlloc.Parse(new Dictionary<string, object>());
            Expect("alloc defaults", a.DateField == "demand", a.DateFrom == "", a.Comps.Length == 0, a.MoClass == null,
                !a.IncludeStock, !a.OnlyOpen, a.Cursor == null, a.Limit == 200);
            string cursor = DescPaging.Encode("2026-09-05 00:00:00.000", 7, 3);
            Expect("alloc cursor", ReportsMfgAlloc.Parse(Map("after", cursor)).Cursor.Ids[0] == 7);
            Refused("cursor other field", ReportsMfgAlloc.Name, Map("after", cursor, "date_field", "create"), "after");
            Refused("alloc range", ReportsMfgAlloc.Name, Map("date_from", "2026-09-02", "date_to", "2026-09-01"), "date_from");
            Refused("only_short", ReportsMfgAlloc.Name, Map("only_short", true), "only_short");
            Refused("stock_wh", ReportsMfgAlloc.Name, Map("stock_wh", new object[] { "W01" }), "stock_wh");
            Refused("mo_class", ReportsMfgAlloc.Name, Map("mo_class", "rework"), "mo_class");
            Refused("lines mo_class", ReportsMfgReq.LinesName, Map("date_from", "2026-09-01", "mo_class", 1), "mo_class");
            Expect("alloc sub", ReportsMfgReq.SubOf(ReportsMfgAlloc.Name, null) == "MO",
                ReportsMfgReq.SubOf(ReportsMfgMaterial.Name, null) == "MO");
        }

        static void CheckAllocSql()
        {
            MoAllocArgs a = ReportsMfgAlloc.Parse(Map("date_from", "2026-09-01", "date_to", "2026-09-30",
                "comp", new object[] { "9909001", "9909002" }, "wh", "W01", "mo_class", "nonstandard",
                "status", new object[] { "open" }, "only_open", true));
            List<object> ps = new List<object>();
            DescCursor after = DescPaging.Parse(DescPaging.Encode("2026-09-05 00:00:00.000", 7, 3), 2);
            string sql = ReportsMfgAllocSql.Page(a, after, 201, ps, null);
            Expect("alloc sql", Count(sql) == ps.Count, ps.Count == 9, (int)ps[0] == 201, !sql.Contains("{"),
                sql.Contains("d.MoClass = 2"), sql.Contains("d.Status IN (3)"), sql.Contains("a.IssQty, 0)"),
                !sql.Contains("W01"), sql.Contains("COALESCE(a.StartDemDate, m.StartDate, o.CreateDate)"),
                sql.EndsWith(", a.AllocateId", StringComparison.Ordinal));
            List<object> lines = new List<object>();
            MoLinesArgs l = ReportsMfgMoLines.Parse(Map("date_from", "2026-09-01", "wh", "W01", "mo_class", "standard"));
            sql = ReportsMfgMoLinesSql.Page(l, "2026-09-30", lines, null);
            Expect("lines filters", Count(sql) == lines.Count, lines.Count == 4, sql.Contains("d.WhCode=?"),
                sql.Contains("d.MoClass = 1"), ReportsMfgMoLines.ClassText(2) == "nonstandard", ReportsMfgMoLines.ClassText(0) == null);
        }

        static void CheckSupplySql()
        {
            StockForecastArgs a = new StockForecastArgs();
            a.Inv = new string[] { "9909001", "9909002" };
            a.Wh = new string[] { "W01" };
            List<object> ps = new List<object>();
            string sql = ReportsStockForecastSql.OnHand(null, a, ps);
            Expect("on hand sql", Count(sql) == ps.Count, ps.Count == 3, !sql.Contains("{"), sql.Contains("fStopQuantity"));
            ps = new List<object>();
            sql = ReportsStockForecastSql.Ledger(null, a, "2026-09-30", new bool[] { true, true }, ps);
            Expect("ledger sql", Count(sql) == ps.Count, ps.Count == 4, !sql.Contains("{"), sql.Contains("a.AllocateId"),
                sql.Contains("GROUP BY x.cInvCode, CONVERT(varchar(10), x.dt, 23), x.kind, x.rid"));
        }

        // 现存量 10，在途 5（09-10），销售占用 2（09-01）；子件未领三行：09-05 的 8（行 2）、09-05 的 6（行 9）、09-20 的 4（行 1）。
        static void CheckQueue()
        {
            Supply s = new Supply();
            s.OnHand = 10m;
            Event(s, "2026-09-10", "po", 0, 5m, 0m);
            Event(s, "2026-09-01", "so", 0, 0m, 2m);
            Event(s, "2026-09-05", "mo_alloc", 9, 0m, 6m);
            Event(s, "2026-09-05", "mo_alloc", 2, 0m, 8m);
            Event(s, "2026-09-20", "mo_alloc", 1, 0m, 4m);
            Expect("queue first", Shortage(s, 2, "2026-09-05", 8m).Equals(0m));
            Expect("queue second", Shortage(s, 9, "2026-09-05", 6m).Equals(6m));
            Expect("queue after supply", Shortage(s, 1, "2026-09-20", 4m).Equals(4m));
            Expect("not counted", Shortage(s, 50, "2026-09-05", 3m) == null, Shortage(s, 50, "2026-09-05", 0m).Equals(0m));
            Expect("no stock view", Shortage(null, 2, "2026-09-05", 8m) == null);
        }

        static object Shortage(Supply s, int rid, string date, decimal remaining)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["remaining"] = remaining;
            item["demand_date"] = date;
            ReportsMfgAlloc.AddStock(item, s, rid);
            return item["shortage"];
        }

        static void Event(Supply s, string date, string kind, int rid, decimal qin, decimal qout)
        {
            Dictionary<string, object> row = Map("d", date, "kind", kind, "rid", rid, "qin", qin, "qout", qout);
            ReportsStockSupply.Add(s, row);
        }

        static void CheckMaterialParse()
        {
            object[] one = new object[] { Map("inv", "P1", "qty", 100) };
            MaterialArgs a = ReportsMfgMaterial.Parse(Map("items", new ArrayList(one)));
            Expect("material defaults", a.Items.Count == 1, a.Items[0].Qty == 100m, a.Levels == 1, a.AsOf == "", a.DateTo == "");
            string name = ReportsMfgMaterial.Name;
            Refused("no items", name, new Dictionary<string, object>(), "items");
            Refused("empty items", name, Map("items", new object[0]), "items");
            Refused("item shape", name, Map("items", new object[] { Map("inv", "P1") }), "items");
            Refused("item qty", name, Map("items", new object[] { Map("inv", "P1", "qty", 0) }), "items");
            Refused("levels", name, Map("items", one, "levels", 11), "levels");
        }

        // P1：A 用量 2（子件损耗 10%），B 固定用量 3，C 副产品，V 虚拟件 1（下级 D 用量 4）；母件损耗 20%。A 的下级 E 用量 1/2。
        static void CheckExplode()
        {
            ExplodeWalk w = new ExplodeWalk();
            Kids(w, "P1", Line("A", 2m, 1m, "comp_scrap", 10m, "parent_scrap", 20m), Line("B", 3m, 1m, "fv_flag", "False",
                "parent_scrap", 20m), Line("C", 1m, 1m, "byproduct_flag", "True"), Line("V", 1m, 1m, "wip_type", 4));
            Kids(w, "V", Line("D", 4m, 1m));
            Kids(w, "A", Line("E", 1m, 2m));
            Kids(w, "B");
            Kids(w, "D");
            Kids(w, "E");
            PlanItem item = new PlanItem();
            item.Inv = "P1";
            item.Qty = 100m;
            w.Ask = ReportsMfgMaterial.Ask(item, "2026-09-01", 2);
            ReportsBom.Run(w);
            Dictionary<string, MaterialNeed> needs = new Dictionary<string, MaterialNeed>();
            ReportsMfgMaterial.Sum(needs, w.Nodes);
            Expect("explode set", needs.Count == 4, !needs.ContainsKey("C"), !needs.ContainsKey("V"), !w.Truncated);
            Expect("explode qty", needs["A"].Required == 275m, needs["B"].Required == 3m, needs["D"].Required == 400m,
                needs["E"].Required == 137.5m);
            Expect("explode levels", needs["D"].Level == 1, needs["E"].Level == 2, needs["A"].Expanded, !needs["E"].Expanded);
            Supply s = new Supply();
            s.OnHand = 100m;
            Event(s, "2026-09-03", "po", 0, 50m, 0m);
            Event(s, "2026-09-02", "mo_alloc", 4, 0m, 30m);
            Event(s, "2026-10-01", "so", 0, 0m, 70m);
            Dictionary<string, object> row = ReportsMfgMaterial.Item(needs["A"], s, "2026-09-30");
            Expect("material row", (decimal)row["on_the_way"] == 50m, (decimal)row["demand"] == 30m,
                (decimal)row["available"] == 120m, (decimal)row["shortage"] == 155m);
            Expect("material hidden", ReportsMfgMaterial.Item(needs["A"], null, "2026-09-30")["shortage"] == null);
        }

        static void Kids(ExplodeWalk w, string parent, params Dictionary<string, object>[] rows)
        {
            w.Children[parent] = new List<Dictionary<string, object>>(rows);
            if (rows.Length > 0)
            {
                w.Boms.Add(parent);
            }
        }

        static Dictionary<string, object> Line(string comp, decimal n, decimal d, params object[] extra)
        {
            Dictionary<string, object> row = Map(extra);
            row["comp_inv"] = comp;
            row["qty_n"] = n;
            row["qty_d"] = d;
            return row;
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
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

        static void Refused(string label, string name, Dictionary<string, object> body, string field)
        {
            try
            {
                ReportsMfgReq.Check(name, body);
            }
            catch (BridgeException ex)
            {
                Expect(label, ex.Status == 400, ex.Field != null && ex.Field.StartsWith(field, StringComparison.Ordinal));
                return;
            }
            throw new InvalidOperationException("mfg plan selftest: " + label);
        }

        static void Expect(string name, params bool[] checks)
        {
            if (!Array.TrueForAll(checks, delegate(bool ok) { return ok; }))
            {
                throw new InvalidOperationException("mfg plan selftest: " + name);
            }
        }
    }
}
