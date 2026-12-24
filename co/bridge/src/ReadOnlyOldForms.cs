using System;
using System.Collections.Generic;

namespace U8Co
{
    // readOnlyExceptions 的旧写法（type、op 加 voucher 或 archives）→ 操作 id。内容固定、长期有效，与 API 同一份；新的开放一律用 open 写 id。
    // 顺序就是配置出错时列出可用值的顺序。
    internal static class ReadOnlyOldForms
    {
        internal const string Archives = "archives";
        internal const string Vouchers = "vouchers";
        internal const string Workflow = "workflow";
        internal const string Arap = "arap";
        internal static readonly string[] Types = new string[] { Archives, Vouchers, Workflow, Arap };

        // Heads：id 冒号之前的部分。Tails：配置里的 voucher / archives 值 → id 冒号之后的部分；没有类型的路由为 null。
        sealed class Row
        {
            public string Type;
            public string Op;
            // 只有一种单据类型，配置可省 voucher。
            public bool Fixed;
            public string[] Heads;
            public string[] Kinds;
            public Dictionary<string, string[]> Tails;
        }

        const string QmKinds = "qm_incoming_check qm_product_check qm_incoming_reject qm_product_reject";
        static readonly List<Row> Rows = Build();

        static List<Row> Build()
        {
            List<Row> rows = new List<Row>();
            foreach (string op in ArcCustomerOps.Ops)
            {
                rows.Add(Make(Archives, op, "archives/" + op, null));
            }
            rows.Add(Make(Archives, "create", "archives/create", "district_class customer inventory"));
            rows.Add(Make(Archives, "delete", "archives/delete", "district_class"));
            AddVouchers(rows);
            rows.Add(Make(Workflow, "approve", "workflow/approve", QmKinds));
            rows.Add(Make(Workflow, "disagree", "workflow/disagree", QmKinds));
            rows.Add(Make(Arap, "writeoff", "arap/writeoff", "ar_receipt ap_payment"));
            // 应收单只能和销售发票合并制单、合并取消，单独制单用 open。
            rows.Add(Make(Arap, "voucher", "arap/voucher",
                "sale_invoice=sale_invoice|sale_invoice+mixed ar_receipt purchase_invoice ap_payment ar_bill=ar_bill+mixed"));
            rows.Add(Make(Arap, "writeoff_cancel", "arap/writeoff/cancel", "ar_receipt=AR"));
            rows.Add(Make(Arap, "voucher_redo", "arap/voucher/redo", "sale_invoice"));
            rows.Add(Make(Arap, "voucher_delete", "arap/voucher/delete",
                "sale_invoice=sale_invoice|sale_invoice+mixed purchase_invoice ar_bill=ar_bill+mixed"));
            return rows;
        }

        static void AddVouchers(List<Row> rows)
        {
            rows.Add(Only("head_fix", "dispatch"));
            rows.Add(Only("so_defines", "sale_order"));
            rows.Add(Only("tax_fix", "sale_invoice"));
            rows.Add(Make(Vouchers, "create", "vouchers/create", "sale_order other_out purchase_order ar_bill"));
            rows.Add(Make(Vouchers, "update", "vouchers/update", "sale_order dispatch sale_out sale_invoice purchase_in"));
            rows.Add(Make(Vouchers, "close", "vouchers/close#close", "sale_order"));
            rows.Add(Make(Vouchers, "verify", "vouchers/verify#verify vouchers/verify#unverify",
                "sale_order dispatch sale_invoice sale_out other_out purchase_order purchase_in purchase_invoice ar_bill"));
            rows.Add(Make(Vouchers, "arap_verify", "vouchers/verify#arap_verify", "sale_invoice purchase_invoice"));
            rows.Add(Make(Vouchers, "arap_unverify", "vouchers/verify#arap_unverify", "sale_invoice purchase_invoice"));
            rows.Add(Make(Vouchers, "generate", "vouchers/generate",
                "dispatch=dispatch<-sale_order sale_invoice=sale_invoice<-dispatch sale_out=sale_out<-dispatch "
                + "purchase_in=purchase_in<-purchase_order purchase_invoice=purchase_invoice<-purchase_in"));
            rows.Add(Make(Vouchers, "generate_return", "vouchers/generate", "sale_out=sale_out<-sale_return"));
            rows.Add(Make(Vouchers, "delete", "vouchers/delete",
                "sale_order dispatch sale_out sale_invoice purchase_order purchase_in purchase_invoice ar_bill"));
            rows.Add(Make(Vouchers, "change", "vouchers/change", "sale_order dispatch purchase_order"));
        }

        static Row Only(string op, string kind)
        {
            Row row = Make(Vouchers, op, "vouchers/" + op, kind);
            row.Fixed = true;
            return row;
        }

        // kinds 用空格分隔，一项是「配置值」或「配置值=后缀|后缀」；heads 用空格分隔。
        static Row Make(string type, string op, string heads, string kinds)
        {
            Row row = new Row();
            row.Type = type;
            row.Op = op;
            row.Heads = heads.Split(' ');
            row.Kinds = new string[0];
            if (kinds == null)
            {
                return row;
            }
            row.Tails = new Dictionary<string, string[]>(StringComparer.Ordinal);
            string[] items = kinds.Split(' ');
            row.Kinds = new string[items.Length];
            for (int i = 0; i < items.Length; i++)
            {
                string[] pair = items[i].Split('=');
                row.Kinds[i] = pair[0];
                row.Tails.Add(pair[0], pair[pair.Length - 1].Split('|'));
            }
            return row;
        }

        static Row Find(string type, string op)
        {
            return Rows.Find(delegate(Row row) { return row.Type == type && row.Op == op; });
        }

        internal static string[] OpsOf(string type)
        {
            return Rows.FindAll(delegate(Row row) { return row.Type == type; })
                .ConvertAll(delegate(Row row) { return row.Op; }).ToArray();
        }

        // 该 op 可写的单据类型或档案；没有类型、或没有这个 op 时为空。
        internal static string[] KindsOf(string type, string op)
        {
            Row row = Find(type, op);
            return row == null ? new string[0] : (string[])row.Kinds.Clone();
        }

        internal static bool KindOptional(string type, string op)
        {
            Row row = Find(type, op);
            return row != null && row.Fixed;
        }

        // 规则展开成的操作 id；不成立的组合展开为空，不匹配任何请求。
        internal static string[] IdsOf(ReadOnlyExceptionRule rule)
        {
            Row row = Find(rule.Type, rule.Op);
            List<string> ids = new List<string>();
            if (row == null)
            {
                return ids.ToArray();
            }
            if (row.Tails == null)
            {
                return rule.Archives == null && rule.Voucher == null ? row.Heads : ids.ToArray();
            }
            foreach (string kind in Asked(row, rule))
            {
                string[] tails;
                if (kind == null || !row.Tails.TryGetValue(kind, out tails))
                {
                    continue;
                }
                foreach (string head in row.Heads)
                {
                    ids.AddRange(Array.ConvertAll(tails, delegate(string tail) { return head + ":" + tail; }));
                }
            }
            return ids.ToArray();
        }

        static string[] Asked(Row row, ReadOnlyExceptionRule rule)
        {
            if (row.Type == Archives)
            {
                return rule.Archives ?? new string[0];
            }
            if (rule.Archives != null)
            {
                return new string[0];
            }
            return new string[] { rule.Voucher ?? (row.Fixed ? row.Kinds[0] : null) };
        }
    }
}
