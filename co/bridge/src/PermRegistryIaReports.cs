namespace U8Co
{
    // 存货核算账表（ReportsIa）的权限规则，只读。功能 id 是各 UAP 报表的查询视图（UAP_ReportView_AuthId 加「_01」）。
    // 数据权限：流水账、明细账按存货和仓库（仓库为空的行放行；明细账另要求所查存货有权限，ReportsIaLedger）；
    // 发出商品汇总表按存货、仓库、客户。
    internal static partial class PermRegistry
    {
        static PermRule[] IaReportRules()
        {
            const string m = PermModuleOptions.IA;
            return new PermRule[]
            {
                RM(m, "report:ia_journal", "存货流水账", A("IA3004_01"),
                    PermObj.H(PermObj.Inventory, "cInvCode"), PermObj.Opt(PermObj.Warehouse, "cWhCode")),
                RM(m, "report:ia_ledger", "存货明细账", A("IA3002_01"),
                    PermObj.H(PermObj.Inventory, "cInvCode"), PermObj.Opt(PermObj.Warehouse, "cWhCode")),
                RM(m, "report:ia_en_summary", "发出商品汇总表", A("IA3018_01"),
                    PermObj.H(PermObj.Inventory, "cInvCode"), PermObj.H(PermObj.Warehouse, "cWhCode"),
                    PermObj.H(PermObj.Customer, "cCusCode"))
            };
        }
    }
}
