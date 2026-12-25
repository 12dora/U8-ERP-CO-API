using System;
using System.Collections.Generic;

namespace U8Co
{
    // 生单来的销售单据修改（SaleEditMore）的回写基准与核对，复用生单、删除的锁定 SQL 与核对函数。每一行（含没改的，应变 0）都核对：
    // 发货单：订单行 iFHQuantity = 基准 + Σ(新 − 旧)，iFHMoney = 基准 + Σ(新 iSum − 旧 iSum)，fretquantity 不变。
    // 退货单：按少退的数 Σ(|旧| − |新|) 核对原行 iRetQuantity、fretqtywkp/ykp，订单行 fretquantity、iFHQuantity，
    //   并核对订单行 iFHMoney = 基准 + Σ(新 iSum − 旧 iSum)（退货 iSum 为负，实测与 U8 一致）。
    // 销售发票（蓝字 / 参照退货单红字）：发货行 iSettleQuantity = 基准 + Σ(新 − 旧)，订单行 iKPQuantity = 基准 + Σ(新 − 旧)，
    //   订单行 iKPMoney = 基准 + Σ(新 iSum − 旧 iSum)（原币含税价税合计，实测与 U8 一致）。
    internal static partial class SaleGen
    {
        const string KpLockSql = "select convert(varchar(40), isnull(iKPQuantity,0)) as kp, "
            + "convert(varchar(40), isnull(iKPMoney,0)) as kpm from SO_SODetails with (updlock, holdlock) where iSOsID=?";
        const string KpNowSql = "select convert(varchar(40), isnull(iKPQuantity,0)) as kp, "
            + "convert(varchar(40), isnull(iKPMoney,0)) as kpm from SO_SODetails where iSOsID=?";
        const string FhMoneyLockSql = "select convert(varchar(40), isnull(iFHMoney,0)) as fhm "
            + "from SO_SODetails with (updlock, holdlock) where iSOsID=?";
        const string FhMoneyNowSql = "select convert(varchar(40), isnull(iFHMoney,0)) as fhm from SO_SODetails where iSOsID=?";

        internal static SaleEditBack EditBase(object conn, SaleEditPlan plan)
        {
            SaleEditBack back = new SaleEditBack();
            back.Kind = plan.Kind.Name;
            if (plan.Invoice)
            {
                SettleBase(conn, plan, back.Settle);
                KpBase(conn, plan, back.Kp);
                return back;
            }
            if (plan.Red)
            {
                back.Invoiced = CoRows.FlagOf(Rows.One(conn, NeedBillSql, new object[] { plan.Id }), "bneedbill");
            }
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow row = plan.Rows[i];
                decimal sumDelta = row.NewSum() - row.OldSum;
                if (!plan.Red)
                {
                    if (row.SoLine > 0)
                    {
                        AddSo(conn, back.So, row.SoLine, row.New - row.Old);
                        AddSoMoney(conn, back.SoMoney, row.SoLine, sumDelta);
                    }
                    continue;
                }
                decimal less = Math.Abs(row.Old) - Math.Abs(row.New);
                // 挂退货申请单行的行：少退多少，申请行 fretqty（负数）加多少（同删除退货单）。
                AddApp(conn, back.Apps, row.App, less);
                if (row.Src > 0)
                {
                    AddOrig(conn, back.Orig, row.Src, less, back.Invoiced);
                }
                if (row.SoLine > 0)
                {
                    AddSo(conn, back.So, row.SoLine, less);
                    AddSoMoney(conn, back.SoMoney, row.SoLine, sumDelta);
                }
            }
            return back;
        }

        internal static void EditCheck(object conn, WorkItem item, SaleEditBack back)
        {
            if (back.Kind == "sale_invoice")
            {
                RequireKp(conn, item, back.Kp);
                RequireSettled(conn, item, back.Settle);
                return;
            }
            if (back.Kind == SaleReturn.KindName)
            {
                RequireUndone(conn, item, back.Orig, back.So, back.Apps, back.Invoiced);
                RequireSoMoney(conn, item, back.SoMoney);
                return;
            }
            RequireShipped(conn, item, back.So);
            RequireSoMoney(conn, item, back.SoMoney);
        }

