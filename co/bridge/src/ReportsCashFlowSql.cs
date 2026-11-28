using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // cash_flow_detail、cash_flow_vouchers 的 SQL。关联与范围条件取自 ReportsFinCashSql（与 cash_flow 同一份），
    // 所以同样的年度、期间、记账范围下三张报表的金额一致。表名、列名全是常量，条件只进 ? 参数。
    // 数据权限按分录科目（g.ccode），只在总账选项「明细账查询权限控制到科目」打开时生效（PermContext.Controls）。
    internal static class ReportsCashFlowSql
    {
        const string ItemJoin = " LEFT JOIN fitemss98 f ON f.citemcode=c.cCashItem";

        const string DetailSql = "SELECT TOP (?) c.iPeriod per, CONVERT(char(10), g.dbill_date, 23) dt, g.csign,"
            + " c.iSignSeq sq, c.iNo_id vno, c.inid, c.cCashItem code, c.i_id rid, f.citemname name,"
            + " LEFT(f.citemccode, 2) class_code, f.cDirection direction, ISNULL(c.md, 0) md, ISNULL(c.mc, 0) mc,"
            + " g.ccode, g.cdigest, CONVERT(int, g.ibook) posted FROM " + ReportsFinCashSql.LineJoin + ItemJoin;
        // 同一分录同一项目可以有多行，行主键 i_id 保证游标不丢行。
        static readonly string[] DetailKeys = new string[]
        {
            "c.iPeriod", "g.dbill_date", "c.iSignSeq", "c.iNo_id", "c.inid", "c.cCashItem", "c.i_id"
        };
        const string DetailOrder = " ORDER BY c.iPeriod, g.dbill_date, c.iSignSeq, c.iNo_id, c.inid, c.cCashItem, c.i_id";

        // 凭证查询：先取一页凭证键（多取一张判断有没有下一页），再取这些凭证的项目金额。
        const string PageHead = ";WITH p AS (SELECT TOP (?) c.iPeriod per, c.iSignSeq sq, c.iNo_id vno FROM "
            + ReportsFinCashSql.LineJoin;
        const string PageTail = " GROUP BY c.iPeriod, c.iSignSeq, c.iNo_id ORDER BY c.iPeriod, c.iSignSeq, c.iNo_id)";
        static readonly string[] VoucherKeys = new string[] { "c.iPeriod", "c.iSignSeq", "c.iNo_id" };
        const string ListHead = " SELECT p.per, p.sq, p.vno, MIN(g.csign) csign,"
            + " CONVERT(char(10), MIN(g.dbill_date), 23) dt, MIN(CONVERT(int, g.ibook)) posted, d.cdigest,"
            + " c.cCashItem code, f.citemname name, f.cDirection direction, SUM(ISNULL(c.md, 0)) md,"
            + " SUM(ISNULL(c.mc, 0)) mc FROM " + ReportsFinCashSql.LineJoin
            + " JOIN p ON p.per=c.iPeriod AND p.sq=c.iSignSeq AND p.vno=c.iNo_id" + ItemJoin
            // 摘要取凭证第一条分录（受科目权限控制时取第一条可查询的分录）。
            + " OUTER APPLY (SELECT TOP 1 x.cdigest FROM GL_accvouch x WHERE x.iyear=c.iyear AND x.iperiod=c.iPeriod"
            + " AND x.isignseq=c.iSignSeq AND x.ino_id=c.iNo_id";
        const string DigestTail = " ORDER BY x.inid) d";
        const string ListTail = " GROUP BY p.per, p.sq, p.vno, d.cdigest, c.cCashItem, f.citemname, f.cDirection"
            + " ORDER BY p.per, p.sq, p.vno, c.cCashItem";

        // ps 按 ? 出现的顺序装好：行数、范围、项目、游标、数据权限。
        internal static string Detail(WorkContext ctx, CashLineArgs q, List<object> ps)
        {
            ps.Add(q.Limit + 1);
            StringBuilder sql = new StringBuilder(DetailSql);
            Where(sql, ps, q);
            After(sql, ps, DetailKeys, q.After);
            PermHook.Where(sql, ps, ctx, "g");
            return sql.Append(DetailOrder).ToString();
        }

        internal static string Vouchers(WorkContext ctx, CashLineArgs q, List<object> ps)
        {
            ps.Add(q.Limit + 1);
            StringBuilder sql = new StringBuilder(PageHead);
            Where(sql, ps, q);
            After(sql, ps, VoucherKeys, q.After);
            PermHook.Where(sql, ps, ctx, "g");
            sql.Append(PageTail).Append(ListHead);
            PermHook.Where(sql, ps, ctx, "x");
            sql.Append(DigestTail);
            Where(sql, ps, q);
            PermHook.Where(sql, ps, ctx, "g");
            return sql.Append(ListTail).ToString();
        }

        // 范围条件（同 cash_flow）加项目条件。翻页时起始期间提到游标所在期间，前面的期间不再扫描。
        static void Where(StringBuilder sql, List<object> ps, CashLineArgs q)
        {
            int from = q.After == null ? q.From : Math.Max(q.From, (int)q.After[0]);
            sql.Append(ReportsFinCashSql.Range(q.Unposted, q.Year, from, q.To, ps));
            if (q.Item.Length > 0)
            {
                sql.Append(" AND c.cCashItem=?");
                ps.Add(q.Item);
            }
        }

        static void After(StringBuilder sql, List<object> ps, string[] keys, object[] after)
        {
            if (after != null)
            {
                sql.Append(" AND ").Append(ReportsGlDetail.Greater(keys, after, ps));
            }
        }
    }
}
