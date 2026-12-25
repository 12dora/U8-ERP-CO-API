using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 生产订单明细 mo_lines 的 SQL（ReportsMfgMoLines 用）：订单头 mom_order、订单行 mom_orderdetail、开工完工日期 mom_morder，
    // include_issued 时按订单行合计子件已领数量 mom_moallocate.IssQty（副产品不算）。表名、列名都是这里的常量，编码、日期只进 ? 参数。
    internal static class ReportsMfgMoLinesSql
    {
        internal const string Key = "report:mo_lines";

        const string Cols = "SELECT TOP (?) CONVERT(varchar(23), {D}, 121) AS cursor_date, d.MoId AS mo_id,"
            + " d.MoDId AS line_id, o.MoCode AS mo_code, d.SortSeq AS mo_line,"
            + " CONVERT(varchar(10), o.CreateDate, 23) AS create_date, CONVERT(varchar(10), m.StartDate, 23) AS start_date,"
            + " CONVERT(varchar(10), m.DueDate, 23) AS due_date, d.InvCode AS inv_code, i.cInvName AS inv_name,"
            + " i.cInvStd AS inv_std, u.cComUnitName AS unit, d.MDeptCode AS dept_code, dp.cDepName AS dept_name,"
            + " d.WhCode AS wh_code, w.cWhName AS wh_name, CONVERT(decimal(20, 6), ISNULL(d.Qty, 0)) AS qty,"
            + " CONVERT(decimal(20, 6), ISNULL(d.QualifiedInQty, 0)) AS qualified_in,"
            + " CONVERT(decimal(20, 6), ISNULL(d.DeclaredQty, 0)) AS declared_qty, ISNULL(d.Status, 0) AS status,"
            + " d.MoClass AS mo_class";

        const string Issued = ", (SELECT CONVERT(decimal(20, 6), SUM(ISNULL(a.IssQty, 0))) FROM mom_moallocate a"
            + " WHERE a.MoDId = d.MoDId AND (a.ByproductFlag IS NULL OR a.ByproductFlag = 0)) AS issued_qty";

        // {M} 按开工日期取区间时是内连接（没有开工记录的行不在区间里），按制单日期时左连接。
        const string From = " FROM mom_order o JOIN mom_orderdetail d ON d.MoId = o.MoId"
            + " {M} mom_morder m ON m.MoDId = d.MoDId LEFT JOIN Inventory i ON i.cInvCode = d.InvCode"
            + " LEFT JOIN ComputationUnit u ON u.cComunitCode = i.cComUnitCode"
            + " LEFT JOIN Department dp ON dp.cDepCode = d.MDeptCode LEFT JOIN Warehouse w ON w.cWhCode = d.WhCode";

        // 日期口径对应的列。
        internal static string DateColumn(string dateField)
        {
            return dateField == "start" ? "m.StartDate" : "o.CreateDate";
        }

        // 一页订单行。? 的顺序：TOP、起、止、[过滤]、[游标]、数据权限。
        internal static string Page(MoLinesArgs a, string to, List<object> ps, WorkContext ctx)
        {
            string date = DateColumn(a.DateField);
            ps.Add(a.Limit + 1);
            StringBuilder sql = new StringBuilder(Cols.Replace("{D}", date));
            if (a.IncludeIssued)
            {
                sql.Append(Issued);
            }
            sql.Append(From.Replace("{M}", a.DateField == "start" ? "JOIN" : "LEFT JOIN"));
            sql.Append(" WHERE ").Append(date).Append(" >= CONVERT(date, ?, 23) AND ").Append(date)
                .Append(" < DATEADD(day, 1, CONVERT(date, ?, 23))");
            ps.Add(a.DateFrom);
            ps.Add(to);
            Filter(sql, ps, a);
            After(sql, ps, a.Cursor, date);
            ReportsMfgPerm.Apply(sql, ps, ctx, Key, "d", "d");
            sql.Append(" ORDER BY ").Append(date).Append(", d.MoId, d.MoDId");
            return sql.ToString();
        }

        static void Filter(StringBuilder sql, List<object> ps, MoLinesArgs a)
        {
            if (a.Invs.Length > 0)
            {
                sql.Append(" AND d.InvCode IN (").Append(ReportsMfgDailySql.Marks(a.Invs.Length)).Append(")");
                ps.AddRange(a.Invs);
            }
            ReportsStockSql.Equal(sql, ps, "o.MoCode", a.MoCode);
            ReportsStockSql.Equal(sql, ps, "d.MDeptCode", a.Dept);
            ReportsStockSql.Equal(sql, ps, "d.WhCode", a.Wh);
            sql.Append(ClassFilter(a.MoClass));
            sql.Append(StatusFilter(a.Statuses));
        }

        // mo_class 过滤；取值都是常量，不用参数。
        internal static string ClassFilter(string moClass)
        {
            int at = Array.IndexOf(ReportsMfgMoLines.MoClasses, moClass);
            return at < 0 ? "" : " AND d.MoClass = " + (at + 1).ToString(CultureInfo.InvariantCulture);
        }

        // 订单行 Status：3 已审核（open）、4 已关闭（closed），其余（0、1、2）为 planned。取值都是常量，不用参数。
        internal static string StatusFilter(string[] statuses)
        {
            List<string> codes = new List<string>();
            bool planned = Array.IndexOf(statuses, "planned") >= 0;
            if (planned)
            {
                codes.Add("0, 1, 2");
            }
            if (Array.IndexOf(statuses, "open") >= 0)
            {
                codes.Add("3");
            }
            if (Array.IndexOf(statuses, "closed") >= 0)
            {
                codes.Add("4");
            }
            if (codes.Count == 0)
            {
                return "";
            }
            string list = "d.Status IN (" + string.Join(", ", codes.ToArray()) + ")";
            return planned ? " AND (d.Status IS NULL OR " + list + ")" : " AND " + list;
        }

        // 游标（日期、MoId、MoDId）之后的行。
        static void After(StringBuilder sql, List<object> ps, DescCursor c, string date)
        {
            if (c == null)
            {
                return;
            }
            sql.Append(" AND ").Append(date).Append(" >= CONVERT(datetime, ?, 121) AND (").Append(date)
                .Append(" > CONVERT(datetime, ?, 121) OR d.MoId > ? OR (d.MoId = ? AND d.MoDId > ?))");
            ps.Add(c.Date);
            ps.Add(c.Date);
            ps.Add(c.Ids[0]);
            ps.Add(c.Ids[0]);
            ps.Add(c.Ids[1]);
        }
    }
}
