using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售报价单（sale_quote，VT 21、卡片 16）新增、修改、删除。都在请求连接的事务里（bManualTrans，同销售订单）。
    // 新增：GetDefaultVoucherDom 取模板，写表头表体（SoDom.ApplyQuote），bsaleprice 按账套「销售报价是否含税」，单行 BodyCheck
    // 算价税，制单人与模板号（SoSave.Stamp），GetVoucherNO 取号后 Save（SoSave.SaveQuote，按 Save 给的主键认新单）。
    // 修改（SaleQuoteEdit）：GetVoucherData 读入，表头和行按 op 增删改，Save 状态 1。删除：每行 editprop=D 后 Delete。
    // 修改、删除只收未审核、未关闭、不在审批中、没有销售订单参照的单据（SaleQuote.RequireEditable）。
    internal static class SaleQuoteCo
    {
        public static ApiResult Create(WorkContext ctx, VoucherKind kind, Dictionary<string, object> head, object[] lines)
        {
            if (head == null)
            {
                throw new BridgeException(400, "bad_request", "表头必须是对象");
            }
            if (lines == null || lines.Length < 1 || lines.Length > LineCap.MaxLines)
            {
                throw new BridgeException(400, "bad_request", LineCap.Between(1));
            }
            SaleQuoteFields.RequireCreate(head, lines);
            object sys = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                SaSession.OpenSa(ctx.Conn, ctx.Session.Login, SaleQuoteRead.SaVt, out sys, out co);
                SoDom.Templates(co, ctx.Conn, SaleQuoteRead.Card, ctx.Item, doms);
                SoDom.ApplyQuote(ctx.Conn, doms, head, lines, LoginDate(ctx));
                SaleTaxFlag.FreshAll(ctx, doms[1]);
                SaleCalc.ForCreate(co, doms[0], doms[1], lines);
                SoSave.Stamp(ctx, sys, doms[0], SaleQuoteRead.Card);
                string code;
                int id = SoSave.SaveQuote(ctx, co, doms, out code);
                return Saved(ctx, kind, id, code);
            }
            finally
            {
                SaSession.Release(sys, co, doms);
            }
        }

        public static ApiResult Delete(WorkContext ctx, VoucherKind kind, int id)
        {
            SaleQuote.RequireEditable(ctx.Conn, kind, id, "单据正在审批，不能删除");
            object sys = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                SaSession.OpenSa(ctx.Conn, ctx.Session.Login, SaleQuoteRead.SaVt, out sys, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                string err = SoSave.RunDelete(ctx.Conn, co, doms, id, ctx.Item, SoDeleteOpt.Of("ID", true));
                if (err.Length > 0)
                {
                    throw new BridgeException(409, "u8_rejected", err);
                }
                return SaleOrderCo.Gone(ctx, kind, id);
            }
            finally
            {
                SaSession.Release(sys, co, doms);
            }
        }

        public static ApiResult Update(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines)
        {
            if (head.Count == 0 && lines.Length == 0)
            {
                throw new BridgeException(400, "bad_request", "没有要修改的内容");
            }
            if (lines.Length > LineCap.MaxLines)
            {
                throw new BridgeException(400, "bad_request", LineCap.Between(1));
            }
            Dictionary<string, object> snap = SaleQuote.RequireEditable(ctx.Conn, kind, id, "单据正在审批，不能修改");
            object sys = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                SaSession.OpenSa(ctx.Conn, ctx.Session.Login, SaleQuoteRead.SaVt, out sys, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                string err = SaSession.ReadSa(co, doms, id, ctx.Item);
                if (err.Length > 0)
                {
                    throw new BridgeException(409, "u8_rejected", err);
                }
                CoRows.RequireHead(doms[0], "ID", id);
                SaleQuoteEdit.Apply(ctx, co, doms, id, head, lines);
                SoSave.SaveModify(ctx, co, doms, null);
            }
            finally
            {
                SaSession.Release(sys, co, doms);
            }
            return Saved(ctx, kind, id, CoRows.Col(snap, "code"));
        }

        // 新增、修改之后在新连接上回读（EditMsg.Saved）；回读失败时 U8 已提交，504。
        static ApiResult Saved(WorkContext ctx, VoucherKind kind, int id, string code)
        {
            try
            {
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
                string text = "U8 已提交，回读销售报价单失败，需要人工核对：ID " + id.ToString(CultureInfo.InvariantCulture);
                if (code != null && code.Trim().Length > 0)
                {
                    text += "，单号 " + code.Trim();
                }
                throw new BridgeException(504, "outcome_unknown", text);
            }
        }

        internal static string LoginDate(WorkContext ctx)
        {
            string date = ctx.Item.Date == null ? "" : ctx.Item.Date.Trim();
            return date.Length > 0 ? date : DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }
}
