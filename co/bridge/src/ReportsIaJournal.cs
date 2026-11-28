using System.Collections.Generic;

namespace U8Co
{
    // 存货流水账 ia_journal：一个会计年度内已记账的收发明细（IA_Subsidiary），按（会计期间、单据日期、AutoID）排列。
    // 指定 inv 时可跨期间，否则一次一个期间。未记账单据不在此表（见 ia_anomalies 的 unbooked）。
    // 结存只在指定了 inv、且没有按单据类型或单据日期筛选时给：不同存货之间、或筛掉部分行之后的累计不是账面结存。
    // totals 是过滤范围内全部行的行数和借贷合计。数据权限：仓库、存货。
    internal static class ReportsIaJournal
    {
        public static ApiResult Run(WorkContext ctx, ReportArgs a)
        {
            IaReportArgs q = ReportsIaParse.Parse(ReportsIaReq.JournalName, ctx.Item.Body);
            IaBalance running = HasBalance(q) ? ReportsIaBook.Carry(ctx, q, ReportsIaBook.Opening(ctx, q)) : null;
            List<Dictionary<string, object>> rows = ReportsIaBook.Page(ctx, q);
            List<object> items = ReportsIaBook.Items(rows, q.Limit, true, running);
            Dictionary<string, object> body = ReportsStockSql.Page(items, ReportsIaBook.Next(rows, q.Limit));
            Header(body, q);
            body["totals"] = Totals(ReportsIaBook.Sum(ctx, q, q.From, q.To, null));
            return ApiResult.Ok(body);
        }

        // 纯函数，--selftest 用。
        internal static bool HasBalance(IaReportArgs q)
        {
            return q.Inv.Length > 0 && q.VouType.Length == 0 && q.DateFrom.Length == 0 && q.DateTo.Length == 0;
        }

        static void Header(Dictionary<string, object> body, IaReportArgs q)
        {
            body["fiscal_year"] = q.Year;
            body["period_from"] = q.From;
            body["period_to"] = q.To;
            body["inv"] = Given(q.Inv);
            body["wh"] = Given(q.Wh);
            body["vou_type"] = Given(q.VouType);
            body["date_from"] = Given(q.DateFrom);
            body["date_to"] = Given(q.DateTo);
        }

        static string Given(string value)
        {
            return value.Length == 0 ? null : value;
        }

        internal static Dictionary<string, object> Totals(IaSum s)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["count"] = s.Count;
            map["in_qty"] = s.InQty;
            map["out_qty"] = s.OutQty;
            map["in_amt"] = ReportsIaBook.Money(s.InAmt);
            map["out_amt"] = ReportsIaBook.Money(s.OutAmt);
            return map;
        }
    }
}
