using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 销售订单准时交付的 SQL（ReportsSaOtif 用）。明细是已审核销售订单（表头 cVerifier 非空）里数量大于 0 的行，
    // 预发货日期 SO_SODetails.dPreDate 落在窗口内；预发货日期为空的行按订单日期落在窗口内的计入 no_due_date，不进其他计数。
    // 首次发货（basis=ship）取挂在该订单行（DispatchLists.iSOsID）上的已审核（cVerifier 非空）、非退货（bReturnFlag）、非期初（bFirst）、
    // 数量大于 0 的发货单行；basis=out 取已审核（cHandler 非空）、数量大于 0 的销售出库单行（来源发货单非退货），经出库行的发货单行
    // （rdrecords32.iDLsID → DispatchLists.iSOsID）挂到订单行。红字、退货行不算发货。首次发货日 = 这些单据里最早的日期。
    // 三类互斥：有首次发货 shipped；没有且预发货日早于 as_of 为 overdue，不早于为 not_due。
    // in_full_on_time：预发货日（含）之前这些单据的累计数量不少于订单行数量（主计量单位）。
    // 表头或行有关闭人且从未发货的行视为作废，不进明细。逾期明细的 shipped_qty 是订单行上的累计列（含未审核单据）。
    // 表名、列名只来自本文件常量，取值一律走 ? 参数；数据权限条件加在外层 l 上（ReportsPuSql.WithPerm）。
    internal static class ReportsSaOtifSql
    {
        // 截至预发货日期的数量 oq 在单据行上先算好：SQL Server 不允许聚合式里同时出现外层列（d.dPreDate）和内层列。
        const string Ship = "SELECT CONVERT(date, a.dDate) dt,"
            + " CASE WHEN CONVERT(date, a.dDate)<=CONVERT(date, d.dPreDate) THEN b.iQuantity ELSE 0 END oq FROM DispatchLists b"
            + " JOIN DispatchList a ON a.DLID=b.DLID WHERE b.iSOsID=d.iSOsID AND ISNULL(a.bReturnFlag, 0)=0"
            + " AND ISNULL(a.bFirst, 0)=0 AND b.iQuantity>0 AND NULLIF(LTRIM(RTRIM(a.cVerifier)), N'') IS NOT NULL";

        const string Out = "SELECT CONVERT(date, r.dDate) dt,"
            + " CASE WHEN CONVERT(date, r.dDate)<=CONVERT(date, d.dPreDate) THEN s.iQuantity ELSE 0 END oq FROM rdrecords32 s"
            + " JOIN rdrecord32 r ON r.ID=s.ID JOIN DispatchLists b ON b.iDLsID=s.iDLsID"
            + " JOIN DispatchList a ON a.DLID=b.DLID AND ISNULL(a.bReturnFlag, 0)=0"
            + " WHERE b.iSOsID=d.iSOsID AND s.iQuantity>0 AND NULLIF(LTRIM(RTRIM(r.cHandler)), N'') IS NOT NULL";

        // 参数：as_of, 窗口…, 过滤…。{COL} 是订单行上的累计列，{SHIP} 是首次发货的单据行，{WINDOW} 是日期窗口。
        const string Cte = ";WITH l AS (SELECT h.cSOCode so_code, CONVERT(date, h.dDate) so_date, h.cCusCode cCusCode,"
            + " h.cDepCode cDepCode, h.cPersonCode cPersonCode, h.cSTCode cSTCode, d.cInvCode cInvCode, d.iSOsID line_id,"
            + " d.iQuantity qty, ISNULL(d.{COL}, 0) shipped_qty, CONVERT(date, d.dPreDate) due,"
            + " CASE WHEN d.dPreDate IS NULL THEN 0 ELSE 1 END dated,"
            + " CASE WHEN d.dPreDate IS NOT NULL AND f.fs IS NOT NULL THEN 1 ELSE 0 END shipped,"
            + " CASE WHEN f.fs<=CONVERT(date, d.dPreDate) THEN 1 ELSE 0 END on_time,"
            + " CASE WHEN f.fs>CONVERT(date, d.dPreDate) THEN 1 ELSE 0 END late,"
            + " CASE WHEN d.dPreDate IS NOT NULL AND f.fs IS NOT NULL AND f.qd>=d.iQuantity THEN 1 ELSE 0 END in_full,"
            + " CASE WHEN f.fs IS NULL AND d.dPreDate<o.asof THEN 1 ELSE 0 END overdue,"
            + " CASE WHEN f.fs IS NULL AND d.dPreDate>=o.asof THEN 1 ELSE 0 END not_due,"
            + " DATEDIFF(day, d.dPreDate, o.asof) days_over"
            + " FROM SO_SOMain h JOIN SO_SODetails d ON d.ID=h.ID"
            + " CROSS JOIN (SELECT CONVERT(date, ?, 23) asof) o"
            + " CROSS APPLY (SELECT CASE WHEN NULLIF(LTRIM(RTRIM(h.cCloser)), N'') IS NOT NULL"
            + " OR NULLIF(LTRIM(RTRIM(d.cSCloser)), N'') IS NOT NULL THEN 1 ELSE 0 END closed) c"
            + " OUTER APPLY (SELECT MIN(t.dt) fs, SUM(t.oq) qd"
            + " FROM ({SHIP}) t) f"
            + " WHERE NULLIF(LTRIM(RTRIM(h.cVerifier)), N'') IS NOT NULL AND d.iQuantity>0{WINDOW}{FILTER}"
            + " AND (c.closed=0 OR f.fs IS NOT NULL))";

        const string Measures = " SUM(l.dated) lines, SUM(l.shipped) shipped_lines, SUM(l.on_time) on_time, SUM(l.late) late,"
            + " SUM(l.in_full) in_full_on_time, SUM(l.overdue) open_overdue, SUM(l.not_due) not_due";

        // 分组最多取 1001 组（常量；多取的一组只用来判断是否截断），按订单行数从多到少。
        const string Grouped = " SELECT TOP 1001 {KEYS}," + Measures + " FROM l{JOINS} WHERE l.dated=1{PERM}"
            + " GROUP BY {GROUP} ORDER BY COUNT(*) DESC, {GROUP}";

        const string Totals = " SELECT" + Measures + ", SUM(1-l.dated) no_due_date FROM l WHERE 1=1{PERM}";

        // 参数：（CTE 的）…| limit | 数据权限。
        const string Overdue = " SELECT TOP (?) l.so_code, CONVERT(varchar(10), l.so_date, 23) so_date, cu.cCusName customer_name,"
            + " l.cInvCode inv_code, i.cInvName inv_name, u.cComUnitName unit, l.qty, l.shipped_qty,"
            + " CONVERT(varchar(10), l.due, 23) due_date, l.days_over days_overdue"
            + " FROM l LEFT JOIN Customer cu ON cu.cCusCode=l.cCusCode LEFT JOIN Inventory i ON i.cInvCode=l.cInvCode"
            + " LEFT JOIN ComputationUnit u ON u.cComunitCode=i.cComUnitCode WHERE l.overdue=1{PERM}"
            + " ORDER BY l.due, l.so_code, l.line_id";

        const string CusJoin = " LEFT JOIN Customer cu ON cu.cCusCode=l.cCusCode";
        const string InvJoin = " LEFT JOIN Inventory i ON i.cInvCode=l.cInvCode"
            + " LEFT JOIN ComputationUnit u ON u.cComunitCode=i.cComUnitCode";

        internal static string TotalsSql(SaOtifArgs a, string asOf, List<object> ps)
        {
            return Head(a, asOf, ps, true) + Totals;
        }

        // group_by 为 none 时没有分组；调用方先判断。
        internal static string GroupSql(SaOtifArgs a, string asOf, List<object> ps)
        {
            bool customer = a.Group == "customer";
            string keys = customer
                ? "l.cCusCode customer_code, MAX(cu.cCusName) customer_name"
                : "l.cInvCode inv_code, MAX(i.cInvName) inv_name, MAX(u.cComUnitName) unit";
            string by = customer ? "l.cCusCode" : "l.cInvCode";
            return Head(a, asOf, ps, false) + Grouped.Replace("{KEYS}", keys).Replace("{JOINS}", customer ? CusJoin : InvJoin)
                .Replace("{GROUP}", by);
        }

        internal static string OverdueSql(SaOtifArgs a, string asOf, List<object> ps)
        {
            string sql = Head(a, asOf, ps, false);
            ps.Add(a.OverdueLimit);
            return sql + Overdue;
        }

        // noDue：窗口另收预发货日期为空的行（只有合计要数 no_due_date；分组和逾期明细本来就不含这些行）。
        static string Head(SaOtifArgs a, string asOf, List<object> ps, bool noDue)
        {
            ps.Add(asOf);
            string window = Window(a, ps, noDue);
            StringBuilder filter = new StringBuilder();
            SaCalc.In(filter, ps, "h.cCusCode", a.Customers);
            SaCalc.In(filter, ps, "d.cInvCode", a.Invs);
            return Cte.Replace("{COL}", a.Basis == "out" ? "foutquantity" : "iFHQuantity")
                .Replace("{SHIP}", a.Basis == "out" ? Out : Ship).Replace("{WINDOW}", window)
                .Replace("{FILTER}", filter.ToString());
        }

        // 预发货日期在窗口内；noDue 时另收预发货日期为空而订单日期在窗口内的行（只计入 no_due_date）。
        static string Window(SaOtifArgs a, List<object> ps, bool noDue)
        {
            StringBuilder sb = new StringBuilder(" AND (d.dPreDate>=CONVERT(date, ?, 23)");
            ps.Add(a.DateFrom);
            Upper(sb, ps, "d.dPreDate", a.DateTo);
            if (noDue)
            {
                sb.Append(" OR d.dPreDate IS NULL AND h.dDate>=CONVERT(date, ?, 23)");
                ps.Add(a.DateFrom);
                Upper(sb, ps, "h.dDate", a.DateTo);
            }
            sb.Append(")");
            return sb.ToString();
        }

        static void Upper(StringBuilder sb, List<object> ps, string column, string to)
        {
            if (to.Length > 0)
            {
                sb.Append(" AND ").Append(column).Append("<DATEADD(day, 1, CONVERT(date, ?, 23))");
                ps.Add(to);
            }
        }
    }
}
