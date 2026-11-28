using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 完工产品成本明细 cost_finished、在产品成本明细 cost_wip：成本管理（CA）成本计算结果，长表——每个会计期间、
    // 成本核算对象、批号、成本项目一行；by=element 时按成本要素汇总。取 U8「完工产品成本明细表」「在产品成本明细表」
    // 默认显示（不还原、含变动与固定）的口径。keyset 分页；totals 是全部符合条件的行，只在第一页（没带 after）计算和返回。
    // 没算过成本的期间没有行。
    // 数据权限：存货（成本核算对象的产品）。只用 ctx.Conn，登录子系统 GL。
    internal static class ReportsCaDetail
    {
        // 合计按成本要素分组，要素个数很少。
        const int MaxElements = 100;

        public static ApiResult Finished(WorkContext ctx, ReportArgs a)
        {
            return Run(ctx, false);
        }

        public static ApiResult Wip(WorkContext ctx, ReportArgs a)
        {
            return Run(ctx, true);
        }

        static ApiResult Run(WorkContext ctx, bool wip)
        {
            CaDetailArgs q = ReportsCaDetailReq.Parse(ctx.Item.Body);
            // 数据权限：存货。
            CaDetailQuery query = new CaDetailQuery(q, wip,
                delegate(StringBuilder sql, List<object> ps) { PermHook.Where(sql, ps, ctx, "r"); });
            List<Dictionary<string, object>> rows = Collect(query,
                delegate(CaStatement s, int take) { return Rows.Query(ctx.Conn, s.Sql, s.Args, take); });
            List<object> items = new List<object>();
            for (int i = 0; i < rows.Count && i < q.Limit; i++)
            {
                items.Add(Item(rows[i], wip, q.ByElement));
            }
            Dictionary<string, object> body = Reports.Body();
            body["fiscal_year"] = q.Year;
            body["period_from"] = q.From;
            body["period_to"] = q.To;
            body["by"] = q.ByElement ? "element" : "item";
            body["include_zero"] = q.IncludeZero;
            body["items"] = items;
            body["next"] = rows.Count > q.Limit ? Next(rows[q.Limit - 1], q.ByElement) : null;
            if (WantsTotals(q))
            {
                PutTotals(body, ctx, query);
            }
            return ApiResult.Ok(body);
        }

        // 合计要扫整个过滤范围，只在第一页算；后面的页不带 totals、element_names。纯函数，--selftest 用。
        internal static bool WantsTotals(CaDetailArgs q)
        {
            return q.After == null;
        }

        static void PutTotals(Dictionary<string, object> body, WorkContext ctx, CaDetailQuery q)
        {
            Dictionary<string, object> totals = Totals(ctx.Conn, q);
            body["totals"] = totals;
            body["element_names"] = ElementNames(ctx, totals);
        }

        // 从游标所在期间起逐个期间取（每段按聚集索引定位），凑够 limit+1 行为止。fetch 执行一条语句。--selftest 用。
        internal static List<Dictionary<string, object>> Collect(CaDetailQuery q,
            Func<CaStatement, int, List<Dictionary<string, object>>> fetch)
        {
            CaDetailArgs a = q.Args;
            int period = a.After == null ? a.Year * 100 + a.From : a.After.Period;
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            for (; period <= a.Year * 100 + a.To && rows.Count <= a.Limit; period++)
            {
                int take = a.Limit + 1 - rows.Count;
                CaDetailCursor after = a.After != null && a.After.Period == period ? a.After : null;
                rows.AddRange(fetch(ReportsCaDetailSql.Page(q, period, after, take), take));
            }
            return rows;
        }

        // 一行。纯函数，--selftest 用。
        internal static Dictionary<string, object> Item(Dictionary<string, object> row, bool wip, bool byElement)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["period"] = ReportsAcctCost.PeriodText(GlSql.Int(row, "per"));
            item["object_id"] = GlSql.Int(row, "obj");
            item["batch"] = Reports.Text(row, "batch");
            item["cost_center"] = Reports.Text(row, "cc");
            item["cost_center_name"] = Reports.Text(row, "cc_name");
            item["inv_code"] = Reports.Text(row, "inv_code");
            item["inv_name"] = Reports.Text(row, "inv_name");
            item["unit"] = Reports.Text(row, "unit");
            string mo = Reports.Text(row, "mo_code");
            item["mo_code"] = mo;
            item["mo_line"] = mo == null ? null : (object)GlSql.Int(row, "mo_line");
            item["element"] = GlSql.Col(row, "typ");
            if (!byElement)
            {
                item["item_code"] = Reports.Text(row, "item_code");
                item["item_name"] = Reports.Text(row, "item_name");
            }
            if (wip)
            {
                PutWip(item, row);
            }
            else
            {
                PutFinished(item, row);
            }
            return item;
        }

        static void PutFinished(Dictionary<string, object> item, Dictionary<string, object> row)
        {
            item["fin_qty"] = Reports.Qty(row, "fin_qty");
            item["fin_amt"] = GlSql.Money(row, "fin_amt");
            item["unit_amt"] = ReportsStockSql.OptQty(row, "unit_amt");
            item["adj_amt"] = GlSql.Money(row, "adj_amt");
        }

        static void PutWip(Dictionary<string, object> item, Dictionary<string, object> row)
        {
            item["wip_amt"] = GlSql.Money(row, "wip_amt");
            for (int i = 0; i < ReportsCaDetailSql.Head.Length; i++)
            {
                string name = ReportsCaDetailSql.Head[i][0];
                item[name] = ReportsStockSql.OptQty(row, name);
            }
        }

        // 下一页游标取本页最后一行；批号和项目编码原样带回（不去空格）。
        internal static string Next(Dictionary<string, object> row, bool byElement)
        {
            CaDetailCursor c = new CaDetailCursor();
            c.Period = GlSql.Int(row, "per");
            c.ObjectId = GlSql.Int(row, "obj");
            c.Batch = Raw(row, "batch") ?? "";
            c.Item = Raw(row, "item_id");
            c.Element = GlSql.Int(row, "typ");
            return ReportsCaDetailReq.Cursor(c, byElement);
        }

        static string Raw(Dictionary<string, object> row, string name)
        {
            object value;
            return row.TryGetValue(name, out value) ? value as string : null;
        }

        static Dictionary<string, object> Totals(object conn, CaDetailQuery q)
        {
            CaStatement amounts = ReportsCaDetailSql.Amounts(q);
            CaStatement quantity = ReportsCaDetailSql.Quantity(q);
            return Fold(Rows.Query(conn, amounts.Sql, amounts.Args, MaxElements),
                Rows.One(conn, quantity.Sql, quantity.Args), q.Wip, q.Args.ByElement);
        }

        // 按成本要素的合计行折成 totals。金额先按原值相加再舍入到分。纯函数，--selftest 用。
        internal static Dictionary<string, object> Fold(List<Dictionary<string, object>> rows,
            Dictionary<string, object> quantity, bool wip, bool byElement)
        {
            int count = 0;
            decimal amount = 0m;
            decimal adjust = 0m;
            Dictionary<string, object> elements = new Dictionary<string, object>();
            for (int i = 0; i < rows.Count; i++)
            {
                count += GlSql.Int(rows[i], byElement ? "grp" : "n");
                decimal one = Reports.Qty(rows[i], "amt");
                amount += one;
                adjust += Reports.Qty(rows[i], "adj");
                elements[GlSql.Col(rows[i], "typ")] = Cents(one);
            }
            Dictionary<string, object> totals = new Dictionary<string, object>();
            totals["count"] = count;
            totals[wip ? "wip_qty" : "fin_qty"] = Reports.Qty(quantity, "qty");
            totals[wip ? "wip_amt" : "fin_amt"] = Cents(amount);
            if (!wip)
            {
                totals["adj_amt"] = Cents(adjust);
            }
            totals["elements"] = elements;
            return totals;
        }

        static decimal Cents(decimal value)
        {
            return decimal.Round(value, 2, MidpointRounding.AwayFromZero);
        }

        // 合计里出现的成本要素编码 → 名称（同 cost_unit 的 element_names）。
        static Dictionary<string, object> ElementNames(WorkContext ctx, Dictionary<string, object> totals)
        {
            Dictionary<string, object> names = new Dictionary<string, object>();
            foreach (string code in ((Dictionary<string, object>)totals["elements"]).Keys)
            {
                names[code] = null;
            }
            if (names.Count > 0)
            {
                ReportsAcctCost.FillNames(ctx, names);
            }
            return names;
        }
    }
}
