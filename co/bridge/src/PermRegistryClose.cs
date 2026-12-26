namespace U8Co
{
    // 全部经 VoucherClose 分派的可关闭单据类型的功能权限（vouchers/close，VoucherClose 用 ForKey 取；缺规则一律 403）。
    // 实测 U8 关闭组件（OrderClose、ClosePOItems、CloseArrItems、CloseApp）均不自行校验操作员功能权限，由桥统一拦截。
    // 功能 id 按 U8 授权目录（UFSystem..UA_Auth）与窗体按钮权限（AA_FormButtonAuths）核对：
    // 销售订单 SA03010102（关闭）/ SA03010119（打开）；采购订单 PU0304 / PU0330；
    // 到货单 PU04200103（关闭与打开共用）；请购单 PU04100104 / PU04100122；
    // 发货单 SA03020105 / SA03020106；退货单 SA03020205 / SA03020206；
    // 销售报价单 SA03000104 / SA03000112；退货申请单 SA03250105 / SA03250106；采购退货单 PU04200203；
    // 领料申请单 ST011903；调拨申请单 ST01130104；限额领料单 ST010709（后四类在 UA_Auth 中无独立打开 id，关闭与打开共用）。
    internal static partial class PermRegistry
    {
        static PermRule[] CloseRules()
        {
            return new PermRule[]
            {
                CloseOne(PermModuleOptions.SA, "sale_order", "close", "销售订单关闭", "SA03010102"),
                CloseOne(PermModuleOptions.SA, "sale_order", "open", "销售订单打开", "SA03010119"),
                CloseOne(PermModuleOptions.PU, "purchase_order", "close", "采购订单关闭", "PU0304"),
                CloseOne(PermModuleOptions.PU, "purchase_order", "open", "采购订单打开", "PU0330"),
                CloseOne(PermModuleOptions.PU, "arrival", "close", "到货单关闭", "PU04200103"),
                CloseOne(PermModuleOptions.PU, "arrival", "open", "到货单打开", "PU04200103"),
                CloseOne(PermModuleOptions.PU, "purchase_requisition", "close", "请购单关闭", "PU04100104"),
                CloseOne(PermModuleOptions.PU, "purchase_requisition", "open", "请购单打开", "PU04100122"),
                CloseOne(PermModuleOptions.SA, "dispatch", "close", "发货单关闭", "SA03020105"),
                CloseOne(PermModuleOptions.SA, "dispatch", "open", "发货单打开", "SA03020106"),
                CloseOne(PermModuleOptions.SA, "sale_return", "close", "退货单关闭", "SA03020205"),
                CloseOne(PermModuleOptions.SA, "sale_return", "open", "退货单打开", "SA03020206"),
                CloseOne(PermModuleOptions.SA, ReturnsApplyRead.KindName, "close", "退货申请单关闭", "SA03250105"),
                CloseOne(PermModuleOptions.SA, ReturnsApplyRead.KindName, "open", "退货申请单打开", "SA03250106"),
                CloseOne(PermModuleOptions.SA, SaleQuoteRead.KindName, "close", "销售报价单关闭", "SA03000104"),
                CloseOne(PermModuleOptions.SA, SaleQuoteRead.KindName, "open", "销售报价单打开", "SA03000112"),
                CloseOne(PermModuleOptions.PU, "purchase_return", "close", "采购退货单关闭", "PU04200203"),
                CloseOne(PermModuleOptions.PU, "purchase_return", "open", "采购退货单打开", "PU04200203"),
                CloseOne(PermModuleOptions.ST, MaterialApp.KindName, "close", "领料申请单关闭", "ST011903"),
                CloseOne(PermModuleOptions.ST, MaterialApp.KindName, "open", "领料申请单打开", "ST011903"),
                CloseOne(PermModuleOptions.ST, "transfer_request", "close", "调拨申请单关闭", "ST01130104"),
                CloseOne(PermModuleOptions.ST, "transfer_request", "open", "调拨申请单打开", "ST01130104"),
                CloseOne(PermModuleOptions.ST, StockLimit.KindName, "close", "限额领料单关闭", "ST010709"),
                CloseOne(PermModuleOptions.ST, StockLimit.KindName, "open", "限额领料单打开", "ST010709")
            };
        }

        static PermRule CloseOne(string module, string type, string action, string title, string auth)
        {
            return RM(module, VoucherCloseSpec.PermKey(type, action), title, A(auth));
        }
    }
}