        // 发货行 → {q, s, w, y, r 基准, 应变}，带 UPDLOCK（RetLockSql）。
        static void SettleBase(object conn, SaleEditPlan plan, Dictionary<int, decimal[]> settle)
        {
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow row = plan.Rows[i];
                if (row.Src <= 0)
                {
                    continue;
                }
                decimal[] slot;
                if (!settle.TryGetValue(row.Src, out slot))
                {
                    Dictionary<string, object> found = Rows.One(conn, RetLockSql, new object[] { row.Src });
                    if (found == null)
                    {
                        throw new BridgeException(409, "state_mismatch", "发货单行不存在");
                    }
                    slot = new decimal[] {
                        RoomNum(found, "q"), RoomNum(found, "s"), RoomNum(found, "w"), RoomNum(found, "y"), RoomNum(found, "r"), 0m
                    };
                    settle[row.Src] = slot;
                }
                slot[5] = slot[5] + row.New - row.Old;
            }
        }

        // 订单行 → {iKPQuantity 基准, 数量应变, iKPMoney 基准, 金额应变}，带 UPDLOCK。
        static void KpBase(object conn, SaleEditPlan plan, Dictionary<int, decimal[]> kp)
        {
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow row = plan.Rows[i];
                if (row.SoLine <= 0)
                {
                    continue;
                }
                decimal[] slot;
                if (!kp.TryGetValue(row.SoLine, out slot))
                {
                    Dictionary<string, object> found = Rows.One(conn, KpLockSql, new object[] { row.SoLine });
                    if (found == null)
                    {
                        continue;
                    }
                    slot = new decimal[] { PuInv.Num(CoRows.Col(found, "kp")), 0m, PuInv.Num(CoRows.Col(found, "kpm")), 0m };
                    kp[row.SoLine] = slot;
                }
                slot[1] = slot[1] + row.New - row.Old;
                slot[3] = slot[3] + row.NewSum() - row.OldSum;
            }
        }

        static void AddSoMoney(object conn, Dictionary<int, decimal[]> map, int soLine, decimal delta)
        {
            decimal[] slot;
            if (!map.TryGetValue(soLine, out slot))
            {
                Dictionary<string, object> found = Rows.One(conn, FhMoneyLockSql, new object[] { soLine });
                if (found == null)
                {
                    return;
                }
                slot = new decimal[] { PuInv.Num(CoRows.Col(found, "fhm")), 0m };
                map[soLine] = slot;
            }
            slot[1] = slot[1] + delta;
        }

        static void RequireSoMoney(object conn, WorkItem item, Dictionary<int, decimal[]> soMoney)
        {
            foreach (KeyValuePair<int, decimal[]> pair in soMoney)
            {
                decimal[] slot = pair.Value;
                Dictionary<string, object> row = Rows.One(conn, FhMoneyNowSql, new object[] { pair.Key });
                decimal now = row == null ? 0m : PuInv.Num(CoRows.Col(row, "fhm"));
                if (row != null && Math.Abs(now - (slot[0] + slot[1])) <= 0.02m)
                {
                    continue;
                }
                NoteBack(item, "订单行" + Id(pair.Key) + " iFHMoney " + Num(slot[0]) + "→" + Num(now) + " 应变 " + Num(slot[1]));
                throw new BridgeException(409, "u8_rejected", "U8 没有按修改回写销售订单的累计发货金额");
            }
        }

        static void RequireKp(object conn, WorkItem item, Dictionary<int, decimal[]> kp)
        {
            foreach (KeyValuePair<int, decimal[]> pair in kp)
            {
                decimal[] slot = pair.Value;
                Dictionary<string, object> row = Rows.One(conn, KpNowSql, new object[] { pair.Key });
                decimal qty = row == null ? 0m : PuInv.Num(CoRows.Col(row, "kp"));
                decimal money = row == null ? 0m : PuInv.Num(CoRows.Col(row, "kpm"));
                if (row != null && StockUnits.QtySame(qty, slot[0] + slot[1]) && Math.Abs(money - (slot[2] + slot[3])) <= 0.02m)
                {
                    continue;
                }
                NoteBack(item, "订单行" + Id(pair.Key) + " kp " + Num(slot[0]) + "→" + Num(qty) + " 应变 " + Num(slot[1])
                    + " kpm " + Num(slot[2]) + "→" + Num(money) + " 应变 " + Num(slot[3]));
                throw new BridgeException(409, "u8_rejected", "U8 没有按修改回写销售订单的累计开票数量或金额");
            }
        }

        static void RequireShipped(object conn, WorkItem item, Dictionary<int, decimal[]> so)
        {
            foreach (KeyValuePair<int, decimal[]> pair in so)
            {
                decimal[] slot = pair.Value;
                Dictionary<string, object> row = Rows.One(conn, SoNowSql, new object[] { pair.Key });
                decimal ret = row == null ? 0m : PuInv.Num(CoRows.Col(row, "ret"));
                decimal fh = row == null ? 0m : PuInv.Num(CoRows.Col(row, "fh"));
                if (row != null && StockUnits.QtySame(ret, slot[0]) && StockUnits.QtySame(fh, slot[1] + slot[2]))
                {
                    continue;
                }
                NoteBack(item, "订单行" + Id(pair.Key) + " fh " + Num(slot[1]) + "→" + Num(fh) + " 应变 " + Num(slot[2])
                    + " fret " + Num(slot[0]) + "→" + Num(ret));
                throw new BridgeException(409, "u8_rejected", "U8 没有按修改回写销售订单的累计发货数量");
            }
        }

        static void RequireSettled(object conn, WorkItem item, Dictionary<int, decimal[]> settle)
        {
            foreach (KeyValuePair<int, decimal[]> pair in settle)
            {
                decimal[] b = pair.Value;
                Dictionary<string, object> row = Rows.One(conn, RetNowSql, new object[] { pair.Key });
                decimal s = row == null ? 0m : RoomNum(row, "s");
                bool same = row != null && StockUnits.QtySame(RoomNum(row, "q"), b[0])
                    && StockUnits.QtySame(RoomNum(row, "w"), b[2]) && StockUnits.QtySame(RoomNum(row, "y"), b[3])
                    && StockUnits.QtySame(RoomNum(row, "r"), b[4]);
                if (same && StockUnits.QtySame(s, b[1] + b[5]))
                {
                    continue;
                }
                NoteBack(item, "发货行" + Id(pair.Key) + " settle " + Num(b[1]) + "→" + Num(s) + " 应变 " + Num(b[5])
                    + (same ? "" : " 其他累计有变"));
                throw new BridgeException(409, "u8_rejected", "U8 没有按修改回写发货单的累计开票数量");
            }
        }
    }

    // Orig：原发货行 → {iRetQuantity 基准, fretqtywkp / fretqtyykp 基准, 应变}；
    // So：订单行 → {fretquantity 基准, iFHQuantity 基准, 应变}；SoMoney：订单行 → {iFHMoney 基准, 金额应变}；
    // Settle：发货行 → {iQuantity, iSettleQuantity, fretqtywkp, fretqtyykp, iRetQuantity 基准, 应变}；
    // Kp：订单行 → {iKPQuantity 基准, 数量应变, iKPMoney 基准, 金额应变}；
    // Apps：退货申请单行 → {fretqty 基准, 应变, 行在否}。
    internal sealed class SaleEditBack
    {
        internal string Kind;
        internal bool Invoiced;
        internal Dictionary<int, decimal[]> Orig = new Dictionary<int, decimal[]>();
        internal Dictionary<int, decimal[]> Apps = new Dictionary<int, decimal[]>();
        internal Dictionary<int, decimal[]> So = new Dictionary<int, decimal[]>();
        internal Dictionary<int, decimal[]> SoMoney = new Dictionary<int, decimal[]>();
        internal Dictionary<int, decimal[]> Settle = new Dictionary<int, decimal[]>();
        internal Dictionary<int, decimal[]> Kp = new Dictionary<int, decimal[]>();
    }
}
