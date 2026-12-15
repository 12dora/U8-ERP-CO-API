using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 凭证重做导入之后的补回（同 U8 制单的样子，与制单 arap/voucher 同一段回写 ArapVoucherBack.PatchGl / Mark）：
    // 导入器原号修改时把来源列改成总账自己的（coutsysname 空、coutsign 空串、新的 GL 外部业务号、coutbillsign / coutid /
    // coutaccset / ioutyear / doutdate 清空、ccodecontrol 空、bvalueedit 等改 1、bvouchmoneyhold 1、ctext 空串、删 GL_CodeRemark），
    // 这里全部按制单写回，另把往来明细 isignseq 写成凭证的会计期间（同制单 MarkSql）。只按持久的东西算（凭证当前的行、引用本凭证的
    // 发票和往来明细、科目的受控系统），不用导入前的映像：进程在导入和补回之间中断时，下一次重做（ArapVoucherRedoFind.Stripped）
    // 照样补得回来。
    // - 每行属于哪张发票（coutbillsign / coutid / doutdate）：借方行在前、贷方行在后，都按发票顺序排（ArapVoucherPlan.Order），
    //   按每张发票的往来金额（往来明细 iDAmount 合计，单张也一样）依次切分借方行、贷方行（Partition）；切不开 409。
    // - 写之前核对往来分录（Receivables）：每张发票的受控行在借方、合计 = 该发票的往来金额、科目和客户是该发票往来明细上的；
    //   逐行对应时（受控行数 = 明细行数）逐行相同。对不上 409，什么都不写（防止把别的凭证认成这张）。
    // - 受控行（code.cother 非空）按 ArapVoucherParity.Role；往来明细 ino_id = 该发票往来行的分录号（一行往来时全部指向它，
    //   行数与明细相同时逐行对应，否则不动）。
    // 调用方包在 CoTrans 里。
    internal static class ArapVoucherRedoNorm
    {
        internal const string SourceSql = "select convert(varchar(12), count(*)) from GL_accvouch" + GlState.KeyWhere
            + " and (isnull(coutsysname,N'')<>N'AR' or isnull(coutsign,N'')<>? or isnull(coutno_id,N'')<>? or isnull(coutaccset,N'')<>? "
            + "or isnull(bvouchmoneyhold,1)<>0 or ccodecontrol is null or isnull(iprice,0)<>0 or ctext1 is not null or ctext2 is not null "
            + "or doutdate is null or isnull(bvouchAddordele,0)<>1)";
        internal const string OutIdSql = "select convert(varchar(6), inid) as inid, isnull(coutid,N'') as coutid from GL_accvouch"
            + GlState.KeyWhere + " order by inid";
        internal const string AimSql = "select convert(varchar(12), count(*)) from Ar_Detail d where d.cPZid=? "
            + "and d.cProcStyle=d.cVouchType and not exists (select 1 from GL_accvouch g where g.iyear=? and g.iperiod=? and g.csign=? "
            + "and g.ino_id=? and g.inid=d.ino_id and g.ccode=d.cCode)";
        internal const string RemarkGapSql = "select convert(varchar(12), abs((select count(*) from GL_accvouch where iyear=? and iperiod=? "
            + "and csign=? and ino_id=?) - (select count(*) from GL_CodeRemark where iyear=? and iPeriod=? and csign=? and iNo_id=?)))";
        // 往来明细 isignseq = 凭证的会计期间（同制单 ArapVoucherBack.MarkSql；重做的明细早有 cPZid，MarkSql 不碰它们）。
        // 同 MarkSql 只动发票的原始明细（cProcStyle = cVouchType），核销等其他处理方式的行即使指向本凭证也不碰。
        // isignseq 是 tinyint：空值不能用 isnull(isignseq,-1) 比（-1 转 tinyint 算术溢出，整段补回失败），写成 is null or。
        internal const string SignSeqSql = "update Ar_Detail set isignseq=? where cPZid=? and cProcStyle=cVouchType "
            + "and (isignseq is null or isignseq<>?)";
        internal const string SignSeqLeftSql = "select convert(varchar(12), count(*)) from Ar_Detail where cPZid=? and cProcStyle=cVouchType "
            + "and (isignseq is null or isignseq<>?)";

        // 按凭证当前的行拼回写用的计划（ArapVoucherBack 只用其中的键、单据、分录归属、受控行、明细对应），核对往来分录，再回写。
        public static VoucherPlan Apply(object conn, string acc, RedoWork work)
        {
            List<RedoRow> rows = ArapVoucherRedoRows.Read(conn, work.Key);
            VoucherPlan shell = Shell(conn, work, rows);
            string wrong = Receivables(rows, shell.Bills, work.Docs);
            if (wrong != null)
            {
                throw ArapVoucherDoc.Refuse("凭证 " + work.Key.Text() + " 的往来分录与发票的往来明细对不上（" + wrong + "），请在 U8 客户端核对该凭证");
            }
            ArapVoucherBack.PatchGl(conn, shell, acc);
            ArapVoucherBack.Mark(conn, shell);
            GlSql.Exec(conn, SignSeqSql, new object[] { work.Key.Period, work.Ask.PzId, work.Key.Period });
            return shell;
        }

        static VoucherPlan Shell(object conn, RedoWork work, List<RedoRow> rows)
        {
            VoucherPlan shell = new VoucherPlan();
            shell.Docs = work.Docs;
            shell.Doc = work.Docs[0];
            shell.Key = work.Key;
            shell.Date = work.Date;
            shell.PzId = work.Ask.PzId;
            shell.Seq = GlState.SignSeq(conn, work.Key.Sign);
            shell.OutSign = ArapVoucherRule.OutSign(work.Ask.Kind, work.Ask.Flag);
            List<int> bills = Partition(rows, Totals(work.Docs));
            if (bills == null)
            {
                throw ArapVoucherDoc.Refuse("凭证 " + work.Key.Text() + " 的分录分不出各张发票（金额与发票的往来金额对不上），请在 U8 客户端处理");
            }
            shell.Bills = bills;
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Other.Length > 0)
                {
                    shell.Controlled.Add(i + 1);
                    shell.Controls[i + 1] = rows[i].Other;
                }
            }
            Entries(shell);
            return shell;
        }

        // 每张发票的往来金额：原始往来明细 iDAmount 逐行两位舍入后的合计（同制单 ArapVoucherBuild.Part 的舍入，蓝字发票）。
        internal static List<decimal> Totals(List<VoucherDoc> docs)
        {
            List<decimal> totals = new List<decimal>();
            foreach (VoucherDoc doc in docs)
            {
                decimal sum = 0;
                foreach (Dictionary<string, object> row in doc.Rows)
                {
                    sum += Round(WriteoffSql.Num(CoRows.Col(row, "dm")));
                }
                totals.Add(sum);
            }
            return totals;
        }

        static decimal Round(decimal value)
        {
            return decimal.Round(value, 2, MidpointRounding.AwayFromZero);
        }

        // 分录号 - 1 → 发票下标。借方行、贷方行各自按发票顺序累加，到一张发票的往来金额就换下一张（单张也走同一遍，
        // 借方合计、贷方合计都要正好等于它的往来金额）。切不开（超出、没用完、发票金额不是正数）返回 null。
        internal static List<int> Partition(List<RedoRow> rows, List<decimal> totals)
        {
            List<int> bills = new List<int>();
            int[] at = new int[2];
            decimal[] sum = new decimal[2];
            foreach (RedoRow row in rows)
            {
                int bill = Step(at, sum, row, totals);
                if (bill < 0)
                {
                    return null;
                }
                bills.Add(bill);
            }
            return at[0] == totals.Count && at[1] == totals.Count ? bills : null;
        }

        // 一行记进它那一侧（借方 0、贷方 1）当前那张发票，返回发票下标；凑满这张就换下一张（at 前移、sum 清零）。超出返回 -1。
        static int Step(int[] at, decimal[] sum, RedoRow row, List<decimal> totals)
        {
            int side = row.Debit != 0 ? 0 : 1;
            decimal amount = side == 0 ? row.Debit : row.Credit;
            int bill = at[side];
            if (bill >= totals.Count || totals[bill] <= 0 || amount <= 0)
            {
                return -1;
            }
            sum[side] += amount;
            if (sum[side] > totals[bill])
            {
                return -1;
            }
            if (sum[side] == totals[bill])
            {
                at[side]++;
                sum[side] = 0;
            }
            return bill;
        }

        // 往来分录与发票往来明细的核对（补回写之前）：bills 是 Partition 的结果。不符返回原因。
        internal static string Receivables(List<RedoRow> rows, List<int> bills, List<VoucherDoc> docs)
        {
            return Receivables(rows, bills, docs, true);
        }

        internal static string Receivables(List<RedoRow> rows, List<int> bills, List<VoucherDoc> docs, bool rowByRow)
        {
            for (int bill = 0; bill < docs.Count; bill++)
            {
                List<RedoRow> own = new List<RedoRow>();
                for (int i = 0; i < rows.Count; i++)
                {
                    if (bills[i] == bill && rows[i].Other.Length > 0)
                    {
                        own.Add(rows[i]);
                    }
                }
                string problem = BillReceivables(own, docs[bill], rowByRow);
                if (problem != null)
                {
                    return "发票 " + docs[bill].Code + "：" + problem;
                }
            }
            return null;
        }

        static string BillReceivables(List<RedoRow> own, VoucherDoc doc, bool rowByRow)
        {
            if (own.Count == 0)
            {
                return "没有往来分录";
            }
            decimal sum = 0;
            foreach (RedoRow row in own)
            {
                if (row.Credit != 0 || !OnDetail(row, doc.Rows))
                {
                    return "第 " + Int(row.Entry) + " 行往来分录的方向、科目或客户不是这张发票的";
                }
                sum += row.Debit;
            }
            List<decimal> total = Totals(new List<VoucherDoc> { doc });
            if (sum != total[0])
            {
                return "往来分录合计 " + ArapVoucherRedoRows.Money(sum) + "，往来明细 " + ArapVoucherRedoRows.Money(total[0]);
            }
            return rowByRow && own.Count > 1 && own.Count == doc.Rows.Count ? RowByRow(own, doc.Rows) : null;
        }

        // 该行的科目、客户是这张发票某一行往来明细上的。
        static bool OnDetail(RedoRow row, List<Dictionary<string, object>> detail)
        {
            foreach (Dictionary<string, object> d in detail)
            {
                if (Same(row.Account, CoRows.Col(d, "cCode")) && Same(row.Customer, CoRows.Col(d, "cDwCode")))
                {
                    return true;
                }
            }
            return false;
        }

        // 一行明细一条往来分录时（此前桥在 bYPzKMHB 关的账套上按行制的凭证）逐行对应（同顺序）：科目、金额、客户相同。
        static string RowByRow(List<RedoRow> own, List<Dictionary<string, object>> detail)
        {
            for (int i = 0; i < own.Count; i++)
            {
                Dictionary<string, object> d = detail[i];
                bool same = Same(own[i].Account, CoRows.Col(d, "cCode")) && Same(own[i].Customer, CoRows.Col(d, "cDwCode"))
                    && own[i].Debit == Round(WriteoffSql.Num(CoRows.Col(d, "dm")));
                if (!same)
                {
                    return "第 " + Int(own[i].Entry) + " 行往来分录与第 " + Int(i + 1) + " 行往来明细不同";
                }
            }
            return null;
        }

        // 往来明细 Auto_ID → 该发票往来行的分录号。
        internal static void Entries(VoucherPlan shell)
        {
            for (int bill = 0; bill < shell.Docs.Count; bill++)
            {
                List<int> own = new List<int>();
                foreach (int entry in shell.Controlled)
                {
                    if (shell.Bills[entry - 1] == bill)
                    {
                        own.Add(entry);
                    }
                }
                List<Dictionary<string, object>> rows = shell.Docs[bill].Rows;
                if (own.Count != 1 && own.Count != rows.Count)
                {
                    continue;
                }
                for (int i = 0; i < rows.Count; i++)
                {
                    shell.Entries[CoRows.Col(rows[i], "aid")] = own.Count == 1 ? own[0] : own[i];
                }
            }
        }

        // 导入之前（ArapVoucherRedo.Build）：拼好的分录按补回的算法（Partition、Receivables、Entries）能还原出同样的分录归属、
        // 通过补回前的往来分录核对、还原出同样的明细对应，
        // 否则导入之后补不回来（凭证会停在导入器改过的样子），409。after 是拼好的分录（FromPlan）。不符返回原因。
        internal static string Reproduces(VoucherPlan plan, List<RedoRow> after)
        {
            VoucherPlan probe = new VoucherPlan();
            probe.Docs = plan.Docs;
            probe.Bills = Partition(after, Totals(plan.Docs));
            if (probe.Bills == null)
            {
                return "分录按发票的往来金额切分不开";
            }
            probe.Controlled.AddRange(plan.Controlled);
            string bills = SameBills(probe, plan);
            if (bills != null)
            {
                return bills;
            }
            string wrong = Receivables(WithControl(after, plan.Controlled), probe.Bills, plan.Docs);
            if (wrong != null)
            {
                return wrong;
            }
            Entries(probe);
            foreach (VoucherDoc doc in plan.Docs)
            {
                foreach (Dictionary<string, object> row in doc.Rows)
                {
                    string aid = CoRows.Col(row, "aid");
                    int want;
                    int got;
                    plan.Entries.TryGetValue(aid, out want);
                    probe.Entries.TryGetValue(aid, out got);
                    if (want != got)
                    {
                        return "发票 " + doc.Code + " 的往来明细对应的分录与拼出的不同";
                    }
                }
            }
            return null;
        }

        // 拼好的分录（FromPlan 不带科目的受控系统）按计划的受控行补上受控标记的副本，供 Receivables 认往来分录。
        internal static List<RedoRow> WithControl(List<RedoRow> after, List<int> controlled)
        {
            List<RedoRow> rows = new List<RedoRow>();
            foreach (RedoRow row in after)
            {
                RedoRow copy = row.Copy();
                copy.Other = controlled.Contains(row.Entry) ? "AR" : "";
                rows.Add(copy);
            }
            return rows;
        }

        // 补回后的核对（事务里、新连接回读同用）：来源列都是本凭证的、每行来源单据号是它所属发票、往来明细指向本凭证同科目的行、
        // 往来明细 isignseq 是凭证期间、GL_CodeRemark 每行一条。不符返回原因。
        public static string Problem(object conn, VoucherPlan shell, string acc)
        {
            object[] key = GlSql.KeyArgs(shell.Key);
            if (Count(conn, SourceSql, GlSql.With(key, new object[] { shell.OutSign, shell.PzId, acc ?? "" })) != 0)
            {
                return "凭证的来源列没有补全";
            }
            string ids = OutIds(conn, shell);
            if (ids != null)
            {
                return ids;
            }
            if (Count(conn, AimSql, GlSql.With(new object[] { shell.PzId }, key)) != 0)
            {
                return "往来明细没有指向本凭证的往来分录";
            }
            if (Count(conn, SignSeqLeftSql, new object[] { shell.PzId, shell.Key.Period }) != 0)
            {
                return "往来明细的 isignseq 不是凭证期间";
            }
            return Count(conn, RemarkGapSql, GlSql.With(key, key)) == 0 ? null : "GL_CodeRemark 与分录行数不一致";
        }

        static string OutIds(object conn, VoucherPlan shell)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, OutIdSql, GlSql.KeyArgs(shell.Key), 201);
            if (rows.Count != shell.Bills.Count)
            {
                return "凭证行数与补回时不同";
            }
            for (int i = 0; i < rows.Count; i++)
            {
                if (CoRows.Col(rows[i], "coutid") != shell.Docs[shell.Bills[i]].Code)
                {
                    return "第 " + Int(i + 1) + " 行分录的来源单据号不对";
                }
            }
            return null;
        }

        // 两份计划的分录归属相同（导入前的 Reproduces、补回后的核对同用）。
        public static string SameBills(VoucherPlan shell, VoucherPlan plan)
        {
            if (shell.Bills.Count != plan.Bills.Count)
            {
                return "分录行数与拼出的不同";
            }
            for (int i = 0; i < shell.Bills.Count; i++)
            {
                if (shell.Bills[i] != plan.Bills[i])
                {
                    return "第 " + Int(i + 1) + " 行分录归属的发票与拼出的不同";
                }
            }
            return null;
        }

        // 凭证被 U8 界面或 EAI 打开着（GL_mvcontrol 留锁）。
        public static bool Locked(object conn, GlKey key)
        {
            return Rows.Scalar(conn, "select top 1 'x' from GL_mvcontrol where (iyear=? or iyear is null) and iperiod=? and csign=? and ino_id=?",
                GlSql.KeyArgs(key)) != null;
        }

        static bool Same(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        static int Count(object conn, string sql, object[] args)
        {
            return CoRows.AsId(Rows.Scalar(conn, sql, args));
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
