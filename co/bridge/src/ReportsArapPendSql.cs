using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 待制单清单的 SQL。全部不加锁（读线程池、不开事务）；表名、列名只来自这里和 WriteoffSql.Detail，调用方的值只进参数。
    // 三类各自按单据或批次分组后 UNION ALL，列相同：rd 登记日期、cls 类别序号、k1 / k2 键（单据是类型和单号，批次是批次号和处理类型）、
    // 往来单位最小与最大、期间、本位币金额（dm0 / cm0 是往来行合计，dp / dn / cp / cn 是借贷两列的正数与负数合计）。
    // 未制单条件写成 cPZid IS NULL（可走索引）；登记日期用左闭右开区间：批次按行过滤；单据按未制单行最早的登记日期整张归段
    // （HAVING），金额不随区间切分，同一单据不会在相邻区间重复出现。计提坏账 9F 没有往来明细，取坏账准备参数 Ar_BadPara。
    internal static class ArapPendSql
    {
        const string Cols = "SELECT CONVERT(char(10), MIN(d.dRegDate), 23) rd, {cls} cls, {keys}, "
            + "MIN(ISNULL(d.cDwCode,N'')) p_min, MAX(ISNULL(d.cDwCode,N'')) p_max, CONVERT(int, MIN(ISNULL(d.iPeriod,0))) per, "
            + "SUM(CASE WHEN ISNULL(d.iFlag,0)=0 THEN ISNULL(d.iDAmount,0) ELSE 0 END) dm0, "
            + "SUM(CASE WHEN ISNULL(d.iFlag,0)=0 THEN ISNULL(d.iCAmount,0) ELSE 0 END) cm0, "
            + "SUM(CASE WHEN d.iDAmount>0 THEN d.iDAmount ELSE 0 END) dp, SUM(CASE WHEN d.iDAmount<0 THEN d.iDAmount ELSE 0 END) dn, "
            + "SUM(CASE WHEN d.iCAmount>0 THEN d.iCAmount ELSE 0 END) cp, SUM(CASE WHEN d.iCAmount<0 THEN d.iCAmount ELSE 0 END) cn "
            + "FROM {D} d WHERE d.cFlag=? AND d.cPZid IS NULL";
        // 登记日期区间，参数：起、止（次日）。批次用在行条件上，单据用在分组条件上。
        const string RowDates = " AND d.dRegDate>=CONVERT(date, ?, 23) AND d.dRegDate<CONVERT(date, ?, 23)";
        const string DocDates = "MIN(d.dRegDate)>=CONVERT(date, ?, 23) AND MIN(d.dRegDate)<CONVERT(date, ?, 23)";

        // 单据：审核登记（期间大于 0）的原始往来明细，一张单据一行。
        const string BillCond = " AND d.cProcStyle=d.cVouchType AND d.iPeriod>0";
        const string BillRows = "FROM {D} pd WHERE pd.cVouchType=d.cVouchType AND pd.cVouchID=d.cVouchID AND pd.cFlag=d.cFlag"
            + " AND pd.cProcStyle=pd.cVouchType";
        const string BillGroup = " GROUP BY d.cVouchType, d.cVouchID";

        // 往来处理与核销：一个批次（处理类型、批次号）一行。现结 XJ 属于发票本身，不单独成批。
        const string ProcCond = " AND d.cProcStyle<>d.cVouchType AND d.cProcStyle NOT IN (N'9P', N'XJ') AND d.cCancelNo>N''";
        const string WriteoffCond = " AND d.cProcStyle=N'9P' AND d.cCancelNo>N''";
        const string BatchRows = "FROM {D} pd WHERE pd.cProcStyle=d.cProcStyle AND pd.cCancelNo=d.cCancelNo AND pd.cFlag=d.cFlag";
        const string BatchGroup = " GROUP BY d.cCancelNo, d.cProcStyle";

        // 往来明细上的三类，下标加 1 是类别序号：{ 两个键列, 行条件, 数据权限的子查询, 分组 }。
        static readonly string[][] Parts = new string[][]
        {
            new string[] { "d.cVouchType k1, d.cVouchID k2", BillCond, BillRows, BillGroup },
            new string[] { "d.cCancelNo k1, d.cProcStyle k2", ProcCond, BatchRows, BatchGroup },
            new string[] { "d.cCancelNo k1, d.cProcStyle k2", WriteoffCond, BatchRows, BatchGroup }
        };

        // 计提坏账：列与上面相同；金额是本次计提额（冲回为负数），放在 dp / dn。参数：起、止（次日）。
        internal const string ProvisionSql = "SELECT CONVERT(char(10), MIN(b.dJtDate), 23) rd, 2 cls, b.cCancelNo k1, N'9F' k2, "
            + "N'' p_min, N'' p_max, MONTH(MIN(b.dJtDate)) per, 0 dm0, 0 cm0, "
            + "SUM(CASE WHEN b.iJtAmount>0 THEN b.iJtAmount ELSE 0 END) dp, "
            + "SUM(CASE WHEN b.iJtAmount<0 THEN b.iJtAmount ELSE 0 END) dn, 0 cp, 0 cn FROM Ar_BadPara b "
            + "WHERE b.cProcStyle=N'9F' AND b.cPZid IS NULL AND b.dJtDate>=CONVERT(date, ?, 23) AND b.dJtDate<CONVERT(date, ?, 23)"
            + " AND b.cCancelNo>N'' GROUP BY b.cCancelNo";

        const string PageHead = "SELECT q.rd, q.cls, q.k1, q.k2, q.p_min, q.p_max, q.per, q.dm0, q.cm0, q.dp, q.dn, q.cp, q.cn, "
            + "s.SBVID sid, p.PBVID pid, c.iID cid, v.Auto_ID vid FROM (SELECT TOP (?) x.* FROM (";
        const string After = " WHERE x.rd>? OR (x.rd=? AND (x.cls>? OR (x.cls=? AND (x.k1>? OR (x.k1=? AND x.k2>?)))))";
        const string Order = " ORDER BY x.rd, x.cls, x.k1, x.k2";
        // 单据主键：只给单据行（cls=1）取表头。发票号、收付款单号、应收应付单号加类型在各表上唯一。
        const string Heads = ") q LEFT JOIN SaleBillVouch s ON q.cls=1 AND s.cSBVCode=q.k2 AND s.cVouchType=q.k1"
            + " LEFT JOIN PurBillVouch p ON q.cls=1 AND p.cPBVCode=q.k2 AND p.cPBVBillType=q.k1"
            + " LEFT JOIN Ap_CloseBill c ON q.cls=1 AND c.cVouchID=q.k2 AND c.cVouchType=q.k1 AND c.cFlag=?"
            + " LEFT JOIN Ap_Vouch v ON q.cls=1 AND v.cVouchID=q.k2 AND v.cVouchType=q.k1 AND v.cFlag=?"
            + " ORDER BY q.rd, q.cls, q.k1, q.k2";

        // 单据的制单条件事实：原始行、现结行、坏账收回行的不同取值组合。{KEYS} 是 (类型, 单号) 值表，连接可走单号索引。
        const string BillFacts = "SELECT f.k1, f.k2, f.style, f.cur, f.rate, f.per, f.ry, f.pz, f.red, MAX(f.cno) cno, "
            + "COUNT(*) n FROM (SELECT d.cVouchType k1, d.cVouchID k2, d.cProcStyle style, ISNULL(d.cexch_name,N'') cur, "
            + "{rate} rate, CONVERT(int, ISNULL(d.iPeriod,0)) per, YEAR(d.dRegDate) ry, ISNULL(d.cPZid,N'') pz, "
            + "CASE WHEN d.iDAmount<0 OR d.iCAmount<0 THEN 1 ELSE 0 END red, ISNULL(d.cCancelNo,N'') cno "
            + "FROM (VALUES {KEYS}) k(t, c) INNER JOIN {D} d ON d.cVouchType=k.t AND d.cVouchID=k.c "
            + "WHERE d.cFlag=? AND (d.cProcStyle=d.cVouchType OR d.cProcStyle IN (N'XJ', N'9H'))) f "
            + "GROUP BY f.k1, f.k2, f.style, f.cur, f.rate, f.per, f.ry, f.pz, f.red";

        // 批次的制单条件事实：两张往来明细（同 arap/process/voucher 读批次的范围）加坏账准备参数行。
        const string BatchSide = "SELECT N'{led}' led, d.cCancelNo k1, d.cProcStyle style, ISNULL(d.cexch_name,N'') cur, "
            + "CONVERT(int, ISNULL(d.iPeriod,0)) per, YEAR(d.dRegDate) ry, ISNULL(d.cPZid,N'') pz FROM {D} d "
            + "WHERE d.cProcStyle IN ({STYLES}) AND d.cCancelNo IN ({NOS})";
        const string ParaSide = "SELECT N'AR' led, b.cCancelNo k1, b.cProcStyle style, N'' cur, "
            + "MONTH(b.dJtDate) per, YEAR(b.dJtDate) ry, ISNULL(b.cPZid,N'') pz FROM Ar_BadPara b "
            + "WHERE b.cProcStyle=N'9F' AND b.dJtDate IS NOT NULL AND b.cCancelNo IN ({NOS})";
        const string FactHead = "SELECT f.led, f.k1, f.style, f.cur, f.per, f.ry, f.pz, COUNT(*) n FROM (";
        const string FactGroup = ") f GROUP BY f.led, f.k1, f.style, f.cur, f.per, f.ry, f.pz";

        const int FactRows = 100000;

        // 一页（多取一条判断是否有下一页）。
        internal static List<Dictionary<string, object>> Page(WorkContext ctx, PendListArgs a)
        {
            List<object> args = new List<object>();
            string sql = PageSql(ctx, a, args);
            return Rows.Query(ctx.Conn, sql, args.ToArray(), a.Limit + 1);
        }

        internal static string PageSql(WorkContext ctx, PendListArgs a, List<object> args)
        {
            StringBuilder sql = new StringBuilder(PageHead);
            args.Add(a.Limit + 1);
            sql.Append(Union(ctx, a, args)).Append(") x");
            if (a.After != null)
            {
                sql.Append(After);
                int rank = int.Parse(a.After[1], CultureInfo.InvariantCulture);
                args.AddRange(new object[] { a.After[0], a.After[0], rank, rank, a.After[2], a.After[2], a.After[3] });
            }
            sql.Append(Order).Append(Heads);
            args.Add(a.Flag);
            args.Add(a.Flag);
            return sql.ToString();
        }

        // 整个筛选范围内各类别的个数（不看游标）。
        internal static List<Dictionary<string, object>> Counts(WorkContext ctx, PendListArgs a)
        {
            List<object> args = new List<object>();
            string sql = "SELECT x.cls, COUNT(*) n FROM (" + Union(ctx, a, args) + ") x GROUP BY x.cls";
            return Rows.Query(ctx.Conn, sql, args.ToArray(), ReportsArapPendReq.Classes.Length);
        }

        // 请求的类别各一段；? 顺序与 args 一致。
        static string Union(WorkContext ctx, PendListArgs a, List<object> args)
        {
            List<string> parts = new List<string>();
            if (Wants(a, "bill"))
            {
                parts.Add(Branch(ctx, a, args, 1));
            }
            if (Wants(a, "process"))
            {
                parts.Add(Branch(ctx, a, args, 2));
                // 计提坏账只在应收，且没有往来单位：按往来单位筛选时不列。
                if (a.Flag == "AR" && a.Partner.Length == 0)
                {
                    parts.Add(ProvisionSql);
                    Window(args, a);
                }
            }
            if (Wants(a, "writeoff"))
            {
                parts.Add(Branch(ctx, a, args, 3));
            }
            return string.Join(" UNION ALL ", parts.ToArray());
        }

        internal static bool Wants(PendListArgs a, string cls)
        {
            return a.Kind.Length == 0 || a.Kind == cls;
        }

        // 往来明细上的一类（rank：1 单据、2 往来处理、3 核销）。
        static string Branch(WorkContext ctx, PendListArgs a, List<object> args, int rank)
        {
            string[] part = Parts[rank - 1];
            string table = WriteoffSql.Detail(a.Flag);
            bool bill = rank == 1;
            StringBuilder sql = new StringBuilder(Cols.Replace("{cls}", rank.ToString(CultureInfo.InvariantCulture))
                .Replace("{keys}", part[0]).Replace("{D}", table));
            args.Add(a.Flag);
            if (!bill)
            {
                sql.Append(RowDates);
                Window(args, a);
            }
            sql.Append(part[1]);
            if (rank == 2)
            {
                OtherSide(sql, args, a.Flag);
            }
            Allowed(sql, args, ctx, part[2].Replace("{D}", table));
            sql.Append(part[3]);
            Having(sql, args, a, bill);
            return sql.ToString();
        }

        // 分组条件：单据的登记日期区间，以及往来单位。
        static void Having(StringBuilder sql, List<object> args, PendListArgs a, bool bill)
        {
            string join = " HAVING ";
            if (bill)
            {
                sql.Append(join).Append(DocDates);
                Window(args, a);
                join = " AND ";
            }
            if (a.Partner.Length > 0)
            {
                // 有该往来单位的行就整张（整批）列出，金额仍是整张（整批）的。
                sql.Append(join).Append("MAX(CASE WHEN d.cDwCode=? THEN 1 ELSE 0 END)=1");
                args.Add(a.Partner);
            }
        }

        static void Window(List<object> args, PendListArgs a)
        {
            args.Add(a.DateFrom);
            args.Add(ReportsArapPendReq.NextDay(a.DateTo));
        }

        // 批次号前缀属于另一侧的批次不列（例如应收冲应付在应付明细里的行，要在 flag=AR 制单）。
        static void OtherSide(StringBuilder sql, List<object> args, string flag)
        {
            foreach (string prefix in ArapProcVoucherReq.PrefixesOf(flag == "AP" ? "AR" : "AP"))
            {
                sql.Append(" AND d.cCancelNo NOT LIKE ?");
                args.Add(prefix + "%");
            }
        }

        // 数据权限：整张单据（整批）在本侧往来明细上的每一行都放行才列出，与制单接口的判断一致。
        static void Allowed(StringBuilder sql, List<object> args, WorkContext ctx, string rows)
        {
            if (ctx == null)
            {
                return;
            }
            PermRule rule = ctx.PermRule ?? PermRegistry.Find(ctx.Item);
            PermContext p = PermCheck.Of(ctx);
            PermCheck.RequireRule(p, rule);
            AllRows(sql, args, p, rule, rows);
        }

        internal static void AllRows(StringBuilder sql, List<object> args, PermContext p, PermRule rule, string rows)
        {
            foreach (PermObj o in rule.Objs)
            {
                string column = "pd." + o.Column;
                PermObj row = o.Optional ? PermObj.Opt(o.Obj, column) : PermObj.H(o.Obj, column);
                string module = o.Module ?? rule.Module;
                PermSql.AppendAllRows(sql, args, p, module == null ? row : row.WithModule(module), rows);
            }
        }

        // 一页单据的制单条件事实。keys 是 { 类型, 单号 }。
        internal static List<Dictionary<string, object>> Bills(object conn, string flag, List<string[]> keys)
        {
            List<object> args = new List<object>();
            string sql = BillSql(flag, keys, args);
            return Rows.Query(conn, sql, args.ToArray(), FactRows);
        }

        internal static string BillSql(string flag, List<string[]> keys, List<object> args)
        {
            StringBuilder values = new StringBuilder();
            foreach (string[] key in keys)
            {
                values.Append(values.Length == 0 ? "" : ", ").Append("(?, ?)");
                args.Add(key[0]);
                args.Add(key[1]);
            }
            args.Add(flag);
            return BillFacts.Replace("{rate}", WriteoffSql.Dec("d.iExchRate", 10)).Replace("{D}", WriteoffSql.Detail(flag))
                .Replace("{KEYS}", values.ToString());
        }

        // 一页批次的制单条件事实。
        internal static List<Dictionary<string, object>> Batches(object conn, List<string> nos)
        {
            List<object> args = new List<object>();
            string sql = BatchSql(nos, args);
            return Rows.Query(conn, sql, args.ToArray(), FactRows);
        }

        internal static string BatchSql(List<string> nos, List<object> args)
        {
            string noList = InList(nos.Count);
            string styles = InList(ArapProcVoucherReq.Styles.Length);
            List<string> parts = new List<string>();
            foreach (string led in new string[] { "AR", "AP" })
            {
                parts.Add(BatchSide.Replace("{led}", led).Replace("{D}", WriteoffSql.Detail(led)).Replace("{STYLES}", styles)
                    .Replace("{NOS}", noList));
                args.AddRange(ArapProcVoucherReq.Styles);
                foreach (string no in nos)
                {
                    args.Add(no);
                }
            }
            parts.Add(ParaSide.Replace("{NOS}", noList));
            foreach (string no in nos)
            {
                args.Add(no);
            }
            return FactHead + string.Join(" UNION ALL ", parts.ToArray()) + FactGroup;
        }

        static string InList(int count)
        {
            return "?" + new StringBuilder().Insert(0, ", ?", count - 1).ToString();
        }
    }
}
