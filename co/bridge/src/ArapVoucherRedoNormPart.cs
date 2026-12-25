using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // ArapVoucherRedoNorm 的切分、往来分录核对部分（与主文件共用 partial class）；明细行对分录的规则在 ArapVoucherRedoMap.cs。
    internal static partial class ArapVoucherRedoNorm
    {
        // 每张单据的往来金额：往来行（ArapVoucherBuild.DetailLine 的往来部分，收付款单的结算行、票据登记行不算）带符号的合计
        // （兼容应收/应付、蓝字/红字）。
        internal static List<decimal> Totals(List<VoucherDoc> docs)
        {
            return docs.ConvertAll<decimal>(delegate(VoucherDoc doc)
            {
                decimal sum = 0;
                foreach (VoucherPart part in DwParts(doc))
                {
                    sum += part.Amount;
                }
                return sum;
            });
        }

        static List<VoucherPart> DwParts(VoucherDoc doc)
        {
            return DetailParts(doc).FindAll(delegate(VoucherPart part) { return part.Kind == ArapVoucherBuild.DwPart; });
        }

        // 分录号 - 1 → 单据下标。借方行、贷方行各自按单据顺序累加；单张退款凭证（全在一侧抵消为 0）整张归第 0 张。
        internal static List<int> Partition(List<RedoRow> rows, List<decimal> totals)
        {
            if (totals.Count == 1 && rows.Count >= 2 && IsRefundZero(rows, totals[0]))
            {
                List<int> all = new List<int>(rows.Count);
                for (int i = 0; i < rows.Count; i++)
                {
                    all.Add(0);
                }
                return all;
            }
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

        static bool IsRefundZero(List<RedoRow> rows, decimal total)
        {
            if (total >= 0)
            {
                return false;
            }
            decimal d = 0;
            decimal c = 0;
            foreach (RedoRow row in rows)
            {
                d += row.Debit;
                c += row.Credit;
            }
            return d == 0 && c == 0;
        }

        // 一行记进它那一侧（借方 0、贷方 1）当前那张单据，返回单据下标；凑满这张就换下一张。支持蓝字（正）与红字（负）。
        // 符号与该侧当前单据相反、或该侧已凑满的行是换了方向的对方分录（ArapVoucherOpposite），取负记进另一侧。
        static int Step(int[] at, decimal[] sum, RedoRow row, List<decimal> totals)
        {
            int side = row.Debit != 0 ? 0 : 1;
            decimal amount = side == 0 ? row.Debit : row.Credit;
            if (at[side] >= totals.Count || !SameSign(amount, totals[at[side]]))
            {
                side = 1 - side;
                amount = -amount;
            }
            int bill = at[side];
            if (bill >= totals.Count || !SameSign(amount, totals[bill]))
            {
                return -1;
            }
            sum[side] += amount;
            if (Overshot(sum[side], totals[bill]))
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

        static bool SameSign(decimal amount, decimal total)
        {
            return total != 0 && amount != 0 && (total > 0 ? amount > 0 : amount < 0);
        }

        static bool Overshot(decimal sum, decimal total)
        {
            return total > 0 ? sum > total : sum < total;
        }

        // 往来分录与单据往来明细的核对：bills 是 Partition 的结果。不符返回原因。
        internal static string Receivables(List<RedoRow> rows, List<int> bills, List<VoucherDoc> docs)
        {
            for (int bill = 0; bill < docs.Count; bill++)
            {
                string problem = BillReceivables(OwnReceivables(rows, bills, bill, docs[bill]), docs[bill]);
                if (problem != null)
                {
                    return "单据 " + docs[bill].Code + "：" + problem;
                }
            }
            return null;
        }

        // 该单据的往来分录：受控科目的分录；收付款单只取往来行所在借贷列的（另一列是结算分录）。
        static List<RedoRow> OwnReceivables(List<RedoRow> rows, List<int> bills, int bill, VoucherDoc doc)
        {
            string flag = string.IsNullOrEmpty(doc.Flag) ? "AR" : doc.Flag;
            List<VoucherPart> dw = ArapVoucherDoc.IsReceipt(doc.DocKind) ? DwParts(doc) : null;
            List<RedoRow> own = new List<RedoRow>();
            for (int i = 0; i < rows.Count; i++)
            {
                RedoRow row = rows[i];
                if (bills[i] == bill && IsArapControl(row.Other, flag)
                    && (dw == null || dw.Exists(delegate(VoucherPart part) { return Amount(row, part) != 0; })))
                {
                    own.Add(row);
                }
            }
            return own;
        }

        static bool IsArapControl(string other, string flag)
        {
            if (string.IsNullOrEmpty(other))
            {
                return false;
            }
            string up = other.Trim().ToUpperInvariant();
            return up == flag || up.IndexOf(flag, StringComparison.Ordinal) >= 0;
        }

        static string BillReceivables(List<RedoRow> own, VoucherDoc doc)
        {
            List<VoucherPart> dw = DwParts(doc);
            if (own.Count == 0 || dw.Count == 0)
            {
                return "没有往来分录";
            }
            decimal sum = 0;
            foreach (RedoRow row in own)
            {
                if (!OnDetail(row, dw, doc.Flag == "AP"))
                {
                    return "第 " + Int(row.Entry) + " 行往来分录的方向、科目或往来单位不是这张单据的";
                }
                sum += row.Debit != 0 ? row.Debit : row.Credit;
            }
            decimal total = Totals(new List<VoucherDoc> { doc })[0];
            return sum == total ? null
                : "往来分录合计 " + ArapVoucherRedoRows.Money(sum) + "，往来明细 " + ArapVoucherRedoRows.Money(total);
        }

        // 该行的科目、借贷列、客户 / 供应商是这张单据某一行往来明细上的。
        static bool OnDetail(RedoRow row, List<VoucherPart> dw, bool ap)
        {
            string partner = ap ? row.Supplier : row.Customer;
            return dw.Exists(delegate(VoucherPart part)
            {
                return Amount(row, part) != 0 && Same(row.Account, part.Account) && Same(partner, part.Ctx.Dw);
            });
        }

        // 导入之前（ArapVoucherRedo.Build）：拼好的分录按补回的算法（Partition、Paired）能还原出同样的分录归属、通过往来分录核对、
        // 每行往来明细（含票据登记行）还原出同样的分录号，否则导入之后补不回来，409。
        internal static string Reproduces(VoucherPlan plan, List<RedoRow> after)
        {
            VoucherPlan probe = new VoucherPlan();
            probe.Docs = plan.Docs;
            probe.Bills = Partition(after, Totals(plan.Docs));
            if (probe.Bills == null)
            {
                return "分录按单据的往来金额切分不开";
            }
            string wrong = SameBills(probe, plan) ?? Paired(probe, Tagged(plan, after));
            if (wrong != null)
            {
                return wrong;
            }
            for (int bill = 0; bill < plan.Docs.Count; bill++)
            {
                int at = bill;
                if (plan.Docs[bill].Rows.Exists(delegate(Dictionary<string, object> row) { return plan.EntryOf(at, row) != probe.EntryOf(at, row); }))
                {
                    return "单据 " + plan.Docs[bill].Code + " 的往来明细对应的分录与拼出的不同";
                }
            }
            return null;
        }

        static List<RedoRow> Tagged(VoucherPlan plan, List<RedoRow> after)
        {
            string flag = plan.Doc != null ? plan.Doc.Flag : "AR";
            return plan.Controls.Count > 0 ? WithControlMap(after, plan.Controls) : WithControl(after, plan.Controlled, flag);
        }

        // 拼好的分录（FromPlan 不带科目的受控系统）按计划的受控行补上受控标记的副本，供 Receivables 认往来分录。
        internal static List<RedoRow> WithControl(List<RedoRow> after, List<int> controlled)
        {
            return WithControl(after, controlled, "AR");
        }

        internal static List<RedoRow> WithControlMap(List<RedoRow> after, Dictionary<int, string> controls)
        {
            List<RedoRow> rows = new List<RedoRow>();
            foreach (RedoRow row in after)
            {
                RedoRow copy = row.Copy();
                string role;
                copy.Other = controls.TryGetValue(row.Entry, out role) ? (role ?? "") : "";
                rows.Add(copy);
            }
            return rows;
        }

        internal static List<RedoRow> WithControl(List<RedoRow> after, List<int> controlled, string flag)
        {
            string f = string.IsNullOrEmpty(flag) ? "AR" : flag;
            List<RedoRow> rows = new List<RedoRow>();
            foreach (RedoRow row in after)
            {
                RedoRow copy = row.Copy();
                copy.Other = controlled.Contains(row.Entry) ? f : "";
                rows.Add(copy);
            }
            return rows;
        }
    }
}
