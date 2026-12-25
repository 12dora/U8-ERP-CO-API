using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 生产订单子件明细 mo_allocations 的 SQL（只读）：子件 mom_moallocate 连订单行、订单头；需求日期同库存展望
    // （ReportsStockForecastSql.AllocDate）。已领数量取 U8 记的 IssQty。表名、列名都是这里的常量，编码、日期只进 ? 参数。
    internal static class ReportsMfgAllocSql
    {
        internal const string Key = "report:" + ReportsMfgAlloc.Name;

        // {K} 是翻页用的日期键（不含时间），{A} 是需求日期。demand_until 是游标之后全部结果行里最晚的需求日期。
        const string Cols = "SELECT TOP (?) CONVERT(varchar(23), {K}, 121) AS cursor_date, a.AllocateId AS allocate_id,"
            + " d.MoId AS mo_id, d.MoDId AS line_id, o.MoCode AS mo_code, d.SortSeq AS mo_line, d.MoClass AS mo_class,"
            + " ISNULL(d.Status, 0) AS status, d.InvCode AS inv_code, pi.cInvName AS inv_name, d.MDeptCode AS dept_code,"
            + " dp.cDepName AS dept_name, a.SortSeq AS seq, a.OpSeq AS op_seq, a.InvCode AS comp_code,"
            + " ci.cInvName AS comp_name, ci.cInvStd AS comp_std, u.cComUnitName AS unit, a.WhCode AS wh_code,"
            + " w.cWhName AS wh_name, a.WIPType AS wip_type, CONVERT(varchar(10), {A}, 23) AS demand_date,"
            + " CONVERT(varchar(10), MAX({A}) OVER (), 23) AS demand_until,"
            + " CONVERT(decimal(20, 6), ISNULL(a.Qty, 0)) AS required, CONVERT(decimal(20, 6), ISNULL(a.IssQty, 0)) AS issued,"
            + " CASE WHEN EXISTS (SELECT 1 FROM mom_moallocatesub s WHERE s.AllocateId = a.AllocateId) THEN 1 ELSE 0 END"
            + " AS has_substitutes";

        const string From = " FROM mom_order o JOIN mom_orderdetail d ON d.MoId = o.MoId"
            + " JOIN mom_moallocate a ON a.MoDId = d.MoDId LEFT JOIN mom_morder m ON m.MoDId = d.MoDId"
            + " LEFT JOIN Inventory pi ON pi.cInvCode = d.InvCode LEFT JOIN Inventory ci ON ci.cInvCode = a.InvCode"
            + " LEFT JOIN ComputationUnit u ON u.cComunitCode = ci.cComUnitCode"
            + " LEFT JOIN Department dp ON dp.cDepCode = d.MDeptCode LEFT JOIN Warehouse w ON w.cWhCode = a.WhCode"
            + " WHERE ISNULL(a.ByproductFlag, 0) = 0";

        const string StillOpen = " AND ISNULL(d.Status, 0) <> 4 AND ISNULL(a.Qty, 0) > ISNULL(a.IssQty, 0)";

        internal static string DateColumn(string dateField)
        {
            return dateField == "demand" ? ReportsStockForecastSql.AllocDate : ReportsMfgMoLinesSql.DateColumn(dateField);
        }

        // after 之后的 top 行。
        internal static string Page(MoAllocArgs a, DescCursor after, int top, List<object> ps, WorkContext ctx)
        {
            string date = DateColumn(a.DateField);
            string key = "CONVERT(datetime, CONVERT(date, " + date + "))";
            ps.Add(top);
            StringBuilder sql = new StringBuilder(Cols.Replace("{K}", key).Replace("{A}", ReportsStockForecastSql.AllocDate));
            sql.Append(From);
            Dates(sql, ps, a, date);
            Filter(sql, ps, a);
            if (after != null)
            {
                sql.Append(" AND (").Append(key).Append(" > CONVERT(datetime, ?, 121) OR (").Append(key)
                    .Append(" = CONVERT(datetime, ?, 121) AND a.AllocateId > ?))");
                ps.Add(after.Date);
                ps.Add(after.Date);
                ps.Add(after.Ids[0]);
            }
            ReportsMfgPerm.Apply(sql, ps, ctx, Key, "d", "d");
            ReportsMfgPerm.ApplyComponent(sql, ps, ctx, Key, "a");
            sql.Append(" ORDER BY ").Append(key).Append(", a.AllocateId");
            return sql.ToString();
        }

        // 没有该日期的行（按开工日期时没有开工记录）不在结果里。
        static void Dates(StringBuilder sql, List<object> ps, MoAllocArgs a, string date)
        {
            sql.Append(" AND ").Append(date).Append(" IS NOT NULL");
            if (a.DateFrom.Length > 0)
            {
                sql.Append(" AND ").Append(date).Append(" >= CONVERT(date, ?, 23)");
                ps.Add(a.DateFrom);
            }
            if (a.DateTo.Length > 0)
            {
                sql.Append(" AND ").Append(date).Append(" < DATEADD(day, 1, CONVERT(date, ?, 23))");
                ps.Add(a.DateTo);
            }
        }

        static void Filter(StringBuilder sql, List<object> ps, MoAllocArgs a)
        {
            In(sql, ps, "d.InvCode", a.Invs);
            In(sql, ps, "a.InvCode", a.Comps);
            ReportsStockSql.Equal(sql, ps, "o.MoCode", a.MoCode);
            ReportsStockSql.Equal(sql, ps, "d.MDeptCode", a.Dept);
            ReportsStockSql.Equal(sql, ps, "a.WhCode", a.Wh);
            sql.Append(ReportsMfgMoLinesSql.ClassFilter(a.MoClass));
            sql.Append(ReportsMfgMoLinesSql.StatusFilter(a.Statuses));
            if (a.OnlyOpen || a.OnlyShort)
            {
                sql.Append(StillOpen);
            }
        }

        static void In(StringBuilder sql, List<object> ps, string column, string[] codes)
        {
            if (codes.Length > 0)
            {
                sql.Append(" AND ").Append(column).Append(" IN (").Append(ReportsMfgDailySql.Marks(codes.Length)).Append(")");
                ps.AddRange(codes);
            }
        }
    }
}
