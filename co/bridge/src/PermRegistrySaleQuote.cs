namespace U8Co
{
    // 销售报价单 sale_quote 的读取（vouchers/load、list、search 与 reports/doc_trace 的 voucher:<type>）。
    // 功能 id 按 U8 授权目录（UFSystem 的 UA_Auth）核对：销售报价单查询 SA03000101、列表 SA03000201。
    // 受控对象：客户、部门、业务员、销售类型在表头；存货在表体（报价单没有仓库）。
    // 写入的功能 id 见 PermRegistryDocWrite。
    internal static partial class PermRegistry
    {
        static PermRule[] SaleQuoteRules()
        {
            return new PermRule[]
            {
                V(PermModuleOptions.SA, SaleQuoteRead.KindName, "销售报价单", A("SA03000101", "SA03000201"),
                    PermObj.H(PermObj.Customer, "cCusCode"), PermObj.H(PermObj.Department, "cDepCode"),
                    PermObj.H(PermObj.Person, "cPersonCode"), PermObj.H(PermObj.SaleType, "cSTCode"),
                    PermObj.B(PermObj.Inventory, "SA_QuoDetails", "ID", "ID", "cInvCode"))
            };
        }
    }
}
