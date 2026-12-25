using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // --selftest 的凭证重做（arap/voucher/redo）：往来明细与分录逐条核对（ArapVoucherRedoNorm.Paired / Reproduces）——分录金额等于归到它的
    // 明细行合计、票据登记行、项目辅助项、现金 / 银行结算的拒绝、零额行和空往来单位；补回后明细指向的核对。不连库、不建 COM。
    internal static class ArapVoucherRedoPairSelfTest
    {
        const string Cus = "C900001";
        const string Day = "2026-09-30";

        public static void Run()
        {
            CheckAmounts();
            CheckAimed();
            CheckNoteRow();
            CheckItem();
            CheckZeroFirst();
            CheckHeadPartner();
            CheckNoncash();
            CheckCash();
            CheckStripped();
        }

        // 明细 40、20 在 1122，53 在 1123：分录 50 / 63 合计相同但逐条不符，不认；60 / 53 相符。
        static void CheckAmounts()
        {
            VoucherDoc doc = ThreeLines();
            List<RedoRow> wrong = ArapVoucherRedoSplitSelfTest.Invoice(ArapVoucherRedoSplitSelfTest.Ar(1, "1122", 50m),
                ArapVoucherRedoSplitSelfTest.Ar(2, "1123", 63m));
            VoucherPlan shell = ArapVoucherRedoSplitSelfTest.Shell("0,0,0,0", doc);
            Expect("rp amounts", ArapVoucherRedoNorm.Receivables(wrong, shell.Bills, shell.Docs) == null
                && Has(ArapVoucherRedoNorm.Paired(shell, wrong), "第 1 行往来分录的金额") && shell.Entries.Count == 0);
            Expect("rp amounts back", !ArapVoucherRedoSplitSelfTest.Back("11=1,12=2,13=1", "0,0,0,0", wrong, doc));
            shell = Shell60();
            Expect("rp amounts ok", shell.Entries["11"] == 1 && shell.Entries["12"] == 2 && shell.Entries["13"] == 1);
        }

        static VoucherDoc ThreeLines()
        {
            return ArapVoucherRedoSplitSelfTest.Doc("SV001", ArapVoucherRedoSplitSelfTest.Dw("11", "1122", 40m),
                ArapVoucherRedoSplitSelfTest.Dw("12", "1123", 53m), ArapVoucherRedoSplitSelfTest.Dw("13", "1122", 20m));
        }

        static VoucherPlan Shell60()
        {
            VoucherPlan shell = ArapVoucherRedoSplitSelfTest.Shell("0,0,0,0", ThreeLines());
            Expect("rp paired", ArapVoucherRedoNorm.Paired(shell, ArapVoucherRedoSplitSelfTest.Invoice(ArapVoucherRedoSplitSelfTest.Ar(1, "1122", 60m),
                ArapVoucherRedoSplitSelfTest.Ar(2, "1123", 53m))) == null);
            return shell;
        }

        // 补回后每行明细都指向它对应的那条分录；没有分录号的行（现金结算）留有旧分录号不算错。
        static void CheckAimed()
        {
            VoucherPlan shell = Shell60();
            List<Dictionary<string, object>> found = new List<Dictionary<string, object>> { Aim("11", "1"), Aim("12", "2"), Aim("13", "1"), Aim("99", "2") };
            Expect("rp aimed", ArapVoucherRedoNorm.Aimed(shell, found));
            found[2] = Aim("13", "2");
            Expect("rp aimed other", !ArapVoucherRedoNorm.Aimed(shell, found));
            found.RemoveAt(2);
            Expect("rp aimed lost", !ArapVoucherRedoNorm.Aimed(shell, found));
        }

        static Dictionary<string, object> Aim(string aid, string ino)
        {
            return new Dictionary<string, object> { { "aid", aid }, { "ino", ino } };
        }

        // 票据登记行（iFlag=3）的科目在凭证上没有分录：导入前就拒绝；科目与结算行相同时跟着它。
        static void CheckNoteRow()
        {
            VoucherDoc doc = Receipt("1121", 113m);
            doc.Rows.Add(Row("43", "3", "1121", 113m, 0m));
            Expect("rp note", ArapVoucherRedoNorm.Reproduces(Plan(doc, false), After(doc, false)) == null);
            doc.Rows[2]["cCode"] = "1129";
            Expect("rp note lost", Has(ArapVoucherRedoNorm.Reproduces(Plan(doc, false), After(doc, false)), "科目 1129"));
        }

        // 核算项目（非存货大类）的往来科目：（项目 X、存货 Y）与（项目 Y、存货 Z）两行各归各的分录；存货大类取存货。
        static void CheckItem()
        {
            Dictionary<string, object> first = Items("11", "X", "Y");
            Dictionary<string, object> second = Items("12", "Y", "Z");
            VoucherDoc doc = ArapVoucherRedoSplitSelfTest.Doc("SV001", first, second);
            List<RedoRow> rows = ArapVoucherRedoSplitSelfTest.Invoice(ItemEntry(1, "X", false), ItemEntry(2, "Y", false));
            Expect("rp item", ArapVoucherRedoSplitSelfTest.Back("11=1,12=2", "0,0,0,0", rows, doc));
            rows = ArapVoucherRedoSplitSelfTest.Invoice(ItemEntry(1, "Z", true), ItemEntry(2, "Y", true));
            Expect("rp item stock", ArapVoucherRedoSplitSelfTest.Back("11=2,12=1", "0,0,0,0", rows, doc));
        }

        static Dictionary<string, object> Items(string aid, string item, string inventory)
        {
            Dictionary<string, object> row = ArapVoucherRedoSplitSelfTest.Dw(aid, "1122", 56.5m);
            row["cItem_Class"] = "01";
            row["cItemCode"] = item;
            row["cInvCode"] = inventory;
            return row;
        }

        static RedoRow ItemEntry(int entry, string item, bool stock)
        {
            RedoRow row = ArapVoucherRedoSplitSelfTest.Ar(entry, "1122", 56.5m);
            row.Item = item;
            row.ItemClass = "01";
            row.ItemByStock = stock;
            return row;
        }

        // 第一行明细金额为 0：方向看有金额的行（发票、收款单同样）。
        static void CheckZeroFirst()
        {
            VoucherDoc doc = ArapVoucherRedoSplitSelfTest.Doc("SV001", ArapVoucherRedoSplitSelfTest.Dw("11", "1122", 0m),
                ArapVoucherRedoSplitSelfTest.Dw("12", "1122", 113m));
            List<RedoRow> rows = ArapVoucherRedoSplitSelfTest.Invoice(ArapVoucherRedoSplitSelfTest.Ar(1, "1122", 113m));
            Expect("rp zero first", ArapVoucherRedoSplitSelfTest.Back("12=1", "0,0,0", rows, doc));
            VoucherDoc receipt = Receipt("1121", 113m);
            receipt.Rows.Insert(1, Row("44", "0", "1122", 0m, 0m));
            Expect("rp zero first receipt", ArapVoucherRedoNorm.Reproduces(Plan(receipt, false), After(receipt, false)) == null);
        }

        // 明细没有往来单位：同制单取表头的客户。
        static void CheckHeadPartner()
        {
            Dictionary<string, object> row = ArapVoucherRedoSplitSelfTest.Dw("11", "1122", 113m);
            row["cDwCode"] = "";
            VoucherDoc doc = ArapVoucherRedoSplitSelfTest.Doc("SV001", row);
            List<RedoRow> rows = ArapVoucherRedoSplitSelfTest.Invoice(ArapVoucherRedoSplitSelfTest.Ar(1, "1122", 113m));
            Expect("rp partner blank", !ArapVoucherRedoSplitSelfTest.Back("11=1", "0,0,0", rows, doc));
            doc.Head = new Dictionary<string, object> { { "cDwCode", Cus } };
            Expect("rp partner head", ArapVoucherRedoSplitSelfTest.Back("11=1", "0,0,0", rows, doc));
        }

        // 票据结算的收款单：结算行、往来行各指各的分录。
        static void CheckNoncash()
        {
            VoucherDoc doc = Receipt("1121", 113m);
            VoucherPlan plan = Plan(doc, false);
            Expect("rp noncash plan", plan.EntryOf(0, doc.Rows[0]) == 1 && plan.EntryOf(0, doc.Rows[1]) == 2);
            Expect("rp noncash back", ArapVoucherRedoNorm.Reproduces(plan, ArapVoucherRedoRows.FromPlan(plan)) == null);
        }

        // 现金 / 银行科目的分录：收付款单拒绝重做，发票不受影响。
        static void CheckCash()
        {
            RedoWork work = new RedoWork();
            work.Before.Add(ArapVoucherRedoRows.Of(new Dictionary<string, object> { { "inid", "1" }, { "ccode", "1002" }, { "bbank", "1" } }));
            work.Ask = new VoucherRedoAsk { Flag = "AR", Kind = "sale_invoice" };
            Expect("rp cash invoice", Refusal(work) == null);
            work.Ask.Kind = "ar_receipt";
            Expect("rp cash receipt", Has(Refusal(work), "不支持原号重做"));
            work.Before[0].Cash = false;
            Expect("rp noncash receipt", Refusal(work) == null);
        }

        static string Refusal(RedoWork work)
        {
            try
            {
                ArapVoucherRedoCheck.NotCash(work);
                return null;
            }
            catch (BridgeException ex)
            {
                return ex.Message;
            }
        }

        // 中断状态的凭证行数上限与制单相同。
        static void CheckStripped()
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            for (int i = 0; i < ArapVoucherPlan.MaxEntries; i++)
            {
                rows.Add(new Dictionary<string, object> { { "p", "9" }, { "sys", "" }, { "outno", "GL0000000004245" }, { "addord", "1" }, { "op", "9" }, { "obd", Day } });
            }
            Expect("rp stripped max", ArapVoucherRedoFind.IsStripped(rows, Day));
            rows.Add(rows[0]);
            Expect("rp stripped over", !ArapVoucherRedoFind.IsStripped(rows, Day));
        }

        // 收款单：一行结算（借 account）、一行往来（贷 1122 113）。
        static VoucherDoc Receipt(string account, decimal amount)
        {
            VoucherDoc doc = ArapVoucherRedoSplitSelfTest.Doc("RC001", Row("41", "6", account, amount, 0m), Row("42", "0", "1122", 0m, 113m));
            doc.Kind = "ar_receipt";
            return doc;
        }

        static Dictionary<string, object> Row(string aid, string flag, string account, decimal debit, decimal credit)
        {
            Dictionary<string, object> row = ArapVoucherRedoSplitSelfTest.Credit(aid, account, credit, Cus);
            row["dm"] = debit.ToString(CultureInfo.InvariantCulture);
            row["iflag"] = flag;
            return row;
        }

        // 按制单的步骤（拼分录、科目属性、合并、排序、回写对应）拼出计划；cash：1122 以外的科目是银行科目。
        static VoucherPlan Plan(VoucherDoc doc, bool cash)
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            foreach (VoucherPart part in ArapVoucherBuild.Parts(null, doc, 2026))
            {
                bool owed = part.Account == "1122";
                GlLine line = ArapVoucherLines.NewLine(part);
                line.Customer = owed ? Cus : "";
                rows.Add(ArapVoucherLines.Row(part, line, new Dictionary<string, object> { { "cother", owed ? "AR" : "" }, { "bbank", cash && !owed ? "1" : "0" } }));
            }
            VoucherPlan plan = new VoucherPlan();
            plan.Docs.Add(doc);
            plan.Doc = doc;
            ArapVoucherPlan.Fill(plan, ArapVoucherPlan.Order(ArapVoucherPlan.Merge(rows)));
            return plan;
        }

        static List<RedoRow> After(VoucherDoc doc, bool cash)
        {
            return ArapVoucherRedoRows.FromPlan(Plan(doc, cash));
        }

        static bool Has(string text, string part)
        {
            return text != null && text.Contains(part);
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
