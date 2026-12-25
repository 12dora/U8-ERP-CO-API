using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 新采购入库单的一行：数量和它指向的各来源行（列名同回写核对表的 Link：iPOsID、iArrsId、iCheckIdBaks）。
    internal sealed class SrcNewLine
    {
        public decimal Qty;
        public readonly Dictionary<string, int> Links = new Dictionary<string, int>(StringComparer.Ordinal);

        internal SrcNewLine(decimal qty)
        {
            Qty = qty;
        }

        // 主键不大于 0（该行没有这类来源）的不记。
        internal SrcNewLine To(string link, int id)
        {
            if (id > 0)
            {
                Links[link] = id;
            }
            return this;
        }
    }

    // 采购入库生单的回写核对，累计列取修改共用的回写核对表（StockEditSrc.Checks）：Insert 之前锁住来源行、
    // 重查剩余数量并读基准，提交前核对每个来源行的累计数按引用它的各行数量之和增加。
    internal static partial class StockEditSrc
    {
        // source 是表头 cSource。
        internal static void GuardNew(WorkContext ctx, StockAt at, string source, List<SrcNewLine> lines)
        {
            SrcNewGuard guard = new SrcNewGuard();
            guard.Item = ctx.Item;
            guard.Source = source;
            guard.Lines = lines;
            guard.Checks = ChecksOf("purchase_in", source);
            at.Before = guard.Before;
            at.After = guard.After;
        }

        static List<SrcCheck> ChecksOf(string kind, string source)
        {
            List<SrcCheck> list = new List<SrcCheck>();
            for (int i = 0; i < Checks.Length; i++)
            {
                if (Checks[i].Kind == kind && Checks[i].Source == source)
                {
                    list.Add(Checks[i]);
                }
            }
            return list;
        }

        // 采购入库单剩余数量的核对：按来源取关联列和读取 SQL；参照采购订单的上限由 U8 核对，返回 false。
        static bool PurCap(string source, out string link, out string sql)
        {
            link = source == "采购到货单" ? "iArrsId" : "iCheckIdBaks";
            sql = source == "采购到货单" ? CapArrLeftSql : CapQmLeftSql;
            return source == "采购到货单" || source == "来料检验单";
        }

        static int LockTable(string link)
        {
            return link == "iCheckIdBaks" ? PuSrcLock.Check : (link == "iArrsId" ? PuSrcLock.Arrival : PuSrcLock.Order);
        }

        // inc：来源行主键 → 本次增加的数量；超过剩余时 409，消息由调用方给。
        static void RequireLeft(object conn, Dictionary<string, decimal> inc, string sql, string over)
        {
            foreach (KeyValuePair<string, decimal> kv in inc)
            {
                if (kv.Value <= 0m)
                {
                    continue;
                }
                decimal left = Dec(Rows.Scalar(conn, sql, new object[] { int.Parse(kv.Key, CultureInfo.InvariantCulture) }));
                if (StockUnits.QtyOver(kv.Value, left))
                {
                    throw new BridgeException(409, "state_mismatch", over);
                }
            }
        }

        // 各行按来源行合计的数量。
        internal static Dictionary<string, decimal> SumNew(List<SrcNewLine> lines, string link)
        {
            Dictionary<string, decimal> sums = new Dictionary<string, decimal>(StringComparer.Ordinal);
            for (int i = 0; i < lines.Count; i++)
            {
                int id;
                if (!lines[i].Links.TryGetValue(link, out id))
                {
                    continue;
                }
                string key = id.ToString(CultureInfo.InvariantCulture);
                decimal sum;
                sums.TryGetValue(key, out sum);
                sums[key] = sum + lines[i].Qty;
            }
            return sums;
        }

        sealed class SrcNewGuard
        {
            public WorkItem Item;
            public string Source;
            public List<SrcNewLine> Lines;
            public List<SrcCheck> Checks;
            readonly List<SrcSnap> _snaps = new List<SrcSnap>();

            public void Before(object conn)
            {
                PuSrcLock locks = new PuSrcLock();
                for (int i = 0; i < Lines.Count; i++)
                {
                    foreach (KeyValuePair<string, int> kv in Lines[i].Links)
                    {
                        locks.Add(LockTable(kv.Key), kv.Value);
                    }
                }
                locks.Take(conn);
                string link;
                string sql;
                if (PurCap(Source, out link, out sql))
                {
                    RequireLeft(conn, SumNew(Lines, link), sql, "超过可生单数量");
                }
                for (int c = 0; c < Checks.Count; c++)
                {
                    foreach (KeyValuePair<string, decimal> kv in SumNew(Lines, Checks[c].Link))
                    {
                        _snaps.Add(Snap(conn, Checks[c], kv.Key));
                    }
                }
            }

            public void After(object conn)
            {
                string miss = null;
                for (int i = 0; i < _snaps.Count; i++)
                {
                    SrcSnap snap = _snaps[i];
                    decimal delta = SumNew(Lines, snap.Check.Link)[snap.Key];
                    if (!Moved(conn, Item, snap, delta) && miss == null)
                    {
                        miss = snap.Check.Label;
                    }
                }
                if (miss != null)
                {
                    throw new BridgeException(409, "u8_rejected", "U8 没有按预期回写" + miss);
                }
            }
        }
    }
}
