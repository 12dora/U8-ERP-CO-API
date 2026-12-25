using System;
using System.Collections.Generic;

namespace U8Co
{
    // 生单销售单据（发货单修改与变更、退货单、蓝字 / 红字销售发票）增加数量或新增行时，
    // 核对来源行未关闭及余量（登录前预检 + 事务内 UPDLOCK 复核）。
    // 发货单超订单发货控制严格镜像 U8 销售选项 SA.bOverOrder（update 与 change 口径一致）：
    // 选项开 → 上限为订单行剩余；选项关 → 不设数量上限（仍要求订单行存在且未关闭）。
    internal static partial class SaleEditMore
    {
        const string SoRoomSql = "select convert(varchar(40), isnull(d.iQuantity,0)) as q, "
            + "convert(varchar(40), isnull(d.iFHQuantity,0)) as fh, d.cSCloser as lcloser, "
            + "m.cCloser as closer from SO_SODetails d inner join SO_SOMain m on m.ID=d.ID where d.iSOsID=?";
        const string DispRoomSql = "select convert(varchar(40), isnull(d.iQuantity,0)) as q, "
            + "convert(varchar(40), isnull(d.iSettleQuantity,0)) as s, convert(varchar(40), isnull(d.fretqtywkp,0)) as w, "
            + "convert(varchar(40), isnull(d.fretqtyykp,0)) as y, convert(varchar(40), isnull(d.iRetQuantity,0)) as r, "
            + "d.cSCloser as lcloser, h.cCloser as closer from DispatchLists d inner join DispatchList h on h.DLID=d.DLID where d.iDLsID=?";
        const string NeedBillEditSql = "select isnull(bneedbill,0) as b from DispatchList where DLID=?";

        // 镜像 U8 销售选项「有无超订单发货控制」（SA.bOverOrder）。
        internal static bool OverOrderControlled(object conn)
        {
            return AccOption.Bool(conn, "SA", "bOverOrder", false);
        }

        // 登录前预检：update 与 change 统一走这里，只检查净增加量 > 0 的来源行。
        static void CheckRoom(object conn, SaleEditPlan plan)
        {
            if (plan.Flush)
            {
                CheckBlueRoom(conn, plan, false);
                return;
            }
            if (plan.Invoice)
            {
                CheckInvoiceRoom(conn, plan);
                return;
            }
            if (plan.Red)
            {
                CheckReturnRoom(conn, plan);
                return;
            }
            CheckDispatchRoom(conn, plan);
        }

        static void CheckDispatchRoom(object conn, SaleEditPlan plan)
        {
            foreach (KeyValuePair<int, decimal> kv in NetDeltas(plan, false, true))
            {
                if (!StockUnits.QtyOver(kv.Value, 0m))
                {
                    continue;
                }
                Dictionary<string, object> row = Rows.One(conn, SoRoomSql, new object[] { kv.Key });
                RequireOpenSrc(row, "销售订单行不存在", "销售订单已关闭");
                if (!plan.OverOrderControlled)
                {
                    continue;
                }
                decimal left = PuInv.Num(CoRows.Col(row, "q")) - PuInv.Num(CoRows.Col(row, "fh"));
                if (StockUnits.QtyOver(kv.Value, left))
                {
                    throw new BridgeException(409, "state_mismatch", "超过可生单数量");
                }
            }
        }

        static void CheckReturnRoom(object conn, SaleEditPlan plan)
        {
            bool invoiced = CoRows.FlagOf(Rows.One(conn, NeedBillEditSql, new object[] { plan.Id }), "b");
            foreach (KeyValuePair<int, decimal> kv in NetDeltas(plan, true, false))
            {
                if (!StockUnits.QtyOver(kv.Value, 0m))
                {
                    continue;
                }
                Dictionary<string, object> row = Rows.One(conn, DispRoomSql, new object[] { kv.Key });
                RequireOpenSrc(row, "原发货单行不存在", "原发货单已关闭");
                if (StockUnits.QtyOver(kv.Value, SaleGen.ReturnRoom(row, invoiced)))
                {
                    throw new BridgeException(409, "state_mismatch", "超过可退货数量");
                }
            }
            CheckReturnSoOnlyRoom(conn, plan);
            CheckReturnApplyRoom(conn, plan);
        }

