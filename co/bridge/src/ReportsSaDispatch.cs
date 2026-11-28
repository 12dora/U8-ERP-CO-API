using System.Collections.Generic;

namespace U8Co
{
    // 发货单开票收款勾对 dispatch_match 的参数。DateTo 空串表示取登录日期。
    internal sealed class DispatchMatchArgs
    {
        public string DateFrom = "";
        public string DateTo = "";
        // null 不按客户过滤。
        public string Partner;
        public string[] Invs = new string[0];
        public bool Unverified;
        public bool Closed = true;
        public bool OpenOnly;
        public string InvoiceFrom = "";
        public string InvoiceTo = "";
        // null 表示从头读。
        public DescCursor Cursor;
        public int Limit = 200;
    }

    // 发货单开票收款勾对 reports/dispatch_match（U8「发货单开票收款勾对表」口径，SQL 见 ReportsSaDispatchSql）：
    // 发货行粒度，按（发货日期、DLID、iDLsID）翻页；totals 是整个过滤范围的合计。
    // 发货日期区间最多 366 天。数据权限对象同发货单查询（客户、部门、业务员、销售类型、存货、仓库），逐行过滤。
    internal static class ReportsSaDispatch
    {
        internal static DispatchMatchArgs Parse(Dictionary<string, object> body)
        {
            DispatchMatchArgs a = new DispatchMatchArgs();
            a.DateFrom = GlReq.OptDate(GlReq.Field(body, "date_from"), "date_from");
            if (a.DateFrom.Length == 0)
            {
                throw GlReq.Bad("缺少字段 date_from", "date_from");
            }
            a.DateTo = GlReq.OptDate(GlReq.Field(body, "date_to"), "date_to");
            if (a.DateTo.Length > 0)
            {
                ReportsMfgParse.Span(a.DateFrom, a.DateTo);
            }
            a.Partner = ReportsMfgParse.One(body, "partner");
            a.Invs = ReportsMfgParse.Codes(body, "inv");
            a.Unverified = ReportsMfgParse.Bool(body, "include_unverified", false);
            a.Closed = ReportsMfgParse.Bool(body, "include_closed", true);
            a.OpenOnly = ReportsMfgParse.Bool(body, "open_only", false);
            a.InvoiceFrom = GlReq.OptDate(GlReq.Field(body, "invoice_date_from"), "invoice_date_from");
            a.InvoiceTo = GlReq.OptDate(GlReq.Field(body, "invoice_date_to"), "invoice_date_to");
            if (a.InvoiceFrom.Length > 0 && a.InvoiceTo.Length > 0
                && string.CompareOrdinal(a.InvoiceFrom, a.InvoiceTo) > 0)
            {
                throw GlReq.Bad("invoice_date_from 不能晚于 invoice_date_to", "invoice_date_from");
            }
            a.Cursor = ParseCursor(GlReq.Field(body, "after"));
            a.Limit = ReportsMfgParse.Int(body, "limit", 200, 1, 1000);
            return a;
        }

        static DescCursor ParseCursor(object raw)
        {
            if (raw == null)
            {
                return null;
            }
            string text = raw as string;
            if (text == null)
            {
                throw GlReq.Bad("after 游标无效", "after");
            }
            DescCursor c = DescPaging.Parse(text, 2);
            if (c != null && c.Date == null)
            {
                throw GlReq.Bad("after 游标无效", "after");
            }
            return c;
        }

        internal static ApiResult Run(WorkContext ctx, ReportArgs ignored)
        {
            DispatchMatchArgs a = Parse(ctx.Item.Body);
            string to = ReportsStockSql.DateOr(ctx, a.DateTo);
            ReportsMfgParse.Span(a.DateFrom, to);
            List<object> ps = new List<object>();
            string sql = ReportsSaDispatchSql.Page(a, to, ps, ctx);
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, sql, ps.ToArray(), a.Limit + 1);
            List<object> items = new List<object>();
            for (int i = 0; i < rows.Count && i < a.Limit; i++)
            {
                items.Add(Item(rows[i]));
            }
            List<object> totalPs = new List<object>();
            string totalSql = ReportsSaDispatchSql.Totals(a, to, totalPs, ctx);
            Dictionary<string, object> body = Reports.Body();
            body["date_from"] = a.DateFrom;
            body["date_to"] = to;
            body["items"] = items;
            body["totals"] = Totals(Rows.One(ctx.Conn, totalSql, totalPs.ToArray()));
            body["next"] = rows.Count > a.Limit ? Next(rows[a.Limit - 1]) : null;
            return ApiResult.Ok(body);
        }

        static string Next(Dictionary<string, object> row)
        {
            return DescPaging.Encode(GlSql.Col(row, "cursor_date"), GlSql.Int(row, "head_id"), GlSql.Int(row, "line_id"));
        }

        static Dictionary<string, object> Item(Dictionary<string, object> row)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["id"] = GlSql.Int(row, "head_id");
            item["line_id"] = GlSql.Int(row, "line_id");
            item["row_no"] = GlSql.Int(row, "row_no");
            item["code"] = Reports.Text(row, "code");
            item["date"] = Reports.Text(row, "doc_date");
            item["return"] = GlSql.Bit(row, "is_return");
            item["verified"] = GlSql.Bit(row, "verified");
            item["closed"] = GlSql.Bit(row, "closed");
            string[] texts = new string[]
            {
                "partner", "partner_name", "dept_code", "person_code", "sale_type", "currency", "wh_code", "inv_code",
                "inv_name", "inv_std"
            };
            for (int i = 0; i < texts.Length; i++)
            {
                item[texts[i]] = Reports.Text(row, texts[i]);
            }
            string[] qty = new string[] { "shipped_qty", "invoiced_qty", "open_invoice_qty" };
            for (int i = 0; i < qty.Length; i++)
            {
                item[qty[i]] = Reports.Qty(row, qty[i]);
            }
            string[] money = new string[]
            {
                "shipped_amount", "shipped_net_amount", "shipped_nat_amount", "shipped_nat_net_amount", "invoiced_amount",
                "invoiced_nat_amount", "received_amount", "received_nat_amount", "open_receipt"
            };
            for (int i = 0; i < money.Length; i++)
            {
                item[money[i]] = GlSql.Money(row, money[i]);
            }
            return item;
        }

        // 没有匹配行时 SUM 为空，记 0。
        static Dictionary<string, object> Totals(Dictionary<string, object> row)
        {
            Dictionary<string, object> totals = new Dictionary<string, object>();
            totals["count"] = GlSql.Int(row, "line_count");
            totals["shipped_qty"] = Reports.Qty(row, "shipped_qty");
            totals["shipped_nat_amount"] = GlSql.Money(row, "shipped_nat_amount");
            totals["invoiced_qty"] = Reports.Qty(row, "invoiced_qty");
            totals["invoiced_nat_amount"] = GlSql.Money(row, "invoiced_nat_amount");
            totals["received_nat_amount"] = GlSql.Money(row, "received_nat_amount");
            return totals;
        }
    }
}
