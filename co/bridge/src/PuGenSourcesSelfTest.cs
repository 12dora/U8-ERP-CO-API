using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的采购多来源生单部分：采购入库单、到货单的声明与锁键，登录前逐张校验的 field，合单条件（PuGenSame），
    // 响应 source_ids。不连库、不建 COM。
    internal static class PuGenSourcesSelfTest
    {
        public static void Run()
        {
            CheckKeys();
            CheckArrival();
            CheckReceiptFromChecks();
            CheckReceiptFromArrivals();
            CheckSame();
            CheckIds();
            CheckRows();
            CheckGuards();
        }

        static void CheckKeys()
        {
            WorkItem item = Item("arrival", "purchase_order", Line(1, 1), Line(2, 1));
            Expect("arrival keys", Keys(item)
                == "purchase_order:801,new:purchase_return,purchase_order:802,new:purchase_return,new:arrival");
            DocLocks locks = new DocLocks();
            string[] keys = GenSources.LockKeys(item, GenSources.Find("arrival"));
            locks.Hold(keys);
            Expect("arrival held", !locks.Free(new string[] { "new:purchase_return" }));
            locks.Release(keys);
            Expect("arrival released", locks.Free(keys));
            Expect("receipt keys", Keys(Item("purchase_in", "arrival", Line(1, 1), Line(2, 1))) == "arrival:801,arrival:802,new:purchase_in");
            WorkItem single = new WorkItem();
            single.Type = Kinds.Find("purchase_in");
            single.Source = Kinds.Find("purchase_return");
            single.Id = 7;
            Expect("other source keys", Keys(single) == "purchase_return:7,new:purchase_in");
            Field("undeclared source", "sources", delegate
            {
                GenSources.CheckSource(Item("purchase_in", "purchase_return", Line(1, 1), Line(2, 1)));
            });
        }

        static void CheckArrival()
        {
            WorkItem item = Item("arrival", "purchase_order", Line(1, 1), Line(2, 1));
            PuArr.CheckGenerate(item, null, new object[0]);
            Field("dup line", "sources.1.lines.0.source_line_id", delegate
            {
                PuArr.CheckGenerate(Item("arrival", "purchase_order", Line(1, 1), Line(1, 1)), null, new object[0]);
            });
            Field("head field", "head.ddate", delegate { PuArr.CheckGenerate(item, Map("dDate", "x"), new object[0]); });
            Field("single lines", "lines", delegate { PuArr.CheckGenerate(new WorkItem(), null, new object[0]); });
        }

        static void CheckReceiptFromChecks()
        {
            Dictionary<string, object> head = Map("cWhCode", "01");
            StockGen.CheckGenerateIn(With(Item("purchase_in", "qm_incoming_check", Line(801, 1), Line(802, 1)), head));
            WorkItem two = With(Item("purchase_in", "qm_incoming_check", Line(801, 1), Line(802, 1)), head);
            two.GenSources[1].Lines = new object[] { Line(802, 1), Line(803, 1) };
            Field("one line each", "sources.1", delegate { StockGen.CheckGenerateIn(two); });
            Field("no warehouse", null, delegate
            {
                StockGen.CheckGenerateIn(Item("purchase_in", "qm_incoming_check", Line(801, 1), Line(802, 1)));
            });
        }

        static void CheckReceiptFromArrivals()
        {
            Dictionary<string, object> a = Line(1, 1);
            Dictionary<string, object> b = Line(2, 1);
            a["cwhcode"] = "01";
            StockGen.CheckGenerateIn(Item("purchase_in", "arrival", a, b));
            b["cwhcode"] = "02";
            Field("one warehouse", "sources.1.lines.0.cwhcode", delegate
            {
                StockGen.CheckGenerateIn(Item("purchase_in", "arrival", a, b));
            });
            Field("no warehouse", "head.cwhcode", delegate
            {
                StockGen.CheckGenerateIn(Item("purchase_in", "arrival", Line(1, 1), Line(2, 1)));
            });
        }

        static void CheckSame()
        {
            PuGenSame one = PuGenSame.Of("S900001", "美元", "7.10", "普通采购");
            one.Require(PuGenSame.Of(Map("cVenCode", "s900001 ", "cexch_name", "美元", "nflat", "7.1000000000", "cBusType", "普通采购")),
                PuGenSame.FirstSource);
            Expect("empty rate is 1", PuGenSame.Of("", "", "", "").Rate == 1m && PuGenSame.Of("", "", "0", "").Rate == 1m);
            Differs(one, PuGenSame.Of("S900002", "美元", "7.1", "普通采购"), "来源单据的供应商须与第一张来源相同：第一张来源 S900001，来源 S900002");
            Differs(one, PuGenSame.Of("S900001", "欧元", "7.1", "普通采购"), "来源单据的币种须与第一张来源相同：第一张来源 美元，来源 欧元");
            Differs(one, PuGenSame.Of("S900001", "美元", "7.2", "普通采购"), "来源单据的汇率须与第一张来源相同：第一张来源 7.1，来源 7.2");
            Differs(one, PuGenSame.Of("S900001", "美元", "7.1", ""), "来源单据的业务类型须与第一张来源相同：第一张来源 普通采购，来源 空");
        }

        static void CheckIds()
        {
            WorkItem item = Item("arrival", "purchase_order", Line(1, 1), Line(2, 1));
            ApiResult many = GenSources.WithIds(item, ApiResult.Ok(new Dictionary<string, object>()));
            object[] ids = many.Body["source_ids"] as object[];
            Expect("source ids", ids != null && ids.Length == 2 && (int)ids[1] == 802);
            ApiResult one = GenSources.WithIds(new WorkItem(), ApiResult.Ok(new Dictionary<string, object>()));
            Expect("single has no source ids", !one.Body.ContainsKey("source_ids"));
            BridgeException closed = Thrown(delegate
            {
                GenSources.Each(item, item.GenSources, delegate(GenSource source)
                {
                    if (source.Id == 802)
                    {
                        throw new BridgeException(409, "state_mismatch", "单据已关闭");
                    }
                });
            });
            Expect("409 names the source", closed != null && closed.Status == 409 && closed.Field == "sources.1");
        }

        // 行入口：同一字段两种大小写、超过 6 位小数、单张来源的负数量；逐张接续的行号对应的路径。
        static void CheckRows()
        {
            VoucherKind invoice = Kinds.Find("purchase_invoice");
            Dictionary<string, object> twice = Line(11, 2);
            twice["Quantity"] = -2;
            Dictionary<string, object> body = Map("lines", new System.Collections.ArrayList(new object[] { twice }));
            Field("same key twice, generate", "lines.0.Quantity", delegate { Json.GenerateLines(body, invoice, false); });
            Field("same key twice, create", "lines.0.Quantity", delegate { Json.RequireLines(body, invoice); });
            Dictionary<string, object> edit = Map("op", "update");
            edit["line_id"] = 7;
            edit["citemcode"] = "DEMO-001";
            edit["cItemCode"] = "DEMO-002";
            Dictionary<string, object> edits = Map("lines", new System.Collections.ArrayList(new object[] { edit }));
            Field("same key twice, update", "lines.0.cItemCode", delegate { Json.UpdateLines(edits, Kinds.Find("other_in")); });
            Field("seven decimals", "lines.quantity", delegate { StockUnits.RequireSix(1.0000004m, "lines.quantity", "quantity"); });
            StockUnits.RequireSix(1.000001m, "lines.quantity", "quantity");
            WorkItem single = new WorkItem();
            single.Type = invoice;
            single.Source = Kinds.Find("purchase_in");
            Expect("single source has no negative rows", !GenSources.Signed(single));
            WorkItem two = Item("purchase_in", "purchase_order", Line(1, 1), Line(2, 1));
            two.GenSources[0].Lines = new object[] { Line(1, 1), Line(3, 1) };
            Expect("row of the second source", GenSources.AtRow(two, BridgeException.BadField("cposition", "x"), 2).Field
                == "sources.1.lines.0.cposition");
            Expect("row of the first source", GenSources.AtRow(two, BridgeException.BadField("cposition", "x"), 1).Field
                == "sources.0.lines.1.cposition");
            Expect("row of a single source", GenSources.AtRow(single, BridgeException.BadField("cposition", "x"), 1).Field
                == "lines.1.cposition");
            Expect("row path", GenSources.RowPath(two, 2) == "sources.1.lines.0" && GenSources.RowPath(single, 1) == "lines.1");
            Expect("one order", StockGen.OnePo(new List<string> { "PO-1", "PO-1" }) == "PO-1"
                && StockGen.OnePo(new List<string> { "PO-1", "PO-2" }) == "" && StockGen.OnePo(new List<string> { "PO-1", "" }) == "");
            Dictionary<string, object> other = Line(2, 1);
            other["cwhcode"] = "02";
            two = Item("purchase_in", "purchase_order", Line(1, 1), other);
            Field("order line warehouse", "sources.1.lines.0.cwhcode", delegate
            {
                StockGen.OneWarehouse(two, Map("cwhcode", "01"), two.GenSources);
            });
        }

        // 上游行的加锁顺序与请求顺序无关；回写核对按来源行合计数量。
        static void CheckGuards()
        {
            string plan = string.Join(",", new PuSrcLock().Add(PuSrcLock.Order, new int[] { 9, 3, 9, 0 }).Add(PuSrcLock.Receipt, 7)
                .Add(PuSrcLock.Arrival, 5).Add(PuSrcLock.Check, 4).Add(PuSrcLock.Receipt, 2).Plan().ToArray());
            Expect("lock order " + plan, plan == "0:2,0:7,1:4,2:5,3:3,3:9");
            Expect("inspect locks", string.Join(",", QmGenInspect.Locks(true, InsLines(20, 10)).Plan().ToArray()) == "2:10,2:20"
                && string.Join(",", QmGenInspect.Locks(false, InsLines(20, 10)).Plan().ToArray()) == "5:10,5:20");
            List<SrcNewLine> lines = new List<SrcNewLine>();
            lines.Add(new SrcNewLine(1.5m).To("iArrsId", 5).To("iPOsID", 3));
            lines.Add(new SrcNewLine(2m).To("iArrsId", 6).To("iPOsID", 3));
            lines.Add(new SrcNewLine(4m).To("iArrsId", 8).To("iPOsID", 0));
            Dictionary<string, decimal> order = StockEditSrc.SumNew(lines, "iPOsID");
            Expect("sum by order line", order.Count == 1 && order["3"] == 3.5m && StockEditSrc.SumNew(lines, "iArrsId").Count == 3);
            Expect("one step is a difference", !StockUnits.QtySame(0m, 0.000001m) && StockUnits.QtyOver(1.000001m, 1m)
                && StockUnits.QtySame(0m, 0.0000001m));
        }

        static List<QmInsLine> InsLines(params int[] ids)
        {
            List<QmInsLine> lines = new List<QmInsLine>();
            foreach (int id in ids)
            {
                QmInsLine line = new QmInsLine();
                line.Ask = new QmLineAsk();
                line.Ask.SourceLineId = id;
                lines.Add(line);
            }
            return lines;
        }

        static WorkItem Item(string kind, string source, Dictionary<string, object> first, Dictionary<string, object> second)
        {
            WorkItem item = new WorkItem();
            item.Type = Kinds.Find(kind);
            item.Source = Kinds.Find(source);
            item.Id = 801;
            item.Lines = new object[0];
            item.GenSources = new GenSource[] { Source(801, first), Source(802, second) };
            return item;
        }

        static GenSource Source(int id, Dictionary<string, object> line)
        {
            GenSource one = new GenSource();
            one.Id = id;
            one.Lines = new object[] { line };
            return one;
        }

        static WorkItem With(WorkItem item, Dictionary<string, object> head)
        {
            item.Head = head;
            return item;
        }

        static string Keys(WorkItem item)
        {
            return string.Join(",", GenSources.LockKeys(item, GenSources.Find(item.Type.Name)));
        }

        static Dictionary<string, object> Line(int id, int qty)
        {
            return Map("source_line_id", id, "quantity", qty);
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static void Differs(PuGenSame one, PuGenSame other, string message)
        {
            BridgeException ex = Thrown(delegate { one.Require(other, PuGenSame.FirstSource); });
            Expect("same " + message, ex != null && ex.Status == 409 && ex.Message == message);
        }

        static void Field(string name, string field, Action act)
        {
            BridgeException ex = Thrown(act);
            Expect(name + " " + (ex == null ? "" : ex.Field + " " + ex.Message), ex != null && ex.Status == 400 && ex.Field == field);
        }

        static BridgeException Thrown(Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                return ex;
            }
            return null;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("pu_gen_sources " + name);
            }
        }
    }
}
