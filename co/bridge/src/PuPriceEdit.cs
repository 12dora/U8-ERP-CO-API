using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 供应商存货调价单新增、修改：VoucherSave（新增 2、修改 1），保存前同客户端先查价格是否已存在。
    internal static class PuPriceEdit
    {
        // 空白 DOM：GetVoucherData 的条件，恒假。
        const string BlankWhere = " 1=2 ";

        public static ApiResult Create(WorkContext ctx, VoucherKind kind, Dictionary<string, object> head, object[] lines)
        {
            Dictionary<string, string> headFields = PuPriceReq.Head(head);
            List<Dictionary<string, string>> body = PuPriceReq.CreateLines(lines);
            // 表头的审批流标志由桥写 0，账套启用了审批流时新增会绕过审批，所以拒绝。
            WorkflowGate.RefuseReleased(ctx.Conn, kind.HeadTable, true);
            // 所指价格行在打开组件之前读，不存在 409。
            string date = PuAppFields.Has(headFields, "ddate") ? headFields["ddate"].Trim() : PuApp.LoginDate(ctx);
            PriceJob job = new PriceJob(ctx, date);
            List<PriceStart> starts = new List<PriceStart>();
            for (int i = 0; i < body.Count; i++)
            {
                starts.Add(job.StartAt(i, body[i]));
            }
            HeadFromPrices(headFields, starts);
            job.Rule.TaxIncluded = PuCalc.Tax(headFields["btaxcost"]);
            SavedAsk ask = null;
            PuPrice.Run(ctx, false, "VoucherSave", delegate(object co, object[] doms)
            {
                Blank(ctx, co, doms);
                FillHead(ctx, kind, doms[0], headFields, date);
                List<string> schema = DomRows.Schema(doms[1]);
                for (int i = 0; i < body.Count; i++)
                {
                    AddLine(job, doms[1], schema, starts[i], body[i], i + 1);
                }
                PuPrice.Exists(ctx, co, doms);
                int before = SavedVoucher.MaxBefore(ctx.Conn, kind.Name);
                PuApp.Allocate(co, doms, PuPrice.Card, ctx.Item);
                object slot = Save(co, doms, (short)2, "");
                ask = SavedVoucher.Ask(kind.Name, slot, doms[0], kind.IdColumn, before);
                ask.Id = SavedVoucher.Settle(ctx.Conn, ctx.Item, ask);
                DocMark.Created(ctx.Conn, kind, ask.Id, ask.SavedCode);
                return "";
            });
            return PuPrice.AfterCommit(ctx, ask.Id, delegate { return EditMsg.Saved(ctx, kind, ask.Id, null, 0); });
        }

        public static ApiResult Update(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines)
        {
            Dictionary<string, string> headFields = PuPriceReq.Head(head);
            List<PuOp> ops = PuPriceReq.Ops(lines);
            if (headFields.Count == 0 && ops.Count == 0)
            {
                throw BridgeException.BadField("lines", "没有要修改的内容");
            }
            PuPrice.Gate(ctx.Conn, kind, id, "update");
            PuPrice.Run(ctx, false, "VoucherSave", delegate(object co, object[] doms)
            {
                PuPrice.Reload(ctx, kind, id, "update", doms);
                TouchHead(ctx, doms[0], headFields);
                List<object> gone = ApplyLines(ctx, doms, ops);
                PuPrice.Exists(ctx, co, doms);
                PutBack(doms[1], gone);
                Save(co, doms, (short)1, id.ToString(CultureInfo.InvariantCulture));
                DocMark.Touched(kind, id);
                return "";
            });
            return PuPrice.AfterCommit(ctx, id, delegate { return EditMsg.Saved(ctx, kind, id, null, 0); });
        }

        static void Blank(WorkContext ctx, object co, object[] doms)
        {
            doms[0] = Rows.NewDom();
            doms[1] = Rows.NewDom();
            object[] args = new object[] { doms[0], doms[1], BlankWhere };
            string text = Values.Text(ComUtil.CallRef(co, "GetVoucherData", args, new int[] { 0, 1 })).Trim();
            CoRows.Swap(doms, 0, args[0]);
            CoRows.Swap(doms, 1, args[1]);
            CoRows.Note(ctx.Item, "GetVoucherData " + (text.Length == 0 ? "ok" : text));
            if (DomRows.Schema(doms[0]).Count == 0 || DomRows.Schema(doms[1]).Count == 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 没有返回单据模板");
            }
        }

        // VoucherSave(头, 体, 状态, curId) 引用 {3}。返回非空串是 U8 的拒绝原文。
        static object Save(object co, object[] doms, short mode, string id)
        {
            object[] args = new object[] { doms[0], doms[1], mode, id };
            string text = Values.Text(ComUtil.CallRef(co, "VoucherSave", args, new int[] { 3 })).Trim();
            if (text.Length > 0)
            {
                throw new BridgeException(409, "u8_rejected", text);
            }
            return args[3];
        }

        // 审核时 U8 把表头的供应类型、价格标识写进价格行：没给时取第一条所指价格行的值，没有所指价格行取 U8 价格表的缺省 1、1。
        internal static void HeadFromPrices(Dictionary<string, string> head, List<PriceStart> starts)
        {
            string supply = "1";
            string taxed = "1";
            for (int i = starts.Count - 1; i >= 0; i--)
            {
                if (starts[i].FromPrice)
                {
                    supply = starts[i].Supply;
                    taxed = starts[i].Taxed;
                }
            }
            if (!PuAppFields.Has(head, "isupplytype"))
            {
                head["isupplytype"] = supply;
            }
            if (!PuAppFields.Has(head, "btaxcost"))
            {
                head["btaxcost"] = taxed;
            }
        }

        static void FillHead(WorkContext ctx, VoucherKind kind, object dom, Dictionary<string, string> fields, string date)
        {
            object row = DomRows.AddRow(dom);
            List<string> schema = DomRows.Schema(dom);
            PuApp.Caller(dom, row, schema, fields, "head");
            PuApp.Soft(dom, row, schema, "ddate", date);
            PuApp.Soft(dom, row, schema, "id", "");
            PuApp.Soft(dom, row, schema, "ivtid", MetaFieldsVt.Stamp(ctx.Conn, kind));
            PuApp.Soft(dom, row, schema, "cmaker", PuApp.Maker(ctx));
            PuApp.Soft(dom, row, schema, "iverifystate", "0");
            PuApp.Soft(dom, row, schema, "iswfcontrolled", "0");
            DomRows.Set(dom, row, "editprop", "A", schema);
        }

        static void TouchHead(WorkContext ctx, object dom, Dictionary<string, string> fields)
        {
            object row = DomRows.RowsOf(dom)[0];
            List<string> schema = DomRows.Schema(dom);
            PuApp.Caller(dom, row, schema, fields, "head");
            PuApp.Soft(dom, row, schema, "creviser", PuApp.Maker(ctx));
            PuApp.Soft(dom, row, schema, "cmodifydate", PuApp.LoginDate(ctx));
            PuApp.Soft(dom, row, schema, "cmodifytime", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            DomRows.Set(dom, row, "editprop", "M", schema);
        }

        static void AddLine(PriceJob job, object body, List<string> schema, PriceStart start, Dictionary<string, string> fields, int no)
        {
            object row = DomRows.AddRow(body);
            job.Inventory = PuAppFields.Has(fields, "cinvcode") ? fields["cinvcode"] : PuAppFields.Get(start.Row, "cinvcode");
            PuApp.Caller(body, row, schema, PuPriceRow.Filled(PuPriceRow.Merge(start.Row, fields, job.Rule, true)), "lines");
            PuApp.Soft(body, row, schema, "ivouchrowno", no.ToString(CultureInfo.InvariantCulture));
            DomRows.Set(body, row, "editprop", "A", schema);
        }

        // 返回要删除的行：先从 DOM 取下，价格检查不看它们，保存前再放回（PutBack）。
        static List<object> ApplyLines(WorkContext ctx, object[] doms, List<PuOp> ops)
        {
            object body = doms[1];
            List<object> rows = DomRows.RowsOf(body) ?? new List<object>();
            PuApp.CheckOps(rows, ops);
            object head = DomRows.RowsOf(doms[0])[0];
            string date = DomRows.Get(head, "ddate").Trim();
            PriceJob job = new PriceJob(ctx, date.Length > 10 ? date.Substring(0, 10) : date);
            job.Rule.TaxIncluded = PuCalc.Tax(DomRows.Get(head, "btaxcost").Trim());
            List<string> schema = DomRows.Schema(body);
            List<object> gone = new List<object>();
            int no = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                no = Math.Max(no, CoRows.AsId(DomRows.Get(rows[i], "ivouchrowno")));
                PuOp hit = PuApp.FindOp(ops, PuApp.LineId(rows[i]));
                if (hit != null && hit.Op == "delete")
                {
                    DomRows.RemoveRow(rows[i]);
                    gone.Add(rows[i]);
                }
                else if (hit != null)
                {
                    Change(job, body, schema, rows[i], hit.Fields);
                }
            }
            for (int i = 0; i < ops.Count; i++)
            {
                if (ops[i].Op == "add")
                {
                    AddLine(job, body, schema, job.StartAt(i, ops[i].Fields), ops[i].Fields, ++no);
                }
            }
            return gone;
        }

        static void Change(PriceJob job, object body, List<string> schema, object row, Dictionary<string, string> fields)
        {
            if (DomRows.Get(row, "operationtype").Trim() == PuPriceReq.OpDelete)
            {
                PuPriceReq.RequireNotesOnly(fields);
            }
            PuPriceSql.RequireRefs(job.Ctx.Conn, fields);
            Dictionary<string, string> start = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            start["iunitprice"] = DomRows.Get(row, "iunitprice");
            start["itaxunitprice"] = DomRows.Get(row, "itaxunitprice");
            start["itaxrate"] = DomRows.Get(row, "itaxrate");
            job.Inventory = fields.ContainsKey("cinvcode") ? fields["cinvcode"] : DomRows.Get(row, "cinvcode");
            PuApp.Caller(body, row, schema, PuPriceRow.Merge(start, fields, job.Rule, false), "lines");
            DomRows.Set(body, row, "editprop", "M", schema);
        }

        static void PutBack(object body, List<object> gone)
        {
            List<string> schema = DomRows.Schema(body);
            for (int i = 0; i < gone.Count; i++)
            {
                object row = DomRows.AddRow(body);
                DomRows.CopyAttrs(gone[i], row);
                DomRows.Set(body, row, "editprop", "D", schema);
            }
        }
    }

    // 一行的起点：所指价格行的值，或新增价格的缺省值。
    internal sealed class PriceStart
    {
        public Dictionary<string, string> Row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public bool FromPrice;
        public string Supply = "";
        public string Taxed = "";
    }

    // 一次新增或修改共用的取值规则。
    internal sealed class PriceJob
    {
        public readonly WorkContext Ctx;
        public readonly PriceRule Rule = new PriceRule();
        readonly bool _endOld;
        readonly string _date;
        // 当前行的存货，税率没给时取它的档案税率。
        public string Inventory = "";

        public PriceJob(WorkContext ctx, string date)
        {
            Ctx = ctx;
            _date = date;
            Rule.Calc = new CurrencyCalc(1m, ctx.PriceDigits);
            Rule.TaxRate = InventoryRate;
            _endOld = AccOption.Bool(ctx.Conn, "PU", "bNewPriceJustAutoEndPriceList", false);
        }

        // 第 index 行的起点；变价、删除行读所指价格行，不存在 409。
        public PriceStart StartAt(int index, Dictionary<string, string> fields)
        {
            try
            {
                PuPriceSql.RequireRefs(Ctx.Conn, fields);
                return Start(fields);
            }
            catch (BridgeException ex)
            {
                throw FieldPath.Index(ex, "lines", index);
            }
        }

        PriceStart Start(Dictionary<string, string> fields)
        {
            PriceStart start = new PriceStart();
            if (fields["operationtype"] == PuPriceReq.OpAdd)
            {
                start.Row = PuPriceRow.Defaults(_date, Ctx.HomeCurrency, _endOld);
                return start;
            }
            Dictionary<string, object> price = PuPriceSql.PriceRow(Ctx.Conn, fields["ipriceid"]);
            start.Row = PuPriceRow.FromPrice(price);
            start.FromPrice = true;
            start.Supply = CoRows.Col(price, "isupplytype");
            start.Taxed = CoRows.Col(price, "btaxcost");
            return start;
        }

        // 存货档案的采购税率，没有时取账套采购缺省税率（同请购单）。
        string InventoryRate()
        {
            return PuAppCalc.DefaultRate(Ctx, Inventory);
        }
    }
}
