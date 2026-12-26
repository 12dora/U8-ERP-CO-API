namespace U8Co
{
    // PermRegistry 的形态转换单、组装单、拆卸单、调拨申请单、盘点单。
    // 查询 id 取各单据列表（ST_List_0305 / 0308 / 0309 / 0324 / 0307）tlbLink 按钮的 ST010501 / ST010301 / ST010401 / ST01130101 / ST010201
    // （UFMeta AA_FormButtonAuths，与调拨单的 ST010101 同一取法）。写路由不在这里（同调拨单，只查读取）。
    internal static partial class PermRegistry
    {
        // 组装单、拆卸单：同形态转换单，仓库、存货都在行上。
        static PermRule AssemRule(string kind, string title, string auth)
        {
            return V(PermModuleOptions.ST, kind, title, A(auth),
                PermObj.Opt(PermObj.Department, "cDepCode"), PermObj.Opt(PermObj.Person, "cPersonCode"),
                PermObj.B(PermObj.Inventory, "AssemVouchs", "ID", "ID", "cInvCode"),
                PermObj.B(PermObj.Warehouse, "AssemVouchs", "ID", "ID", "cWhCode"));
        }

        // 不合格品记录单、处理单：仓库在表头，存货在行上；客户、供应商、部门、业务员、收发类别可空。
        static PermRule ScrapRule(string kind, string title, string auth)
        {
            return V(PermModuleOptions.ST, kind, title, A(auth), PermObj.H(PermObj.Warehouse, "cOutWhCode"),
                PermObj.Opt(PermObj.Customer, "cCusCode"), PermObj.Opt(PermObj.Vendor, "cVenCode"),
                PermObj.Opt(PermObj.Department, "cDepCode"), PermObj.Opt(PermObj.Person, "cPersonCode"),
                PermObj.Opt(PermObj.RdStyle, "cORdCode"),
                PermObj.B(PermObj.Inventory, "ScrapVouchs", "ID", "ID", "cInvCode"));
        }

        static PermRule[] StMiscRules()
        {
            const string m = PermModuleOptions.ST;
            return new PermRule[]
            {
                // 形态转换单表头没有仓库：仓库、存货都在行上；部门、业务员可空。
                V(m, "shape_change", "形态转换单", A("ST010501"),
                    PermObj.Opt(PermObj.Department, "cDepCode"), PermObj.Opt(PermObj.Person, "cPersonCode"),
                    PermObj.B(PermObj.Inventory, "AssemVouchs", "ID", "ID", "cInvCode"),
                    PermObj.B(PermObj.Warehouse, "AssemVouchs", "ID", "ID", "cWhCode")),
                AssemRule("assembly", "组装单", "ST010301"),
                AssemRule("disassembly", "拆卸单", "ST010401"),
                // 调拨申请单：同调拨单，调出、调入两个仓库都要有权限；部门在 U8 里常为空，按可空列处理。
                V(m, "transfer_request", "调拨申请单", A("ST01130101"),
                    PermObj.H(PermObj.Warehouse, "cOWhCode"), PermObj.H(PermObj.Warehouse, "cIWhCode"),
                    PermObj.Opt(PermObj.Department, "cODepCode"), PermObj.Opt(PermObj.Person, "cPersonCode"),
                    PermObj.B(PermObj.Inventory, "ST_AppTransVouchs", "ID", "ID", "cInvCode")),
                V(m, "stock_check", "盘点单", A("ST010201"),
                    PermObj.H(PermObj.Warehouse, "cWhCode"), PermObj.Opt(PermObj.Department, "cDepCode"),
                    PermObj.Opt(PermObj.Person, "cPersonCode"),
                    PermObj.B(PermObj.Inventory, "CheckVouchs", "ID", "ID", "cInvCode")),
                ScrapRule(StockScrap.RecordName, StockScrap.RecordTitle, "ST01090101"),
                ScrapRule(StockScrap.DisposalName, StockScrap.DisposalTitle, "ST01090201"),
                // 限额领料单：仓库、存货、用料车间在行上，表头是产品和收发类别。
                V(m, StockLimit.KindName, StockLimit.Title, A("ST010701"), PermObj.H(PermObj.Inventory, "cPSPCode"),
                    PermObj.Opt(PermObj.RdStyle, "cRdCode"),
                    PermObj.B(PermObj.Inventory, "MatchVouchs", "ID", "ID", "cInvCode"),
                    PermObj.B(PermObj.Warehouse, "MatchVouchs", "ID", "ID", "cWhCode"),
                    PermObj.BOpt(PermObj.Department, "MatchVouchs", "ID", "ID", "cDepCode")),
                // 货位调整单：查询 ST010807（U8 授权目录 UA_Auth 核对）；写入的功能 id 见
                // PermRegistryDocWrite。仓库在表头，存货在行上。
                V(m, "position_adjust", "货位调整单", A("ST010807"),
                    PermObj.H(PermObj.Warehouse, "cWhCode"), PermObj.Opt(PermObj.Department, "cDepCode"),
                    PermObj.Opt(PermObj.Person, "cPersonCode"),
                    PermObj.B(PermObj.Inventory, "AdjustPVouchs", "ID", "ID", "cInvCode")),
                // 领料申请单：查询 ST011901（ST_List_0413 的 tlbLink）；表头没有仓库，存货在行上；
                // 行上仓库、表头部门、业务员、收发类别都可空。
                V(m, MaterialApp.KindName, "领料申请单", A("ST011901"),
                    PermObj.Opt(PermObj.Department, "cDepCode"), PermObj.Opt(PermObj.Person, "cPersonCode"),
                    PermObj.Opt(PermObj.RdStyle, "cRdCode"),
                    PermObj.B(PermObj.Inventory, "MaterialAppVouchs", "ID", "ID", "cInvCode"),
                    PermObj.BOpt(PermObj.Warehouse, "MaterialAppVouchs", "ID", "ID", "cWhCode"))
            };
        }
    }
}
