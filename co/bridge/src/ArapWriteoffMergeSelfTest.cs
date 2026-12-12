using System;
using System.Collections.Generic;
using System.Xml;

namespace U8Co
{
    // --selftest 的核销落行：请求按单据归并（整张 / 按行不混用），Shape 定 vouch（整张一个 iinvid 0；按行核销的账套每行一个、
    // hxstyle 3；其他账套只收等于按行先后分摊的按行项），事务里的核对（合计、逐行不为负、按行时逐行等于请求），回读按整张
    // 单据合计加逐行分摊，响应的 line_id / lines。只跑纯函数，不连库、不建 COM。
    internal static class ArapWriteoffMergeSelfTest
    {
        public static void Run()
        {
            CheckMerge();
            CheckMixed();
            CheckDuplicate();
            CheckShape();
            CheckShapeOrder();
            CheckShapeWhole();
            CheckLineXml();
            CheckExpect();
            CheckTail();
            CheckXml();
            CheckProblem();
            CheckPartial();
            CheckWritten();
            CheckMixedAuto();
            CheckHardening();
        }

        // 自动核销：带折扣行（负数行）的发票，候选是整张净额（+1000、-100 → 900），配对最多分 900，交给闸门的是整张一项
        // （行 0）；U8 把 900 冲在正数行上后合计为 0、负数行没动，核对通过。
        static void CheckMixedAuto()
        {
            AutoBatch b = new AutoBatch();
            b.ReceiptKind = "ar_receipt";
            b.ReceiptId = 1;
            b.Line = 2;
            b.Key = "人民币";
            b.Remain = 5000m;
            AutoCandidate c = new AutoCandidate();
            c.Kind = "sale_invoice";
            c.Id = 7;
            c.Line = 11;
            c.Code = "SOZP0000000001";
            c.Key = "人民币";
            c.Balance = 900m;
            c.Left = 900m;
            List<AutoBatch> plan = ArapAutoWriteoffPlan.Allocate(new List<AutoBatch> { b }, new List<AutoCandidate> { c }, 0m);
            Expect("auto mixed amount", plan.Count == 1 && plan[0].Amount == 900m);
            WriteoffAsk ask = plan[0].Ask("AR");
            Expect("auto mixed invoice-level", ask.Items.Count == 1 && ask.Items[0].Line == 0 && ask.Items[0].Amount == 900m);
            WriteoffTarget t = Target(Lines(1000m, -100m), 900m);
            Expect("auto mixed gate", t.Before == 900m && ArapWriteoffMerge.FirstOpen(t.LineBefore) == 11);
            Expect("auto mixed check", ArapWriteoffMerge.Problem(t, Lines(100m, -100m), 0.005m) == null);
        }

        // 第一行有余额的行不取 iBVid 0；核销后某行余额比核销前还多（合计仍对）也拦下。
        static void CheckHardening()
        {
            SortedDictionary<int, decimal> lines = Lines(0m, 20m);
            lines[0] = 5m;
            Expect("first open skips 0", ArapWriteoffMerge.FirstOpen(lines) == 12);
            WriteoffTarget g = Target(Lines(10m, 20m), 5m);
            Expect("check line grew", ArapWriteoffMerge.Problem(g, Lines(0m, 25m), 0.005m)
                == "销售发票 SOZP0000000001 行 12 余额 25.00");
        }

        // 两行发票（11、12）各点名一行，另一张应收单；两种顺序都归成发票一项（30，两行各自的金额）+ 应收单一项（整张）；
        // 同一张发票整张项和按行项混用 400。
        static void CheckMerge()
        {
            foreach (int[] order in new int[][] { new int[] { 11, 12 }, new int[] { 12, 11 } })
            {
                List<WriteoffAskItem> items = new List<WriteoffAskItem>();
                items.Add(Item("sale_invoice", 7, order[0], order[0] == 11 ? 10m : 20m));
                items.Add(Item("ar_bill", 5, 0, 3m));
                items.Add(Item("sale_invoice", 7, order[1], order[1] == 11 ? 10m : 20m));
                List<WriteoffDocAsk> docs = ArapWriteoffMerge.Merge(items);
                Expect("merge count", docs.Count == 2 && docs[0].Kind == "sale_invoice" && docs[1].Kind == "ar_bill");
                Expect("merge amount", docs[0].Amount == 30m && docs[1].Amount == 3m);
                Expect("merge lines", docs[0].Lines.Count == 2 && docs[0].Lines[11] == 10m && docs[0].Lines[12] == 20m);
                Expect("merge whole", !docs[0].Whole && docs[1].Whole && docs[1].Lines.Count == 0);
            }
        }

