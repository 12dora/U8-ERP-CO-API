using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的销售发票收入科目改写（income_accounts）和预演模拟审核（with_arap_verify）：请求校验（形状、只收销售发票 / 发票、
    // 键和值、个数、field）、改写后按最终科目合并、收入分录与表体行的对应（income_lines）、改写科目不合格时点名发票行、
    // 发票行不属于本单 400。不连库、不建 COM。
    internal static class ArapVoucherIncomeSelfTest
    {
        const string Sale = "{\"flag\":\"AR\",\"type\":\"sale_invoice\",\"id\":5";

        public static void Run()
        {
            CheckParse();
            CheckBad();
            CheckVerifyFlag();
            CheckMerge();
            CheckNamed();
            CheckUsed();
            CheckInvoiceWithBill();
            CheckPreAuditOpen();
            CheckViewBills();
        }

        static void CheckParse()
        {
            VoucherAsk ask = ArapVoucherReq.Parse(Body(Sale + ",\"income_accounts\":{\"101\":\" 600104 \",\"102\":\"600102\"}}"));
            Expect("ai parse", ask.Income.Count == 2 && ask.Income[101] == "600104" && ask.Income[102] == "600102" && !ask.WithVerify);
            Expect("ai none", ArapVoucherReq.Parse(Body(Sale + "}")).Income.Count == 0
                && ArapVoucherReq.Parse(Body(Sale + ",\"income_accounts\":null}")).Income.Count == 0);
            string[] fields = Requests.RouteFields(Requests.ArapVoucherPath);
            Expect("ai fields", Array.IndexOf(fields, ArapVoucherIncome.Field) >= 0 && Array.IndexOf(fields, ArapVoucherPreAudit.Field) >= 0);
            string merged = "{\"flag\":\"AR\",\"type\":\"sale_invoice\",\"ids\":[{\"type\":\"sale_invoice\",\"id\":5},"
                + "{\"type\":\"sale_invoice\",\"id\":6}],\"income_accounts\":{\"7\":\"600104\"}}";
            Expect("ai merge parse", ArapVoucherReq.Parse(Body(merged)).Income[7] == "600104");
        }

        static void CheckBad()
        {
            Bad("ai not object", Sale + ",\"income_accounts\":[1]}", "income_accounts");
            Bad("ai receipt", "{\"flag\":\"AR\",\"type\":\"ar_receipt\",\"id\":5,\"income_accounts\":{\"1\":\"6001\"}}", "income_accounts");
            Bad("ai zero", Sale + ",\"income_accounts\":{\"0\":\"6001\"}}", "income_accounts.0");
            Bad("ai lead zero", Sale + ",\"income_accounts\":{\"01\":\"6001\"}}", "income_accounts.01");
            Bad("ai text key", Sale + ",\"income_accounts\":{\"a1\":\"6001\"}}", "income_accounts.a1");
            Bad("ai big key", Sale + ",\"income_accounts\":{\"99999999999\":\"6001\"}}", "income_accounts.99999999999");
            Bad("ai empty", Sale + ",\"income_accounts\":{\"1\":\" \"}}", "income_accounts.1");
            Bad("ai space", Sale + ",\"income_accounts\":{\"1\":\"60 01\"}}", "income_accounts.1");
            Bad("ai number", Sale + ",\"income_accounts\":{\"1\":6001}}", "income_accounts.1");
            Bad("ai long", Sale + ",\"income_accounts\":{\"1\":\"" + new string('6', ArapVoucherIncome.AccountMax + 1) + "\"}}",
                "income_accounts.1");
            StringBuilder many = new StringBuilder();
            for (int i = 1; i <= ArapVoucherIncome.Max + 1; i++)
            {
                many.Append(i == 1 ? "" : ",").Append("\"").Append(i).Append("\":\"6001\"");
            }
            Bad("ai too many", Sale + ",\"income_accounts\":{" + many + "}}", "income_accounts");
        }

        static void CheckVerifyFlag()
        {
            Expect("pv on", ArapVoucherReq.Parse(Body(Sale + ",\"with_arap_verify\":true}")).WithVerify);
            Expect("pv off", !ArapVoucherReq.Parse(Body(Sale + ",\"with_arap_verify\":false}")).WithVerify
                && !ArapVoucherReq.Parse(Body(Sale + ",\"with_arap_verify\":null}")).WithVerify);
            Expect("pv purchase", ArapVoucherReq.Parse(Body("{\"flag\":\"AP\",\"type\":\"purchase_invoice\",\"id\":5,\"with_arap_verify\":true}"))
                .WithVerify);
            Bad("pv text", Sale + ",\"with_arap_verify\":\"yes\"}", "with_arap_verify");
            Bad("pv receipt", "{\"flag\":\"AR\",\"type\":\"ar_receipt\",\"id\":5,\"with_arap_verify\":true}", "with_arap_verify");
        }

        // 一张发票两行表体 101、102（各 100），税 26，应收 226。
        // 101 改到 600104、102 默认 6001：两条收入分录；两行都改到 600104：合并成一条 200，对应两行表体、同一分录号。
        static void CheckMerge()
        {
            List<VoucherRow> split = ArapVoucherPlan.Merge(Invoice("600104", "6001"));
            Expect("ai split", split.Count == 4 && split[1].Line.Account == "600104" && split[2].Line.Account == "6001"
                && split[1].Line.Credit == 100m && split[1].Income.Count == 1);
            List<VoucherRow> joined = ArapVoucherPlan.Order(ArapVoucherPlan.Merge(Invoice("600104", "600104")));
            Expect("ai joined", joined.Count == 3 && joined[1].Line.Account == "600104" && joined[1].Line.Credit == 200m
                && joined[1].Income.Count == 2);
            CheckView(joined);
        }

        // 合并后的收入对应：两行表体都指向第 2 条分录，按 AutoID 排序，默认科目、实际科目、改写标记、单号齐全。
        static void CheckView(List<VoucherRow> joined)
        {
            VoucherPlan plan = new VoucherPlan();
            VoucherDoc doc = new VoucherDoc();
            doc.Code = "SOZP0000000001";
            plan.Docs.Add(doc);
            ArapVoucherPlan.Fill(plan, joined);
            List<object> view = ArapVoucherIncome.View(plan);
            Dictionary<string, object> first = (Dictionary<string, object>)view[0];
            Dictionary<string, object> second = (Dictionary<string, object>)view[1];
            Expect("ai view count", view.Count == 2);
            Expect("ai view lines", (int)first["line_id"] == 101 && (int)second["line_id"] == 102);
            Expect("ai view entries", (int)first["entry"] == 2 && (int)second["entry"] == 2);
            Expect("ai view accounts", (string)first["default_account"] == "6001" && (string)second["account"] == "600104");
            Expect("ai view flags", (bool)first["overridden"] && (string)first["bill_code"] == "SOZP0000000001");
        }

        static List<VoucherRow> Invoice(string first, string second)
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(Row("1122", 226m, true, null));
            rows.Add(Row(first, 100m, false, Income("101", first)));
            rows.Add(Row(second, 100m, false, Income("102", second)));
            rows.Add(Row("222101", 26m, false, null));
            return rows;
        }

        static VoucherPart Income(string line, string account)
        {
            VoucherPart part = new VoucherPart();
            part.Account = account;
            part.Amount = 100m;
            part.BillLine = line;
            part.Default = "6001";
            part.Overridden = account != "6001";
            part.Ctx.Inventory = "INV001";
            return part;
        }

        static VoucherRow Row(string account, decimal amount, bool debit, VoucherPart income)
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
            if (income != null)
            {
                row.Income.Add(income);
            }
            return row;
        }

        static void CheckNamed()
        {
            VoucherPart part = Income("101", "600104");
            BridgeException named = ArapVoucherIncome.Named(part, new BridgeException(409, "state_mismatch", "科目 600104 不是末级科目"));
            Expect("ai named", named.Status == 409 && named.Field == "income_accounts.101" && named.Message.IndexOf("发票行 101", StringComparison.Ordinal) >= 0);
            BridgeException plain = new BridgeException(409, "state_mismatch", "x");
            Expect("ai not named", object.ReferenceEquals(ArapVoucherIncome.Named(Income("102", "6001"), plain), plain));
        }

        static void CheckUsed()
        {
            VoucherAsk ask = ArapVoucherReq.Parse(Body(Sale + ",\"income_accounts\":{\"7\":\"600104\"}}"));
            VoucherDoc doc = new VoucherDoc();
            doc.Ask = ask;
            doc.BodyLines.Add("5");
            List<VoucherDoc> docs = new List<VoucherDoc>();
            docs.Add(doc);
            try
            {
                ArapVoucherIncome.CheckUsed(docs);
                throw new InvalidOperationException("ai used");
            }
            catch (BridgeException ex)
            {
                Expect("ai used (" + ex.Field + ")", ex.Status == 400 && ex.Field == "income_accounts.7");
            }
            doc.BodyLines.Add("7");
            ArapVoucherIncome.CheckUsed(docs);
            // 合并制单：行可以属于任一张发票。
            VoucherAsk two = ArapVoucherReq.Parse(Body(Sale + ",\"income_accounts\":{\"7\":\"600104\",\"9\":\"600104\"}}"));
            VoucherDoc first = new VoucherDoc();
            first.Ask = two;
            first.BodyLines.Add("7");
            VoucherDoc second = new VoucherDoc();
            second.Ask = two;
            second.BodyLines.Add("9");
            List<VoucherDoc> both = new List<VoucherDoc>();
            both.Add(first);
            both.Add(second);
            ArapVoucherIncome.CheckUsed(both);
        }

        // 一张发票 + 一张应收单：键只认发票的表体行，应收单里主键相同的行不改写，也不算「属于发票」；其他混合 400。
        static void CheckInvoiceWithBill()
        {
            const string Inv = "{\"type\":\"sale_invoice\",\"id\":5}";
            const string Note = "{\"type\":\"ar_bill\",\"id\":5}";
            const string Accounts = "],\"income_accounts\":{\"7\":\"600104\"}}";
            const string Ar = "{\"flag\":\"AR\",\"type\":\"sale_invoice\",\"ids\":[";
            VoucherAsk ask = ArapVoucherReq.Parse(Body(Ar + Note + "," + Inv + Accounts));
            Expect("ai mix parse", ask.Income.Count == 1 && ask.Income[7] == "600104");
            Bad("ai mix two invoices", Ar + Inv + ",{\"type\":\"sale_invoice\",\"id\":6}," + Note + Accounts, "income_accounts");
            Bad("ai mix two bills", Ar + Inv + "," + Note + ",{\"type\":\"ar_bill\",\"id\":6}" + Accounts, "income_accounts");
            Bad("ai mix receipt", Ar + Inv + ",{\"type\":\"ar_receipt\",\"id\":5}" + Accounts, "income_accounts");
            Bad("ai mix purchase", "{\"flag\":\"AP\",\"type\":\"purchase_invoice\",\"ids\":[{\"type\":\"purchase_invoice\",\"id\":5},"
                + "{\"type\":\"ap_bill\",\"id\":5}" + Accounts, "income_accounts");
            VoucherDoc bill = MixDoc(ask, "ar_bill", "7");
            VoucherDoc invoice = MixDoc(ask, "sale_invoice", "8");
            VoucherPart same = new VoucherPart();
            same.BillLine = "7";
            Expect("ai mix given", ArapVoucherIncome.Given(invoice, same) == "600104" && ArapVoucherIncome.Given(bill, same) == null);
            ArapVoucherIncome.AssignBill(bill, "6601", same, 1);
            Expect("ai mix bill kept", same.Account == "6601" && !same.Overridden);
            List<VoucherDoc> docs = new List<VoucherDoc>();
            docs.Add(bill);
            docs.Add(invoice);
            try
            {
                ArapVoucherIncome.CheckUsed(docs);
                throw new InvalidOperationException("ai mix used");
            }
            catch (BridgeException ex)
            {
                Expect("ai mix used (" + ex.Field + ")", ex.Status == 400 && ex.Field == "income_accounts.7");
            }
            invoice.BodyLines.Add("7");
            ArapVoucherIncome.CheckUsed(docs);
        }

        static VoucherDoc MixDoc(VoucherAsk ask, string kind, string line)
        {
            VoucherDoc doc = new VoucherDoc();
            doc.Ask = ask;
            doc.Kind = kind;
            doc.BodyLines.Add(line);
            return doc;
        }

        // 不是预演时 with_arap_verify 400（登录后的第二道检查，不碰 ctx）；没要求时不建组件。
        static void CheckPreAuditOpen()
        {
            VoucherAsk ask = ArapVoucherReq.Parse(Body(Sale + ",\"with_arap_verify\":true}"));
            try
            {
                ArapVoucherPreAudit.Open(null, ask);
                throw new InvalidOperationException("pv open");
            }
            catch (BridgeException ex)
            {
                Expect("pv open (" + ex.Field + ")", ex.Status == 400 && ex.Field == ArapVoucherPreAudit.Field);
            }
            Expect("pv none", ArapVoucherPreAudit.Open(null, ArapVoucherReq.Parse(Body(Sale + "}"))) == null);
        }

        // 两张发票的收入行：按单据、再按 AutoID 排，单号各是各的。
        static void CheckViewBills()
        {
            VoucherPlan plan = new VoucherPlan();
            string[] codes = new string[] { "SOZP0000000001", "SOZP0000000002" };
            foreach (string code in codes)
            {
                VoucherDoc doc = new VoucherDoc();
                doc.Code = code;
                plan.Docs.Add(doc);
            }
            VoucherRow later = Row("6001", 100m, false, Income("50", "6001"));
            later.Bill = 1;
            VoucherRow early = Row("6001", 100m, false, Income("90", "6001"));
            ArapVoucherIncome.Remember(plan, later, 1);
            ArapVoucherIncome.Remember(plan, early, 2);
            List<object> view = ArapVoucherIncome.View(plan);
            Dictionary<string, object> a = (Dictionary<string, object>)view[0];
            Dictionary<string, object> b = (Dictionary<string, object>)view[1];
            Expect("ai view bills", (int)a["line_id"] == 90 && (string)a["bill_code"] == codes[0]
                && (int)b["line_id"] == 50 && (string)b["bill_code"] == codes[1]);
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

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
