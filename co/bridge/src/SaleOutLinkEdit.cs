using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售发票修改（vouchers/update，含改数量、删行、新增行）的销售出库关联与 fSettleQty 核对。
    // 复用 SaleOutLink 同一套锁定、SettleStep、补记与未关联出库行保护（1a20809），不另建属主。
    internal static partial class SaleOutLink
    {
        const string LineOutIdSql = "select convert(varchar(20), isnull(isaleoutid, 0)) as v from SaleBillVouchs where AutoID=?";
        const string OutMetaLockSql = "select h.cCode as code, convert(varchar(40), isnull(r.iQuantity, 0)) as q, "
            + "convert(varchar(40), isnull(r.fSettleQty, 0)) as s "
            + "from rdrecords32 r with (updlock, holdlock) inner join rdrecord32 h on h.ID=r.ID where r.AutoID=?";

        internal sealed class OutEditSnap
        {
            // rdrecords32.AutoID → {保存前 fSettleQty, 期望变化量}
            internal Dictionary<int, decimal[]> Moves = new Dictionary<int, decimal[]>();
            internal Dictionary<int, string> Codes = new Dictionary<int, string>();
            internal Dictionary<int, decimal> Foreign = new Dictionary<int, decimal>();
        }

        // 事务内 Save 之前：锁定所有涉及的出库行（已有改数/删行 + 新增行关联）记 fSettleQty 基准，
        // 核对新增关联出库行仍有剩余，并锁定新增来源行上未关联的 DispatchLists.isaleoutid（1a20809）。
        internal static OutEditSnap CaptureEdit(object conn, SaleEditPlan plan)
        {
            if (plan == null || !plan.Invoice)
            {
                return null;
            }
            OutEditSnap snap = new OutEditSnap();
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                CaptureEditRow(conn, snap, plan.Rows[i]);
            }
            if (plan.AddSrcLines.Count > 0)
            {
                snap.Foreign = CaptureForeign(conn, plan.AddSrcLines.ToArray(), plan.AddOuts);
            }
            return snap;
        }

        static void CaptureEditRow(object conn, OutEditSnap snap, SaleEditRow row)
        {
            if (row.Added)
            {
                if (row.OutLink != null)
                {
                    CaptureAddedOut(conn, snap, row.OutLink);
                }
                return;
            }
            decimal delta = row.New - row.Old;
            if (row.OutId <= 0 || delta == 0m)
            {
                return;
            }
            AddOutMove(conn, snap, row.OutId, delta);
        }

        static void CaptureAddedOut(object conn, OutEditSnap snap, OutLink link)
        {
            Dictionary<string, object> locked = Rows.One(conn, OutMetaLockSql, new object[] { link.AutoId });
            if (locked == null)
            {
                throw new BridgeException(409, "state_mismatch", "关联的销售出库行不存在");
            }
            decimal qty = Num(CoRows.Col(locked, "q"));
            decimal settled = Num(CoRows.Col(locked, "s"));
            link.Settled = settled;
            decimal[] slot = EnsureOutSlot(snap, link.AutoId, CoRows.Col(locked, "code"), settled);
            decimal next = slot[0] + slot[1] + link.Take;
            if ((link.Take > 0m && StockUnits.QtyOver(next, qty)) || (link.Take < 0m && StockUnits.QtyOver(qty, next)))
            {
                throw new BridgeException(409, "state_mismatch", "超过销售出库单 " + link.Code + " 的可开票数量");
            }
            slot[1] = slot[1] + link.Take;
        }

        static void AddOutMove(object conn, OutEditSnap snap, int outId, decimal delta)
        {
            decimal[] slot;
            if (!snap.Moves.TryGetValue(outId, out slot))
            {
                Dictionary<string, object> locked = Rows.One(conn, OutMetaLockSql, new object[] { outId });
                if (locked == null)
                {
                    return;
                }
                slot = EnsureOutSlot(snap, outId, CoRows.Col(locked, "code"), Num(CoRows.Col(locked, "s")));
            }
            slot[1] = slot[1] + delta;
        }

        static decimal[] EnsureOutSlot(OutEditSnap snap, int outId, string code, decimal before)
        {
            decimal[] slot;
            if (!snap.Moves.TryGetValue(outId, out slot))
            {
                slot = new decimal[] { before, 0m };
                snap.Moves[outId] = slot;
                snap.Codes[outId] = code ?? "";
            }
            return slot;
        }

        // 事务内 Save 之后、提交之前：核对新增行的 isaleoutid 落位，按 SettleStep 核对 / 补记所有涉及出库行的 fSettleQty，
        // 并确认未关联出库行未变动（1a20809）。
        internal static void VerifyEdit(object conn, WorkItem item, SaleEditPlan plan, OutEditSnap snap)
        {
            if (snap == null)
            {
                return;
            }
            VerifyAddedLinks(conn, plan);
            foreach (KeyValuePair<int, decimal[]> pair in snap.Moves)
            {
                VerifyOutMove(conn, item, pair.Key, snap.Codes[pair.Key], pair.Value[0], pair.Value[1]);
            }
            AssertForeignUnchanged(conn, item, snap.Foreign);
        }

        static void VerifyAddedLinks(object conn, SaleEditPlan plan)
        {
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow row = plan.Rows[i];
                if (!row.Added || row.SavedLineId <= 0)
                {
                    continue;
                }
                int got = CoRows.AsId(Rows.Scalar(conn, LineOutIdSql, new object[] { row.SavedLineId }));
                int want = row.OutLink == null ? 0 : row.OutLink.AutoId;
                if (got != want)
                {
                    throw new BridgeException(409, "u8_rejected",
                        want > 0 ? ("发票新增行没有落下与销售出库单 " + row.OutLink.Code + " 的关联")
                            : "发票新增行意外保留了未关联的销售出库行（isaleoutid），已回滚");
                }
            }
        }

        static void VerifyOutMove(object conn, WorkItem item, int outId, string code, decimal before, decimal delta)
        {
            decimal want = SaleGen.RoundQty(before + delta);
            decimal had = SaleGen.RoundQty(Num(Rows.Scalar(conn, SettledSql, new object[] { outId })));
            CoRows.Note(item, "修改发票 出库行 " + outId + " fSettleQty " + before + "→" + had + " 应为 " + want);
            string step = SettleStep(SaleGen.RoundQty(before), SaleGen.RoundQty(delta), had);
            if (step == "apply")
            {
                if (CoTrans.Count(conn) == "0")
                {
                    throw SettleTranGone(code);
                }
                GlSql.Exec(conn, SettleSql, new object[] { delta.ToString(CultureInfo.InvariantCulture), outId });
                had = SaleGen.RoundQty(Num(Rows.Scalar(conn, SettledSql, new object[] { outId })));
                step = had == want ? "ok" : "refuse";
            }
            if (step != "ok")
            {
                throw new BridgeException(409, "u8_rejected", "销售出库单 " + code + " 的已开票数量回读为 " + had
                    + "，应为 " + want + "（保存前 " + before + "）；已回滚");
            }
        }
    }
}
