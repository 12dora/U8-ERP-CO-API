using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 替代料出库的回写核对（与 Insert 同一事务，按认定的新单主键 job.NewId）：
    // 保存后本单对应行仍标为替代、指向原子件和所选替代料，并挂到 U8 给该替代料新建的子件行（保存前没有）；新子件行属于同一订单行，
    // 存货是替代料，已领数量等于本行数量；原子件的需用量比保存前少。不符回滚 409。
    // 减少多少由 U8 按损耗选项、子件损耗率和数量精度算（docs/u8-notes.md），这里不重算。
    internal static partial class MfgGen
    {
        const string SubNeedSql = "select convert(varchar(40), isnull(Qty,0)) as Qty, convert(varchar(40), isnull(IssQty,0)) as Iss"
            + " from mom_moallocate with (updlock, holdlock) where AllocateId=?";
        const string SubRowSql = "select convert(varchar(5), isnull(b.bsupersede,0)) as Swap, b.cInvCode as Inv,"
            + " convert(varchar(40), isnull(b.iQuantity,0)) as Qty, convert(varchar(20), a.AllocateId) as AllocateId,"
            + " convert(varchar(20), a.MoDId) as MoDId, a.InvCode as AllocInv, convert(varchar(40), isnull(a.IssQty,0)) as Iss,"
            + " case when a.MoallocateSubId=b.imoallocatesubid then '1' else '0' end as OwnSub"
            + " from rdrecords11 b left join mom_moallocate a on a.AllocateId=b.iMPoIds"
            + " where b.ID=? and b.isupersedempoids=? and b.imoallocatesubid=?";

        // 原子件的某个替代料已有的子件行：每次替代出库 U8 各建一行。
        const string SubOldSql = "select convert(varchar(20), AllocateId) as AllocateId from mom_moallocate where MoallocateSubId=?";

        sealed class SubGuard
        {
            public readonly List<MfgLine> Lines = new List<MfgLine>();
            readonly MfgJob _job;
            readonly List<decimal> _need = new List<decimal>();
            readonly HashSet<int> _old = new HashSet<int>();

            public SubGuard(MfgJob job)
            {
                _job = job;
            }

            // 原子件已由 MfgSrcLock 锁住。
            public void Before(object conn)
            {
                for (int i = 0; i < Lines.Count; i++)
                {
                    Dictionary<string, object> need = Rows.One(conn, SubNeedSql, new object[] { Lines[i].Id });
                    if (need == null)
                    {
                        throw new BridgeException(409, "state_mismatch", "来源明细不存在，请重新读取");
                    }
                    _need.Add(Num(need, "Qty"));
                    foreach (Dictionary<string, object> old in LineCap.QueryLines(conn, SubOldSql, new object[] { Lines[i].Sub }))
                    {
                        _old.Add(CoRows.AsId(CoRows.Col(old, "AllocateId")));
                    }
                }
            }

            public void After(object conn)
            {
                for (int i = 0; i < Lines.Count; i++)
                {
                    MfgLine line = Lines[i];
                    List<Dictionary<string, object>> rows = Rows.Query(conn, SubRowSql, new object[] { _job.NewId, line.Id, line.Sub }, 2);
                    if (rows == null || rows.Count != 1 || !SubLinked(rows[0], line)
                        || _old.Contains(CoRows.AsId(CoRows.Col(rows[0], "AllocateId"))))
                    {
                        throw new BridgeException(409, "u8_rejected", "U8 没有为替代料建立生产订单子件（原子件标识 "
                            + line.Id.ToString(CultureInfo.InvariantCulture) + "）");
                    }
                    RequireSubQty(rows[0], line);
                    Dictionary<string, object> left = Rows.One(conn, SubNeedSql, new object[] { line.Id }) ?? new Dictionary<string, object>();
                    if (!NeedCut(_need[i], Num(left, "Qty"), Num(left, "Iss"), line.Replaced))
                    {
                        throw new BridgeException(409, "u8_rejected", "U8 没有按替代数量减少原子件的需用量（保存前 " + Dec(_need[i])
                            + "，保存后 " + Dec(Num(left, "Qty")) + "，标识 " + line.Id.ToString(CultureInfo.InvariantCulture) + "）");
                    }
                }
            }
        }

        // 本单的一行与请求的替代行相符，且挂在替代料自己的子件行上。line.Src 的 InvCode 在取替代料时已换成替代料（TakeSub）。
        internal static bool SubLinked(Dictionary<string, object> row, MfgLine line)
        {
            int alloc = CoRows.AsId(CoRows.Col(row, "AllocateId"));
            string inv = CoRows.Col(line.Src, "InvCode");
            return CoRows.Col(row, "Swap") == "1" && CoRows.Col(row, "OwnSub") == "1" && alloc > 0 && alloc != line.Id
                && CoRows.AsId(CoRows.Col(row, "MoDId")) == CoRows.AsId(CoRows.Col(line.Src, "MoDId"))
                && string.Equals(CoRows.Col(row, "Inv"), inv, StringComparison.OrdinalIgnoreCase)
                && string.Equals(CoRows.Col(row, "AllocInv"), inv, StringComparison.OrdinalIgnoreCase);
        }

        // 数量的小数位多于账套的数量精度时，U8 按精度取整后回写，与请求不符。
        internal static void RequireSubQty(Dictionary<string, object> row, MfgLine line)
        {
            if (!StockUnits.QtySame(Num(row, "Qty"), line.Qty) || !StockUnits.QtySame(Num(row, "Iss"), line.Qty))
            {
                throw new BridgeException(409, "u8_rejected", "U8 没有回写替代料子件已领数量（应为 " + Dec(line.Qty) + "，实为 "
                    + Dec(Num(row, "Iss")) + "，原子件标识 " + line.Id.ToString(CultureInfo.InvariantCulture) + "）");
            }
        }

        // 原子件的需用量减少了；或已到 U8 保留的下限（已领数量，已领为负时是 0）；
        // 或被替代数量不到半个单位，可能被 U8 按数量精度取整成 0，此时不变也算对。
        internal static bool NeedCut(decimal before, decimal now, decimal issued, decimal replaced)
        {
            return StockUnits.QtyOver(before, now) || !StockUnits.QtyOver(now, Math.Max(issued, 0m))
                || (replaced < 0.5m && StockUnits.QtySame(before, now));
        }
    }
}
