using System;
using System.Collections.Generic;

namespace U8Co
{
    // 凭证重做的补回（上次重做在导入之后、补回来源列之前中断，ArapVoucherRedoFind.Stripped）和 repair: true。
    // 补回只要两样：凭证自身状态的闸门（ArapVoucherDrop.Voucher：未记账、未审核、未出纳签字、没有两清、期间未结账、没被打开、
    // 没被红冲）和这张凭证就是那次重做的凭证的核对（导入器留下的制单标记、按发票往来金额切得开、往来分录与往来明细的科目 /
    // 金额 / 客户相同，ArapVoucherRedoNorm）。不看制单的单据闸门（发票登记期间、应收月结、数据权限、允许修改他人凭证）：
    // 它们可能在中断之后才关上，补回只是把凭证恢复成那次重做应有的样子。任何一项不符 409，什么都不写。
    internal static class ArapVoucherRedoFix
    {
        // 正式请求（非预演）先在单独的事务里补回并提交，之后的闸门拒绝也不影响补回。不是这种状态或预演时什么也不做，返回 false。
        public static bool Repair(WorkContext ctx, VoucherRedoAsk ask)
        {
            object conn = ctx.Conn;
            if (DryRun.Active || ArapVoucherRedoFind.Stripped(conn, ask.PzId) == null)
            {
                return false;
            }
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                RedoWork work = new RedoWork();
                work.Ask = ask;
                work.Key = ArapVoucherRedoFind.Stripped(conn, ask.PzId);
                if (work.Key != null)
                {
                    Fix(ctx, work);
                }
                CoTrans.CommitSeen(conn);
                open = false;
                return work.Key != null;
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                throw;
            }
        }

        // 在当前事务里补回：凭证状态闸门、读发票（不过制单闸门）、核对往来分录后回写、再核对。
        public static void Fix(WorkContext ctx, RedoWork work)
        {
            object conn = ctx.Conn;
            GlHead head;
            try
            {
                head = ArapVoucherDrop.Voucher(conn, work.Key, "修改", true);
            }
            catch (BridgeException ex)
            {
                throw WrapVoucherError(ex);
            }
            work.Date = head.Date;
            List<int> ids = ArapVoucherRedoCheck.SourceIds(conn, work.Ask.Kind, work.Ask.PzId);
            VoucherAsk ask = ArapVoucherRedoReq.ToAsk(work.Ask, ids, work.Key.Sign, work.Date);
            work.Docs = new List<VoucherDoc>();
            foreach (int id in ids)
            {
                work.Docs.Add(ArapVoucherDoc.Read(conn, ask, work.Ask.Kind, id));
            }
            VoucherPlan shell = ArapVoucherRedoNorm.Apply(conn, ctx.Item.Acc, work);
            string problem = ArapVoucherRedoNorm.Problem(conn, shell, ctx.Item.Acc);
            if (problem != null)
            {
                throw ArapVoucherDoc.Refuse("补回上次未完成的重做时核对不符（" + problem + "），请在 U8 客户端核对该凭证");
            }
            if (DryRun.Active)
            {
                work.NeedsRepair = true;
            }
            else
            {
                work.Repaired = true;
            }
            CoRows.Note(ctx.Item, (DryRun.Active ? "预演补回中断的凭证重做 " : "补回中断的凭证重做 ") + work.Key.Text());
        }

        // 保留原状态码、错误码与 detail（如 period_closed），加上补回上下文说明。纯函数，--selftest 用。
        internal static BridgeException WrapVoucherError(BridgeException ex)
        {
            return ex.WithMessage("上次凭证重做未完成（凭证的来源列待补回），但" + ex.Message + "，请在 U8 客户端核对该凭证");
        }

        // repair: true：补回（预演时只在回滚的事务里补，响应 needs_repair）或什么也不做，返回凭证现状（after = before）。
        // 功能权限同重做；返回凭证前查发票的数据权限（403）。repaired 是本次请求先提交的补回（Repair）。
        public static ApiResult Only(WorkContext ctx, VoucherRedoAsk ask, PermRule rule, bool repaired)
        {
            object conn = ctx.Conn;
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                RedoWork work = new RedoWork();
                work.Ask = ask;
                RedoTarget target = ArapVoucherRedoFind.Locate(conn, ask.PzId);
                work.Key = target.Key;
                if (target.Stripped)
                {
                    Fix(ctx, work);
                }
                work.Repaired = work.Repaired || repaired;
                work.Date = GlState.Need(conn, work.Key, true).Date;
                ArapVoucherRedoView.Snapshot(ctx, work, rule);
                Dictionary<string, object> body = ArapVoucherRedoView.Body(ctx, work, DryRun.Active);
                DryRun.StopWith(ctx, body);
                ctx.Item.TranAfter = CoTrans.Count(conn);
                CoTrans.CommitSeen(conn);
                open = false;
                return ApiResult.Ok(body);
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                throw;
            }
        }
    }
}
