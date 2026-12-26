using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的材料出库参照限额领料单部分：请求校验、分单字段、来源登记和一轮前后的核对。不连库、不建 COM。
    internal static class LimitIssueSelfTest
    {
        static readonly VoucherKind Out = Kinds.Find("material_out");

        public static void Run()
        {
            CheckRequest();
            CheckSplit();
            CheckRegistry();
            CheckAsks();
            CheckMade();
            CheckUndo();
        }

        static void CheckRequest()
        {
            Expect("is", LimitIssueReq.Is(Out, "limit_issue") && !LimitIssueReq.Is(Out, "material_app")
                && !LimitIssueReq.Is(Kinds.Find("product_in"), "limit_issue"));
            WorkItem item = Item(null, Line(1, 2), Line(2, 0.5m));
            Expect("handled", LimitIssueReq.Check(item, Out, "limit_issue") && !LimitIssueReq.Check(item, Out, "material_app"));
            Refused("other source", "split_by", delegate { LimitIssueReq.RefuseSplit(Item(List("cinvcode")), Out, "production_order"); });
            Refused("other target", "split_by", delegate { LimitIssueReq.RefuseSplit(Item(List("cinvcode")), Kinds.Find("incoming_check"), ""); });
            LimitIssueReq.RefuseSplit(Item(List("cinvcode")), Out, "limit_issue");
            item.Head["cWhCode"] = "W1";
            Refused("head", "head.cWhCode", delegate { LimitIssueReq.Check(item, Out, "limit_issue"); });
            Refused("no lines", "lines", delegate { LimitIssueReq.Parse(new object[0]); });
            Refused("same line", "lines.1.source_line_id", delegate { LimitIssueReq.Parse(new object[] { Line(1, 1), Line(1, 1) }); });
            Expect("mixed", LimitIssueReq.Parse(new object[] { Line(1, 1), Line(2, -1) }).Count == 2);
            Expect("qty lock", StockEditSrc.QtyLockOf(StockLimit.Source) != null && StockEditSrc.QtyLockOf("生产订单") == null);
            Refused("zero", "lines.0.quantity", delegate { LimitIssueReq.Parse(new object[] { Line(1, 0) }); });
            Refused("digits", "lines.0.quantity", delegate { LimitIssueReq.Parse(new object[] { Line(1, -0.0000001m) }); });
            Dictionary<string, object> line = Line(1, -3);
            line["cBatch"] = " B1 ";
            LimitAsk ask = LimitIssueReq.Parse(new object[] { line })[0];
            Expect("ask", ask.Id == 1 && ask.Qty == -3m && ask.Batch == "B1" && ask.At == "lines.0");
            line["cposition"] = "P1";
            Refused("position", "lines.0.cposition", delegate { LimitIssueReq.Parse(new object[] { line }); });
        }

        static void CheckSplit()
        {
            Expect("default", Split(null) == "cwhcode");
            Expect("more", Split(List("cDepCode", "cinvcode")) == "cwhcode,cdepcode,cinvcode" && Split(List("cwhcode")) == "cwhcode");
            foreach (object bad in new object[] { "cdepcode", 1, List(), List("cbatch"), List("cdepcode", "CDEPCODE"), List(1) })
            {
                object raw = bad;
                Refused("bad split", "split_by", delegate { Split(raw); });
            }
        }

        static string Split(object raw)
        {
            return string.Join(",", LimitIssueReq.SplitBy(Item(raw)));
        }

        static void CheckRegistry()
        {
            GenSourceTarget target = GenSourceTargets.Find("material_out");
            WorkItem item = Item(null, Line(1, -1));
            item.Type = Out;
            item.Id = 7;
            item.Source = Kinds.Find("limit_issue");
            Expect("signed", GenSources.Signed(item) && !target.Signed(item, "production_order"));
            Expect("single only", Array.IndexOf(target.Allowed(item), "limit_issue") < 0);
            Expect("locks", string.Join(",", GenSources.LockKeys(item, target)) == "limit_issue:7,new:material_out");
            Dictionary<string, object> meta = MetaWritable.Generate(Out, "limit_issue");
            string[] names = (string[])((Dictionary<string, object>)meta["lines"])["exact"];
            Expect("meta", Array.IndexOf(names, "serials") < 0 && Array.IndexOf(names, "positions") < 0);
            Expect("edit", StockEditSrc.SrcField(Out, false, "iquantity"));
        }

        static void CheckAsks()
        {
            Dictionary<int, LimitIssueOut.LimitLine> lines = Lines(1, 0m, 3m, "");
            LimitIssueOut.CheckAsks(Asks(1, -3m), lines);
            LimitIssueOut.CheckAsks(Asks(1, 100m), lines);
            Refused("over return", "lines.0.quantity", delegate { LimitIssueOut.CheckAsks(Asks(1, -3.5m), lines); });
            Refused("unknown", "lines.0.source_line_id", delegate { LimitIssueOut.CheckAsks(Asks(2, 1m), lines); });
            LimitIssueOut.RefusePending(lines);
            LimitIssueOut.RefusePending(Lines(1, 2m, 2m, "C1"));
            Refused("pending", null, delegate { LimitIssueOut.RefusePending(Lines(1, 2m, 0m, "")); });
        }

        static void CheckMade()
        {
            Dictionary<int, LimitIssueOut.LimitLine> before = Lines(1, 0m, 3m, "");
            Dictionary<int, LimitIssueOut.LimitLine> after = Lines(1, 2m, 5m, "C1");
            List<LimitAsk> asks = Asks(1, 2m);
            LimitIssueOut.CheckMade(asks, before, after, Made("1", "2.000000", "0"));
            Refused("quantity", null, delegate { LimitIssueOut.CheckMade(asks, before, after, Made("1", "1", "0")); });
            Refused("warehouse", null, delegate { LimitIssueOut.CheckMade(asks, before, after, Made("1", "2", "1")); });
            Refused("total", null, delegate { LimitIssueOut.CheckMade(asks, before, before, Made("1", "2", "0")); });
            // 批号变化：U8 按原行号重建该行，主键改变。
            Dictionary<int, LimitIssueOut.LimitLine> rebuilt = Lines(8, 2m, 5m, "C1");
            LimitIssueOut.CheckMade(asks, before, rebuilt, Made("8", "2", "0"));
            CheckTwins();
            rebuilt[8].RowNo = "2";
            Refused("other row", null, delegate { LimitIssueOut.CheckMade(asks, before, rebuilt, Made("8", "2", "0")); });
            Refused("nothing", null, delegate { LimitIssueOut.CheckMade(asks, before, after, new List<Dictionary<string, object>>()); });
        }

        // 行号为空的两行都换批号：存货不同时能认出，完全相同时调用 U8 之前拒绝。
        static void CheckTwins()
        {
            Dictionary<int, LimitIssueOut.LimitLine> before = Pair(1, 2, "", "");
            Dictionary<int, LimitIssueOut.LimitLine> after = Pair(8, 9, "B1", "");
            List<LimitAsk> asks = Asks(1, 2m);
            asks.AddRange(Asks(2, 2m));
            asks.ForEach(delegate(LimitAsk ask) { ask.Batch = "B1"; });
            before[2].Inv = "I2";
            after[9].Inv = "I2";
            LimitIssueOut.RefuseTwins(asks, before);
            Expect("rebuilt lines", LimitIssueOut.KeptId(asks[0], before, after) == 8 && LimitIssueOut.KeptId(asks[1], before, after) == 9);
            before[2].Inv = "";
            Refused("twins", "lines.0.source_line_id", delegate { LimitIssueOut.RefuseTwins(asks, before); });
            before[2].Batch = "B1";
            LimitIssueOut.RefuseTwins(asks, before);
        }

        static Dictionary<int, LimitIssueOut.LimitLine> Pair(int one, int two, string batch, string rowNo)
        {
            Dictionary<int, LimitIssueOut.LimitLine> map = Lines(one, 0m, 0m, "");
            map[two] = Lines(two, 0m, 0m, "")[two];
            foreach (LimitIssueOut.LimitLine line in map.Values)
            {
                line.Batch = batch;
                line.RowNo = rowNo;
            }
            return map;
        }

        static void CheckUndo()
        {
            List<Dictionary<string, object>> one = Outs("9", "");
            Dictionary<int, LimitIssueOut.LimitLine> round = Lines(1, 2m, 2m, "C9");
            LimitIssueOut.RequireOnly(one, round, 9);
            Refused("verified", null, delegate { LimitIssueOut.RequireOnly(Outs("9", "u"), round, 9); });
            Refused("ended", null, delegate { LimitIssueOut.RequireOnly(one, Lines(1, 0m, 2m, ""), 9); });
            List<Dictionary<string, object>> two = Outs("8", "u");
            two.AddRange(one);
            Refused("earlier round", null, delegate { LimitIssueOut.RequireOnly(two, round, 9); });
            LimitIssueOut.CheckUndone(Lines(1, 2m, 2m, "C1"), Lines(1, 0m, 0m, ""));
            Refused("not returned", null, delegate { LimitIssueOut.CheckUndone(Lines(1, 2m, 2m, "C1"), Lines(1, 0m, 2m, "")); });
            Refused("line gone", null, delegate { LimitIssueOut.CheckUndone(Lines(1, 2m, 2m, "C1"), new Dictionary<int, LimitIssueOut.LimitLine>()); });
            Refused("line replaced", null, delegate { LimitIssueOut.CheckUndone(Lines(1, 2m, 2m, "C1"), Lines(2, 0m, 0m, "")); });
        }

        static List<Dictionary<string, object>> Outs(string id, string handler)
        {
            return Row("ID", id, "cCode", "C" + id, "cHandler", handler);
        }

        static List<Dictionary<string, object>> Made(string line, string qty, string wrong)
        {
            return Row("line", line, "qty", qty, "wrong", wrong);
        }

        static List<Dictionary<string, object>> Row(params string[] pairs)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                row[pairs[i]] = pairs[i + 1];
            }
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(row);
            return rows;
        }

        static Dictionary<int, LimitIssueOut.LimitLine> Lines(int id, decimal acti, decimal total, string code)
        {
            LimitIssueOut.LimitLine line = new LimitIssueOut.LimitLine();
            line.Acti = acti;
            line.Total = total;
            line.Code = code;
            line.RowNo = "1";
            Dictionary<int, LimitIssueOut.LimitLine> map = new Dictionary<int, LimitIssueOut.LimitLine>();
            map[id] = line;
            return map;
        }

        static List<LimitAsk> Asks(int id, decimal qty)
        {
            return LimitIssueReq.Parse(new object[] { Line(id, qty) });
        }

        static Dictionary<string, object> Line(int id, decimal qty)
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["source_line_id"] = id;
            line["quantity"] = qty;
            return line;
        }

        static ArrayList List(params object[] items)
        {
            return new ArrayList(items);
        }

        static WorkItem Item(object split, params object[] lines)
        {
            WorkItem item = new WorkItem();
            item.Head = new Dictionary<string, object>();
            item.Lines = lines;
            item.Body = new Dictionary<string, object>();
            if (split != null)
            {
                item.Body[LimitIssueReq.SplitField] = split;
            }
            return item;
        }

        // field 为 null 时只要求拒绝。
        static void Refused(string name, string field, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name + " " + ex.Field, field == null || ex.Field == field);
                return;
            }
            Expect(name, false);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("LimitIssueSelfTest " + name);
            }
        }
    }
}
