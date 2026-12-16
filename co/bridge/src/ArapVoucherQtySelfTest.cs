using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // --selftest 的应收 / 应付制单数量：发票表体数量只带在收入 / 采购分录上、只写在有计量单位的科目上（按改写后的最终科目），
    // 合并时数量随金额相加、不合并各行各自的数量，税金和往来分录不带数量；导入报文只在该分录写数量和单价；预演行带 qty；
    // 提交后回读 nd_s / nc_s 不符时给出原因。不连库、不建 COM。
    internal static class ArapVoucherQtySelfTest
    {
        public static void Run()
        {
            CheckSql();
            CheckBodyQty();
            CheckSingle();
            CheckSingleDry();
            CheckMerge();
            CheckSplit();
            CheckOverride();
            CheckPurchase();
            CheckReadback();
            CheckReadbackRows();
        }

        static void CheckSql()
        {
            Expect("aq sale sql", ArapVoucherBuild.SaleBody.Contains("{q} as q"));
            Expect("aq buy sql", ArapVoucherBuild.BuyBody.Contains("{q} as q"));
            Expect("aq measure sql", ArapVoucherLines.AccountSql.Contains("isnull(cmeasure,N'') cmeasure"));
            Expect("aq readback sql", ArapVoucherView.LineSql.Contains("as nd_s") && ArapVoucherView.LineSql.Contains("as nc_s"));
        }

        static void CheckBodyQty()
        {
            Expect("aq body qty", ArapVoucherBuild.Qty(Body("200.000000")) == 200m
                && ArapVoucherBuild.Qty(Body("12.500000")) == 12.5m);
            Expect("aq body none", ArapVoucherBuild.Qty(Body("")) == 0m && ArapVoucherBuild.Qty(Body("0.000000")) == 0m
                && ArapVoucherBuild.Qty(Body("-5.000000")) == -5m);
        }

        // 一行表体：应收（借）、收入（贷，KG 科目，300）、销项税（贷）。往来行即使科目有计量单位、带了数量也不写（只给对方分录）；
        // 只有收入行有数量，报文只在第 2 条写数量和单价。
        static void CheckSingle()
        {
            VoucherPlan plan = Single();
            Expect("aq single lines", plan.Draft.Lines.Count == 3 && plan.Draft.Lines[0].Qty == 0m
                && plan.Draft.Lines[1].Qty == 300m && plan.Draft.Lines[2].Qty == 0m);
            string xml = Xml(plan);
            Expect("aq single xml qty", Count(xml, "<credit_quantity>300</credit_quantity>") == 1
                && Count(xml, "<debit_quantity>") == 0 && Count(xml, "<credit_quantity>") == 1);
            Expect("aq single xml price", Count(xml, "<unit_price>3.333333</unit_price>") == 1 && Count(xml, "<unit_price>") == 1
                && Count(xml, "<unit_price/>") == 2);
        }

        static void CheckSingleDry()
        {
            List<object> dry = GlDryRun.Lines(Single().Draft);
            Expect("aq single dry", !Line(dry, 0).ContainsKey("qty") && (decimal)Line(dry, 1)["qty"] == 300m
                && !Line(dry, 2).ContainsKey("qty"));
        }

        static VoucherPlan Single()
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            VoucherPart dw = Part("1122", true, 1130m, ArapVoucherBuild.DwPart, 0m);
            dw.Qty = 7m;
            rows.Add(Row(dw, "KG"));
            rows.Add(Row(Part("6001", false, 1000m, ArapVoucherBuild.OppPart, 300m), "KG"));
            rows.Add(Row(Part("222101", false, 130m, ArapVoucherBuild.OppPart, 0m), ""));
            return Plan(rows);
        }

        // 两行表体同存货同科目（各 200 KG）：合并开着 → 一条收入分录，金额、数量相加（不合并——采购发票、应收应付单选项关着——见 CheckSplit：两条，各带各的数量）。
        static void CheckMerge()
        {
            List<VoucherRow> merged = ArapVoucherPlan.Merge(Invoice());
            Expect("aq merged", merged.Count == 3 && merged[1].Line.Credit == 1000m && merged[1].Line.Qty == 400m
                && merged[0].Line.Qty == 0m && merged[2].Line.Qty == 0m);
            string xml = Xml(Plan(merged));
            Expect("aq merged xml", Count(xml, "<credit_quantity>400</credit_quantity>") == 1 && Count(xml, "<credit_quantity>") == 1
                && Count(xml, "<unit_price>2.5</unit_price>") == 1);
        }

        static void CheckSplit()
        {
            List<VoucherRow> split = Invoice();
            Expect("aq split", split.Count == 4 && split[1].Line.Qty == 200m && split[2].Line.Qty == 200m
                && split[1].Line.Credit == 500m && split[3].Line.Qty == 0m);
            Expect("aq split xml", Count(Xml(Plan(split)), "<credit_quantity>200</credit_quantity>") == 2);
        }

        // 收入科目改写到没有计量单位的科目：不写数量。
        static void CheckOverride()
        {
            VoucherPart income = Part("6051", false, 1000m, ArapVoucherBuild.OppPart, 300m);
            income.Overridden = true;
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(Row(Part("1122", true, 1130m, ArapVoucherBuild.DwPart, 0m), ""));
            rows.Add(Row(income, ""));
            rows.Add(Row(Part("222101", false, 130m, ArapVoucherBuild.OppPart, 0m), ""));
            VoucherPlan plan = Plan(rows);
            Expect("aq override", plan.Draft.Lines[1].Qty == 0m);
            string xml = Xml(plan);
            Expect("aq override xml", Count(xml, "<credit_quantity>") == 0 && Count(xml, "<unit_price>") == 0);
        }

        // 采购发票：采购（借，KG 科目，200）、进项税（借）、应付（贷）。数量在采购行的借方。
        static void CheckPurchase()
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(Row(Part("2202", false, 565m, ArapVoucherBuild.DwPart, 0m), ""));
            rows.Add(Row(Part("1402", true, 500m, ArapVoucherBuild.OppPart, 200m), "KG"));
            rows.Add(Row(Part("222101", true, 65m, ArapVoucherBuild.OppPart, 0m), ""));
            VoucherPlan plan = Plan(ArapVoucherPlan.Order(rows));
            Expect("aq buy lines", plan.Draft.Lines[0].Account == "1402" && plan.Draft.Lines[0].Qty == 200m
                && plan.Draft.Lines[1].Qty == 0m && plan.Draft.Lines[2].Qty == 0m);
            string xml = Xml(plan);
            Expect("aq buy xml", Count(xml, "<debit_quantity>200</debit_quantity>") == 1 && Count(xml, "<debit_quantity>") == 1
                && Count(xml, "<credit_quantity>") == 0 && Count(xml, "<unit_price>2.5</unit_price>") == 1);
        }

        // 回读：数量对得上 null（六位小数原样；按两位小数舍入后在容差内）；收入行数量丢了、写到另一方向、别的行多出数量都给原因。
        static void CheckReadback()
        {
            VoucherPlan plan = BackPlan();
            Expect("aq back ok", ArapVoucherBack.QtyMismatch(plan, Back("0", "12.345000", "0"), 6) == null);
            Expect("aq back rounded", ArapVoucherBack.QtyMismatch(plan, Back("0", "12.350000", "0"), 2) == null);
            Expect("aq back strict", ArapVoucherBack.QtyMismatch(plan, Back("0", "12.350000", "0"), 6) != null);
            string missing = ArapVoucherBack.QtyMismatch(plan, Back("0", "0.000000", "0"), 2);
            Expect("aq back missing", missing != null && missing.Contains("第 2 行") && missing.Contains("应为 贷 12.345"));
            Expect("aq back side", ArapVoucherBack.QtyMismatch(plan, Back("0", "0", "0", "12.345000"), 6) != null);
            string extra = ArapVoucherBack.QtyMismatch(plan, Back("1.000000", "12.345000", "0"), 6);
            Expect("aq back extra", extra != null && extra.Contains("第 1 行") && extra.Contains("应为 0"));
        }

        // 回读行数、分录号不对：少一行、分录号重复都给原因；容差随小数位和数量变化。
        static void CheckReadbackRows()
        {
            VoucherPlan plan = BackPlan();
            List<Dictionary<string, object>> fewer = Back("0", "12.345000", "0");
            fewer.RemoveAt(2);
            Expect("aq back count", ArapVoucherBack.QtyMismatch(plan, fewer, 6) != null);
            List<Dictionary<string, object>> dup = Back("0", "12.345000", "0");
            dup[2]["inid"] = "2";
            Expect("aq back inid", ArapVoucherBack.QtyMismatch(plan, dup, 6) != null);
            Expect("aq tolerance", ArapVoucherBack.QtyTolerance(0m, 2) == 0.005001m
                && ArapVoucherBack.QtyTolerance(0m, 6) == 0.0000015m
                && ArapVoucherBack.QtyTolerance(1000000000m, 6) > 0.0000015m);
        }

        static VoucherPlan BackPlan()
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(Row(Part("1122", true, 1130m, ArapVoucherBuild.DwPart, 0m), ""));
            rows.Add(Row(Part("6001", false, 1000m, ArapVoucherBuild.OppPart, 12.345m), "KG"));
            rows.Add(Row(Part("222101", false, 130m, ArapVoucherBuild.OppPart, 0m), ""));
            return Plan(rows);
        }

        // 回读的三行：给出每行贷方数量（第一行是借方行，给的值当作 nd_s），可另给第 2 行的 nd_s。
        static List<Dictionary<string, object>> Back(string first, string second, string third, params string[] secondDebit)
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(BackRow(1, first, "0"));
            rows.Add(BackRow(2, secondDebit.Length > 0 ? secondDebit[0] : "0", second));
            rows.Add(BackRow(3, "0", third));
            return rows;
        }

        static Dictionary<string, object> BackRow(int inid, string nd, string nc)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["inid"] = inid.ToString(CultureInfo.InvariantCulture);
            row["nd_s"] = nd;
            row["nc_s"] = nc;
            return row;
        }

        // 一张销售发票两行表体（同存货 INV001、同科目 6001）：应收、收入、收入、销项税。
        static List<VoucherRow> Invoice()
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(Row(Part("1122", true, 1130m, ArapVoucherBuild.DwPart, 0m), ""));
            rows.Add(Row(Part("6001", false, 500m, ArapVoucherBuild.OppPart, 200m), "KG"));
            rows.Add(Row(Part("6001", false, 500m, ArapVoucherBuild.OppPart, 200m), "KG"));
            rows.Add(Row(Part("222101", false, 130m, ArapVoucherBuild.OppPart, 0m), ""));
            return rows;
        }

        static VoucherPart Part(string account, bool debit, decimal amount, string kind, decimal qty)
        {
            VoucherPart part = new VoucherPart();
            part.Account = account;
            part.Debit = debit;
            part.Amount = amount;
            part.Kind = kind;
            part.Qty = qty;
            part.Ctx.Inventory = "INV001";
            return part;
        }

        // 科目行（AccountSql 的列）：measure 是计量单位，空表示不核算数量；收入科目按存货核算项目（辅助项按 Aux 填好的样子）。
        static VoucherRow Row(VoucherPart part, string measure)
        {
            Dictionary<string, object> acct = new Dictionary<string, object>();
            acct["ccode"] = part.Account;
            acct["ccode_name"] = "科目 " + part.Account;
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

        static VoucherPlan Plan(List<VoucherRow> rows)
        {
            VoucherPlan plan = new VoucherPlan();
            VoucherDoc doc = new VoucherDoc();
            doc.Code = "SOZP0000000001";
            plan.Docs.Add(doc);
            plan.Key.Year = 2026;
            plan.Key.Period = 12;
            plan.Key.Sign = "转";
            ArapVoucherPlan.Fill(plan, rows);
            return plan;
        }

        static string Xml(VoucherPlan plan)
        {
            GlSource source = new GlSource();
            source.MakingSystem = "AR";
            source.OutSign = "AR";
            source.OutNo = "AR0000000000001";
            source.BillType = "26";
            source.BillId = "SOZP0000000001";
            source.BillDate = "2026-12-01";
            return GlXml.Envelope(true, plan.Key, plan.Draft, new string[] { "2026-12-01", "op001" }, null, source);
        }

        static Dictionary<string, object> Body(string qty)
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["q"] = qty;
            return line;
        }

        static Dictionary<string, object> Line(List<object> lines, int index)
        {
            return (Dictionary<string, object>)lines[index];
        }

        static int Count(string text, string part)
        {
            int n = 0;
            int at = text.IndexOf(part, StringComparison.Ordinal);
            while (at >= 0)
            {
                n++;
                at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal);
            }
            return n;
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
