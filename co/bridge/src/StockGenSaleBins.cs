using System;
using System.Collections.Generic;

namespace U8Co
{
    // 销售出库生单的行带 positions：单据保存之后，在同一事务里写各行的货位（StockPosLines.Save）。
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
                one.Wh = spec.Wh;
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

        // 同一发货行、同一仓库、同一批号分到多个货位时只写一行。
        static void RefuseSameLot(List<OutSpec> list, OutSpec spec)
        {
            foreach (OutSpec one in list)
            {
                if ((one.Bins != null || spec.Bins != null) && SameText(one.Wh, spec.Wh)
                    && SameText(one.Batch, spec.Batch))
                {
                    throw BridgeException.BadField(FieldPath.Item("lines", spec.At) + ".source_line_id",
                        "同一发货行、同一批号分到多个货位时只能写一行，请将全部货位写入 positions");
                }
            }
        }

        static bool SameText(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        static void SaveBins(OutPart job, object co)
        {
            Dictionary<int, List<StockPosTarget>> targets = new Dictionary<int, List<StockPosTarget>>();
            foreach (OutPair pair in job.Pairs)
            {
                if (pair.Spec == null || pair.Spec.Bins == null)
                {
                    continue;
                }
                if (!targets.ContainsKey(pair.Row.Id))
                {
                    targets[pair.Row.Id] = new List<StockPosTarget>();
                }
                targets[pair.Row.Id].Add(StockPosTemp.Load(job.Ctx.Conn, job.Kind, CoRows.AsId(pair.Row.Auto), pair.Spec.Bins,
                    job.Ctx.Item.Positions.Paths[pair.Spec.At]));
            }
            foreach (KeyValuePair<int, List<StockPosTarget>> kv in targets)
            {
                StockPosLines.Save(job.Ctx, co, job.Kind, kv.Key, kv.Value, true);
            }
        }
    }
}
