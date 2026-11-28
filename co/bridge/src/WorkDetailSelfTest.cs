using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的待制单清单续（不连库）：计提坏账参数、票据处理记录的判断（arap/process/voucher 的同一套检查），
    // 以及不加锁的查询语句。
    internal static class WorkDetailSelfTest
    {
        public static void Run()
        {
            CheckProvision();
            CheckNotes();
            CheckSql();
        }

        static void CheckProvision()
        {
            PendGate gate = WorkSelfTest.Gate("AR", true, false);
            Expect("provision ok", Provision(gate, Para(5m, 2024)) == null);
            Expect("provision zero", Provision(gate, Para(0m, 2024)) != null);
            Expect("provision year", Provision(gate, Para(5m, 2023)) != null);
            Expect("provision rows", Provision(gate, Para(5m, 2024), Para(5m, 2024)) != null);
        }

        static string Provision(PendGate gate, params ProcVoucherRow[] rows)
        {
            PendDetail detail = new PendDetail();
            detail.Lines.AddRange(rows);
            return gate.Batch("9F", "HZAR1", WorkSelfTest.Facts(WorkSelfTest.Fact("AR", "9F")), detail);
        }

        static ProcVoucherRow Para(decimal amount, int paraYear)
        {
            ProcVoucherRow row = new ProcVoucherRow();
            row.Ledger = "AR";
            row.Style = "9F";
            row.CancelNo = "HZAR1";
            row.Dm = amount;
            row.RegYear = 2024;
            row.ParaYear = paraYear;
            return row;
        }

        static void CheckNotes()
        {
            Expect("note ok", Note("9D", Sub()) == null);
            Expect("note none", Note("9D") != null);
            Expect("note twice", Note("9D", Sub(), Sub()) != null);
            ProcNoteSub done = Sub();
            done.Pz = "AR0000000000001";
            Expect("note done", Note("9D", done) != null);
            ProcNoteSub bank = Sub();
            bank.Code = "";
            Expect("note bank", Note("9A", bank) != null && Note("9D", bank) != null);
            ProcNoteSub interest = Sub();
            interest.Interest = 1m;
            Expect("note interest", Note("9D", interest) != null && Note("9A", interest) == null);
            ProcNoteSub amount = Sub();
            amount.Amount = 9m;
            Expect("note amount", Note("9A", amount) != null);
            Expect("note back", Note("9C", Sub()) != null);
        }

        // 应收一个票据批次：一行票据往来明细（贷 10），处理记录 subs。
        static string Note(string style, params ProcNoteSub[] subs)
        {
            ProcVoucherRow row = new ProcVoucherRow();
            row.Ledger = "AR";
            row.CancelNo = "PJ1";
            row.VType = "50";
            row.Cm = 10m;
            PendDetail detail = new PendDetail();
            detail.Lines.Add(row);
            detail.Subs.AddRange(subs);
            List<PendFact> facts = WorkSelfTest.Facts(WorkSelfTest.Fact("AR", style));
            return WorkSelfTest.Gate("AR", false, false).Batch(style, "PJ1", facts, detail);
        }

        static ProcNoteSub Sub()
        {
            ProcNoteSub sub = new ProcNoteSub();
            sub.CancelNo = "PJ1";
            sub.Flag = "AR";
            sub.Code = "801";
            sub.Amount = 10m;
            sub.Note = "N1";
            return sub;
        }

        static void CheckSql()
        {
            Reads("para", ArapProcVoucherBad.ParaSql(2, false), ArapProcVoucherBad.ParaSql(2, true), 2);
            Reads("note rows", ArapProcVoucherLoad.RowSql(2, false), ArapProcVoucherLoad.RowSql(2), 4);
            Reads("note subs", ArapProcVoucherNotes.SubSql(2, false), ArapProcVoucherNotes.SubSql(2), 3);
        }

        // 清单用的语句不带锁提示，制单用的带；两者参数个数相同。
        static void Reads(string name, string read, string write, int marks)
        {
            Expect(name, !read.Contains("UPDLOCK") && !read.Contains("HOLDLOCK") && write.Contains("with (UPDLOCK, HOLDLOCK)")
                && read.Split('?').Length - 1 == marks && write.Split('?').Length - 1 == marks);
        }

        static void Expect(string name, bool ok)
        {
            WorkSelfTest.Expect(name, ok);
        }
    }
}