        static void CheckMixed()
        {
            List<WriteoffAskItem> mixed = new List<WriteoffAskItem>();
            mixed.Add(Item("sale_invoice", 7, 0, 5m));
            mixed.Add(Item("sale_invoice", 7, 12, 6m));
            Expect("merge invoice-level + line", Status(delegate { ArapWriteoffMerge.Merge(mixed); }) == 400);
            List<WriteoffAskItem> twice = new List<WriteoffAskItem>();
            twice.Add(Item("sale_invoice", 7, 0, 5m));
            twice.Add(Item("sale_invoice", 7, 0, 6m));
            Expect("merge whole twice", Status(delegate { ArapWriteoffMerge.Merge(twice); }) == 400);
        }

        // 三行发票余额 10、20、30（行 11、12、13）。按行核销的账套：只给第三行 5 → 一个 vouch（13, 5）、hxstyle 3、逐行目标；
        // 倒序给两行也按行。其他账套：等于按行先后分摊的（11 全额 + 12 部分）合并成整张一个 vouch（iinvid 0）、逐行目标照给；
        // 跳过前面的行 409「该账套核销方式不支持按行核销」。超过该行余额 409；整张项一个 vouch（iinvid 0）、没有逐行目标；
        // 应收单整单 0。
        static void CheckShape()
        {
            WriteoffTarget t = Target(Three(), 5m);
            ArapWriteoffMerge.Shape(t, Doc(13, 5m), true);
            Expect("shape line mode", t.Vouchs.Count == 1 && t.Vouchs[0].Key == 13 && t.Vouchs[0].Value == 5m
                && t.Style == "3" && t.Line == 13 && t.Expect.Count == 1 && t.Expect[13] == 5m);
            WriteoffTarget two = Target(Three(), 25m);
            ArapWriteoffMerge.Shape(two, Doc(13, 20m, 11, 5m), true);
            Expect("shape line mode two", two.Vouchs.Count == 2 && two.Vouchs[0].Key == 11 && two.Vouchs[1].Key == 13
                && two.Style == "3");
            Expect("shape over line", Status(delegate { ArapWriteoffMerge.Shape(Target(Three(), 25m), Doc(11, 25m), true); }) == 409);
        }

        static void CheckShapeOrder()
        {
            WriteoffTarget prefix = Target(Three(), 15m);
            ArapWriteoffMerge.Shape(prefix, Doc(12, 5m, 11, 10m), false);
            Expect("shape prefix merged", prefix.Vouchs.Count == 1 && prefix.Vouchs[0].Key == 0 && prefix.Vouchs[0].Value == 15m
                && prefix.Style == null && prefix.Expect.Count == 2 && prefix.Expect[12] == 5m);
            string said = null;
            try
            {
                ArapWriteoffMerge.Shape(Target(Three(), 5m), Doc(13, 5m), false);
            }
            catch (BridgeException ex)
            {
                said = ex.Status + " " + ex.Message;
            }
            Expect("shape no line mode", said == "409 " + ArapWriteoffMerge.NoLineMode);
        }

