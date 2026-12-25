using System.Collections.Generic;

namespace U8Co
{
    // 审核调价单对供应商存货价格表的结果（纯函数）：每行一项 {line_id, price_id, effect}，另列被自动失效的价格行。
    internal static class PuPriceEffect
    {
        // rows 是 PuPriceSql.Effects 的行，before、after 是审核前后 PuPriceSql.Made 的行。结果与调价方式不符时 409
        //（事务还在，调用方回滚）。新增行要恰好多出一条价格行。
        internal static List<object> Lines(List<Dictionary<string, object>> rows, List<Dictionary<string, object>> before,
            List<Dictionary<string, object>> after)
        {
            Dictionary<int, List<int>> inserted = Inserted(before, after);
            List<object> list = new List<object>();
            for (int i = 0; i < rows.Count; i++)
            {
                string op = CoRows.Col(rows[i], "op");
                bool kept = CoRows.Col(rows[i], "kept").Length > 0;
                int lineId = CoRows.AsId(CoRows.Col(rows[i], "line_id"));
                int priceId = op == PuPriceReq.OpAdd ? Only(inserted, lineId) : CoRows.AsId(CoRows.Col(rows[i], "price_id"));
                bool done = op == PuPriceReq.OpAdd ? priceId > 0 : (op == PuPriceReq.OpDelete ? !kept : kept);
                if (!done)
                {
                    throw new BridgeException(409, "u8_rejected", "审核后供应商存货价格表与调价单不符，明细行 " + PuCalc.Text(lineId));
                }
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["line_id"] = lineId;
                item["price_id"] = priceId;
                item["effect"] = op == PuPriceReq.OpAdd ? "added" : (op == PuPriceReq.OpDelete ? "deleted" : "updated");
                list.Add(item);
            }
            return list;
        }

        // 明细行主键 → 审核中新插入的价格行。
        static Dictionary<int, List<int>> Inserted(List<Dictionary<string, object>> before,
            List<Dictionary<string, object>> after)
        {
            HashSet<int> old = new HashSet<int>();
            for (int i = 0; i < before.Count; i++)
            {
                old.Add(CoRows.AsId(CoRows.Col(before[i], "price_id")));
            }
            Dictionary<int, List<int>> map = new Dictionary<int, List<int>>();
            for (int i = 0; i < after.Count; i++)
            {
                int priceId = CoRows.AsId(CoRows.Col(after[i], "price_id"));
                if (old.Contains(priceId))
                {
                    continue;
                }
                int lineId = CoRows.AsId(CoRows.Col(after[i], "line_id"));
                if (!map.ContainsKey(lineId))
                {
                    map[lineId] = new List<int>();
                }
                map[lineId].Add(priceId);
            }
            return map;
        }

        static int Only(Dictionary<int, List<int>> map, int lineId)
        {
            List<int> ids;
            return map.TryGetValue(lineId, out ids) && ids.Count == 1 ? ids[0] : 0;
        }

        // 审核前未失效、审核后有了失效日期，且不是本单直接变价的价格行。
        internal static List<object> Ended(List<int> openBefore, List<int> endedAfter, List<object> lines)
        {
            HashSet<int> own = new HashSet<int>();
            for (int i = 0; i < lines.Count; i++)
            {
                own.Add((int)((Dictionary<string, object>)lines[i])["price_id"]);
            }
            HashSet<int> open = new HashSet<int>(openBefore);
            List<object> list = new List<object>();
            for (int i = 0; i < endedAfter.Count; i++)
            {
                if (open.Contains(endedAfter[i]) && !own.Contains(endedAfter[i]))
                {
                    list.Add(endedAfter[i]);
                }
            }
            return list;
        }
    }
}
