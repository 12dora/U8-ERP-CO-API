using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售毛利分析 sales_margin：销售发票的收入对存货核算的销售出库成本，按 customer、inventory、department、person 分组（group_by）。
    // 收入、成本的口径见 ReportsSalesMarginSql：无税本币金额；成本经发票行 → 发货单行 → 销售出库单行 → 存货核算明细账取，按数量分摊。
    // 没有取到成本的发票行（没有发货单或出库单、出库行未记账）成本为空，不进毛利：
    // amount（无税）、amount_tax（含税）是收入；costed_amount 是取到成本的那部分收入，gross = costed_amount − cogs，
    // gross_pct = gross ÷ costed_amount × 100；uncosted_lines、uncosted_amount 是没取到成本的行数和收入，complete 为 true 表示这一组没有这样的行。
    // 一组没有一行取到成本时 cogs、gross、gross_pct 为 null。字段权限会遮金额时按分组键排序，不按收入排。
    // 分组结果最多这么多组（超过时 400，请缩小范围）；items 只截前 limit 组，totals 覆盖全部组。只读，不调用 U8 组件。
    internal static class ReportsSalesMargin
    {
        const int MaxRows = 20000;

        public static ApiResult Run(WorkContext ctx, ReportArgs ignored)
        {
            SalesMarginArgs a = ReportsSalesMarginReq.Parse(ctx.Item.Body);
            string to = ReportsStockSql.DateOr(ctx, a.DateTo);
            Range(a.DateFrom, to);
            bool amountOrder = !PermMask.WillMaskAmounts(ctx);
            List<object> ps = new List<object>();
            string sql = ReportsSalesMarginSql.Build(ctx, a, to, amountOrder, ps);
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, sql, ps.ToArray(), MaxRows + 1);
            if (rows.Count > MaxRows)
            {
                throw GlReq.Bad("分组结果过多，请用 group_by、customer、inv 等缩小范围");
            }
            Sums total = new Sums();
            List<object> items = new List<object>();
            int groups = Fold(rows, a, items, total);
            Dictionary<string, object> body = Reports.Body();
            body["date_from"] = a.DateFrom;
            body["date_to"] = to;
            body["group_by"] = a.GroupBy;
            body["include_unverified"] = a.Unverified;
            body["count"] = items.Count;
            body["groups"] = groups;
            body["truncated"] = groups > a.Limit;
            body["items"] = items;
            body["totals"] = total.ToMap();
            return ApiResult.Ok(body);
        }

        // 把分组行折成 items（最多 limit 组）和全部合计，返回分组数。
        // 不分组时没有符合的发票行也会返回一行全零的汇总，不算一组。
        internal static int Fold(List<Dictionary<string, object>> rows, SalesMarginArgs a, List<object> items, Sums total)
        {
            int groups = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                Sums sums = Sums.Of(rows[i]);
                if (sums.Lines == 0)
                {
                    continue;
                }
                total.Add(sums);
                if (groups < a.Limit)
                {
                    items.Add(Item(rows[i], a.GroupBy, sums));
                }
                groups++;
            }
            return groups;
        }

        // 起止日期（date_to 缺省取登录日期）：格式 yyyy-MM-dd，起不晚于止。
        static void Range(string from, string to)
        {
            DateTime day;
            if (!DateTime.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                throw GlReq.Bad("缺少有效的登录日期 date（yyyy-MM-dd）", "date");
            }
            SaArgs.Order(from, to);
        }

        static Dictionary<string, object> Item(Dictionary<string, object> row, string[] groupBy, Sums sums)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            for (int i = 0; i < groupBy.Length; i++)
            {
                string dim = groupBy[i];
                item[dim + "_code"] = GlSql.Col(row, "k_" + dim);
                item[dim + "_name"] = Reports.Text(row, dim + "_name");
                if (dim == "inventory")
                {
                    item["inventory_std"] = Reports.Text(row, "inventory_std");
                    item["unit"] = Reports.Text(row, "unit");
                }
            }
            foreach (KeyValuePair<string, object> pair in sums.ToMap())
            {
                item[pair.Key] = pair.Value;
            }
            return item;
        }

        // 一组（或全部）的合计。
        internal sealed class Sums
        {
            public int Lines;
            public int CostedLines;
            public decimal Qty;
            public decimal Revenue;
            public decimal RevenueTax;
            public decimal CostedRevenue;
            public decimal Cogs;

            public static Sums Of(Dictionary<string, object> row)
            {
                Sums s = new Sums();
                s.Lines = GlSql.Int(row, "lines");
                s.CostedLines = GlSql.Int(row, "costed_lines");
                s.Qty = Reports.Qty(row, "qty");
                s.Revenue = Reports.Qty(row, "rev");
                s.RevenueTax = Reports.Qty(row, "rev_tax");
                s.CostedRevenue = Reports.Qty(row, "crev");
                s.Cogs = Reports.Qty(row, "cogs");
                return s;
            }

            public void Add(Sums other)
            {
                Lines += other.Lines;
                CostedLines += other.CostedLines;
                Qty += other.Qty;
                Revenue += other.Revenue;
                RevenueTax += other.RevenueTax;
                CostedRevenue += other.CostedRevenue;
                Cogs += other.Cogs;
            }

            public Dictionary<string, object> ToMap()
            {
                Dictionary<string, object> map = new Dictionary<string, object>();
                bool costed = CostedLines > 0;
                decimal amount = decimal.Round(Revenue, 2, MidpointRounding.AwayFromZero);
                decimal costedRevenue = decimal.Round(CostedRevenue, 2, MidpointRounding.AwayFromZero);
                decimal cogs = decimal.Round(Cogs, 2, MidpointRounding.AwayFromZero);
                map["lines"] = Lines;
                map["qty"] = Qty;
                map["amount"] = amount;
                map["amount_tax"] = decimal.Round(RevenueTax, 2, MidpointRounding.AwayFromZero);
                map["costed_amount"] = costedRevenue;
                map["cogs"] = costed ? (object)cogs : null;
                map["gross"] = costed ? (object)(costedRevenue - cogs) : null;
                map["gross_pct"] = costed && costedRevenue != 0m
                    ? (object)decimal.Round((costedRevenue - cogs) * 100m / costedRevenue, 2, MidpointRounding.AwayFromZero) : null;
                map["uncosted_lines"] = Lines - CostedLines;
                // 取整后相减，保证 amount = costed_amount + uncosted_amount。
                map["uncosted_amount"] = amount - costedRevenue;
                map["complete"] = Lines == CostedLines;
                return map;
            }
        }
    }
}
