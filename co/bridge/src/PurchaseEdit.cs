using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    internal static partial class PurchaseEdit
    {
        const string HeadBlank = "select '' as editprop, zpurpoheader.* from zpurpoheader where 1=2";
        const string BodyBlank = "select '' as editprop, zpurpotail.* from zPurpotail zpurpotail where 1=2";

        public static ApiResult Create(WorkContext ctx, VoucherKind kind, Dictionary<string, object> head, object[] lines)
        {
            if (kind == null || kind.Name != "purchase_order")
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持新增");
            }
            Dictionary<string, string> headFields = PuFields.Head(head);
            List<Dictionary<string, string>> body = PuFields.CreateLines(lines);
            PuFields.RequireCreate(headFields, body);
            object info = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                ctx.PuInitType = PuFields.Get(headFields, "cptcode").Trim();
                PuSession.Open(ctx, 1, false, out info, out co);
                BlankDoms(ctx, co, doms, headFields, body);
                SavedAsk saved = CreateTran(ctx, kind, co, doms);
                return AfterSaved(ctx, kind, saved.Id, saved.SavedCode, null, 0);
            }
            finally
            {
                Release(info, co, doms);
            }
        }

        // 新单的空白 DOM：表头、表体各行按字段填好并算价税（新增、参照请购单生成共用）。
        static void BlankDoms(WorkContext ctx, object co, object[] doms, Dictionary<string, string> head,
            List<Dictionary<string, string>> body)
        {
            doms[0] = DomRows.Blank(ctx.Conn, HeadBlank);
            doms[1] = DomRows.Blank(ctx.Conn, BodyBlank);
            RequireSchema(doms);
            object headRow = EnsureRow(doms[0]);
            FillHead(ctx, doms[0], headRow, head, TemplateId(co, ctx.Conn, ctx.Item));
            FillNewLines(doms[1], body, DraftOf(head, ctx));
        }

        public static ApiResult Update(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines)
        {
            return Edit(ctx, kind, id, head, lines, null);
        }

        // 已审核采购订单变更（VoucherChange）：同一管线；闸门要求已审核（GateChange）、m_bAlterPO、表头写变更人，
        // 数量下限由桥核对（PurchaseChange.cs，U8 不查）。
        public static ApiResult Change(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines,
            ChangeAsk ask)
        {
            if (ask == null)
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持变更");
            }
            return Edit(ctx, kind, id, head, lines, ask);
        }

        static ApiResult Edit(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines,
            ChangeAsk change)
        {
            if (kind == null || kind.Name != "purchase_order")
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持修改");
            }
            head = head ?? new Dictionary<string, object>();
            lines = lines ?? new object[0];
            if (head.Count == 0 && lines.Length == 0)
            {
                throw new BridgeException(400, "bad_request", "没有要修改的内容");
            }
            Dictionary<string, string> headFields = PuFields.Head(head);
            PuFields.CheckHead(headFields);
            DropBlankCodes(lines);
            List<PuOp> ops = PuFields.Ops(lines);
            if (change != null)
            {
                GateChange(ctx, kind, id, lines, PuFields.Contains(headFields, "nflat"));
            }
            else
            {
                GateMutable(ctx, kind, id);
            }
            // 预演：改行会改变所参照请购单的累计订货数量，登记请购单。
            DocMark.Upstream(ctx.Conn, kind, id);
            object info = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                PuSession.UseStored(ctx, kind, id);
                PuSession.Open(ctx, 1, false, out info, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                PurchaseCo.ReadPu(co, doms, id, ctx.Item);
                CoRows.RequireHead(doms[0], kind.IdColumn, id);
                ApplyUpdate(ctx, doms, id, headFields, ops);
                SaveEdit(ctx, co, doms, id, ops, change);
                return AfterSaved(ctx, kind, id, doms[0]);
            }
            finally
            {
                Release(info, co, doms);
            }
        }

        public static ApiResult Delete(WorkContext ctx, VoucherKind kind, int id)
        {
            if (kind == null || (kind.Name != "purchase_order" && kind.Name != "arrival"))
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持删除");
            }
            if (kind.Name == "arrival")
            {
                GateArrival(ctx, kind, id);
            }
            else
            {
                GateMutable(ctx, kind, id);
            }
            // 预演：删除回退上游的累计数量（到货单退采购订单，采购订单退请购单），登记上游单据。
            DocMark.Upstream(ctx.Conn, kind, id);
            object info = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                PuSession.UseStored(ctx, kind, id);
                PuSession.Open(ctx, Vt(kind.Name), false, out info, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                PurchaseCo.ReadPu(co, doms, id, ctx.Item);
                CoRows.RequireHead(doms[0], kind.IdColumn, id);
                DeleteTran(ctx, co, doms, kind.Name == "arrival" ? PuArr.DeletedCheck(ctx, kind, id) : null);
                return Gone(ctx, kind, id);
            }
            finally
            {
                Release(info, co, doms);
            }
        }

        static void FillHead(WorkContext ctx, object dom, object row, Dictionary<string, string> fields, string vtid)
        {
            foreach (KeyValuePair<string, string> pair in fields)
            {
                if (!string.Equals(pair.Key, "darrivedate", StringComparison.OrdinalIgnoreCase))
                {
                    DomRows.Set(dom, row, pair.Key, pair.Value);
                }
            }
            // 采购类型缺省取默认采购类型，没有就不写、交给 U8；币种缺省本位币（汇率 1）。业务类型「普通采购」是 U8 固定值。
            string pt = ctx.DefaultPurchaseType;
            if (pt.Length > 0)
            {
                PutMissing(dom, row, fields, "cptcode", pt);
            }
            PutMissing(dom, row, fields, "cbustype", "普通采购");
            if (!PuFields.Has(fields, "cexch_name"))
            {
                DomRows.Set(dom, row, "cexch_name", ctx.HomeCurrency);
            }
            PutMissing(dom, row, fields, "nflat", "1");
            PutMissing(dom, row, fields, "itaxrate", ctx.PurchaseTaxRate);
            PutMissing(dom, row, fields, "dpodate", LoginDate(ctx));
            DomRows.Set(dom, row, "editprop", "A");
            DomRows.Set(dom, row, "cstate", "0");
            DomRows.Set(dom, row, "idiscounttaxtype", "0");
            DomRows.Set(dom, row, "ivtid", vtid);
            DomRows.Set(dom, row, "cmaker", Maker(ctx));
        }

        static void PutMissing(object dom, object row, Dictionary<string, string> fields, string key, string value)
        {
            if (PuFields.Has(fields, key))
            {
                return;
            }
            DomRows.Set(dom, row, key, value);
        }

        static void ApplyHead(object dom, object row, Dictionary<string, string> fields)
        {
            foreach (KeyValuePair<string, string> pair in fields)
            {
                if (!string.Equals(pair.Key, "darrivedate", StringComparison.OrdinalIgnoreCase))
                {
                    DomRows.Set(dom, row, pair.Key, pair.Value);
                }
            }
        }

        static void StampEdit(WorkContext ctx, object dom, object row)
        {
            List<string> schema = DomRows.Schema(dom);
            DomRows.Set(dom, row, "editprop", "M", schema);
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            StampNamed(dom, row, schema, "creviser", Maker(ctx));
            StampNamed(dom, row, schema, "cmodifydate", LoginDate(ctx));
            StampNamed(dom, row, schema, "cmodifytime", now);
        }

        static void StampNamed(object dom, object row, List<string> schema, string name, string value)
        {
            if (!InSchema(schema, name))
            {
                return;
            }
            DomRows.Set(dom, row, name, value, schema);
        }

        static bool InSchema(List<string> schema, string name)
        {
            if (schema == null || name == null)
            {
                return false;
            }
            for (int i = 0; i < schema.Count; i++)
            {
                if (string.Equals(schema[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        static PuDraft DraftOf(Dictionary<string, string> fields, WorkContext ctx)
        {
            string date = Pick(fields, "dpodate", LoginDate(ctx));
            PuDraft draft = new PuDraft();
            draft.Conn = ctx.Conn;
            draft.Tax = Pick(fields, "itaxrate", ctx.PurchaseTaxRate);
            draft.InvTax = !PuFields.Has(fields, "itaxrate");
            draft.Arrive = Pick(fields, "darrivedate", date);
            draft.Fx = CurrencyCalc.Of(ctx.Conn, Pick(fields, "cexch_name", ctx.HomeCurrency),
                PuCalc.Need(Pick(fields, "nflat", "1"), "汇率不正确"));
            return draft;
        }

        static string TaxOf(WorkContext ctx, object headRow, Dictionary<string, string> fields)
        {
            if (PuFields.Has(fields, "itaxrate"))
            {
                return fields["itaxrate"];
            }
            string tax = Clean(DomRows.Get(headRow, "itaxrate"));
            if (tax.Length == 0)
            {
                return ctx.PurchaseTaxRate;
            }
            return tax;
        }

        static string ArriveOf(object headRow, Dictionary<string, string> fields)
        {
            if (PuFields.Has(fields, "darrivedate"))
            {
                return fields["darrivedate"];
            }
            return Clean(DomRows.Get(headRow, "dpodate"));
        }

        static CurrencyCalc FxOf(object conn, object headRow, Dictionary<string, string> fields)
        {
            string text = PuFields.Has(fields, "nflat") ? fields["nflat"] : Clean(DomRows.Get(headRow, "nflat"));
            if (text == null || text.Trim().Length == 0)
            {
                text = "1";
            }
            string currency = PuFields.Has(fields, "cexch_name") ? fields["cexch_name"] : Clean(DomRows.Get(headRow, "cexch_name"));
            return CurrencyCalc.Of(conn, currency, PuCalc.Need(text, "汇率不正确"));
        }

        static void GateMutable(WorkContext ctx, VoucherKind kind, int id)
        {
            Dictionary<string, object> row = CoRows.HeadRow(ctx.Conn, kind, id);
            if (row == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            PurchaseCo.RefuseFlow(ctx.Conn, kind, row);
            VoucherLockGate.Refuse(ctx.Conn, kind.Name, id, ctx.OperatorName);
            if (Closed(ctx.Conn, kind, id, row))
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            if (CoRows.Col(row, "verifier").Length > 0 || CoRows.Col(row, "cstate") != "0")
            {
                throw new BridgeException(409, "state_mismatch", "单据已审核");
            }
            PurchaseCo.RefuseChild(ctx.Conn, kind, id);
        }

        static bool Closed(object conn, VoucherKind kind, int id, Dictionary<string, object> row)
        {
            if (CoRows.Col(row, "closer").Length > 0 || CoRows.Col(row, "cstate") == "2")
            {
                return true;
            }
            string sql = "select top 1 d.cbCloser from " + kind.BodyTable
                + " d where d." + kind.BodyFk + "=? and d.cbCloser is not null and ltrim(rtrim(d.cbCloser))<>''";
            return Rows.Scalar(conn, sql, new object[] { id }) != null;
        }

        static void GateArrival(WorkContext ctx, VoucherKind kind, int id)
        {
            Dictionary<string, object> row = CoRows.HeadRow(ctx.Conn, kind, id);
            if (row == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            PurchaseCo.RefuseFlow(ctx.Conn, kind, row);
            if (CoRows.Col(row, "verifier").Length > 0 || CoRows.Col(row, "verify_date").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已审核");
            }
            PurchaseCo.RefuseArrival(ctx.Conn, id, true);
        }
    }
}
