using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 蓝字销售发票并入已开票退货单行（bReturnFlag=1 且 bneedbill=1）的开关、纯规则与保存 / 删除回写核对：
    // - 开关：config.json 的 allowMixedReturnInvoices（缺省 false），控制发货单路径接受退货来源与退货单路径多来源 sources。
    // - 整张发票：仅当含退货行时检查——至少一行蓝字行、净数量 > 0、净价税合计 > 0，否则 400（纯蓝字行为不变）。
    // - 保存前事务内加 UPDLOCK/HOLDLOCK 重核退货单表头（仍已审核、未关闭、bneedbill=1）、退货行未关闭且余量足够、
    //   并锁退货行与所挂订单行（含同单蓝字行共用同一 iSOsID 的净变动）；
    //   保存后提交前（StockCall.AfterCheck）核对退货行 iSettleQuantity 精确变动、订单行 iKPQuantity 精确变动，
    //   退货行 iSettleNum 与保存后的 SaleBillVouchs.iSum 核对（容忍保存时未变、留待复核才写）。
    // - 删除蓝字销售发票时：如含退货单行，删除前事务内加锁记基准，删除后（StockCall.AfterCheck）核对退货行
    //   iSettleQuantity / iSettleNum 与订单行 iKPQuantity 均已回退，否则 409 回滚（U8 已自行提交时 504）。
    internal static partial class SaleGen
    {
        internal const string ErrReturnNotBillable = "return_not_billable";
        internal const string ErrQtySignMismatch = "quantity_sign_mismatch";
        internal const string ErrRedOnly = "red_only_not_allowed";
        internal const string ErrNetNotPositive = "net_not_positive";

        const string MixedHeadLockSql = "select cVerifier, cCloser, isnull(bReturnFlag,0) as bReturnFlag, "
            + "isnull(bneedbill,0) as bneedbill from DispatchList with (updlock, holdlock) where DLID=?";
        const string MixedLockSql = "select cSCloser, convert(varchar(40), isnull(iQuantity,0)) as q, "
            + "convert(varchar(40), isnull(iSettleQuantity,0)) as s, "
            + "convert(varchar(40), isnull(iSettleNum,0)) as m, "
            + "convert(varchar(40), isnull(fretqtywkp,0)) as w "
            + "from DispatchLists with (updlock, holdlock) where iDLsID=?";
        const string MixedNowSql = "select convert(varchar(40), isnull(iSettleQuantity,0)) as s, "
            + "convert(varchar(40), isnull(iSettleNum,0)) as m from DispatchLists where iDLsID=?";
        const string MixedSavedSumSql = "select iDLsID, convert(varchar(40), isnull(sum(iSum),0)) as amt "
            + "from SaleBillVouchs where SBVID=? group by iDLsID";
        const string MixedDelLinesSql = "select b.iDLsID, isnull(l.iSOsID,0) as iSOsID, "
            + "convert(varchar(40), isnull(b.iQuantity,0)) as qty, "
            + "convert(varchar(40), isnull(b.iSum,0)) as amt from SaleBillVouchs b "
            + "inner join DispatchLists l on l.iDLsID=b.iDLsID "
            + "inner join DispatchList d on d.DLID=l.DLID "
            + "where b.SBVID=? and isnull(d.bReturnFlag,0)=1 and d.cVouchType='05'";
        const string MixedDelAllSoSql = "select isnull(l.iSOsID,0) as iSOsID, "
            + "convert(varchar(40), isnull(b.iQuantity,0)) as qty from SaleBillVouchs b "
            + "inner join DispatchLists l on l.iDLsID=b.iDLsID where b.SBVID=?";

        const string SourceKindSql = "select convert(varchar(5), isnull(bReturnFlag,0)) as red from DispatchList where DLID=?";

        // meta 用的开关值（AppHost 启动时设一次）；请求拦截以 item.Config 为准。
        static volatile bool _mixedReturnEnabled;

        internal static void ConfigureMixedReturn(bool on)
        {
            _mixedReturnEnabled = on;
        }

        internal static bool MixedReturnEnabled
        {
            get { return _mixedReturnEnabled; }
        }

        internal static bool AllowsMixedReturn(WorkItem item)
        {
            return item != null && item.Config != null && item.Config.AllowMixedReturnInvoices;
        }

        // 来源单据的实际类型：source_type=dispatch 的来源可以是退货单（同表，bReturnFlag=1），读取权限按退货单判断。
        internal static VoucherKind SourceKind(object conn, VoucherKind asked, int id)
        {
            return asked != null && asked.Name == "dispatch"
                ? SourceKind(asked, Rows.One(conn, SourceKindSql, new object[] { id })) : asked;
        }

        internal static VoucherKind SourceKind(VoucherKind asked, Dictionary<string, object> row)
        {
            return row != null && CoRows.FlagOf(row, "red") ? Kinds.Find(SaleReturn.KindName) : asked;
        }

        // 发货单 / 退货单行可开票余量（唯一属主，带符号）：
        // 蓝字（isReturn=false）= iQuantity - iSettleQuantity - fretqtywkp（非负，不小于 0）；
        // 红字（isReturn=true）= iQuantity - iSettleQuantity（非正，不大于 0）。
        internal static decimal InvoiceRemain(bool isReturn, decimal srcQty, decimal settled, decimal unbilledRet)
        {
            if (isReturn)
            {
                decimal red = srcQty - settled;
                return red > 0m ? 0m : red;
            }
            decimal blue = srcQty - settled - unbilledRet;
            return blue < 0m ? 0m : blue;
        }

        // 纯判断（--selftest 用）：数量或金额的符号必须与来源行一致（红字 < 0，蓝字 > 0）。
        internal static bool SignMatches(bool isReturn, decimal value)
        {
            return isReturn ? value < 0m : value > 0m;
        }

        // 数量按 6 位小数规整（与 QtyText、SalePinsInv 口径一致），避免超过 6 位小数在 Near(1e-6) 比较中出现误差。
        internal static decimal RoundQty(decimal value)
        {
            return Math.Round(value, 6, MidpointRounding.AwayFromZero);
        }

        // 纯判断（--selftest 用）：带符号数量符合来源方向，且绝对值不超过带符号余量的绝对值。
        internal static bool WithinRemain(bool isReturn, decimal qty, decimal remain)
        {
            return SignMatches(isReturn, qty) && SignMatches(isReturn, remain)
                && Math.Abs(qty) <= Math.Abs(remain);
        }

        // 纯计算（--selftest 用）：按来源行数量比例推算行价税合计（2 位小数）；来源数量为 0 时返回 0。
        internal static decimal ScaledSum(decimal srcQty, decimal srcSum, decimal qty)
        {
            if (srcQty == 0m)
            {
                return 0m;
            }
            return Math.Round(srcSum * (qty / srcQty), 2, MidpointRounding.AwayFromZero);
        }

        // 纯判断（--selftest 用）：仅当含退货行时执行蓝字混开发票整单检查（纯蓝字含 0 金额行行为不变）：
        // 至少一行蓝字行、净数量 > 0、净价税合计 > 0。
        internal static void CheckNet(bool[] isReturn, decimal[] qtys, decimal[] sums)
        {
            if (!AnyTrue(isReturn))
            {
                return;
            }
            bool hasBlue = false;
            decimal netQty = 0m;
            decimal netSum = 0m;
            for (int i = 0; i < qtys.Length; i++)
            {
                if (!isReturn[i] && qtys[i] > 0m)
                {
                    hasBlue = true;
                }
                netQty = netQty + qtys[i];
                netSum = netSum + sums[i];
            }
            if (!hasBlue)
            {
                throw new BridgeException(400, ErrRedOnly, "蓝字销售发票至少须包含一行蓝字发货行；纯红字请改用 source_type=sale_return");
            }
            if (netQty <= 0m)
            {
                throw new BridgeException(400, ErrNetNotPositive, "销售发票净数量必须大于 0");
            }
            if (netSum <= 0m)
            {
                throw new BridgeException(400, ErrNetNotPositive, "销售发票净价税合计必须大于 0");
            }
        }

        static bool AnyTrue(bool[] flags)
        {
            for (int i = 0; flags != null && i < flags.Length; i++)
            {
                if (flags[i])
                {
                    return true;
                }
            }
            return false;
        }

        // 计划阶段的整单净额检查（仅含退货行时运行）。
        static void CheckInvoiceNet(ShipLine[] plan)
        {
            if (!HasReturnLine(plan))
            {
                return;
            }
            RunNetCheck(plan, false);
        }

        // FillInvLines 完成 U8 BodyCheck 后的整单净价税合计复核（仅含退货行时运行）。
        static void CheckDomNetSum(ShipLine[] plan)
        {
            if (!HasReturnLine(plan))
            {
                return;
            }
            RunNetCheck(plan, true);
        }

        static void RunNetCheck(ShipLine[] plan, bool useFinal)
        {
            bool[] isRet = new bool[plan.Length];
            decimal[] qtys = new decimal[plan.Length];
            decimal[] sums = new decimal[plan.Length];
            for (int i = 0; i < plan.Length; i++)
            {
                isRet[i] = plan[i].IsReturn;
                qtys[i] = plan[i].Qty;
                sums[i] = useFinal ? plan[i].FinalSum : plan[i].EstSum;
            }
            CheckNet(isRet, qtys, sums);
        }

        // 纯判断（--selftest 用）：事务内重核退货单表头仍存在、仍是已开票退货、已审核且未关闭。
        internal static void CheckReturnHeadOpen(Dictionary<string, object> head)
        {
            if (head == null)
            {
                throw new BridgeException(409, "state_mismatch", "退货单不存在");
            }
            if (!CoRows.FlagOf(head, "bReturnFlag") || !CoRows.FlagOf(head, "bneedbill"))
            {
                throw new BridgeException(409, "state_mismatch", "退货单状态已变化");
            }
            if (CoRows.Col(head, "cVerifier").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据未审核");
            }
            if (CoRows.Col(head, "cCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
        }

        // 纯判断（--selftest 用）：保存含红字行的蓝字发票后，退货行 iSettleQuantity 必须精确变动（6 位小数规整后比对），
        // iSettleNum 容忍「保存时不写、复核才写」（未变放行；一旦变化必须等于保存后的发票行 iSum，容差 0.005）。
        internal static bool RedMoveDeltaOk(
            decimal beforeQty, decimal afterQty, decimal deltaQty,
            decimal beforeNum, decimal afterNum, decimal savedAmt)
        {
            return Near(RoundQty(afterQty), RoundQty(beforeQty + RoundQty(deltaQty)))
                && RedSaveNumOk(beforeNum, afterNum, savedAmt);
        }

        // 纯判断（--selftest 用）：保存后退货行 iSettleNum 要么未变（留待复核才写），要么按保存后的发票行 iSum 准确回写。
        internal static bool RedSaveNumOk(decimal beforeNum, decimal afterNum, decimal savedAmt)
        {
            return Math.Abs(afterNum - beforeNum) <= 0.005m
                || Math.Abs(afterNum - (beforeNum + savedAmt)) <= 0.005m;
        }

        // 纯判断（--selftest 用）：删除含红字行的蓝字发票后，退货行 iSettleQuantity 回到发票前的值。
        internal static bool RedDeleteRestoredOk(decimal beforeQty, decimal afterQty, decimal lineQty)
        {
            return Near(RoundQty(afterQty), RoundQty(beforeQty - RoundQty(lineQty)));
        }

        // 纯判断（--selftest 用）：删除含红字行的蓝字发票后，退货行 iSettleNum 回退检查：
        // 若回退后 iSettleQuantity 已归零，iSettleNum 也须归零；否则允许按 lineAmt 回退或保存时本未写入而保持不变。
        internal static bool RedDeleteNumOk(decimal afterQty, decimal beforeNum, decimal afterNum, decimal lineAmt)
        {
            if (Near(RoundQty(afterQty), 0m))
            {
                return Math.Abs(afterNum) <= 0.005m;
            }
            return Math.Abs(afterNum - (beforeNum - lineAmt)) <= 0.005m
                || Math.Abs(afterNum - beforeNum) <= 0.005m;
        }

        static bool HasReturnLine(ShipLine[] plan)
        {
            for (int i = 0; i < plan.Length; i++)
            {
                if (plan[i].IsReturn)
                {
                    return true;
                }
            }
            return false;
        }

        // 蓝字混开发票保存前 / 保存后回写钩子；无红字行时两个钩子为 null（纯蓝字行为不变）。
        static void MixedSaveHooks(WorkItem item, ShipLine[] plan, out StockCheck before, out FreshIdCheck after)
        {
            before = null;
            after = null;
            if (!HasReturnLine(plan))
            {
                return;
            }
            MixedSnap snap = new MixedSnap();
            before = delegate(object conn) { LockMixedRed(conn, plan, snap); };
            after = delegate(object conn, int sbvid, string no) { VerifyMixedRed(conn, item, snap, sbvid, no); };
        }

        // 保存前事务内加锁重核退货单表头、退货行余量与所挂订单行 iKPQuantity。
        static void LockMixedRed(object conn, ShipLine[] plan, MixedSnap snap)
        {
            HashSet<int> checkedHeads = new HashSet<int>();
            HashSet<int> redSoIds = new HashSet<int>();
            for (int i = 0; i < plan.Length; i++)
            {
                if (!plan[i].IsReturn)
                {
                    continue;
                }
                LockMixedRedHead(conn, plan[i].DlId, checkedHeads);
                LockMixedRedLine(conn, plan[i], snap.Settle);
                if (plan[i].SoLine > 0)
                {
                    redSoIds.Add(plan[i].SoLine);
                }
            }
            LockMixedRedSo(conn, plan, redSoIds, snap.Kp);
        }

        static void LockMixedRedHead(object conn, int dlId, HashSet<int> checkedHeads)
        {
            if (!checkedHeads.Add(dlId))
            {
                return;
            }
            Dictionary<string, object> head = Rows.One(conn, MixedHeadLockSql, new object[] { dlId });
            CheckReturnHeadOpen(head);
        }

        static void LockMixedRedLine(object conn, ShipLine line, Dictionary<int, decimal[]> settle)
        {
            Dictionary<string, object> row = Rows.One(conn, MixedLockSql, new object[] { line.LineId });
            if (row == null)
            {
                throw new BridgeException(409, "state_mismatch", "退货单行不存在");
            }
            if (CoRows.Col(row, "cSCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            decimal q = PuInv.Num(CoRows.Col(row, "q"));
            decimal s = PuInv.Num(CoRows.Col(row, "s"));
            decimal m = PuInv.Num(CoRows.Col(row, "m"));
            decimal w = PuInv.Num(CoRows.Col(row, "w"));
            decimal qty = RoundQty(line.Qty);
            if (!WithinRemain(true, qty, InvoiceRemain(true, q, s, w)))
            {
                throw new BridgeException(409, "state_mismatch", "超过可生单数量");
            }
            settle[line.LineId] = new decimal[] { s, qty, m, 0m };
        }

        // 同单若既有蓝字行又有退货行挂同一订单行 iSOsID，两边共同影响 iKPQuantity，须按净变动累计。
        static void LockMixedRedSo(object conn, ShipLine[] plan, HashSet<int> redSoIds, Dictionary<int, decimal[]> kp)
        {
            if (!RedCheckSoKp || redSoIds.Count == 0)
            {
                return;
            }
            for (int i = 0; i < plan.Length; i++)
            {
                if (plan[i].SoLine > 0 && redSoIds.Contains(plan[i].SoLine))
                {
                    RedLock(conn, kp, plan[i].SoLine, RInvKpLockSql, RoundQty(plan[i].Qty), "销售订单行不存在");
                }
            }
        }

        // 保存后提交前核对每条退货行的 iSettleQuantity、iSettleNum（对照保存后的 SaleBillVouchs.iSum）以及订单行 iKPQuantity。
        static void VerifyMixedRed(object conn, WorkItem item, MixedSnap snap, int sbvid, string no)
        {
            Dictionary<int, decimal> savedSums = SavedLineSums(conn, sbvid);
            foreach (KeyValuePair<int, decimal[]> pair in snap.Settle)
            {
                VerifyMixedRedLine(conn, item, pair.Key, pair.Value, savedSums, no);
            }
            RequireMap(conn, item, snap.Kp, RInvKpNowSql, "订单行", "U8 没有回写销售订单的累计开票数量");
        }

        static Dictionary<int, decimal> SavedLineSums(object conn, int sbvid)
        {
            Dictionary<int, decimal> sums = new Dictionary<int, decimal>();
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, MixedSavedSumSql, new object[] { sbvid });
            for (int i = 0; i < rows.Count; i++)
            {
                int id = CoRows.AsId(CoRows.Col(rows[i], "iDLsID"));
                if (id > 0)
                {
                    sums[id] = PuInv.Num(CoRows.Col(rows[i], "amt"));
                }
            }
            return sums;
        }

        static void VerifyMixedRedLine(
            object conn, WorkItem item, int dlLineId, decimal[] v, Dictionary<int, decimal> savedSums, string no)
        {
            Dictionary<string, object> row = Rows.One(conn, MixedNowSql, new object[] { dlLineId });
            decimal nowQty = row == null ? 0m : PuInv.Num(CoRows.Col(row, "s"));
            decimal nowNum = row == null ? 0m : PuInv.Num(CoRows.Col(row, "m"));
            decimal savedAmt;
            if (!savedSums.TryGetValue(dlLineId, out savedAmt))
            {
                NoteBack(item, "混开发票 " + no + " 退货单行" + Id(dlLineId) + " 在 SaleBillVouchs 缺失");
                throw new BridgeException(409, "u8_rejected", "U8 保存的销售发票缺少退货单行");
            }
            if (!Near(RoundQty(nowQty), RoundQty(v[0] + v[1])))
            {
                NoteBack(item, "混开发票 " + no + " 退货单行" + Id(dlLineId)
                    + " iSettleQuantity " + Num(v[0]) + "→" + Num(nowQty) + " 应变 " + Num(v[1]));
                throw new BridgeException(409, "u8_rejected", "U8 没有回写退货单的累计开票数量");
            }
            CheckMixedRedNum(item, dlLineId, v[2], nowNum, savedAmt, no);
        }

        static void CheckMixedRedNum(
            WorkItem item, int dlLineId, decimal beforeNum, decimal nowNum, decimal savedAmt, string no)
        {
            if (Math.Abs(nowNum - beforeNum) <= 0.005m && Math.Abs(savedAmt) > 0.005m)
            {
                CoRows.Note(item, "混开发票 " + no + " 退货单行" + Id(dlLineId)
                    + " iSettleNum 保存后未变（" + Num(beforeNum) + "，保存后发票行 iSum " + Num(savedAmt) + "）");
                return;
            }
            if (!RedSaveNumOk(beforeNum, nowNum, savedAmt))
            {
                NoteBack(item, "混开发票 " + no + " 退货单行" + Id(dlLineId)
                    + " iSettleNum " + Num(beforeNum) + "→" + Num(nowNum) + " 保存后发票行 iSum " + Num(savedAmt));
                throw new BridgeException(409, "u8_rejected", "U8 回写的退货单累计开票金额与保存后的发票金额不一致");
            }
        }

        // 蓝字销售发票删除（SaleEdit.RunGone）：如含退货单行，删除前加锁记基准、删除后核对退货行与订单行累计数回退。
        internal static void AttachMixedDelete(WorkItem item, int sbvid, SoDeleteOpt opt)
        {
            MixedSnap snap = new MixedSnap();
            opt.Before = delegate(object conn) { LockMixedDelete(conn, sbvid, snap); };
            opt.After = delegate(object conn) { VerifyMixedDelete(conn, item, sbvid, snap); };
        }

        static void LockMixedDelete(object conn, int sbvid, MixedSnap snap)
        {
            List<Dictionary<string, object>> lines = LineCap.QueryLines(conn, MixedDelLinesSql, new object[] { sbvid });
            if (lines.Count == 0)
            {
                return;
            }
            HashSet<int> redSoIds = new HashSet<int>();
            for (int i = 0; i < lines.Count; i++)
            {
                AddMixedDeleteLine(conn, lines[i], snap.Settle, redSoIds);
            }
            LockMixedDeleteSo(conn, sbvid, redSoIds, snap.Kp);
            snap.OutMoves = SaleOutLink.CaptureDelete(conn, sbvid);
        }

        static void AddMixedDeleteLine(
            object conn, Dictionary<string, object> line, Dictionary<int, decimal[]> settle, HashSet<int> redSoIds)
        {
            int id = CoRows.AsId(CoRows.Col(line, "iDLsID"));
            int soLine = CoRows.AsId(CoRows.Col(line, "iSOsID"));
            decimal qty = RoundQty(PuInv.Num(CoRows.Col(line, "qty")));
            decimal amt = PuInv.Num(CoRows.Col(line, "amt"));
            decimal[] slot;
            if (!settle.TryGetValue(id, out slot))
            {
                Dictionary<string, object> row = Rows.One(conn, MixedLockSql, new object[] { id });
                if (row == null)
                {
                    throw new BridgeException(409, "state_mismatch", "退货单行不存在");
                }
                slot = new decimal[] { PuInv.Num(CoRows.Col(row, "s")), 0m, PuInv.Num(CoRows.Col(row, "m")), 0m };
                settle[id] = slot;
            }
            slot[1] = slot[1] + qty;
            slot[3] = slot[3] + amt;
            if (soLine > 0)
            {
                redSoIds.Add(soLine);
            }
        }

        static void LockMixedDeleteSo(object conn, int sbvid, HashSet<int> redSoIds, Dictionary<int, decimal[]> kp)
        {
            if (!RedCheckSoKp || redSoIds.Count == 0)
            {
                return;
            }
            List<Dictionary<string, object>> all = LineCap.QueryLines(conn, MixedDelAllSoSql, new object[] { sbvid });
            for (int i = 0; i < all.Count; i++)
            {
                int soLine = CoRows.AsId(CoRows.Col(all[i], "iSOsID"));
                if (soLine > 0 && redSoIds.Contains(soLine))
                {
                    decimal qty = RoundQty(PuInv.Num(CoRows.Col(all[i], "qty")));
                    RedLock(conn, kp, soLine, RInvKpLockSql, -qty, "销售订单行不存在");
                }
            }
        }

        static void VerifyMixedDelete(object conn, WorkItem item, int sbvid, MixedSnap snap)
        {
            foreach (KeyValuePair<int, decimal[]> pair in snap.Settle)
            {
                Dictionary<string, object> row = Rows.One(conn, MixedNowSql, new object[] { pair.Key });
                decimal nowQty = row == null ? 0m : PuInv.Num(CoRows.Col(row, "s"));
                decimal nowNum = row == null ? 0m : PuInv.Num(CoRows.Col(row, "m"));
                decimal[] v = pair.Value;
                CoRows.Note(item, "删除混开发票 " + Id(sbvid) + " 退货单行" + Id(pair.Key)
                    + " qty " + Num(v[0]) + "→" + Num(nowQty) + " num " + Num(v[2]) + "→" + Num(nowNum));
                if (!RedDeleteRestoredOk(v[0], nowQty, v[1]))
                {
                    throw new BridgeException(409, "u8_rejected", "删除含红字行的销售发票后，退货单的累计开票数量未回退，已回滚");
                }
                if (!RedDeleteNumOk(nowQty, v[2], nowNum, v[3]))
                {
                    throw new BridgeException(409, "u8_rejected", "删除含红字行的销售发票后，退货单的累计开票金额未回退，已回滚");
                }
            }
            RequireMap(conn, item, snap.Kp, RInvKpNowSql, "订单行", "删除含红字行的销售发票后，销售订单的累计开票数量未回退，已回滚");
            SaleOutLink.VerifyDelete(conn, item, sbvid, snap.OutMoves);
        }

        sealed class MixedSnap
        {
            // 退货行 iDLsID → {iSettleQuantity 基准, 应变 qty, iSettleNum 基准, 删除行 iSum}。
            internal Dictionary<int, decimal[]> Settle = new Dictionary<int, decimal[]>();
            // 订单行 iSOsID → {iKPQuantity 基准, 应变量}。
            internal Dictionary<int, decimal[]> Kp = new Dictionary<int, decimal[]>();
            // 发票关联的销售出库行 AutoID → {fSettleQty 基准, 应变量 −b.iQuantity}。
            internal Dictionary<int, decimal[]> OutMoves = new Dictionary<int, decimal[]>();
        }
    }
}
