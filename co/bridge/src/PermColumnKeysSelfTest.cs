using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest：物理列 → 响应通用键名（PermColumnSql、ListSql.ColumnKeys、PermColumnKeys）。只测纯逻辑，不连库。
    // 新增列表类型或附加列而得不出物理列时 EveryKey 失败：字段权限对它不起作用，要改列表定义的写法或登记在 Computed。
    // 由 PermSelfTest.Run 调用。
    internal static class PermColumnKeysSelfTest
    {
        // 主键、状态、行版本：不是单据字段，不遮。
        static readonly string[] Marks = new string[] { "id", "verified", "closed", "red", "ufts" };

        // 不取自任何列的键：行数；数电号列按账套配置（PermColumnMap.BindTax）。
        static readonly string[] Computed = new string[] { "line_count", TaxInvoiceNo.Alias };

        // U8 没有登记字段权限对象的类型：按操作员全部对象的拒绝字段比对。
        static readonly string[] NoObject = new string[]
        {
            "production_order", "position_adjust", "qm_incoming_inspect", "qm_product_inspect", "qm_other_inspect",
            "qm_incoming_check", "qm_product_check", "qm_other_check", "qm_incoming_reject", "qm_product_reject"
        };

        public static void Run()
        {
            CheckSql();
            EveryType();
            EveryKey();
            EveryMask();
            CheckLoadSame();
            CheckSearch();
            CheckTrace();
            CheckParity();
            CheckArapAudit();
            CheckReports();
            CheckReceipts();
            CheckClean();
        }

        static void CheckSql()
        {
            List<string[]> items = PermColumnSql.Items("TOP (?) h.a AS x, CASE WHEN b.n > 0 AND b.m = N'a, b' THEN 1 ELSE 0 END AS y,"
                + " (SELECT MAX(d.q) FROM t d WHERE d.k = h.k) AS z FROM t h WHERE h.w = 1");
            Expect("sql items", items.Count == 3 && items[0][1] == "x" && items[1][1] == "y" && items[2][1] == "z");
            Expect("sql refs", Names(PermColumnSql.Refs(items[1][0])) == "b.n,b.m," && Names(PermColumnSql.Refs(items[2][0])) == "d.q,");
            Dictionary<string, string> applied = PermColumnSql.Applied(" OUTER APPLY (SELECT COUNT(*) AS n, SUM(d.q) AS qty FROM t d) b");
            Expect("sql applied", applied.Count == 2 && applied["b.qty"] == "SUM(d.q)" && PermColumnSql.Refs(applied["b.n"]).Count == 0);
            Expect("sql empty", PermColumnSql.Items(null).Count == 0 && PermColumnSql.Refs(null).Count == 0 && PermColumnSql.Applied(null).Count == 0);
        }

        // 每个列表类型都登记了字段权限对象，或明确没有。
        static void EveryType()
        {
            foreach (string name in ListKinds.Names())
            {
                bool none = Array.IndexOf(NoObject, name) >= 0;
                Expect("list type object " + name, (PermColumnMap.KeysOfType(name) == null) == none);
            }
            foreach (string name in ReportsTraceMap.KindNames())
            {
                Expect("trace type list " + name, ListKinds.Find(name) != null);
            }
        }

        // 列表定义里每个有内容的键都得出物理列。
        static void EveryKey()
        {
            foreach (string name in ListKinds.Names())
            {
                ListKind kind = ListKinds.Find(name);
                List<string[]> pairs = ListSql.ColumnKeys(kind);
                foreach (string[] item in PermColumnSql.Items(ListSql.FullSelect(kind)))
                {
                    string key = item[1];
                    if (item[0] == "NULL" || Array.IndexOf(Marks, key) >= 0 || Array.IndexOf(Computed, key) >= 0)
                    {
                        continue;
                    }
                    Expect("list key " + name + "." + key, pairs.Exists(delegate(string[] pair) { return pair[1] == key; }));
                }
            }
        }

        // 拒绝任一物理列，列表里读它的键就置空并列在 masked_fields，其他键照给。
        static void EveryMask()
        {
            foreach (string name in ListKinds.Names())
            {
                string[] keys = PermColumnMap.KeysOfType(name);
                if (keys != null && keys.Length == 0)
                {
                    continue;
                }
                foreach (string[] pair in ListSql.ColumnKeys(ListKinds.Find(name)))
                {
                    PermContext p = Denied(keys == null ? "0303" : keys[0], pair[0]);
                    Dictionary<string, object> row = Map("id", 1, "ufts", "5", pair[1], "v");
                    Dictionary<string, object> body = Items(row);
                    Mask(p, Item(Requests.ListPath, name), body);
                    Expect("list mask " + name + "." + pair[1], row[pair[1]] == null && (int)row["id"] == 1 && (string)row["ufts"] == "5"
                        && ((List<string>)body[PermMask.Key]).Contains(pair[1]));
                }
            }
        }

        // vouchers/load：表头按物理列，顶层 code 和 state 按列表键，同一列一并置空；主键和审核状态照给。
        static void CheckLoadSame()
        {
            foreach (string name in ListKinds.Names())
            {
                string[] keys = PermColumnMap.KeysOfType(name);
                string code = ListKinds.Find(name)[ListKind.Code];
                if (keys == null || keys.Length == 0 || !code.StartsWith("h.", StringComparison.Ordinal))
                {
                    continue;
                }
                Dictionary<string, object> state = Map("verified", true, "verifier", "张三");
                Dictionary<string, object> body = Map("id", 1, "code", "R1", "head", Map(code.Substring(2).ToLowerInvariant(), "R1"), "state", state);
                Mask(Denied(keys[0], code.Substring(2)), Item(PermRead.LoadPath, name), body);
                Expect("load code " + name, body["code"] == null && ((Dictionary<string, object>)body["head"]).ContainsValue(null)
                    && (int)body["id"] == 1 && (bool)state["verified"] && (string)state["verifier"] == "张三");
            }
            Dictionary<string, object> checkedBy = Map("verified", true, "verifier", "张三", "verified_at", "2024-01-02");
            PermContext p = Denied("0314", "cVerifyPerson");
            p.Columns["0314"].Add("dVerifyDate");
            Mask(p, Item(PermRead.LoadPath, StockScrap.RecordName), Map("code", "R1", "state", checkedBy));
            Expect("load state", checkedBy["verifier"] == null && checkedBy["verified_at"] == null && (bool)checkedBy["verified"]);
        }

        static void CheckSearch()
        {
            Dictionary<string, object> row = Map("cus_code", "C900001", "partner_name", "示例客户", "code", "S1");
            Mask(Denied("0303", "cCusName"), Item(VoucherSearch.Path, "sale_out"), Items(row));
            Expect("search partner", row["partner_name"] == null && (string)row["cus_code"] == "C900001" && (string)row["code"] == "S1");
        }

        // 追溯的每个节点是一张单据，只按自己的类型遮；请求回显的 type、id 不动。
        static void CheckTrace()
        {
            PermContext p = Denied("0301", "cCode");
            p.Columns["0302"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "dDate" };
            Dictionary<string, object> mine = Map("type", "other_in", "id", 1, "code", "R1", "date", "2024-01-02", "level", 0);
            Dictionary<string, object> other = Map("type", "other_out", "id", 2, "code", "R2", "date", "2024-01-02", "level", 1);
            Dictionary<string, object> trace = Map("type", "other_in", "id", 1, "nodes", new List<object> { mine, other });
            Mask(p, Item(Requests.ReportRoot + ReportsTraceReq.TraceName, null), trace);
            Expect("trace rows", mine["code"] == null && (string)mine["date"] == "2024-01-02" && (string)other["code"] == "R2"
                && other["date"] == null && (int)other["id"] == 2 && (string)trace["type"] == "other_in"
                && string.Join(",", ((List<string>)trace[PermMask.Key]).ToArray()) == "code,date");
        }

        // 一致性校验：单号按列表键遮；违规项按 column 所指的列遮期望值和实际值，其他违规项照给。
        static void CheckParity()
        {
            foreach (string type in new string[] { "sale_order", "dispatch", "sale_invoice" })
            {
                string key = PermColumnMap.KeysOfType(type)[0];
                PermContext p = Denied(key, "cBCode");
                p.Columns[key].Add(ListKinds.Find(type)[ListKind.Code].Substring(2));
                Dictionary<string, object> bank = Map("rule", "P03", "column", "cbcode", "row", "head", "expected", "B1", "actual", "B2");
                Dictionary<string, object> name = Map("rule", "P04", "column", "ccusname", "row", "head", "expected", "甲", "actual", "乙");
                Dictionary<string, object> row = Map("id", 1, "code", "S1", "violations", new List<object> { bank, name });
                Mask(p, Item(SaleParityRoute.Path, type), Items(row));
                Expect("parity " + type, row["code"] == null && (int)row["id"] == 1 && bank["expected"] == null && bank["actual"] == null
                    && (string)bank["column"] == "cbcode" && (string)name["expected"] == "甲" && (string)name["actual"] == "乙");
            }
        }

        // 发票读取的 state：应收、应付审核人和日期按各自的列遮；列名须与读取状态的 SQL 一致。
        static void CheckArapAudit()
        {
            foreach (string[] one in PermColumnMap.ArapAuditColumns)
            {
                string sql = ArapAuditSpec.Of(Kinds.Find(one[0])).StateSql;
                Expect("arap audit sql " + one[0], sql.Contains("h." + one[1] + " as auditor") && sql.Contains("h." + one[2] + ","));
                PermContext p = Denied(PermColumnMap.KeysOfType(one[0])[0], one[1]);
                Dictionary<string, object> state = Map("arap_verified", true, "arap_verifier", "张三", "arap_verified_at", "2024-01-02");
                Mask(p, Item(PermRead.LoadPath, one[0]), Map("state", state));
                Expect("arap verifier " + one[0], state["arap_verifier"] == null && (bool)state["arap_verified"]
                    && (string)state["arap_verified_at"] == "2024-01-02");
                p = Denied(PermColumnMap.KeysOfType(one[0])[0], one[2]);
                Mask(p, Item(LoadMany.Path, one[0]), Items(Map("state", state)));
                Expect("arap verified at " + one[0], state["arap_verified_at"] == null);
            }
        }

        // 报表和库存流水不是单据：只遮金额和单价，通用键名、数量照给。
        static void CheckReports()
        {
            string[] plain = new string[]
            {
                Requests.ReportRoot + ReportsSaReq.SalesOtif, Requests.ReportRoot + ReportsPuReq.Arrival,
                Requests.ReportRoot + ReportsPuReq.Inspection, Requests.ReportRoot + "stock_ledger", Requests.StockMovesPath,
                ListSn.StatePath, ListSn.HistoryPath
            };
            foreach (string path in plain)
            {
                Expect("report plan " + path, PermColumnMap.Plan(Item(path, null)).Count == 0);
            }
            PermContext p = Denied("01", "iSum");
            p.Columns["01"].UnionWith(new string[] { "cCusCode", "iQuantity", "dDate" });
            Dictionary<string, object> row = Map("partner_code", "C900001", "date", "2024-01-02", "shipped_qty", 3, "open_invoice_qty", 1,
                "shipped_amount", 9, "open_receipt", 9);
            Mask(p, Item(Requests.ReportRoot + ReportsSaReq.DispatchMatch, null), Items(row));
            Expect("report dispatch_match", row["shipped_amount"] == null && row["open_receipt"] == null && (int)row["shipped_qty"] == 3
                && (int)row["open_invoice_qty"] == 1 && (string)row["partner_code"] == "C900001" && (string)row["date"] == "2024-01-02");
            row = Map("shipped_qty", 3, "open_receipt", 1130);
            Mask(Denied("01", "iSettleNum"), Item(Requests.ReportRoot + ReportsSaReq.DispatchMatch, null), Items(row));
            Expect("report dispatch_match settled", row["open_receipt"] == null && (int)row["shipped_qty"] == 3);
        }

        // 收付款单和退款：任一金额被拒绝，本币、原币、余额和行金额一并置空。
        static void CheckReceipts()
        {
            foreach (string type in new string[] { "ar_receipt", "ar_refund", "ap_payment", "ap_refund" })
            {
                PermContext p = Denied(PermColumnMap.KeysOfType(type)[0], "iAmount");
                Dictionary<string, object> line = Map("iAmt", 5, "iAmt_f", 5, "iRAmt", 5, "iRAmt_f", 5, "iAmt_s", 2);
                Dictionary<string, object> head = Map("iamount", 5, "iamount_f", 5, "iramount", 5, "iramount_f", 5, "iexchrate", 1);
                Mask(p, Item(PermRead.LoadPath, type), Map("head", head, "lines", new List<object> { line }));
                Expect("receipt load " + type, AllNull(line, "iAmt", "iAmt_f", "iRAmt", "iRAmt_f") && (int)line["iAmt_s"] == 2
                    && AllNull(head, "iamount", "iamount_f", "iramount", "iramount_f") && (int)head["iexchrate"] == 1);
                Dictionary<string, object> row = Map("amount", 5, "amount_fc", 5);
                Mask(p, Item(Requests.ListPath, type), Items(row));
                Expect("receipt list " + type, row["amount"] == null && row["amount_fc"] == null);
            }
        }

        static bool AllNull(Dictionary<string, object> map, params string[] keys)
        {
            return Array.TrueForAll(keys, delegate(string key) { return map.ContainsKey(key) && map[key] == null; });
        }

        // 没有拒绝字段、主管：响应不变，也没有 masked_fields。
        static void CheckClean()
        {
            PermContext super = Denied("0303", "cWhCode");
            super.Supervisor = true;
            foreach (PermContext p in new PermContext[] { new PermContext(), super })
            {
                Dictionary<string, object> row = Map("type", "sale_out", "code", "R1", "wh_code", "W01");
                Dictionary<string, object> body = Items(row);
                int n = Mask(p, Item(Requests.ListPath, "sale_out"), body) + Mask(p, Item(VoucherSearch.Path, "sale_out"), body);
                Expect("clean", n == 0 && body.Count == 1 && row.Count == 3 && (string)row["wh_code"] == "W01");
            }
        }

        static int Mask(PermContext p, WorkItem item, Dictionary<string, object> body)
        {
            return PermMask.Mask(p, item.Path, PermColumnMap.Plan(item), body);
        }

        static PermContext Denied(string key, string column)
        {
            PermContext p = new PermContext();
            p.Columns[key] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            p.Columns[key].Add(column);
            return p;
        }

        static WorkItem Item(string path, string type)
        {
            WorkItem item = new WorkItem();
            item.Path = path;
            item.Body = type == null ? new Dictionary<string, object>() : Map("type", type);
            return item;
        }

        static Dictionary<string, object> Items(params object[] rows)
        {
            return Map("items", new List<object>(rows));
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

        static string Names(List<string[]> refs)
        {
            string text = "";
            foreach (string[] one in refs)
            {
                text = text + one[0] + "." + one[1] + ",";
            }
            return text;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("perm column keys " + name);
            }
        }
    }
}
