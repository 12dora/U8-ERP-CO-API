using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 修改、关闭、生单、新增之后的统一回读。
    internal static class EditMsg
    {
        public static ApiResult Saved(WorkContext ctx, VoucherKind kind, int id, VoucherKind source, int sourceId)
        {
            if (ctx == null || kind == null)
            {
                throw new BridgeException(500, "internal", "单据类型配置无效");
            }
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                Dictionary<string, object> row = CoRows.HeadRow(conn, kind, id);
                if (row == null)
                {
                    throw new BridgeException(404, "not_found", "单据不存在");
                }
                RequireScope(conn, kind, id);
                int lines = CountLines(conn, kind, id);
                return ApiResult.Ok(Body(kind, id, row, lines, source, sourceId));
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }

        // 回读的单据必须属于本类型（同 vouchers/load 的 VoucherScope）：同表的另一个类型（发货单 / 退货单，到货单 / 采购退货单）
        // 不能当成本类型的成功结果返回。写入已经提交，所以是 504 outcome_unknown（不让调用方重投），detail 带 type_mismatch。
        static void RequireScope(object conn, VoucherKind kind, int id)
        {
            BridgeException wrong = VoucherScope.Check(conn, kind, id);
            if (wrong != null)
            {
                throw Mismatch(wrong, id);
            }
        }

        // 写入已提交、回读出错时要抛出的异常：回读本身给出的 504（如类型不符，带 detail）原样返回，其他改成 504 outcome_unknown，
        // message 说明已保存的单据。
        internal static BridgeException Lost(WorkContext ctx, Exception ex, string message)
        {
            BridgeException bridge = ex as BridgeException;
            if (bridge != null && bridge.Code == "outcome_unknown")
            {
                return bridge;
            }
            CoRows.Note(ctx.Item, "Saved " + ex.Message);
            return new BridgeException(504, "outcome_unknown", message);
        }

        // 类型不符的 504：detail.reason=type_mismatch、detail.id。调用方经 Lost 原样抛出。
        internal static BridgeException Mismatch(BridgeException wrong, int id)
        {
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["reason"] = VoucherScope.Reason;
            detail["id"] = id;
            string why = wrong == null ? "" : wrong.Message;
            return new BridgeException(504, "outcome_unknown", "已保存，但回读到的单据类型不符（" + why
                + "），需要人工核对").WithDetail(detail);
        }

        static int CountLines(object conn, VoucherKind kind, int id)
        {
            string sql = "select count(*) from " + CoRows.Ident(kind.BodyTable)
                + " where " + CoRows.Ident(kind.BodyFk) + "=?";
            return ParseCount(Rows.Scalar(conn, sql, new object[] { id }));
        }

        static int ParseCount(string text)
        {
            if (text == null)
            {
                throw new BridgeException(500, "internal", "无法统计明细行");
            }
            string raw = text.Trim();
            int n;
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n >= 0)
            {
                return n;
            }
            decimal qty;
            if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out qty) && qty >= 0)
            {
                return (int)qty;
            }
            throw new BridgeException(500, "internal", "无法统计明细行");
        }

        static Dictionary<string, object> Body(
            VoucherKind kind, int id, Dictionary<string, object> row, int lines, VoucherKind source, int sourceId)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = kind.Name;
            body["id"] = id;
            body["code"] = CoRows.Col(row, "code");
            body["state"] = CoRows.StateOf(row);
            body["lines"] = lines;
            if (source != null)
            {
                body["source_type"] = source.Name ?? "";
                body["source_id"] = sourceId;
            }
            return body;
        }
    }
}
