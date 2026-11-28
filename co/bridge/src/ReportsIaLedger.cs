using System.Collections.Generic;

namespace U8Co
{
    // 存货明细账 ia_ledger：一个存货在一个会计年度若干期间内已记账的收发明细（IA_Subsidiary），带期初、逐行结存数量和金额。
    // 按（会计期间、单据日期、AutoID）排列；期间以记账期间为准，单据日期可能不在该月。
    // 翻页时本页之前的结存（carry）按游标之前的全部行现算，不信任调用方；最后一页才给期末结存。
    // 数据权限：存货不放行 403；仓库不放行的行不列、也不计入期初、合计和结存。
    internal static class ReportsIaLedger
    {
        public static ApiResult Run(WorkContext ctx, ReportArgs a)
        {
            IaReportArgs q = ReportsIaParse.Parse(ReportsIaReq.LedgerName, ctx.Item.Body);
            Dictionary<string, object> inv = Rows.One(ctx.Conn, ReportsIaSql.InvSql, new object[] { q.Inv });
            if (inv == null)
            {
                throw new BridgeException(404, "not_found", "存货不存在");
            }
            PermHook.Code(ctx, PermObj.Inventory, q.Inv);
            IaBalance opening = ReportsIaBook.Opening(ctx, q);
            IaBalance running = ReportsIaBook.Carry(ctx, q, opening);
            Dictionary<string, object> carry = running.ToMap();
            List<Dictionary<string, object>> rows = ReportsIaBook.Page(ctx, q);
            List<object> items = ReportsIaBook.Items(rows, q.Limit, false, running);
            string next = ReportsIaBook.Next(rows, q.Limit);
            Dictionary<string, object> body = ReportsStockSql.Page(items, next);
            Header(body, q, inv);
            body["opening"] = opening.ToMap();
            body["carry"] = carry;
            body["closing"] = next != null ? null : running.ToMap();
            PeriodTotals(body, ReportsIaBook.Sum(ctx, q, q.From, q.To, null));
            return ApiResult.Ok(body);
        }

        static void Header(Dictionary<string, object> body, IaReportArgs q, Dictionary<string, object> inv)
        {
            body["fiscal_year"] = q.Year;
            body["period_from"] = q.From;
            body["period_to"] = q.To;
            body["inv"] = q.Inv;
            body["inv_name"] = Reports.Text(inv, "inv_name");
            body["inv_std"] = Reports.Text(inv, "inv_std");
            body["wh"] = q.Wh.Length == 0 ? null : q.Wh;
            body["batch"] = q.Batch.Length == 0 ? null : q.Batch;
        }

        // 所选期间全部行的借贷合计（与翻页无关）。纯函数，--selftest 用。
        internal static void PeriodTotals(Dictionary<string, object> body, IaSum s)
        {
            body["period_in_qty"] = s.InQty;
            body["period_out_qty"] = s.OutQty;
            body["period_in_amt"] = ReportsIaBook.Money(s.InAmt);
            body["period_out_amt"] = ReportsIaBook.Money(s.OutAmt);
        }
    }
}
