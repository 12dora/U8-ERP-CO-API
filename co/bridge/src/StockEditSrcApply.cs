using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 把请求写进 Load 回来的 DOM：表头 editprop=M 加备注和自定义项；表体按 op 标 M / D。
    // 返回本次改了数量或删掉的行（AutoID → 新数量，删除为 0），交给回写核对。
    internal static partial class StockEditSrc
    {
        const string LineCol = "AutoID";

        static Dictionary<string, decimal> Apply(WorkContext ctx, EditReq req, StockLoaded loaded)
        {
            object conn = ctx.Conn;
            List<object> heads = DomRows.RowsOf(loaded.Head);
            List<object> rows = null;
            try
            {
                if (heads.Count == 0)
                {
                    throw new BridgeException(404, "not_found", "单据不存在");
                }
                List<string> headNames = DomRows.Schema(loaded.Head);
                StockDom.SetCell(loaded.Head, heads[0], "editprop", "M", headNames);
                CheckWhChange(ctx, req, heads[0]);
                WriteFields(req.Kind, loaded.Head, heads[0], true, req.Head, headNames);
                if (req.Date != null)
                {
                    // 来源发货单的销售出库单改日期（StockEditSrcJoint.TakeDate 已核对格式和库存结账）。
                    StockDom.SetCell(loaded.Head, heads[0], Canonical(headNames, "ddate") ?? "ddate", req.Date, headNames);
                }
                rows = DomRows.RowsOf(loaded.Body);
                LineRun run = new LineRun();
                run.Ctx = ctx;
                run.Conn = conn;
                run.Project = new StockProject(ctx);
                run.Req = req;
                run.Head = loaded.Head;
                run.HeadRow = heads[0];
                run.Dom = loaded.Body;
                run.Schema = DomRows.Schema(loaded.Body);
                run.Plan = new Dictionary<string, decimal>(StringComparer.Ordinal);
                run.Adds = req.Adds ?? new List<SrcNewLine>();
                run.Positions = ctx.Item.Positions;
                req.PosEdit = new StockPosEdit(req.Kind, req.Id, req.Bins);
                run.NextRow = StockEdit.MaxRowNo(rows, "irowno");
                for (int i = 0; i < rows.Count; i++)
                {
                    StockDom.SetCell(run.Dom, rows[i], "editprop", "", run.Schema);
                }
                ApplyLines(run, rows);
                return run.Plan;
            }
            finally
            {
                Release(heads);
                Release(rows);
            }
        }

        static void ApplyLines(LineRun run, List<object> rows)
        {
            int deletes = 0;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> seenAdd = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < run.Req.Lines.Length; i++)
            {
                Dictionary<string, object> line = run.Req.Lines[i] as Dictionary<string, object>;
                if (line == null)
                {
                    throw BridgeException.BadField(FieldPath.Item("lines", i), "表体行不是对象");
                }
                run.At = FieldPath.Item("lines", i);
                try
                {
                    StockPosEdit.Take(run.Positions, i, out run.Bins, out run.BinsAt);
                    deletes += ApplyLine(run, rows, line, seen, seenAdd);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
            if (rows.Count > 0 && deletes >= rows.Count && run.Adds.Count == 0)
            {
                throw BridgeException.BadField("lines", "不能删除全部明细");
            }
            LineCap.RequireMerged(rows.Count - deletes + run.Adds.Count, rows.Count, LineCap.Max);
            SyncOrderCode(run);
            SyncMfgHead(run);
        }

        // 一行：删除返回 1，修改或新增返回 0。行内 400 的 field 由调用方补下标。
        static int ApplyLine(LineRun run, List<object> rows, Dictionary<string, object> line,
            HashSet<string> seen, HashSet<string> seenAdd)
        {
            string op = OpOf(line);
            if (op == "add")
            {
                AddSourcedLine(run, rows, line, seenAdd);
                return 0;
            }
            object row = Find(rows, CoRows.AsId(Raw(line, "line_id")));
            if (row == null)
            {
                throw BridgeException.BadField("lines.line_id", "明细行不存在");
            }
            if (!seen.Add(RowKey(row)))
            {
                throw BridgeException.BadField("lines.line_id", "明细行重复");
            }
            Dictionary<string, object> fields = FieldsOf(line);
            if (run.Req.QtyLock != null && op == "update")
            {
                fields = DropSameQty(run.Req.Kind, DomRows.Get(row, "iQuantity"), fields);
            }
            // 限额领料单来源的行取消货位后也不能改数量、删行，先于货位限制拒绝。
            if (run.Req.Source == StockLimit.Source && (op == "delete" || Sent(fields, "iquantity")))
            {
                RefuseLocked(run.Req);
            }
            StockPosGuard.RefuseBinnedEdit(run.Req.Kind, StockPosGuard.Binned(run.Req.Bins, row, LineCol), op, fields, run.Bins != null);
            if (op == "delete")
            {
                RefuseLocked(run.Req);
                StockDom.SetCell(run.Dom, row, "editprop", "D", run.Schema);
                run.Plan[RowKey(row)] = 0m;
                return 1;
            }
            UpdateLine(run, row, fields);
            run.Req.PosEdit.Change(run.Dom, row, run.Schema, run.Bins, run.BinsAt);
            return 0;
        }

        // op 不分大小写，缺省为 update；add 按规则表 AddRules 放行，其他 400。
        static string OpOf(Dictionary<string, object> line)
        {
            string op = Values.Text(Raw(line, "op")).Trim().ToLowerInvariant();
            if (op.Length == 0)
            {
                return "update";
            }
            if (op != "add" && op != "update" && op != "delete")
            {
                throw BridgeException.BadField("lines.op", "op 只能是 add、update 或 delete");
            }
            return op;
        }

        // 不能改数量、删行的来源和拒绝原因；null 为不限。实测：参照不良品处理单的产成品入库 U8 拒绝改数量（入库数量合计必须等于
        // 降级后数量）；参照限额领料单的材料出库单 U8 接受，但不回写限额领料单的累计已出库数量。
        internal static string QtyLockOf(string source)
        {
            if (source == RejSrc.Product.Title || source == RejSrc.Incoming.Title)
            {
                return "参照不良品处理单的入库单不能改数量";
            }
            return source == StockLimit.Source
                ? "参照限额领料单的材料出库单不能改数量、删行。请删除后重新生成，或审核后用负数数量生成一轮退料" : null;
        }

        static void RefuseLocked(EditReq req)
        {
            if (req.QtyLock != null)
            {
                throw BridgeException.BadField("lines.iquantity", req.QtyLock);
            }
        }

        // 数量锁定的单据：请求的数量（正数）与行上现值相同时去掉该字段，不同时原样返回，由 RefuseLocked 拒绝。
        internal static Dictionary<string, object> DropSameQty(VoucherKind kind, string now, Dictionary<string, object> fields)
        {
            decimal have;
            if (!Sent(fields, "iquantity") || !StockUnits.Dec(now, out have)
                || !StockUnits.QtySame(EditQty(kind, Values.Text(Raw(fields, "iquantity"))), Math.Abs(have)))
            {
                return fields;
            }
            Dictionary<string, object> rest = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> kv in fields)
            {
                if (!Same(kv.Key, "iquantity"))
                {
                    rest[kv.Key] = kv.Value;
                }
            }
            return rest;
        }

        static void UpdateLine(LineRun run, object row, Dictionary<string, object> fields)
        {
            if (fields.Count == 0)
            {
                return;
            }
            CheckNames(run.Req.Kind, fields, false);
            if (StockDom.PurType(run.Req.Kind))
            {
                StockPurIn.CheckPrices(fields);
            }
            decimal next = 0m;
            bool qty = Sent(fields, "iquantity");
            if (qty)
            {
                next = NewQty(run.Req, row, fields);
                fields = WithQty(fields, next);
            }
            Dictionary<string, string> before = qty ? StockUnits.Before(row) : null;
            StockDom.SetCell(run.Dom, row, "editprop", "M", run.Schema);
            Dictionary<string, string> project = run.Project.Resolve(fields, row, run.At);
            WriteFields(run.Req.Kind, run.Dom, row, false, fields, run.Schema);
            StockProject.Put(run.Dom, row, project, run.Schema);
            if (qty)
            {
                run.Plan[RowKey(row)] = next;
                Reprice(run, row, fields, before);
                return;
            }
            if (StockDom.PurType(run.Req.Kind) && StockDom.PurRepriced(fields))
            {
                StockDom.PurTouch(run.Conn, run.Dom, row, fields, run.Schema);
            }
        }

        static Dictionary<string, object> WithQty(Dictionary<string, object> fields, decimal qty)
        {
            Dictionary<string, object> all = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> kv in fields)
            {
                all[kv.Key] = Same(kv.Key, "iquantity") ? qty : kv.Value;
            }
            return all;
        }

        // 请求的数量必须大于 0；原数量为负的行（红字）写成负数，请求按绝对值。可以增加数量：有来源剩余上限的类型按剩余核对，材料出库的超领由 U8 判断。
        // 不良品处理单来源的入库单不能改数量。
        static decimal NewQty(EditReq req, object row, Dictionary<string, object> fields)
        {
            RefuseLocked(req);
            decimal next = EditQty(req.Kind, Values.Text(Raw(fields, "iquantity")));
            decimal prev;
            if (!StockUnits.Dec(DomRows.Get(row, "iQuantity"), out prev))
            {
                throw new BridgeException(409, "state_mismatch", "明细行数量无法读取");
            }
            return prev < 0m ? -next : next;
        }

        // 请求的数量：取整到 6 位小数；材料出库、产成品入库另核对上限。
        internal static decimal EditQty(VoucherKind kind, string text)
        {
            decimal qty;
            if (!StockUnits.Dec(text, out qty) || qty <= 0m)
            {
                throw BridgeException.BadField("lines.iquantity", "数量必须大于 0");
            }
            MfgReq.RequireEditQty(kind, qty, "lines.iquantity");
            qty = StockUnits.AskQty(qty);
            if (qty <= 0m)
            {
                throw BridgeException.BadField("lines.iquantity", "数量必须大于 0");
            }
            return qty;
        }

        // 数量变了：辅数量重算（浮动换算按 before 的原数量与原件数折算，其余按换算率）；采购入库按行上单价口径重算税价（StockDom.PurTouch），
        // 其他库存单据有单位成本就 iPrice = round(数量 × iUnitCost, 2)（同 08/09 修改）。
        static void Reprice(LineRun run, object row, Dictionary<string, object> fields, Dictionary<string, string> before)
        {
            StockUnits.UnitJob job = new StockUnits.UnitJob();
            job.QtyName = "iQuantity";
            job.NumName = "iNum";
            job.Force = true;
            job.Schema = run.Schema;
            job.Before = before;
            StockUnits.ApplyDom(run.Conn, run.Dom, row, job);
            if (StockDom.PurType(run.Req.Kind))
            {
                StockDom.PurTouch(run.Conn, run.Dom, row, fields, run.Schema);
                return;
            }
            StockUnits.FixPriceSent(run.Dom, row, false, false, true, run.Schema);
        }

        static void WriteFields(VoucherKind kind, object dom, object row, bool head, Dictionary<string, object> fields, List<string> schema)
        {
            if (fields == null)
            {
                return;
            }
            CheckNames(kind, fields, head);
            foreach (KeyValuePair<string, object> kv in fields)
            {
                string name = Canonical(schema, kv.Key);
                if (name == null)
                {
                    throw BridgeException.BadField(FieldPath.Join(FieldPath.Side(head), kv.Key), "未知字段 " + kv.Key);
                }
                string text = CellOf(kv.Key, kv.Value, FieldPath.Side(head));
                if (!StockProject.IsKey(kv.Key))
                {
                    StockDom.SetCell(dom, row, name, text, schema);
                }
            }
        }

        static void CheckNames(VoucherKind kind, Dictionary<string, object> fields, bool head)
        {
            foreach (KeyValuePair<string, object> kv in fields)
            {
                if (!SrcField(kind, head, kv.Key))
                {
                    throw BridgeException.BadField(FieldPath.Join(FieldPath.Side(head), kv.Key), "不能修改字段 " + kv.Key)
                        .WithHint(FieldPath.WritableHint);
                }
            }
        }

        // null 清空文本字段（写空串），数量 null 400；字符串原样，数字按不变区域格式；布尔等其他类型 400。
        static string CellOf(string key, object value, string at)
        {
            if (value == null || value is DBNull)
            {
                if (Same(key, "iquantity"))
                {
                    throw BridgeException.BadField(FieldPath.Join(at, key), "字段 " + key + " 不能为 null");
                }
                return "";
            }
            string text = value as string;
            if (text != null)
            {
                return text;
            }
            if (value is bool || !(value is IConvertible))
            {
                throw BridgeException.BadField(FieldPath.Join(at, key), "字段 " + key + " 只能是字符串或数字");
            }
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        static string Canonical(List<string> schema, string key)
        {
            for (int i = 0; schema != null && i < schema.Count; i++)
            {
                if (string.Equals(schema[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    return schema[i];
                }
            }
            return null;
        }

        static object Find(List<object> rows, int id)
        {
            if (id <= 0)
            {
                return null;
            }
            string want = id.ToString(CultureInfo.InvariantCulture);
            for (int i = 0; i < rows.Count; i++)
            {
                if (RowKey(rows[i]) == want)
                {
                    return rows[i];
                }
            }
            return null;
        }

        // 行主键统一成整数文本，与回写核对读出的 AutoID 对齐；读不出为空串。
        static string RowKey(object row)
        {
            int id = DomRows.IntOf(row, LineCol);
            return id == 0 ? "" : id.ToString(CultureInfo.InvariantCulture);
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

        static object Raw(Dictionary<string, object> map, string name)
        {
            foreach (KeyValuePair<string, object> kv in map)
            {
                if (Same(kv.Key, name))
                {
                    return kv.Value;
                }
            }
            return null;
        }

        static bool Sent(Dictionary<string, object> map, string name)
        {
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

        static void Release(List<object> nodes)
        {
            for (int i = 0; nodes != null && i < nodes.Count; i++)
            {
                ComUtil.ReleaseOne(nodes[i]);
            }
        }

        sealed class LineRun
        {
            public WorkContext Ctx;
            public object Conn;
            public StockProject Project;
            // 当前行的字段前缀 lines.<i>。
            public string At;
            public EditReq Req;
            public object Head;
            public object HeadRow;
            public object Dom;
            public List<string> Schema;
            public Dictionary<string, decimal> Plan;
            public List<SrcNewLine> Adds;
            public int NextRow;
            public StockPosPlan Positions;
            // 当前行的 positions 和它的字段路径。
            public StockPosRec[] Bins;
            public string BinsAt;
        }
    }
}
