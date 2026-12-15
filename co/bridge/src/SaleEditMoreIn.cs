using System.Collections.Generic;

namespace U8Co
{
    internal static partial class SaleEditMore
    {
        // 已审核发货单变更的表头日期、行数量，在调用方已开的事务里（销售出库单复合修改 StockEditSrcJoint）：闸门、读入、改 DOM、
        // Save 状态 2 和核对同 Change，不提交、不回读（由调用方提交后回读）。在事务里读入，DOM 的 ufts 是本事务里的最新值
        // （出库单修改回写发货行累计出库后发货单 ufts 会变，事务外读入的 DOM 保存时 U8 报「已经被其他操作人员修改」）。
        // head 只带要改的表头字段（复合修改只给 ddate，可为空表）；同 Change 经 Clean 校验。
        internal static void ChangeIn(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines,
            ChangeAsk ask)
        {
            SaleEditPlan plan = Prepare(ctx, kind, id, head ?? new Dictionary<string, object>(), lines, ask);
            DocMark.Upstream(ctx.Conn, kind, id);
            DocMark.Touched(kind, id);
            object sys = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                SaSession.OpenSa(ctx.Conn, ctx.Session.Login, plan.Vt, out sys, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                string err = SaSession.ReadSa(co, doms, id, ctx.Item);
                if (err.Length > 0)
                {
                    throw new BridgeException(409, "u8_rejected", err);
                }
                CoRows.RequireHead(doms[0], kind.IdColumn, id);
                Apply(ctx, co, doms, plan);
                SaveIn(ctx, co, doms, plan);
            }
            finally
            {
                SaSession.Release(sys, co, doms);
            }
        }
    }
}
