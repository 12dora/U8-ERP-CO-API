using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 发货单开票收款勾对 dispatch_match 的 SQL（ReportsSaDispatch 用），口径同 U8「发货单开票收款勾对表」（观察所得）：
    // 一个发货单（含退货单）表体行一行，选配件子件行（cChildCode 非空）和数量、含税金额都为 0 的行不列。
    // 开票数量 / 金额、回款原币 / 本币按该发货行的销售发票行合计（不含作废发票）。
    // 未开票数量 = 发货数量 − 开票数量；开票结清、期初类单据（cVouchType 00）和超开的行记 0。
    // 未回款原币 = 未开票金额（无需开票的退货行按原发货行含税单价）+ 发货行累计开票金额 iSettleNum − 发货行累计回款 iexchsum。
    // 表名、列名都是这里的常量，编码、日期只进 ? 参数。
    internal static class ReportsSaDispatchSql
    {
        internal const string Key = "report:dispatch_match";

        const string From = " FROM DispatchList h JOIN DispatchLists d ON d.DLID = h.DLID"
            + " JOIN Customer c ON c.cCusCode = h.cCusCode JOIN Inventory i ON i.cInvCode = d.cInvCode"
            + " JOIN SaleType st ON st.cSTCode = h.cSTCode JOIN Customer iu ON iu.cCusCode = h.cInvoiceCompany"
            // 无需开票的退货行对应的原发货行：取含税单价和开票结清标志。
            + " LEFT JOIN DispatchLists o ON o.iDLsID = d.iCorID AND (h.bneedbill IS NULL OR h.bneedbill = 0)"
            + " LEFT JOIN DispatchList oh ON oh.DLID = o.DLID"
            + " OUTER APPLY (SELECT SUM(s.iQuantity) AS qty, SUM(s.iSum) AS amt, SUM(s.iNatSum) AS nat,"
            + " SUM(s.iExchSum) AS rec, SUM(s.iMoneySum) AS rec_nat"
            + " FROM SaleBillVouchs s JOIN SaleBillVouch sh ON sh.SBVID = s.SBVID WHERE s.iDLsID = d.iDLsID"
            + " AND (sh.cInvalider IS NULL OR sh.cInvalider = N'') AND sh.cSTCode <> N''"
            + " AND (s.cChildCode IS NULL OR s.cChildCode = N'')) b"
            + " CROSS APPLY (SELECT CASE WHEN h.cVouchType = N'00' OR (h.bneedbill = 1 AND d.bSettleAll = 1)"
            + " OR (oh.bneedbill = 1 AND o.bSettleAll = 1) THEN 1 ELSE 0 END AS settled,"
            + " ISNULL(d.iQuantity, 0) AS qty, ISNULL(b.qty, 0) AS billed,"
            + " CASE WHEN h.bneedbill = 1 THEN ISNULL(d.iSum, 0) WHEN ISNULL(o.iQuantity, 0) <> 0"
            + " THEN ISNULL(ROUND(d.iQuantity * o.iTaxUnitPrice, 2), 0) ELSE 0 END AS basis) v"
            + " CROSS APPLY (SELECT CASE WHEN v.settled = 1 OR SIGN(v.qty) * (v.qty - v.billed) < 0 THEN 0"
            + " ELSE v.qty - v.billed END AS open_qty,"
            + " ROUND(CASE WHEN v.settled = 1 THEN 0 WHEN v.qty = 0 THEN ISNULL(d.iSum, 0) - ISNULL(b.amt, 0)"
            + " WHEN ABS(v.qty) <= ABS(v.billed) THEN 0 ELSE v.basis * (v.qty - v.billed) / v.qty END"
            + " + ISNULL(d.iSettleNum, 0) - ISNULL(d.iexchsum, 0), 2) AS open_receipt) w";

        const string Cols = "SELECT TOP (?) CONVERT(varchar(23), h.dDate, 121) AS cursor_date, h.DLID AS head_id,"
            + " d.iDLsID AS line_id, d.irowno AS row_no, h.cDLCode AS code, CONVERT(varchar(10), h.dDate, 23) AS doc_date,"
            + " h.bReturnFlag AS is_return, h.cCusCode AS partner, c.cCusName AS partner_name, h.cDepCode AS dept_code,"
            + " h.cPersonCode AS person_code, h.cSTCode AS sale_type, h.cexch_name AS currency, d.cWhCode AS wh_code,"
            + " d.cInvCode AS inv_code, i.cInvName AS inv_name, i.cInvStd AS inv_std,"
            + " CASE WHEN h.cVerifier IS NULL OR h.cVerifier = N'' THEN 0 ELSE 1 END AS verified,"
            + " CASE WHEN h.cCloser IS NULL OR h.cCloser = N'' THEN 0 ELSE 1 END AS closed,"
            + " CONVERT(decimal(28, 6), d.iQuantity) AS shipped_qty, d.iSum AS shipped_amount,"
            + " d.iMoney AS shipped_net_amount, d.iNatSum AS shipped_nat_amount, d.iNatMoney AS shipped_nat_net_amount,"
            + " CONVERT(decimal(28, 6), b.qty) AS invoiced_qty, b.amt AS invoiced_amount, b.nat AS invoiced_nat_amount,"
            + " b.rec AS received_amount, b.rec_nat AS received_nat_amount,"
            + " CONVERT(decimal(28, 6), w.open_qty) AS open_invoice_qty, w.open_receipt AS open_receipt";

        const string TotalCols = "SELECT COUNT(*) AS line_count,"
            + " CONVERT(decimal(28, 6), SUM(ISNULL(d.iQuantity, 0))) AS shipped_qty,"
            + " SUM(ISNULL(d.iNatSum, 0)) AS shipped_nat_amount,"
            + " CONVERT(decimal(28, 6), SUM(ISNULL(b.qty, 0))) AS invoiced_qty, SUM(ISNULL(b.nat, 0)) AS invoiced_nat_amount,"
            + " SUM(ISNULL(b.rec_nat, 0)) AS received_nat_amount";

        const string Invoiced = " AND EXISTS (SELECT 1 FROM SaleBillVouchs xs JOIN SaleBillVouch xh ON xh.SBVID = xs.SBVID"
            + " WHERE xs.iDLsID = d.iDLsID AND (xh.cInvalider IS NULL OR xh.cInvalider = N'')"
            + " AND xh.cSTCode <> N'' AND (xs.cChildCode IS NULL OR xs.cChildCode = N'')";

        // 一页明细，按发货日期、发货单、发货行。? 的顺序：TOP、过滤条件、[游标]、数据权限。
        internal static string Page(DispatchMatchArgs a, string to, List<object> ps, WorkContext ctx)
        {
            ps.Add(a.Limit + 1);
            StringBuilder sql = new StringBuilder(Cols).Append(From);
            Filter(sql, ps, a, to);
            After(sql, ps, a.Cursor);
            ReportsMfgPerm.Apply(sql, ps, ctx, Key, "h", "d");
            sql.Append(" ORDER BY h.dDate, h.DLID, d.iDLsID");
            return sql.ToString();
        }

        // 整个过滤范围的合计（不受翻页影响）。
        internal static string Totals(DispatchMatchArgs a, string to, List<object> ps, WorkContext ctx)
        {
            StringBuilder sql = new StringBuilder(TotalCols).Append(From);
            Filter(sql, ps, a, to);
            ReportsMfgPerm.Apply(sql, ps, ctx, Key, "h", "d");
            return sql.ToString();
        }

        static void Filter(StringBuilder sql, List<object> ps, DispatchMatchArgs a, string to)
        {
            sql.Append(" WHERE h.dDate >= CONVERT(date, ?, 23) AND h.dDate < DATEADD(day, 1, CONVERT(date, ?, 23))");
            ps.Add(a.DateFrom);
            ps.Add(to);
            sql.Append(" AND (d.cChildCode IS NULL OR d.cChildCode = N'')");
            sql.Append(" AND (d.iQuantity <> 0 OR d.iSum IS NULL OR d.iSum <> 0)");
            if (a.Partner != null)
            {
                sql.Append(" AND h.cCusCode = ?");
                ps.Add(a.Partner);
            }
            if (a.Invs.Length > 0)
            {
                sql.Append(" AND d.cInvCode IN (").Append(ReportsMfgDailySql.Marks(a.Invs.Length)).Append(")");
                ps.AddRange(a.Invs);
            }
            if (!a.Unverified)
            {
                sql.Append(" AND h.cVerifier IS NOT NULL AND h.cVerifier <> N''");
            }
            if (!a.Closed)
            {
                sql.Append(" AND (h.cCloser IS NULL OR h.cCloser = N'')");
            }
            if (a.OpenOnly)
            {
                sql.Append(" AND (w.open_qty <> 0 OR w.open_receipt <> 0)");
            }
            InvoiceWindow(sql, ps, a);
        }

        // 开票日期只用来挑发货行（该行有区间内的发票），金额仍是该行全部发票的合计；用 EXISTS，行不会重复。
        static void InvoiceWindow(StringBuilder sql, List<object> ps, DispatchMatchArgs a)
        {
            if (a.InvoiceFrom.Length == 0 && a.InvoiceTo.Length == 0)
            {
                return;
            }
            sql.Append(Invoiced);
            if (a.InvoiceFrom.Length > 0)
            {
                sql.Append(" AND xh.dDate >= CONVERT(date, ?, 23)");
                ps.Add(a.InvoiceFrom);
            }
            if (a.InvoiceTo.Length > 0)
            {
                sql.Append(" AND xh.dDate < DATEADD(day, 1, CONVERT(date, ?, 23))");
                ps.Add(a.InvoiceTo);
            }
            sql.Append(")");
        }

        // 游标（发货日期、DLID、iDLsID）之后的行；第一个条件让日期索引能直接定位。
        static void After(StringBuilder sql, List<object> ps, DescCursor c)
        {
            if (c == null)
            {
                return;
            }
            sql.Append(" AND h.dDate >= CONVERT(datetime, ?, 121) AND (h.dDate > CONVERT(datetime, ?, 121)"
                + " OR h.DLID > ? OR (h.DLID = ? AND d.iDLsID > ?))");
            ps.Add(c.Date);
            ps.Add(c.Date);
            ps.Add(c.Ids[0]);
            ps.Add(c.Ids[0]);
            ps.Add(c.Ids[1]);
        }
    }
}
