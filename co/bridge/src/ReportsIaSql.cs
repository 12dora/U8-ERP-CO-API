using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 存货核算账表的 SQL。全是常量，调用方的值只进 ? 参数。条件按 (iYear, iMonth) 走索引。
    // 明细账 IA_Subsidiary 只存已记账的行；iMonth=0 是年初行，其中期初结存（cVouType=34）就是年初数，
    // 期初暂估单（33）已含在结存里，累计时不能再加。数量、金额按 iAIn* / iAOut* 取，与收发标志无关。
    // 发出商品账 IA_EnSubsidiary 的年初行（iMonth=0）只有借方（iAInQuantity / iAInPrice）是年初余额，
    // 同一行上的贷方列不是本年发出，不扣减（按此口径各年期末与下年年初一致）。
    internal static class ReportsIaSql
    {
        // 参数：行数、年度、起始期间、截止期间，再接游标和过滤条件。
        internal const string BookRows = "SELECT TOP (?) s.AutoID line_id, s.iMonth period,"
            + " CONVERT(varchar(10), s.dVouDate, 23) dt, CONVERT(varchar(23), s.dVouDate, 121) ts, s.cVouType vt,"
            + " s.cVouCode code, s.cInvCode inv, i.cInvName inv_name, s.cWhCode wh, w.cWhName wh_name, s.cBatchia batch,"
            + " s.cBusType bus_type, CONVERT(decimal(28,6), s.iAInQuantity) in_qty,"
            + " CONVERT(decimal(28,6), s.iAOutQuantity) out_qty, CONVERT(decimal(28,4), s.iAInPrice) in_amt,"
            + " CONVERT(decimal(28,4), s.iAOutPrice) out_amt,"
            + " CONVERT(decimal(28,6), CASE WHEN s.bRdFlag=1 THEN s.iInCost ELSE s.iOutCost END) unit_cost, s.cPZID pz_id"
            + " FROM IA_Subsidiary s LEFT JOIN Inventory i ON i.cInvCode=s.cInvCode"
            + " LEFT JOIN Warehouse w ON w.cWhCode=s.cWhCode WHERE s.iYear=? AND s.iMonth BETWEEN ? AND ?";
        internal const string BookOrder = " ORDER BY s.iMonth, s.dVouDate, s.AutoID";

        // 参数：年度、起始期间、截止期间，再接附加条件和过滤条件。
        internal const string BookSum = "SELECT COUNT(*) n,"
            + " CONVERT(decimal(28,6), ISNULL(SUM(ISNULL(s.iAInQuantity,0)),0)) in_qty,"
            + " CONVERT(decimal(28,6), ISNULL(SUM(ISNULL(s.iAOutQuantity,0)),0)) out_qty,"
            + " CONVERT(decimal(28,4), ISNULL(SUM(ISNULL(s.iAInPrice,0)),0)) in_amt,"
            + " CONVERT(decimal(28,4), ISNULL(SUM(ISNULL(s.iAOutPrice,0)),0)) out_amt"
            + " FROM IA_Subsidiary s WHERE s.iYear=? AND s.iMonth BETWEEN ? AND ?";

        // 期初累计时去掉年初行里的期初暂估单。
        internal const string NoOpeningEstimate = " AND (s.iMonth>0 OR s.cVouType IS NULL OR s.cVouType<>N'33')";

        // 游标之后的行。有单据日期的参数：期间、期间、日期、日期、AutoID；没有日期的（排在该期间最前）：期间、期间、AutoID。
        const string AfterDated = " AND (s.iMonth>? OR (s.iMonth=? AND (s.dVouDate>CONVERT(datetime, ?, 121)"
            + " OR (s.dVouDate=CONVERT(datetime, ?, 121) AND s.AutoID>?))))";
        const string AfterUndated = " AND (s.iMonth>? OR (s.iMonth=? AND (s.dVouDate IS NOT NULL OR s.AutoID>?)))";

        // 游标及之前的行，参数顺序同上。
        const string UpToDated = " AND (s.iMonth<? OR (s.iMonth=? AND (s.dVouDate IS NULL"
            + " OR s.dVouDate<CONVERT(datetime, ?, 121) OR (s.dVouDate=CONVERT(datetime, ?, 121) AND s.AutoID<=?))))";
        const string UpToUndated = " AND (s.iMonth<? OR (s.iMonth=? AND s.dVouDate IS NULL AND s.AutoID<=?))";

        // 发出商品汇总的分组。{WH}、{CUS} 是分组列或空串常量，{WHG}、{CUSG} 是对应的 GROUP BY 项（常量不能分组）。
        // 参数：起始期间 × 6、年度、截止期间，再接过滤条件。
        const string EnGroup = "SELECT ISNULL(e.cInvCode, N'') inv, {WH} wh, {CUS} cus,"
            + " SUM(CASE WHEN e.iMonth=0 THEN ISNULL(e.iAInQuantity,0) WHEN e.iMonth<?"
            + " THEN ISNULL(e.iAInQuantity,0)-ISNULL(e.iAOutQuantity,0) ELSE 0 END) opq,"
            + " SUM(CASE WHEN e.iMonth>=? THEN ISNULL(e.iAInQuantity,0) ELSE 0 END) inq,"
            + " SUM(CASE WHEN e.iMonth>=? THEN ISNULL(e.iAOutQuantity,0) ELSE 0 END) outq,"
            + " SUM(CASE WHEN e.iMonth=0 THEN ISNULL(e.iAInPrice,0) WHEN e.iMonth<?"
            + " THEN ISNULL(e.iAInPrice,0)-ISNULL(e.iAOutPrice,0) ELSE 0 END) opa,"
            + " SUM(CASE WHEN e.iMonth>=? THEN ISNULL(e.iAInPrice,0) ELSE 0 END) ina,"
            + " SUM(CASE WHEN e.iMonth>=? THEN ISNULL(e.iAOutPrice,0) ELSE 0 END) outa"
            + " FROM IA_EnSubsidiary e WHERE e.iYear=? AND e.iMonth<=?{FILTER} GROUP BY ISNULL(e.cInvCode, N''){WHG}{CUSG}";

        const string EnColumns = " CONVERT(decimal(28,6), {S}(g.opq){Z}) opq, CONVERT(decimal(28,6), {S}(g.inq){Z}) inq,"
            + " CONVERT(decimal(28,6), {S}(g.outq){Z}) outq, CONVERT(decimal(28,4), {S}(g.opa){Z}) opa,"
            + " CONVERT(decimal(28,4), {S}(g.ina){Z}) ina, CONVERT(decimal(28,4), {S}(g.outa){Z}) outa";

        // 全零的行不列。金额会被字段权限遮掉时只按数量判断，行的取舍不反映金额。
        const string NonZeroQty = " AND (g.opq<>0 OR g.inq<>0 OR g.outq<>0)";
        const string NonZeroAll = " AND (g.opq<>0 OR g.inq<>0 OR g.outq<>0 OR g.opa<>0 OR g.ina<>0 OR g.outa<>0)";
        internal const string EnAfter = " AND (g.inv>? OR (g.inv=? AND g.wh>?) OR (g.inv=? AND g.wh=? AND g.cus>?))";
        internal const string EnOrder = " ORDER BY g.inv, g.wh, g.cus";

        // 存货核算选项「销售成本核算方式」。
        internal const string SaleCostingSql = "SELECT TOP 1 cValue v FROM AccInformation WHERE cSysID=N'IA' AND cName=N'bSaleType'";

        internal const string InvSql = "SELECT i.cInvName inv_name, i.cInvStd inv_std FROM Inventory i WHERE i.cInvCode=?";

        // 明细账、流水账的过滤：存货、仓库、批次、单据类型、单据日期，最后是数据权限（存货、仓库）。
        internal static void BookFilter(StringBuilder sql, List<object> ps, WorkContext ctx, IaReportArgs q)
        {
            ReportsStockSql.Equal(sql, ps, "s.cInvCode", q.Inv);
            ReportsStockSql.Equal(sql, ps, "s.cWhCode", q.Wh);
            ReportsStockSql.Equal(sql, ps, "s.cBatchia", q.Batch);
            ReportsStockSql.Equal(sql, ps, "s.cVouType", q.VouType);
            if (q.DateFrom.Length > 0)
            {
                sql.Append(" AND s.dVouDate>=CONVERT(date, ?, 23)");
                ps.Add(q.DateFrom);
            }
            if (q.DateTo.Length > 0)
            {
                sql.Append(" AND s.dVouDate<DATEADD(day, 1, CONVERT(date, ?, 23))");
                ps.Add(q.DateTo);
            }
            PermHook.Where(sql, ps, ctx, "s");
        }

        internal static void After(StringBuilder sql, List<object> ps, IaCursor c)
        {
            Keyset(sql, ps, c, AfterDated, AfterUndated);
        }

        internal static void UpTo(StringBuilder sql, List<object> ps, IaCursor c)
        {
            Keyset(sql, ps, c, UpToDated, UpToUndated);
        }

        static void Keyset(StringBuilder sql, List<object> ps, IaCursor c, string dated, string undated)
        {
            ps.Add(c.Month);
            ps.Add(c.Month);
            if (c.Stamp.Length > 0)
            {
                sql.Append(dated);
                ps.Add(c.Stamp);
                ps.Add(c.Stamp);
            }
            else
            {
                sql.Append(undated);
            }
            ps.Add(c.Id);
        }

        // 分组子查询（带 WITH g AS），参数写进 ps。
        internal static StringBuilder EnWith(List<object> ps, WorkContext ctx, IaReportArgs q)
        {
            for (int i = 0; i < 6; i++)
            {
                ps.Add(q.From);
            }
            ps.Add(q.Year);
            ps.Add(q.To);
            StringBuilder filter = new StringBuilder();
            ReportsStockSql.Equal(filter, ps, "e.cInvCode", q.Inv);
            ReportsStockSql.Equal(filter, ps, "e.cWhCode", q.Wh);
            ReportsStockSql.Equal(filter, ps, "e.cCusCode", q.Customer);
            ReportsStockSql.Equal(filter, ps, "e.cBusType", q.BusType);
            PermHook.Where(filter, ps, ctx, "e");
            string group = EnGroup
                .Replace("{WH}", q.ByWh ? "ISNULL(e.cWhCode, N'')" : "N''")
                .Replace("{WHG}", q.ByWh ? ", ISNULL(e.cWhCode, N'')" : "")
                .Replace("{CUS}", q.ByCustomer ? "ISNULL(e.cCusCode, N'')" : "N''")
                .Replace("{CUSG}", q.ByCustomer ? ", ISNULL(e.cCusCode, N'')" : "")
                .Replace("{FILTER}", filter.ToString());
            return new StringBuilder(";WITH g AS (").Append(group).Append(")");
        }

        // 一页分组行的 SELECT（接在 EnWith 之后；下一个参数是行数）。
        internal static string EnPageSelect()
        {
            return " SELECT TOP (?) g.inv, i.cInvName inv_name, g.wh, w.cWhName wh_name, g.cus, c.cCusName cus_name,"
                + EnColumns.Replace("{S}", "").Replace("{Z}", "")
                + " FROM g LEFT JOIN Inventory i ON i.cInvCode=g.inv LEFT JOIN Warehouse w ON w.cWhCode=g.wh"
                + " LEFT JOIN Customer c ON c.cCusCode=g.cus WHERE 1=1";
        }

        // 过滤范围内全部分组行的合计（接在 EnWith 之后）。
        internal static string EnTotalSelect()
        {
            return " SELECT COUNT(*) n," + EnColumns.Replace("{S}", "ISNULL(SUM").Replace("{Z}", ",0)")
                + " FROM g WHERE 1=1";
        }

        internal static string EnNonZero(bool nonzero, bool amountsMasked)
        {
            if (!nonzero)
            {
                return "";
            }
            return amountsMasked ? NonZeroQty : NonZeroAll;
        }
    }
}
