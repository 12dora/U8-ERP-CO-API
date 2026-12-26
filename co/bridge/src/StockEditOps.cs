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

        // 请求行的数量在修改入口按 6 位小数取整一次（StockUnits.AskQty），之后的核对、金额、件数和货位都用取整后的数；
        // 取整后为 0 的由数量校验拒绝。返回副本，请求本身不改。
        internal static object[] AskLines(object[] lines)
        {
            object[] asked = new object[lines.Length];
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                asked[i] = line == null ? lines[i] : AskLine(line);
            }
            return asked;
        }

        static Dictionary<string, object> AskLine(Dictionary<string, object> line)
        {
            Dictionary<string, object> asked = new Dictionary<string, object>(line, line.Comparer);
            foreach (KeyValuePair<string, object> kv in line)
            {
                decimal qty;
                if ((Same(kv.Key, "iquantity") || Same(kv.Key, "itvquantity"))
                    && StockUnits.Dec(Values.Text(kv.Value), out qty) && StockUnits.AskQty(qty) != qty)
                {
                    asked[kv.Key] = StockUnits.AskQty(qty).ToString("0.######", CultureInfo.InvariantCulture);
                }
            }
            return asked;
        }

        // 各操作的 positions：按请求行下标取，登记到同一个 StockPosEdit。
        static void TakeBins(EditJob job, List<EditOp> ops)
        {
            job.PosEdit = new StockPosEdit(job.Kind, job.Id, job.Bins);
            for (int i = 0; i < ops.Count; i++)
            {
                StockPosEdit.Take(job.Positions, i, out ops[i].Bins, out ops[i].BinsAt);
            }
        }

        // 逐个操作执行，顺序同请求的 lines；400 的 field 补上行下标。
        static void EachOp(OpRun run, List<EditOp> ops, Action<OpRun, EditOp> act)
        {
            for (int i = 0; i < ops.Count; i++)
            {
                run.At = FieldPath.Item("lines", i);
                try
                {
                    act(run, ops[i]);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
        }

        // 由来源单据审核生成的单据（RefuseSource 只放行货位）：不重算辅数量、单价和金额，免得改到货位以外的列。
        static bool Generated(VoucherKind kind, object headRow)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["cSource"] = DomRows.Get(headRow, "cSource");
            head["cBusType"] = DomRows.Get(headRow, "cBusType");
            return StockMisc.MadeBy(kind, head).Length > 0;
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

        static void RefuseSource(VoucherKind kind, Dictionary<string, object> before, Dictionary<string, object> head, object[] lines)
        {
            string maker = StockMisc.MadeBy(kind, before);
            if (maker.Length > 0)
            {
                if (!OnlyPositions(head, lines))
                {
                    throw new BridgeException(409, "state_mismatch", maker + "生成的单据不能修改，只能指定已有行的货位 cposition");
                }
                return;
            }
            string source = StockMsg.Col(before, "cSource");
            if (source.Length > 0 && source != "库存")
            {
                throw new BridgeException(409, "state_mismatch", "只能修改来源为库存的单据");
            }
        }

        // 请求只给已有行指定（或清空）货位：没有表头字段，每行 op=update 且只有 cposition。
        internal static bool OnlyPositions(Dictionary<string, object> head, object[] lines)
        {
            if ((head != null && head.Count > 0) || lines == null || lines.Length == 0)
            {
                return false;
            }
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                if (line == null || Text(line, "op") != "update")
                {
                    return false;
                }
                Dictionary<string, object> fields = FieldsOf(line);
                if (fields.Count != 1 || !Sent(fields, "cposition"))
                {
                    return false;
                }
            }
            return true;
        }

        static void Require(VoucherKind kind)
        {
            if (kind == null)
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持修改");
            }
            // 32 / 11 / 10：来源库存的销售出库单、材料出库单、产成品入库单，只经 StockEditSrc 闸门后进来；34：期初结存单，只经 StockOpening 闸门后进来。
            string st = kind.StType;
            if (st != "08" && st != "09" && st != "10" && st != "11" && st != "12" && st != "01" && st != "32" && st != "34")
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持修改");
            }
        }

        // 按其他入出库的行口径（iQuantity / iNum、单位成本与金额）改的类型：08、09、34，以及来源库存的 10、11、32。
        static bool EightLike(VoucherKind kind)
        {
            string st = kind.StType;
            return st == "08" || st == "09" || st == "10" || st == "11" || st == "32" || st == "34";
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

        // 请求给了这个数值，且与行上现有的不同。
        static bool QtyChanged(object row, Dictionary<string, object> fields, string name)
        {
            if (!Sent(fields, name))
            {
                return false;
            }
            decimal next;
            if (!StockUnits.Dec(Text(fields, name), out next))
            {
                return false;
            }
            decimal prev;
            if (!StockUnits.Dec(DomRows.Get(row, name), out prev))
            {
                return true;
            }
            return next != prev;
        }

        // 改了数量、单价或金额（08/09 红字行据此核对单价的正负）。
        static bool CostChanged(object row, Dictionary<string, object> fields)
        {
            return QtyChanged(row, fields, "iquantity") || QtyChanged(row, fields, "iunitcost") || QtyChanged(row, fields, "iprice");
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

        static void CheckAdd(VoucherKind kind, Dictionary<string, object> fields, bool eight)
        {
            if (Text(fields, "cinvcode").Length == 0)
            {
                throw new BridgeException(400, "bad_request", "表体行缺少存货");
            }
            RequireQty(kind, fields, eight ? "iquantity" : "itvquantity", true);
        }

        static void CheckUpdate(VoucherKind kind, Dictionary<string, object> fields, bool eight)
        {
            RequireQty(kind, fields, eight ? "iquantity" : "itvquantity", false);
        }

        // 其他入库、其他出库的红字就是数量为负的行（表头 bredvouch 仍为 0），数量只要不为 0；其余类型必须大于 0。
        static void RequireQty(VoucherKind kind, Dictionary<string, object> fields, string name, bool required)
        {
            bool signed = StockDom.SignedQty(kind);
            string message = signed ? "数量不能为 0" : "数量必须大于 0";
            if (!Sent(fields, name))
            {
                if (required)
                {
                    throw new BridgeException(400, "bad_request", message);
                }
                return;
            }
            decimal qty;
            if (!StockUnits.Dec(Text(fields, name), out qty) || (signed ? qty == 0m : qty <= 0m))
            {
                throw new BridgeException(400, "bad_request", message);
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
                throw EditMsg.Lost(ctx, ex, Unknown(id, code));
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
    }
}
