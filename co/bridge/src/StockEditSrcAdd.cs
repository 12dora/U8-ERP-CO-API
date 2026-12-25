using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 有来源的库存单据修改时新增参照来源的行（op=add）的唯一入口。能新增的（类型, 来源）、每种来源的读取和写行在规则表 AddRules；
    // 字段名单、数量、货位、克隆空行、备注和自定义项、辅计量是公共步骤。来源的剩余数量和回写由 StockEditSrcCheck 核对。
    // 行必填 source_line_id 和 iquantity（请求里大于 0，红字单据写成负数）。
    internal static partial class StockEditSrc
    {
        delegate void AddSourced(LineRun run, List<object> rows, Dictionary<string, object> line, decimal qty);

        sealed class SrcAddRule
        {
            public string Kind;
            public string Source;
            public AddSourced Add;
            // 行另收 source_id：来源行主键不能唯一确定来源单据时用。
            public bool SourceId;
        }

        static readonly SrcAddRule[] AddRules = new SrcAddRule[]
        {
            AddRule("purchase_in", "采购订单", AddFromPo, false),
            AddRule("purchase_in", "采购到货单", AddFromArr, false),
            AddRule("purchase_in", RedArrival, AddFromRet, false),
            AddRule("product_in", "生产订单", AddFromMfg, false),
            AddRule("product_in", "产品检验单", AddFromMfg, true),
            AddRule("material_out", "生产订单", AddFromMfg, false)
        };

        static SrcAddRule AddRule(string kind, string source, AddSourced add, bool sourceId)
        {
            SrcAddRule rule = new SrcAddRule();
            rule.Kind = kind;
            rule.Source = source;
            rule.Add = add;
            rule.SourceId = sourceId;
            return rule;
        }

        static SrcAddRule RuleOf(string kind, string source)
        {
            return Array.Find(AddRules, delegate(SrcAddRule rule) { return rule.Kind == kind && rule.Source == source; });
        }

        internal static bool CanAdd(string kind, string source)
        {
            return RuleOf(kind, source) != null;
        }

        static void AddSourcedLine(LineRun run, List<object> rows, Dictionary<string, object> line, HashSet<string> seenAdd)
        {
            SrcAddRule rule = RuleOf(run.Req.Kind.Name, run.Req.Source);
            if (rule == null)
            {
                throw BridgeException.BadField("lines.op", "该单据类型修改不能新增行");
            }
            if (rows.Count == 0)
            {
                throw new BridgeException(400, "bad_request", "没有可复制的明细行");
            }
            CheckAddKeys(run.Req.Kind, line, rule.SourceId);
            int lineId = SourceLineOf(line);
            if (!seenAdd.Add((rule.SourceId ? MfgGen.CheckOf(line, lineId) : 0) + ":" + lineId))
            {
                throw BridgeException.BadField("lines.source_line_id", "来源明细重复");
            }
            decimal qty;
            if (!StockUnits.Dec(Values.Text(Raw(line, "iquantity")).Trim(), out qty) || qty <= 0m)
            {
                throw BridgeException.BadField("lines.iquantity", "数量必须大于 0");
            }
            StockUnits.RequireSix(qty, "lines.iquantity", "iquantity");
            MfgReq.RequireEditQty(run.Req.Kind, qty, "lines.iquantity");
            string wh = DomRows.Get(run.HeadRow, "cWhCode").Trim();
            bool pos = wh.Length > 0 && StockPurInPos.WhPos(run.Conn, wh);
            StockPurInPos.CheckLine(run.Conn, wh, pos, line, true);
            rule.Add(run, rows, line, qty);
        }

        static int SourceLineOf(Dictionary<string, object> line)
        {
            int id = CoRows.AsId(Raw(line, "source_line_id"));
            if (id <= 0)
            {
                throw BridgeException.BadField("lines.source_line_id", "新增行必须指定 source_line_id");
            }
            return id;
        }

        internal static void CheckAddKeys(VoucherKind kind, Dictionary<string, object> line, bool sourceId)
        {
            foreach (KeyValuePair<string, object> kv in line)
            {
                string low = kv.Key == null ? "" : kv.Key.Trim().ToLowerInvariant();
                if (low == "op" || low == "source_line_id" || low == "cbatch" || low == "cposition"
                    || (sourceId && low == "source_id") || AddShelfKey(kind, low) || SrcField(kind, false, low))
                {
                    continue;
                }
                throw BridgeException.BadField(FieldPath.Join("lines", kv.Key), "不能设置字段 " + kv.Key)
                    .WithHint(FieldPath.WritableHint);
            }
        }

        static void StampExtras(LineRun run, object row, Dictionary<string, object> line, string fallbackBatch)
        {
            string batch = CoRows.Col(line, "cbatch");
            SetNonEmpty(run.Dom, row, "cBatch", batch.Length > 0 ? batch : fallbackBatch, run.Schema);
            SetNonEmpty(run.Dom, row, "cPosition", CoRows.Col(line, "cposition"), run.Schema);
            SetNonEmpty(run.Dom, row, "cbMemo", CoRows.Col(line, "cbmemo"), run.Schema);
            StockProject.Put(run.Dom, row, run.Project.Resolve(line, row, run.At), run.Schema);
            for (int n = 22; n <= 37; n++)
            {
                string key = "cdefine" + n.ToString(CultureInfo.InvariantCulture);
                if (Sent(line, key))
                {
                    StockDom.SetCell(run.Dom, row, Canonical(run.Schema, key) ?? key, CellOf(key, Raw(line, key), "lines"), run.Schema);
                }
            }
        }

        // 辅计量单位和换算率取来源行的（同生单）。
        static void FinishAdd(LineRun run, object row, Dictionary<string, object> src)
        {
            StockUnits.ApplySource(run.Conn, run.Dom, row, src, run.Schema);
            run.Req.PosEdit.Add(run.Dom, row, run.Schema, run.Bins, run.BinsAt);
        }

        static object CloneAddRow(LineRun run, object seed)
        {
            object parent = null;
            object copy = null;
            try
            {
                parent = ComUtil.Get(seed, "parentNode");
                if (parent == null || parent is DBNull)
                {
                    throw new BridgeException(500, "internal", "模板没有行");
                }
                copy = ComUtil.Call(seed, "cloneNode", new object[] { true });
                if (copy == null || copy is DBNull)
                {
                    throw new BridgeException(500, "internal", "模板没有行");
                }
                ComUtil.Call(parent, "appendChild", new object[] { copy });
            }
            finally
            {
                ComUtil.Final(copy);
                ComUtil.ReleaseOne(parent);
            }
            List<object> all = DomRows.RowsOf(run.Dom);
            if (all.Count == 0)
            {
                throw new BridgeException(500, "internal", "模板没有行");
            }
            object added = all[all.Count - 1];
            all[all.Count - 1] = null;
            Release(all);
            StripAddedRow(added);
            run.NextRow = run.NextRow + 1;
            StockDom.SetCell(run.Dom, added, "id", run.Req.Id.ToString(CultureInfo.InvariantCulture), run.Schema);
            StockDom.SetCell(run.Dom, added, "autoid", "", run.Schema);
            StockDom.SetCell(run.Dom, added, "bcosting", "1", run.Schema);
            StockDom.SetCell(run.Dom, added, "irowno", run.NextRow.ToString(CultureInfo.InvariantCulture), run.Schema);
            StockDom.SetCell(run.Dom, added, "editprop", "A", run.Schema);
            return added;
        }

        static void StripAddedRow(object row)
        {
            object attrs = null;
            try
            {
                attrs = ComUtil.Get(row, "attributes");
                if (attrs == null)
                {
                    return;
                }
                int n = Convert.ToInt32(ComUtil.Get(attrs, "length"));
                List<string> drop = new List<string>();
                for (int i = 0; i < n; i++)
                {
                    object attr = ComUtil.Call(attrs, "item", new object[] { i });
                    try
                    {
                        drop.Add(Values.Text(ComUtil.Get(attr, "nodeName")));
                    }
                    finally
                    {
                        ComUtil.ReleaseOne(attr);
                    }
                }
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

        static void SetNonEmpty(object dom, object row, string name, string value, List<string> schema)
        {
            if (value != null && value.Length > 0)
            {
                StockDom.SetCell(dom, row, name, value, schema);
            }
        }
    }
}