        static void CheckShapeWhole()
        {
            WriteoffTarget whole = Target(Three(), 40m);
            ArapWriteoffMerge.Shape(whole, new WriteoffDocAsk(), true);
            Expect("shape whole", whole.Vouchs.Count == 1 && whole.Vouchs[0].Key == 0 && whole.Vouchs[0].Value == 40m
                && whole.Style == "3" && whole.Expect == null && whole.Line == 0);
            WriteoffTarget plain = Target(Three(), 40m);
            ArapWriteoffMerge.Shape(plain, new WriteoffDocAsk(), false);
            Expect("shape whole order mode", plain.Vouchs[0].Key == 0 && plain.Style == null);
            WriteoffTarget bill = Target(Three(), 3m);
            bill.Kind = WriteoffKind.Of("ar_bill");
            ArapWriteoffMerge.Shape(bill, new WriteoffDocAsk(), true);
            Expect("shape bill", bill.Vouchs.Count == 1 && bill.Vouchs[0].Key == 0 && bill.Style == null);
            SortedDictionary<int, decimal> fill = ArapWriteoffMerge.Fill(Lines(-5m, 20m), 12m);
            Expect("fill skips negative", fill.Count == 1 && fill[12] == 12m);
        }

        // 按行核销：两张发票，第一张两行（各一个 vouch），第二张整张（iinvid 0），都带 hxstyle 3；外币时各 vouch 逐个折算、
        // 尾差按 0.01 从第一个起摊。
        static void CheckLineXml()
        {
            WriteoffTarget a = Target(Three(), 0.03m);
            ArapWriteoffMerge.Shape(a, Doc(13, 0.01m, 12, 0.02m), true);
            WriteoffTarget b = Target(Lines(10m, 20m), 0.01m);
            ArapWriteoffMerge.Shape(b, new WriteoffDocAsk(), true);
            WriteoffPlan plan = Plan(1.5m, a, b);
            XmlDocument doc = new XmlDocument();
            doc.LoadXml(WriteoffXml.Build(plan, "2026-09-28"));
            XmlNodeList vouch = doc.DocumentElement.SelectNodes("close/vouch");
            Expect("line xml count", vouch.Count == 3);
            XmlElement v0 = (XmlElement)vouch[0];
            XmlElement v1 = (XmlElement)vouch[1];
            XmlElement v2 = (XmlElement)vouch[2];
            Expect("line xml lines", v0.GetAttribute("iinvid") == "12" && v1.GetAttribute("iinvid") == "13"
                && v2.GetAttribute("iinvid") == "0" && v0.GetAttribute("hxstyle") == "3" && v1.GetAttribute("hxstyle") == "3"
                && v2.GetAttribute("hxstyle") == "3");
            // close 本币 round(0.04 × 1.5) = 0.06；逐个 0.03、0.02、0.02（合计 0.07），尾差 -0.01 并到第一个。
            Expect("line xml home", v0.GetAttribute("icancelamount") == "0.02" && v1.GetAttribute("icancelamount") == "0.02"
                && v2.GetAttribute("icancelamount") == "0.02"
                && ((XmlElement)doc.DocumentElement.SelectSingleNode("close")).GetAttribute("ijsdhxamount") == "0.06");
        }

        // 本币尾差：四个 vouch 各 0.01、汇率 1.5，逐个 0.02（合计 0.08），close 0.06，尾差 -0.02 摊到前两个（各 0.01），
        // close 等于 vouch 之和。
        static void CheckTail()
        {
            WriteoffPlan plan = Plan(1.5m, Target(Three(), 0.01m), Target(Three(), 0.01m), Target(Three(), 0.01m), Target(Three(), 0.01m));
            decimal[] home = WriteoffXml.Locals(plan);
            Expect("tail spread", home.Length == 4 && home[0] == 0.01m && home[1] == 0.01m && home[2] == 0.02m && home[3] == 0.02m);
        }

        // 按行时逐行核对：落在请求的行上通过；落到别的行（合计仍对）报落错的那一行。
        static void CheckExpect()
        {
            WriteoffTarget t = Target(Three(), 5m);
            ArapWriteoffMerge.Shape(t, Doc(13, 5m), true);
            Expect("expect ok", ArapWriteoffMerge.Problem(t, Three(10m, 20m, 25m), 0.005m) == null);
            Expect("expect wrong line", ArapWriteoffMerge.Problem(t, Three(5m, 20m, 30m), 0.005m)
                == "销售发票 SOZP0000000001 行 11 余额 5.00");
        }

