using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的材料出库、产成品入库生单请求部分（不连库）：多来源、每张来源的行数、红字 red、替代料 cinvcode 与锁键。
    internal static class MfgGenSelfTest
    {
        static readonly VoucherKind Out = Kinds.Find("material_out");
        static readonly VoucherKind In = Kinds.Find("product_in");

        public static void Run()
        {
            CheckSources();
            CheckRed();
            CheckSubstitute();
            CheckPickSub();
            CheckLocks();
            CheckMeta();
            CheckHeadSource();
            CheckQtyLimits();
            CheckAskLines();
            CheckRedHead();
            CheckSubGuard();
            CheckRedRows();
            CheckSupplement();
            CheckAdded();
        }

        // 补料只收参照生产订单的材料出库，值只能是布尔；选项打开时拒绝。
        static void CheckSupplement()
        {
            Dictionary<string, object> head = Head();
            head["bIsComplement"] = true;
            object[] lines = new object[] { Line(5) };
            MfgReq.CheckGenerate(Out, head, lines, "production_order");
            Refused("supplement app", "head.bIsComplement", delegate { MfgReq.CheckGenerate(Out, head, lines, "material_app"); });
            Refused("supplement in", "head.bIsComplement", delegate { MfgReq.CheckGenerate(In, head, lines, "production_order"); });
            head["bIsComplement"] = 1;
            Refused("supplement type", "head.biscomplement", delegate { MfgReq.CheckGenerate(Out, head, lines, "production_order"); });
            Expect("supplement option", MfgGen.SupplementWhy(true, true) != null && MfgGen.SupplementWhy(true, false) == null
                && MfgGen.SupplementWhy(false, true) == null);
        }

        // 修改时新增来源行：规则表、行上的键、换成生单行、表头来源列。
        static void CheckAdded()
        {
            Expect("add rules", StockEditSrc.CanAdd("product_in", "生产订单") && StockEditSrc.CanAdd("product_in", "产品检验单")
                && StockEditSrc.CanAdd("material_out", "生产订单") && StockEditSrc.CanAdd("purchase_in", "采购订单")
                && !StockEditSrc.CanAdd("product_in", "产品不良品处理单") && !StockEditSrc.CanAdd("purchase_in", "来料检验单"));
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["source_line_id"] = 5;
            line["cBatch"] = "B001";
            line["source_id"] = 7;
            StockEditSrc.CheckAddKeys(In, line, true);
            Refused("add source_id", "lines.source_id", delegate { StockEditSrc.CheckAddKeys(Out, line, false); });
            Dictionary<string, object> gen = MfgGen.GenLine(line, 5, 2m);
            Expect("add gen line", gen.Count == 3 && MfgReq.LineId(gen) == 5 && MfgReq.LineQty(gen) == 2m && MfgReq.Text(gen, "cbatch") == "B001");
            Expect("add check id", MfgGen.CheckOf(line, 5) == 7 && MfgGen.CheckOf(new Dictionary<string, object>(), 5) == 5);
            Dictionary<string, object> bad = new Dictionary<string, object>();
            bad["Source_ID"] = 0;
            Refused("add check id bad", "lines.source_id", delegate { MfgGen.CheckOf(bad, 5); });
            CheckHeadDiff();
            Expect("add head in", MfgGen.HeadCells(new Dictionary<string, object>(), false).Count == 1);
            Expect("add head out", MfgGen.HeadCells(new Dictionary<string, object>(), true)["cMPoCode"] == "");
        }

        // 来源没变的列不写；多张订单删到一张时补上订单号等，新增另一张时清空。
        static void CheckHeadDiff()
        {
            List<MfgGen.MfgLine> two = new List<MfgGen.MfgLine> { Row("1", "M1", "P1", "10"), Row("2", "M2", "P2", "5") };
            List<MfgGen.MfgLine> last = two.GetRange(1, 1);
            Dictionary<string, string> cells = MfgGen.HeadDiff(two, last, true);
            Expect("head filled", cells.Count == 4 && cells["cMPoCode"] == "M2" && cells["cPsPcode"] == "P2" && cells["iMQuantity"] == "5"
                && cells["iProOrderId"] == "2");
            cells = MfgGen.HeadDiff(last, two, true);
            Expect("head cleared", cells["cMPoCode"] == "" && cells["cPsPcode"] == "" && cells["iMQuantity"] == "" && cells["iProOrderId"] == "1");
            Expect("head same", MfgGen.HeadDiff(last, last, true).Count == 0 && MfgGen.HeadDiff(last, new List<MfgGen.MfgLine>(), true).Count == 0);
        }

        static void CheckSources()
        {
            GenSource[] two = new GenSource[] { Source(1, Line(5)), Source(2, Line(5), Line(6)) };
            MfgReq.CheckSources(Out, Head(), two, true, "production_order");
            MfgReq.CheckSources(In, Head(), two, true, "production_order");
            MfgReq.CheckSources(In, Head(), two, true, "qm_product_reject");
            two[1].Lines = new object[] { Line(5), Line(5) };
            Refused("dup", "sources.1.lines.1.source_line_id", delegate { MfgReq.CheckSources(Out, Head(), two, true, "production_order"); });
            object[] many = new object[MfgReq.CheckLinesMax + 1];
            for (int i = 0; i < many.Length; i++)
            {
                many[i] = Line(i + 1);
            }
            Refused("check lines", "lines", delegate { MfgReq.CheckGenerate(In, Head(), many, "qm_product_check"); });
            MfgReq.CheckGenerate(In, Head(), many, "production_order");
        }

        static void CheckRed()
        {
            Dictionary<string, object> head = Head();
            head["Red"] = true;
            object[] lines = new object[] { Line(5) };
            MfgReq.CheckGenerate(Out, head, lines, "production_order");
            MfgReq.CheckGenerate(In, head, lines, "production_order");
            MfgReq.CheckGenerate(In, head, lines, "qm_product_check");
            Refused("red reject", "head.Red", delegate { MfgReq.CheckGenerate(In, head, lines, "qm_product_reject"); });
            Refused("red app", "head.Red", delegate { MfgReq.CheckGenerate(Out, head, lines, "material_app"); });
            head["Red"] = "1";
            Refused("red type", null, delegate { MfgReq.CheckGenerate(Out, head, lines, "production_order"); });
            head["Red"] = true;
            head["red"] = false;
            Refused("red twice", "head.red", delegate { MfgReq.CheckGenerate(Out, head, lines, "production_order"); });
        }

        static void CheckSubstitute()
        {
            Dictionary<string, object> line = Line(5);
            line["cInvCode"] = "I0002";
            object[] lines = new object[] { line };
            MfgReq.CheckGenerate(Out, Head(), lines, "production_order");
            Refused("sub app", "lines.0.cInvCode", delegate { MfgReq.CheckGenerate(Out, Head(), lines, "material_app"); });
            Refused("sub in", "lines.0.cInvCode", delegate { MfgReq.CheckGenerate(In, Head(), lines, "production_order"); });
            Expect("sub no free", MfgReq.SubFree(line) == null);
            line["Free2"] = "B";
            MfgReq.CheckGenerate(Out, Head(), lines, "production_order");
            Expect("sub free", string.Join("|", MfgReq.SubFree(line)) == "|B||||||||");
            Refused("sub free app", null, delegate { MfgReq.CheckGenerate(Out, Head(), lines, "material_app"); });
            line["Free2"] = 1;
            Refused("sub free text", "lines.0.free2", delegate { MfgReq.CheckGenerate(Out, Head(), lines, "production_order"); });
            line["Free2"] = "";
            Expect("sub free blank", MfgReq.SubFree(line) != null);
            line.Remove("cInvCode");
            Refused("sub free alone", "lines.0.cinvcode", delegate { MfgReq.CheckGenerate(Out, Head(), lines, "production_order"); });
        }

        // 同一存货的替代料按自由项认；没给自由项时只对应一种物料才认。
        static void CheckPickSub()
        {
            List<Dictionary<string, object>> one = new List<Dictionary<string, object>> { SubPart("1", "A", "") };
            List<Dictionary<string, object>> two = new List<Dictionary<string, object>> { SubPart("1", "A", "X"), SubPart("2", "A", "Y") };
            string[] none = BomFree.None();
            Expect("pick only", Picked(null, null, one) == "1" && Picked(Free("a", ""), null, one) == "1");
            Expect("pick free", Picked(Free("A", "y"), null, two) == "2" && Picked(Free("A", "Y"), none, two) == "2");
            Expect("pick own", Picked(null, none, new List<Dictionary<string, object>>()) == "" && Picked(none, none, two) == "");
            Refused("pick two", "lines.free2", delegate { Picked(null, null, two); });
            Refused("pick own or sub", "lines.free1", delegate { Picked(null, none, one); });
            Refused("pick partial", "lines.cinvcode", delegate { Picked(Free("A", ""), null, two); });
            Refused("pick none", "lines.cinvcode", delegate { Picked(null, null, new List<Dictionary<string, object>>()); });
            Refused("pick repeated", "lines.cinvcode", delegate { Picked(null, null,
                new List<Dictionary<string, object>> { SubPart("1", "A", ""), SubPart("2", "A", "") }); });
        }

        static string Picked(string[] free, string[] own, List<Dictionary<string, object>> subs)
        {
            Dictionary<string, object> sub = MfgGen.PickSub("I0002", free, own, subs);
            return sub == null ? "" : CoRows.Col(sub, "SubId");
        }

        static string[] Free(string first, string second)
        {
            string[] free = BomFree.None();
            free[0] = first;
            free[1] = second;
            return free;
        }

        static Dictionary<string, object> SubPart(string id, string first, string second)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["SubId"] = id;
            row["free1"] = first;
            row["free2"] = second;
            return row;
        }

        static void CheckLocks()
        {
            WorkItem item = new WorkItem();
            item.Type = Out;
            item.Source = Kinds.Find("production_order");
            item.GenSources = new GenSource[] { Source(7, Line(1)), Source(8, Line(2)) };
            Expect("locks", string.Join(",", GenSources.LockKeys(item, GenSources.Find("material_out")))
                == "production_order:7,production_order:8,new:material_out");
            item.GenSources = null;
            item.Id = 9;
            item.Source = Kinds.Find("material_app");
            Expect("single app locks", string.Join(",", GenSources.LockKeys(item, GenSources.Find("material_out")))
                == "material_app:9,new:material_out");
            string plan = string.Join(",", new MfgSrcLock().Add(MfgSrcLock.Component, new int[] { 9, 3, 9, 0 })
                .Add(MfgSrcLock.Order, 5).Add(MfgSrcLock.Check, 8).Add(MfgSrcLock.Merge, 7).Add(MfgSrcLock.Check, 2).Plan().ToArray());
            Expect("row locks " + plan, plan == "4:7,5:2,5:8,6:5,7:3,7:9");
            Expect("link tables", MfgSrcLock.TableOf("material_out", "iMPoIds") == MfgSrcLock.Component
                && MfgSrcLock.TableOf("material_out", "iTrIds") == MfgSrcLock.Limit
                && MfgSrcLock.TableOf("product_in", "iMPoIds") == MfgSrcLock.Order
                && MfgSrcLock.TableOf("product_in", "imergecheckautoid") == MfgSrcLock.Merge
                && MfgSrcLock.TableOf("product_in", "iCheckIdBaks") == MfgSrcLock.Check);
        }

        // 表头 red：字段名不分大小写只能给一次。
        static void CheckRedHead()
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            Expect("red none", !StockCo.RedHead(null) && !StockCo.RedHead(head));
            head["red"] = true;
            Expect("red one", StockCo.RedHead(head));
            head["Red"] = false;
            try
            {
                StockCo.RedHead(head);
            }
            catch (BridgeException ex)
            {
                Expect("red twice", ex.Status == 400 && ex.Field == "head.Red");
                return;
            }
            Expect("red twice refused", false);
        }

        // 数量按 6 位小数比较；修改与生单同一范围，修改的请求数量取整到 6 位小数。
        static void CheckQtyLimits()
        {
            MfgGen.RequireLeft(true, 1m, 1m);
            MfgGen.RequireLeft(false, 2m, 1m);
            try
            {
                MfgGen.RequireLeft(true, 1.000001m, 1m);
                Expect("one step over", false);
            }
            catch (BridgeException ex)
            {
                Expect("one step over", ex.Status == 409);
            }
            MfgReq.RequireEditQty(Out, 1.000001m, "lines.iquantity");
            MfgReq.RequireEditQty(Kinds.Find("sale_out"), 1.0000001m, "lines.iquantity");
            Refused("edit raw zero", "lines.iquantity", delegate { StockEditSrc.EditQty(Out, "0.0000001"); });
            Expect("edit round", StockEditSrc.EditQty(In, "1.0000005") == 1.000001m && StockEditSrc.EditQty(Out, "2.00000049") == 2m);
            Expect("edit raw", StockEditSrc.EditQty(Out, " 1.000001 ") == 1.000001m
                && StockEditSrc.EditQty(Kinds.Find("sale_out"), "1.0000006") == 1.000001m);
            Refused("edit max", "lines.iquantity", delegate { MfgReq.RequireEditQty(Out, 1000000000001m, "lines.iquantity"); });
        }

        // 库存单据修改的请求数量在入口取整一次：超出 6 位的改写为取整值（含红字与调拨列），取整为 0 的留给数量校验拒绝，请求本身不改。
        static void CheckAskLines()
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["iQuantity"] = "1.00000049";
            line["itvquantity"] = -2.0000005m;
            line["iunitcost"] = "0.00000049";
            Dictionary<string, object> kept = new Dictionary<string, object>();
            kept["iquantity"] = 3m;
            Dictionary<string, object> tiny = new Dictionary<string, object>();
            tiny["iquantity"] = "0.0000001";
            object[] asked = StockEdit.AskLines(new object[] { line, kept, tiny, "x" });
            Dictionary<string, object> first = (Dictionary<string, object>)asked[0];
            Expect("ask round", (string)first["iQuantity"] == "1" && (string)first["itvquantity"] == "-2.000001"
                && (string)first["iunitcost"] == "0.00000049");
            Expect("ask kept", (decimal)((Dictionary<string, object>)asked[1])["iquantity"] == 3m && (string)asked[3] == "x");
            Expect("ask zero", (string)((Dictionary<string, object>)asked[2])["iquantity"] == "0");
            Expect("ask copy", (string)line["iQuantity"] == "1.00000049");
        }

        // 替代料出库：新行须挂到替代料自己的子件行；原子件需用量须减少，已到下限或被取整为 0 的除外。
        static void CheckSubGuard()
        {
            MfgGen.MfgLine line = Row("7", "M7", "P1", "10");
            line.Id = 11;
            line.Qty = 2m;
            line.Src["MoDId"] = "21";
            line.Src["InvCode"] = "I0002";
            Dictionary<string, object> row = SubRow();
            Expect("sub linked", MfgGen.SubLinked(row, line));
            string[] wrong = new string[] { "Swap", "0", "OwnSub", "0", "AllocateId", "11", "AllocateId", "", "MoDId", "22", "AllocInv", "I0001" };
            for (int i = 0; i < wrong.Length; i += 2)
            {
                row = SubRow();
                row[wrong[i]] = wrong[i + 1];
                Expect("sub wrong " + wrong[i], !MfgGen.SubLinked(row, line));
            }
            MfgGen.RequireSubQty(SubRow(), line, false);
            MfgGen.RequireSubQty(SubRow(), line, true);
            foreach (string key in new string[] { "Iss", "Qty", "Rep" })
            {
                row = SubRow();
                row[key] = "1.99";
                try
                {
                    MfgGen.RequireSubQty(row, line, true);
                }
                catch (BridgeException ex)
                {
                    row = null;
                    Expect("sub qty " + key, ex.Status == 409);
                }
                Expect("sub qty refused " + key, row == null);
            }
            Expect("need cut", MfgGen.NeedCut(10m, 9.666666m, 0m, 0.333334m) && MfgGen.NeedCut(10m, 8.95m, 0m, 1m));
            Expect("need kept", !MfgGen.NeedCut(10m, 10m, 0m, 1m) && !MfgGen.NeedCut(10m, 11m, 0m, 0.1m) && !MfgGen.NeedCut(10m, 10m, 9m, 1m));
            Expect("need floor", MfgGen.NeedCut(3m, 3m, 3m, 1m) && MfgGen.NeedCut(0m, 0m, -2m, 1m) && MfgGen.NeedCut(2m, 3m, 3m, 1m));
            Expect("need rounded", MfgGen.NeedCut(10m, 10m, 0m, 0.004m));
        }

        static Dictionary<string, object> SubRow()
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            string[] pairs = new string[] { "Swap", "1", "OwnSub", "1", "Inv", "i0002", "Qty", "2.0000", "AllocateId", "12", "MoDId", "21", "AllocInv", "I0002", "Iss", "2", "Rep", "2" };
            for (int i = 0; i < pairs.Length; i += 2)
            {
                row[pairs[i]] = pairs[i + 1];
            }
            return row;
        }

        // 红字判断：写入核对与列表同一口径；采购入库另看表头。
        static void CheckRedRows()
        {
            Dictionary<string, object> state = new Dictionary<string, object>();
            state["red"] = "0";
            state["top_qty"] = "-0.5";
            Expect("red rows", StockCo.RedOk(Out, state) && !StockCo.RedOk(Kinds.Find("purchase_in"), state));
            state["top_qty"] = "0";
            Expect("zero row", !StockCo.RedOk(Out, state));
            state["top_qty"] = null;
            Expect("no rows", !StockCo.RedOk(Out, state));
            foreach (string name in new string[] { "material_out", "product_in" })
            {
                ListKind kind = ListKinds.Find(name);
                Expect("list red " + name, kind[ListKind.Red].Contains("h.bredvouch") && kind[ListKind.Red].Contains("b.top_qty < 0")
                    && ListSql.ApplyOf(kind).Contains(StockCo.TopQty) && ListSql.ApplyOf(kind).Contains(" AS bu"));
            }
            Expect("list red head", ListKinds.Find("purchase_in")[ListKind.Red] == "h.bredvouch");
        }

        static void CheckMeta()
        {
            Expect("red kinds", MfgReq.AllowsRed("product_in", "qm_product_check") && !MfgReq.AllowsRed("product_in", "qm_product_reject"));
            Expect("sub kinds", MfgReq.AllowsSub("material_out", "production_order") && !MfgReq.AllowsSub("material_out", "material_app"));
            Predicate<string> mo = MfgReq.MoreKeys("material_out", "production_order");
            Predicate<string> app = MfgReq.MoreKeys("material_out", "material_app");
            Expect("line dates", mo("dmadedate") && mo("free1") && app("dvdate") && !app("cinvcode")
                && MfgReq.MoreKeys("product_in", "production_order") == null);
            Expect("substituted qty", MfgGen.SubstitutedQty(10m, 2m) == 5m && MfgGen.SubstitutedQty(1m, 3m) == 0.333334m);
        }

        // 表头来源信息：订单主键取第一行，订单号、产品、订单数量只在各行相同时有。
        static void CheckHeadSource()
        {
            List<MfgGen.MfgLine> lines = new List<MfgGen.MfgLine>();
            lines.Add(Row("7", "M7", "P1", "10"));
            Expect("head one", HeadText(lines, false) == "7|M7|P1|10");
            lines.Add(Row("8", "M8", "P1", "20"));
            Expect("head orders", HeadText(lines, false) == "7||P1|");
            Expect("head rejects", HeadText(lines, true) == "7|M7|P1|");
            lines[1] = Row("7", "M7", "P2", "10");
            Expect("head products", HeadText(lines, false) == "7|M7||");
            lines.RemoveAt(1);
            lines[0].Merged = true;
            Expect("head merged", HeadText(lines, false) == "7||P1|10");
        }

        static string HeadText(List<MfgGen.MfgLine> lines, bool codeOfFirst)
        {
            Dictionary<string, object> head = MfgGen.HeadSrc(lines, codeOfFirst);
            return CoRows.Col(head, "MoId") + "|" + CoRows.Col(head, "MoCode") + "|" + CoRows.Col(head, "ProdCode") + "|" + CoRows.Col(head, "MoQty");
        }

        static MfgGen.MfgLine Row(string order, string code, string product, string qty)
        {
            MfgGen.MfgLine line = new MfgGen.MfgLine();
            line.Src = new Dictionary<string, object>();
            line.Src["MoId"] = order;
            line.Src["MoCode"] = code;
            line.Src["ProdCode"] = product;
            line.Src["MoQty"] = qty;
            return line;
        }

        static Dictionary<string, object> Head()
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["cwhcode"] = "W01";
            head["crdcode"] = "101";
            return head;
        }

        static Dictionary<string, object> Line(int id)
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["source_line_id"] = id;
            line["quantity"] = 1;
            return line;
        }

        static GenSource Source(int id, params object[] lines)
        {
            GenSource source = new GenSource();
            source.Id = id;
            source.Lines = lines;
            return source;
        }

        delegate void Act();

        static void Refused(string name, string field, Act act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name + " " + ex.Field, ex.Status == 400 && (field == null || ex.Field == field));
                return;
            }
            throw new InvalidOperationException("mfg gen " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("mfg gen " + name);
            }
        }
    }
}
