using System;
using System.Collections.Generic;

namespace U8Co
{
    // 销售出库生单的行带 positions：U8 生成并按请求改好数量、批号之后，在同一事务里写各行的货位（StockPosLines.Save）。
    internal static partial class StockGen
    {
        static void TakeBins(OutSpec spec, StockPosPlan plan)
        {
            spec.Bins = plan == null ? null : plan.At(spec.At);
            if (spec.Bins != null)
            {
                spec.Pos = "";
            }
        }

        // 货位档案与结存的预检按一个货位一次；没有 positions 的行就是它自己。
        static List<OutSpec> PerBin(OutSpec spec)
        {
            List<OutSpec> list = new List<OutSpec>();
            for (int i = 0; spec.Bins != null && i < spec.Bins.Length; i++)
            {
                OutSpec one = new OutSpec();
                one.Line = spec.Line;
                one.At = spec.At;
                one.Batch = spec.Batch;
                one.Made = spec.Made;
                one.Valid = spec.Valid;
                one.Pos = spec.Bins[i].Pos;
                one.Qty = Math.Abs(spec.Bins[i].Qty);
                list.Add(one);
            }
            if (spec.Bins == null)
            {
                list.Add(spec);
            }
            return list;
        }

        // 保存后的出库行按发货行、批号、数量对应请求行：带 positions 的请求行，同一发货行、同一批号只能有它一行。
        static void RefuseSameLot(List<OutSpec> list, OutSpec spec)
        {
            foreach (OutSpec one in list)
            {
                if ((one.Bins != null || spec.Bins != null) && string.Equals(one.Batch, spec.Batch, StringComparison.OrdinalIgnoreCase))
                {
                    throw BridgeException.BadField(FieldPath.Item("lines", spec.At) + ".source_line_id",
                        "同一发货行、同一批号分到多个货位时只能写一行，把全部货位写进 positions");
                }
            }
        }

        static void SaveBins(OutPart job, List<int> kept, object co)
        {
            Dictionary<int, List<StockPosTarget>> targets = BinTargets(job, kept);
            foreach (KeyValuePair<int, List<StockPosTarget>> kv in targets)
            {
                StockPosLines.Save(job.Ctx, co, job.Kind, kv.Key, kv.Value, false);
            }
        }

        // 出库单 → 要写的行。每个带 positions 的请求行须恰好对上一个出库行，否则 409，整笔回滚。
        static Dictionary<int, List<StockPosTarget>> BinTargets(OutPart job, List<int> kept)
        {
            Dictionary<int, List<StockPosTarget>> targets = new Dictionary<int, List<StockPosTarget>>();
            foreach (KeyValuePair<OutSpec, OutRow> kv in RowsOf(job, kept, delegate(OutSpec s) { return s.Bins != null; }))
            {
                if (!targets.ContainsKey(kv.Value.Id))
                {
                    targets[kv.Value.Id] = new List<StockPosTarget>();
                }
                targets[kv.Value.Id].Add(StockPosTemp.Load(job.Ctx.Conn, job.Kind, CoRows.AsId(kv.Value.Auto), kv.Key.Bins,
                    job.Ctx.Item.Positions.Paths[kv.Key.At]));
            }
            return targets;
        }

        // 挑中的请求行各自对应的出库行（positions、serials 共用）。
        static List<KeyValuePair<OutSpec, OutRow>> RowsOf(OutPart job, List<int> kept, Predicate<OutSpec> wanted)
        {
            List<OutRow> rows = new List<OutRow>();
            for (int i = 0; i < kept.Count; i++)
            {
                rows.AddRange(ReadOutRows(job.Ctx.Conn, kept[i], job.Sign));
            }
            List<KeyValuePair<OutSpec, OutRow>> found = new List<KeyValuePair<OutSpec, OutRow>>();
            foreach (List<OutSpec> specs in job.Ask.ByLine.Values)
            {
                foreach (OutSpec spec in specs.FindAll(wanted))
                {
                    found.Add(new KeyValuePair<OutSpec, OutRow>(spec, OnlyRow(rows, spec)));
                }
            }
            return found;
        }

        static OutRow OnlyRow(List<OutRow> rows, OutSpec spec)
        {
            List<OutRow> found = rows.FindAll(delegate(OutRow r) { return CoRows.AsId(r.Line) == spec.Line && RowFits(r, spec); });
            if (found.Count != 1)
            {
                throw new BridgeException(409, "u8_rejected", "发货行 " + spec.Line + " 没有唯一对应的出库行，不能指定多个货位或序列号，已回滚");
            }
            return found[0];
        }
    }
}
