using System.Collections.Generic;

namespace U8Co
{
    // 待制单清单、系统选项（ReportsWorkReq）的权限规则，只读。
    // 待制单清单：U8「生成凭证列表查询」AR0402 / AP0402（生成按钮 AR0508 / AP0508 是制单接口的权限）；数据权限同制单、
    // 核销：客户或供应商必控，部门、业务员可空。
    // 系统选项：各模块的「选项查询」功能（ReportsOptionsReq.Systems），没有记录级和字段级权限。
    internal static partial class PermRegistry
    {
        static PermRule[] WorkReportRules()
        {
            List<PermRule> rules = new List<PermRule>();
            rules.Add(RM(PermModuleOptions.AR, "report:" + ReportsArapPendReq.Name + ":ar", "应收生成凭证列表查询", A("AR0402"),
                WriteoffObjs(PermObj.Customer)));
            rules.Add(RM(PermModuleOptions.AP, "report:" + ReportsArapPendReq.Name + ":ap", "应付生成凭证列表查询", A("AP0402"),
                WriteoffObjs(PermObj.Vendor)));
            foreach (string[] one in ReportsOptionsReq.Systems)
            {
                rules.Add(R(ReportsOptionsReq.KeyOf(one[0]), one[2], A(one[1])));
            }
            return rules.ToArray();
        }
    }
}
