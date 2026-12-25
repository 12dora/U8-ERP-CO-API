using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的部分：vouchers/list、vouchers/search 的表体与来源单据筛选，单据追溯的节点和边。只测纯逻辑，不连库。
    internal static class ListFilterSelfTest
    {
        public static void Run()
        {
            LineFilters();
            SourceFilters();
            SourcePerms();
            Refusals();
            Trace();
        }

        static void LineFilters()
        {
            List<object> ps = new List<object>();
            string sql = List("production_order", Map("inventory", "M1", "dep_code", "D901", "wh_code", "01"), ps);
            Expect("mo one exists", sql.Contains(" AND EXISTS (SELECT 1 FROM mom_orderdetail d WHERE d.MoId = h.MoId"
                + " AND d.InvCode = ? AND d.MDeptCode = ? AND d.WhCode = ?)"));
            Expect("mo params", ps.Count == 5 && (string)ps[2] == "M1" && (string)ps[3] == "D901" && (string)ps[4] == "01");
            sql = List("purchase_order", Map("inventory", "M1", "dep_code", "D901"), new List<object>());
            Expect("po head dep", sql.Contains(" AND h.cDepCode = ?")
                && sql.Contains("FROM PO_Podetails d WHERE d.POID = h.POID AND d.cInvCode = ?)"));
            sql = List("qm_incoming_check", Map("inventory", "M1"), new List<object>());
            Expect("head inventory", sql.Contains(" AND h.CINVCODE = ?"));
            Dictionary<string, object> body = Map("type", "production_order", "dept", "D901", "warehouse", "01");
            ps = new List<object>();
            sql = VoucherSearchSql.Build(VoucherSearchArgs.Parse(body), ps, null);
            Expect("search mo place", sql.Contains(" AND d.MDeptCode = ? AND d.WhCode = ?)"));
        }

        static void SourceFilters()
        {
            List<object> ps = new List<object>();
            string sql = List("purchase_in", Map("source_type", "purchase_order", "source_id", 7), ps);
            Expect("source id", sql.Contains(" AND (h.ID IN (SELECT d.ID FROM PO_Podetails u JOIN rdrecords01 d"
                + " ON d.iPOsID=u.ID WHERE u.POID IN (SELECT h.POID FROM PO_Pomain h WHERE h.POID = ?)))"));
            Expect("source skips dedup", !sql.Contains("iArrsId") && (int)ps[2] == 7);
            ps = new List<object>();
            sql = List("other_out", Map("source_type", "transfer", "source_code", "T001"), ps);
            Expect("source code", sql.Contains("WHERE u.ID IN (SELECT h.ID FROM TransVouch h WHERE h.cTVCode = ?))")
                && (string)ps[2] == "T001"
                && sql.Contains("(r.cSource like N'%调拨%' or r.cBusType like N'%调拨%')"));
            sql = List("arrival", Map("source_type", "purchase_order", "source_code", "P001"), new List<object>());
            Expect("source type cond", sql.Contains("ISNULL(x.iBillType,0)=0"));
            sql = List("production_order", Map("source_type", "bom", "source_id", 2), new List<object>());
            Expect("source node cond", sql.Contains("WHERE h.BomId = ? AND h.BomType IN (1, 2))"));
            Expect("bom list standard by default", List("bom", Map("code", "P1"), ps).Contains(" AND h.BomType = 1"));
            Expect("bom list alternate", List("bom", Map("bom_type", 2), ps).Contains(" AND h.BomType = 2"));
            Dictionary<string, object> body = Map("type", "material_out", "source_type", "production_order",
                "source_id", 3);
            sql = VoucherSearchSql.Build(VoucherSearchArgs.Parse(body), new List<object>(), null);
            Expect("search source", sql.Contains("JOIN mom_moallocate a ON a.MoDId=u.MoDId"));
        }

        static void SourcePerms()
        {
            Dictionary<string, object> filter = Map("source_type", "purchase_order", "source_id", 7);
            PermContext p = new PermContext();
            p.Funcs.Add(PermRegistry.ForKey("voucher:purchase_in").Auths[0]);
            try
            {
                Scoped(p, filter, new List<object>());
                Expect("source right required", false);
            }
            catch (BridgeException ex)
            {
                Expect("source right refused", ex.Status == 403);
            }
            p.Funcs.Add(PermRegistry.ForKey("voucher:purchase_order").Auths[0]);
            p.On.Add(PermObj.Vendor);
            p.SetOption(PermModuleOptions.PU, PermObj.Vendor, true);
            List<object> ps = new List<object>();
            string sql = Scoped(p, filter, ps);
            Expect("source records", sql.Contains("FROM PO_Pomain h WHERE h.POID = ? AND 1=0"));
        }

        static string Scoped(PermContext p, Dictionary<string, object> filter, List<object> ps)
        {
            Dictionary<string, object> body = Map("type", "purchase_in");
            body["filter"] = filter;
            WorkContext ctx = new WorkContext();
            ctx.Item = new WorkItem();
            ctx.Item.Path = Requests.ListPath;
            ctx.Item.Body = body;
            ctx.Perm = p;
            return ListSql.Vouchers(ListArgs.Vouchers(body), ps, ctx);
        }

        static void Refusals()
        {
            Refused("no sources", "purchase_requisition", Map("source_type", "sale_order", "source_id", 1), "source_type");
            Refused("wrong source", "purchase_in", Map("source_type", "sale_order", "source_id", 1), "source_type");
            Refused("no key", "purchase_in", Map("source_type", "arrival"), "source_id");
            Refused("both keys", "purchase_in", Map("source_type", "arrival", "source_id", 1, "source_code", "A"),
                "source_id");
            Refused("no type", "purchase_in", Map("source_id", 1), "source_type");
            Refused("bad id", "purchase_in", Map("source_type", "arrival", "source_id", "1"), "source_id");
            Refused("no inventory", "ar_bill", Map("inventory", "M1"), null);
            Refused("no place", "bom", Map("dep_code", "D901"), null);
            Refused("bom type range", "bom", Map("bom_type", 3), null);
            Refused("bom type kind", "sale_order", Map("bom_type", 1), null);
        }

        static void Trace()
        {
            string[] kinds = ReportsTraceMap.KindNames();
            for (int i = 0; i < kinds.Length; i++)
            {
                Expect("trace rule " + kinds[i], PermRegistry.ForKey("voucher:" + kinds[i]) != null);
            }
            for (int i = 0; i < ReportsTraceMapStock.ListNodes.Length; i++)
            {
                Expect("trace node " + i, ReportsTraceMap.Node(ReportsTraceMapStock.ListNodes[i]) != null);
            }
            TraceEdge[] edges = ReportsTraceMap.All();
            for (int i = 0; i < edges.Length; i++)
            {
                Expect("edge ends " + i, ReportsTraceMap.Node(edges[i].From) != null
                    && ReportsTraceMap.Node(edges[i].To) != null);
            }
            Expect("settle state", ReportsTraceMap.Node("purchase_settle").State == "N'unverified'");
            Expect("reject cond", ReportsTraceMap.Node("arrival_reject").Cond == " AND h.iBillType = 2");
            Expect("reject sources", ListSourceFilter.Types(ListKinds.Find("arrival_reject")).Count == 2);
        }

        static string List(string type, Dictionary<string, object> filter, List<object> ps)
        {
            Dictionary<string, object> body = Map("type", type);
            body["filter"] = filter;
            return ListSql.Vouchers(ListArgs.Vouchers(body), ps, null);
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static void Refused(string name, string type, Dictionary<string, object> filter, string field)
        {
            try
            {
                List(type, filter, new List<object>());
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && (field == null || ex.Field == field));
                return;
            }
            Expect(name, false);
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
