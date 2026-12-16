namespace U8Co
{
    // 已审核单据变更（vouchers/change，VoucherChangeGate.Permit 用 ForKey 取）。功能 id 按 U8 授权目录（UA_Auth）与卡片按钮
    // （AA_FormButtonAuths）核对：发货单变更 SA03020113（changeorder）、销售订单变更 SA03010105（changeorders）、
    // 采购订单变更 PU0306（AlterPO）。「录入 / 修改」的功能 id 不放行变更。数据权限对象同各类型的读取规则。
    internal static partial class PermRegistry
    {
        static PermRule[] ChangeRules()
        {
            return new PermRule[]
            {
                RM(PermModuleOptions.SA, VoucherChange.RuleKey("dispatch"), "发货单变更", A("SA03020113"), DispatchObjs()),
                RM(PermModuleOptions.SA, VoucherChange.RuleKey("sale_order"), "销售订单变更", A(SoChange), SaleOrderObjs()),
                RM(PermModuleOptions.PU, VoucherChange.RuleKey("purchase_order"), "采购订单变更", A("PU0306"),
                    PermObj.H(PermObj.Vendor, "cVenCode"), PermObj.H(PermObj.Department, "cDepCode"),
                    PermObj.Opt(PermObj.Person, "cPersonCode"), PermObj.Opt(PermObj.PurchaseType, "cPTCode"),
                    PermObj.B(PermObj.Inventory, "PO_Podetails", "POID", "POID", "cInvCode")),
                RM(PermModuleOptions.PU, VoucherChange.RuleKey("arrival"), "到货单变更", A("PU04200112"),
                    PermObj.H(PermObj.Vendor, "cVenCode"), PermObj.H(PermObj.Department, "cDepCode"),
                    PermObj.Opt(PermObj.Person, "cPersonCode"), PermObj.Opt(PermObj.PurchaseType, "cPTCode"),
                    PermObj.B(PermObj.Inventory, "PU_ArrivalVouchs", "ID", "ID", "cInvCode"),
                    PermObj.BOpt(PermObj.Warehouse, "PU_ArrivalVouchs", "ID", "ID", "cWhCode"))
            };
        }
    }
}
