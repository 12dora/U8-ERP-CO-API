using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一次凭证重做的工作状态（ArapVoucherRedo）：凭证键、带锁读的表头、制单日期、引用它的发票、前像、重拼的计划和后像。
    // Plan 为 null 表示只读视图（闸门拒绝时的 detail、repair）：后像就是前像。
    internal sealed class RedoWork
    {
        public VoucherRedoAsk Ask;
        public GlKey Key;
        public GlHead Head;
        public string Date = "";
        public List<VoucherDoc> Docs;
        public List<RedoRow> Before = new List<RedoRow>();
        public VoucherPlan Plan;
        public List<RedoRow> After = new List<RedoRow>();
        public string Hash = "";
        public bool HandEdited;
        // 本次先补回了上次中断的重做（ArapVoucherRedoFind.Stripped，已提交）。
        public bool Repaired;
        // 预演时遇到上次中断的重做：只在回滚的事务里补过，正式提交时会先补回（响应 needs_repair）。
        public bool NeedsRepair;
        // 各发票的收入行、凭证里可能出现的销项税科目、认得出的现在的收入科目、没给也认不出（按 U8 科目设置取）的行（ArapVoucherRedoKeep）。
        public List<RedoLine> Lines = new List<RedoLine>();
        public HashSet<string> Taxes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<int, string> Current = new Dictionary<int, string>();
        // 落在几个科目上的可互换行（RedoCurrent.Pooled）：给了其中一行时其余各行进 reset（ArapVoucherRedoKeep.Overrides）。
        public List<int[]> Pooled = new List<int[]>();
        public List<int> Reset = new List<int>();
        // 没给按行摘要、现在的按行摘要又认不出、退回整张摘要的发票行（响应 reset_digest_lines，ArapVoucherRedoKeep.LineDigests）。
        public List<int> ResetDigests = new List<int>();
        // 各发票的整张摘要是不是最后才按第一条往来分录猜的（ArapVoucherRedoKeep.Wholes）：猜的时认出的按行摘要全部保留。
        public List<bool> WholeGuessed = new List<bool>();
        // 后像的行摘要：预演是拼出的分录，正式重做是回读的分录，repair 同前像。
        public string AfterHash = "";
        // 账套数量小数位（iStrsQuanDecDgt），比较数量的容差用。
        public int Digits;
        // 导入后补回用的计划（ArapVoucherRedoNorm.Apply），回读核对同用。
        public VoucherPlan Shell;
    }

    // 重做的单据读取和不变量：凭证引用的全部发票（应收原始往来明细 cPZid = pz_id 的单据，按往来分录的顺序）；
    // 重拼后的往来分录与原凭证逐行相同（分录号、科目、金额、客户），每张发票的收入、税额合计等于发票，借贷平且合计不变。
    internal static class ArapVoucherRedoCheck
    {
        // 凭证引用的单据：类型、单号、该单往来行的最小分录号（合并的凭证按它排出发票顺序）。
        internal const string BillsSql = "select isnull(d.cVouchType,N'') as t, d.cVouchID as c, convert(varchar(12), min(isnull(d.ino_id,0))) as e "
            + "from Ar_Detail d where d.cPZid=? and d.cFlag=N'AR' and d.cProcStyle=d.cVouchType "
            + "group by d.cVouchType, d.cVouchID order by min(isnull(d.ino_id,0)), d.cVouchID";
        internal const string InvoiceIdSql = "select convert(varchar(20), SBVID) from SaleBillVouch where cSBVCode=? and cVouchType=?";
        // 引用该凭证的往来明细里有不是销售发票（26 / 27）的行（含应付侧）：返回其单据类型。
        internal const string OtherTypeSql = "select top 1 isnull(cVouchType,N'') from Ar_Detail where cPZid=? and isnull(cVouchType,N'') "
            + "not in (N'26',N'27') union all select top 1 isnull(cVouchType,N'') from Ap_Detail where cPZid=?";
        internal const string InvoiceSumSql = "select convert(varchar(40), convert(decimal(28,2), sum(isnull(iNatMoney,0)))) as m, "
            + "convert(varchar(40), convert(decimal(28,2), sum(isnull(iNatTax,0)))) as t from SaleBillVouchs where SBVID=?";

        // 凭证引用的发票主键（按往来分录的顺序），带锁读的表头另由 ArapVoucherDoc.Load 读。2 到 MergeMax 张以外 409。
        public static List<int> InvoiceIds(object conn, string pzId)
        {
            List<int> ids = new List<int>();
            foreach (Dictionary<string, object> row in Rows.Query(conn, BillsSql, new object[] { pzId }, ArapVoucherReq.MergeMax + 1))
            {
                string type = CoRows.Col(row, "t");
                string code = CoRows.Col(row, "c");
                if (type != "26" && type != "27")
                {
                    throw ArapVoucherDoc.Refuse(OnlySale(type));
                }
                int id = CoRows.AsId(Rows.Scalar(conn, InvoiceIdSql, new object[] { code, type }));
                if (id <= 0)
                {
                    throw new BridgeException(404, "not_found", "凭证引用的销售发票 " + code + " 不存在");
                }
                ids.Add(id);
            }
            if (ids.Count == 0 || ids.Count > ArapVoucherReq.MergeMax)
            {
                throw ArapVoucherDoc.Refuse(ids.Count == 0 ? "没有发票引用该凭证，不能按单据重做"
                    : "凭证引用的发票超过 " + ArapVoucherReq.MergeMax.ToString(CultureInfo.InvariantCulture) + " 张，请在 U8 客户端修改");
            }
            return ids;
        }

        // 只收销售发票生成的凭证：引用它的往来明细都是应收销售发票（26 / 27）的原始行。
        public static void SaleOnly(object conn, VoucherDropAsk drop)
        {
            string other = Rows.Scalar(conn, OtherTypeSql, new object[] { drop.PzId, drop.PzId });
            if (other != null || !ArapVoucherDrop.OnlyOriginal(conn, drop))
            {
                throw ArapVoucherDoc.Refuse(OnlySale(other ?? ""));
            }
        }

        static string OnlySale(string type)
        {
            return "只能重做销售发票生成的凭证" + (type.Length > 0 ? "（该凭证引用的单据类型 " + type + "）" : "（凭证还引用了核销等处理的往来明细）")
                + "，请在 U8 客户端修改";
        }

        // 不变量，不符返回原因（发票合计从库里读，其余见 Check）。
        public static string Invariant(object conn, RedoWork work)
        {
            List<decimal[]> sums = new List<decimal[]>();
            foreach (VoucherDoc doc in work.Plan.Docs)
            {
                Dictionary<string, object> sum = Rows.One(conn, InvoiceSumSql, new object[] { doc.Id });
                sums.Add(new decimal[] { WriteoffSql.Num(CoRows.Col(sum, "m")), WriteoffSql.Num(CoRows.Col(sum, "t")) });
            }
            return Check(work, sums);
        }

        // sums：每张发票（plan.Docs 的顺序）的 [本币无税金额合计, 本币税额合计]。
        internal static string Check(RedoWork work, List<decimal[]> sums)
        {
            return Controlled(work.Before, work.After, work.Plan) ?? Totals(work.Plan, work.After, sums) ?? Balanced(work.Before, work.After);
        }

        static string Controlled(List<RedoRow> before, List<RedoRow> after, VoucherPlan plan)
        {
            List<RedoRow> had = new List<RedoRow>();
            foreach (RedoRow row in before)
            {
                if (row.Other.Length > 0)
                {
                    had.Add(row);
                }
            }
            List<RedoRow> got = new List<RedoRow>();
            foreach (RedoRow row in after)
            {
                if (plan.Controls.ContainsKey(row.Entry))
                {
                    got.Add(row);
                }
            }
            if (had.Count != got.Count)
            {
                return "往来分录 " + Int(got.Count) + " 行，原凭证 " + Int(had.Count) + " 行";
            }
            for (int i = 0; i < had.Count; i++)
            {
                if (!SameControl(had[i], got[i]))
                {
                    return "第 " + Int(had[i].Entry) + " 行往来分录（科目、金额或客户）与原凭证不同";
                }
            }
            return null;
        }

        static bool SameControl(RedoRow a, RedoRow b)
        {
            if (a.Entry != b.Entry || !Eq(a.Account, b.Account))
            {
                return false;
            }
            return a.Debit == b.Debit && a.Credit == b.Credit && Eq(a.Customer, b.Customer);
        }

        // 每张发票：收入分录（拼分录时记下的收入行所在分录）贷方合计 = 表体本币无税金额合计，其余非往来贷方 = 本币税额合计。
        static string Totals(VoucherPlan plan, List<RedoRow> after, List<decimal[]> sums)
        {
            HashSet<int> income = new HashSet<int>();
            foreach (IncomeLine line in plan.Income)
            {
                income.Add(line.Entry);
            }
            for (int bill = 0; bill < plan.Docs.Count; bill++)
            {
                decimal money = 0;
                decimal tax = 0;
                foreach (RedoRow row in after)
                {
                    if (plan.Bills[row.Entry - 1] != bill || plan.Controls.ContainsKey(row.Entry))
                    {
                        continue;
                    }
                    if (income.Contains(row.Entry))
                    {
                        money += row.Credit - row.Debit;
                    }
                    else
                    {
                        tax += row.Credit - row.Debit;
                    }
                }
                string problem = BillTotals(plan.Docs[bill], new decimal[] { money, tax }, sums[bill]);
                if (problem != null)
                {
                    return problem;
                }
            }
            return null;
        }

        // got、want：[收入合计, 税额合计]。
        static string BillTotals(VoucherDoc doc, decimal[] got, decimal[] want)
        {
            if (got[0] != want[0])
            {
                return "发票 " + doc.Code + " 的收入合计 " + ArapVoucherRedoRows.Money(got[0]) + " 与发票本币无税金额 "
                    + ArapVoucherRedoRows.Money(want[0]) + " 不符";
            }
            if (got[1] != want[1])
            {
                return "发票 " + doc.Code + " 的税额合计 " + ArapVoucherRedoRows.Money(got[1]) + " 与发票本币税额 "
                    + ArapVoucherRedoRows.Money(want[1]) + " 不符";
            }
            return null;
        }

        static string Balanced(List<RedoRow> before, List<RedoRow> after)
        {
            decimal[] had = Sums(before);
            decimal[] got = Sums(after);
            if (got[0] != got[1])
            {
                return "借贷不平";
            }
            return had[0] == got[0] && had[1] == got[1] ? null : "借贷合计与原凭证不同";
        }

        static decimal[] Sums(List<RedoRow> rows)
        {
            decimal[] sums = new decimal[2];
            foreach (RedoRow row in rows)
            {
                sums[0] += row.Debit;
                sums[1] += row.Credit;
            }
            return sums;
        }

        static bool Eq(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
