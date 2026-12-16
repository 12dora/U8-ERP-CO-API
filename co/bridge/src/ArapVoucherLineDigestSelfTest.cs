using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的销售发票按行摘要（line_digests，制单与凭证重做）：请求校验（形状、只收销售发票、键和值、个数、field、
    // 重做的 repair 不能同给）、按行定摘要（只来自一行、往来行按所含发票行、各行相同时收拢、没给或有一部分不是发票行时整张摘要）、
    // 合并（摘要不同的收入行不合并，往来、税金行照旧合并；没给时合并键不变）、发票行不属于本单 400、重做沿用现在的按行摘要。
    // 不连库、不建 COM。
    internal static class ArapVoucherLineDigestSelfTest
    {
        const string Sale = "{\"flag\":\"AR\",\"type\":\"sale_invoice\",\"id\":5";
        const string Whole = "销售示例客户甲存货A/B/C";

        public static void Run()
        {
            CheckParse();
            CheckBad();
            CheckRedoParse();
            CheckRule();
            CheckMerge();
            CheckMergeJoin();
            CheckSubset();
            CheckUsed();
            CheckZeroLines();
        }

        static void CheckParse()
        {
            VoucherAsk ask = ArapVoucherReq.Parse(Body(Sale + ",\"line_digests\":{\"101\":\" 销售示例客户甲存货A \",\"102\":\"B\"}}"));
            Expect("ld parse", ask.LineDigests.Count == 2 && ask.LineDigests[101] == "销售示例客户甲存货A" && ask.LineDigests[102] == "B");
            Expect("ld none", ArapVoucherReq.Parse(Body(Sale + "}")).LineDigests.Count == 0
                && ArapVoucherReq.Parse(Body(Sale + ",\"line_digests\":null}")).LineDigests.Count == 0);
            Expect("ld fields", Array.IndexOf(ArapVoucherReq.Fields(false), ArapVoucherLineDigest.Field) >= 0
                && Array.IndexOf(Requests.RouteFields(Requests.ArapVoucherPath), ArapVoucherLineDigest.Field) >= 0
                && Array.IndexOf(Requests.RouteFields(Requests.ArapVoucherRedoPath), ArapVoucherLineDigest.Field) >= 0);
            string merged = "{\"flag\":\"AR\",\"type\":\"sale_invoice\",\"ids\":[{\"type\":\"sale_invoice\",\"id\":5},"
                + "{\"type\":\"sale_invoice\",\"id\":6}],\"line_digests\":{\"7\":\"A\"}}";
            Expect("ld merge parse", ArapVoucherReq.Parse(Body(merged)).LineDigests[7] == "A");
            Expect("ld max", ArapVoucherReq.Parse(Body(Sale + ",\"line_digests\":{\"1\":\"" + new string('摘', ArapVoucherReq.DigestMax)
                + "\"}}")).LineDigests[1].Length == ArapVoucherReq.DigestMax);
            Expect("ld receipt ok", ArapVoucherReq.Parse(Body("{\"flag\":\"AR\",\"type\":\"ar_receipt\",\"id\":5,\"line_digests\":{\"1\":\"A\"}}")).LineDigests[1] == "A");
            Expect("ld purchase ok", ArapVoucherReq.Parse(Body("{\"flag\":\"AP\",\"type\":\"purchase_invoice\",\"id\":5,\"line_digests\":{\"1\":\"A\"}}")).LineDigests[1] == "A");
        }

        static void CheckBad()
        {
            Bad("ld not object", Sale + ",\"line_digests\":[1]}", "line_digests");
            Bad("ld zero", Sale + ",\"line_digests\":{\"0\":\"A\"}}", "line_digests.0");
            Bad("ld lead zero", Sale + ",\"line_digests\":{\"01\":\"A\"}}", "line_digests.01");
            Bad("ld text key", Sale + ",\"line_digests\":{\"a1\":\"A\"}}", "line_digests.a1");
            Bad("ld empty", Sale + ",\"line_digests\":{\"1\":\"  \"}}", "line_digests.1");
            Bad("ld number", Sale + ",\"line_digests\":{\"1\":5}}", "line_digests.1");
            Bad("ld null value", Sale + ",\"line_digests\":{\"1\":null}}", "line_digests.1");
            Bad("ld control", Sale + ",\"line_digests\":{\"1\":\"a\\u0001b\"}}", "line_digests.1");
            Bad("ld long", Sale + ",\"line_digests\":{\"1\":\"" + new string('摘', ArapVoucherReq.DigestMax + 1) + "\"}}", "line_digests.1");
            StringBuilder many = new StringBuilder();
            for (int i = 1; i <= ArapVoucherLineDigest.Max + 1; i++)
            {
                many.Append(i == 1 ? "" : ",").Append("\"").Append(i).Append("\":\"A\"");
            }
            Bad("ld too many", Sale + ",\"line_digests\":{" + many + "}}", "line_digests");
        }

        static void CheckRedoParse()
        {
            string head = "{\"flag\":\"AR\",\"type\":\"sale_invoice\",\"pz_id\":\"AR0000000000012\"";
            VoucherRedoAsk redo = ArapVoucherRedoReq.Parse(Body(head + ",\"line_digests\":{\"101\":\"A\"}}"));
            Expect("ld redo parse", redo.LineDigests.Count == 1 && redo.LineDigests[101] == "A");
            VoucherAsk ask = ArapVoucherRedoReq.ToAsk(redo, new List<int> { 7 }, "转", "2026-09-30");
            ask.LineDigests[102] = "B";
            Expect("ld redo copy", ask.LineDigests.Count == 2 && redo.LineDigests.Count == 1);
            try
            {
                ArapVoucherRedoReq.Parse(Body(head + ",\"repair\":true,\"line_digests\":{\"1\":\"A\"}}"));
                throw new InvalidOperationException("ld redo repair");
            }
            catch (BridgeException ex)
            {
                Expect("ld redo repair (" + ex.Field + ")", ex.Status == 400 && ex.Field == "repair");
            }
            try
            {
                ArapVoucherRedoReq.Parse(Body(head + ",\"line_digests\":{\"01\":\"A\"}}"));
                throw new InvalidOperationException("ld redo key");
            }
            catch (BridgeException ex)
            {
                Expect("ld redo key (" + ex.Field + ")", ex.Status == 400 && ex.Field == "line_digests.01");
            }
        }

        // 一行分录的摘要：只来自一行用该行的（没给用整张）；往来行几行都给了且相同才用；有一部分不是发票行时整张。
        static void CheckRule()
        {
            Dictionary<int, string> given = Given("101", "A", "102", "B");
            Expect("ld one", ArapVoucherLineDigest.Of(Row("6001", 100m, false, true, "101"), given, Whole) == "A");
            Expect("ld one missing", ArapVoucherLineDigest.Of(Row("6001", 100m, false, true, "103"), given, Whole) == Whole);
            Expect("ld many differ", ArapVoucherLineDigest.Of(Row("1122", 300m, true, false, "101", "102"), given, Whole) == Whole);
            Dictionary<int, string> same = Given("101", "S", "102", "S");
            Expect("ld many same", ArapVoucherLineDigest.Of(Row("1122", 300m, true, false, "101", "102"), same, Whole) == "S");
            Expect("ld many part", ArapVoucherLineDigest.Of(Row("1122", 300m, true, false, "101", "103"), same, Whole) == Whole);
            VoucherRow loose = Row("1122", 300m, true, false, "101");
            loose.Loose = true;
            Expect("ld loose", ArapVoucherLineDigest.Of(loose, same, Whole) == Whole);
            Expect("ld no src", ArapVoucherLineDigest.Of(Row("1122", 300m, true, false), same, Whole) == Whole);
            Expect("ld none given", ArapVoucherLineDigest.Of(Row("6001", 100m, false, true, "101"), new Dictionary<int, string>(), Whole) == Whole
                && ArapVoucherLineDigest.Of(Row("6001", 100m, false, true, "101"), null, Whole) == Whole);
        }

        // 一张发票三行（101、102 同存货 INV1，103 存货 INV2），往来、税金各三行（合并前）。
        static List<VoucherRow> Invoice()
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(Row("1122", 113m, true, false, "101"));
            rows.Add(Row("1122", 113m, true, false, "102"));
            rows.Add(Row("1122", 113m, true, false, "103"));
            rows.Add(Item(Row("6001", 100m, false, true, "101"), "INV1"));
            rows.Add(Item(Row("6001", 100m, false, true, "102"), "INV1"));
            rows.Add(Item(Row("6001", 100m, false, true, "103"), "INV2"));
            rows.Add(Row("222101", 13m, false, false, "101"));
            rows.Add(Row("222101", 13m, false, false, "102"));
            rows.Add(Row("222101", 13m, false, false, "103"));
            return rows;
        }

        static void CheckMerge()
        {
            // 没给：同原来（往来 1、收入按存货 2、税金 1），每行整张摘要。
            List<VoucherRow> plain = ArapVoucherPlan.Merge(Invoice(), new Dictionary<int, string>(), Whole);
            Expect("ld plain", plain.Count == 4 && ArapVoucherPlan.Merge(Invoice()).Count == 4 && AllDigest(plain, null, Whole));
            // 三行各自的摘要：收入行不合并（3 行），往来、税金行合并后整张摘要。
            Dictionary<int, string> each = Given("101", "A", "102", "B", "103", "C");
            List<VoucherRow> split = ArapVoucherPlan.Merge(Invoice(), each, Whole);
            Expect("ld split count", split.Count == 5 && split[0].Src.Count == 3 && split[0].Line.Debit == 339m);
            Expect("ld split digests", Digests(split, each) == Whole + "|A|B|C|" + Whole && split[4].Line.Credit == 39m);
        }

        static void CheckMergeJoin()
        {
            // 同存货两行摘要相同：收入合并成一行带两行的摘要；103 没给：整张。
            Dictionary<int, string> pair = Given("101", "A", "102", "A");
            List<VoucherRow> joined = ArapVoucherPlan.Merge(Invoice(), pair, Whole);
            Expect("ld pair", joined.Count == 4 && joined[1].Line.Credit == 200m && Digests(joined, pair) == Whole + "|A|" + Whole + "|" + Whole);
            // 三行都给且相同：往来、税金行收拢成同一摘要。
            Dictionary<int, string> all = Given("101", "S", "102", "S", "103", "S");
            Expect("ld collapse", AllDigest(ArapVoucherPlan.Merge(Invoice(), all, Whole), all, "S"));
        }

        // 往来按存货分在两个科目上：每条往来行只看自己所含的发票行。
        static void CheckSubset()
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(Row("112201", 113m, true, false, "101"));
            rows.Add(Row("112202", 113m, true, false, "102"));
            rows.Add(Row("112202", 113m, true, false, "103"));
            rows.Add(Row("6001", 100m, false, true, "101"));
            rows.Add(Row("6001", 200m, false, true, "102"));
            rows.Add(Row("6001", 300m, false, true, "103"));
            Dictionary<int, string> given = Given("101", "A", "102", "B", "103", "B");
            List<VoucherRow> merged = ArapVoucherPlan.Merge(rows, given, Whole);
            Expect("ld subset", merged.Count == 4 && Digests(merged, given) == "A|B|A|B" && merged[1].Line.Debit == 226m
                && merged[3].Line.Credit == 500m);
        }

        // 所含的行里本币无税金额为 0 的（不在 BodyLines 里）不参与判断：往来行含 101、102 和 0 金额的 109，101、102 都给了 A，就是 A。
        static void CheckZeroLines()
        {
            Dictionary<int, string> given = Given("101", "A", "102", "A");
            List<string> body = new List<string>(new string[] { "101", "102" });
            VoucherRow row = Row("1122", 226m, true, false, "101", "102", "109");
            Expect("ld zero skip", ArapVoucherLineDigest.Of(row, given, Whole, body) == "A");
            Expect("ld zero unfiltered", ArapVoucherLineDigest.Of(row, given, Whole) == Whole);
            Expect("ld zero only", ArapVoucherLineDigest.Of(Row("1122", 0.5m, true, false, "109"), given, Whole, body) == Whole);
        }

        static void CheckUsed()
        {
            VoucherAsk ask = ArapVoucherReq.Parse(Body(Sale + ",\"line_digests\":{\"7\":\"A\"}}"));
            VoucherDoc doc = new VoucherDoc();
            doc.Ask = ask;
            doc.BodyLines.Add("5");
            List<VoucherDoc> docs = new List<VoucherDoc>();
            docs.Add(doc);
            try
            {
                ArapVoucherLineDigest.CheckUsed(docs);
                throw new InvalidOperationException("ld used");
            }
            catch (BridgeException ex)
            {
                Expect("ld used (" + ex.Field + ")", ex.Status == 400 && ex.Field == "line_digests.7");
            }
            doc.BodyLines.Add("7");
            ArapVoucherLineDigest.CheckUsed(docs);
            CheckReceiptCollision();
        }

        static void CheckReceiptCollision()
        {
            VoucherAsk ask = ArapVoucherReq.Parse(Body("{\"flag\":\"AR\",\"type\":\"ar_receipt\",\"id\":5,\"line_digests\":{\"100\":\"A\"}}"));
            VoucherDoc doc = new VoucherDoc();
            doc.Ask = ask;
            doc.DigestLines.Add("100");
            doc.DigestCidKeys.Add("100");
            doc.DigestAidKeys.Add("100");
            List<VoucherDoc> docs = new List<VoucherDoc> { doc };
            try
            {
                ArapVoucherLineDigest.CheckUsed(docs);
                throw new InvalidOperationException("ld receipt collision");
            }
            catch (BridgeException ex)
            {
                Expect("ld receipt collision (" + ex.Field + ")", ex.Status == 400 && ex.Field == "line_digests.100"
                    && ex.Message.Contains("歧义"));
            }
        }

        internal static Dictionary<int, string> Given(params string[] pairs)
        {
            Dictionary<int, string> map = new Dictionary<int, string>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[int.Parse(pairs[i])] = pairs[i + 1];
            }
            return map;
        }

        // 各行摘要用「|」连起来。
        static string Digests(List<VoucherRow> rows, Dictionary<int, string> given)
        {
            List<string> list = new List<string>();
            foreach (VoucherRow row in rows)
            {
                list.Add(ArapVoucherLineDigest.Of(row, given, Whole));
            }
            return string.Join("|", list.ToArray());
        }

        static bool AllDigest(List<VoucherRow> rows, Dictionary<int, string> given, string want)
        {
            foreach (VoucherRow row in rows)
            {
                if (ArapVoucherLineDigest.Of(row, given, Whole) != want)
                {
                    return false;
                }
            }
            return true;
        }

        internal static VoucherRow Item(VoucherRow row, string item)
        {
            row.Line.ItemClass = "00";
            row.Line.Item = item;
            return row;
        }

        // income：收入行（带一条收入来源，合并键按摘要分组）。src：所含发票表体行。
        internal static VoucherRow Row(string account, decimal amount, bool debit, bool income, params string[] src)
        {
            GlLine line = new GlLine();
            line.Account = account;
            line.Debit = debit ? amount : 0;
            line.Credit = debit ? 0 : amount;
            line.Dept = "";
            line.Person = "";
            line.Customer = debit ? "C900001" : "";
            line.Supplier = "";
            line.ItemClass = "";
            line.Item = "";
            line.Settle = "";
            line.DocNo = "";
            line.DocDate = "";
            VoucherRow row = new VoucherRow();
            row.Line = line;
            row.Src.AddRange(src);
            if (income)
            {
                VoucherPart part = new VoucherPart();
                part.Account = account;
                part.Amount = amount;
                part.BillLine = src.Length > 0 ? src[0] : "";
                part.Src = part.BillLine;
                row.Income.Add(part);
            }
            return row;
        }

        static Dictionary<string, object> Body(string text)
        {
            return Json.Parse(Encoding.UTF8.GetBytes(text));
        }

        static void Bad(string name, string text, string field)
        {
            try
            {
                ArapVoucherReq.Parse(Body(text));
            }
            catch (BridgeException ex)
            {
                Expect(name + " (" + ex.Field + ")", ex.Status == 400 && ex.Code == "bad_request" && ex.Field == field);
                return;
            }
            throw new InvalidOperationException(name);
        }

        internal static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
