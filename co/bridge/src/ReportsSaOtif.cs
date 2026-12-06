using System.Collections.Generic;

namespace U8Co
{
    // 销售订单准时交付 sales_otif 的参数。字段名由 ReportsSaReq.Specs 把关，这里只校验取值，登录前抛 400；处理函数里再解析一次。
    internal sealed class SaOtifArgs
    {
        public string DateFrom = "";
        // 空串：不设上限。
        public string DateTo = "";
        public string[] Customers = new string[0];
        public string[] Invs = new string[0];
        // customer、material、none。
        public string Group = "customer";
        // ship 已审核发货单，out 已审核销售出库单。
        public string Basis = "ship";
        public int OverdueLimit = 50;
    }

    // 销售订单准时交付 sales_otif：已审核销售订单行，预发货日期（SO_SODetails.dPreDate）落在 [date_from, date_to] 的，
    // 对照首次发货日统计准时、延迟、足量准时、逾期未发，并列出逾期未发货的订单行（最早到期的在前）。as_of 取登录日期。
    // 口径（首次发货、足量、作废行、无预发货日期的行）见 ReportsSaOtifSql。每个有预发货日期的行恰好落在三类之一：
    // shipped_lines、open_overdue、not_due，所以 lines = shipped_lines + open_overdue + not_due；on_time + late = shipped_lines。
    // group_by=none 时 groups 为空，只有 totals。数据权限：功能 report:sales_otif，客户、部门、业务员、销售类型、存货
    // 都按明细行过滤。只有数量，没有字段遮蔽。读线程，只用 ctx.Conn、登录日期和权限快照。
    internal static class ReportsSaOtif
    {
        internal static readonly string[] GroupNames = new string[] { "customer", "material", "none" };
        internal static readonly string[] BasisNames = new string[] { "ship", "out" };
        // 最多返回的分组数；多查一组判断 truncated。
        const int MaxGroups = 1000;
        static readonly string[] Counts = new string[]
        {
            "lines", "shipped_lines", "on_time", "late", "in_full_on_time", "open_overdue", "not_due"
        };

        internal static SaOtifArgs Parse(Dictionary<string, object> body)
        {
            SaOtifArgs a = new SaOtifArgs();
            a.DateFrom = SaArgs.NeedDate(body, "date_from");
            a.DateTo = GlReq.OptDate(GlReq.Field(body, "date_to"), "date_to");
            SaArgs.Order(a.DateFrom, a.DateTo);
            a.Customers = SaArgs.Codes(body, "customer");
            a.Invs = SaArgs.Codes(body, "inv");
            a.Group = SaArgs.Pick(body, "group_by", "customer", GroupNames);
            a.Basis = SaArgs.Pick(body, "basis", "ship", BasisNames);
            a.OverdueLimit = SaArgs.Int(body, "overdue_limit", 50, 1, 200);
            return a;
        }

        public static ApiResult Run(WorkContext ctx, ReportArgs ignored)
        {
            SaOtifArgs a = Parse(ctx.Item.Body);
            string asOf = ReportsStockSql.DateOr(ctx, "");
            List<object> groups = a.Group == "none" ? new List<object>() : Groups(ctx, a, asOf);
            List<object> tp = new List<object>();
            string totalSql = ReportsPuSql.WithPerm(ReportsSaOtifSql.TotalsSql(a, asOf, tp), ctx, tp);
            Dictionary<string, object> totals = Totals(Rows.One(ctx.Conn, totalSql, tp.ToArray()));
            Dictionary<string, object> body = Reports.Body();
            body["as_of"] = asOf;
            body["date_from"] = a.DateFrom;
            body["date_to"] = a.DateTo.Length > 0 ? a.DateTo : null;
            body["basis"] = a.Basis;
            body["group_by"] = a.Group;
            body["truncated"] = groups.Count > MaxGroups;
            if (groups.Count > MaxGroups)
            {
                groups.RemoveAt(MaxGroups);
            }
            body["groups"] = groups;
            body["totals"] = totals;
            body["overdue"] = Overdue(ctx, a, asOf);
            body["overdue_total"] = totals["open_overdue"];
            return ApiResult.Ok(body);
        }

        static List<object> Groups(WorkContext ctx, SaOtifArgs a, string asOf)
        {
            List<object> ps = new List<object>();
            string sql = ReportsPuSql.WithPerm(ReportsSaOtifSql.GroupSql(a, asOf, ps), ctx, ps);
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, sql, ps.ToArray(), MaxGroups + 1);
            List<object> groups = new List<object>();
            for (int i = 0; i < rows.Count; i++)
            {
                groups.Add(Group(rows[i], a.Group == "customer"));
            }
            return groups;
        }

        static List<object> Overdue(WorkContext ctx, SaOtifArgs a, string asOf)
        {
            List<object> ps = new List<object>();
            string sql = ReportsPuSql.WithPerm(ReportsSaOtifSql.OverdueSql(a, asOf, ps), ctx, ps);
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, sql, ps.ToArray(), a.OverdueLimit);
            List<object> items = new List<object>();
            for (int i = 0; i < rows.Count; i++)
            {
                items.Add(OverdueItem(rows[i]));
            }
            return items;
        }

        // 分组一行：键 + 各计数。
        internal static Dictionary<string, object> Group(Dictionary<string, object> row, bool customer)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            if (customer)
            {
                item["customer_code"] = GlSql.Col(row, "customer_code");
                item["customer_name"] = Reports.Text(row, "customer_name");
            }
            else
            {
                item["inv_code"] = GlSql.Col(row, "inv_code");
                item["inv_name"] = Reports.Text(row, "inv_name");
                item["unit"] = Reports.Text(row, "unit");
            }
            foreach (KeyValuePair<string, object> pair in Counted(row))
            {
                item[pair.Key] = pair.Value;
            }
            return item;
        }

        internal static Dictionary<string, object> Counted(Dictionary<string, object> row)
        {
            Dictionary<string, object> counts = new Dictionary<string, object>();
            for (int i = 0; i < Counts.Length; i++)
            {
                counts[Counts[i]] = GlSql.Int(row, Counts[i]);
            }
            return counts;
        }

        // 合计：各计数，另加预发货日期为空、不进统计的行数 no_due_date。
        internal static Dictionary<string, object> Totals(Dictionary<string, object> row)
        {
            Dictionary<string, object> totals = Counted(row);
            totals["no_due_date"] = GlSql.Int(row, "no_due_date");
            return totals;
        }

        internal static Dictionary<string, object> OverdueItem(Dictionary<string, object> row)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["so_code"] = GlSql.Col(row, "so_code");
            item["so_date"] = Reports.Text(row, "so_date");
            item["customer_name"] = Reports.Text(row, "customer_name");
            item["inv_code"] = GlSql.Col(row, "inv_code");
            item["inv_name"] = Reports.Text(row, "inv_name");
            item["unit"] = Reports.Text(row, "unit");
            item["qty"] = Reports.Qty(row, "qty");
            item["shipped_qty"] = Reports.Qty(row, "shipped_qty");
            item["due_date"] = Reports.Text(row, "due_date");
            item["days_overdue"] = GlSql.Int(row, "days_overdue");
            return item;
        }
    }
}
