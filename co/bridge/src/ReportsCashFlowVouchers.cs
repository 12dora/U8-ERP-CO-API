using System.Collections.Generic;

namespace U8Co
{
    // 现金流量凭证查询 cash_flow_vouchers：一张指定了现金流量项目的凭证一行，cash_items 按项目汇总该凭证的金额。
    // 范围与金额正负规则同 cash_flow_detail；指定 item 时只返回含该项目的凭证，cash_items 只列该项目。
    internal static class ReportsCashFlowVouchers
    {
        public static ApiResult Run(WorkContext ctx, ReportArgs a)
        {
            CashLineArgs q = ReportsCashFlowReq.Resolve(ctx, a);
            List<object> ps = new List<object>();
            string sql = ReportsCashFlowSql.Vouchers(ctx, q, ps);
            // 行数是 凭证 × 项目，凭证数已由 TOP 限定，这里不能再按行数截断。
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, sql, ps.ToArray(), int.MaxValue);
            List<object> items = new List<object>();
            string next = Fold(rows, q.Limit, items);
            Dictionary<string, object> body = ReportsCashFlowReq.Body(q);
            body["items"] = items;
            body["next"] = next;
            return ApiResult.Ok(body);
        }

        // 行按（期间、类别序号、凭证号、项目）排好序；折成凭证放进 items，最多 limit 张。
        // 还有下一张时返回最后一张已收凭证的游标，否则返回 null。
        internal static string Fold(List<Dictionary<string, object>> rows, int limit, List<object> items)
        {
            string last = null;
            List<object> cash = null;
            for (int i = 0; i < rows.Count; i++)
            {
                string key = Key(rows[i]);
                if (key != last)
                {
                    if (items.Count == limit)
                    {
                        return last;
                    }
                    cash = new List<object>();
                    items.Add(Head(rows[i], cash));
                    last = key;
                }
                cash.Add(Entry(rows[i]));
            }
            return null;
        }

        static string Key(Dictionary<string, object> row)
        {
            return Reports.Cursor(GlSql.Col(row, "per"), GlSql.Col(row, "sq"), GlSql.Col(row, "vno"));
        }

        static Dictionary<string, object> Head(Dictionary<string, object> row, List<object> cash)
        {
            Dictionary<string, object> voucher = new Dictionary<string, object>();
            voucher["period"] = GlSql.Int(row, "per");
            voucher["sign"] = GlSql.Col(row, "csign");
            voucher["no"] = GlSql.Int(row, "vno");
            voucher["date"] = GlSql.Col(row, "dt");
            voucher["posted"] = GlSql.Int(row, "posted") != 0;
            voucher["digest"] = GlSql.Col(row, "cdigest");
            voucher["cash_items"] = cash;
            return voucher;
        }

        static Dictionary<string, object> Entry(Dictionary<string, object> row)
        {
            Dictionary<string, object> entry = new Dictionary<string, object>();
            string direction = ReportsFinCash.DirectionOf(GlSql.Col(row, "direction"));
            entry["item"] = GlSql.Col(row, "code");
            entry["item_name"] = Reports.Text(row, "name");
            entry["direction"] = direction;
            entry["amount"] = ReportsFinCash.Signed(direction, GlSql.Money(row, "md"), GlSql.Money(row, "mc"));
            return entry;
        }
    }
}