        static int Status(Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                return ex.Status;
            }
            return 0;
        }

        // 按行项：行、金额成对。
        static WriteoffDocAsk Doc(params object[] pairs)
        {
            WriteoffDocAsk doc = new WriteoffDocAsk();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                doc.Lines[(int)pairs[i]] = (decimal)pairs[i + 1];
                doc.Amount += (decimal)pairs[i + 1];
            }
            return doc;
        }

        static SortedDictionary<int, decimal> Three()
        {
            return Three(10m, 20m, 30m);
        }

        static SortedDictionary<int, decimal> Three(decimal a, decimal b, decimal c)
        {
            SortedDictionary<int, decimal> map = Lines(a, b);
            map[13] = c;
            return map;
        }

        static WriteoffPlan Plan(decimal rate, params WriteoffTarget[] targets)
        {
            WriteoffPlan plan = new WriteoffPlan();
            plan.Flag = "AR";
            plan.Dw = "C001";
            plan.Currency = "美元";
            plan.Rate = rate;
            plan.Line = 21;
            plan.Targets = new List<WriteoffTarget>();
            foreach (WriteoffTarget t in targets)
            {
                plan.Targets.Add(t);
                plan.Sum += t.Amount;
            }
            return plan;
        }

        static void CheckDuplicate()
        {
            List<WriteoffAskItem> items = new List<WriteoffAskItem>();
            items.Add(Item("sale_invoice", 7, 11, 1m));
            items.Add(Item("sale_invoice", 7, 11, 2m));
            int status = 0;
            try
            {
                ArapWriteoffMerge.Merge(items);
            }
            catch (BridgeException ex)
            {
                status = ex.Status;
            }
            Expect("merge duplicate line", status == 400);
        }

        // 整张一个 vouch，金额是合计，iinvid 为 0（U8 按行先后分摊），非按行核销账套不带 hxstyle。
        static void CheckXml()
        {
            WriteoffTarget t = Target(Lines(0m, 20m), 20m);
            ArapWriteoffMerge.Shape(t, new WriteoffDocAsk(), false);
            WriteoffPlan plan = new WriteoffPlan();
            plan.Flag = "AR";
            plan.Dw = "C001";
            plan.Currency = "人民币";
            plan.Rate = 1m;
            plan.Line = 21;
            plan.Sum = 20m;
            plan.Targets = new List<WriteoffTarget>();
            plan.Targets.Add(t);
            XmlDocument doc = new XmlDocument();
            doc.LoadXml(WriteoffXml.Build(plan, "2026-09-28"));
            XmlNodeList vouch = doc.DocumentElement.SelectNodes("close/vouch");
            Expect("merge xml one vouch", vouch.Count == 1);
            XmlElement v = (XmlElement)vouch[0];
            Expect("merge xml vouch", v.GetAttribute("iinvid") == "0" && v.GetAttribute("icancelamount_f") == "20.00"
                && !v.HasAttribute("hxstyle"));
        }

        // 两行 10 + 20 全额核销 30。正确分摊：合计 0、无负行。拆成两个 vouch 时 U8 的结果（第一行 -10、第二行 10）
        // 合计也是 0，靠逐行负数检查拦下；只落了一部分时合计不符。原本为负且没动的行不算。
        static void CheckProblem()
        {
            WriteoffTarget t = Target(Lines(10m, 20m), 30m);
            Expect("check ok", ArapWriteoffMerge.Problem(t, Lines(0m, 0m), 0.005m) == null);
            Expect("check negative line", ArapWriteoffMerge.Problem(t, Lines(-10m, 10m), 0.005m)
                == "销售发票 SOZP0000000001 行 11 余额 -10.00");
            Expect("check total", ArapWriteoffMerge.Problem(t, Lines(0m, 10m), 0.005m) == "销售发票 SOZP0000000001 余额 10.00");
            WriteoffTarget old = Target(Lines(-5m, 20m), 15m);
            Expect("check old negative", ArapWriteoffMerge.Problem(old, Lines(-5m, 5m), 0.005m) == null);
            Expect("check worse negative", ArapWriteoffMerge.Problem(old, Lines(-6m, 6m), 0.005m)
                == "销售发票 SOZP0000000001 行 11 余额 -6.00");
            SortedDictionary<int, decimal> applied = ArapWriteoffMerge.Applied(t.LineBefore, Lines(0m, 0m));
            Expect("applied full", applied.Count == 2 && applied[11] == 10m && applied[12] == 20m);
        }

        // 部分核销：15 落在第一行 10、第二行 5，line_id 为 null、lines 两行；4 只落在第一行，line_id 为 11。
        static void CheckPartial()
        {
            WriteoffTarget t = Target(Lines(10m, 20m), 15m);
            Expect("partial ok", ArapWriteoffMerge.Problem(t, Lines(0m, 15m), 0.005m) == null);
            t.Applied = ArapWriteoffMerge.Applied(t.LineBefore, Lines(0m, 15m));
            Dictionary<string, object> body = ArapWriteoffMerge.Out(t);
            List<object> lines = (List<object>)body["lines"];
            Dictionary<string, object> second = (Dictionary<string, object>)lines[1];
            Expect("partial out", body["line_id"] == null && (decimal)body["remaining"] == 15m && lines.Count == 2
                && (int)second["line_id"] == 12 && (decimal)second["amount"] == 5m && (decimal)second["remaining"] == 15m);
            WriteoffTarget small = Target(Lines(10m, 20m), 4m);
            small.Applied = ArapWriteoffMerge.Applied(small.LineBefore, Lines(6m, 20m));
            Expect("partial one line", (int)ArapWriteoffMerge.Out(small)["line_id"] == 11);
        }

        // 回读：本核销号在这张发票上的核销行合计等于金额、逐行等于事务里算出的分摊；收付款单冲减行不算进发票。
        static void CheckWritten()
        {
            WriteoffTarget t = Target(Lines(10m, 20m), 30m);
            t.Applied = ArapWriteoffMerge.Applied(t.LineBefore, Lines(0m, 0m));
            Dictionary<string, decimal> got = new Dictionary<string, decimal>();
            got["26|SOZP0000000001|11"] = 10m;
            got["26|SOZP0000000001|12"] = 20m;
            got["48|SK0000000001|0"] = -30m;
            Expect("written ok", ArapWriteoffMerge.Written(t, got, 0.005m) == null);
            got["26|SOZP0000000001|11"] = 11m;
            got["26|SOZP0000000001|12"] = 19m;
            Expect("written line", ArapWriteoffMerge.Written(t, got, 0.005m) == "销售发票 SOZP0000000001 行 11 核销金额 11.00");
            got["26|SOZP0000000001|12"] = 20m;
            Expect("written total", ArapWriteoffMerge.Written(t, got, 0.005m) == "销售发票 SOZP0000000001 核销金额 31.00");
        }

        static WriteoffAskItem Item(string kind, int id, int line, decimal amount)
        {
            WriteoffAskItem item = new WriteoffAskItem();
            item.Kind = kind;
            item.Id = id;
            item.Line = line;
            item.Amount = amount;
            return item;
        }

        static SortedDictionary<int, decimal> Lines(decimal first, decimal second)
        {
            SortedDictionary<int, decimal> map = new SortedDictionary<int, decimal>();
            map[11] = first;
            map[12] = second;
            return map;
        }

        static WriteoffTarget Target(SortedDictionary<int, decimal> before, decimal amount)
        {
            WriteoffTarget t = new WriteoffTarget();
            t.Kind = WriteoffKind.Of("sale_invoice");
            t.Id = 7;
            t.VType = "26";
            t.Code = "SOZP0000000001";
            t.Date = "2026-09-01";
            t.LineBefore = before;
            t.Before = ArapWriteoffMerge.Total(before);
            t.Amount = amount;
            return t;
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
