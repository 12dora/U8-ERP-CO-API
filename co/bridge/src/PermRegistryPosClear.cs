using System.Collections.Generic;

namespace U8Co
{
    // 取消货位（vouchers/position_clear，StockPosClear 用 ForKey 取）。功能 id 按 U8 授权目录（UA_Auth）：「取消货位」ST010813。
    // 数据权限：单据表头仓库、涉及行的存货（StockPosClear.Permit 逐行判断）。放行 update、delete 不连带放行本操作。
    internal static partial class PermRegistry
    {
        static PermRule[] PosClearRules()
        {
            List<PermRule> rules = new List<PermRule>();
            foreach (string name in StockPosClear.KindNames)
            {
                VoucherKind kind = Kinds.Find(name);
                string title = kind == null ? name : kind.Title;
                rules.Add(RM(PermModuleOptions.ST, StockPosClear.RuleKey(name), title + "取消货位", A("ST010813"),
                    PermObj.H(PermObj.Warehouse, "cWhCode"), PermObj.H(PermObj.Inventory, "cInvCode")));
            }
            return rules.ToArray();
        }
    }
}
