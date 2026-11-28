using System.Collections.Generic;

namespace U8Co
{
    // 变更（VoucherChange）的销售闸门：与修改同样要求蓝字发货单、不在审批中、未关闭；反过来要求已审核，
    // 不查下游（低于已出库 / 已发货由 U8 的 Save 拒绝）。被改 / 删的行已关闭另由 VoucherChangeGate.RefuseClosedLines 判。
    internal static partial class SaleEdit
    {
        internal static Dictionary<string, object> GateChangeDispatch(object conn, VoucherKind kind, int id)
        {
            Dictionary<string, object> snap = CoRows.HeadRow(conn, kind, id);
            Dictionary<string, object> shape = Rows.One(conn, ShapeSql, new object[] { id });
            if (snap == null || shape == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            RefuseBlue(shape);
            snap["vstate"] = CoRows.Col(shape, "iverifystate");
            SaleOrderCo.RefuseRunning(conn, kind, id, snap, "单据正在审批，不能变更");
            VoucherChangeGate.RequireVerified(snap, false);
            if (CoRows.Col(snap, "closer").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            return snap;
        }

        // 销售订单：锁定（他人锁定）、审批中、已审核、整单关闭、被改 / 删的行已关闭；表头改汇率时不能有已关闭行。
        static void GateChangeOrder(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> snap, object[] lines)
        {
            SaleOrderCo.RefuseRunning(ctx.Conn, kind, id, snap, "单据正在审批，不能变更");
            VoucherChangeGate.RequireVerified(snap, false);
            if (CoRows.Col(snap, "closer").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            VoucherChangeGate.RefuseClosedLines(ctx.Conn, kind, id, lines);
        }

        static void RefuseRateChange(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head)
        {
            if (HeadRate(head))
            {
                VoucherChangeGate.RefuseRateOnClosed(ctx.Conn, kind, id);
            }
        }
    }
}
