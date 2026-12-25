using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 凭证重做导入之后的补回（同 U8 制单的样子，与制单 arap/voucher 同一段回写 ArapVoucherBack.PatchGl / Mark）：
    // 导入器原号修改时把来源列改成总账自己的（coutsysname 空、coutsign 空串、新的 GL 外部业务号、coutbillsign / coutid /
    // coutaccset / ioutyear / doutdate 清空、ccodecontrol 空、bvalueedit 等改 1、bvouchmoneyhold 1、ctext 空串、删 GL_CodeRemark），
    // 这里全部按制单写回，另把往来明细 isignseq 写成凭证的会计期间（同制单 MarkSql）。只按持久的东西算（凭证当前的行、引用本凭证的
    // 单据和往来明细、科目的受控系统），不用导入前的映像：进程在导入和补回之间中断时，下一次重做（ArapVoucherRedoFind.Stripped）
    // 照样补得回来。切分、往来分录核对在 ArapVoucherRedoNormPart.cs，明细行对分录的规则在 ArapVoucherRedoMap.cs。调用方包在 CoTrans 里。
    internal static partial class ArapVoucherRedoNorm
    {
        internal const string SourceSql = "select convert(varchar(12), count(*)) from GL_accvouch" + GlState.KeyWhere
            + " and (isnull(coutsysname,N'')<>N'AR' or isnull(coutsign,N'')<>? or isnull(coutno_id,N'')<>? or isnull(coutaccset,N'')<>? "
            + "or isnull(bvouchmoneyhold,1)<>0 or ccodecontrol is null or isnull(iprice,0)<>0 or ctext1 is not null or ctext2 is not null "
            + "or doutdate is null or isnull(bvouchAddordele,0)<>1)";
        internal const string OutIdSql = "select convert(varchar(6), inid) as inid, isnull(coutid,N'') as coutid from GL_accvouch"
            + GlState.KeyWhere + " order by GL_accvouch.inid";
        // 指向本凭证同科目分录的往来明细行和它的分录号。
        internal const string AimSql = "select convert(varchar(20), d.Auto_ID) as aid, convert(varchar(12), d.ino_id) as ino "
            + "from Ar_Detail d where d.cPZid=? and d.cProcStyle=d.cVouchType and exists (select 1 from GL_accvouch g where g.iyear=? and g.iperiod=? and g.csign=? "
            + "and g.ino_id=? and g.inid=d.ino_id and g.ccode=d.cCode)";
        internal const string RemarkGapSql = "select convert(varchar(12), abs((select count(*) from GL_accvouch where iyear=? and iperiod=? "
            + "and csign=? and ino_id=?) - (select count(*) from GL_CodeRemark where iyear=? and iPeriod=? and csign=? and iNo_id=?)))";
        // 往来明细 isignseq = 凭证的会计期间（同制单 ArapVoucherBack.MarkSql；重做的明细早有 cPZid，MarkSql 不碰它们）。
        // 同 MarkSql 只动单据的原始明细（cProcStyle = cVouchType），核销等其他处理方式的行即使指向本凭证也不碰。
        // isignseq 是 tinyint：空值不能用 isnull(isignseq,-1) 比（-1 转 tinyint 算术溢出，整段补回失败），写成 is null or。
        internal const string SignSeqSql = "update Ar_Detail set isignseq=? where cPZid=? and cProcStyle=cVouchType "
            + "and (isignseq is null or isignseq<>?)";
        internal const string SignSeqLeftSql = "select convert(varchar(12), count(*)) from Ar_Detail where cPZid=? and cProcStyle=cVouchType "
            + "and (isignseq is null or isignseq<>?)";

        static string SideSql(string sql, string flag)
        {
            return flag == "AP" ? sql.Replace("N'AR'", "N'AP'").Replace("Ar_Detail", "Ap_Detail") : sql;
        }

        // 按凭证当前的行拼回写用的计划（ArapVoucherBack 只用其中的键、单据、分录归属、受控行、明细对应），核对往来分录，再回写。
        public static VoucherPlan Apply(object conn, string acc, RedoWork work)
        {
            List<RedoRow> rows = ArapVoucherRedoRows.Read(conn, work.Key);
            VoucherPlan shell = Shell(conn, work, rows);
            string wrong = Paired(shell, rows);
            if (wrong != null)
            {
                throw ArapVoucherDoc.Refuse("凭证 " + work.Key.Text() + " 的往来分录与单据的往来明细对不上（" + wrong + "），请在 U8 客户端核对该凭证");
            }
            ArapVoucherBack.PatchGl(conn, shell, acc);
            ArapVoucherBack.Mark(conn, shell);
            GlSql.Exec(conn, SideSql(SignSeqSql, work.Ask.Flag), new object[] { work.Key.Period, work.Ask.PzId, work.Key.Period });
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
                throw ArapVoucherDoc.Refuse("凭证 " + work.Key.Text() + " 的分录分不出各张单据（金额与单据的往来金额对不上），请在 U8 客户端处理");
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
            return shell;
        }

        // 补回后的核对（事务里、新连接回读同用）：来源列都是本凭证的、每行来源单据号是它所属单据、往来明细指向 shell 里它对应的那条同科目分录
        // （没有分录的行除外，见 Paired）、
        // 往来明细 isignseq 是凭证期间、GL_CodeRemark 每行一条。不符返回原因。
        public static string Problem(object conn, VoucherPlan shell, string acc)
        {
            string flag = shell.Doc != null ? shell.Doc.Flag : "AR";
            object[] key = GlSql.KeyArgs(shell.Key);
            if (Count(conn, SideSql(SourceSql, flag), GlSql.With(key, new object[] { shell.OutSign, shell.PzId, acc ?? "" })) != 0)
            {
                return "凭证的来源列没有补全";
            }
            string ids = OutIds(conn, shell);
            if (ids != null)
            {
                return ids;
            }
            if (!Aimed(shell, Rows.Query(conn, SideSql(AimSql, flag), GlSql.With(new object[] { shell.PzId }, key), shell.RowCount() + 1)))
            {
                return "往来明细没有指向本凭证的往来分录";
            }
            if (Count(conn, SideSql(SignSeqLeftSql, flag), new object[] { shell.PzId, shell.Key.Period }) != 0)
            {
                return "往来明细的 isignseq 不是凭证期间";
            }
            return Count(conn, RemarkGapSql, GlSql.With(key, key)) == 0 ? null : "GL_CodeRemark 与分录行数不一致";
        }

        // found：AimSql 的行。shell 里有分录号的明细行都指向那条分录。
        internal static bool Aimed(VoucherPlan shell, List<Dictionary<string, object>> found)
        {
            Dictionary<string, int> at = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (Dictionary<string, object> row in found)
            {
                at[CoRows.Col(row, "aid")] = CoRows.AsId(CoRows.Col(row, "ino"));
            }
            for (int bill = 0; bill < shell.Docs.Count; bill++)
            {
                foreach (Dictionary<string, object> row in shell.Docs[bill].Rows)
                {
                    int want = shell.EntryOf(bill, row);
                    int got;
                    if (want > 0 && (!at.TryGetValue(CoRows.Col(row, "aid"), out got) || got != want))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        static string OutIds(object conn, VoucherPlan shell)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, OutIdSql, GlSql.KeyArgs(shell.Key), ArapVoucherPlan.MaxEntries + 1);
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
                    return "第 " + Int(i + 1) + " 行分录归属的单据与拼出的不同";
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
