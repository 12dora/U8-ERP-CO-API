namespace U8Co
{
    // 销售发票行税额拆分修正（vouchers/tax_fix，VoucherTaxFix.Permit 按发票类型用 ForKey 取）。功能 id 是发票卡片的「修改」：
    // 专用发票（cVouchType 26，卡片 SAM030401）SA03030202，普通发票（27，卡片 SAM030402）SA03030302；与 U8 客户端改发票
    // 无税金额所需的权限相同（PermRegistry.SaRules 的说明）。数据权限按发票表头：客户、部门、业务员、销售类型。
    internal static partial class PermRegistry
    {
        internal const string SaleInvoiceModify = "SA03030202";
        internal const string PlainInvoiceModify = "SA03030302";

        static PermRule[] TaxFixRules()
        {
            return new PermRule[]
            {
                TaxFixRule("26", "专用发票税额拆分修正", SaleInvoiceModify),
                TaxFixRule("27", "普通发票税额拆分修正", PlainInvoiceModify)
            };
        }

        static PermRule TaxFixRule(string vouchType, string title, string auth)
        {
            return RM(PermModuleOptions.SA, VoucherTaxFix.RuleKey(vouchType), title, A(auth),
                PermObj.H(PermObj.Customer, "cCusCode"), PermObj.H(PermObj.Department, "cDepCode"),
                PermObj.H(PermObj.Person, "cPersonCode"), PermObj.H(PermObj.SaleType, "cSTCode"));
        }
    }
}
