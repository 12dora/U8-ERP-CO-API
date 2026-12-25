using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 未开票 / 未结算的采购入库 unbilled_receipts：定义见 ReportsPuUnbilledSql。basis=invoice（缺省）按已开票数量，
    // settle 按已结算数量；include_opening（缺省 true）时含采购期初入库单。按入库日期、行 id 升序翻页；totals 是全部符合条件行的个数和估价合计，与翻页无关。
    // 开票、结算状态是查询时的，date_to 只限入库日期。数据权限：供应商、仓库（可空）、存货。
    internal static class ReportsPuUnbilled
    {
        public static ApiResult Run(WorkContext ctx, ReportArgs ignored)
        {
            PuListArgs a = ReportsPuListReq.Unbilled(ctx.Item.Body);
            string to = ReportsStockSql.DateOr(ctx, a.DateTo);
            SaArgs.Order(a.DateFrom, to);
            List<object> ps = new List<object>();
            ps.Add(a.Limit + 1);
            ps.Add(to);
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, PageSql(ctx, a, to, ps), ps.ToArray(), a.Limit + 1);
            string next = ReportsPuPage.Next(rows, a);
            List<object> items = new List<object>();
            for (int i = 0; i < rows.Count; i++)
            {
                items.Add(Item(rows[i], a.Basis));
            }
            List<object> tp = new List<object>();
            Dictionary<string, object> total = Rows.One(ctx.Conn, TotalsSql(ctx, a, to, tp), tp.ToArray());
            Dictionary<string, object> body = Reports.Body();
            body["basis"] = a.Basis;
            body["date_from"] = a.DateFrom.Length > 0 ? a.DateFrom : null;
            body["date_to"] = to;
            body["items"] = items;
            body["next"] = next;
            body["totals"] = Totals(total);
            return ApiResult.Ok(body);
        }

        // 符合条件的行（派生表 x 的内容），参数按条件顺序追加到 ps。
        internal static string Lines(PuListArgs a, string to, List<object> ps)
        {
            StringBuilder filter = new StringBuilder();
            SaCalc.Between(filter, ps, "h.dDate", a.DateFrom, to);
            SaCalc.In(filter, ps, "h.cVenCode", a.Vendor);
            SaCalc.In(filter, ps, "h.cWhCode", a.Wh);
            SaCalc.In(filter, ps, "r.cInvCode", a.Inv);
            string done = a.Basis == "settle" ? ReportsPuUnbilledSql.SettledQty : ReportsPuUnbilledSql.BilledQty;
            string docs = a.Opening ? ReportsPuUnbilledSql.AuditedOrOpening : ReportsPuUnbilledSql.AuditedNotOpening;
            return ReportsPuUnbilledSql.Lines(docs, done, filter.ToString());
        }

        // 参数：（limit+1、date_to 由调用方先放）行条件…、游标、数据权限。
        static string PageSql(WorkContext ctx, PuListArgs a, string to, List<object> ps)
        {
            StringBuilder sql = new StringBuilder("SELECT TOP (?) x.*, CONVERT(char(10), x.dt, 23) d, x.aid lid,")
                .Append(" DATEDIFF(day, x.dt, CONVERT(date, ?, 23)) days FROM (").Append(Lines(a, to, ps))
                .Append(") x WHERE 1=1");
            ReportsPuPage.After(sql, ps, a, "x.dt", "x.aid");
            PermHook.Where(sql, ps, ctx, "x");
            ReportsPuPage.OrderBy(sql, "x.dt", "x.aid");
            return sql.ToString();
        }

        static string TotalsSql(WorkContext ctx, PuListArgs a, string to, List<object> ps)
        {
            StringBuilder sql = new StringBuilder("SELECT COUNT(*) n, SUM(x.est) est FROM (").Append(Lines(a, to, ps))
                .Append(") x WHERE 1=1");
            PermHook.Where(sql, ps, ctx, "x");
            return sql.ToString();
        }

        // 纯函数，--selftest 用。
        internal static Dictionary<string, object> Item(Dictionary<string, object> row, string basis)
        {
            decimal qty = Reports.Qty(row, "qty");
            decimal billed = Reports.Qty(row, "billed");
            decimal settled = Reports.Qty(row, "settled");
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["id"] = GlSql.Int(row, "head_id");
            item["line_id"] = GlSql.Int(row, "aid");
            item["code"] = GlSql.Col(row, "code");
            item["date"] = GlSql.Col(row, "d");
            item["vendor_code"] = Reports.Text(row, "cVenCode");
            item["vendor_name"] = Reports.Text(row, "vname");
            item["wh_code"] = Reports.Text(row, "cWhCode");
            item["wh_name"] = Reports.Text(row, "wname");
            item["inv_code"] = GlSql.Col(row, "cInvCode");
            item["inv_name"] = Reports.Text(row, "iname");
            item["unit"] = Reports.Text(row, "unit");
            item["qty"] = qty;
            item["billed_qty"] = billed;
            item["settled_qty"] = settled;
            item["residual_qty"] = qty - (basis == "settle" ? settled : billed);
            item["est_amount"] = GlSql.Money(row, "est");
            item["days"] = GlSql.Int(row, "days");
            item["opening"] = GlSql.Bit(row, "opening");
            return item;
        }

        static Dictionary<string, object> Totals(Dictionary<string, object> row)
        {
            Dictionary<string, object> totals = new Dictionary<string, object>();
            totals["lines"] = GlSql.Int(row, "n");
            totals["est_amount"] = GlSql.Money(row, "est");
            return totals;
        }
    }
}
