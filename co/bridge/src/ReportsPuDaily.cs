using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 采购入库日报 purchase_receipts_daily：按日（或按月）× 存货、供应商或仓库（by）汇总采购入库单的数量、无税金额
    // （iPrice，本币）和单据数。缺省只含已审核、非期初的入库行，红字入库数量、金额为负，照实相加。
    // 按供应商、仓库汇总时各行混了不同计量单位，qty 为 null。按日期、分组编码排序；days 是窗口内有入库的日期个数。
    // 数据权限：供应商、仓库（可空）、存货。
    internal static class ReportsPuDaily
    {
        // 每个分组维度：{ by, 分组列, 取出的列, 名称表连接 }。
        static readonly string[][] Dims = new string[][]
        {
            new string[]
            {
                "material", "l.cInvCode", "l.cInvCode inv_code, MAX(i.cInvName) inv_name, MAX(u.cComUnitName) unit",
                " LEFT JOIN Inventory i ON i.cInvCode=l.cInvCode LEFT JOIN ComputationUnit u ON u.cComunitCode=i.cComUnitCode"
            },
            new string[]
            {
                "vendor", "l.cVenCode", "l.cVenCode vendor_code, MAX(v.cVenName) vendor_name",
                " LEFT JOIN Vendor v ON v.cVenCode=l.cVenCode"
            },
            new string[]
            {
                "warehouse", "l.cWhCode", "l.cWhCode wh_code, MAX(w.cWhName) wh_name",
                " LEFT JOIN Warehouse w ON w.cWhCode=l.cWhCode"
            }
        };

        public static ApiResult Run(WorkContext ctx, ReportArgs ignored)
        {
            PuListArgs a = ReportsPuListReq.Daily(ctx.Item.Body);
            string to = ReportsStockSql.DateOr(ctx, a.DateTo);
            SaArgs.Order(a.DateFrom, to);
            List<object> ps = new List<object>();
            string sql = GroupSql(ctx, a, to, ps);
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, sql, ps.ToArray(), a.Limit + 1);
            bool truncated = SaCalc.Cut(rows, a.Limit);
            List<object> items = new List<object>();
            for (int i = 0; i < rows.Count; i++)
            {
                items.Add(Item(rows[i], a.By));
            }
            List<object> dp = new List<object>();
            Dictionary<string, object> days = Rows.One(ctx.Conn, DaysSql(ctx, a, to, dp), dp.ToArray());
            Dictionary<string, object> body = SaCalc.Body(items, truncated);
            body["date_from"] = a.DateFrom;
            body["date_to"] = to;
            body["group_by"] = a.GroupBy;
            body["by"] = a.By;
            body["days"] = GlSql.Int(days, "days");
            return ApiResult.Ok(body);
        }

        // 明细 CTE l（带 cVenCode、cWhCode、cInvCode 三列，数据权限加在 l 上）。
        static string Cte(PuListArgs a, string to, List<object> ps)
        {
            StringBuilder sql = new StringBuilder(";WITH l AS (SELECT h.ID id, CONVERT(date, h.dDate) dt, h.cVenCode cVenCode,")
                .Append(" h.cWhCode cWhCode, d.cInvCode cInvCode, d.iQuantity qty, d.iPrice amount")
                .Append(" FROM RdRecord01 h JOIN rdrecords01 d ON d.ID=h.ID WHERE ").Append(ReportsPuSql.NotOpening);
            if (!a.Unverified)
            {
                sql.Append(" AND ").Append(ReportsPuSql.Handled);
            }
            SaCalc.Between(sql, ps, "h.dDate", a.DateFrom, to);
            SaCalc.In(sql, ps, "h.cVenCode", a.Vendor);
            SaCalc.In(sql, ps, "h.cWhCode", a.Wh);
            SaCalc.In(sql, ps, "d.cInvCode", a.Inv);
            return sql.Append(")").ToString();
        }

        // 参数：CTE 条件…、limit+1、数据权限。
        internal static string GroupSql(WorkContext ctx, PuListArgs a, string to, List<object> ps)
        {
            string[] dim = Dim(a.By);
            string date = a.GroupBy == "month" ? "CONVERT(char(7), l.dt, 23)" : "CONVERT(char(10), l.dt, 23)";
            StringBuilder sql = new StringBuilder(Cte(a, to, ps)).Append(" SELECT TOP (?) ").Append(date).Append(" d, ")
                .Append(dim[2]).Append(", SUM(l.qty) qty, SUM(l.amount) amount, COUNT(DISTINCT l.id) docs FROM l")
                .Append(dim[3]).Append(" WHERE 1=1");
            ps.Add(a.Limit + 1);
            PermHook.Where(sql, ps, ctx, "l");
            return sql.Append(" GROUP BY ").Append(date).Append(", ").Append(dim[1])
                .Append(" ORDER BY ").Append(date).Append(", ").Append(dim[1]).ToString();
        }

        static string DaysSql(WorkContext ctx, PuListArgs a, string to, List<object> ps)
        {
            StringBuilder sql = new StringBuilder(Cte(a, to, ps)).Append(" SELECT COUNT(DISTINCT l.dt) days FROM l WHERE 1=1");
            PermHook.Where(sql, ps, ctx, "l");
            return sql.ToString();
        }

        static string[] Dim(string by)
        {
            return by == "vendor" ? Dims[1] : (by == "warehouse" ? Dims[2] : Dims[0]);
        }

        // 纯函数，--selftest 用。
        internal static Dictionary<string, object> Item(Dictionary<string, object> row, string by)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["date"] = GlSql.Col(row, "d");
            if (by == "material")
            {
                item["inv_code"] = GlSql.Col(row, "inv_code");
                item["inv_name"] = Reports.Text(row, "inv_name");
                item["unit"] = Reports.Text(row, "unit");
            }
            else
            {
                string prefix = by == "vendor" ? "vendor" : "wh";
                item[prefix + "_code"] = Reports.Text(row, prefix + "_code");
                item[prefix + "_name"] = Reports.Text(row, prefix + "_name");
            }
            item["qty"] = by == "material" ? (object)Reports.Qty(row, "qty") : null;
            item["amount"] = GlSql.Money(row, "amount");
            item["docs"] = GlSql.Int(row, "docs");
            return item;
        }
    }
}
