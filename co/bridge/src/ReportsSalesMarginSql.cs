using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 销售毛利分析 sales_margin 的 SQL（只读）。一行底数 = 一张销售发票的一个表体行：
    // 收入：发票日期 dDate 落在 [date_from, date_to]、非期初（bFirst）、已复核（销售复核人 cChecker 非空，include_unverified 时不限）
    // 的销售发票表体；数量 iQuantity、无税本币金额 iNatMoney、含税本币金额 iNatSum（红字发票本身是负数，直接相加）。
    // 成本：发票行的发货单行 iDLsID → 该发货单行生成的销售出库单行 rdrecords32.iDLsID → 出库行在存货核算明细账 IA_Subsidiary
    // 的销售成本行（ID = 出库行 AutoID、单号相同、bSale=1、bRdFlag=0、单据类型 32 / 3201）的金额 iAOutPrice、数量 iAOutQuantity。
    // 发票行成本 = 发票行数量 × （该发货单行全部出库行的成本合计 ÷ 数量合计）；同一发货单行开几张发票、分几次出库都按单价分摊。
    // 记账前出库行没有核算明细行：发票行没有发货单、没有出库行、有出库行未记账（缺核算明细行）或出库数量合计为 0 的，成本记为空，
    // 算「未取到成本」（uncosted），不并入毛利。发票行自己的 icostsum、icostquantity 不用。
    // 表名、列名都是这里的常量，编码、日期只进 ? 参数。
    internal static class ReportsSalesMarginSql
    {
        // 分组维度 → { q 上的列, 名称表连接（g 是汇总结果）, 名称列 }。
        static readonly Dictionary<string, string[]> DimCols = BuildDims();

        const string Verified = " AND NULLIF(LTRIM(RTRIM(h.cChecker)), N'') IS NOT NULL";

        // 参数：起、止 | 过滤 | 数据权限。
        const string Main = ";WITH q AS (SELECT b.iDLsID AS dl, ISNULL(h.cCusCode, N'') AS cCusCode, ISNULL(b.cInvCode, N'') AS cInvCode,"
            + " ISNULL(h.cPersonCode, N'') AS cPersonCode, ISNULL(h.cDepCode, N'') AS cDepCode,"
            + " CONVERT(decimal(28,6), ISNULL(b.iQuantity, 0)) AS qty, CONVERT(decimal(28,6), ISNULL(b.iNatMoney, 0)) AS rev,"
            + " CONVERT(decimal(28,6), ISNULL(b.iNatSum, 0)) AS rev_tax"
            + " FROM SaleBillVouch h JOIN SaleBillVouchs b ON b.SBVID = h.SBVID"
            + " WHERE h.dDate >= CONVERT(date, ?, 23) AND h.dDate < DATEADD(day, 1, CONVERT(date, ?, 23))"
            + " AND ISNULL(h.bFirst, 0) = 0{VERIFIED}{FILTER}),"
            + " c AS (SELECT rs.iDLsID AS dl, CONVERT(decimal(28,6), SUM(ISNULL(s.iAOutPrice, 0))) AS cost,"
            + " CONVERT(decimal(28,6), SUM(ISNULL(s.iAOutQuantity, 0))) AS cqty,"
            + " SUM(CASE WHEN s.ID IS NULL THEN 1 ELSE 0 END) AS miss"
            + " FROM rdrecords32 rs JOIN rdrecord32 r ON r.ID = rs.ID"
            + " LEFT JOIN IA_Subsidiary s ON s.ID = rs.AutoID AND s.cVouCode = r.cCode AND s.bSale = 1 AND s.bRdFlag = 0"
            + " AND s.cVouType IN (N'32', N'3201')"
            + " WHERE rs.iDLsID IN (SELECT q.dl FROM q WHERE ISNULL(q.dl, 0) <> 0) GROUP BY rs.iDLsID),"
            + " g AS (SELECT {KEYS}COUNT(*) AS lines, SUM(q.qty) AS qty, SUM(q.rev) AS rev, SUM(q.rev_tax) AS rev_tax,"
            + " SUM(CASE WHEN x.ok = 1 THEN q.rev ELSE 0 END) AS crev,"
            + " SUM(CASE WHEN x.ok = 1 THEN q.qty * c.cost / c.cqty ELSE 0 END) AS cogs,"
            + " SUM(CASE WHEN x.ok = 1 THEN 1 ELSE 0 END) AS costed_lines"
            + " FROM q LEFT JOIN c ON c.dl = q.dl"
            + " CROSS APPLY (SELECT CASE WHEN c.dl IS NOT NULL AND c.miss = 0 AND c.cqty <> 0 THEN 1 ELSE 0 END AS ok) x"
            + " WHERE 1 = 1{PERM}{GROUP})"
            + " SELECT {COLS} FROM g{JOINS}{ORDER}";

        static Dictionary<string, string[]> BuildDims()
        {
            Dictionary<string, string[]> map = new Dictionary<string, string[]>();
            map.Add("customer", new string[] { "cCusCode", " LEFT JOIN Customer cu ON cu.cCusCode = g.k_customer",
                "cu.cCusName AS customer_name" });
            map.Add("inventory", new string[] { "cInvCode", " LEFT JOIN Inventory iv ON iv.cInvCode = g.k_inventory"
                + " LEFT JOIN ComputationUnit un ON un.cComunitCode = iv.cComUnitCode",
                "iv.cInvName AS inventory_name, iv.cInvStd AS inventory_std, un.cComUnitName AS unit" });
            map.Add("department", new string[] { "cDepCode", " LEFT JOIN Department de ON de.cDepCode = g.k_department",
                "de.cDepName AS department_name" });
            map.Add("person", new string[] { "cPersonCode", " LEFT JOIN Person pe ON pe.cPersonCode = g.k_person",
                "pe.cPersonName AS person_name" });
            return map;
        }

        // 整句。amountOrder 为 false（字段权限会遮金额）时不按收入排序，改按分组键，免得排序泄露金额高低。
        internal static string Build(WorkContext ctx, SalesMarginArgs a, string to, bool amountOrder, List<object> ps)
        {
            ps.Add(a.DateFrom);
            ps.Add(to);
            StringBuilder filter = new StringBuilder();
            In(filter, ps, "h.cCusCode", a.Customers);
            In(filter, ps, "b.cInvCode", a.Invs);
            if (a.InvClass.Length > 0)
            {
                filter.Append(" AND b.cInvCode IN (SELECT ic.cInvCode FROM Inventory ic WHERE ic.cInvCCode LIKE ?)");
                ps.Add(a.InvClass + "%");
            }
            In(filter, ps, "h.cDepCode", a.Departments);
            In(filter, ps, "h.cPersonCode", a.Persons);
            StringBuilder perm = new StringBuilder();
            // 数据权限：客户、存货、业务员、部门（列在 q 上）。
            PermHook.Where(perm, ps, ctx, "q");
            StringBuilder cols = new StringBuilder("g.*");
            StringBuilder joins = new StringBuilder();
            StringBuilder order = new StringBuilder();
            for (int i = 0; i < a.GroupBy.Length; i++)
            {
                string[] dim = DimCols[a.GroupBy[i]];
                cols.Append(", ").Append(dim[2]);
                joins.Append(dim[1]);
                order.Append(order.Length == 0 ? "" : ", ").Append("g.k_").Append(a.GroupBy[i]);
            }
            if (order.Length > 0)
            {
                order.Insert(0, amountOrder ? " ORDER BY g.rev DESC, " : " ORDER BY ");
            }
            return Main.Replace("{VERIFIED}", a.Unverified ? "" : Verified).Replace("{FILTER}", filter.ToString())
                .Replace("{PERM}", perm.ToString()).Replace("{KEYS}", Keys(a)).Replace("{GROUP}", Group(a))
                .Replace("{COLS}", cols.ToString()).Replace("{JOINS}", joins.ToString()).Replace("{ORDER}", order.ToString());
        }

        // 分组键列（别名 k_<维度>），末尾带逗号；没有分组键时为空。
        static string Keys(SalesMarginArgs a)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < a.GroupBy.Length; i++)
            {
                sb.Append("q.").Append(DimCols[a.GroupBy[i]][0]).Append(" AS k_").Append(a.GroupBy[i]).Append(", ");
            }
            return sb.ToString();
        }

        static string Group(SalesMarginArgs a)
        {
            if (a.GroupBy.Length == 0)
            {
                return "";
            }
            StringBuilder sb = new StringBuilder(" GROUP BY ");
            for (int i = 0; i < a.GroupBy.Length; i++)
            {
                sb.Append(i == 0 ? "" : ", ").Append("q.").Append(DimCols[a.GroupBy[i]][0]);
            }
            return sb.ToString();
        }

        // " AND col IN (?, ?)"：只按个数拼占位符，编码本身只进参数。
        static void In(StringBuilder sb, List<object> ps, string column, string[] codes)
        {
            if (codes.Length == 0)
            {
                return;
            }
            sb.Append(" AND ").Append(column).Append(" IN (");
            for (int i = 0; i < codes.Length; i++)
            {
                sb.Append(i == 0 ? "?" : ", ?");
                ps.Add(codes[i]);
            }
            sb.Append(")");
        }
    }
}
