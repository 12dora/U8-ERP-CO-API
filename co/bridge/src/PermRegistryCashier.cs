namespace U8Co
{
    // 出纳账（ReportsCashier*.cs）的权限规则：功能取各账的「查询」——银行日记账 GL040301、现金日记账 GL040101、
    // 资金日报 GL040501（AA_FormButtonAuths）。数据权限对象同科目明细账 report:gl_detail：科目（总账选项 bQryCtlSubj
    // 打开时）和分录上的客户、供应商、部门、个人、项目。总账报表没有字段权限对象，不遮字段。
    internal static partial class PermRegistry
    {
        static PermRule[] CashierReportRules()
        {
            PermObj[] objs = new PermObj[]
            {
                PermObj.H(PermObj.Account, "ccode"), PermObj.Opt(PermObj.Customer, "ccus_id"),
                PermObj.Opt(PermObj.Vendor, "csup_id"), PermObj.Opt(PermObj.Department, "cdept_id"),
                PermObj.Opt(PermObj.Person, "cperson_id"), OptItem("citem_class", "citem_id")
            };
            return new PermRule[]
            {
                RM(PermModuleOptions.GL, "report:bank_diary", "银行日记账", A("GL040301"), objs),
                RM(PermModuleOptions.GL, "report:cash_diary", "现金日记账", A("GL040101"), objs),
                RM(PermModuleOptions.GL, "report:funds_daily", "资金日报", A("GL040501"), objs)
            };
        }
    }
}
