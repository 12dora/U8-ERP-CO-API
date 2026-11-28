using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 发出商品汇总表 ia_en_summary：发出商品账（IA_EnSubsidiary）按存货（by_wh 时加仓库、by_customer 时加客户）汇总
    // 一个会计年度若干期间的期初、本期借方（in）、本期贷方（out）、期末的数量和金额。期末 = 期初 + 借方 − 贷方。
    // 账套按销售出库单核算成本时发出商品账没有数据，items 为空；sale_costing 回显该选项，不用销售出库单的账代替。
    // totals 是过滤范围内全部分组行的合计。数据权限：仓库、存货、客户。
    internal static class ReportsIaEn
    {
        public static ApiResult Run(WorkContext ctx, ReportArgs a)
        {
            IaReportArgs q = ReportsIaParse.Parse(ReportsIaReq.EnName, ctx.Item.Body);
            // 字段权限会遮金额时，行的取舍只看数量。
            string nonzero = ReportsIaSql.EnNonZero(q.NonZero, PermMask.WillMaskAmounts(ctx));
            List<Dictionary<string, object>> rows = Page(ctx, q, nonzero);
            List<object> items = new List<object>();
            for (int i = 0; i < rows.Count && i < q.Limit; i++)
            {
                items.Add(Item(rows[i]));
            }
            Dictionary<string, object> body = ReportsStockSql.Page(items, Next(rows, q.Limit));
            body["fiscal_year"] = q.Year;
            body["period_from"] = q.From;
            body["period_to"] = q.To;
            body["by_wh"] = q.ByWh;
            body["by_customer"] = q.ByCustomer;
            body["nonzero"] = q.NonZero;
            body["sale_costing"] = Reports.Text(Rows.One(ctx.Conn, ReportsIaSql.SaleCostingSql, new object[0]), "v");
            body["totals"] = Totals(ctx, q, nonzero);
            return ApiResult.Ok(body);
        }

        static List<Dictionary<string, object>> Page(WorkContext ctx, IaReportArgs q, string nonzero)
        {
            List<object> ps = new List<object>();
            StringBuilder sql = ReportsIaSql.EnWith(ps, ctx, q);
            sql.Append(ReportsIaSql.EnPageSelect()).Append(nonzero);
            ps.Add(q.Limit + 1);
            string[] at = q.GroupAfter;
            if (at != null)
            {
                sql.Append(ReportsIaSql.EnAfter);
                ps.AddRange(new object[] { at[0], at[0], at[1], at[0], at[1], at[2] });
            }
            sql.Append(ReportsIaSql.EnOrder);
            return Rows.Query(ctx.Conn, sql.ToString(), ps.ToArray(), q.Limit + 1);
        }

        static Dictionary<string, object> Totals(WorkContext ctx, IaReportArgs q, string nonzero)
        {
            List<object> ps = new List<object>();
            StringBuilder sql = ReportsIaSql.EnWith(ps, ctx, q);
            sql.Append(ReportsIaSql.EnTotalSelect()).Append(nonzero);
            Dictionary<string, object> row = Rows.One(ctx.Conn, sql.ToString(), ps.ToArray());
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["count"] = GlSql.Int(row, "n");
            Figures(map, row);
            return map;
        }

        static string Next(List<Dictionary<string, object>> rows, int limit)
        {
            if (rows.Count <= limit)
            {
                return null;
            }
            Dictionary<string, object> last = rows[limit - 1];
            return Reports.Cursor(GlSql.Col(last, "inv"), GlSql.Col(last, "wh"), GlSql.Col(last, "cus"));
        }

        // 一个分组行；没有按仓库 / 客户分组时对应的编码、名称为 null。纯函数，--selftest 用。
        internal static Dictionary<string, object> Item(Dictionary<string, object> row)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["inv_code"] = Reports.Text(row, "inv");
            item["inv_name"] = Reports.Text(row, "inv_name");
            item["wh_code"] = Reports.Text(row, "wh");
            item["wh_name"] = Reports.Text(row, "wh_name");
            item["cus_code"] = Reports.Text(row, "cus");
            item["cus_name"] = Reports.Text(row, "cus_name");
            Figures(item, row);
            return item;
        }

        // 期初、借方、贷方、期末的数量和金额。
        static void Figures(Dictionary<string, object> map, Dictionary<string, object> row)
        {
            decimal opening = Reports.Qty(row, "opq");
            decimal debit = Reports.Qty(row, "inq");
            decimal credit = Reports.Qty(row, "outq");
            decimal openingAmt = Reports.Qty(row, "opa");
            decimal debitAmt = Reports.Qty(row, "ina");
            decimal creditAmt = Reports.Qty(row, "outa");
            map["opening"] = opening;
            map["in_qty"] = debit;
            map["out_qty"] = credit;
            map["closing"] = opening + debit - credit;
            map["opening_amt"] = ReportsIaBook.Money(openingAmt);
            map["in_amt"] = ReportsIaBook.Money(debitAmt);
            map["out_amt"] = ReportsIaBook.Money(creditAmt);
            map["closing_amt"] = ReportsIaBook.Money(openingAmt + debitAmt - creditAmt);
        }
    }
}
