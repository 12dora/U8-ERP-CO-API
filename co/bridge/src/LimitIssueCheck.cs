using System;
using System.Collections.Generic;

namespace U8Co
{
    // 限额领料单一轮领料、撤回的核对（LimitIssueOut 在事务里调用）：只比较传入的数据，不连库。
    internal static partial class LimitIssueOut
    {
        // 来源行存在；退料不超过已领数量（U8 不查，累计会变成负数）。
        internal static void CheckAsks(List<LimitAsk> asks, Dictionary<int, LimitLine> lines)
        {
            foreach (LimitAsk ask in asks)
            {
                LimitLine line;
                if (!lines.TryGetValue(ask.Id, out line))
                {
                    throw BridgeException.BadField(ask.At + ".source_line_id", "明细行不存在");
                }
                if (ask.Qty < 0m && StockUnits.QtyOver(-ask.Qty, line.Total))
                {
                    throw new BridgeException(409, "state_mismatch", "退料数量超过已领数量").WithField(ask.At + ".quantity");
                }
            }
        }

        // U8 客户端里已「领料」、还没有「分单」的数量会跟着这一轮一起分单，不能替别人处理。
        internal static void RefusePending(Dictionary<int, LimitLine> lines)
        {
            foreach (LimitLine line in lines.Values)
            {
                if (line.Acti != 0m && line.Code.Length == 0)
                {
                    throw new BridgeException(409, "state_mismatch",
                        "限额领料单上有已登记、未分单的本次领料数量，请在 U8 分单，或审核限额领料单清空后再生成");
                }
            }
        }

        // 本次要换批号、U8 会重建的行：换完之后行号、存货、仓库、批号都相同的分不清，调用 U8 之前拒绝。
        internal static void RefuseTwins(List<LimitAsk> asks, Dictionary<int, LimitLine> lines)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (LimitAsk ask in asks)
            {
                LimitLine line = lines[ask.Id];
                bool moves = !string.Equals(NextBatch(ask, line), line.Batch, StringComparison.OrdinalIgnoreCase);
                if (moves && !seen.Add(LineKey(line, NextBatch(ask, line))))
                {
                    throw new BridgeException(409, "state_mismatch",
                        "限额领料单有行号为空或重复的相同明细，更换批号后无法区分，请先在 U8 给这些明细填写不重复的行号")
                        .WithField(ask.At + ".source_line_id");
                }
            }
        }

        static string NextBatch(LimitAsk ask, LimitLine line)
        {
            return ask.Batch.Length > 0 ? ask.Batch : line.Batch;
        }

        static string LineKey(LimitLine line, string batch)
        {
            return string.Join("\u0001", new string[] { line.RowNo, line.Inv, line.Wh, batch });
        }

        // 来源行领料后的主键。行上的批号变化时 U8 删除原行、按原行号重建（累计数量保留、主键改变），
        // 按行号、存货、仓库和本次批号认出重建的行；认不出为 0。
        internal static int KeptId(LimitAsk ask, Dictionary<int, LimitLine> before, Dictionary<int, LimitLine> after)
        {
            if (after.ContainsKey(ask.Id))
            {
                return ask.Id;
            }
            string want = LineKey(before[ask.Id], NextBatch(ask, before[ask.Id]));
            int found = 0;
            foreach (KeyValuePair<int, LimitLine> kv in after)
            {
                if (!before.ContainsKey(kv.Key) && string.Equals(LineKey(kv.Value, kv.Value.Batch), want, StringComparison.OrdinalIgnoreCase))
                {
                    if (found != 0)
                    {
                        return 0;
                    }
                    found = kv.Key;
                }
            }
            return found;
        }

        // 生成结果：只含请求的行，数量、仓库与来源行一致，累计已出库数量按本次数量变化。
        internal static void CheckMade(List<LimitAsk> asks, Dictionary<int, LimitLine> before, Dictionary<int, LimitLine> after,
            List<Dictionary<string, object>> made)
        {
            bool ok = made.Count == asks.Count;
            foreach (Dictionary<string, object> row in made)
            {
                int id = CoRows.AsId(CoRows.Col(row, "line"));
                LimitAsk ask = asks.Find(delegate(LimitAsk one) { return KeptId(one, before, after) == id; });
                ok = ok && ask != null && CoRows.AsId(CoRows.Col(row, "wrong")) == 0 && StockUnits.QtySame(Dec(row, "qty"), ask.Qty)
                    && StockUnits.QtySame(after[id].Total - before[ask.Id].Total, ask.Qty);
            }
            if (!ok)
            {
                throw new BridgeException(409, "u8_rejected", "U8 生成的材料出库单与本次领料的行、数量或仓库不一致");
            }
        }

        // 是本单唯一的材料出库单，而且属于本轮（行上有它的单号）。
        internal static void RequireOnly(List<Dictionary<string, object>> outs, Dictionary<int, LimitLine> lines, int outId)
        {
            bool only = outs.Count == 1 && StockLimit.IdOf(outs[0]) == outId
                && new List<LimitLine>(lines.Values).Exists(delegate(LimitLine line)
                {
                    return line.Code.Length > 0 && line.Code == StockMsg.Col(outs[0], "cCode");
                });
            if (!only)
            {
                throw new BridgeException(409, "state_mismatch",
                    "限额领料单另有材料出库单或本轮已结束，不能撤回。请审核后以限额领料单为来源、用负数数量再生成一轮退料");
            }
            if (StockMsg.Col(outs[0], "cHandler").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已审核");
            }
        }

        // 原来的每一行都还在、没有多出的行，本次数量从累计里退回，没有留下本轮的出库单号。
        internal static void CheckUndone(Dictionary<int, LimitLine> before, Dictionary<int, LimitLine> after)
        {
            bool ok = after.Count == before.Count;
            foreach (KeyValuePair<int, LimitLine> kv in before)
            {
                LimitLine now;
                decimal back = kv.Value.Code.Length > 0 ? kv.Value.Acti : 0m;
                ok = ok && after.TryGetValue(kv.Key, out now) && now.Code.Length == 0 && now.Acti == 0m
                    && StockUnits.QtySame(kv.Value.Total - now.Total, back);
            }
            if (!ok)
            {
                throw new BridgeException(409, "u8_rejected", "U8 撤回后限额领料单的已领数量没有退回");
            }
        }
    }
}
