using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的采购读报表权限部分：入库行的仓库按库存管理控制，待检队列按种类、阶段沿用报检单 / 检验单的规则。不连库。
    internal static class PuListPermSelfTest
    {
        public static void Run()
        {
            ReceiptWarehouse();
            Queues();
        }

        static void ReceiptWarehouse()
        {
            string[] keys = new string[]
            {
                "report:purchase_price_history:receipt", "report:unbilled_receipts", "report:purchase_receipts_daily"
            };
            foreach (string key in keys)
            {
                Expect(key + " warehouse on", Has(Where(key, "ST"), "x.cWhCode IN (?)"));
                Expect(key + " warehouse off", !Has(Where(key, null), "cWhCode"));
            }
            Expect("order no warehouse", !Has(Where("report:purchase_price_history:order", "ST"), "cWhCode"));
        }

        static void Queues()
        {
            string[][] cases = new string[][]
            {
                new string[] { "incoming", "declare", "QM02010101", "qm_incoming_inspect" },
                new string[] { "incoming", "check", "QM02010101", "qm_incoming_inspect" },
                new string[] { "incoming", "receipt", "QM02010201", "qm_incoming_check" },
                new string[] { "product", "declare", "QM02020101", "qm_product_inspect" },
                new string[] { "product", "check", "QM02020101", "qm_product_inspect" },
                new string[] { "product", "receipt", "QM02020201", "qm_product_check" }
            };
            foreach (string[] c in cases)
            {
                string name = c[0] + " " + c[1];
                WorkItem item = new WorkItem();
                item.Path = Requests.ReportRoot + ReportsPuReq.Inspection;
                item.Body = new Dictionary<string, object>();
                item.Body["kind"] = c[0];
                item.Body["stage"] = c[1];
                PermRule rule = PermRegistry.Find(item);
                PermRule voucher = PermRegistry.ForKey("voucher:" + c[3]);
                Expect(name + " key", rule != null && rule.Key == "report:inspection_pending:" + c[0] + ":" + c[1]);
                Expect(name + " auth", rule.Auths.Length == 1 && rule.Auths[0] == c[2] && voucher.Auths[0] == c[2]);
                Expect(name + " objects", Same(rule, voucher));
                Expect(name + " warehouse", Has(Where(rule.Key, "QM"), "x.CWHCODE IN (?)"));
            }
        }

        // 报表规则与单据规则的对象一一对应（同对象、列、可空、模块），且都按行判断。
        static bool Same(PermRule rule, PermRule voucher)
        {
            if (rule.Objs.Length != voucher.Objs.Length)
            {
                return false;
            }
            for (int i = 0; i < rule.Objs.Length; i++)
            {
                PermObj a = rule.Objs[i];
                PermObj b = voucher.Objs[i];
                if (a.Mode != PermObj.Head || a.Obj != b.Obj || a.Column != b.Column || a.Optional != b.Optional
                    || a.Module != b.Module)
                {
                    return false;
                }
            }
            return true;
        }

        // 只开仓库账套开关、只授权仓库 01；module 非空时打开该模块的仓库选项。
        static string Where(string key, string module)
        {
            PermContext p = new PermContext();
            p.On.Add(PermObj.Warehouse);
            p.Codes[PermObj.Warehouse] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            p.Codes[PermObj.Warehouse].Add("01");
            if (module == "ST")
            {
                p.SetOption(module, PermObj.Warehouse, true);
            }
            if (module == null)
            {
                p.SetOption("ST", PermObj.Warehouse, false);
            }
            StringBuilder sql = new StringBuilder();
            PermSql.AppendRule(sql, new List<object>(), p, PermRegistry.ForKey(key), "x");
            return sql.ToString();
        }

        static bool Has(string sql, string part)
        {
            return sql.IndexOf(part, StringComparison.Ordinal) >= 0;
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
