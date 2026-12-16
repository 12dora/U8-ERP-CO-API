using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的单据表体行数上限部分（LineCap）：配置加载上下限、大单起跑余量缩放与封顶、桥等待小于 API 超时不变量、
    // 组合写入超 200 行专用拒绝、meta.features 及分类型行数上限上报。
    internal static class LineCapSelfTest
    {
        public static void Run()
        {
            CheckLoadBounds();
            CheckScaleStart();
            CheckComposeRefusal();
            CheckMeta();
        }

        static void CheckLoadBounds()
        {
            int saved = LineCap.MaxLines;
            try
            {
                LineCap.Load(new Dictionary<string, object>());
                Expect("linecap default", LineCap.MaxLines == LineCap.Default && LineCap.Default == 500);
                LineCap.Load(Map(LineCap.Min));
                Expect("linecap min", LineCap.MaxLines == LineCap.Min);
                LineCap.Load(Map(LineCap.Max));
                Expect("linecap max", LineCap.MaxLines == LineCap.Max);
                LineCap.SetForTest(300);
                Expect("linecap set", LineCap.MaxLines == 300 && LineCap.LinesRange(1) == "lines 必须是 1 到 300 行");
                ExpectBad("linecap zero", Map(0));
                ExpectBad("linecap over", Map(LineCap.Max + 1));
                ExpectBad("linecap text", Map("500"));
            }
            finally
            {
                LineCap.SetForTest(saved);
            }
        }

        static void CheckScaleStart()
        {
            Expect("bridge wait below api min timeout", WorkItem.HttpWaitMs == 75000 && WorkItem.HttpWaitMs < LineCap.ApiMinTimeoutMs);
            LineCap.CheckWaitInvariant();

            WorkItem small = MakeWrite(200);
            LineCap.ScaleStart(small);
            Expect("start 200", small.WaitMs == WorkItem.HttpWaitMs && small.ExtraStartMs == 0
                && WorkItem.MinStartMs(small) == WorkItem.MinWriteStartMs);

            WorkItem mid = MakeWrite(500);
            LineCap.ScaleStart(mid);
            Expect("start 500", mid.WaitMs == WorkItem.HttpWaitMs && mid.ExtraStartMs == 9000
                && WorkItem.MinStartMs(mid) == WorkItem.MinWriteStartMs + 9000);

            WorkItem huge = MakeWrite(LineCap.Max);
            LineCap.ScaleStart(huge);
            Expect("start 2000 clamped", huge.WaitMs == WorkItem.HttpWaitMs
                && huge.ExtraStartMs == LineCap.MaxExtraStartMs
                && WorkItem.MinStartMs(huge) == WorkItem.HttpWaitMs - LineCap.MinQueueBudgetMs
                && WorkItem.MinStartMs(huge) < WorkItem.HttpWaitMs);

            WorkItem read = new WorkItem();
            read.Path = "/u8co/v1/vouchers/load";
            read.Lines = new object[500];
            LineCap.ScaleStart(read);
            Expect("start read unchanged", read.WaitMs == WorkItem.HttpWaitMs && read.ExtraStartMs == 0);
        }

        static void CheckComposeRefusal()
        {
            ComposeGuard.CheckWaitMs(MakeWrite(200));
            ExpectComposeRefused("compose 201 lines", MakeWrite(201), ComposeGuard.LargeLinesMsg);
            WorkItem close = new WorkItem();
            close.Path = "/u8co/v1/vouchers/close";
            close.LineIds = new int[201];
            ExpectComposeRefused("compose 201 line_ids", close, ComposeGuard.LargeLinesMsg);
            WorkItem longOp = MakeWrite(1);
            longOp.WaitMs = WorkItem.HttpWaitMs + 60000;
            ExpectComposeRefused("compose long wait", longOp, ComposeGuard.LongWaitMsg);
        }

        static void CheckMeta()
        {
            Dictionary<string, object> features = MetaHook.MetaFeatures();
            Expect("meta features max_lines", features.ContainsKey("max_lines") && (int)features["max_lines"] == LineCap.MaxLines);
            ExpectMetaMax("other_in", "create", LineCap.MaxLines);
            ExpectMetaMax("other_in", "update", LineCap.MaxLines);
            ExpectMetaMax("sale_order", "create", LineCap.MaxLines);
            ExpectMetaMax("sale_order", "update", LineCap.MaxLines);
            ExpectMetaMax("dispatch", "update", LineCap.MaxLines);
            ExpectMetaMax("purchase_order", "create", LineCap.MaxLines);
            ExpectMetaMax("purchase_order", "update", LineCap.MaxLines);
            ExpectMetaMax("purchase_requisition", "create", LineCap.MaxLines);
            ExpectMetaMax("purchase_requisition", "update", LineCap.MaxLines);
            ExpectMetaMax("ar_receipt", "create", LineCap.MaxLines);
            ExpectMetaMax("ar_receipt", "update", LineCap.MaxLines);
            ExpectMetaMax("bom", "create", LineCap.MaxLines);
            ExpectMetaMax("bom", "update", LineCap.MaxLines);
            ExpectMetaMax("qm_other_inspect", "create", LineCap.MaxLines);
            ExpectMetaMax("production_order", "create", MoCreateReq.LinesMax);
            ExpectMetaMax("purchase_settle", "create", PuSettleReq.LinesMax);
            Dictionary<string, object> gen = (Dictionary<string, object>)MetaWritable.Of(Kinds.Find("purchase_in"))["generate"];
            Dictionary<string, object> rej = (Dictionary<string, object>)gen[RejSrc.Incoming.Source];
            Expect("meta purchase_in rej max", (int)rej["lines_max"] == LineCap.MaxLines);
        }

        static void ExpectMetaMax(string kindName, string op, int expected)
        {
            Dictionary<string, object> spec = (Dictionary<string, object>)MetaWritable.Of(Kinds.Find(kindName))[op];
            Expect("meta " + kindName + " " + op + " max", spec != null && (int)spec["lines_max"] == expected);
        }

        static void ExpectComposeRefused(string name, WorkItem item, string expectedMsg)
        {
            try
            {
                ComposeGuard.CheckWaitMs(item);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Code == ComposeRegistry.NotComposableCode && ex.Message == expectedMsg);
                return;
            }
            throw new InvalidOperationException("linecap selftest: " + name + " 应拒绝");
        }

        static WorkItem MakeWrite(int lines)
        {
            WorkItem item = new WorkItem();
            item.Path = "/u8co/v1/vouchers/create";
            item.Lines = new object[lines];
            return item;
        }

        static Dictionary<string, object> Map(object value)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map[LineCap.ConfigKey] = value;
            return map;
        }

        static void ExpectBad(string name, Dictionary<string, object> map)
        {
            try
            {
                LineCap.Load(map);
            }
            catch (InvalidOperationException)
            {
                return;
            }
            throw new InvalidOperationException("linecap selftest: " + name + " 应拒绝");
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("linecap selftest: " + name);
            }
        }
    }
}
