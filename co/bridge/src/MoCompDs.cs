using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 在 U8 装载的订单数据集（MOrderDs：Order / MOrderDetails / MoAllocates / MoAllocateSubs）上按计划改子件，
    // 照 U8 的持久化规则（DACMOrder.Save 按行状态：Added 先取号再插入，Modified 按原 AllocateId 更新，Deleted 删除）：
    // 修改 = 只给请求里给了的列赋值（行变 Modified，AllocateId 不变）；删除 = 先删该子件的替代料行，再 DataRow.Delete；
    // 新增 = NewRow 填列后 Add（AllocateId 先给临时负数，保存时 U8 取号替换）。没动的子件一律保持 Unchanged：
    // 改完核对各表的行状态数与计划完全一致，否则不保存。
    internal static class MoCompDs
    {
        public const string Order = "Order";
        public const string Lines = "MOrderDetails";
        public const string Allocs = "MoAllocates";
        public const string Subs = "MoAllocateSubs";
        static readonly string[] Tables = new string[] { Order, Lines, Allocs, Subs };

        // 各表行数与行状态，写进 notes：如「MoAllocates 12（改 1 增 1 删 1）」。
        public static string Counts(DataSet ds)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < Tables.Length; i++)
            {
                if (!ds.Tables.Contains(Tables[i]))
                {
                    continue;
                }
                int[] n = States(ds.Tables[Tables[i]]);
                sb.Append(sb.Length > 0 ? "；" : "").Append(Tables[i]).Append(' ').Append(Num(n[0] + n[1] + n[2] + n[3]))
                    .Append("（改 ").Append(Num(n[1])).Append(" 增 ").Append(Num(n[2])).Append(" 删 ").Append(Num(n[3])).Append('）');
            }
            return sb.ToString();
        }

        // [Unchanged, Modified, Added, Deleted]
        internal static int[] States(DataTable t)
        {
            int[] n = new int[4];
            for (int i = 0; i < t.Rows.Count; i++)
            {
                DataRowState s = t.Rows[i].RowState;
                n[s == DataRowState.Modified ? 1 : s == DataRowState.Added ? 2 : s == DataRowState.Deleted ? 3 : 0]++;
            }
            return n;
        }

        // 装载后应全是 Unchanged；合并留下的非 Unchanged 行（子件、替代料表）先 AcceptChanges，记一条 note。表头、行表不动。
        public static void Settle(DataSet ds, WorkItem item)
        {
            if (!ds.Tables.Contains(Allocs))
            {
                throw new BridgeException(503, "com_unavailable", "U8 生产订单数据集缺少子件表");
            }
            string[] names = new string[] { Allocs, Subs };
            for (int i = 0; i < names.Length; i++)
            {
                if (ds.Tables.Contains(names[i]) && ds.Tables[names[i]].GetChanges() != null)
                {
                    CoRows.Note(item, "MoComp 合并后 " + names[i] + " 有未确认的行，已确认");
                    ds.Tables[names[i]].AcceptChanges();
                }
            }
            for (int i = 0; i < 2; i++)
            {
                if (ds.Tables.Contains(Tables[i]) && ds.Tables[Tables[i]].GetChanges() != null)
                {
                    throw new BridgeException(409, "u8_rejected", "U8 装载的生产订单有未确认的改动，未保存");
                }
            }
        }

        // parts：写完各列后由 U8 按自由项取物料（MoOrderU8.Parts）。
        public static void Apply(DataSet ds, MoCompRun run, WorkItem item, Action parts)
        {
            DataTable t = ds.Tables[Allocs];
            int temp = 0;
            int subs = 0;
            for (int i = 0; i < run.Ops.Count; i++)
            {
                MoCompOp op = run.Ops[i];
                if (op.IsAdd)
                {
                    temp--;
                    op.Data = MoCompRow.Add(t, op, temp, item);
                    continue;
                }
                DataRow row = Find(t, op.Before.AllocateId);
                if (op.IsDelete)
                {
                    subs += DropSubs(ds, op.Before.AllocateId);
                    row.Delete();
                }
                else
                {
                    MoCompRow.Update(row, op);
                    op.Data = row;
                }
            }
            parts();
            Expect(ds, run, subs);
            CoRows.Note(item, "MoComp 改动后 " + Counts(ds));
        }

        internal static DataRow Find(DataTable t, int allocateId)
        {
            for (int i = 0; i < t.Rows.Count; i++)
            {
                DataRow row = t.Rows[i];
                if (row.RowState != DataRowState.Deleted && Convert.ToInt32(row["AllocateId"], CultureInfo.InvariantCulture) == allocateId)
                {
                    return row;
                }
            }
            throw new BridgeException(409, "u8_rejected", "U8 装载的生产订单里没有子件 " + Num(allocateId) + "，未保存");
        }

        // 行字段修改后、保存前：增删的行数等于计划，子件只随删掉的行删，否则不保存。
        internal static void ExpectLines(DataSet ds, MoPlan plan)
        {
            int[] lines = States(ds.Tables[Lines]);
            int[] allocs = States(ds.Tables[Allocs]);
            int gone = 0;
            int comps = 0;
            foreach (MoTarget t in plan.Lines)
            {
                gone += t.Deleted ? 1 : 0;
                comps += t.Deleted ? plan.Allocs[t.Row.MoDId].Count : 0;
            }
            if (lines[2] != plan.Added.Count || lines[3] != gone || allocs[2] > 0 || allocs[3] > comps)
            {
                throw new BridgeException(500, "internal", "生产订单数据集的改动与计划不符，未保存（" + Counts(ds) + "）");
            }
        }

        static int DropSubs(DataSet ds, int allocateId)
        {
            if (!ds.Tables.Contains(Subs))
            {
                return 0;
            }
            DataTable t = ds.Tables[Subs];
            int n = 0;
            for (int i = 0; i < t.Rows.Count; i++)
            {
                DataRow row = t.Rows[i];
                if (row.RowState != DataRowState.Deleted && Convert.ToInt32(row["AllocateId"], CultureInfo.InvariantCulture) == allocateId)
                {
                    row.Delete();
                    n++;
                }
            }
            return n;
        }

        // 行状态必须与计划一致：表头不增删、行不变，子件 改 / 增 / 删 = 计划数，替代料只有随子件删掉的行。
        internal static void Expect(DataSet ds, MoCompRun run, int subs)
        {
            int[] a = States(ds.Tables[Allocs]);
            bool ok = a[1] == run.CountOf(MoCompEdit.Update) && a[2] == run.CountOf(MoCompEdit.Add)
                && a[3] == run.CountOf(MoCompEdit.Delete);
            // 表头行：业务对象改子件时会把它标为已修改（保存前 Pack 也改它），只要求没有增删。
            int[] order = ds.Tables.Contains(Order) ? States(ds.Tables[Order]) : new int[4];
            ok = ok && order[2] == 0 && order[3] == 0 && (!ds.Tables.Contains(Lines) || ds.Tables[Lines].GetChanges() == null);
            if (!ok || !SubsOk(ds, subs))
            {
                throw new BridgeException(500, "internal", "子件数据集的改动与计划不符，未保存（" + Counts(ds) + "）");
            }
        }

        static bool SubsOk(DataSet ds, int subs)
        {
            if (!ds.Tables.Contains(Subs))
            {
                return subs == 0;
            }
            int[] s = States(ds.Tables[Subs]);
            return s[1] == 0 && s[2] == 0 && s[3] == subs;
        }

        static string Num(int n)
        {
            return n.ToString(CultureInfo.InvariantCulture);
        }
    }

    // 子件行的赋值：列不存在 503（U8 版本不符）；值按列类型转换；空串写 NULL。
    internal static class MoCompRow
    {
        public static void Update(DataRow row, MoCompOp op)
        {
            MoCompEdit e = op.Edit;
            if (e.HasQty || op.QtySet)
            {
                Set(row, "Qty", op.Qty);
            }
            if (op.AuxQty >= 0m)
            {
                Set(row, "AuxQty", op.AuxQty);
            }
            if (e.HasBaseN)
            {
                Set(row, "BaseQtyN", op.BaseN);
            }
            if (e.HasBaseD)
            {
                Set(row, "BaseQtyD", op.BaseD);
            }
            if (e.HasScrap)
            {
                Set(row, "CompScrap", op.Scrap);
            }
            if (e.Wip > 0)
            {
                Set(row, "WIPType", op.Wip);
            }
            Texts(row, e);
            MoCompExtra.Write(row, op);
        }

        static void Texts(DataRow row, MoCompEdit e)
        {
            if (e.Wh != null)
            {
                Set(row, "WhCode", e.Wh);
            }
            if (e.Remark != null)
            {
                Set(row, "Remark", e.Remark);
            }
            if (e.StartDem != null)
            {
                Set(row, "StartDemDate", Date(e.StartDem));
            }
            if (e.EndDem != null)
            {
                Set(row, "EndDemDate", Date(e.EndDem));
            }
        }

        // 新增行：先填缺省（U8 账套里子件行的常见值），再填请求的值；仍为空的非空列按类型补 0 / false / 空串并记 note。
        public static DataRow Add(DataTable t, MoCompOp op, int temp, WorkItem item)
        {
            DataRow row = t.NewRow();
            Defaults(row);
            if (!t.Columns.Contains("AllocateId") || !t.Columns["AllocateId"].AutoIncrement)
            {
                Set(row, "AllocateId", temp);
            }
            Set(row, "MoDId", op.Line.MoDId);
            Set(row, "SortSeq", op.SortSeq);
            Set(row, "InvCode", op.InvCode);
            Set(row, "ComponentId", op.PartId);
            Set(row, "Qty", op.Qty);
            Set(row, "BaseQtyN", op.BaseN);
            Set(row, "BaseQtyD", op.BaseD);
            Set(row, "CompScrap", op.Scrap);
            Set(row, "WIPType", op.Wip);
            Set(row, "WhCode", op.Wh);
            Set(row, "Remark", op.Remark);
            Set(row, "StartDemDate", Date(op.StartDem));
            Set(row, "EndDemDate", Date(op.EndDem));
            MoCompExtra.Write(row, op);
            string filled = FillRequired(row);
            if (filled.Length > 0)
            {
                CoRows.Note(item, "MoComp 新增子件补缺省列：" + filled);
            }
            t.Rows.Add(row);
            return row;
        }

        // 账套数据里全部子件行一致的值（OpSeq 0000、变动用量、领用、普通件、无需求跟踪、累计量 0、各标志 0）。表里没有的列跳过。
        // 列名是数据集 MOrderDs.MoAllocates 的：产出品 IsByproduct、质检 IsQc、成本在制关联 CostWIPRelFlag（与库列名不同）。
        static void Defaults(DataRow row)
        {
            object[][] values = new object[][]
            {
                new object[] { "OpSeq", "0000" }, new object[] { "FVFlag", 1 }, new object[] { "ParentScrap", 0m },
                new object[] { "IssQty", 0m }, new object[] { "ProductType", 1 }, new object[] { "IsByproduct", false },
                new object[] { "IsQc", false }, new object[] { "Offset", 0 }, new object[] { "SoType", 0 },
                new object[] { "OpComponentId", 0 }, new object[] { "QmFlag", false }, new object[] { "RequisitionFlag", false },
                new object[] { "CostWIPRelFlag", false }, new object[] { "InvAlloeFlag", false }
            };
            for (int i = 0; i < values.Length; i++)
            {
                if (row.Table.Columns.Contains((string)values[i][0]))
                {
                    Set(row, (string)values[i][0], values[i][1]);
                }
            }
        }

        static string FillRequired(DataRow row)
        {
            List<string> names = new List<string>();
            foreach (DataColumn c in row.Table.Columns)
            {
                if (c.AllowDBNull || c.AutoIncrement || !row.IsNull(c))
                {
                    continue;
                }
                object v = Zero(c.DataType);
                if (v != null)
                {
                    row[c] = v;
                    names.Add(c.ColumnName);
                }
            }
            return string.Join("、", names.ToArray());
        }

        static object Zero(Type t)
        {
            if (t == typeof(string))
            {
                return "";
            }
            if (t == typeof(bool))
            {
                return false;
            }
            if (t == typeof(Guid) || t == typeof(DateTime) || t == typeof(byte[]))
            {
                return null;
            }
            return t.IsPrimitive || t == typeof(decimal) ? Convert.ChangeType(0, t, CultureInfo.InvariantCulture) : null;
        }

        internal static void Set(DataRow row, string col, object value)
        {
            if (!row.Table.Columns.Contains(col))
            {
                throw new BridgeException(503, "com_unavailable", "U8 生产订单子件数据集缺少列 " + col);
            }
            DataColumn c = row.Table.Columns[col];
            string text = value as string;
            if (value == null || (text != null && text.Length == 0 && c.DataType != typeof(string)))
            {
                row[c] = DBNull.Value;
                return;
            }
            if (text != null && text.Length == 0)
            {
                row[c] = c.AllowDBNull ? (object)DBNull.Value : "";
                return;
            }
            row[c] = c.DataType.IsInstanceOfType(value) ? value : Convert.ChangeType(value, c.DataType, CultureInfo.InvariantCulture);
        }

        // yyyy-MM-dd → DateTime；空串 → null（写 NULL）。
        static object Date(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }
            return DateTime.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }
}
