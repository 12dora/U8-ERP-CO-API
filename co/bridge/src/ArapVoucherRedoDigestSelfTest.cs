using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的凭证重做按行摘要（ArapVoucherRedoKeep.CurrentDigests / Wholes / LineDigests / KeepRowDigests、
    // ArapVoucherRedoDigestSolve）：认现在的按行摘要（按金额唯一分配，存货、金额相同而摘要不同的行认不出、进 reset_digest_lines）、
    // 认整张摘要（销项税优先，往来按科目拆开带按行摘要时不误认）、什么都不给的重做分录与摘要不变、没给 digest 时往来与销项税保留原摘要。
    // 不连库、不建 COM。
    internal static class ArapVoucherRedoDigestSelfTest
    {
        const string Code = "SOZP0000000001";

        public static void Run()
        {
            CheckKeep();
            CheckSameItem();
            CheckLoose();
            CheckSplitReceivable();
            CheckRowDigests();
            CheckRed();
            CheckOppositeTax();
            CheckTwelve();
        }

        // 101「甲A」、102 整张、103「丙C」认得出；104、105 存货金额相同、摘要不同（「丁1」「丁2」）：分不出，进 reset_digest_lines。
        static void CheckKeep()
        {
            RedoWork work = Work();
            work.Before.Add(Redo(1, "1122", "整张", -539m, "", "AR"));
            AddRevenue(work, "甲A", "INV1", "整张", "INV2", "丙C", "INV3", "丁1", "INV4", "丁2", "INV4");
            work.Before.Add(Redo(7, "222101", "整张", 39m, "", ""));
            AddLines(work, 100m, "INV1", "INV2", "INV3", "INV4", "INV4");
            Dictionary<int, string> found = ArapVoucherRedoKeep.CurrentDigests(work);
            Expect("rdd found", found.Count == 3 && found[101] == "甲A" && found[102] == "整张" && found[103] == "丙C");
            List<string> wholes = ArapVoucherRedoKeep.Wholes(work, found);
            Dictionary<int, string> given = new Dictionary<int, string>();
            given[103] = "新C";
            Dictionary<int, string> lines = ArapVoucherRedoKeep.LineDigests(given, work, found, wholes);
            Expect("rdd keep", wholes[0] == "整张" && lines.Count == 2 && lines[103] == "新C" && lines[101] == "甲A");
            Expect("rdd reset", string.Join(",", work.ResetDigests.ConvertAll<string>(delegate(int id) { return id.ToString(); }).ToArray()) == "104,105");
            Dictionary<int, string> none = ArapVoucherRedoKeep.LineDigests(new Dictionary<int, string>(), work, found, wholes);
            Expect("rdd keep none", none.Count == 2 && none[101] == "甲A" && none[103] == "丙C");
            // 收入分录都是整张摘要：什么也不记，不报 reset（与原来逐字相同）。
            foreach (RedoRow row in work.Before)
            {
                row.Digest = "整张";
            }
            found = ArapVoucherRedoKeep.CurrentDigests(work);
            Expect("rdd plain", ArapVoucherRedoKeep.LineDigests(new Dictionary<int, string>(), work, found, wholes).Count == 0
                && work.ResetDigests.Count == 0);
        }

        // 同存货 101、102（各 100）合并成 200「A」，103「B」：什么都不给重做，分录和摘要不变。
        static void CheckSameItem()
        {
            RedoWork work = Work();
            work.Before.Add(Redo(1, "1122", "W", -339m, "", "AR"));
            work.Before.Add(Redo(2, "6001", "A", 200m, "INV1", ""));
            work.Before.Add(Redo(3, "6001", "B", 100m, "INV2", ""));
            work.Before.Add(Redo(4, "222101", "W", 39m, "", ""));
            AddLines(work, 100m, "INV1", "INV1", "INV2");
            Dictionary<int, string> lines = Plan(work);
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(ArapVoucherLineDigestSelfTest.Row("1122", 113m, true, false, "101"));
            rows.Add(ArapVoucherLineDigestSelfTest.Row("1122", 113m, true, false, "102"));
            rows.Add(ArapVoucherLineDigestSelfTest.Row("1122", 113m, true, false, "103"));
            rows.Add(ArapVoucherLineDigestSelfTest.Item(ArapVoucherLineDigestSelfTest.Row("6001", 100m, false, true, "101"), "INV1"));
            rows.Add(ArapVoucherLineDigestSelfTest.Item(ArapVoucherLineDigestSelfTest.Row("6001", 100m, false, true, "102"), "INV1"));
            rows.Add(ArapVoucherLineDigestSelfTest.Item(ArapVoucherLineDigestSelfTest.Row("6001", 100m, false, true, "103"), "INV2"));
            rows.Add(ArapVoucherLineDigestSelfTest.Row("222101", 39m, false, false, "101", "102", "103"));
            List<VoucherRow> merged = ArapVoucherPlan.Merge(rows, lines, "W");
            Expect("rdd same item", Digests(merged, lines, "W") == "W|A|B|W" && merged[1].Line.Credit == 200m && work.ResetDigests.Count == 0);
        }

        // 不核算存货的科目（分录不带项目）：X/Y/Z 金额 100、200、300 分得唯一，认得出；P/Q 两行各 100、存货不同，分法有两种，认不出。
        static void CheckLoose()
        {
            RedoWork work = Work();
            work.Before.Add(Redo(1, "1122", "W", -678m, "", "AR"));
            work.Before.Add(Redo(2, "6001", "X", 100m, "", ""));
            work.Before.Add(Redo(3, "6001", "Y", 200m, "", ""));
            work.Before.Add(Redo(4, "6001", "Z", 300m, "", ""));
            work.Before.Add(Redo(5, "222101", "W", 78m, "", ""));
            work.Lines.Add(Line(101, "I1", 100m));
            work.Lines.Add(Line(102, "I2", 200m));
            work.Lines.Add(Line(103, "I3", 300m));
            Current(work);
            Dictionary<int, string> found = ArapVoucherRedoKeep.CurrentDigests(work);
            Expect("rdd xyz", found.Count == 3 && found[101] == "X" && found[102] == "Y" && found[103] == "Z");
            RedoWork pq = Work();
            pq.Before.Add(Redo(1, "1122", "W", -226m, "", "AR"));
            pq.Before.Add(Redo(2, "6001", "P", 100m, "", ""));
            pq.Before.Add(Redo(3, "6001", "Q", 100m, "", ""));
            pq.Before.Add(Redo(4, "222101", "W", 26m, "", ""));
            pq.Lines.Add(Line(101, "I1", 100m));
            pq.Lines.Add(Line(102, "I2", 100m));
            Current(pq);
            Dictionary<int, string> none = ArapVoucherRedoKeep.CurrentDigests(pq);
            ArapVoucherRedoKeep.LineDigests(new Dictionary<int, string>(), pq, none, ArapVoucherRedoKeep.Wholes(pq, none));
            Expect("rdd pq", none.Count == 0 && pq.ResetDigests.Count == 2);
        }

        // 往来按存货分在两个科目上（112201 含 101「A」，112202 含 102、103「B」），没有销项税：整张摘要不能误认成往来行上的按行摘要，
        // 什么都不给重做，分录和摘要不变（同 ArapVoucherLineDigestSelfTest.CheckSubset 的形状）。
        static void CheckSplitReceivable()
        {
            RedoWork work = Work();
            work.Before.Add(Redo(1, "112201", "A", -113m, "", "AR"));
            work.Before.Add(Redo(2, "112202", "B", -226m, "", "AR"));
            work.Before.Add(Redo(3, "6001", "A", 100m, "", ""));
            work.Before.Add(Redo(4, "6001", "B", 500m, "", ""));
            work.Lines.Add(Line(101, "I1", 100m));
            work.Lines.Add(Line(102, "I2", 200m));
            work.Lines.Add(Line(103, "I3", 300m));
            Current(work);
            Detail(work.Docs[0], "101", 1);
            Detail(work.Docs[0], "102", 2);
            Detail(work.Docs[0], "103", 2);
            Dictionary<int, string> lines = Plan(work);
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(ArapVoucherLineDigestSelfTest.Row("112201", 113m, true, false, "101"));
            rows.Add(ArapVoucherLineDigestSelfTest.Row("112202", 113m, true, false, "102"));
            rows.Add(ArapVoucherLineDigestSelfTest.Row("112202", 113m, true, false, "103"));
            rows.Add(ArapVoucherLineDigestSelfTest.Row("6001", 100m, false, true, "101"));
            rows.Add(ArapVoucherLineDigestSelfTest.Row("6001", 200m, false, true, "102"));
            rows.Add(ArapVoucherLineDigestSelfTest.Row("6001", 300m, false, true, "103"));
            string whole = ArapVoucherRedoKeep.Wholes(work, ArapVoucherRedoKeep.CurrentDigests(work))[0];
            List<VoucherRow> merged = ArapVoucherPlan.Merge(rows, lines, whole);
            Expect("rdd split", merged.Count == 4 && Digests(merged, lines, whole) == "A|B|A|B" && work.ResetDigests.Count == 0);
            // 整张摘要是猜的（没有销项税、往来行都带按行摘要），认出的按行摘要不全相同：全部保留；带新 digest W2 重做，
            // 101 仍是 A，往来行仍是 A / B。
            Expect("rdd split pinned", lines.Count == 3 && lines[101] == "A" && lines[102] == "B" && lines[103] == "B");
            List<VoucherRow> again = ArapVoucherPlan.Merge(SplitRows(), lines, "W2");
            Expect("rdd split digest", Digests(again, lines, "W2") == "A|B|A|B");
        }

        static List<VoucherRow> SplitRows()
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(ArapVoucherLineDigestSelfTest.Row("112201", 113m, true, false, "101"));
            rows.Add(ArapVoucherLineDigestSelfTest.Row("112202", 113m, true, false, "102"));
            rows.Add(ArapVoucherLineDigestSelfTest.Row("112202", 113m, true, false, "103"));
            rows.Add(ArapVoucherLineDigestSelfTest.Row("6001", 100m, false, true, "101"));
            rows.Add(ArapVoucherLineDigestSelfTest.Row("6001", 200m, false, true, "102"));
            rows.Add(ArapVoucherLineDigestSelfTest.Row("6001", 300m, false, true, "103"));
            return rows;
        }

        // 12 行（剪枝后在步数内）：金额各不相同、不带项目，每行一条分录，都认得出；12 行分 3 种存货、每种合成一条分录，同样都认得出。
        static void CheckTwelve()
        {
            RedoWork work = Work();
            for (int i = 0; i < 12; i++)
            {
                work.Lines.Add(Line(101 + i, "I" + i.ToString(), 100m + i * 7m));
                work.Before.Add(Redo(2 + i, "6001", "D" + i.ToString(), 100m + i * 7m, "", ""));
            }
            Current(work);
            Expect("rdd twelve", ArapVoucherRedoKeep.CurrentDigests(work).Count == 12);
            RedoWork items = Work();
            for (int g = 0; g < 3; g++)
            {
                decimal sum = 0;
                for (int k = 0; k < 4; k++)
                {
                    decimal amount = 100m + (g * 4 + k) * 3m;
                    items.Lines.Add(Line(101 + g * 4 + k, "INV" + g.ToString(), amount));
                    sum += amount;
                }
                items.Before.Add(Redo(2 + g, "6001", "G" + g.ToString(), sum, "INV" + g.ToString(), ""));
            }
            Current(items);
            Dictionary<int, string> found = ArapVoucherRedoKeep.CurrentDigests(items);
            Expect("rdd twelve items", found.Count == 12 && found[101] == "G0" && found[112] == "G2");
        }

        // 没给 digest：往来分录保留原来那一行的摘要，销项税分录保留同科目同金额原分录的摘要，收入分录不动。
        static void CheckRowDigests()
        {
            RedoWork work = Work();
            work.Before.Add(Redo(1, "1122", "旧往来", -139m, "", "AR"));
            work.Before.Add(Redo(2, "6001", "旧收入", 100m, "INV1", ""));
            work.Before.Add(Redo(3, "222101", "旧税", 39m, "", ""));
            VoucherPlan plan = new VoucherPlan();
            plan.Docs = work.Docs;
            string[] accounts = new string[] { "1122", "6001", "222101" };
            decimal[] credits = new decimal[] { 0, 100m, 39m };
            for (int i = 0; i < accounts.Length; i++)
            {
                GlLine line = new GlLine();
                line.Account = accounts[i];
                line.Debit = i == 0 ? 139m : 0;
                line.Credit = credits[i];
                line.Digest = "新";
                plan.Draft.Lines.Add(line);
                plan.Bills.Add(0);
            }
            plan.Controlled.Add(1);
            ArapVoucherRedoKeep.KeepRowDigests(work, plan);
            Expect("rdd rows", plan.Draft.Lines[0].Digest == "旧往来" && plan.Draft.Lines[1].Digest == "新" && plan.Draft.Lines[2].Digest == "旧税");
        }

        // 红字发票的收入分录是负数：按行摘要认不出，带不同于整张摘要的摘要时各行进 reset_digest_lines。
        static void CheckRed()
        {
            RedoWork work = Work();
            work.Before.Add(Signed(1, "1122", "整张", -339m, 0m, "AR"));
            work.Before.Add(Signed(2, "6001", "甲A", 0m, -100m, ""));
            work.Before.Add(Signed(3, "6001", "乙B", 0m, -200m, ""));
            work.Before.Add(Signed(4, "222101", "整张", 0m, -39m, ""));
            work.Lines.Add(Line(101, "I1", -100m));
            work.Lines.Add(Line(102, "I2", -200m));
            Current(work);
            Dictionary<int, string> lines = Plan(work);
            Expect("rdd red", lines.Count == 0 && work.ResetDigests.Count == 2 && work.ResetDigests[0] == 101 && work.ResetDigests[1] == 102);
        }

        // 税金科目列在借贷另一方（opposite_accounts）、没给 digest：保留原税金分录的摘要；红字（负数）税金分录同样保留。
        static void CheckOppositeTax()
        {
            Expect("rdd opposite tax", KeptTaxDigest(-39m, 0m) == "旧税");
            Expect("rdd income kept", KeptTaxDigest(0m, 39m, true) == "新" && KeptTaxDigest(0m, 39m) == "旧税");
            Expect("rdd red tax", KeptTaxDigest(0m, -39m) == "旧税" && KeptTaxDigest(39m, 0m) == "旧税");
        }

        // 原凭证与拼出的税金分录借贷相同时，拼出分录最后的摘要。
        static string KeptTaxDigest(decimal debit, decimal credit)
        {
            return KeptTaxDigest(debit, credit, false);
        }

        // income：这条分录是改写到税金科目上的收入。
        static string KeptTaxDigest(decimal debit, decimal credit, bool income)
        {
            RedoWork work = Work();
            work.Before.Add(Signed(1, "222101", "旧税", debit, credit, ""));
            VoucherPlan plan = new VoucherPlan();
            plan.Docs = work.Docs;
            GlLine line = new GlLine();
            line.Account = "222101";
            line.Debit = debit;
            line.Credit = credit;
            line.Digest = "新";
            plan.Draft.Lines.Add(line);
            plan.Bills.Add(0);
            if (income)
            {
                IncomeLine one = new IncomeLine();
                one.Entry = 1;
                plan.Income.Add(one);
            }
            ArapVoucherRedoKeep.KeepRowDigests(work, plan);
            return plan.Draft.Lines[0].Digest;
        }

        static RedoRow Signed(int entry, string account, string digest, decimal debit, decimal credit, string other)
        {
            RedoRow row = Redo(entry, account, digest, 0m, "", other);
            row.Debit = debit;
            row.Credit = credit;
            return row;
        }

        static Dictionary<int, string> Plan(RedoWork work)
        {
            Dictionary<int, string> found = ArapVoucherRedoKeep.CurrentDigests(work);
            List<string> wholes = ArapVoucherRedoKeep.Wholes(work, found);
            return ArapVoucherRedoKeep.LineDigests(new Dictionary<int, string>(), work, found, wholes);
        }

        static RedoWork Work()
        {
            RedoWork work = new RedoWork();
            VoucherDoc doc = new VoucherDoc();
            doc.Code = Code;
            work.Docs = new List<VoucherDoc>();
            work.Docs.Add(doc);
            work.Taxes.Add("222101");
            return work;
        }

        // 收入分录：成对的（摘要、项目），分录号从 2 起，每条贷方 100。
        static void AddRevenue(RedoWork work, params string[] pairs)
        {
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                work.Before.Add(Redo(2 + i / 2, "6001", pairs[i], 100m, pairs[i + 1], ""));
            }
        }

        // 发票行：AutoID 从 101 起，金额 amount，存货依次给出；现在的科目都是 6001。
        static void AddLines(RedoWork work, decimal amount, params string[] items)
        {
            for (int i = 0; i < items.Length; i++)
            {
                work.Lines.Add(Line(101 + i, items[i], amount));
            }
            Current(work);
        }

        static void Current(RedoWork work)
        {
            foreach (RedoLine line in work.Lines)
            {
                work.Current[line.Id] = "6001";
            }
        }

        // 原始往来明细：iBVid = 发票行，ino_id = 所在分录号。
        static void Detail(VoucherDoc doc, string bvid, int entry)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["iflag"] = "0";
            row["bvid"] = bvid;
            row["ino"] = entry.ToString();
            doc.Rows.Add(row);
        }

        // amount：贷方为正，借方写负数。
        static RedoRow Redo(int entry, string account, string digest, decimal amount, string item, string other)
        {
            RedoRow row = new RedoRow();
            row.Entry = entry;
            row.Account = account;
            row.Digest = digest;
            row.Debit = amount < 0 ? -amount : 0;
            row.Credit = amount > 0 ? amount : 0;
            row.Item = item;
            row.Other = other;
            row.BillCode = Code;
            return row;
        }

        static RedoLine Line(int id, string inv, decimal amount)
        {
            RedoLine line = new RedoLine();
            line.Id = id;
            line.Inv = inv;
            line.Amount = amount;
            return line;
        }

        static string Digests(List<VoucherRow> rows, Dictionary<int, string> given, string whole)
        {
            List<string> list = new List<string>();
            foreach (VoucherRow row in rows)
            {
                list.Add(ArapVoucherLineDigest.Of(row, given, whole));
            }
            return string.Join("|", list.ToArray());
        }

        static void Expect(string name, bool ok)
        {
            ArapVoucherLineDigestSelfTest.Expect(name, ok);
        }
    }
}
