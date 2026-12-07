using System;
using System.Collections.Generic;
using System.Xml;

namespace U8Co
{
    // --selftest 的核销按整张单据：同一张发票的几项合并成一个 vouch（两种顺序结果相同），事务里的核对按整张单据合计
    // 余额加逐行不为负，回读按整张单据合计加逐行分摊，响应的 line_id / lines。只跑纯函数，不连库、不建 COM。
    internal static class ArapWriteoffMergeSelfTest
    {
        public static void Run()
        {
            CheckMerge();
            CheckDuplicate();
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

        // 两行发票（11、12）各点名一行，另一张应收单；两种顺序都合并成发票一项（30）+ 应收单一项，点名的行都记下。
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
                Expect("merge lines", docs[0].Lines.Count == 2 && docs[0].Lines[0] == order[0] && docs[1].Lines.Count == 0);
            }
            List<WriteoffAskItem> mixed = new List<WriteoffAskItem>();
            mixed.Add(Item("sale_invoice", 7, 0, 5m));
            mixed.Add(Item("sale_invoice", 7, 12, 6m));
            List<WriteoffDocAsk> one = ArapWriteoffMerge.Merge(mixed);
            Expect("merge invoice-level + line", one.Count == 1 && one[0].Amount == 11m && one[0].Lines.Count == 1);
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

        // 合并后一个 vouch，金额是合计，iinvid 是第一行有余额的行。
        static void CheckXml()
        {
            WriteoffTarget t = Target(Lines(0m, 20m), 20m);
            t.Line = ArapWriteoffMerge.FirstOpen(t.LineBefore);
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
            Expect("merge xml vouch", v.GetAttribute("iinvid") == "12" && v.GetAttribute("icancelamount_f") == "20.00");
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
