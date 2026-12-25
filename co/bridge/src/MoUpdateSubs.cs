using System.Collections.Generic;

namespace U8Co
{
    // 生产订单修改里的子件替代料：读快照（Capture）、目标（WantOf：调用方给了的用给的，否则保持现有）、响应（Output）。
    // 写入在 MoOrderU8 装载的订单数据集上换行（MoSubsDs），和行字段一次保存；没给替代料的子件不动。
    // 替代系数是比例，不随行数量缩放。
    internal static class MoUpdateSubs
    {
        // 调用前：读快照里每个子件的替代料，挂到 MoAllocRow.SubRows。
        public static void Capture(object conn, MoSnap snap)
        {
            List<int> ids = new List<int>();
            for (int i = 0; i < snap.Allocs.Count; i++)
            {
                ids.Add(snap.Allocs[i].AllocateId);
            }
            Dictionary<int, List<MoSubRow>> map = MoSubs.ByAlloc(ids.Count == 0 ? new List<MoSubRow>() : MoSubs.Read(conn, ids));
            for (int i = 0; i < snap.Allocs.Count; i++)
            {
                List<MoSubRow> subs;
                MoAllocRow a = snap.Allocs[i];
                a.SubRows = map.TryGetValue(a.AllocateId, out subs) ? subs : new List<MoSubRow>();
            }
        }

        // 子件的目标替代料：调用方给了的用给的，否则是快照的。
        internal static List<MoSubRow> WantOf(MoAllocTarget t)
        {
            if (t.Given)
            {
                return t.Want ?? new List<MoSubRow>();
            }
            return t.Row.SubRows ?? new List<MoSubRow>();
        }

        // 要改的子件：快照 AllocateId → 目标（调用方给了且与现有不同的）。
        internal static Dictionary<int, MoAllocTarget> Pairs(MoPlan plan)
        {
            Dictionary<int, MoAllocTarget> pairs = new Dictionary<int, MoAllocTarget>();
            foreach (List<MoAllocTarget> list in plan.Allocs.Values)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].Given && list[i].SubsChanged)
                    {
                        pairs[list[i].Row.AllocateId] = list[i];
                    }
                }
            }
            return pairs;
        }

        // 响应的 allocations：替代料改了的子件（回读的新值），每项 line_id、allocate_id、sort_seq、inv_code、substitutes
        // （形状同 vouchers/load）。没有改替代料时为 null（响应不带这个键）。
        internal static List<object> Output(MoPlan plan, MoSnap after)
        {
            List<object> items = new List<object>();
            foreach (MoAllocTarget t in Pairs(plan).Values)
            {
                MoAllocRow now = after.AllocById(t.Row.AllocateId);
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["line_id"] = t.Row.MoDId;
                item["allocate_id"] = now == null ? 0 : now.AllocateId;
                item["sort_seq"] = t.Row.SortSeq;
                item["inv_code"] = t.Row.InvCode;
                List<object> subs = new List<object>();
                List<MoSubRow> rows = now == null || now.SubRows == null ? new List<MoSubRow>() : now.SubRows;
                for (int i = 0; i < rows.Count; i++)
                {
                    subs.Add(MoSubs.Output(rows[i]));
                }
                item[MoSubs.Key] = subs;
                items.Add(item);
            }
            return items.Count == 0 ? null : items;
        }
    }
}
