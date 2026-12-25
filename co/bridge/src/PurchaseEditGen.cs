using System;
using System.Collections.Generic;

namespace U8Co
{
    // 采购订单参照请购单生成：取数与字段见 PuAppGen，空白 DOM、价税和保存同新增（PurchaseEdit.Create）。
    // 订单行写 iappids、csource=app，VoucherSave2 按它们回写请购单行的累计订货数量；修改、删除订单时 U8 自行回退。
    internal static partial class PurchaseEdit
    {
        public static ApiResult Generate(WorkContext ctx, VoucherKind kind, int sourceId,
            Dictionary<string, object> head, object[] lines)
        {
            GenSource[] sources = GenSources.Of(ctx.Item, sourceId, lines);
            Dictionary<string, string> headFields = PuAppGen.HeadOf(head);
            List<PuAppGenLine> plan = PuAppGen.Load(ctx, sources, headFields);
            List<Dictionary<string, string>> body = new List<Dictionary<string, string>>();
            for (int i = 0; i < plan.Count; i++)
            {
                body.Add(plan[i].Fields);
            }
            object info = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                ctx.PuInitType = PuFields.Get(headFields, "cptcode").Trim();
                PuSession.Open(ctx, 1, false, out info, out co);
                if (PuAppGen.AnyLookup(plan))
                {
                    LookUpCost(ctx, co, headFields, plan);
                    PuAppGen.RequirePrices(ctx, sources, plan);
                }
                BlankDoms(ctx, co, doms, headFields, body);
                SavedAsk done = GenerateTran(ctx, kind, co, doms, sources, plan);
                ApiResult saved = AfterSaved(ctx, kind, done.Id, done.SavedCode, Kinds.Find(PuAppGen.SourceName), sources[0].Id);
                return GenSources.WithIds(ctx.Item, saved);
            }
            finally
            {
                Release(info, co, doms);
            }
        }

        // 返回提交前认定的主键和单号。
        static SavedAsk GenerateTran(WorkContext ctx, VoucherKind kind, object co, object[] doms,
            GenSource[] sources, List<PuAppGenLine> plan)
        {
            bool open = false;
            try
            {
                CoTrans.Begin(ctx.Conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(ctx.Conn);
                PuAppGen.Relock(ctx, sources, plan);
                int max = SavedVoucher.MaxBefore(ctx.Conn, kind.Name);
                Allocate(co, doms, ctx.Item);
                int slot = Save(co, doms, (short)2, "", ctx.Item);
                ctx.Item.TranAfter = CoTrans.Count(ctx.Conn);
                // 主键和单号在提交前认定：号被占用时 U8 会换号，不能按取到的号回查。
                SavedAsk ask = SavedVoucher.Confirm(ctx, kind.Name, slot, doms[0], max);
                StockCall.AfterCheck(ctx, delegate(object conn) { PuAppGen.RequireReceived(conn, plan); }, "采购订单 " + ask.SavedCode);
                DocMark.Created(ctx.Conn, kind, ask.Id, ask.SavedCode);
                CoTrans.CommitSeen(ctx.Conn);
                open = false;
                return ask;
            }
            catch (Exception)
            {
                CoRows.CatchTran(ctx.Conn, ctx.Item, open);
                throw;
            }
        }
    }
}
