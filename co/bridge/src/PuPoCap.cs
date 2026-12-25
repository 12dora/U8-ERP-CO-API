using System;
using System.Collections.Generic;

namespace U8Co
{
    // 采购订单行可到货上限的唯一属主（仅用于到货单修改：实测 VoucherSave2 mode=1 修改到货单时 U8 不拦截超订单；
    // 到货单生单 mode=2 与参照采购订单的采购入库生单/修改均由 U8 自行校验并透传原文）。
    // 跟随采购选项 PU.bOverPO（「是否允许超订单到货入库」）和存货档案 Inventory.fInExcess（入库超额上限，小数比例）：
    // 并在事务内加 UPDLOCK, HOLDLOCK 核对订单行未关闭（cbCloser 为空）。
    internal static class PuPoCap
    {
        const string ArrLockSql = "select d.cbCloser, convert(varchar(40), isnull(d.iQuantity,0)) as Qty,"
            + " convert(varchar(40), isnull(d.iArrQTY,0)) as Done,"
            + " convert(varchar(40), isnull(i.fInExcess,0)) as Excess"
            + " from PO_Podetails d with (updlock, holdlock)"
            + " left join Inventory i on i.cInvCode=d.cInvCode where d.ID=?";

        internal static bool OverAllowed(object conn)
        {
            return AccOption.Bool(conn, "PU", "bOverPO", false);
        }

        internal static decimal Limit(decimal poQty, decimal excess, bool over)
        {
            if (over && excess > 0m)
            {
                return StockUnits.Round6(poQty * (1m + excess));
            }
            return poQty;
        }

        internal static void Require(object conn, int poLineId, decimal inc)
        {
            if (inc <= 0m)
            {
                return;
            }
            Dictionary<string, object> row = Rows.One(conn, ArrLockSql, new object[] { poLineId });
            if (row == null)
            {
                throw new BridgeException(409, "state_mismatch", "来源采购订单行不存在");
            }
            if (CoRows.Col(row, "cbCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "来源采购订单行已关闭");
            }
            decimal qty = PuInv.Num(CoRows.Col(row, "Qty"));
            decimal done = PuInv.Num(CoRows.Col(row, "Done"));
            decimal excess = PuInv.Num(CoRows.Col(row, "Excess"));
            decimal cap = Limit(qty, excess, OverAllowed(conn));
            if (StockUnits.QtyOver(done + inc, cap))
            {
                throw new BridgeException(409, "state_mismatch", "超过可生单数量");
            }
        }
    }
}
