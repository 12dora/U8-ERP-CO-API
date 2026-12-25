using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest：查询条件与字段权限（PermFilter）。只测纯逻辑，不连库。由 PermSelfTest.Run 调用。
    internal static class PermFilterSelfTest
    {
        public static void Run()
        {
            EveryListFilter();
            CheckList();
            CheckSearch();
            CheckOrder();
            CheckReports();
            CheckAllowed();
        }

        // 每个列表类型能用的文本、日期、表体筛选键：拒绝它比较的物理列，列表和搜索都拒绝。
        static void EveryListFilter()
        {
            string[] keys = new string[]
            {
                "code", "cus_code", "ven_code", "wh_code", "dep_code", "person_code", "maker", "date_from", "inventory"
            };
            foreach (string name in ListKinds.Names())
            {
                ListKind kind = ListKinds.Find(name);
                string[] objects = PermColumnMap.KeysOfType(name);
                if (objects != null && objects.Length == 0)
                {
                    continue;
                }
                foreach (string key in keys)
                {
                    string column = ColumnOf(kind, key);
                    if (column == null)
                    {
                        continue;
                    }
                    PermContext p = Denied(objects == null ? "0303" : objects[0], column);
                    WorkItem item = Item(Requests.ListPath, "type", name, "filter", Map(key, "x"));
                    Refused("list " + name + "." + key, p, item, "filter." + key);
                }
            }
        }

        // 筛选键在该类型里比较的物理列；不支持或不是单据列时 null。
        static string ColumnOf(ListKind kind, string key)
        {
            string line = ListLineFilters.Column(kind, key);
            if (line != null)
            {
                return PermColumnSql.Refs(line)[0][1];
            }
            string listKey = key == "date_from" ? "doc_date" : key;
            string[] pair = ListSql.ColumnKeys(kind).Find(delegate(string[] one) { return one[1] == listKey; });
            return pair == null ? null : pair[0];
        }

        static void CheckList()
        {
            PermContext p = Denied("0303", "cWhCode");
            Refused("list wh", p, Item(Requests.ListPath, "type", "sale_out", "filter", Map("wh_code", "W01")), "filter.wh_code");
            Allowed("list other filter", p, Item(Requests.ListPath, "type", "sale_out", "filter",
                Map("code", "R1", "wh_code", null, "verified", false)));
            Allowed("list other type", p, Item(Requests.ListPath, "type", "other_in", "filter", Map("wh_code", "W01")));
            PermContext source = Denied("17", "cSOCode");
            Refused("list source code", source, Item(Requests.ListPath, "type", "dispatch", "filter",
                Map("source_type", "sale_order", "source_code", "S1")), "filter.source_code");
            Allowed("list source id", source, Item(Requests.ListPath, "type", "dispatch", "filter",
                Map("source_type", "sale_order", "source_id", 1)));
        }

        static void CheckSearch()
        {
            PermContext p = Denied("0303", "cCusCode");
            p.Columns["0303"].UnionWith(new string[] { "cCode", "cDepCode" });
            string[][] cases = new string[][]
            {
                new string[] { "code_like", "R" }, new string[] { "partner", "C900001" }, new string[] { "dept", "D901" }
            };
            foreach (string[] one in cases)
            {
                Refused("search " + one[0], p, Item(VoucherSearch.Path, "type", "sale_out", one[0], one[1]), one[0]);
            }
            Allowed("search warehouse", p, Item(VoucherSearch.Path, "type", "sale_out", "warehouse", "W01", "closed", false));
        }

        static void CheckOrder()
        {
            PermContext p = Denied("0303", "dDate");
            Refused("search desc", p, Item(VoucherSearch.Path, "type", "sale_out", "order", "desc"), "order");
            Allowed("search asc", p, Item(VoucherSearch.Path, "type", "sale_out", "order", "asc"));
            Allowed("list no order", p, Item(Requests.ListPath, "type", "sale_out"));
        }

        // 报表、流水的通用键名不遮，也可以按它筛选和翻页；按看不见的金额筛选仍拒绝。
        static void CheckReports()
        {
            string match = Requests.ReportRoot + ReportsSaReq.DispatchMatch;
            PermContext p = Denied("01", "iSum");
            Refused("dispatch_match open_only", p, Item(match, "open_only", true), "open_only");
            Refused("dispatch_match open_only settled", Denied("01", "iSettleNum"), Item(match, "open_only", true), "open_only");
            Allowed("dispatch_match all", p, Item(match, "open_only", false));
            PermContext other = Denied("01", "cCusCode");
            other.Columns["01"].UnionWith(new string[] { "dDate", "iQuantity" });
            Allowed("dispatch_match partner", other, Item(match, "partner", "C900001", "open_only", true));
            PermContext order = Denied("17", "dDate");
            string exec = Requests.ReportRoot + ReportsTraceReq.ExecName;
            Allowed("execution desc", order, Item(exec, "type", "sale_order", "order", "desc"));
            PermContext wh = Denied("0301", "cWhCode");
            Allowed("ledger wh", wh, Item(Requests.ReportRoot + "stock_ledger", "inv", "M1", "wh", "W01"));
            Allowed("moves wh", wh, Item(Requests.StockMovesPath, "wh", "W01"));
            Allowed("serials wh", wh, Item(ListSn.StatePath, "wh", "W01"));
        }

        // 没有拒绝字段、主管、单张读取：不拒绝。
        static void CheckAllowed()
        {
            PermContext super = Denied("0303", "cWhCode");
            super.Supervisor = true;
            WorkItem item = Item(Requests.ListPath, "type", "sale_out", "filter", Map("wh_code", "W01"));
            Allowed("supervisor", super, item);
            Allowed("no denied", new PermContext(), item);
            Allowed("load by id", Denied("0303", "cCode"), Item(PermRead.LoadPath, "type", "sale_out", "code", "R1"));
        }

        static void Refused(string name, PermContext p, WorkItem item, string field)
        {
            try
            {
                PermFilter.Check(p, item);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 403 && ex.Code == "no_permission" && ex.Field == field);
                return;
            }
            Expect(name, false);
        }

        static void Allowed(string name, PermContext p, WorkItem item)
        {
            try
            {
                PermFilter.Check(p, item);
            }
            catch (BridgeException ex)
            {
                throw new InvalidOperationException("perm filter " + name + " " + ex.Field);
            }
        }

        static PermContext Denied(string key, string column)
        {
            PermContext p = new PermContext();
            p.Columns[key] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            p.Columns[key].Add(column);
            return p;
        }

        static WorkItem Item(string path, params object[] body)
        {
            WorkItem item = new WorkItem();
            item.Path = path;
            item.Body = Map(body);
            return item;
        }

        static Dictionary<string, object> Map(params object[] kv)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2)
            {
                map[(string)kv[i]] = kv[i + 1];
            }
            return map;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("perm filter " + name);
            }
        }
    }
}
