namespace U8Co
{
    // 人员设置 / 取消业务员（archives/person_salesperson，ArcSalesperson.Run 用 ForKey 取）。
    // 功能权限：「设置业务员」AS020T（U8 授权目录，人员档案菜单上的按钮；「人员档案编辑」AS020 不连带）。
    // 数据权限：人员（同人员档案读取）；设为业务员时另按业务部门判断。
    internal static partial class PermRegistry
    {
        static PermRule[] SalespersonRules()
        {
            return new PermRule[]
            {
                R(ArcSalesperson.RuleKey, "设置业务员", A("AS020T"),
                    PermObj.H(PermObj.Person, "cPsn_Num"), PermObj.Opt(PermObj.Department, "cDepCode"))
            };
        }
    }
}
