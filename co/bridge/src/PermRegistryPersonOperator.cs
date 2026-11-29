namespace U8Co
{
    // 人员对应操作员（archives/person_operator，ArcPersonOperator.Run 用 ForKey 取）。
    // 功能权限：「对应操作员」AS020R（人员档案菜单上的按钮；编辑 AS020、设置业务员 AS020T 都不连带）。
    // 数据权限同设置业务员：人员；部门按人员所在部门判断。
    internal static partial class PermRegistry
    {
        static PermRule[] PersonOperatorRules()
        {
            return new PermRule[]
            {
                R(ArcPersonOperator.RuleKey, "对应操作员", A("AS020R"),
                    PermObj.H(PermObj.Person, "cPsn_Num"), PermObj.Opt(PermObj.Department, "cDepCode"))
            };
        }
    }
}
