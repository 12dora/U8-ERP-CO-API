using System;
using System.Collections.Generic;

namespace U8Co
{
    // 退货申请单修改的行计划：解析 op=update / delete / add，核对可申请数量，保存后回读核对。
    internal static partial class ReturnsApplyEdit
    {
        const string LinesSql = "select AutoID, isnull(iDLsID,0) as dl, convert(varchar(40), isnull(iQuantity,0)) as q, "
            + "isnull(irowno,0) as rowno from SA_ReturnsApplyDetail where ID=?";
        const string PartySql = "select cCusCode, cexch_name from SA_ReturnsApplyMain where ID=?";

        static EditPlan Plan(object conn, int id, object[] lines)
        {
            EditPlan plan = new EditPlan();
            plan.Before = SavedLines(conn, id);
            string party = null;
            int rowNo = 0;
            foreach (EditLine had in plan.Before.Values)
            {
                rowNo = Math.Max(rowNo, had.RowNo);
            }
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> map = (Dictionary<string, object>)lines[i];
                if (Convert.ToString(ReturnsApplyReq.Raw(map, "op")).Trim() != "add")
                {
                    plan.Edits.Add(PlanEdit(plan.Before, map, i));
                    continue;
                }
                party = party ?? Party(conn, id);
                SaleGen.ApplyPlanLine line = SaleGen.PlanAppLine(conn, AsCreate(map), i);
                SaleGen.RequireSameParty(party, line.Party);
                line.RowNo = ++rowNo;
                plan.Adds.Add(line);
            }
            int left = plan.Before.Count - plan.Deleted() + plan.Adds.Count;
            if (left < 1)
            {
                throw BridgeException.BadField("lines", "不能删除全部明细");
            }
            LineCap.RequireMerged(left, plan.Before.Count, LineCap.Max);
            RequireRooms(conn, plan);
            return plan;
        }

        static string Party(object conn, int id)
        {
            Dictionary<string, object> head = Rows.One(conn, PartySql, new object[] { id });
            return CoRows.Col(head, "cCusCode") + "|" + CoRows.Col(head, "cexch_name");
        }

        static EditLine PlanEdit(Dictionary<int, EditLine> before, Dictionary<string, object> map, int i)
        {
            int lineId = ReturnsApplyReq.IdOf(map, "line_id", i);
            EditLine had;
            if (!before.TryGetValue(lineId, out had))
            {
                throw BridgeException.BadField("lines." + i + ".line_id", "明细行不存在");
            }
            EditLine line = new EditLine();
            line.LineId = lineId;
            line.DlLine = had.DlLine;
            line.Fields = map;
            line.Deleted = Convert.ToString(ReturnsApplyReq.Raw(map, "op")).Trim() == "delete";
            if (!line.Deleted && ReturnsApplyReq.Raw(map, "iquantity") != null)
            {
                line.Qty = ReturnsApplyReq.Qty(map, "iquantity", i);
            }
            return line;
        }

