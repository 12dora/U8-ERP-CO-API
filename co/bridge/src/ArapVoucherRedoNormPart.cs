using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // ArapVoucherRedoNorm 的切分、往来分录核对与明细映射部分（与主文件共用 partial class）。
    internal static partial class ArapVoucherRedoNorm
    {
        // 每张单据的往来金额：原始往来明细（非结算行 iFlag!=6/3）逐行两位舍入后的合计（兼容应收/应付、蓝字/红字）。
        internal static List<decimal> Totals(List<VoucherDoc> docs)
        {
            List<decimal> totals = new List<decimal>();
            foreach (VoucherDoc doc in docs)
            {
                decimal sum = 0;
                foreach (Dictionary<string, object> row in DwRows(doc))
                {
                    decimal dm = WriteoffSql.Num(CoRows.Col(row, "dm"));
                    decimal cm = WriteoffSql.Num(CoRows.Col(row, "cm"));
                    sum += Round(dm != 0 ? dm : cm);
                }
                totals.Add(sum);
            }
            return totals;
        }

        static List<Dictionary<string, object>> DwRows(VoucherDoc doc)
        {
            return doc.Rows.FindAll(delegate(Dictionary<string, object> r)
            {
                string f = CoRows.Col(r, "iflag");
                return f != "6" && f != "3";
            });
        }

        static decimal Round(decimal value)
        {
            return decimal.Round(value, 2, MidpointRounding.AwayFromZero);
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

        // 往来分录与发票往来明细的核对（补回写之前）：bills 是 Partition 的结果。不符返回原因。
        internal static string Receivables(List<RedoRow> rows, List<int> bills, List<VoucherDoc> docs)
        {
            return Receivables(rows, bills, docs, true);
        }

        internal static string Receivables(List<RedoRow> rows, List<int> bills, List<VoucherDoc> docs, bool rowByRow)
        {
            for (int bill = 0; bill < docs.Count; bill++)
            {
                List<RedoRow> own = OwnReceivables(rows, bills, bill, docs[bill]);
                string problem = BillReceivables(own, docs[bill], rowByRow);
                if (problem != null)
                {
                    return "发票 " + docs[bill].Code + "：" + problem;
                }
            }
            return null;
        }

        static List<RedoRow> OwnReceivables(List<RedoRow> rows, List<int> bills, int bill, VoucherDoc doc)
        {
            string flag = string.IsNullOrEmpty(doc.Flag) ? "AR" : doc.Flag;
            bool receipt = ArapVoucherDoc.IsReceipt(doc.DocKind);
            List<Dictionary<string, object>> dw = receipt ? DwRows(doc) : null;
            bool dwDebit = receipt && dw.Count > 0 && WriteoffSql.Num(CoRows.Col(dw[0], "dm")) != 0;
            List<RedoRow> own = new List<RedoRow>();
            for (int i = 0; i < rows.Count; i++)
            {
                if (bills[i] == bill && IsArapControl(rows[i].Other, flag) && MatchesSide(rows[i], receipt, dwDebit))
                {
                    own.Add(rows[i]);
                }
            }
            return own;
        }

        static bool MatchesSide(RedoRow row, bool receipt, bool dwDebit)
        {
            return !receipt || (dwDebit ? row.Debit != 0 : row.Credit != 0);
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

        static string BillReceivables(List<RedoRow> own, VoucherDoc doc, bool rowByRow)
        {
            List<Dictionary<string, object>> dw = DwRows(doc);
            if (own.Count == 0 || dw.Count == 0)
            {
                return "没有往来分录";
            }
            bool debit = WriteoffSql.Num(CoRows.Col(dw[0], "dm")) != 0;
            bool ap = doc.Flag == "AP";
            decimal sum;
            string bad = SumOwn(own, dw, debit, ap, out sum);
            if (bad != null)
            {
                return bad;
            }
            List<decimal> total = Totals(new List<VoucherDoc> { doc });
            if (sum != total[0])
            {
                return "往来分录合计 " + ArapVoucherRedoRows.Money(sum) + "，往来明细 " + ArapVoucherRedoRows.Money(total[0]);
            }
            return rowByRow && own.Count > 1 && own.Count == dw.Count ? RowByRow(own, dw, debit, ap) : null;
        }

        static string SumOwn(List<RedoRow> own, List<Dictionary<string, object>> dw, bool debit, bool ap, out decimal sum)
        {
            sum = 0;
            foreach (RedoRow row in own)
            {
                if ((debit ? row.Credit != 0 : row.Debit != 0) || !OnDetail(row, dw, ap))
                {
                    return "第 " + Int(row.Entry) + " 行往来分录的方向、科目或往来单位不是这张单据的";
                }
                sum += debit ? row.Debit : row.Credit;
            }
            return null;
        }

        // 该行的科目、客户/供应商是这张单据某一行往来明细上的。
        static bool OnDetail(RedoRow row, List<Dictionary<string, object>> detail, bool ap)
        {
            string partner = ap ? row.Supplier : row.Customer;
            foreach (Dictionary<string, object> d in detail)
            {
                if (Same(row.Account, CoRows.Col(d, "cCode")) && Same(partner, CoRows.Col(d, "cDwCode")))
                {
                    return true;
                }
            }
            return false;
        }

        // 一行明细一条往来分录时逐行对应（同顺序）：科目、金额、往来单位相同。
        static string RowByRow(List<RedoRow> own, List<Dictionary<string, object>> detail, bool debit, bool ap)
        {
            for (int i = 0; i < own.Count; i++)
            {
                Dictionary<string, object> d = detail[i];
                string partner = ap ? own[i].Supplier : own[i].Customer;
                decimal amt = debit ? own[i].Debit : own[i].Credit;
                decimal want = Round(WriteoffSql.Num(CoRows.Col(d, debit ? "dm" : "cm")));
                bool same = Same(own[i].Account, CoRows.Col(d, "cCode")) && Same(partner, CoRows.Col(d, "cDwCode")) && amt == want;
                if (!same)
                {
                    return "第 " + Int(own[i].Entry) + " 行往来分录与第 " + Int(i + 1) + " 行往来明细不同";
                }
            }
            return null;
        }

        // 往来明细 Auto_ID → 该单据往来行（及收付款单结算行 iFlag=6 / 票据登记行 iFlag=3）的分录号。
        internal static void Entries(VoucherPlan shell)
        {
            Entries(shell, null);
        }

        internal static void Entries(VoucherPlan shell, List<RedoRow> rows)
        {
            for (int bill = 0; bill < shell.Docs.Count; bill++)
            {
                MapBillEntries(shell, rows, bill);
            }
        }

        static void MapBillEntries(VoucherPlan shell, List<RedoRow> rows, int bill)
        {
            VoucherDoc doc = shell.Docs[bill];
            string flag = string.IsNullOrEmpty(doc.Flag) ? "AR" : doc.Flag;
            bool receipt = ArapVoucherDoc.IsReceipt(doc.DocKind);
            List<Dictionary<string, object>> dw = DwRows(doc);
            bool dwDebit = dw.Count > 0 && WriteoffSql.Num(CoRows.Col(dw[0], "dm")) != 0;
            List<int> own = new List<int>();
            List<int> settle = new List<int>();
            for (int i = 0; i < shell.Bills.Count; i++)
            {
                if (shell.Bills[i] != bill)
                {
                    continue;
                }
                int entry = i + 1;
                if (IsDwEntry(shell, rows, entry, flag, receipt, dwDebit))
                {
                    own.Add(entry);
                }
                else
                {
                    settle.Add(entry);
                }
            }
            MapEntries(shell, dw, own);
            MapEntries(shell, doc.Rows.FindAll(delegate(Dictionary<string, object> r) { return CoRows.Col(r, "iflag") == "6"; }), settle);
            FillByAccount(shell, rows, bill);
        }

        static void FillByAccount(VoucherPlan shell, List<RedoRow> rows, int bill)
        {
            if (rows == null)
            {
                return;
            }
            for (int i = 0; i < shell.Bills.Count && i < rows.Count; i++)
            {
                string key = VoucherPlan.AccountKey(bill, rows[i].Account);
                if (shell.Bills[i] == bill && !shell.ByAccount.ContainsKey(key))
                {
                    shell.ByAccount[key] = i + 1;
                }
            }
        }

        static bool IsDwEntry(VoucherPlan shell, List<RedoRow> rows, int entry, string flag, bool receipt, bool dwDebit)
        {
            string role;
            bool hasRole = shell.Controls.TryGetValue(entry, out role);
            bool arap = hasRole ? IsArapControl(role, flag) : shell.Controlled.Contains(entry);
            if (!arap || !receipt || rows == null || entry - 1 >= rows.Count)
            {
                return arap;
            }
            RedoRow row = rows[entry - 1];
            return dwDebit ? row.Debit != 0 : row.Credit != 0;
        }

        static void MapEntries(VoucherPlan shell, List<Dictionary<string, object>> rows, List<int> entries)
        {
            if (rows.Count == 0 || (entries.Count != 1 && entries.Count != rows.Count))
            {
                return;
            }
            for (int i = 0; i < rows.Count; i++)
            {
                shell.Entries[CoRows.Col(rows[i], "aid")] = entries.Count == 1 ? entries[0] : entries[i];
            }
        }

        // 导入之前（ArapVoucherRedo.Build）：拼好的分录按补回的算法（Partition、Receivables、Entries）能还原出同样的分录归属、
        // 通过补回前的往来分录核对、还原出同样的明细对应，否则导入之后补不回来，409。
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
            foreach (KeyValuePair<int, string> pair in plan.Controls)
            {
                probe.Controls[pair.Key] = pair.Value;
            }
            string bills = SameBills(probe, plan);
            if (bills != null)
            {
                return bills;
            }
            string flag = plan.Doc != null && !string.IsNullOrEmpty(plan.Doc.Flag) ? plan.Doc.Flag : "AR";
            List<RedoRow> tagged = plan.Controls.Count > 0
                ? WithControlMap(after, plan.Controls)
                : WithControl(after, plan.Controlled, flag);
            string wrong = Receivables(tagged, probe.Bills, plan.Docs);
            if (wrong != null)
            {
                return wrong;
            }
            Entries(probe, after);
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
