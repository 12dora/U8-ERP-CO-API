namespace U8Co
{
    // 现金流量录入（gl/vouchers/cash_flow，GlCashFlow 用 ForKey 取）。功能 id 按 U8 授权目录：GL0077「现金流量录入」
    // （填制凭证、凭证查询界面上的按钮，上级 GL0200）。数据权限同凭证查询 "gl"：凭证的全部分录科目都放行才能改（PermObj.Gl）。
    // 放行 create、update 不连带放行 cash_flow（写入策略 op 单列）。
    internal static partial class PermRegistry
    {
        static PermRule[] GlCashFlowRules()
        {
            return new PermRule[] { RM(PermModuleOptions.GL, GlCashFlowReq.RuleKey, "现金流量录入", A("GL0077"), PermObj.Gl()) };
        }
    }
}
