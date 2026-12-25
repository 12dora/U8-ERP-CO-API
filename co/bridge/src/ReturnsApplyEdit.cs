using System;
using System.Collections.Generic;

namespace U8Co
{
    // 退货申请单修改、删除（VT 34）。都只收未审核、未关闭、没有下游退货单的单据（ReturnsApply.RequireEditable）。
    // 修改：GetVoucherData 读入，表头 editprop=M；改到的行 editprop=M（数量按绝对值：请求正数、桥写负数，金额同比例缩放后
    // 单行 BodyCheck），删的行 D，加的行同新增从发货行参照视图取数（A），其余行清空 editprop；调用前重查来源与可申请数量，
    // Save(头, 体, (short)1, "")，之后核对行数、行数量、删掉和新增的行（ReturnsApplyEditPlan.cs）。
    // 删除：每行 editprop=D，Delete(头, 体)，之后新连接上确认表头已不在。保存、删除都由 U8 自行提交（ReturnsApplyTran）。
    internal static partial class ReturnsApplyEdit
    {
        public static ApiResult Delete(WorkContext ctx, VoucherKind kind, int id)
        {
            ReturnsApply.RequireEditable(ctx.Conn, id);
            object sys = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                SaSession.OpenSa(ctx.Conn, ctx.Session.Login, ReturnsApplyRead.SaVt, out sys, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                string err = SaSession.ReadSa(co, doms, id, ctx.Item);
                if (err.Length > 0)
                {
                    throw new BridgeException(409, "u8_rejected", err);
                }
                CoRows.RequireHead(doms[0], "ID", id);
                ReturnsApplyTran.Delete(ctx, co, doms, "删除退货申请单 " + Id(id));
            }
            finally
            {
                SaSession.Release(sys, co, doms);
            }
            return ReturnsApply.Gone(ctx, kind, id);
        }

        public static ApiResult Update(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines)
        {
            Dictionary<string, object> snap = ReturnsApply.RequireEditable(ctx.Conn, id);
            EditPlan plan = Plan(ctx.Conn, id, lines);
            DocMark.Upstream(ctx.Conn, kind, id);
            object sys = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                SaSession.OpenSa(ctx.Conn, ctx.Session.Login, ReturnsApplyRead.SaVt, out sys, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                string err = SaSession.ReadSa(co, doms, id, ctx.Item);
                if (err.Length > 0)
                {
                    throw new BridgeException(409, "u8_rejected", err);
                }
                CoRows.RequireHead(doms[0], "ID", id);
                FillHead(ctx, doms[0], head);
                FillLines(ctx, co, doms, id, plan);
                SaveTran(ctx, co, doms, id, plan);
            }
            finally
            {
                SaSession.Release(sys, co, doms);
            }
            return ReturnsApply.Saved(ctx, kind, id, CoRows.Col(snap, "code"));
        }

        static void FillHead(WorkContext ctx, object dom, Dictionary<string, object> head)
        {
            List<object> rows = DomRows.RowsOf(dom);
            object row = rows[0];
            List<string> schema = DomRows.Schema(dom);
            foreach (KeyValuePair<string, object> pair in head)
            {
                if (!ReturnsApplyDom.Has(schema, pair.Key))
                {
                    throw BridgeException.BadField("head." + pair.Key, "不能设置字段 " + pair.Key);
                }
                DomRows.Set(dom, row, pair.Key, CellText(pair.Value, "head." + pair.Key), schema);
            }
            // 修改人、修改日期：schema 里有才写。
            if (ReturnsApplyDom.Has(schema, "cmodifier"))
            {
                DomRows.Set(dom, row, "cmodifier", ctx.OperatorName ?? "", schema);
            }
            if (ReturnsApplyDom.Has(schema, "dmoddate") && (ctx.Item.Date ?? "").Length > 0)
            {
                DomRows.Set(dom, row, "dmoddate", ctx.Item.Date, schema);
            }
            SaStamp.Modified(ctx, dom, row, schema, false);
            DomRows.Set(dom, row, "editprop", "M", schema);
        }

