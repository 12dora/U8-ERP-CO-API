using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 新采购入库单的一行，或修改时新增的一行：数量和它指向的各来源行（列名同回写核对表的 Link：iPOsID、iArrsId、iCheckIdBaks、imergecheckautoid）。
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

        internal bool Same(SrcNewLine other)
        {
            if (!StockUnits.QtySame(Qty, other.Qty) || Links.Count != other.Links.Count)
            {
                return false;
            }
            foreach (KeyValuePair<string, int> kv in Links)
            {
                int id;
                if (!other.Links.TryGetValue(kv.Key, out id) || id != kv.Value)
                {
                    return false;
                }
            }
            return true;
        }
    }

    // 采购入库生单的回写核对，累计列取修改共用的回写核对表（StockEditSrc.Checks）：Insert 之前锁住来源行、
    // 重查剩余数量并读基准，提交前核对每个来源行的累计数按引用它的各行数量之和增加。
    internal static partial class StockEditSrc
    {
        // source 是核对表的来源：表头 cSource，参照采购退货单的红字是 RedArrival（行数量为负）。
        internal static void GuardNew(WorkContext ctx, StockAt at, string source, List<SrcNewLine> lines)
        {
            SrcNewGuard guard = new SrcNewGuard();
            guard.Item = ctx.Item;
            guard.Source = source;
            guard.Lines = lines;
            guard.Checks = ChecksOf("purchase_in", source);
            at.Before = delegate(object conn) { guard.Before(conn, true); };
            at.After = guard.After;
        }

        // 删除采购入库单：各来源累计数按本单每行的数量减回，核对表和加锁同生单；没有减回时整个事务回滚。
        // 来源行已不存在的项不核对（SrcLock.SourceRow）。
        internal static void GuardUndo(WorkContext ctx, StockAt at, VoucherKind kind, int id, string source)
        {
            SrcNewGuard guard = new SrcNewGuard();
            guard.Item = ctx.Item;
            guard.Source = source;
            guard.Checks = ChecksOf(kind.Name, source);
            at.Before = delegate(object conn)
            {
                guard.Lines = UndoLines(ReadRows(conn, RowSql(kind, guard.Checks), id), guard.Checks);
                guard.Before(conn, false);
            };
            at.After = guard.After;
        }

        static List<SrcNewLine> UndoLines(Dictionary<string, SrcRow> rows, List<SrcCheck> checks)
        {
            List<SrcNewLine> lines = new List<SrcNewLine>();
            foreach (SrcRow row in rows.Values)
            {
                SrcNewLine line = new SrcNewLine(-row.Qty);
                for (int i = 0; i < checks.Count; i++)
                {
                    line.To(checks[i].Link, CoRows.AsId(CoRows.Col(row.Cells, checks[i].Link)));
                }
                lines.Add(line);
            }
            return lines;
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

        // 采购入库单、产成品入库单剩余数量的核对：关联列 → 读取 SQL；参照采购订单的上限由 U8 核对，没有项。
        // 合并检验的行按合并来源和检验单两级核对（检验单的数量是各来源之和）。
        internal static Dictionary<string, string> CapsOf(string kind, string source)
        {
            Dictionary<string, string> caps = new Dictionary<string, string>(StringComparer.Ordinal);
            if (kind == "product_in" && source == "生产订单")
            {
                caps["iMPoIds"] = CapMoLeftSql;
            }
            else if (kind == "product_in" && source == "产品检验单")
            {
                caps["imergecheckautoid"] = CapMergeLeftSql;
                caps["iCheckIdBaks"] = CapQmLeftSql;
            }
            else if (kind != "purchase_in")
            {
                return caps;
            }
            else if (source == "采购到货单")
            {
                caps["iArrsId"] = CapArrLeftSql;
            }
            else if (source == RedArrival)
            {
                caps["iArrsId"] = CapRetLeftSql;
            }
            else if (source == "来料检验单")
            {
                caps["imergecheckautoid"] = CapMergeLeftSql;
                caps["iCheckIdBaks"] = CapQmLeftSql;
            }
            return caps;
        }

        // 红字的行数量是负数：换成绝对值的变化再和剩余比较。
        internal static Dictionary<string, decimal> Magnitude(Dictionary<string, decimal> inc, string source)
        {
            Dictionary<string, decimal> all = new Dictionary<string, decimal>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, decimal> kv in inc)
            {
                all[kv.Key] = IsRed(source) ? -kv.Value : kv.Value;
            }
            return all;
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

        // 两组行一一对应（顺序不限）：数量相同，指向的来源行也都相同。
        internal static bool SameLines(List<SrcNewLine> saved, List<SrcNewLine> want)
        {
            List<SrcNewLine> rest = new List<SrcNewLine>(saved);
            for (int i = 0; i < want.Count; i++)
            {
                int at = rest.FindIndex(want[i].Same);
                if (at < 0)
                {
                    return false;
                }
                rest.RemoveAt(at);
            }
            return rest.Count == 0;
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

            public void Before(object conn, bool must)
            {
                PuSrcLock locks = new PuSrcLock();
                for (int i = 0; i < Lines.Count; i++)
                {
                    foreach (KeyValuePair<string, int> kv in Lines[i].Links)
                    {
                        locks.Add(PuSrcLock.TableOf(kv.Key), kv.Value);
                    }
                }
                locks.Take(conn);
                foreach (KeyValuePair<string, string> cap in CapsOf("purchase_in", Source))
                {
                    RequireLeft(conn, Magnitude(SumNew(Lines, cap.Key), Source), cap.Value, "超过可生单数量");
                }
                for (int c = 0; c < Checks.Count; c++)
                {
                    foreach (KeyValuePair<string, decimal> kv in SumNew(Lines, Checks[c].Link))
                    {
                        int id = int.Parse(kv.Key, CultureInfo.InvariantCulture);
                        if (SrcLock.SourceRow(conn, Checks[c].Sql, id, must) != null)
                        {
                            _snaps.Add(Snap(conn, Checks[c], kv.Key));
                        }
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
