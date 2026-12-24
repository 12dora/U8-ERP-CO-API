using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 明细 op 解析，以及克隆新行时要清掉的旧列。
    internal static partial class StockEdit
    {

        static List<EditOp> Parse(List<object> rows, object[] lines, string lineCol)
        {
            List<EditOp> ops = new List<EditOp>();
            int deletes = 0;
            int adds = 0;
            if (lines == null)
            {
                return ops;
            }
            for (int i = 0; i < lines.Length; i++)
            {
                EditOp op = One(rows, lines[i], lineCol);
                ops.Add(op);
                if (op.Op == "delete")
                {
                    deletes = deletes + 1;
                }
                if (op.Op == "add")
                {
                    adds = adds + 1;
                }
            }
            if (rows.Count > 0 && deletes >= rows.Count && adds == 0)
            {
                throw new BridgeException(400, "bad_request", "不能删除全部明细");
            }
            LineCap.RequireMerged(rows.Count - deletes + adds, rows.Count, LineCap.Max);
            return ops;
        }

        static EditOp One(List<object> rows, object raw, string lineCol)
        {
            Dictionary<string, object> line = raw as Dictionary<string, object>;
            if (line == null)
            {
                throw new BridgeException(400, "bad_request", "表体行不是对象");
            }
            string op = Text(line, "op");
            EditOp item = new EditOp();
            item.Op = op;
            item.Fields = FieldsOf(line);
            if (op == "add")
            {
                return item;
            }
            if (op != "update" && op != "delete")
            {
                throw new BridgeException(400, "bad_request", "op 只能是 add、update 或 delete");
            }
            int id = AsId(Raw(line, "line_id"));
            item.Target = Find(rows, lineCol, id);
            if (item.Target == null)
            {
                throw new BridgeException(400, "bad_request", "明细行不存在");
            }
            return item;
        }

        static Dictionary<string, object> FieldsOf(Dictionary<string, object> line)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> kv in line)
            {
                if (Same(kv.Key, "op") || Same(kv.Key, "line_id"))
                {
                    continue;
                }
                fields[kv.Key] = kv.Value;
            }
            return fields;
        }

        static object Find(List<object> rows, string lineCol, int id)
        {
            if (id <= 0)
            {
                return null;
            }
            for (int i = 0; i < rows.Count; i++)
            {
                if (SameId(DomRows.Get(rows[i], lineCol), id))
                {
                    return rows[i];
                }
            }
            return null;
        }

        // 共用最大行号：取行数与各行指定属性的最大值（StockEdit / StockEditSrcApply / PuEditMoreDom 共用）。
        internal static int MaxRowNo(List<object> rows, params string[] attrs)
        {
            int max = rows == null ? 0 : rows.Count;
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                for (int a = 0; attrs != null && a < attrs.Length; a++)
                {
                    int n = CoRows.AsId(DomRows.Get(rows[i], attrs[a]));
                    if (n > max)
                    {
                        max = n;
                    }
                }
            }
            return max;
        }

        static int NextRow(List<object> rows)
        {
            return MaxRowNo(rows, "irowno") + 1;
        }

        static void Release(List<object> nodes)
        {
            if (nodes == null)
            {
                return;
            }
            for (int i = 0; i < nodes.Count; i++)
            {
                ComUtil.ReleaseOne(nodes[i]);
            }
        }

        static void RefuseSource(Dictionary<string, object> head)
        {
            if (StockCo.FromTransfer(head))
            {
                throw new BridgeException(409, "state_mismatch", "调拨生成的单据不能修改");
            }
            string source = StockMsg.Col(head, "cSource");
            if (source.Length > 0 && source != "库存")
            {
                throw new BridgeException(409, "state_mismatch", "只能修改来源为库存的单据");
            }
        }

        static void Require(VoucherKind kind)
        {
            if (kind == null)
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持修改");
            }
            // 32 / 11：来源库存的销售出库单、材料出库单，只经 StockEditSrc 闸门后进来；34：期初结存单，只经 StockOpening 闸门后进来。
            string st = kind.StType;
            if (st != "08" && st != "09" && st != "11" && st != "12" && st != "01" && st != "32" && st != "34")
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持修改");
            }
        }

        // 按其他入出库的行口径（iQuantity / iNum、单位成本与金额）改的类型：08、09、34，以及来源库存的 11、32。
        static bool EightLike(VoucherKind kind)
        {
            return kind.StType == "08" || kind.StType == "09" || kind.StType == "11" || kind.StType == "32" || kind.StType == "34";
        }

        static string LineCol(VoucherKind kind)
        {
            if (kind.LineIdColumn != null && kind.LineIdColumn.Length > 0)
            {
                return kind.LineIdColumn;
            }
            return "AutoID";
        }

        static bool SameId(string text, int id)
        {
            int got;
            if (int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out got))
            {
                return got == id;
            }
            decimal num;
            if (!StockUnits.Dec(text, out num))
            {
                return false;
            }
            return num == id;
        }

        static int AsId(object value)
        {
            int id = CoRows.AsId(value);
            if (id > 0)
            {
                return id;
            }
            decimal num;
            if (StockUnits.Dec(Values.Text(value), out num) && num == decimal.Truncate(num) && num > 0m && num <= int.MaxValue)
            {
                return (int)num;
            }
            return 0;
        }

        static object Raw(Dictionary<string, object> map, string name)
        {
            if (map == null)
            {
                return null;
            }
            foreach (KeyValuePair<string, object> kv in map)
            {
                if (Same(kv.Key, name))
                {
                    return kv.Value;
                }
            }
            return null;
        }

        static string Text(Dictionary<string, object> map, string name)
        {
            return Values.Text(Raw(map, name)).Trim();
        }

        static bool Sent(Dictionary<string, object> map, string name)
        {
            if (map == null)
            {
                return false;
            }
            foreach (KeyValuePair<string, object> kv in map)
            {
                if (Same(kv.Key, name))
                {
                    return true;
                }
            }
            return false;
        }

        static bool Same(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        // 克隆行只留表头外键、行号、editprop。调拨再留 bcosting。其余等调用方字段和算出的单价金额写入。
        static void KeepOnly(object row, bool eight)
        {
            object attrs = null;
            try
            {
                attrs = ComUtil.Get(row, "attributes");
                List<string> drop = DropNames(attrs, eight);
                for (int i = 0; i < drop.Count; i++)
                {
                    ComUtil.Call(row, "removeAttribute", new object[] { drop[i] });
                }
            }
            finally
            {
                ComUtil.ReleaseOne(attrs);
            }
        }

        static List<string> DropNames(object attrs, bool eight)
        {
            List<string> drop = new List<string>();
            if (attrs == null)
            {
                return drop;
            }
            int n = Convert.ToInt32(ComUtil.Get(attrs, "length"));
            for (int i = 0; i < n; i++)
            {
                object attr = ComUtil.Call(attrs, "item", new object[] { i });
                try
                {
                    string name = Values.Text(ComUtil.Get(attr, "nodeName"));
                    if (!KeepCol(name, eight))
                    {
                        drop.Add(name);
                    }
                }
                finally
                {
                    ComUtil.ReleaseOne(attr);
                }
            }
            return drop;
        }

        static bool KeepCol(string name, bool eight)
        {
            if (Same(name, "id") || Same(name, "irowno") || Same(name, "editprop"))
            {
                return true;
            }
            return !eight && Same(name, "bcosting");
        }

        static void CheckAdd(Dictionary<string, object> fields, bool eight)
        {
            if (Text(fields, "cinvcode").Length == 0)
            {
                throw new BridgeException(400, "bad_request", "表体行缺少存货");
            }
            RequirePositive(fields, eight ? "iquantity" : "itvquantity", true);
        }

        static void CheckUpdate(Dictionary<string, object> fields, bool eight)
        {
            RequirePositive(fields, eight ? "iquantity" : "itvquantity", false);
        }

        static void RequirePositive(Dictionary<string, object> fields, string name, bool required)
        {
            if (!Sent(fields, name))
            {
                if (required)
                {
                    throw new BridgeException(400, "bad_request", "数量必须大于 0");
                }
                return;
            }
            decimal qty;
            if (!StockUnits.Dec(Text(fields, name), out qty) || qty <= 0m)
            {
                throw new BridgeException(400, "bad_request", "数量必须大于 0");
            }
        }
        static ApiResult AfterSaved(WorkContext ctx, VoucherKind kind, int id, object headDom)
        {
            string code = "";
            try
            {
                code = LoadedCode(headDom, kind.CodeColumn);
                return EditMsg.Saved(ctx, kind, id, null, 0);
            }
            catch (Exception ex)
            {
                BridgeException bridge = ex as BridgeException;
                if (bridge != null && bridge.Code == "outcome_unknown")
                {
                    throw;
                }
                CoRows.Note(ctx.Item, "Saved " + ex.Message);
                throw new BridgeException(504, "outcome_unknown", Unknown(id, code));
            }
        }

        static string LoadedCode(object dom, string column)
        {
            List<object> rows = DomRows.RowsOf(dom);
            try
            {
                if (rows == null || rows.Count == 0 || column == null)
                {
                    return "";
                }
                return DomRows.Get(rows[0], column).Trim();
            }
            finally
            {
                Release(rows);
            }
        }

        static string Unknown(int id, string code)
        {
            string msg = "已保存但未能确定单据标识";
            string no = code == null ? "" : code.Trim();
            if (no.Length > 0)
            {
                msg = msg + "，单号 " + no;
            }
            if (id > 0)
            {
                msg = msg + "，标识 " + id.ToString(CultureInfo.InvariantCulture);
            }
            return msg;
        }

        static void RecordPosAdd(OpRun run, object row)
        {
            if (!run.Eight)
            {
                return;
            }
            string pos = DomRows.Get(row, "cPosition").Trim();
            decimal qty;
            if (pos.Length == 0 || !StockUnits.Dec(DomRows.Get(row, "iQuantity"), out qty))
            {
                return;
            }
            StockPosAdd add = new StockPosAdd();
            add.Inv = DomRows.Get(row, "cInvCode").Trim();
            add.Pos = pos;
            add.Qty = qty;
            if (run.PosAdds == null)
            {
                run.PosAdds = new List<StockPosAdd>();
            }
            run.PosAdds.Add(add);
        }

        sealed class EditOp
        {
            public string Op;
            public Dictionary<string, object> Fields;
            public object Target;
        }

        sealed class EditJob
        {
            public object Conn;
            public VoucherKind Kind;
            public int Id;
            public object DomH;
            public object DomB;
            public Dictionary<string, object> Head;
            public object[] Lines;
            public bool Eight;
            public bool RedPur;
            public string Today;
            public string OldWh;
            public string Wh;
            public HashSet<int> Bins;
            public List<StockPosChange> PosChanges;
            public List<StockPosAdd> PosAdds;
            public List<int> CheckEditedIds;
            public int CheckAddedCount;
        }

        sealed class OpRun
        {
            public object Conn;
            public VoucherKind Kind;
            public int Id;
            public object Dom;
            public bool Eight;
            public bool RedPur;
            public string Today;
            public object Seed;
            public int Next;
            public List<string> Schema;
            public string TvCode;
            // 表头仓库编码（StockEdit 在入出库单据修改时填入用于货位核对；StockMiscEdit 在盘点单修改时填入用于补账面数量）。
            public string Wh;
            public bool WhPosChecked;
            public bool WhPos;
            public HashSet<int> Bins;
            public List<StockPosChange> PosChanges;
            public List<StockPosAdd> PosAdds;
            public List<int> CheckEditedIds;
            public int CheckAddedCount;
        }

    }
}
