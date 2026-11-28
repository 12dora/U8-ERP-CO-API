using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 资金科目范围与凭证口径，日记账和资金日报共用。FlagCond、ValidCond 只取 ReportsCashierSql 的常量。
    internal sealed class CashierScope
    {
        public int Year;
        public string FlagCond;
        public string ValidCond;
        // null 表示不限科目；Prefix 为真时按前缀（含下级），否则只取该科目。
        public string Code;
        public bool Prefix;
        public bool Unposted;
    }

    // 出纳账的 SQL。表名、列名只来自常量；年度、期间、日期、科目只进参数。
    // 数据权限同科目明细账：科目（总账选项 bQryCtlSubj 打开时）和分录、辅助总账上的各辅助项。
    internal static class ReportsCashierSql
    {
        internal const string BankCond = "c.bbank=1";
        internal const string CashCond = "c.bcash=1";
        internal const string BothCond = "(c.bbank=1 OR c.bcash=1)";
        // 日记账：不含作废（同 gl_detail）。
        internal const string DiaryValid = "(v.iflag IS NULL OR v.iflag<>1)";
        // 资金日报：金额取 iflag 为空或 2 的分录，笔数只数 iflag 为空的分录（同 U8 资金日报）。
        internal const string FundsValid = "(v.iflag IS NULL OR v.iflag=2)";
        // 资金科目（含各级）最多这么多个。
        internal const int MaxAccounts = 5000;

        const string AccountsSql = "SELECT c.ccode, c.ccode_name, c.igrade, CONVERT(int, c.bend) bend,"
            + " CONVERT(int, c.bbank) bbank, CONVERT(int, c.bcash) bcash, c.cexch_name FROM code c WHERE c.iyear=? AND ";
        const string DayRange = " AND v.dbill_date>=CONVERT(date, ?, 23) AND v.dbill_date<DATEADD(day, 1, CONVERT(date, ?, 23))";
        const string LineColumns = "SELECT v.ccode, c.ccode_name, c.cexch_name acct_cur, v.iperiod,"
            + " CONVERT(char(10), v.dbill_date, 23) dt, ISNULL(v.isignseq,0) sq, v.csign, ISNULL(v.ino_id,0) vno, v.inid, v.i_id,"
            + " v.cdigest, v.md, v.mc, v.md_f, v.mc_f, v.nfrat, v.cexch_name, v.csettle, v.cn_id,"
            + " CONVERT(char(10), v.dt_date, 23) tdate, v.ccode_equal, v.ibook, v.ccashier";
        const string TotalSql = "SELECT r.ccode, CONVERT(decimal(19,2), SUM(r.md)) td, CONVERT(decimal(19,2), SUM(r.mc)) tc,"
            + " CONVERT(decimal(19,2), SUM(CASE WHEN {BEFORE} THEN r.md-r.mc ELSE 0 END)) carry, COUNT(*) n"
            + " FROM ({INNER}) r GROUP BY r.ccode";
        const string PageSql = "SELECT TOP (?) r.*, ss.cSSName FROM ({INNER}) r"
            + " LEFT JOIN SettleStyle ss ON ss.cSSCode=r.csettle WHERE 1=1";
        const string OrderSql = " ORDER BY r.ccode, r.iperiod, r.dt, r.sq, r.vno, r.inid, r.i_id";
        const string MoveColumns = "SELECT v.ccode, CONVERT(decimal(19,2), SUM(v.md)) td, CONVERT(decimal(19,2), SUM(v.mc)) tc,"
            + " CONVERT(decimal(19,2), SUM(v.md_f)) tdf, CONVERT(decimal(19,2), SUM(v.mc_f)) tcf,"
            + " SUM(CASE WHEN v.iflag IS NULL AND v.md<>0 THEN 1 ELSE 0 END) nd,"
            + " SUM(CASE WHEN v.iflag IS NULL AND v.mc<>0 THEN 1 ELSE 0 END) nc";
        // 游标列：科目、期间、日期、凭证类别序号、凭证号、分录号，末尾用行标识兜底（无类别、无号的记录也能定序）。
        internal static readonly string[] CursorCols = new string[]
        {
            "r.ccode", "r.iperiod", "r.dt", "r.sq", "r.vno", "r.inid", "r.i_id"
        };

        // 资金科目清单（按编码）；leafOnly 时只取末级。
        internal static string AccountsQuery(WorkContext ctx, CashierScope s, bool leafOnly, List<object> args)
        {
            StringBuilder sql = new StringBuilder(AccountsSql).Append(s.FlagCond);
            args.Add(s.Year);
            if (leafOnly)
            {
                sql.Append(" AND c.bend=1");
            }
            Codes(s, sql, args, "c");
            ReportsGlDetail.AccountPerm(ctx, sql, args, "c.ccode");
            return sql.Append(" ORDER BY c.ccode").ToString();
        }

        // 每个末级资金科目在期间 period 起点（date 非空时在该日起点）的余额：ccode、ob（本币）、obf（外币），借正贷负。
        // 同科目明细账：不带辅助核算的科目取 GL_accsum、带辅助核算的取 GL_accass 的该期间年初余额；
        // 含未记账时加上该期间之前的未记账分录，按日期时加上该期间里该日之前的分录。
        internal static string OpeningQuery(WorkContext ctx, CashierScope s, int period, string date, List<object> args)
        {
            StringBuilder sql = new StringBuilder("SELECT u.ccode, CONVERT(decimal(19,2), SUM(u.v)) ob,"
                + " CONVERT(decimal(19,2), SUM(u.f)) obf FROM (");
            SumPart(ctx, s, period, sql, args);
            sql.Append(" UNION ALL ");
            AuxPart(ctx, s, period, sql, args);
            if (s.Unposted || date.Length > 0)
            {
                PriorPart(ctx, s, period, date, sql.Append(" UNION ALL "), args);
            }
            return sql.Append(") u GROUP BY u.ccode").ToString();
        }

        static void SumPart(WorkContext ctx, CashierScope s, int period, StringBuilder sql, List<object> args)
        {
            Balance(sql, "s", "GL_accsum", s.FlagCond + " AND " + ReportsGlDetail.NoAux);
            args.Add(s.Year);
            args.Add(period);
            Codes(s, sql, args, "s");
            ReportsGlDetail.AccountPerm(ctx, sql, args, "s.ccode");
        }

        static void AuxPart(WorkContext ctx, CashierScope s, int period, StringBuilder sql, List<object> args)
        {
            Balance(sql, "x", "GL_accass", s.FlagCond + " AND NOT (" + ReportsGlDetail.NoAux + ")");
            args.Add(s.Year);
            args.Add(period);
            Codes(s, sql, args, "x");
            PermHook.Where(sql, args, ctx, "x");
        }

        // 外币余额只有方向为贷时取负（余额方向为平时保留原值，同 U8 资金日报）。
        static void Balance(StringBuilder sql, string a, string table, string codeCond)
        {
            sql.Append("SELECT ").Append(a).Append(".ccode, ").Append(ReportsGlDetail.Signed(a)).Append(" v, CASE ")
                .Append(a).Append(".cbegind_c WHEN N'贷' THEN -ISNULL(").Append(a).Append(".mb_f,0) ELSE ISNULL(")
                .Append(a).Append(".mb_f,0) END f FROM ").Append(table).Append(" ").Append(a)
                .Append(" JOIN code c ON c.iyear=").Append(a).Append(".iyear AND c.ccode=").Append(a)
                .Append(".ccode AND c.bend=1 AND ").Append(codeCond).Append(" WHERE ").Append(a).Append(".iyear=? AND ")
                .Append(a).Append(".iperiod=?");
        }

        static void PriorPart(WorkContext ctx, CashierScope s, int period, string date, StringBuilder sql, List<object> args)
        {
            sql.Append("SELECT v.ccode, v.md-v.mc, v.md_f-v.mc_f");
            VoucherFrom(s, sql);
            sql.Append(" WHERE v.iyear=? AND v.iperiod BETWEEN 1 AND ? AND ").Append(s.ValidCond).Append(" AND (");
            args.Add(s.Year);
            args.Add(period);
            if (s.Unposted)
            {
                sql.Append("(v.ibook=0 AND v.iperiod<?)");
                args.Add(period);
            }
            if (date.Length > 0)
            {
                sql.Append(s.Unposted ? " OR " : "")
                    .Append("(v.iperiod=? AND v.dbill_date<CONVERT(date, ?, 23) AND (v.ibook=1 OR ?=1))");
                args.Add(period);
                args.Add(date);
                args.Add(s.Unposted ? 1 : 0);
            }
            sql.Append(")");
            Codes(s, sql, args, "v");
            PermHook.Where(sql, args, ctx, "v");
        }

        // 日记账分录（子查询）：期间范围、已记账 / 含未记账、日期、出纳签字、科目和数据权限。
        internal static string DiaryInner(WorkContext ctx, CashierScope s, CashierDiaryArgs q, List<object> args)
        {
            DetailArgs d = q.Range;
            StringBuilder sql = new StringBuilder(LineColumns);
            VoucherFrom(s, sql);
            sql.Append(" WHERE v.iyear=? AND ")
                .Append(q.Adjust ? "(v.iperiod BETWEEN ? AND ? OR v.iperiod>12)" : "v.iperiod BETWEEN ? AND ?")
                .Append(" AND ").Append(s.ValidCond).Append(" AND (v.ibook=1 OR ?=1)");
            args.Add(s.Year);
            args.Add(d.PeriodFrom);
            args.Add(d.PeriodTo);
            args.Add(s.Unposted ? 1 : 0);
            if (d.DateFrom.Length > 0)
            {
                sql.Append(DayRange);
                args.Add(d.DateFrom);
                args.Add(d.DateTo);
            }
            if (q.SignedOnly)
            {
                sql.Append(" AND v.ccashier IS NOT NULL AND v.ccashier<>N''");
            }
            Codes(s, sql, args, "v");
            PermHook.Where(sql, args, ctx, "v");
            return sql.ToString();
        }

        // 按科目的区间合计、笔数和游标之前（含游标那一行）的发生额。{BEFORE} 的参数在 {INNER} 之前。
        internal static string TotalsQuery(WorkContext ctx, CashierScope s, CashierDiaryArgs q, object[] after, List<object> args)
        {
            string before = after == null ? "1=0" : "NOT " + ReportsGlDetail.Greater(CursorCols, after, args);
            return TotalSql.Replace("{BEFORE}", before).Replace("{INNER}", DiaryInner(ctx, s, q, args));
        }

        internal static string PageQuery(WorkContext ctx, CashierScope s, CashierDiaryArgs q, object[] after, List<object> args)
        {
            args.Add(q.Range.Limit + 1);
            StringBuilder sql = new StringBuilder(PageSql.Replace("{INNER}", DiaryInner(ctx, s, q, args)));
            if (after != null)
            {
                sql.Append(" AND ").Append(ReportsGlDetail.Greater(CursorCols, after, args));
            }
            return sql.Append(OrderSql).ToString();
        }

        // 资金日报当日发生额与笔数，按末级科目。
        internal static string MovementQuery(WorkContext ctx, CashierScope s, int period, string date, List<object> args)
        {
            StringBuilder sql = new StringBuilder(MoveColumns);
            VoucherFrom(s, sql);
            sql.Append(" WHERE v.iyear=? AND v.iperiod=?").Append(DayRange).Append(" AND ").Append(s.ValidCond)
                .Append(" AND (v.ibook=1 OR ?=1)");
            args.Add(s.Year);
            args.Add(period);
            args.Add(date);
            args.Add(date);
            args.Add(s.Unposted ? 1 : 0);
            Codes(s, sql, args, "v");
            PermHook.Where(sql, args, ctx, "v");
            return sql.Append(" GROUP BY v.ccode").ToString();
        }

        static void VoucherFrom(CashierScope s, StringBuilder sql)
        {
            sql.Append(" FROM GL_accvouch v JOIN code c ON c.iyear=v.iyear AND c.ccode=v.ccode AND c.bend=1 AND ")
                .Append(s.FlagCond);
        }

        static void Codes(CashierScope s, StringBuilder sql, List<object> args, string alias)
        {
            if (s.Code == null)
            {
                return;
            }
            sql.Append(" AND ").Append(alias).Append(s.Prefix ? ".ccode LIKE ?" : ".ccode=?");
            args.Add(s.Prefix ? s.Code + "%" : s.Code);
        }
    }
}
