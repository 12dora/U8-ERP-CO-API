using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购订单变更（VoucherChange）：已审核订单走同一修改管线，VoucherSave2 状态 1 之前 set m_bAlterPO = true，表头写 cchanger。
    // 实测 U8 不查下游（数量改到低于已到货也保存），所以桥在事务里 UPDLOCK 读各行的已到货 iArrQTY / fPoArrQuantity、
    // 已入库 iReceivedQTY、已开票 iInvQTY（NULL 记 0）：改了数量的行新数量不能低于其中最大的，有任一累计的行不能删；
    // 保存后、提交前再按实际保存的数量核对一次（单位、件数换算出的数量也算），并核对仍已审核。
    internal static partial class PurchaseEdit
    {
        const string FloorSql = "select ID as id, isnull(ivouchrowno,0) as no, convert(varchar(40), isnull(iQuantity,0)) as q, "
            + "convert(varchar(40), isnull(iArrQTY,0)) as a, convert(varchar(40), isnull(fPoArrQuantity,0)) as f, "
            + "convert(varchar(40), isnull(iReceivedQTY,0)) as r, convert(varchar(40), isnull(iInvQTY,0)) as i "
            + "from PO_Podetails with (updlock, holdlock) where POID=?";
        const string SavedSql = "select ID as id, convert(varchar(40), isnull(iQuantity,0)) as q from PO_Podetails where POID=?";

        // 闸门：审批流、他人锁定、整单关闭（关闭人或 cState=2）、未审核、被改 / 删的行已关闭，表头改汇率（rate）时不能有已关闭行。
        // 不查下游（数量下限另核对）。
        static void GateChange(WorkContext ctx, VoucherKind kind, int id, object[] lines, bool rate)
        {
            Dictionary<string, object> row = CoRows.HeadRow(ctx.Conn, kind, id);
            if (row == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            PurchaseCo.RefuseFlow(ctx.Conn, kind, row);
            VoucherLockGate.Refuse(ctx.Conn, kind.Name, id, ctx.OperatorName);
            if (CoRows.Col(row, "closer").Length > 0 || CoRows.Col(row, "cstate") == "2")
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            VoucherChangeGate.RequireVerified(row, true);
            VoucherChangeGate.RefuseClosedLines(ctx.Conn, kind, id, lines);
            if (rate)
            {
                VoucherChangeGate.RefuseRateOnClosed(ctx.Conn, kind, id);
            }
        }

        static void SaveEdit(WorkContext ctx, object co, object[] doms, int id, List<PuOp> ops, ChangeAsk change)
        {
            string poid = id.ToString(CultureInfo.InvariantCulture);
            if (change == null)
            {
                CommitSave(ctx, co, doms, (short)1, poid);
                return;
            }
            VoucherChange.StampHead(ctx, doms[0], change);
            VoucherKind kind = ctx.Item.Type;
            bool open = false;
            try
            {
                CoTrans.Begin(ctx.Conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(ctx.Conn);
                Dictionary<int, PoFloor> floors = Floors(ctx.Conn, id);
                RefuseBelow(ops, floors);
                ComUtil.Set(co, "m_bAlterPO", true);
                Save(co, doms, (short)1, poid, ctx.Item);
                ctx.Item.TranAfter = CoTrans.Count(ctx.Conn);
                StockCall.AfterCheck(ctx, delegate(object conn)
                {
                    RequireSavedFloors(conn, id, floors);
                    VoucherChangeGate.RequireKept(conn, kind, id);
                }, "采购订单变更 " + poid);
                CoTrans.CommitSeen(ctx.Conn);
                open = false;
            }
            catch (Exception)
            {
                CoRows.CatchTran(ctx.Conn, ctx.Item, open);
                throw;
            }
        }

        static Dictionary<int, PoFloor> Floors(object conn, int id)
        {
            Dictionary<int, PoFloor> map = new Dictionary<int, PoFloor>();
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, FloorSql, new object[] { id });
            for (int i = 0; i < rows.Count; i++)
            {
                PoFloor f = new PoFloor();
                f.No = CoRows.AsId(CoRows.Col(rows[i], "no"));
                f.Qty = PuInv.Num(CoRows.Col(rows[i], "q"));
                f.Min = PoFloor.Max(PuInv.Num(CoRows.Col(rows[i], "a")), PuInv.Num(CoRows.Col(rows[i], "f")),
                    PuInv.Num(CoRows.Col(rows[i], "r")), PuInv.Num(CoRows.Col(rows[i], "i")));
                map[CoRows.AsId(CoRows.Col(rows[i], "id"))] = f;
            }
            return map;
        }

        // 保存前：删除有累计的行、请求数量低于下限 → 409 state_mismatch，数据不动。
        internal static void RefuseBelow(List<PuOp> ops, Dictionary<int, PoFloor> floors)
        {
            for (int i = 0; i < ops.Count; i++)
            {
                PoFloor f;
                if (ops[i].Op == "add" || !floors.TryGetValue(ops[i].Id, out f))
                {
                    continue;
                }
                if (ops[i].Op == "delete")
                {
                    if (f.Min > 0m)
                    {
                        throw new BridgeException(409, "state_mismatch", PoFloor.DeleteMsg(f.No));
                    }
                    continue;
                }
                string text;
                decimal qty;
                if (ops[i].Fields != null && ops[i].Fields.TryGetValue("iquantity", out text)
                    && StockUnits.Dec(text, out qty) && f.Below(qty))
                {
                    throw new BridgeException(409, "state_mismatch", PoFloor.BelowMsg(f.No));
                }
            }
        }

        // 保存后：数量变了的行不能低于下限（换算出的数量也算）。U8 已写入，失败由调用方回滚。
        internal static void RequireSavedFloors(object conn, int id, Dictionary<int, PoFloor> floors)
        {
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, SavedSql, new object[] { id });
            for (int i = 0; i < rows.Count; i++)
            {
                PoFloor f;
                if (!floors.TryGetValue(CoRows.AsId(CoRows.Col(rows[i], "id")), out f))
                {
                    continue;
                }
                decimal qty = PuInv.Num(CoRows.Col(rows[i], "q"));
                if (qty != f.Qty && f.Below(qty))
                {
                    throw new BridgeException(409, "state_mismatch", PoFloor.BelowMsg(f.No));
                }
            }
            CheckGone(rows, floors);
        }

        // 原有行不见了（被删）且有累计 → 409。
        static void CheckGone(List<Dictionary<string, object>> rows, Dictionary<int, PoFloor> floors)
        {
            HashSet<int> now = new HashSet<int>();
            for (int i = 0; i < rows.Count; i++)
            {
                now.Add(CoRows.AsId(CoRows.Col(rows[i], "id")));
            }
            foreach (KeyValuePair<int, PoFloor> pair in floors)
            {
                if (!now.Contains(pair.Key) && pair.Value.Min > 0m)
                {
                    throw new BridgeException(409, "state_mismatch", PoFloor.DeleteMsg(pair.Value.No));
                }
            }
        }
    }

    // 采购订单行的数量下限：已到货、已入库、已开票里最大的（NULL 记 0）。No 是行号 ivouchrowno。
    internal sealed class PoFloor
    {
        internal int No;
        internal decimal Qty;
        internal decimal Min;

        internal bool Below(decimal qty)
        {
            return Min > 0m && qty < Min;
        }

        internal static decimal Max(decimal a, decimal b, decimal c, decimal d)
        {
            return Math.Max(Math.Max(a, b), Math.Max(c, d));
        }

        internal static string BelowMsg(int no)
        {
            return "第 " + no.ToString(CultureInfo.InvariantCulture) + " 行数量不能小于已到货/已入库/已开票数量";
        }

        internal static string DeleteMsg(int no)
        {
            return "第 " + no.ToString(CultureInfo.InvariantCulture) + " 行已有到货/入库/开票，不能删除";
        }
    }
}
