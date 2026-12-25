using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // --selftest 的凭证重做（arap/voucher/redo）：一张单据的往来分录分在几个科目上或没有合并时，明细行对分录的规则
    // （ArapVoucherRedoMap）、没有分录的行，以及响应里每张单据现在的整张摘要（ArapVoucherRedoKeep.Wholes）。不连库、不建 COM。
    internal static class ArapVoucherRedoSplitSelfTest
    {
        const string Cus = "C900001";
        const string Sup = "S900001";

        public static void Run()
        {
            CheckSplit();
            CheckUnmerged();
            CheckDept();
            CheckMerged();
            CheckReceipt();
            CheckZeroNet();
            CheckMismatch();
            CheckPayable();
            CheckWholeDigest();
            CheckNoTaxDigest();
            CheckMergedDigest();
        }

        // 4 行明细分在 2 个往来科目上（交错）；2 行 2 个科目、分录顺序与明细相反；两个科目的金额对调时不认。
        static void CheckSplit()
        {
            VoucherDoc four = Doc("SV001", Dw("11", "1122", 40m), Dw("12", "1123", 30m), Dw("13", "1122", 20m), Dw("14", "1123", 23m));
            List<RedoRow> rows = Invoice(Ar(1, "1122", 60m), Ar(2, "1123", 53m));
            Expect("rs interleaved", Back("11=1,12=2,13=1,14=2", "0,0,0,0", rows, four));
            VoucherDoc two = Doc("SV001", Dw("11", "1122", 70m), Dw("12", "1123", 43m));
            Expect("rs reversed", Back("11=2,12=1", "0,0,0,0", Invoice(Ar(1, "1123", 43m), Ar(2, "1122", 70m)), two));
            Expect("rs swapped amounts", !Back("11=2,12=1", "0,0,0,0", Invoice(Ar(1, "1123", 70m), Ar(2, "1122", 43m)), two));
        }

        // 合并关着、同一科目两行：按顺序一行一条、金额逐一相等；顺序不符或行数与分录数不同时不认。
        static void CheckUnmerged()
        {
            VoucherDoc doc = Doc("SV001", Dw("31", "1122", 70m), Dw("32", "1122", 43m));
            Expect("rs unmerged", Back("31=1,32=2", "0,0,0,0", Invoice(Ar(1, "1122", 70m), Ar(2, "1122", 43m)), doc));
            Expect("rs unmerged order", !Back("31=2,32=1", "0,0,0,0", Invoice(Ar(1, "1122", 43m), Ar(2, "1122", 70m)), doc));
            VoucherDoc three = Doc("SV001", Dw("31", "1122", 50m), Dw("32", "1122", 20m), Dw("33", "1122", 43m));
            VoucherPlan shell = Shell("0,0,0,0", three);
            ArapVoucherRedoNorm.Entries(shell, Invoice(Ar(1, "1122", 70m), Ar(2, "1122", 43m)));
            Expect("rs unmerged count", shell.Entries.Count == 0);
        }

        // 同一科目按部门分成两条：按部门对应，与分录顺序无关。
        static void CheckDept()
        {
            Dictionary<string, object> first = Dw("11", "1122", 56.5m);
            Dictionary<string, object> second = Dw("12", "1122", 56.5m);
            first["cDeptCode"] = "D901";
            second["cDeptCode"] = "D902";
            RedoRow a = Ar(1, "1122", 56.5m);
            RedoRow b = Ar(2, "1122", 56.5m);
            a.Dept = "D902";
            b.Dept = "D901";
            Expect("rs dept", Back("11=2,12=1", "0,0,0,0", Invoice(a, b), Doc("SV001", first, second)));
        }

        // 两张单据合并制单，第一张分在两个科目上。
        static void CheckMerged()
        {
            VoucherDoc one = Doc("SV001", Dw("11", "1122", 70m), Dw("12", "1123", 43m));
            VoucherDoc two = Doc("SV002", Dw("21", "1122", 226m));
            List<RedoRow> rows = new List<RedoRow>
            {
                Ar(1, "1122", 70m), Ar(2, "1123", 43m), Ar(3, "1122", 226m), Gl(4, "6001", 0m, 100m), Gl(5, "222101", 0m, 13m),
                Gl(6, "6001", 0m, 200m), Gl(7, "222101", 0m, 26m)
            };
            Expect("rs merged", Back("11=1,12=2,21=3", "0,0,1,0,0,1,1", rows, one, two));
            List<decimal> totals = ArapVoucherRedoNorm.Totals(new List<VoucherDoc> { one, two });
            Expect("rs totals", totals.Count == 2 && totals[0] == 113m && totals[1] == 226m);
        }

        // 收款单两个结算科目：结算行按科目对应。
        static void CheckReceipt()
        {
            Dictionary<string, object> first = Dw("41", "112101", 60m);
            Dictionary<string, object> second = Dw("42", "112102", 53m);
            first["iflag"] = "6";
            second["iflag"] = "6";
            VoucherDoc doc = Doc("RC001", first, second, Credit("43", "1122", 113m, Cus));
            doc.Kind = "ar_receipt";
            RedoRow owed = Gl(3, "1122", 0m, 113m);
            owed.Customer = Cus;
            owed.Other = "AR";
            RedoRow a = Gl(1, "112102", 53m, 0m);
            RedoRow b = Gl(2, "112101", 60m, 0m);
            a.Customer = Cus;
            b.Customer = Cus;
            Expect("rs receipt", Back("41=2,42=1,43=3", "0,0,0", new List<RedoRow> { a, b, owed }, doc));
        }

        // 抵消为 0 的行和零额行没有分录；这些行按科目合计为 0 才算数。
        static void CheckZeroNet()
        {
            VoucherDoc doc = Doc("SV001", Dw("11", "1122", 113m), Dw("12", "1123", 50m), Dw("13", "1123", -50m), Dw("14", "1122", 0m));
            List<RedoRow> rows = Invoice(Ar(1, "1122", 113m));
            Expect("rs zero net", Back("11=1", "0,0,0", rows, doc));
            Expect("rs unentered", ArapVoucherRedoNorm.Paired(Shell("0,0,0", doc), rows) == null);
            doc.Rows.Add(Dw("15", "1123", 5m));
            doc.Rows.Add(Dw("16", "1122", -5m));
            Expect("rs unentered lost", ArapVoucherRedoNorm.Paired(Shell("0,0,0", doc), rows) != null);
            // 没有分录的行（ino_id 0）不影响合并凭证里单据的先后。
            Expect("rs source order", ArapVoucherRedoCheck.SourceRowsSql("sale_invoice").Contains("d.ino_id>0")
                && ArapVoucherRedoCheck.SourceRowsSql("ar_receipt").Contains("d.ino_id>0"));
        }

        static void CheckMismatch()
        {
            VoucherDoc doc = Doc("SV001", Dw("11", "1122", 113m));
            RedoRow other = Ar(1, "1122", 113m);
            other.Customer = "C900002";
            List<RedoRow> rows = Invoice(other);
            Expect("rs customer", !Back("11=1", "0,0,0", rows, doc));
            VoucherPlan shell = Shell("0,0,0", doc);
            ArapVoucherRedoNorm.Entries(shell, rows);
            Expect("rs customer unmapped", shell.Entries.Count == 0);
        }

        // 采购发票：应付在贷方、往来单位是供应商。
        static void CheckPayable()
        {
            VoucherDoc doc = Doc("PV001", Credit("51", "2202", 70m, Sup), Credit("52", "2203", 43m, Sup));
            doc.Flag = "AP";
            doc.Kind = "purchase_invoice";
            RedoRow a = Gl(3, "2203", 0m, 43m);
            RedoRow b = Gl(4, "2202", 0m, 70m);
            a.Supplier = Sup;
            b.Supplier = Sup;
            a.Other = "AP";
            b.Other = "AP";
            List<RedoRow> rows = new List<RedoRow> { Gl(1, "1401", 100m, 0m), Gl(2, "222102", 13m, 0m), a, b };
            Expect("rs payable", Back("51=4,52=3", "0,0,0,0", rows, doc));
        }

        // 有销项税分录：整张摘要取它。
        static void CheckWholeDigest()
        {
            RedoWork work = Work("SV001");
            Split(work, 0, 101, "A", "B");
            work.Before.Add(Digest(5, "222101", "整张", 0m, 39m, "SV001"));
            Expect("rs digest tax", Wholes(work) == "整张");
        }

        // 没有销项税：一条往来分录时就是它的摘要；两条往来分录摘要相同时取它，不同时判断不出（null）。
        static void CheckNoTaxDigest()
        {
            RedoWork one = Work("SV001");
            one.Before.Add(Receivable(1, "1122", "A", "SV001"));
            one.Before.Add(Digest(2, "6001", "A", 0m, 100m, "SV001"));
            one.Lines.Add(Line(0, 101, 100m));
            one.Current[101] = "6001";
            Detail(one.Docs[0], "101", 1);
            Expect("rs digest one", Wholes(one) == "A");
            RedoWork same = Work("SV001");
            Split(same, 0, 101, "A", "A");
            Expect("rs digest same", Wholes(same) == "A");
            RedoWork two = Work("SV001");
            Split(two, 0, 101, "A", "B");
            Expect("rs digest unknown", Wholes(two) == "null" && two.WholeGuessed[0]);
            Dictionary<string, object> view = (Dictionary<string, object>)ArapVoucherRedoKeep.BillsView(two.Docs, two.Lines, two.BillDigests)[0];
            Expect("rs digest view", view.ContainsKey("digest") && view["digest"] == null);
        }

        // 合并凭证里一张分在两个科目上、判断不出，另一张有销项税。
        static void CheckMergedDigest()
        {
            RedoWork work = Work("SV001", "SV002");
            Split(work, 0, 101, "A", "B");
            work.Before.Add(Receivable(5, "1122", "W2", "SV002"));
            work.Before.Add(Digest(6, "222101", "W2", 0m, 13m, "SV002"));
            Expect("rs digest merged", Wholes(work) == "null,W2");
        }

        // 一张单据两行发票分在两个往来科目上：分录号 1、2 是往来，3、4 是收入。
        static void Split(RedoWork work, int bill, int line, string first, string second)
        {
            string code = work.Docs[bill].Code;
            work.Before.Add(Receivable(1, "1122", first, code));
            work.Before.Add(Receivable(2, "1123", second, code));
            work.Before.Add(Digest(3, "6001", first, 0m, 100m, code));
            work.Before.Add(Digest(4, "6001", second, 0m, 200m, code));
            work.Lines.Add(Line(bill, line, 100m));
            work.Lines.Add(Line(bill, line + 1, 200m));
            work.Current[line] = "6001";
            work.Current[line + 1] = "6001";
            Detail(work.Docs[bill], Text(line), 1);
            Detail(work.Docs[bill], Text(line + 1), 2);
        }

        static string Wholes(RedoWork work)
        {
            ArapVoucherRedoKeep.Wholes(work, ArapVoucherRedoKeep.CurrentDigests(work));
            return string.Join(",", work.BillDigests.ConvertAll<string>(delegate(string d) { return d ?? "null"; }).ToArray());
        }

        // 导入前能否补回：want 是「明细 Auto_ID=分录号」，bills 是各分录所属单据；受控分录按行上的 Other。
        internal static bool Back(string want, string bills, List<RedoRow> rows, params VoucherDoc[] docs)
        {
            VoucherPlan plan = Shell(bills, docs);
            foreach (string pair in want.Split(','))
            {
                string[] part = pair.Split('=');
                plan.Entries[part[0]] = int.Parse(part[1], CultureInfo.InvariantCulture);
            }
            foreach (RedoRow row in rows)
            {
                if (row.Other.Length > 0)
                {
                    plan.Controls[row.Entry] = row.Other;
                }
            }
            return ArapVoucherRedoNorm.Reproduces(plan, rows) == null;
        }

        internal static VoucherPlan Shell(string bills, params VoucherDoc[] docs)
        {
            VoucherPlan plan = new VoucherPlan();
            plan.Docs.AddRange(docs);
            plan.Doc = docs[0];
            foreach (string bill in bills.Split(','))
            {
                plan.Bills.Add(int.Parse(bill, CultureInfo.InvariantCulture));
            }
            return plan;
        }

        internal static VoucherDoc Doc(string code, params Dictionary<string, object>[] rows)
        {
            VoucherDoc doc = new VoucherDoc();
            doc.Code = code;
            doc.Flag = "AR";
            doc.Rows.AddRange(rows);
            return doc;
        }

        // 借方明细行（客户 C900001）。
        internal static Dictionary<string, object> Dw(string aid, string account, decimal amount)
        {
            Dictionary<string, object> row = Credit(aid, account, 0m, Cus);
            row["dm"] = amount.ToString(CultureInfo.InvariantCulture);
            return row;
        }

        internal static Dictionary<string, object> Credit(string aid, string account, decimal amount, string partner)
        {
            return new Dictionary<string, object>
            {
                { "aid", aid }, { "iflag", "0" }, { "cCode", account }, { "dm", "0" },
                { "cm", amount.ToString(CultureInfo.InvariantCulture) }, { "cDwCode", partner }
            };
        }

        // 销售发票凭证：给定的往来分录之后是收入和销项税（合计 100 + 13）。
        internal static List<RedoRow> Invoice(params RedoRow[] owed)
        {
            List<RedoRow> rows = new List<RedoRow>(owed);
            rows.Add(Gl(owed.Length + 1, "6001", 0m, 100m));
            rows.Add(Gl(owed.Length + 2, "222101", 0m, 13m));
            return rows;
        }

        internal static RedoRow Ar(int entry, string account, decimal debit)
        {
            RedoRow row = Gl(entry, account, debit, 0m);
            row.Customer = Cus;
            row.Other = "AR";
            return row;
        }

        internal static RedoRow Gl(int entry, string account, decimal debit, decimal credit)
        {
            RedoRow row = new RedoRow();
            row.Entry = entry;
            row.Account = account;
            row.Debit = debit;
            row.Credit = credit;
            return row;
        }

        static RedoWork Work(params string[] codes)
        {
            RedoWork work = new RedoWork();
            work.Docs = new List<VoucherDoc>();
            foreach (string code in codes)
            {
                work.Docs.Add(Doc(code));
            }
            work.Taxes.Add("222101");
            return work;
        }

        static RedoRow Digest(int entry, string account, string digest, decimal debit, decimal credit, string code)
        {
            RedoRow row = Gl(entry, account, debit, credit);
            row.Digest = digest;
            row.BillCode = code;
            return row;
        }

        static RedoRow Receivable(int entry, string account, string digest, string code)
        {
            RedoRow row = Digest(entry, account, digest, 113m, 0m, code);
            row.Other = "AR";
            return row;
        }

        static RedoLine Line(int bill, int id, decimal amount)
        {
            RedoLine line = new RedoLine();
            line.Bill = bill;
            line.Id = id;
            line.Amount = amount;
            return line;
        }

        // 原始往来明细：iBVid = 发票行，ino_id = 所在分录号。
        static void Detail(VoucherDoc doc, string bvid, int entry)
        {
            doc.Rows.Add(new Dictionary<string, object> { { "iflag", "0" }, { "bvid", bvid }, { "ino", Text(entry) } });
        }

        static string Text(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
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
