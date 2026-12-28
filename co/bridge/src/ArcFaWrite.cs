namespace U8Co
{
    // 固定资产卡片（fa_card）写入：新增、修改可直改项、撤销本期新增，均走受控 SQL（单事务、锁计数器/卡片行、
    // 事务内回读并对账、预演在提交点回滚、提交后在新连接上回读确认）。U8 固定资产客户端没有无界面卡片保存组件，
    // 新增（FaCardCreateSql）：code 是资产编号，写入原始卡片（iOptType=1，开始使用日期早于固定资产当前期间，单部门、本位币），
    // 按账套选项 bAutoFillNumber / iCardNumLen 分配卡片编号；响应 code 是新卡片编号，另给 asset_num、card_id。
    // 删除（FaCardUndoSql）：code 是卡片编号，只撤销本期新增录入、没有变动单、减少、制单和设备关联、本期未计提折旧且资产编号唯一的卡片，
    // 删除关联明细并恢复 fa_Total 与计数器。资产减少请在 U8 客户端处理；变动单走 fa/changes/create（FaChange）。
    internal static class ArcFaWrite
    {
        public static ApiResult Write(WorkContext ctx, ArcReq req)
        {
            ArcGuard.Permit(ctx, req);
            if (req.Op == "update")
            {
                // 修改走受控 SQL（FaCardEdit），按固定资产当前期间的结账标志拦，不要求登录日期在当前期间。
                return FaCardEdit.Update(ctx, req);
            }
            FaPeriod period = FaPeriod.Require(ctx);
            if (req.Op == "create")
            {
                return Create(ctx, req, period);
            }
            return Delete(ctx, req, period);
        }

        static ApiResult Create(WorkContext ctx, ArcReq req, FaPeriod period)
        {
            FaCardPlan plan = FaCardReq.Plan(req);
            if (string.CompareOrdinal(plan.Tags["startusedate"], period.First) >= 0)
            {
                throw ArcReq.Bad("开始使用日期 start_date 必须早于固定资产当前期间（" + period.Label() + "）：新增的是原始卡片",
                    "fields.start_date");
            }
            if (!PermCheck.Allow(PermCheck.Of(ctx), PermObj.Department, plan.Dept, PermModuleOptions.FA))
            {
                throw new BridgeException(403, "no_permission", PermCheck.DeniedRow);
            }
            FaCardFound found = new FaCardFound();
            ApiResult result = ArcCustomerRow.Transact(ctx, "fa_card add asset=" + plan.AssetNum,
                delegate(object conn) { return FaCardCreateSql.Apply(ctx, req, plan, period, found); },
                delegate { ConfirmCreated(ctx, req, plan, found); });
            CoRows.Note(ctx.Item, "fa_card add card=" + found.CardNum);
            return result;
        }

        static void ConfirmCreated(WorkContext ctx, ArcReq req, FaCardPlan plan, FaCardFound found)
        {
            FaCardFound freshFound = new FaCardFound();
            bool ok = ArcPartnerRun.Fresh(ctx, req, delegate(object fresh)
            {
                return FaCardSql.Created(fresh, plan, freshFound)
                    && freshFound.CardNum == found.CardNum
                    && freshFound.CardId == found.CardId;
            });
            if (!ok)
            {
                throw new BridgeException(504, "outcome_unknown",
                    "固定资产卡片 " + found.CardNum + "（资产编号 " + plan.AssetNum + "）已提交，但回读与写入不一致，结果未知，请先 get 核对");
            }
        }

        static ApiResult Delete(WorkContext ctx, ArcReq req, FaPeriod period)
        {
            return ArcCustomerRow.Transact(ctx, "fa_card delete card=" + req.Code,
                delegate(object conn) { return FaCardUndoSql.Apply(ctx, req, period); },
                delegate { ConfirmDeleted(ctx, req); });
        }

        static void ConfirmDeleted(WorkContext ctx, ArcReq req)
        {
            bool ok = ArcPartnerRun.Fresh(ctx, req, delegate(object fresh) { return FaCardSql.Gone(fresh, req.Code); });
            if (!ok)
            {
                throw new BridgeException(504, "outcome_unknown",
                    "固定资产卡片 " + req.Code + " 的撤销已提交，但回读确认失败，结果未知，请先 get 核对");
            }
        }
    }

    // ArcRoutes 的分派入口：固定资产卡片、设备台账的登录前校验和写入；别的档案返回 null / 什么也不做。
    internal static class FaWrites
    {
        internal static void Check(ArcReq req)
        {
            if (ArcFa.Is(req.Kind))
            {
                FaCardReq.Check(req);
            }
            else if (ArcEq.Is(req.Kind))
            {
                ArcEq.Check(req);
            }
        }

        internal static ApiResult Write(WorkContext ctx, ArcReq req)
        {
            if (ArcFa.Is(req.Kind))
            {
                return ArcFaWrite.Write(ctx, req);
            }
            return ArcEq.Is(req.Kind) ? ArcEq.Write(ctx, req) : null;
        }
    }
}
