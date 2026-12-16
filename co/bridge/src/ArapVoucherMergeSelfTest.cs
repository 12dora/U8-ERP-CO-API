using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的制单本单内合并（ArapVoucherPlan.MergeOption / Merge）：销售发票不看 bYPzKMHB 总合并（同 U8：一张多行一种存货的
    // 发票是 往来 1 行、收入 1 行、税金 1 行，往来明细都指向往来行，数量相加）；改写到不同科目的行仍分开；其余单据按选项；
    // 重做时 U8 按发票制的一行往来与重拼的一行往来对得上，一行一条往来的拼法对不上（不变量拒绝）。不连库、不建 COM。
    internal static class ArapVoucherMergeSelfTest
    {
        public static void Run()
        {
            CheckOption();
            CheckOneItem();
            CheckSplit();
            CheckMixedSign();
            CheckRedo();
        }

        static void CheckOption()
        {
            Expect("am sale always", ArapVoucherPlan.MergeOption("sale_invoice") == null);
            Expect("am bill option", ArapVoucherPlan.MergeOption("purchase_invoice") == "bYPzKMHB"
                && ArapVoucherPlan.MergeOption("ar_bill") == "bYPzKMHB" && ArapVoucherPlan.MergeOption("ap_bill") == "bYPzKMHB");
            Expect("am receipt option", ArapVoucherPlan.MergeOption("ar_receipt") == "bSPzKMHB"
                && ArapVoucherPlan.MergeOption("ap_payment") == "bSPzKMHB" && ArapVoucherPlan.MergeOption("ar_refund") == "bSPzKMHB");
        }

        // 6 行同一存货（每行 113 = 100 + 13，数量 2）：往来 678 一行（6 条明细都指向分录 1）、收入 600 数量 12 一行、税金 78 一行。
        static void CheckOneItem()
        {
            List<VoucherRow> rows = ArapVoucherPlan.Order(ArapVoucherPlan.Merge(Invoice(6, null)));
            VoucherPlan plan = Plan(rows);
            List<GlLine> lines = plan.Draft.Lines;
            Expect("am one item rows", lines.Count == 3 && lines[0].Debit == 678m && lines[0].Customer == "C900001"
                && lines[1].Credit == 600m && lines[1].Qty == 12m && lines[1].Item == "INV001" && lines[2].Credit == 78m);
            Expect("am one item entries", AllEntries(plan, 6, 1));
            Expect("am one item income", AllIncome(plan, 6, 2) && plan.Controlled.Count == 1 && plan.Controlled[0] == 1);
        }

        // 明细行 1..n 都指向分录 entry。
        static bool AllEntries(VoucherPlan plan, int n, int entry)
        {
            bool ok = plan.Entries.Count == n;
            for (int i = 1; i <= n; i++)
            {
                int found;
                ok = ok && plan.Entries.TryGetValue(Text(i), out found) && found == entry;
            }
            return ok;
        }

        // n 条收入行都在分录 entry。
        static bool AllIncome(VoucherPlan plan, int n, int entry)
        {
            bool ok = plan.Income.Count == n;
            foreach (IncomeLine line in plan.Income)
            {
                ok = ok && line.Entry == entry;
            }
            return ok;
        }

        // 两行同一存货，第 1 行改写到 600109：收入两行（各自的科目），往来、税金仍各一行。
        static void CheckSplit()
        {
            List<VoucherRow> rows = ArapVoucherPlan.Order(ArapVoucherPlan.Merge(Invoice(2, "600109")));
            Expect("am split rows", rows.Count == 4 && rows[0].Line.Debit == 226m && rows[1].Line.Account == "600109"
                && rows[1].Line.Credit == 100m && rows[2].Line.Account == "600101" && rows[2].Line.Credit == 100m && rows[3].Line.Credit == 26m);
        }

        // 正负混行销售发票（按 U8 应收制单规则）：
        // (1) 同存货正负净额合并成 1 条应收、1 条收入（数量相抵）、1 条税额；
        // (2) 不同存货各留 1 条收入，负行保持贷方红字（负数与负数量）；净应收 / 净税额为 0 时直接消失；
        // (3) 全红字发票三行均在原方向记负数；
        // (4) 同存货正负全部抵消为 0 时以 409「发票合计为 0，无需制单」拒绝。
        static void CheckMixedSign()
        {
            CheckMixedSameInv();
            CheckMixedNetZero();
            CheckMixedAllRed();
            CheckMixedAllZero();
        }

        static void CheckMixedSameInv()
        {
            List<VoucherRow> sameInv = ArapVoucherPlan.Order(ArapVoucherPlan.Merge(MixedRows(
                new string[] { "INV001", "INV001" }, new decimal[] { 1000.00m, -400.00m }, new decimal[] { 130.00m, -52.00m }, new decimal[] { 100m, -40m })));
            ArapVoucherPlan.Balance(sameInv);
            Expect("am mixed same inv count", sameInv.Count == 3 && sameInv[0].Line.Debit == 678.00m);
            Expect("am mixed same inv opp", sameInv[1].Line.Credit == 600.00m && sameInv[1].Line.Qty == 60m && sameInv[2].Line.Credit == 78.00m);
        }

        static void CheckMixedNetZero()
        {
            List<VoucherRow> netZero = ArapVoucherPlan.Order(ArapVoucherPlan.Merge(MixedRows(
                new string[] { "INV001", "INV002" }, new decimal[] { -500.00m, 500.00m }, new decimal[] { -65.00m, 65.00m }, new decimal[] { -50m, 50m })));
            ArapVoucherPlan.Balance(netZero);
            Expect("am mixed net zero 1", netZero.Count == 2 && netZero[0].Line.Debit == 0m && netZero[0].Line.Credit == -500.00m);
            Expect("am mixed net zero 2", netZero[0].Line.Qty == -50m && netZero[0].Line.Item == "INV001");
            Expect("am mixed net zero 3", netZero[1].Line.Credit == 500.00m && netZero[1].Line.Qty == 50m && netZero[1].Line.Item == "INV002");
        }

        static void CheckMixedAllRed()
        {
            List<VoucherRow> fullRed = ArapVoucherPlan.Order(ArapVoucherPlan.Merge(MixedRows(
                new string[] { "INV001" }, new decimal[] { -1000m }, new decimal[] { -130m }, new decimal[] { -100m })));
            ArapVoucherPlan.Balance(fullRed);
            Expect("am full red 1", fullRed.Count == 3 && fullRed[0].Line.Debit == -1130m);
            Expect("am full red 2", fullRed[1].Line.Credit == -1000m && fullRed[1].Line.Qty == -100m && fullRed[2].Line.Credit == -130m);
        }

        static void CheckMixedAllZero()
        {
            List<VoucherRow> empty = ArapVoucherPlan.Merge(MixedRows(
                new string[] { "INV001", "INV001" }, new decimal[] { 500.00m, -500.00m }, new decimal[] { 65.00m, -65.00m }, new decimal[] { 50m, -50m }));
            Expect("am all zero empty", empty.Count == 0);
            bool orderOk = false;
            try
            {
                ArapVoucherPlan.Order(empty);
            }
            catch (BridgeException ex)
            {
                orderOk = ex.Status == 409 && ex.Message == "发票合计为 0，无需制单";
            }
            Expect("am all zero order", orderOk);
            bool balOk = false;
            try
            {
                ArapVoucherPlan.Balance(empty);
            }
            catch (BridgeException ex)
            {
                balOk = ex.Status == 409 && ex.Message == "发票合计为 0，无需制单";
            }
            Expect("am all zero balance", balOk);
        }

        static List<VoucherRow> MixedRows(string[] invs, decimal[] moneys, decimal[] taxes, decimal[] qtys)
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            List<VoucherRow> income = new List<VoucherRow>();
            List<VoucherRow> tax = new List<VoucherRow>();
            for (int i = 0; i < invs.Length; i++)
            {
                decimal sum = moneys[i] + taxes[i];
                VoucherPart dw = Part("1122", true, sum, ArapVoucherBuild.DwPart, i + 1);
                dw.Ctx.Inventory = invs[i];
                rows.Add(Row(dw, "AR", ""));
                VoucherPart sale = Part("600101", false, moneys[i], ArapVoucherBuild.OppPart, i + 1);
                sale.BillLine = Text(2000 + i);
                sale.Ctx.Inventory = invs[i];
                sale.Qty = qtys[i];
                income.Add(Row(sale, "", "KG"));
                VoucherPart t = Part("222101", false, taxes[i], ArapVoucherBuild.OppPart, i + 1);
                t.Ctx.Inventory = invs[i];
                tax.Add(Row(t, "", ""));
            }
            rows.AddRange(income);
            rows.AddRange(tax);
            return rows;
        }

        // U8 按发票制的凭证（往来 1 行）重做：重拼合并后往来 1 行，不变量通过；一行一条往来（6 行）时拒绝。
        static void CheckRedo()
        {
            List<decimal[]> sums = new List<decimal[]> { new decimal[] { 600m, 78m } };
            RedoWork work = Work(Plan(ArapVoucherPlan.Order(ArapVoucherPlan.Merge(Invoice(6, null)))));
            Expect("am redo merged", ArapVoucherRedoCheck.Check(work, sums) == null);
            work = Work(Plan(ArapVoucherPlan.Order(Invoice(6, null))));
            string problem = ArapVoucherRedoCheck.Check(work, sums);
            Expect("am redo unmerged", problem != null && problem.Contains("往来分录 6 行，原凭证 1 行"));
        }

        // 原凭证：往来 678、收入 600、税金 78；After 按计划的分录。
        static RedoWork Work(VoucherPlan plan)
        {
            RedoWork work = new RedoWork();
            work.Before.Add(Redo(1, "1122", 678m, 0m, "AR", "C900001"));
            work.Before.Add(Redo(2, "600101", 0m, 600m, "", ""));
            work.Before.Add(Redo(3, "222101", 0m, 78m, "", ""));
            for (int i = 0; i < plan.Draft.Lines.Count; i++)
            {
                GlLine line = plan.Draft.Lines[i];
                work.After.Add(Redo(i + 1, line.Account, line.Debit, line.Credit, "", line.Customer));
            }
            work.Plan = plan;
            return work;
        }

        static VoucherPlan Plan(List<VoucherRow> rows)
        {
            VoucherPlan plan = new VoucherPlan();
            VoucherDoc doc = new VoucherDoc();
            doc.Code = "SV001";
            plan.Docs.Add(doc);
            plan.Doc = doc;
            ArapVoucherPlan.Fill(plan, rows);
            return plan;
        }

        // 一张 n 行同一存货的销售发票拼出的分录（合并前，同 ArapVoucherBuild：往来、收入按行，税金在后）；
        // first 不为空时第 1 行的收入改写到该科目。
        static List<VoucherRow> Invoice(int n, string first)
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            List<VoucherRow> income = new List<VoucherRow>();
            List<VoucherRow> tax = new List<VoucherRow>();
            for (int i = 1; i <= n; i++)
            {
                rows.Add(Row(Part("1122", true, 113m, ArapVoucherBuild.DwPart, i), "AR", ""));
                VoucherPart sale = Part(i == 1 && first != null ? first : "600101", false, 100m, ArapVoucherBuild.OppPart, i);
                sale.BillLine = Text(1000 + i);
                sale.Qty = 2m;
                income.Add(Row(sale, "", "KG"));
                tax.Add(Row(Part("222101", false, 13m, ArapVoucherBuild.OppPart, i), "", ""));
            }
            rows.AddRange(income);
            rows.AddRange(tax);
            return rows;
        }

        // 往来行记明细 Auto_ID（= 行号）。
        static VoucherPart Part(string account, bool debit, decimal amount, string kind, int line)
        {
            VoucherPart part = new VoucherPart();
            part.Account = account;
            part.Debit = debit;
            part.Amount = amount;
            part.Kind = kind;
            part.Aid = kind == ArapVoucherBuild.DwPart ? Text(line) : "";
            part.Ctx.Inventory = "INV001";
            return part;
        }

        // 科目行（AccountSql 的列）：往来科目受控（cother AR）带客户，有计量单位的收入科目按存货核算项目（辅助项按 Aux 填好的样子）。
        static VoucherRow Row(VoucherPart part, string other, string measure)
        {
            Dictionary<string, object> acct = new Dictionary<string, object>();
            acct["ccode"] = part.Account;
            acct["ccode_name"] = "科目 " + part.Account;
            acct["cother"] = other;
            acct["cmeasure"] = measure;
            GlLine line = ArapVoucherLines.NewLine(part);
            if (part.Kind == ArapVoucherBuild.DwPart)
            {
                line.Customer = "C900001";
            }
            else if (measure.Length > 0)
            {
                line.ItemClass = "00";
                line.Item = part.Ctx.Inventory;
            }
            return ArapVoucherLines.Row(part, line, acct);
        }

        static RedoRow Redo(int entry, string account, decimal debit, decimal credit, string other, string customer)
        {
            RedoRow row = new RedoRow();
            row.Entry = entry;
            row.Account = account;
            row.Debit = debit;
            row.Credit = credit;
            row.Other = other;
            row.Customer = customer;
            row.BillCode = "SV001";
            row.OutSys = "AR";
            return row;
        }

        static string Text(int value)
        {
            return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
