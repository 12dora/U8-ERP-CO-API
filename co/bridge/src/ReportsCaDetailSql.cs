using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 一次成本明细查询：参数、完工还是在产，以及数据权限条件（往 WHERE 后追加，别名 r，存货编码列 InvCode）。
    internal sealed class CaDetailQuery
    {
        public readonly CaDetailArgs Args;
        public readonly bool Wip;
        public readonly Action<StringBuilder, List<object>> Scope;

        public CaDetailQuery(CaDetailArgs args, bool wip, Action<StringBuilder, List<object>> scope)
        {
            Args = args;
            Wip = wip;
            Scope = scope;
        }
    }

    // 拼好的一条 SQL 和它的参数。
    internal sealed class CaStatement
    {
        public readonly string Sql;
        public readonly object[] Args;

        public CaStatement(StringBuilder sql, List<object> args)
        {
            Sql = sql.ToString();
            Args = args.ToArray();
        }
    }

    // cost_finished、cost_wip 的 SQL（成本管理 CA）。表名、列名全是常量，调用方的值只进 ? 参数。
    // 来源：成本计算结果 CA_AmoCt（每个期间、成本核算对象、批号、成本项目一行，聚集索引 iPeriod, cPPID, cBatch），
    // 成本核算对象视图 Caq_CoReal，在产品产量与工时 CA_EnMOP（期间、对象、批号唯一）。期初行（bQC=1）一律不取。
    internal static class ReportsCaDetailSql
    {
        // CA_EnMOP 的在产数量与工时：{ 响应字段, 表达式 }。在产数量 = 在线数量 + 在产完工数量。
        internal static readonly string[][] Head = new string[][]
        {
            new string[] { "wip_qty", "ISNULL(e.iOnPdtAmo,0)+ISNULL(e.iFinPdtAmo,0)" },
            new string[] { "online_qty", "e.iOnPdtAmo" },
            new string[] { "completed_qty", "e.iFinPdtAmo" },
            new string[] { "wip_hours", "e.iOnPWkt" },
            new string[] { "labor_hours", "e.iLaborHour" },
            new string[] { "machine_hours", "e.iMachineHour" },
            new string[] { "mould_hours", "e.iMouldHour" },
            new string[] { "other_hours", "e.iOtherHour" }
        };

        const string Keys = "a.iPeriod per, a.cPPID obj, a.cBatch batch, a.cAmotype typ";

        const string ObjectCols = "r.cDeptID cc, r.cDepName cc_name, r.InvCode inv_code, r.cInvName inv_name, r.cInvM_Unit unit,"
            + " r.cMOCode mo_code, r.iMOSubSN mo_line";

        const string From = " FROM CA_AmoCt a JOIN Caq_CoReal r ON r.iRealCOID=a.cPPID";

        const string HeadJoin = " LEFT JOIN CA_EnMOP e ON e.iPeriod=a.iPeriod AND e.cPPID=a.cPPID AND e.cBatch=a.cBatch";

        const string FinItem = "CONVERT(decimal(20,6), a.iFinqua) fin_qty,"
            + " CONVERT(decimal(20,2), a.iTotalAmo-a.iOnpTotalAmo) fin_amt,"
            + " CASE WHEN a.iFinqua<>0 THEN CONVERT(decimal(20,6), a.iFinPdtUnitAmo) END unit_amt,"
            + " CONVERT(decimal(20,2), a.iAdjAmo) adj_amt";

        const string FinElement = "CONVERT(decimal(20,6), MAX(a.iFinqua)) fin_qty,"
            + " CONVERT(decimal(20,2), SUM(a.iTotalAmo-a.iOnpTotalAmo)) fin_amt,"
            + " CASE WHEN MAX(a.iFinqua)<>0 THEN CONVERT(decimal(20,6), SUM(a.iTotalAmo-a.iOnpTotalAmo)/MAX(a.iFinqua)) END"
            + " unit_amt, CONVERT(decimal(20,2), SUM(a.iAdjAmo)) adj_amt";

        // 有金额或产量的行（同 U8 两张明细表的取数条件）：完工是完工数量不为 0 或完工金额四舍五入到分不为 0；
        // 在产是在产金额不为 0 或该对象本期在产数量不为 0。include_zero 时不加。
        internal const string FinNonZero = " AND (a.iFinqua<>0 OR a.iTotalAmo-a.iOnpTotalAmo>=0.005"
            + " OR a.iTotalAmo-a.iOnpTotalAmo<=-0.005)";

        internal const string WipNonZero = " AND (a.iOnpTotalAmo<>0 OR ISNULL(e.iOnPdtAmo,0)+ISNULL(e.iFinPdtAmo,0)<>0)";

        // 排除期初行（同 U8 两张明细表的取数过程）。年中启用成本管理时，期初行记在启用前一个期间，不能只靠期间号排除。
        internal const string NotOpening = " AND a.bQC=0";

        const string ElementGroup = " GROUP BY a.iPeriod, a.cPPID, a.cBatch, a.cAmotype, r.cDeptID, r.cDepName, r.InvCode,"
            + " r.cInvName, r.cInvM_Unit, r.cMOCode, r.iMOSubSN";

        const string ElementOrder = " ORDER BY a.cPPID, a.cBatch, a.cAmotype";

        const string ItemOrder = " ORDER BY a.cPPID, a.cBatch, a.cAmoID, a.cAmotype";

        // 成本项目的编码和名称，只对本页的行解析。材料要素（0）的项目号是子件物料号，编码、名称取存货档案，
        // -1 是废品回收；其他要素取当期成本项目，当期没有时取该年度的成本项目定义（优先本成本中心）。
        const string ItemHead = "SELECT p.*, CASE WHEN p.typ<=0 THEN ISNULL(mi.cInvCode, p.item_id) ELSE p.item_id END item_code,"
            + " CASE WHEN p.typ<=0 AND p.item_id=N'-1' THEN N'废品回收' WHEN p.typ<=0 THEN mi.cInvName"
            + " ELSE ISNULL(ed.cAmoName, cd.cAmoName) END item_name FROM (";

        // 物料号是 int（常见 10 位），超出 int 范围或不是纯数字的项目号不解析（内层 CASE 防转换溢出）。
        const string ItemTail = ") p LEFT JOIN Bas_Part mp ON mp.PartId=CASE WHEN p.typ<=0 AND LEN(p.item_id) BETWEEN 1 AND 10"
            + " AND p.item_id NOT LIKE N'%[^0-9]%' THEN CASE WHEN CONVERT(bigint, p.item_id)<=2147483647"
            + " THEN CONVERT(int, p.item_id) END END"
            + " LEFT JOIN Inventory mi ON mi.cInvCode=mp.InvCode"
            + " OUTER APPLY (SELECT TOP (1) d.cAmoName FROM Ca_CostExpDetail_Period d WHERE p.typ>0 AND d.iPeriod=p.per"
            + " AND d.cAmoType=CONVERT(nvarchar(2), p.typ) AND d.cAmoID=p.item_id) ed"
            + " OUTER APPLY (SELECT TOP (1) c.cAmoName FROM CA_CostCD c WHERE p.typ>0 AND c.cAmotype=p.typ"
            + " AND c.cAmoID=p.item_id AND c.iYear=p.per/100 ORDER BY CASE WHEN c.cDeptID=p.cc THEN 0 ELSE 1 END) cd"
            + " ORDER BY p.obj, p.batch, p.item_id, p.typ";

        // 一个期间的一段页：take 是还要取的行数；after 非 null 时从该行之后取（只用于游标所在的期间）。
        internal static CaStatement Page(CaDetailQuery q, int period, CaDetailCursor after, int take)
        {
            bool byElement = q.Args.ByElement;
            StringBuilder sql = new StringBuilder(byElement ? "" : ItemHead);
            List<object> ps = new List<object>();
            ps.Add(take);
            sql.Append("SELECT TOP (?) ").Append(Keys).Append(byElement ? "" : ", a.cAmoID item_id");
            sql.Append(", ").Append(Measures(q.Wip, byElement)).Append(", ").Append(ObjectCols);
            Source(sql, q, q.Wip);
            sql.Append(" WHERE a.iPeriod=?");
            ps.Add(period);
            Filters(sql, ps, q);
            if (after != null)
            {
                Seek(sql, ps, after, byElement);
            }
            if (byElement)
            {
                sql.Append(ElementGroup).Append(ElementOrder);
            }
            else
            {
                sql.Append(ItemOrder).Append(ItemTail);
            }
            return new CaStatement(sql, ps);
        }

        // 合计按成本要素：n 明细行数、grp 按要素汇总的行数、amt 金额、adj 调整金额（在产没有，为 0）。条件同各页，不含游标。
        internal static CaStatement Amounts(CaDetailQuery q)
        {
            StringBuilder sql = new StringBuilder("SELECT g.typ typ, SUM(g.n) n, COUNT(*) grp,"
                + " CONVERT(decimal(20,6), SUM(g.amt)) amt, CONVERT(decimal(20,6), SUM(g.adj)) adj FROM (SELECT ");
            List<object> ps = new List<object>();
            sql.Append(Keys).Append(", COUNT(*) n, ");
            sql.Append(q.Wip ? "SUM(a.iOnpTotalAmo) amt, 0 adj" : "SUM(a.iTotalAmo-a.iOnpTotalAmo) amt, SUM(a.iAdjAmo) adj");
            Source(sql, q, q.Wip && !q.Args.IncludeZero);
            Range(sql, ps, q);
            sql.Append(" GROUP BY a.iPeriod, a.cPPID, a.cBatch, a.cAmotype) g GROUP BY g.typ ORDER BY g.typ");
            return new CaStatement(sql, ps);
        }

        // 数量合计：每个（期间、对象、批号）只计一次（同一对象各成本项目行的产量相同，取最大）。
        internal static CaStatement Quantity(CaDetailQuery q)
        {
            StringBuilder sql = new StringBuilder("SELECT CONVERT(decimal(20,6), SUM(x.qty)) qty FROM (SELECT MAX(");
            List<object> ps = new List<object>();
            sql.Append(q.Wip ? Head[0][1] : "a.iFinqua").Append(") qty");
            Source(sql, q, q.Wip);
            Range(sql, ps, q);
            sql.Append(" GROUP BY a.iPeriod, a.cPPID, a.cBatch) x");
            return new CaStatement(sql, ps);
        }

        static void Source(StringBuilder sql, CaDetailQuery q, bool head)
        {
            sql.Append(From);
            if (head)
            {
                sql.Append(HeadJoin);
            }
        }

        static void Range(StringBuilder sql, List<object> ps, CaDetailQuery q)
        {
            sql.Append(" WHERE a.iPeriod BETWEEN ? AND ?");
            ps.Add(q.Args.Year * 100 + q.Args.From);
            ps.Add(q.Args.Year * 100 + q.Args.To);
            Filters(sql, ps, q);
        }

        // 取数条件（不含期初行）、调用方过滤、数据权限（存货）。生产订单号走 Ca_COReal2 的索引（视图里的列包了 ISNULL）。
        static void Filters(StringBuilder sql, List<object> ps, CaDetailQuery q)
        {
            CaDetailArgs a = q.Args;
            sql.Append(NotOpening);
            if (!a.IncludeZero)
            {
                sql.Append(q.Wip ? WipNonZero : FinNonZero);
            }
            if (a.Inv.Length > 0)
            {
                sql.Append(" AND r.InvCode IN (");
                for (int i = 0; i < a.Inv.Length; i++)
                {
                    sql.Append(i == 0 ? "?" : ", ?");
                    ps.Add(a.Inv[i]);
                }
                sql.Append(")");
            }
            if (a.MoCode.Length > 0)
            {
                sql.Append(" AND a.cPPID IN (SELECT m.iRealCOID FROM Ca_COReal2 m WHERE m.cMOCode=?)");
                ps.Add(a.MoCode);
            }
            if (a.CostCenter.Length > 0)
            {
                sql.Append(" AND r.cDeptID=?");
                ps.Add(a.CostCenter);
            }
            q.Scope(sql, ps);
        }

        // 游标之后：同一期间内按（对象、批号、[项目]、要素）比较；对象号下界让聚集索引直接定位。项目列为空的行排在最前。
        static void Seek(StringBuilder sql, List<object> ps, CaDetailCursor after, bool byElement)
        {
            sql.Append(" AND a.cPPID>=? AND (a.cPPID>? OR a.cBatch>? OR (a.cBatch=? AND ");
            ps.Add(after.ObjectId);
            ps.Add(after.ObjectId);
            ps.Add(after.Batch);
            ps.Add(after.Batch);
            if (byElement)
            {
                sql.Append("a.cAmotype>?");
            }
            else if (after.Item == null)
            {
                sql.Append("(a.cAmoID IS NOT NULL OR a.cAmotype>?)");
            }
            else
            {
                sql.Append("(a.cAmoID>? OR (a.cAmoID=? AND a.cAmotype>?))");
                ps.Add(after.Item);
                ps.Add(after.Item);
            }
            ps.Add(after.Element);
            sql.Append("))");
        }

        // 一页行上的数值列。在产行带 CA_EnMOP 的数量与工时（该对象没有 CA_EnMOP 行时为空）。
        static string Measures(bool wip, bool byElement)
        {
            if (!wip)
            {
                return byElement ? FinElement : FinItem;
            }
            StringBuilder cols = new StringBuilder(byElement
                ? "CONVERT(decimal(20,2), SUM(a.iOnpTotalAmo)) wip_amt"
                : "CONVERT(decimal(20,2), a.iOnpTotalAmo) wip_amt");
            for (int i = 0; i < Head.Length; i++)
            {
                string value = "CASE WHEN e.cPPID IS NOT NULL THEN " + Head[i][1] + " END";
                value = byElement ? "MAX(" + value + ")" : value;
                cols.Append(", CONVERT(decimal(20,6), ").Append(value).Append(") ").Append(Head[i][0]);
            }
            return cols.ToString();
        }
    }
}
