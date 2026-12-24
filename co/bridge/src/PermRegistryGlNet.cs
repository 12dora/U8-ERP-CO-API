namespace U8Co
{
    // 凭证整理（gl/vouchers/compact，GlCompact 用 ForKey 取）：U8「凭证整理」GL0202。U8 删除凭证也查 GL0202，
    // 桥的删除按 write:gl:delete（GlState.Permit）；这里单独登记一条规则（写入策略 op 也单列 compact），放行删除不连带放行整理。
    // 整理整个期间的未记账凭证，没有按科目的数据权限。
    // 总账选项修改（gl/options，GlOptions 用 ForKey 取）：U8「选项」保存 GL010802；查询 reports/options 仍是 GL010801。
    // 汇兑损益结转（gl/transfer/fx，GlFx 用 ForKey 取）：U8「转账生成 - 汇兑损益」GL1508，放行填制凭证 GL0201 不连带；
    // GlFx 另要 GL0201（同其他结转）。数据权限同凭证查询（科目），GlTransferPerm 逐科目、逐行查。
    internal static partial class PermRegistry
    {
        static PermRule[] GlNetRules()
        {
            return new PermRule[]
            {
                R(GlCompactReq.Rule, "凭证整理", A("GL0202")),
                R(GlOptionsReq.Rule, "总账选项修改", A("GL010802")),
                RM(PermModuleOptions.GL, GlFxReq.Rule, "汇兑损益结转", A("GL1508"), PermObj.Gl())
            };
        }
    }
}