        static void FillLines(WorkContext ctx, object co, object[] doms, int id, EditPlan plan)
        {
            List<string> schema = DomRows.Schema(doms[1]);
            foreach (object old in DomRows.RowsOf(doms[1]))
            {
                DomRows.Set(doms[1], old, "editprop", "", schema);
            }
            for (int k = 0; k < plan.Edits.Count; k++)
            {
                int index = IndexOf(doms[1], plan.Edits[k].LineId);
                object row = DomRows.RowsOf(doms[1])[index];
                if (plan.Edits[k].Deleted)
                {
                    DomRows.Set(doms[1], row, "editprop", "D", schema);
                    continue;
                }
                if (plan.Edits[k].Qty > 0m)
                {
                    decimal had = ReturnsApplyDom.Dec(DomRows.Get(row, "iquantity"));
                    decimal ratio = had == 0m ? 1m : -plan.Edits[k].Qty / had;
                    ReturnsApplyDom.SetQty(doms[1], row, plan.Edits[k].Qty, ratio, schema);
                    ReturnsApplyDom.Recalc(ctx, co, doms, row);
                    row = DomRows.RowsOf(doms[1])[index];
                }
                SetFields(doms[1], row, plan.Edits[k], schema);
                DomRows.Set(doms[1], row, "editprop", "M", schema);
            }
            for (int k = 0; k < plan.Adds.Count; k++)
            {
                SaleGen.FillAppLine(ctx, co, doms, plan.Adds[k]);
                List<object> rows = DomRows.RowsOf(doms[1]);
                DomRows.Set(doms[1], rows[rows.Count - 1], "id", Id(id), DomRows.Schema(doms[1]));
            }
        }

        static void SetFields(object body, object row, EditLine line, List<string> schema)
        {
            foreach (KeyValuePair<string, object> pair in line.Fields)
            {
                string low = pair.Key.ToLowerInvariant();
                if (low == "op" || low == "line_id" || low == "iquantity")
                {
                    continue;
                }
                if (!ReturnsApplyDom.Has(schema, pair.Key))
                {
                    throw BridgeException.BadField("lines." + pair.Key, "未知字段 " + pair.Key);
                }
                DomRows.Set(body, row, pair.Key, CellText(pair.Value, "lines." + pair.Key), schema);
            }
        }

        static int IndexOf(object body, int lineId)
        {
            List<object> rows = DomRows.RowsOf(body);
            for (int i = 0; i < rows.Count; i++)
            {
                if (CoRows.AsId(DomRows.Get(rows[i], "autoid")) == lineId)
                {
                    return i;
                }
            }
            throw new BridgeException(409, "state_mismatch", "U8 读出的退货申请单缺少明细行");
        }

        // Save 由 SaVoucherService 自行提交（ReturnsApplyTran）：调用前不加锁重查来源与可申请数量，之后核对（不符 504）。
        static void SaveTran(WorkContext ctx, object co, object[] doms, int id, EditPlan plan)
        {
            Recheck(ctx.Conn, plan);
            ReturnsApplyTran.Save(ctx, co, doms, (short)1, "修改退货申请单 " + Id(id));
            StockCall.AfterCheck(ctx, delegate(object conn) { RequireSaved(conn, id, plan); }, "退货申请单 " + Id(id));
        }

        static string Id(int id)
        {
            return id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        static string CellText(object value, string field)
        {
            if (value is bool)
            {
                return (bool)value ? "1" : "0";
            }
            IFormattable fmt = value as IFormattable;
            if (value is string)
            {
                return (string)value;
            }
            if (fmt == null)
            {
                throw BridgeException.BadField(field, "字段值类型不正确");
            }
            return fmt.ToString(null, System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
