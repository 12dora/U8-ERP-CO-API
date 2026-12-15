namespace U8Co
{
    // 复制凭证（gl/vouchers/copy，GlCopy 用 ForKey 取）。功能 id 按 U8 授权目录核对：GL0213「凭证复制」（填制凭证界面的复制按钮）。
    // 复制是新增一张凭证，保存走 gl/vouchers/create 的路径，GlSave.Create 另要求 GL0201「填制凭证」，所以两个都要有；
    // 规则里只登记 GL0213（规则的功能 id 是任一即可，不能表达「两个都要」，只放 GL0213 才不会让单有 GL0201 的人也能复制）。
    // 数据权限同凭证查询 "gl"：源凭证的全部分录科目都放行才能复制（PermObj.Gl）。放行 create 不连带放行 copy（写入策略 op 单列）。
    internal static partial class PermRegistry
    {
        static PermRule[] GlCopyRules()
        {
            return new PermRule[] { RM(PermModuleOptions.GL, GlCopyReq.RuleKey, "复制凭证", A("GL0213"), PermObj.Gl()) };
        }
    }
}