        // 加行的请求键换成新增的键：去掉 op，iquantity → quantity。
        static Dictionary<string, object> AsCreate(Dictionary<string, object> map)
        {
            Dictionary<string, object> create = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> pair in map)
            {
                string low = pair.Key.ToLowerInvariant();
                if (low != "op")
                {
                    create[low == "iquantity" ? "quantity" : pair.Key] = pair.Value;
                }
            }
            return create;
        }

        // 按原发货行合计改了数量的行和新增的行，与排除改数量、删除的行之后的可申请数量比较（其余行按原数量占用）。
        static void RequireRooms(object conn, EditPlan plan)
        {
            HashSet<int> freed = new HashSet<int>();
            Dictionary<int, decimal> sum = new Dictionary<int, decimal>();
            foreach (EditLine line in plan.Edits)
            {
                if (line.Deleted || line.Qty > 0m)
                {
                    freed.Add(line.LineId);
                }
                if (line.Qty > 0m && line.DlLine > 0)
                {
                    Add(sum, line.DlLine, line.Qty);
                }
            }
            foreach (SaleGen.ApplyPlanLine line in plan.Adds)
            {
                Add(sum, line.LineId, line.Qty);
            }
            foreach (KeyValuePair<int, decimal> pair in sum)
            {
                ReturnsApplyDom.RequireRoom(conn, pair.Key, freed, pair.Value);
            }
        }

        static void Add(Dictionary<int, decimal> sum, int key, decimal value)
        {
            decimal had;
            sum.TryGetValue(key, out had);
            sum[key] = had + value;
        }

        static void Recheck(object conn, EditPlan plan)
        {
            foreach (SaleGen.ApplyPlanLine line in plan.Adds)
            {
                SaleGen.RequireAppSourceOpen(conn, line.LineId);
            }
            RequireRooms(conn, plan);
        }

        static Dictionary<int, EditLine> SavedLines(object conn, int id)
        {
            Dictionary<int, EditLine> map = new Dictionary<int, EditLine>();
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, LinesSql, new object[] { id });
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                EditLine line = new EditLine();
                line.LineId = CoRows.AsId(CoRows.Col(rows[i], "AutoID"));
                line.DlLine = CoRows.AsId(CoRows.Col(rows[i], "dl"));
                line.RowNo = CoRows.AsId(CoRows.Col(rows[i], "rowno"));
                line.Qty = -PuInv.Num(CoRows.Col(rows[i], "q"));
                map[line.LineId] = line;
            }
            return map;
        }

        static void RequireSaved(object conn, int id, EditPlan plan)
        {
            string wrong = Mismatch(plan, SavedLines(conn, id));
            if (wrong.Length > 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 保存的退货申请单" + wrong + "与请求不一致");
            }
        }

        // 保存后的行与计划比较：行数、删掉的行、改过数量的行、新增的行（按原发货行和数量一对一）。返回不符的项，相符为空串。
        static string Mismatch(EditPlan plan, Dictionary<int, EditLine> now)
        {
            if (now.Count != plan.Before.Count - plan.Deleted() + plan.Adds.Count)
            {
                return "行数";
            }
            foreach (EditLine line in plan.Edits)
            {
                EditLine saved;
                bool there = now.TryGetValue(line.LineId, out saved);
                if (line.Deleted ? there : !there)
                {
                    return "删除行";
                }
                if (line.Qty > 0m && !StockUnits.QtySame(saved.Qty, line.Qty))
                {
                    return "数量";
                }
            }
            return AddsFound(plan, now) ? "" : "新增行";
        }

        static bool AddsFound(EditPlan plan, Dictionary<int, EditLine> now)
        {
            List<EditLine> fresh = new List<EditLine>();
            foreach (EditLine line in now.Values)
            {
                if (!plan.Before.ContainsKey(line.LineId))
                {
                    fresh.Add(line);
                }
            }
            foreach (SaleGen.ApplyPlanLine add in plan.Adds)
            {
                int at = fresh.FindIndex(delegate(EditLine line)
                {
                    return line.DlLine == add.LineId && StockUnits.QtySame(line.Qty, add.Qty);
                });
                if (at < 0)
                {
                    return false;
                }
                fresh.RemoveAt(at);
            }
            return fresh.Count == 0;
        }

        sealed class EditPlan
        {
            internal Dictionary<int, EditLine> Before;
            internal List<EditLine> Edits = new List<EditLine>();
            internal List<SaleGen.ApplyPlanLine> Adds = new List<SaleGen.ApplyPlanLine>();

            internal int Deleted()
            {
                int n = 0;
                foreach (EditLine line in Edits)
                {
                    n = n + (line.Deleted ? 1 : 0);
                }
                return n;
            }
        }

        // 请求里的改删行，或库里读出的行（Qty 取正数）。
        sealed class EditLine
        {
            internal int LineId;
            internal int DlLine;
            internal int RowNo;
            internal decimal Qty;
            internal bool Deleted;
            internal Dictionary<string, object> Fields;
        }
    }
}
