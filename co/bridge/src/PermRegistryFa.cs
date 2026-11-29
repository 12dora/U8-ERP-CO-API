namespace U8Co
{
    // 固定资产卡片写入与设备台账。功能 id 取自 UFMeta 的 AA_FormButtonAuths：
    // - 卡片：FA_Card 的「增加」（K107）FA1502，FA_Card / FA_Cards 的「删除」（K123）FA1506，「修改」（K122）FA1505（只限名称、规格型号、存放地点、保管人，FaCardEdit；ArcGuard.Permit 按 write:archive:fa_card:<操作>）；
    //   另按卡片使用部门的数据权限判断（FaCardSql.Dept、ArcFaWrite，同读取的 ReportsFaPerm 口径，不登记在规则里）。
    // - 变动单新增（fa/changes/create，FaChange）：FA1602「变动单增加」，规则 write:fa:change（登记在下面，与卡片新增独立，
    //   放行 FA1502 不连带）；另按卡片全部版本的使用部门查数据权限（FaCardSql.Dept、FaChange，不登记在规则里）。
    //   变动单删除（FA1606）EAI 不提供，请在 U8 客户端做；资产减少同样在客户端。
    // - 设备台账（EQ_EQData）：设备管理的授权目录 EQ002 下，设备台账 EQ00202（设备类型台账是 EQ00201）。
    //   已按 UFSystem UA_Auth 核对：EQ0020201 设备台账查询、EQ0020208 设备台账增加。
    internal static partial class PermRegistry
    {
        static PermRule[] FaEqRules()
        {
            return new PermRule[]
            {
                R(ArcGuard.RuleKey(ArcFa.Name, "create"), "固定资产卡片新增", A("FA1502")),
                R(ArcGuard.RuleKey(ArcFa.Name, "delete"), "固定资产卡片删除", A("FA1506")),
                R(ArcGuard.RuleKey(ArcFa.Name, "update"), "固定资产卡片修改", A("FA1505")),
                R(FaChangeReq.RuleKey, "固定资产变动单新增", A("FA1602")),
                Arc(ArcEq.Name, "设备台账", A("EQ0020201")),
                R(ArcGuard.RuleKey(ArcEq.Name, "create"), "设备台账新增", A("EQ0020208"))
            };
        }
    }
}
