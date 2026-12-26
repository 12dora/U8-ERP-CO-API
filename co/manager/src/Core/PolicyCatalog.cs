using System;
using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>放行表里的一行：一种单据和它可以选择的操作。</summary>
    public sealed class PolicyType
    {
        public PolicyType(string code, string label, string[] ops)
        {
            Code = code;
            Label = label;
            Ops = ops;
        }

        public string Code { get; private set; }
        public string Label { get; private set; }
        public string[] Ops { get; private set; }
    }

    public sealed class PolicyGroup
    {
        public PolicyGroup(string name)
        {
            Name = name;
            Types = new List<PolicyType>();
        }

        public string Name { get; private set; }
        public List<PolicyType> Types { get; private set; }
    }

    /// <summary>
    /// 放行表的分组。只决定显示：每种单据有哪些操作取自命令返回的目录，这里没有分组的类型归入「其他」；
    /// 现有规则里已放行、目录里没有的类型和操作也显示。规则是否有效由命令判断。
    /// </summary>
    public static class PolicyCatalog
    {
        /// <summary>单独成列的操作，其余归入「其他」一列。</summary>
        public static readonly string[] Columns = new string[] { "create", "update", "verify", "unverify", "delete", "generate" };

        const string Rest = "其他";

        static readonly string[,] Groups = new string[,]
        {
            { "销售", "sale_quote sale_order dispatch sale_return_apply sale_return sale_out sale_invoice" },
            { "采购", "purchase_requisition purchase_order arrival arrival_reject purchase_return purchase_in purchase_invoice purchase_settle vendor_price_adjust" },
            { "库存", "other_in other_out transfer_request transfer stock_check assembly disassembly shape_change position_adjust scrap_record scrap_disposal stock_opening" },
            { "生产", "bom production_order material_app material_out product_in" },
            { "应收应付", "ar_bill ar_receipt ar_refund ap_bill ap_payment ap_refund arap notes" },
            { "总账", "gl openings periods" },
            { "质检", "qm_incoming_inspect qm_incoming_check qm_incoming_reject qm_product_inspect qm_product_check qm_product_reject qm_other_inspect qm_other_check" },
            { Rest, "archives fa_card ia" }
        };

        /// <summary>按分组列出全部类型；granted 是现有规则放行的内容。</summary>
        public static List<PolicyGroup> Build(PolicyView view, ICollection<Grant> granted)
        {
            Dictionary<string, string> labels = new Dictionary<string, string>();
            foreach (Named type in view.Types)
            {
                labels[type.Code] = type.Label;
            }
            foreach (Grant grant in granted)
            {
                if (grant.Type != Grant.Any && !labels.ContainsKey(grant.Type))
                {
                    labels[grant.Type] = grant.Type;
                }
            }
            List<PolicyGroup> groups = new List<PolicyGroup>();
            for (int i = 0; i < Groups.GetLength(0); i++)
            {
                PolicyGroup group = new PolicyGroup(Groups[i, 0]);
                foreach (string code in Groups[i, 1].Split(' '))
                {
                    if (labels.ContainsKey(code))
                    {
                        group.Types.Add(Type(view, code, labels[code], granted));
                        labels.Remove(code);
                    }
                }
                groups.Add(group);
            }
            foreach (KeyValuePair<string, string> left in labels)
            {
                groups[groups.Count - 1].Types.Add(Type(view, left.Key, left.Value, granted));
            }
            groups.RemoveAll(delegate(PolicyGroup x) { return x.Types.Count == 0; });
            return groups;
        }

        static PolicyType Type(PolicyView view, string code, string label, ICollection<Grant> granted)
        {
            string[] known;
            List<string> ops = new List<string>(view.TypeOps.TryGetValue(code, out known) ? known : new string[0]);
            foreach (Grant grant in granted)
            {
                if (grant.Type == code && grant.Op != Grant.Any && !ops.Contains(grant.Op))
                {
                    ops.Add(grant.Op);
                }
            }
            return new PolicyType(code, label, ops.ToArray());
        }

        public static bool IsColumn(string op)
        {
            return Array.IndexOf(Columns, op) >= 0;
        }
    }
}
