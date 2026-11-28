using System.Collections.Generic;

namespace U8Co
{
    // 现金流量明细表 cash_flow_detail：一行是一条现金流量项目指定（GL_CashTable），带所在分录的日期、凭证号、科目、摘要。
    // 范围与 cash_flow 相同（不含作废凭证；缺省只含已记账），amount 的正负规则也相同（ReportsFinCash.Signed），
    // 因此按项目、期间对 amount 求和等于 cash_flow 的 items[].periods（没有科目数据权限限制时）。
    internal static class ReportsCashFlowDetail
    {
        public static ApiResult Run(WorkContext ctx, ReportArgs a)
        {
            CashLineArgs q = ReportsCashFlowReq.Resolve(ctx, a);
            List<object> ps = new List<object>();
            string sql = ReportsCashFlowSql.Detail(ctx, q, ps);
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, sql, ps.ToArray(), q.Limit + 1);
            List<object> items = new List<object>();
            for (int i = 0; i < rows.Count && i < q.Limit; i++)
            {
                items.Add(Item(rows[i]));
            }
            Dictionary<string, object> body = ReportsCashFlowReq.Body(q);
            body["items"] = items;
            body["next"] = rows.Count > q.Limit ? Next(rows[q.Limit - 1]) : null;
            return ApiResult.Ok(body);
        }

        internal static Dictionary<string, object> Item(Dictionary<string, object> row)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["period"] = GlSql.Int(row, "per");
            item["date"] = GlSql.Col(row, "dt");
            item["sign"] = GlSql.Col(row, "csign");
            item["no"] = GlSql.Int(row, "vno");
            item["entry"] = GlSql.Int(row, "inid");
            item["account"] = GlSql.Col(row, "ccode");
            item["digest"] = GlSql.Col(row, "cdigest");
            item["item"] = GlSql.Col(row, "code");
            item["item_name"] = Reports.Text(row, "name");
            item["class_code"] = Reports.Text(row, "class_code");
            string direction = ReportsFinCash.DirectionOf(GlSql.Col(row, "direction"));
            decimal debit = GlSql.Money(row, "md");
            decimal credit = GlSql.Money(row, "mc");
            item["direction"] = direction;
            item["debit"] = debit;
            item["credit"] = credit;
            item["amount"] = ReportsFinCash.Signed(direction, debit, credit);
            item["posted"] = GlSql.Int(row, "posted") != 0;
            return item;
        }

        internal static string Next(Dictionary<string, object> row)
        {
            return Reports.Cursor(GlSql.Col(row, "per"), GlSql.Col(row, "dt"), GlSql.Col(row, "sq"), GlSql.Col(row, "vno"),
                GlSql.Col(row, "inid"), GlSql.Col(row, "code"), GlSql.Col(row, "rid"));
        }
    }
}
