using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;

namespace U8Co
{
    // 在 U8 装载的订单数据集上把一个子件的替代料换成目标（保存由 MoOrderU8 做）。
    // 装载到的子件和替代料须与请求开始时读的快照相同，不同说明处理期间别处改过，409 state_mismatch。
    // 按替代存货对应：留下的在原行上改（MoallocateSubId 不变，子件的 MoallocateSubId 列会引用它），多余的删除，新的新增；
    // 已有子件由某条替代料生成时不能删除该替代料，409 state_mismatch。
    internal static class MoSubsDs
    {
        const string IdCol = "MoallocateSubId";

        public static void Replace(DataSet ds, MoAllocTarget target)
        {
            if (!ds.Tables.Contains(MoCompDs.Subs))
            {
                throw new BridgeException(503, "com_unavailable", "U8 生产订单数据集缺少替代料表");
            }
            MoAllocRow comp = target.Row;
            DataTable table = ds.Tables[MoCompDs.Subs];
            List<DataRow> left = Live(table, comp.AllocateId);
            DataRow alloc = MoCompDs.Find(ds.Tables[MoCompDs.Allocs], comp.AllocateId);
            bool same = Convert.ToInt32(alloc["SortSeq"], CultureInfo.InvariantCulture) == comp.SortSeq
                && MoAllocRow.Norm(Values.Text(alloc["InvCode"])) == MoAllocRow.Norm(comp.InvCode);
            if (!same || !MoSubs.SameSet(left.ConvertAll<MoSubRow>(Of), comp.SubRows))
            {
                throw new BridgeException(409, "state_mismatch", "子件 " + comp.InvCode + "（行号 " + BomReq.Num(comp.SortSeq)
                    + "）或其替代料在处理期间已被修改，未保存，请重新读取后再提交");
            }
            foreach (MoSubRow want in MoUpdateSubs.WantOf(target))
            {
                DataRow row = Take(left, want);
                if (row == null)
                {
                    row = table.NewRow();
                    // 主键是文本列，U8 的替代料集合新增时同样取新的 GUID 文本。
                    MoCompRow.Set(row, IdCol, Guid.NewGuid().ToString());
                    Fill(row, want);
                    table.Rows.Add(row);
                }
                else if (MoSubs.KeyOf(Of(row)) != MoSubs.KeyOf(want))
                {
                    Fill(row, want);
                }
            }
            foreach (DataRow row in left)
            {
                RequireUnused(ds.Tables[MoCompDs.Allocs], Values.Text(row[IdCol]));
                row.Delete();
            }
        }

        static List<DataRow> Live(DataTable table, int allocateId)
        {
            List<DataRow> rows = new List<DataRow>();
            foreach (DataRow row in table.Rows)
            {
                if (row.RowState != DataRowState.Deleted && Convert.ToInt32(row["AllocateId"], CultureInfo.InvariantCulture) == allocateId)
                {
                    rows.Add(row);
                }
            }
            return rows;
        }

        // 取出同一替代存货的现有行（存货重复时优先级相同的在先）；没有时为 null。
        static DataRow Take(List<DataRow> left, MoSubRow want)
        {
            List<DataRow> hits = left.FindAll(delegate(DataRow row) { return Of(row).PartId == want.PartId; });
            if (hits.Count == 0)
            {
                return null;
            }
            DataRow hit = hits.Find(delegate(DataRow row) { return Of(row).Sequence == want.Sequence; }) ?? hits[0];
            left.Remove(hit);
            return hit;
        }

        static MoSubRow Of(DataRow row)
        {
            MoSubRow sub = new MoSubRow();
            sub.AllocateId = Convert.ToInt32(row["AllocateId"], CultureInfo.InvariantCulture);
            sub.Sequence = Convert.ToInt32(row["Sequence"], CultureInfo.InvariantCulture);
            sub.PartId = Convert.ToInt32(row["PartId"], CultureInfo.InvariantCulture);
            foreach (string col in MoSubs.Names())
            {
                sub.Cells[col] = MoSubs.CellOf(col, row[col]);
            }
            return sub;
        }

        static void Fill(DataRow row, MoSubRow want)
        {
            MoCompRow.Set(row, "AllocateId", want.AllocateId);
            MoCompRow.Set(row, "Sequence", want.Sequence);
            MoCompRow.Set(row, "PartId", want.PartId);
            foreach (string col in MoSubs.Names())
            {
                MoCompRow.Set(row, col, MoSubs.ValueOf(col, want.Cell(col)));
            }
        }

        static void RequireUnused(DataTable allocs, string id)
        {
            foreach (DataRow row in allocs.Rows)
            {
                if (row.RowState != DataRowState.Deleted && string.Equals(Values.Text(row[IdCol]), id, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BridgeException(409, "state_mismatch", "子件 " + Values.Text(row["InvCode"]) + "（行号 " + Values.Text(row["SortSeq"])
                        + "）由要删除的替代料生成，不能删除该替代料");
                }
            }
        }
    }
}
