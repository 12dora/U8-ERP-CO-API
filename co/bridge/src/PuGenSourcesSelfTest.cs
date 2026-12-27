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
            CheckRed();
            CheckReceiptFromChecks();
            CheckReceiptFromRejects();
            CheckReceiptFromArrivals();
            CheckSame();
            CheckIds();
            CheckRows();
            CheckGuards();
            CheckAskOrder();
        }

        // 普通检验单的行数、行 ID 错误先于单据状态；合并检验只看状态。
        static void CheckAskOrder()
        {
            Dictionary<string, object> draft = Map("CVERIFIER", "", "CSOURCE", "到货单", "ArrLine", "5");
            GenSource two = Source(801, Line(801, 1));
            two.Lines = new object[] { Line(801, 1), Line(802, 1) };
            Field("ask two lines", "lines", delegate { StockGen.RequireAsk(two, draft, false); });
            BridgeException other = Thrown(delegate { StockGen.RequireAsk(Source(801, Line(9, 1)), draft, false); });
            Expect("ask other line", other != null && other.Status == 400);
            BridgeException state = Thrown(delegate { StockGen.RequireAsk(Source(801, Line(801, 1)), draft, false); });
            Expect("ask draft", state != null && state.Status == 409);
            BridgeException merged = Thrown(delegate { StockGen.RequireAsk(two, draft, true); });
            Expect("ask merged draft", merged != null && merged.Status == 409);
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
                GenSources.CheckSource(Item("purchase_in", "purchase_requisition", Line(1, 1), Line(2, 1)));
            });
            foreach (string source in new string[] { "purchase_return", "qm_incoming_reject" })
            {
                WorkItem two = Item("purchase_in", source, Line(1, 1), Line(2, 1));
                GenSources.CheckSource(two);
                Expect(source + " keys", Keys(two) == source + ":801," + source + ":802,new:purchase_in");
            }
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

        // 采购退货单、到货拒收单：来源类型、锁键、逐张校验的 field、件数。
        static void CheckRed()
        {
            WorkItem ret = Item("purchase_return", "arrival", Line(1, 1), Line(2, 1));
            Expect("return keys", Keys(ret) == "arrival:801,new:arrival,new:purchase_return,arrival:802,new:arrival,new:purchase_return,new:purchase_return");
            Expect("reject keys", Keys(Item("arrival_reject", "arrival", Line(1, 1), Line(2, 1))).EndsWith(",new:purchase_return,new:arrival_reject"));
            GenSources.CheckSource(ret);
            GenSources.CheckSource(Item("purchase_return", "purchase_order", Line(1, 1), Line(2, 1)));
            Field("reject from orders", "sources", delegate
            {
                GenSources.CheckSource(Item("arrival_reject", "purchase_order", Line(1, 1), Line(2, 1)));
            });
            Dictionary<string, object> aux = Line(2, 1);
            aux["inum"] = 0.5m;
            PuRet.CheckGenerate(Item("purchase_return", "arrival", Line(1, 1), aux), null, new object[0]);
            aux["inum"] = 0;
            Field("zero num", "sources.1.lines.0.inum", delegate
            {
                PuRet.CheckGenerate(Item("purchase_return", "arrival", Line(1, 1), aux), null, new object[0]);
            });
            Field("dup line", "sources.1.lines.0.source_line_id", delegate
            {
                PuRet.CheckGenerate(Item("arrival_reject", "arrival", Line(1, 1), Line(1, 1)), null, new object[0]);
            });
            aux.Remove("inum");
            aux["ioricost"] = 1;
            Field("no price", "lines.0.ioricost", delegate { PuRet.CheckGenerate(null, null, new object[] { aux }); });
        }

        static void CheckReceiptFromChecks()
        {
            Dictionary<string, object> head = Map("cWhCode", "01");
            StockGen.CheckGenerateIn(With(Item("purchase_in", "qm_incoming_check", Line(801, 1), Line(802, 1)), head));
            WorkItem two = With(Item("purchase_in", "qm_incoming_check", Line(801, 1), Line(802, 1)), head);
            two.GenSources[1].Lines = new object[] { Line(802, 1), Line(803, 1) };
            StockGen.CheckGenerateIn(two);
            object[] many = new object[MfgReq.CheckLinesMax + 1];
            for (int i = 0; i < many.Length; i++)
            {
                many[i] = Line(803 + i, 1);
            }
            two.GenSources[1].Lines = many;
            Field("check lines max", "sources.1.lines", delegate { StockGen.CheckGenerateIn(two); });
            Field("no warehouse", null, delegate
            {
                StockGen.CheckGenerateIn(Item("purchase_in", "qm_incoming_check", Line(801, 1), Line(802, 1)));
            });
        }

        // 多张不良品处理单逐张校验，field 带来源下标。
        static void CheckReceiptFromRejects()
        {
            WorkItem item = With(Item("purchase_in", "qm_incoming_reject", Line(1, 1), Line(2, 1)), Map("cwhcode", "01"));
            StockGen.CheckGenerateIn(item);
            item.GenSources[1].Lines = new object[] { Line(2, 1), Line(3, 0) };
            BridgeException ex = Thrown(delegate { StockGen.CheckGenerateIn(item); });
            Expect("reject row", ex != null && ex.Status == 400 && (ex.Field ?? "").StartsWith("sources.1", StringComparison.Ordinal));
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
            Differs(one, PuGenSame.Of("S900002", "美元", "7.1", "普通采购"), "来源单据的供应商须与第一张来源相同");
            Differs(one, PuGenSame.Of("S900001", "欧元", "7.1", "普通采购"), "来源单据的币种须与第一张来源相同");
            Differs(one, PuGenSame.Of("S900001", "美元", "7.2", "普通采购"), "来源单据的汇率须与第一张来源相同");
            Differs(one, PuGenSame.Of("S900001", "美元", "7.1", ""), "来源单据的业务类型须与第一张来源相同");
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
            Expect("refused row of the second source", GenSources.AtRow(two, new BridgeException(409, "u8_rejected", "x"), 2).Field
                == "sources.1.lines.0");
            Expect("refused row keeps its field", GenSources.AtRow(two, new BridgeException(409, "u8_rejected", "x", "head.x"), 2).Field
                == "head.x");
            Expect("refused row of a single source",
                string.IsNullOrEmpty(GenSources.AtRow(single, new BridgeException(409, "u8_rejected", "x"), 1).Field));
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

        static void CheckUnitColumns()
        {
            string cols = StockUnits.SourceUnitCols("d");
            Expect("source unit columns", cols.StartsWith("d.cUnitID as SrcUnit,", StringComparison.Ordinal)
                && cols.EndsWith(" as SrcRate", StringComparison.Ordinal) && cols.Contains("u.iGroupType=2")
                && cols.Contains("d.iQuantity/d.iNum") && cols.Contains("d.iQuantity)) as UnitQty") && cols.Contains("d.iNum)) as UnitNum"));
            string check = StockUnits.SourceUnitCols("q", "CUNITID", "FQUANTITY", "FNUM");
            Expect("check unit columns", check.StartsWith("q.CUNITID as SrcUnit,", StringComparison.Ordinal)
                && check.Contains("q.FQUANTITY/q.FNUM") && check.Contains("u.cInvCode=q.cInvCode"));
        }

        // 件数：浮动换算按来源的数量与件数折算；没有来源件数的仍按换算率；没有计量单位组的存货不写任何辅计量列。
        static void CheckSourceUnits()
        {
            Dictionary<string, object> source = Unit("BOX", "0.0003333333", "1", "3000");
            Expect("whole quantity keeps the count", UnitPlan("2", source, "1") == "BOX|0.0003333333|3000");
            Expect("part of the quantity", UnitPlan("2", source, "0.5") == "BOX|0.0003333333|1500");
            Expect("red rows", UnitPlan("2", Unit("BOX", "0.0003333333", "-1", "-3000"), "-1") == "BOX|0.0003333333|-3000");
            Expect("rounded once", UnitPlan("2", Unit("BOX", "0.4285714286", "3", "7"), "1") == "BOX|0.4285714286|2.333333");
            Expect("fixed rate ignores the source count", UnitPlan("1", Unit("KG", "", "10", "9"), "4") == "KG|1|4");
            Expect("no unit on the source", UnitPlan("1", Unit("", "", "10", ""), "4") == "KG|1|4");
            foreach (string group in new string[] { "0", "" })
            {
                Expect("no unit group", UnitPlan(group, Unit("KG", "", "10", ""), "4") == null
                    && UnitPlan(group, Unit("", "", "10", ""), "4") == null && UnitPlan(group, source, "1") == null);
            }
        }

        // 改已有行：浮动换算按本行原来的数量与件数折算；换了存货、单位或换算率，固定换算和没有原件数的按换算率。
        static void CheckEditUnits()
        {
            Expect("edit same quantity", EditPlan("2", "A001|BOX|0.0003333333|1|3000", "1") == "3000");
            Expect("edit half", EditPlan("2", "a001|BOX|0.00033333330|1.0000|3000.000", "0.5") == "1500");
            Expect("edit red", EditPlan("2", "A001|BOX|0.0003333333|-1|-3000", "-0.5") == "-1500"
                && EditPlan("2", "A001|BOX|0.0003333333|-1|-3000", "0.5") == "1500");
            foreach (string was in new string[] { "A002|BOX|0.0003333333|1|3000", "A001|BAG|0.0003333333|1|3000", "A001|BOX|0.0005|1|3000",
                "A001|BOX|0.0003333333|1|", "A001|BOX|0.0003333333|0|3000", "A001|BOX|0.0003333333|1|0", "A001|BOX|0.0003333333|-1|3000", null })
            {
                Expect("edit by rate " + was, EditPlan("2", was, "1") == "3000.0003");
            }
            Expect("edit fixed", EditPlan("1", "A001|BOX|0.0003333333|1|3000", "1") == "3000.0003");
            StockUnits.UnitAsk ask = new StockUnits.UnitAsk();
            ask.Qty = "0.5";
            ask.SrcQty = "1";
            ask.SrcNum = "3000";
            Expect("purchase edit count", StockUnits.CountOf("2", ask, "0.0003333333") == "1500"
                && StockUnits.CountOf("1", ask, "0.0003333333") == "1500.00015" && StockUnits.CountOf("", ask, "0.0003333333") == "1500.00015");
            Expect("ask keeps short quantities", StockUnits.AskQty(1.50m).ToString(System.Globalization.CultureInfo.InvariantCulture) == "1.50"
                && StockUnits.AskQty(0.1234565m) == 0.123457m && StockUnits.AskQty(-0.1234565m) == -0.123457m);
        }

        // was：改写之前的 存货|单位|换算率|数量|件数。
        static string EditPlan(string group, string was, string qty)
        {
            Dictionary<string, string> before = null;
            if (was != null)
            {
                string[] cells = was.Split('|');
                before = new Dictionary<string, string>();
                before["cInvCode"] = cells[0];
                before["cAssUnit"] = cells[1];
                before["iInvExchRate"] = cells[2];
                before["iQuantity"] = cells[3];
                before["iNum"] = cells[4];
            }
            StockUnits.UnitAsk ask = new StockUnits.UnitAsk();
            ask.Inv = "A001";
            ask.Unit = "BOX";
            ask.Rate = "0.0003333333";
            ask.Qty = qty;
            ask.ForceNum = true;
            Dictionary<string, object> inv = Map("iGroupType", group);
            inv["cGroupCode"] = "G1";
            inv["cSTComUnitCode"] = "";
            inv["cComUnitCode"] = "KG";
            return StockUnits.PlanOf(null, inv, StockUnits.EditAsk(ask, before, "iQuantity", "iNum")).Num;
        }

        static string UnitPlan(string group, Dictionary<string, object> source, string qty)
        {
            Dictionary<string, object> inv = Map("iGroupType", group);
            inv["cGroupCode"] = "G1";
            inv["cSTComUnitCode"] = "";
            inv["cComUnitCode"] = "KG";
            StockUnits.Plan plan = StockUnits.PlanOf(null, inv, StockUnits.SourceAsk(source, "A001", qty));
            return plan == null ? null : plan.Unit + "|" + plan.Rate + "|" + plan.Num;
        }

        static Dictionary<string, object> Unit(string unit, string rate, string qty, string num)
        {
            Dictionary<string, object> source = Map("SrcUnit", unit);
            source["SrcRate"] = rate;
            source["UnitQty"] = qty;
            source["UnitNum"] = num;
            return source;
        }

        // 上游行的加锁顺序与请求顺序无关；回写核对按来源行合计数量。
        static void CheckGuards()
        {
            CheckUnitColumns();
            CheckSourceUnits();
            CheckEditUnits();
            string plan = string.Join(",", new PuSrcLock().Add(PuSrcLock.Order, new int[] { 9, 3, 9, 0 }).Add(PuSrcLock.Receipt, 7)
                .Add(PuSrcLock.Arrival, 5).Add(PuSrcLock.Check, 4).Add(PuSrcLock.Merge, 6).Add(PuSrcLock.Reject, 8)
                .Add(PuSrcLock.Receipt, 2).Plan().ToArray());
            Expect("lock order " + plan, plan == "0:2,0:7,1:6,2:4,3:5,4:3,4:9,5:8");
            Expect("lock tables", PuSrcLock.TableOf("imergecheckautoid") == PuSrcLock.Merge && PuSrcLock.TableOf("iCheckIdBaks") == PuSrcLock.Check
                && PuSrcLock.TableOf("iArrsId") == PuSrcLock.Arrival && PuSrcLock.TableOf("iPOsID") == PuSrcLock.Order
                && PuSrcLock.TableOf("iRejectIds") == PuSrcLock.Reject);
            string sql = QmMergeIn.Sql(QmMergeIn.PurchaseDone);
            Expect("merge source sql", sql.Contains("m.BPUINFLAG") && sql.Contains("isnull(m.CFREE10, '') as cfree10")
                && QmMergeIn.Sql(QmMergeIn.ProductDone).Contains("m.BPROINFLAG"));
            Expect("inspect locks", string.Join(",", QmGenInspect.Locks(true, InsLines(20, 10)).Plan().ToArray()) == "3:10,3:20"
                && string.Join(",", QmGenInspect.Locks(false, InsLines(20, 10)).Plan().ToArray()) == "6:10,6:20");
            CheckSums();
        }

        static void CheckSums()
        {
            List<SrcNewLine> lines = new List<SrcNewLine>();
            lines.Add(new SrcNewLine(1.5m).To("iArrsId", 5).To("iPOsID", 3));
            lines.Add(new SrcNewLine(2m).To("iArrsId", 6).To("iPOsID", 3));
            lines.Add(new SrcNewLine(4m).To("iArrsId", 8).To("iPOsID", 0));
            List<SrcNewLine> saved = new List<SrcNewLine> { lines[2], new SrcNewLine(2m).To("iPOsID", 3).To("iArrsId", 6), lines[0] };
            Expect("new rows matched", StockEditSrc.SameLines(saved, lines));
            saved[1] = new SrcNewLine(1.5m).To("iArrsId", 6).To("iPOsID", 3);
            saved[2] = new SrcNewLine(2m).To("iArrsId", 5).To("iPOsID", 3);
            Expect("new rows swapped", !StockEditSrc.SameLines(saved, lines) && !StockEditSrc.SameLines(lines.GetRange(0, 2), lines));
            Expect("caps merged", StockEditSrc.CapsOf("product_in", "产品检验单").Count == 2 && StockEditSrc.CapsOf("product_in", "生产订单").Count == 1
                && StockEditSrc.CapsOf("material_out", "生产订单").Count == 0);
            Dictionary<string, decimal> order = StockEditSrc.SumNew(lines, "iPOsID");
            Expect("sum by order line", order.Count == 1 && order["3"] == 3.5m && StockEditSrc.SumNew(lines, "iArrsId").Count == 3);
            CheckMagnitude();
            CheckLocked();
        }

        // 数量锁定的单据：与现值相同的数量（红字按绝对值）当作没给，其他字段保留；不同的留给后面拒绝。
        static void CheckLocked()
        {
            Dictionary<string, object> asked = Map("iquantity", "1.0", "cbmemo", "x");
            VoucherKind kind = Kinds.Find("purchase_in");
            Expect("same quantity dropped", StockEditSrc.DropSameQty(kind, "1.000000", asked).Count == 1
                && StockEditSrc.DropSameQty(kind, "-1", asked).ContainsKey("cbmemo"));
            Expect("other quantity kept", StockEditSrc.DropSameQty(kind, "2", asked).Count == 2);
            Expect("check source", StockEditSrc.CheckSource("采购到货单", true) == StockEditSrc.RedArrival
                && StockEditSrc.CheckSource("采购到货单", false) == "采购到货单");
        }

        // 红字的行数量是负数，和剩余比较时换成绝对值；蓝字不变。
        static void CheckMagnitude()
        {
            Dictionary<string, decimal> back = new Dictionary<string, decimal>();
            back["5"] = -2m;
            Expect("red magnitude", StockEditSrc.Magnitude(back, StockEditSrc.RedArrival)["5"] == 2m
                && StockEditSrc.Magnitude(back, "采购到货单")["5"] == -2m && StockEditSrc.IsRed(StockEditSrc.RedArrival)
                && !StockEditSrc.IsRed("采购到货单"));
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
