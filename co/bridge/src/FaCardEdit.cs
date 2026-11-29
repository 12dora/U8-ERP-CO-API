namespace U8Co
{
    // 固定资产卡片修改（archives/update fa_card）：U8 的 EAI 不提供（clsFaCards proc=edit 回 710「暂不提供edit功能」），
    // 改走受控 SQL，一个事务写 fa_Cards 的 sAssetName、sStyle、sSite、sKeeper 四列（API 字段 name、spec、location、keeper），
    // 不动原值、类别、状况、折旧方法、使用部门等价值和折旧相关列，不新增版本、不产生变动单。
    // 检查（FaCardEditSql.Apply）：功能权限 FA1505 和卡片的部门数据权限（卡片全部版本的全部使用部门，同卡片新增、撤销）、
    // 卡片存在、未减少、固定资产当前期间未结账、没人在 U8 里编辑、各版本这几列一致、expect（给了才查）、保管人在人员档案里。
    // 写入：全部版本行、写后在同一事务里回读并核对其他列没变，预演在提交点回滚，提交后在新连接上再回读（不符 504）。
    // 撤销：响应的 previous 就是修改前的值，原样作为下一次 update 的 fields 即可（空值是空串，表示清空）。
    internal static class FaCardEdit
    {
        public static ApiResult Update(WorkContext ctx, ArcReq req)
        {
            FaEditPlan plan = FaCardEditReq.Plan(req);
            ApiResult result = ArcCustomerRow.Transact(ctx, "fa_card update " + req.Code,
                delegate(object conn) { return FaCardEditSql.Apply(ctx, req, plan); });
            FaCardEditSql.Confirm(ctx, req, plan);
            return result;
        }
    }
}
