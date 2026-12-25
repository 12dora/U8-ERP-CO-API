using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 替代料出库：按请求行取替代料（TakeSub），保存后核对回写（SubGuard）。
    // 回写核对（与 Insert 同一事务，按认定的新单主键 job.NewId）：
    // 保存后本单对应行仍标为替代、指向原子件和所选替代料，并挂到 U8 给该替代料新建的子件行（保存前没有）；新子件行属于同一订单行，
    // 存货是替代料，已领数量等于本行数量；原子件的需用量比保存前少。不符回滚 409。
    // 减少多少由 U8 按损耗选项、子件损耗率和数量精度算（docs/u8-notes.md），这里不重算。
    internal static partial class MfgGen
    {
        static readonly string SubSql = "select convert(varchar(40), s.MoallocateSubId) as SubId, p.InvCode,"
            + " convert(varchar(40), isnull(s.Factor,0)) as Factor" + BomFree.Cols("p")
            + " from mom_moallocatesub s join bas_part p on p.PartId=s.PartId join mom_moallocate a on a.AllocateId=s.AllocateId"
            + " where s.AllocateId=? and p.InvCode=? and a.StartDemDate>=s.EffBegDate and a.StartDemDate<=s.EffEndDate"
            + " order by s.Sequence, s.MoallocateSubId";
        const string SubNeedSql = "select convert(varchar(40), isnull(Qty,0)) as Qty, convert(varchar(40), isnull(IssQty,0)) as Iss"
            + " from mom_moallocate with (updlock, holdlock) where AllocateId=?";
        const string SubRowSql = "select convert(varchar(5), isnull(b.bsupersede,0)) as Swap, b.cInvCode as Inv,"
            + " convert(varchar(40), isnull(b.iQuantity,0)) as Qty, convert(varchar(20), a.AllocateId) as AllocateId,"
            + " convert(varchar(20), a.MoDId) as MoDId, a.InvCode as AllocInv, convert(varchar(40), isnull(a.IssQty,0)) as Iss,"
            + " convert(varchar(40), isnull(a.ReplenishQty,0)) as Rep,"
            + " case when a.MoallocateSubId=b.imoallocatesubid then '1' else '0' end as OwnSub"
            + " from rdrecords11 b left join mom_moallocate a on a.AllocateId=b.iMPoIds"
            + " where b.ID=? and b.isupersedempoids=? and b.imoallocatesubid=?";

        // 原子件的某个替代料已有的子件行：每次替代出库 U8 各建一行。
        const string SubOldSql = "select convert(varchar(20), AllocateId) as AllocateId from mom_moallocate where MoallocateSubId=?";

        // 行上指定出库物料（cinvcode，可带 free1–free10）：是子件本身时照常；否则必须是该子件的替代料（mom_moallocatesub），
        // 且子件的开始需用日期在替代的有效期内（同 U8 取替代料的条件）。退料不走替代：U8 替代出库时已给替代料建了自己的子件行。
        static void TakeSub(MfgJob job, MfgLine line, Dictionary<string, object> ask)
        {
            string inv = MfgReq.Text(ask, "cinvcode");
            if (inv.Length == 0)
            {
                return;
            }
            object conn = job.Ctx.Conn;
            string[] free = MfgReq.SubFree(ask);
            bool same = string.Equals(inv, CoRows.Col(line.Src, "InvCode"), StringComparison.OrdinalIgnoreCase);
            string[] own = same ? MoUpdateSubsReq.CompFree(conn, line.Id) : null;
            if (job.Red)
            {
                if (Fits(free, own))
                {
                    return;
                }
                throw BridgeException.BadField("lines.cinvcode", "红字材料出库不能指定替代料，请参照替代料自己的子件行退料");
            }
            Dictionary<string, object> sub = PickSub(inv, free, own, LineCap.QueryLines(conn, SubSql, new object[] { line.Id, inv }));
            if (sub == null)
            {
                return;
            }
            decimal factor = Num(sub, "Factor");
            if (factor <= 0m)
            {
                throw new BridgeException(409, "state_mismatch", "替代料 " + inv + " 的替代比例未设置");
            }
            line.Sub = CoRows.Col(sub, "SubId");
            line.SubFree = BomFree.Of(sub);
            line.Replaced = SubstitutedQty(line.Qty, factor);
            line.Src["InvCode"] = CoRows.Col(sub, "InvCode");
        }

        // 请求的自由项（没给为 null）与同存货的一种物料（part，存货不同时为 null）相符。
        static bool Fits(string[] free, string[] part)
        {
            return part != null && (free == null || BomFree.Same("", free, "", part));
        }

        // 从同一存货的有效替代料里认定一条；返回 null 表示子件本身。给了自由项按十个值整组认，没给时存货只对应一种物料才认，
        // 对应多种（含子件本身）时 400。
        internal static Dictionary<string, object> PickSub(string inv, string[] free, string[] own, List<Dictionary<string, object>> subs)
        {
            if (free != null && Fits(free, own))
            {
                return null;
            }
            List<Dictionary<string, object>> hits = subs.FindAll(delegate(Dictionary<string, object> sub) { return Fits(free, BomFree.Of(sub)); });
            if (hits.Count == 0)
            {
                if (Fits(free, own))
                {
                    return null;
                }
                throw BridgeException.BadField("lines.cinvcode",
                    "存货 " + BomFree.Label(inv, free ?? BomFree.None()) + " 不是该子件的有效替代料");
            }
            List<string[]> parts = hits.ConvertAll<string[]>(BomFree.Of);
            if (free == null && own != null)
            {
                parts.Add(own);
            }
            if (parts.Count > 1)
            {
                throw Ambiguous(inv, parts);
            }
            return hits[0];
        }

        // field 是第一个取值不同的自由项；自由项全部相同（替代料清单重复）时是 cinvcode。
        static BridgeException Ambiguous(string inv, List<string[]> parts)
        {
            string[] names = BomFree.Names();
            for (int i = 0; i < names.Length; i++)
            {
                if (parts.Exists(delegate(string[] part) { return !string.Equals(part[i], parts[0][i], StringComparison.OrdinalIgnoreCase); }))
                {
                    return BridgeException.BadField("lines." + names[i], "存货 " + inv + " 对应子件或替代料的多种物料，须用自由项 " + names[i] + " 等指明")
                        .WithHint("给出该物料的全部自由项（free1–free10）；出子件本身时不填 cinvcode");
                }
            }
            return BridgeException.BadField("lines.cinvcode", "存货 " + inv + " 在该子件的有效替代料中重复，无法认定");
        }

        // 被替代的子件数量 = 出库数量 ÷ 替代比例，6 位小数向上取：U8 要求出库数量不超过「被替代数量 × 比例」。
        internal static decimal SubstitutedQty(decimal qty, decimal factor)
        {
            return decimal.Ceiling(qty / factor * 1000000m) / 1000000m;
        }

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
                    RequireSubQty(rows[0], line, _job.Supplement);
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

        // 数量的小数位多于账套的数量精度时，U8 按精度取整后回写，与请求不符。补料另核对补料数量。
        internal static void RequireSubQty(Dictionary<string, object> row, MfgLine line, bool supplement)
        {
            if (!StockUnits.QtySame(Num(row, "Qty"), line.Qty) || !StockUnits.QtySame(Num(row, "Iss"), line.Qty))
            {
                throw new BridgeException(409, "u8_rejected", "U8 没有回写替代料子件已领数量（应为 " + Dec(line.Qty) + "，实为 "
                    + Dec(Num(row, "Iss")) + "，原子件标识 " + line.Id.ToString(CultureInfo.InvariantCulture) + "）");
            }
            if (supplement && !StockUnits.QtySame(Num(row, "Rep"), line.Qty))
            {
                throw new BridgeException(409, "u8_rejected", "U8 没有回写替代料子件补料数量（应为 " + Dec(line.Qty) + "，实为 "
                    + Dec(Num(row, "Rep")) + "，原子件标识 " + line.Id.ToString(CultureInfo.InvariantCulture) + "）");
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
