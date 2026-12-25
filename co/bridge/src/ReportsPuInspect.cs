using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 待检队列 inspection_pending：kind=incoming（到货）或 product（生产订单），stage 三段：
    // declare 待报检（需质检、报检数量未满的来源行）、check 待检验（报检单行检验数量未满）、receipt 待入库（合格与让步接收数量
    // 未入完的检验单）。按单据日期、行 id 升序翻页（等得最久的在前），days = 登录日期 − 单据日期。
    // 功能权限和数据权限按种类、阶段沿用报检单或检验单的查询规则（PermRegistry.PendingRules）。
    internal static class ReportsPuInspect
    {
        public static ApiResult Run(WorkContext ctx, ReportArgs ignored)
        {
            PuListArgs a = ReportsPuListReq.Inspection(ctx.Item.Body);
            string asOf = ReportsStockSql.DateOr(ctx, "");
            List<object> ps = new List<object>();
            ps.Add(a.Limit + 1);
            ps.Add(asOf);
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, PageSql(ctx, a, ps), ps.ToArray(), a.Limit + 1);
            string next = ReportsPuPage.Next(rows, a);
            List<object> items = new List<object>();
            for (int i = 0; i < rows.Count; i++)
            {
                items.Add(Item(rows[i]));
            }
            List<object> tp = new List<object>();
            Dictionary<string, object> total = Rows.One(ctx.Conn, TotalSql(ctx, a, tp), tp.ToArray());
            Dictionary<string, object> body = Reports.Body();
            body["kind"] = a.Kind;
            body["stage"] = a.Stage;
            body["as_of"] = asOf;
            body["items"] = items;
            body["next"] = next;
            body["total"] = GlSql.Int(total, "n");
            return ApiResult.Ok(body);
        }

        // 参数：（limit+1、as_of 由调用方先放）过滤…、游标、数据权限。
        static string PageSql(WorkContext ctx, PuListArgs a, List<object> ps)
        {
            StringBuilder sql = new StringBuilder("SELECT TOP (?) l.*, CONVERT(char(10), l.dt, 23) d,")
                .Append(" DATEDIFF(day, l.dt, CONVERT(date, ?, 23)) days, v.cVenName vname, i.cInvName iname,")
                .Append(" u.cComUnitName unit FROM (").Append(ReportsPuInspectSql.Lines(a.Kind, a.Stage)).Append(") l")
                .Append(" LEFT JOIN Vendor v ON v.cVenCode=l.cVenCode LEFT JOIN Inventory i ON i.cInvCode=l.cInvCode")
                .Append(" LEFT JOIN ComputationUnit u ON u.cComunitCode=i.cComUnitCode WHERE l.qty>l.done");
            Filter(sql, ps, a);
            ReportsPuPage.After(sql, ps, a, "l.dt", "l.lid");
            PermHook.Where(sql, ps, ctx, "l");
            ReportsPuPage.OrderBy(sql, "l.dt", "l.lid");
            return sql.ToString();
        }

        static string TotalSql(WorkContext ctx, PuListArgs a, List<object> ps)
        {
            StringBuilder sql = new StringBuilder("SELECT COUNT(*) n FROM (")
                .Append(ReportsPuInspectSql.Lines(a.Kind, a.Stage)).Append(") l WHERE l.qty>l.done");
            Filter(sql, ps, a);
            PermHook.Where(sql, ps, ctx, "l");
            return sql.ToString();
        }

        internal static void Filter(StringBuilder sql, List<object> ps, PuListArgs a)
        {
            SaCalc.Between(sql, ps, "l.dt", a.DateFrom, a.DateTo);
            SaCalc.In(sql, ps, "l.cVenCode", a.Vendor);
            SaCalc.In(sql, ps, "l.cInvCode", a.Inv);
        }

        // 纯函数，--selftest 用。
        internal static Dictionary<string, object> Item(Dictionary<string, object> row)
        {
            decimal qty = Reports.Qty(row, "qty");
            decimal done = Reports.Qty(row, "done");
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["id"] = GlSql.Int(row, "id");
            item["line_id"] = GlSql.Int(row, "lid");
            item["code"] = Reports.Text(row, "code");
            item["date"] = GlSql.Col(row, "d");
            item["vendor_code"] = Reports.Text(row, "cVenCode");
            item["vendor_name"] = Reports.Text(row, "vname");
            item["inv_code"] = Reports.Text(row, "cInvCode");
            item["inv_name"] = Reports.Text(row, "iname");
            item["unit"] = Reports.Text(row, "unit");
            item["wh_code"] = Reports.Text(row, "cWhCode");
            item["qty"] = qty;
            item["done_qty"] = done;
            item["pending_qty"] = qty - done;
            item["verified"] = GlSql.Bit(row, "verified");
            item["days"] = GlSql.Int(row, "days");
            return item;
        }
    }
}