        // 挂退货申请单行的行增加退货数量时，按申请行合计核对申请单的余量（减少、删除不限）。
        static void CheckReturnApplyRoom(object conn, SaleEditPlan plan)
        {
            Dictionary<int, decimal> deltas = new Dictionary<int, decimal>();
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow r = plan.Rows[i];
                if (r.App > 0)
                {
                    AddDelta(deltas, r.App, Math.Abs(r.New) - Math.Abs(r.Old));
                }
            }
            foreach (KeyValuePair<int, decimal> kv in deltas)
            {
                if (StockUnits.QtyOver(kv.Value, 0m))
                {
                    SaleGen.RequireApplyRoom(conn, kv.Key, kv.Value);
                }
            }
        }

        // 只挂订单行（iCorID=0, iSOsID>0）的退货行：可退余量 = 订单行累计发货数量 iFHQuantity。
        static void CheckReturnSoOnlyRoom(object conn, SaleEditPlan plan)
        {
            Dictionary<int, decimal> deltas = new Dictionary<int, decimal>();
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow r = plan.Rows[i];
                if (r.Src > 0 || r.SoLine <= 0)
                {
                    continue;
                }
                AddDelta(deltas, r.SoLine, Math.Abs(r.New) - Math.Abs(r.Old));
            }
            foreach (KeyValuePair<int, decimal> kv in deltas)
            {
                if (!StockUnits.QtyOver(kv.Value, 0m))
                {
                    continue;
                }
                Dictionary<string, object> row = Rows.One(conn, SoRoomSql, new object[] { kv.Key });
                RequireOpenSrc(row, "销售订单行不存在", "销售订单已关闭");
                if (StockUnits.QtyOver(kv.Value, PuInv.Num(CoRows.Col(row, "fh"))))
                {
                    throw new BridgeException(409, "state_mismatch", "超过可退货数量（订单行累计发货数量）");
                }
            }
        }

        // 按每行实际方向判剩余（兼容蓝红混开发票里的退货行）。
        static void CheckInvoiceRoom(object conn, SaleEditPlan plan)
        {
            Dictionary<int, decimal> deltas = new Dictionary<int, decimal>();
            Dictionary<int, bool> isRed = new Dictionary<int, bool>();
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow r = plan.Rows[i];
                if (r.Src <= 0)
                {
                    continue;
                }
                bool neg = plan.RowNeg(r);
                isRed[r.Src] = neg;
                AddDelta(deltas, r.Src, neg ? (Math.Abs(r.New) - Math.Abs(r.Old)) : (r.New - r.Old));
            }
            foreach (KeyValuePair<int, decimal> kv in deltas)
            {
                if (!StockUnits.QtyOver(kv.Value, 0m))
                {
                    continue;
                }
                bool red = isRed[kv.Key];
                Dictionary<string, object> row = Rows.One(conn, DispRoomSql, new object[] { kv.Key });
                RequireOpenSrc(row, red ? "退货单行不存在" : "发货单行不存在", red ? "退货单已关闭" : "发货单已关闭");
                decimal remain = Math.Abs(SaleGen.InvoiceRemain(red,
                    PuInv.Num(CoRows.Col(row, "q")), PuInv.Num(CoRows.Col(row, "s")), PuInv.Num(CoRows.Col(row, "w"))));
                if (StockUnits.QtyOver(kv.Value, remain))
                {
                    throw new BridgeException(409, "state_mismatch", "超过可生单数量");
                }
            }
        }

        // 事务内 UPDLOCK 复核（紧接 SaleGen.EditBase 之后，update 与 change 统一走这里）：防止并发修改 / 生单超额。
        static void RecheckRoom(object conn, SaleEditPlan plan, SaleEditBack back)
        {
            if (plan.Flush)
            {
                CheckBlueRoom(conn, plan, true);
                return;
            }
            if (plan.Invoice)
            {
                RecheckInvoiceRoom(back);
                return;
            }
            if (plan.Red)
            {
                RecheckReturnRoom(conn, plan, back);
                return;
            }
            RecheckDispatchRoom(conn, plan, back);
        }

        static void RecheckDispatchRoom(object conn, SaleEditPlan plan, SaleEditBack back)
        {
            foreach (KeyValuePair<int, decimal[]> kv in back.So)
            {
                decimal[] slot = kv.Value;
                if (!StockUnits.QtyOver(slot[2], 0m))
                {
                    continue;
                }
                Dictionary<string, object> row = Rows.One(conn, SoRoomSql, new object[] { kv.Key });
                RequireOpenSrc(row, "销售订单行不存在", "销售订单已关闭");
                if (plan.OverOrderControlled && StockUnits.QtyOver(slot[1] + slot[2], PuInv.Num(CoRows.Col(row, "q"))))
                {
                    throw new BridgeException(409, "state_mismatch", "超过可生单数量");
                }
            }
        }

        static void RecheckReturnRoom(object conn, SaleEditPlan plan, SaleEditBack back)
        {
            foreach (KeyValuePair<int, decimal[]> kv in back.Orig)
            {
                // Orig 槽 [2] 是变化量（增加退货时为正）。
                if (!StockUnits.QtyOver(kv.Value[2], 0m))
                {
                    continue;
                }
                Dictionary<string, object> row = Rows.One(conn, DispRoomSql, new object[] { kv.Key });
                RequireOpenSrc(row, "原发货单行不存在", "原发货单已关闭");
                if (StockUnits.QtyOver(kv.Value[2], SaleGen.ReturnRoom(row, back.Invoiced)))
                {
                    throw new BridgeException(409, "state_mismatch", "超过可退货数量");
                }
            }
            CheckReturnSoOnlyRoom(conn, plan);
            CheckReturnApplyRoom(conn, plan);
        }

        // 按来源行本身的方向（b[0] < 0 为退货行）判可开票剩余，兼容蓝红混开发票。
        static void RecheckInvoiceRoom(SaleEditBack back)
        {
            foreach (KeyValuePair<int, decimal[]> kv in back.Settle)
            {
                decimal[] b = kv.Value;
                bool red = b[0] < 0m;
                decimal inc = red ? -b[5] : b[5];
                if (!StockUnits.QtyOver(inc, 0m))
                {
                    continue;
                }
                decimal remain = Math.Abs(SaleGen.InvoiceRemain(red, b[0], b[1], b[2]));
                if (StockUnits.QtyOver(inc, remain))
                {
                    throw new BridgeException(409, "state_mismatch", "超过可生单数量");
                }
            }
        }

        static Dictionary<int, decimal> NetDeltas(SaleEditPlan plan, bool absVal, bool useSoLine)
        {
            Dictionary<int, decimal> map = new Dictionary<int, decimal>();
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow r = plan.Rows[i];
                int key = useSoLine ? r.SoLine : r.Src;
                if (key <= 0)
                {
                    continue;
                }
                decimal delta = absVal ? (Math.Abs(r.New) - Math.Abs(r.Old)) : (r.New - r.Old);
                AddDelta(map, key, delta);
            }
            return map;
        }

        static void AddDelta(Dictionary<int, decimal> map, int key, decimal delta)
        {
            decimal cur;
            map.TryGetValue(key, out cur);
            map[key] = cur + delta;
        }

        static void RequireOpenSrc(Dictionary<string, object> row, string missing, string closed)
        {
            if (row == null)
            {
                throw new BridgeException(409, "state_mismatch", missing);
            }
            if (CoRows.Col(row, "closer").Length > 0 || CoRows.Col(row, "lcloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", closed);
            }
        }
    }
}
