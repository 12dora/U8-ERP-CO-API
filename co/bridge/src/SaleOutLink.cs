using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一行销售出库行（rdrecords32）与发票行的对应：发货行 iDLsID 找到的、数量够本次开票的出库行。
    internal sealed class OutLink
    {
        internal int AutoId;
        internal string Code;
        internal decimal Qty;
        internal decimal Settled;
        // 本次发票行数量。
        internal decimal Take;
        // 出库单制单时间与单据日期（写后一致性只读校验用于判断保存时是否已存在）。
        internal string MakeTime;
        internal string OutDate;
    }

    // 发货单 / 退货单生成的销售发票，出库单先于发票时的关联（与 U8 界面一致，蓝字与含退货行的红字发票都核对过）：
    // 蓝字行（take > 0）匹配 iDLsID 相同且 iQuantity > 0 的出库行，红字退货行（take < 0）匹配 iDLsID 相同且 iQuantity < 0 的红字出库行；
    // 发票行 isaleoutid = 该出库行 AutoID，cbsaleout = 出库单号；没有匹配（含未出库或剩余不够）时显式清空行上 isaleoutid / cbsaleout（不保留 U8 从退货单抄来的原蓝字出库行）；
    // 发票表头 csaleout = 第一行的出库单号（蓝字或红字，第一行没关联就清空）；
    // 出库行 fSettleQty 增加本次发票行数量（带符号：蓝字正、红字负；= 所有关联它的发票行数量之和，可分多张发票）。
    // 保存前后另保护来源发货 / 退货行 DispatchLists.isaleoutid 指向但未被本次发票关联的出库行（如 U8 客户端生成退货单抄来的原蓝字出库行）：其 fSettleQty 不得变动，否则 409 回滚。
    // 删除发票时 U8 回退所关联出库行的 fSettleQty（−b.iQuantity），删除后在同一事务内核对回退。
    // 关联之后「库存单据删除前检查」（StockCo.Billed / SaleSql）才认得这张出库单已开票，修改、删除会被拒绝。
    internal static partial class SaleOutLink
    {
        const string OutsSql = "select r.AutoID, h.cCode, r.iQuantity, isnull(r.fSettleQty, 0) as fSettleQty, "
            + "convert(varchar(19), h.dnmaketime, 120) as dnmaketime, convert(varchar(10), h.dDate, 23) as dDate "
            + "from rdrecords32 r join rdrecord32 h on h.ID = r.ID where r.iDLsID=? and isnull(r.iQuantity, 0) <> 0 order by r.AutoID";
        const string SettleSql = "update rdrecords32 set fSettleQty = isnull(fSettleQty, 0) + convert(decimal(28, 9), ?) where AutoID=?";
        const string SettledSql = "select convert(varchar(40), fSettleQty) as v from rdrecords32 where AutoID=?";
        const string SettledLockSql = "select convert(varchar(40), isnull(fSettleQty, 0)) as v "
            + "from rdrecords32 with (updlock, holdlock) where AutoID=?";
        const string DispOutIdSql = "select convert(varchar(20), isnull(isaleoutid, 0)) as v from DispatchLists where iDLsID=?";
        const string DelOutLinesSql = "select isaleoutid, convert(varchar(40), isnull(iQuantity, 0)) as qty "
            + "from SaleBillVouchs where SBVID=? and isnull(isaleoutid, 0) > 0";
        const string LinkedSql = "select convert(varchar(40), count(*)) as v from SaleBillVouchs where isaleoutid=? and sbvid=?";

        // 纯决策（--selftest 与 P02 共用）：出库行数量与本次发票行数量同号（同正或同负）。
        internal static bool SameSign(decimal qty, decimal take)
        {
            return (take > 0m && qty > 0m) || (take < 0m && qty < 0m);
        }

        // 纯决策（--selftest 用）：按出库行顺序取第一个同方向、剩余数量（Qty - Settled）够本次 take 的；
        // 蓝字（take > 0）：Qty > 0 且 Qty - Settled >= take；红字（take < 0）：Qty < 0 且 Qty - Settled <= take（即 |剩余| >= |take|）。
        internal static OutLink Pick(List<OutLink> outs, decimal take)
        {
            if (outs == null || take == 0m)
            {
                return null;
            }
            for (int i = 0; i < outs.Count; i++)
            {
                OutLink one = outs[i];
                if (one == null || !SameSign(one.Qty, take))
                {
                    continue;
                }
                decimal rem = one.Qty - one.Settled;
                if (!(take > 0m ? StockUnits.QtyOver(take, rem) : StockUnits.QtyOver(rem, take)))
                {
                    one.Take = take;
                    return one;
                }
            }
            return null;
        }

        internal static List<OutLink> ReadOuts(object conn, int dlLineId)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, OutsSql, new object[] { dlLineId }, 50);
            List<OutLink> outs = new List<OutLink>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                OutLink one = new OutLink();
                one.AutoId = CoRows.AsId(CoRows.Col(rows[i], "AutoID"));
                one.Code = CoRows.Col(rows[i], "cCode").Trim();
                one.Qty = Num(CoRows.Col(rows[i], "iQuantity"));
                one.Settled = Num(CoRows.Col(rows[i], "fSettleQty"));
                one.MakeTime = CoRows.Col(rows[i], "dnmaketime").Trim();
                one.OutDate = CoRows.Col(rows[i], "dDate").Trim();
                outs.Add(one);
            }
            return outs;
        }

        internal static OutLink Find(object conn, int dlLineId, decimal take)
        {
            if (take == 0m)
            {
                return null;
            }
            return Pick(ReadOuts(conn, dlLineId), take);
        }

        // 纯决策（--selftest 用）：有关联写 AutoID 与出库单号，没有关联返回 null（交给 DomRows.Set 显式清掉属性）。
        internal static bool LineFields(OutLink link, out string outId, out string outCode)
        {
            if (link != null)
            {
                outId = link.AutoId.ToString(CultureInfo.InvariantCulture);
                outCode = link.Code;
                return true;
            }
            outId = null;
            outCode = null;
            return false;
        }

        // 发票表体行：写关联的出库行。
        internal static void PinLine(object dom, object row, OutLink link)
        {
            DomRows.Set(dom, row, "isaleoutid", link.AutoId.ToString(CultureInfo.InvariantCulture));
            DomRows.Set(dom, row, "cbsaleout", link.Code);
        }

        // 发票表体行：显式清空 isaleoutid / cbsaleout（DOM 行上原本没有该属性时 DomRows.Set(null) 不动行）。
        internal static void ClearLine(object dom, object row)
        {
            DomRows.Set(dom, row, "isaleoutid", null);
            DomRows.Set(dom, row, "cbsaleout", null);
        }

        // 发票表体行统一落位：挑到出库行就钉住，没挑到就显式清空（不留 U8 从退货单抄来的原蓝字出库行）。
        internal static void ApplyLine(object dom, object row, OutLink link)
        {
            string outId;
            string outCode;
            if (LineFields(link, out outId, out outCode))
            {
                DomRows.Set(dom, row, "isaleoutid", outId);
                DomRows.Set(dom, row, "cbsaleout", outCode);
                return;
            }
            ClearLine(dom, row);
        }

        // 纯决策（--selftest 用）：表头 csaleout = 第一行发票行关联的出库单号（蓝字或红字）；第一行没关联（null 占位）就空，不取后面行的。
        internal static string HeadCode(List<OutLink> links)
        {
            return links != null && links.Count > 0 && links[0] != null ? links[0].Code : "";
        }

        // 发票表头：第一行有关联就写它的出库单号，否则清空（DOM 上无属性时为空操作）。
        internal static void PinHead(object dom, object row, List<OutLink> links)
        {
            string code = HeadCode(links);
            DomRows.Set(dom, row, "csaleout", code.Length > 0 ? code : null);
        }

        // 保存之后、提交之前（同一事务）：核对发票行已落关联，出库行 fSettleQty 比保存前多出本次数量（带符号：蓝字正、红字负）。
        // 先回读，只在读到的仍是保存前的值（U8 没记）时才由桥补记并再回读；已记（保存前 + 本次）不写，其它任何数都不写、409 回滚，所以不会叠在 U8 自己的增量上。
        internal static void Settle(object conn, WorkItem item, List<OutLink> links, int invoiceId)
        {
            for (int i = 0; links != null && i < links.Count; i++)
            {
                SettleOne(conn, item, links[i], invoiceId);
            }
        }

        static void SettleOne(object conn, WorkItem item, OutLink link, int invoiceId)
        {
            if (link == null)
            {
                return;
            }
            object[] key = new object[] { link.AutoId, invoiceId };
            if (Rows.Scalar(conn, LinkedSql, key) != "1")
            {
                throw new BridgeException(409, "u8_rejected", "发票行没有落下与销售出库单 " + link.Code + " 的关联");
            }
            decimal want = link.Settled + link.Take;
            decimal had = Num(Rows.Scalar(conn, SettledSql, new object[] { link.AutoId }));
            CoRows.Note(item, "出库行 " + link.AutoId + " fSettleQty 保存前 " + link.Settled + "，保存后 " + had + "，应为 " + want);
            string step = SettleStep(link.Settled, link.Take, had);
            if (step == "apply")
            {
                if (CoTrans.Count(conn) == "0")
                {
                    throw SettleTranGone(link.Code);
                }
                GlSql.Exec(conn, SettleSql, new object[] { link.Take.ToString(CultureInfo.InvariantCulture), link.AutoId });
                had = Num(Rows.Scalar(conn, SettledSql, new object[] { link.AutoId }));
                step = had == want ? "ok" : "refuse";
            }
            if (step != "ok")
            {
                throw new BridgeException(409, "u8_rejected", "销售出库单 " + link.Code + " 的已开票数量回读为 " + had + "，应为 " + want
                    + "（保存前 " + link.Settled + "）；已回滚");
            }
        }

        // 纯决策（--selftest 用）：保存后回读 had 与保存前 before、本次数量 take 的关系（符号无关，正负均适用）。
        // = before + take：U8 已记，什么都不写（不叠加）；= before：U8 没记，由桥补记 take；其余（别的发票同时开、取整等）一律拒绝，不写。
        internal static string SettleStep(decimal before, decimal take, decimal had)
        {
            if (had == before + take)
            {
                return "ok";
            }
            return had == before ? "apply" : "refuse";
        }

        // 纯决策（--selftest 用）：补记 fSettleQty 前事务已归零，U8 可能已自行提交发票；报 504 outcome_unknown，不得报 409 诱导重试。
        internal static BridgeException SettleTranGone(string outCode)
        {
            return new BridgeException(504, "outcome_unknown",
                "U8 已自行提交，发票可能已保存，未补记销售出库单 " + outCode + " 的已开票数量；请先查发票与出库单核对，不要直接重试");
        }

        // 纯决策（--selftest 用）：从来源发货 / 退货行 DispatchLists.isaleoutid 中筛出不在本次关联名单里、需要保护的出库行 AutoID（去重）。
        internal static List<int> ForeignTargets(int[] dispOutIds, List<OutLink> links)
        {
            HashSet<int> linked = LinkedIds(links);
            List<int> list = new List<int>();
            if (dispOutIds == null)
            {
                return list;
            }
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < dispOutIds.Length; i++)
            {
                int id = dispOutIds[i];
                if (id > 0 && !linked.Contains(id) && seen.Add(id))
                {
                    list.Add(id);
                }
            }
            return list;
        }

        static HashSet<int> LinkedIds(List<OutLink> links)
        {
            HashSet<int> linked = new HashSet<int>();
            if (links == null)
            {
                return linked;
            }
            for (int i = 0; i < links.Count; i++)
            {
                if (links[i] != null && links[i].AutoId > 0)
                {
                    linked.Add(links[i].AutoId);
                }
            }
            return linked;
        }

        // 纯决策（--selftest 用）：未关联出库行的 fSettleQty 保存前后必须相等。
        internal static bool ForeignUnchanged(decimal before, decimal after)
        {
            return before == after;
        }

        internal static int[] LineIds(List<InvPinLine> lines)
        {
            int[] ids = new int[lines == null ? 0 : lines.Count];
            for (int i = 0; i < ids.Length; i++)
            {
                ids[i] = lines[i].SrcLine;
            }
            return ids;
        }

        // SoSave.SaveFresh 用：仅销售发票收集未关联出库行基准；其余单据返回 null。
        internal static Dictionary<int, decimal> CaptureForeignFor(object conn, string kindName, SalePins pins)
        {
            if (kindName != SalePins.Invoice || pins == null)
            {
                return null;
            }
            return CaptureForeign(conn, LineIds(pins.InvLines), pins.Outs);
        }

        // SoSave.SaveFresh 用：提交前经 StockCall.AfterCheck 核对未关联出库行未被改动（事务仍在 409 回滚，已自提交 504）。
        internal static void CheckForeignAfter(object conn, WorkItem item, Dictionary<int, decimal> foreign, string no)
        {
            if (foreign == null || foreign.Count == 0)
            {
                return;
            }
            StockCall.AfterCheck(conn, item, delegate(object c) { AssertForeignUnchanged(c, item, foreign); }, "单据 " + no);
        }

        // 事务内保存前：读来源发货 / 退货行的 DispatchLists.isaleoutid，对不在本次关联名单里的出库行加锁记 fSettleQty 基准。
        internal static Dictionary<int, decimal> CaptureForeign(object conn, int[] dlLineIds, List<OutLink> links)
        {
            Dictionary<int, decimal> foreign = new Dictionary<int, decimal>();
            if (dlLineIds == null || dlLineIds.Length == 0)
            {
                return foreign;
            }
            int[] dispOutIds = new int[dlLineIds.Length];
            for (int i = 0; i < dlLineIds.Length; i++)
            {
                if (dlLineIds[i] > 0)
                {
                    dispOutIds[i] = CoRows.AsId(Rows.Scalar(conn, DispOutIdSql, new object[] { dlLineIds[i] }));
                }
            }
            List<int> targets = ForeignTargets(dispOutIds, links);
            for (int i = 0; i < targets.Count; i++)
            {
                Dictionary<string, object> row = Rows.One(conn, SettledLockSql, new object[] { targets[i] });
                if (row != null)
                {
                    foreign[targets[i]] = Num(CoRows.Col(row, "v"));
                }
            }
            return foreign;
        }

        // 事务内保存后：核对未关联出库行的 fSettleQty 未被本次保存改动（防止退货行沿用原蓝字出库行扣减原出库已开票数）；变动则 409 回滚。
        internal static void AssertForeignUnchanged(object conn, WorkItem item, Dictionary<int, decimal> foreign)
        {
            if (foreign == null || foreign.Count == 0)
            {
                return;
            }
            foreach (KeyValuePair<int, decimal> pair in foreign)
            {
                decimal now = Num(Rows.Scalar(conn, SettledSql, new object[] { pair.Key }));
                if (ForeignUnchanged(pair.Value, now))
                {
                    continue;
                }
                CoRows.Note(item, "未关联出库行 " + pair.Key + " fSettleQty 意外变动 " + pair.Value + "→" + now);
                throw new BridgeException(409, "u8_rejected", "保存发票意外改动了未关联销售出库行（" + pair.Key
                    + "）的已开票数量（" + pair.Value + "→" + now + "）；已回滚");
            }
        }

        // 纯决策（--selftest 用）：删除发票后，所关联出库行的 fSettleQty 须按 −b.iQuantity 回退（蓝字减、红字加回，含旧逻辑误挂原蓝字出库行的恢复）。
        internal static bool DeleteRestoredOk(decimal before, decimal after, decimal delta)
        {
            return Math.Abs(SaleGen.RoundQty(after) - SaleGen.RoundQty(before + delta)) <= 0.000001m;
        }

        // 事务内删除前：锁定发票全部关联出库行并记 fSettleQty 基准与应变量（−b.iQuantity）。
        internal static Dictionary<int, decimal[]> CaptureDelete(object conn, int sbvid)
        {
            Dictionary<int, decimal[]> moves = new Dictionary<int, decimal[]>();
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, DelOutLinesSql, new object[] { sbvid });
            for (int i = 0; i < rows.Count; i++)
            {
                int outId = CoRows.AsId(CoRows.Col(rows[i], "isaleoutid"));
                decimal qty = SaleGen.RoundQty(Num(CoRows.Col(rows[i], "qty")));
                if (outId <= 0 || qty == 0m)
                {
                    continue;
                }
                decimal[] slot;
                if (!moves.TryGetValue(outId, out slot))
                {
                    Dictionary<string, object> rd = Rows.One(conn, SettledLockSql, new object[] { outId });
                    if (rd == null)
                    {
                        continue;
                    }
                    slot = new decimal[] { Num(CoRows.Col(rd, "v")), 0m };
                    moves[outId] = slot;
                }
                slot[1] = slot[1] - qty;
            }
            return moves;
        }

        // 事务内删除后：核对全部关联出库行的 fSettleQty 回到发票前的值，不符 409 回滚。
        internal static void VerifyDelete(object conn, WorkItem item, int sbvid, Dictionary<int, decimal[]> moves)
        {
            if (moves == null || moves.Count == 0)
            {
                return;
            }
            foreach (KeyValuePair<int, decimal[]> pair in moves)
            {
                decimal now = Num(Rows.Scalar(conn, SettledSql, new object[] { pair.Key }));
                decimal before = pair.Value[0];
                decimal delta = pair.Value[1];
                CoRows.Note(item, "删除发票 " + sbvid + " 出库行 " + pair.Key
                    + " fSettleQty " + before + "→" + now + " 应变 " + delta);
                if (!DeleteRestoredOk(before, now, delta))
                {
                    throw new BridgeException(409, "u8_rejected", "删除销售发票后，销售出库行（" + pair.Key
                        + "）的已开票数量未回退（" + before + "→" + now + "）；已回滚");
                }
            }
        }

        static decimal Num(string text)
        {
            decimal value;
            if (text != null && decimal.TryParse(text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out value))
            {
                return value;
            }
            return 0m;
        }
    }
}
