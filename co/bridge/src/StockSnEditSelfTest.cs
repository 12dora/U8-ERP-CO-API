using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的序列号修改部分：请求里 serials 的取出（StockSnReq）、保存后每行最终序列号的计算（StockSnEditPlan）。
    internal static class StockSnEditSelfTest
    {
        public static void Run()
        {
            CheckTake();
            CheckKeep();
            CheckReplace();
            CheckAddDelete();
            CheckRefused();
            CheckCells();
            CheckSplit();
            CheckLost();
            CheckRaw();
            CheckStale();
            CheckLock();
        }

        static void CheckTake()
        {
            WorkItem item = Item(Row("op", "update", "line_id", 11, "serials", new object[] { "S1", "S2" }),
                Row("op", "update", "line_id", "12.0", "serials", new object[0]),
                Row("op", "delete", "line_id", 13),
                Row("op", "add", "cInvCode", "A", "iQuantity", 1, "serials", new object[] { "S9" }),
                Row("line_id", 14, "cbmemo", "x"));
            List<StockSnAsk> asks = StockSnEditPlan.AsksOf(item);
            Expect("asks", asks.Count == 4 && asks[0].Line == 11 && asks[0].Serials.Length == 2 && asks[1].Line == 12
                && asks[1].Serials.Length == 0 && asks[2].Line == 0 && asks[2].At == "lines.3.serials");
            Expect("not sent", asks[3].Line == 14 && asks[3].Serials == null);
            Refused("delete", "lines.0.serials", delegate { Item(Row("op", "delete", "line_id", 1, "serials", new object[0])); });
            Refused("count", "lines.0.serials",
                delegate { Item(Row("op", "update", "line_id", 1, "iQuantity", 2, "serials", new object[] { "S1" })); });
            Refused("add without qty", "lines.0.serials", delegate { Item(Row("op", "add", "serials", new object[] { "S1" })); });
            Refused("repeat", "lines.0.serials",
                delegate { Item(Row("op", "update", "line_id", 1, "serials", new object[] { "S1", "s1" })); });
        }

        // 没改的行原样保留（可以少于数量），清空的行没有目标。
        static void CheckKeep()
        {
            StockSnEditPlan plan = Plan(Row("op", "update", "line_id", 11, "cbmemo", "x"));
            List<StockSnTarget> all = plan.Targets();
            Expect("kept", all.Count == 2 && all[0].Kept && string.Join(",", all[0].Serials) == "S1,S2" && all[1].Serials.Length == 1);
            all = Plan(Row("op", "update", "line_id", 11, "serials", new object[0])).Targets();
            Expect("cleared", all.Count == 1 && all[0].Line == 12);
        }

        static void CheckReplace()
        {
            StockSnEditPlan plan = Plan(Row("op", "update", "line_id", 11, "iQuantity", 3, "serials", new object[] { "S1", "S4", "S5" }));
            plan.After[0].Qty = "3.000000";
            List<StockSnTarget> all = plan.Targets();
            Expect("replaced", !all[0].Kept && all[0].Serials.Length == 3 && all[0].Cells[0]["csnmemo"] == "m" && all[0].Cells[1] == null);
            plan = Plan(Row("op", "update", "line_id", 11, "serials", new object[] { "S1" }));
            Refused("count after save", "lines.0.serials", delegate { plan.Targets(); });
            // 序列号换到另一行：两行都给出。
            all = Plan(Row("op", "update", "line_id", 11, "serials", new object[] { "S2", "S3" }),
                Row("op", "update", "line_id", 12, "serials", new object[] { "S1", "S6" })).Targets();
            Expect("moved", all[1].Cells[0]["csnmemo"] == "m");
        }

        static void CheckAddDelete()
        {
            StockSnEditPlan plan = Plan(Row("op", "add", "cInvCode", "A", "iQuantity", 1, "serials", new object[] { "S8" }),
                Row("op", "delete", "line_id", 11));
            plan.After.RemoveAt(0);
            plan.After.Add(Line(20, "A", "1", ""));
            plan.After[1].RowNo = 3;
            plan.Added = new List<StockBodyLine> { Line(0, "a", "", "") };
            plan.Added[0].RowNo = 3;
            List<StockSnTarget> all = plan.Targets();
            Expect("add", all.Count == 2 && all[1].Line == 20 && all[1].Serials[0] == "S8" && all[1].At == "lines.0.serials");
            plan.After.Add(Line(21, "A", "1", ""));
            Conflict("extra line", plan);
            CheckAddOrder();
        }

        // 新增两行，主键次序与行号相反：按行号对应。
        static void CheckAddOrder()
        {
            StockSnEditPlan plan = Plan(Row("op", "add", "cInvCode", "A", "iQuantity", 1, "serials", new object[] { "S8" }),
                Row("op", "add", "cInvCode", "A", "iQuantity", 1, "serials", new object[] { "S9" }));
            plan.After.Add(Line(20, "A", "1", ""));
            plan.After.Add(Line(21, "A", "1", ""));
            plan.Added = new List<StockBodyLine> { Line(0, "A", "", ""), Line(0, "A", "", "") };
            plan.After[2].RowNo = plan.Added[1].RowNo = 4;
            plan.After[3].RowNo = plan.Added[0].RowNo = 3;
            List<StockSnTarget> all = plan.Targets();
            Expect("add order", all[2].Line == 20 && all[2].Serials[0] == "S9" && all[3].Line == 21 && all[3].Serials[0] == "S8");
            plan.After[3].RowNo = 4;
            Conflict("add ambiguous", plan);
        }

        static void CheckRefused()
        {
            StockSnEditPlan plan = Plan(Row("op", "update", "line_id", 12, "iQuantity", 1), Row("op", "update", "line_id", 11, "iQuantity", 3));
            plan.After[0].Qty = "3";
            Refused("quantity without serials", "lines.1.serials", delegate { plan.Targets(); });
            Refused("repeat with kept", "lines.0.serials",
                delegate { Plan(Row("op", "update", "line_id", 12, "serials", new object[] { "s1", "S7" })).Targets(); });
            Refused("unknown line", "lines.0.serials",
                delegate { Plan(Row("op", "update", "line_id", 99, "serials", new object[] { "S7" })).Targets(); });
            StockSnEditPlan untouched = Plan();
            untouched.After[0].Inv = "B";
            Conflict("changed by U8", untouched);
            StockSnEditPlan huge = Plan();
            huge.Before[1].Qty = huge.After[1].Qty = "1000000";
            Conflict("huge kept line", huge);
        }

        // 货位只在行上没有单个货位时原样带回。
        static void CheckCells()
        {
            StockSnEditPlan plan = Plan();
            Expect("position kept", plan.Targets()[0].Cells[0]["cPosition"] == "P1");
            plan = Plan();
            plan.After[0].Pos = "P2";
            Expect("position moved", !plan.Targets()[0].Cells[0].ContainsKey("cPosition"));
            plan = Plan();
            plan.Before[0].Pos = "P1";
            Expect("position cleared", !plan.Targets()[0].Cells[0].ContainsKey("cPosition"));
        }

        // 生单拆行：来源行 501 的序列号在行 11 上，拆出行 20。
        static void CheckSplit()
        {
            StockSnEditPlan plan = Plan();
            plan.Before[0].Sources = plan.After[0].Sources = new string[] { "501" };
            plan.Before[1].Sources = plan.After[1].Sources = new string[] { "502" };
            plan.Old.RemoveAt(2);
            plan.After.Add(Line(20, "A", "1", ""));
            plan.After[2].Sources = new string[] { "501" };
            plan.Asks = new List<StockSnAsk> { Ask(11, "S1") };
            try
            {
                plan.RequireSplit();
            }
            catch (BridgeException ex)
            {
                Expect("split refused", ex.Status == 409 && ex.Code == "state_mismatch");
                plan.Asks.Add(Ask(20, "S2"));
                plan.RequireSplit();
                plan.Asks.RemoveAt(1);
                plan.After[2].Sources = new string[] { "502" };
                plan.RequireSplit();
                return;
            }
            throw new InvalidOperationException("stock sn edit split");
        }

        static StockSnAsk Ask(int line, string sn)
        {
            StockSnAsk ask = new StockSnAsk();
            ask.Line = line;
            ask.Serials = new string[] { sn };
            return ask;
        }

        // 已录个数：空和 0 不是旧值。
        static void CheckStale()
        {
            Expect("stale count", StockSnEdit.Stale("2") && StockSnEdit.Stale("1.000000"));
            Expect("no count", !StockSnEdit.Stale("") && !StockSnEdit.Stale("0") && !StockSnEdit.Stale("0.000000"));
        }

        // 清掉序列号之后失败：回滚前事务已不在时 504，否则原样。
        static void CheckLost()
        {
            BridgeException refused = new BridgeException(409, "u8_rejected", "x");
            BridgeException lost = StockSnSave.LostOf(refused, true, "0");
            Expect("lost", lost != null && lost.Status == 504 && lost.Code == "outcome_unknown");
            Expect("lost unreadable", StockSnSave.LostOf(refused, true, null) != null);
            Expect("tran held", StockSnSave.LostOf(refused, true, "1") == null);
            Expect("nothing dropped", StockSnSave.LostOf(refused, false, "0") == null);
        }

        // 写回的列保留空白和空串，NULL 不写回。
        static void CheckRaw()
        {
            StockSnOld old = StockSnRead.OldOf(Row("line_id", 11, "sn", "S1", "csnmemo", " m ", "cSNDefine1", "  ", "cSNDefine2", "", "cSNDefine3", null),
                new List<string> { "csnmemo", "cSNDefine1", "cSNDefine2", "cSNDefine3" });
            Expect("raw cells", old.Line == 11 && old.Cells.Count == 3 && old.Cells["cSNDefine2"] == "" && old.Cells["csnmemo"] == " m " && old.Cells["cSNDefine1"] == "  ");
        }

        static void CheckLock()
        {
            VoucherKind kind = Kinds.Find("transfer");
            string[] sql = StockSnRead.LockSql(kind, StockSn.Find(kind));
            Expect("lock order", sql.Length == 2 && sql[0].Contains(kind.HeadTable + " WITH (UPDLOCK, HOLDLOCK)")
                && sql[1].Contains("TransVouchs WITH (UPDLOCK, HOLDLOCK)"));
        }

        // 单据：行 11 两件（S1、S2）、行 12 两件只录了一件（S3），存货都是 A。
        static StockSnEditPlan Plan(params object[] rows)
        {
            StockSnEditPlan plan = new StockSnEditPlan();
            plan.Before = new List<StockBodyLine> { Line(11, "A", "2.000000", ""), Line(12, "A", "2", "") };
            plan.After = new List<StockBodyLine> { Line(11, "a", "2", ""), Line(12, "A", "2", "") };
            plan.Old = new List<StockSnOld> { Old(11, "S1", "csnmemo", "m"), Old(11, "S2", "cSNDefine1", "d"), Old(12, "S3", "csnmemo", "n") };
            plan.Old[0].Cells["cPosition"] = "P1";
            plan.Asks = StockSnEditPlan.AsksOf(Item(rows));
            return plan;
        }

        static StockBodyLine Line(int id, string inv, string qty, string pos)
        {
            StockBodyLine line = new StockBodyLine();
            line.Line = id;
            line.Inv = inv;
            line.Qty = qty;
            line.Pos = pos;
            line.Sources = new string[0];
            return line;
        }

        static StockSnOld Old(int line, string sn, string col, string value)
        {
            StockSnOld old = new StockSnOld();
            old.Line = line;
            old.Sn = sn;
            old.Cells = new Dictionary<string, string>();
            old.Cells[col] = value;
            return old;
        }

        static WorkItem Item(params object[] rows)
        {
            WorkItem item = new WorkItem();
            item.Type = Kinds.Find("other_in");
            item.Path = StockSnReq.UpdatePath;
            item.Lines = rows;
            item.Serials = StockSnReq.Take(item);
            return item;
        }

        static Dictionary<string, object> Row(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static void Refused(string name, string field, Action act)
        {
            BridgeException got = Catch(act);
            Expect(name, got != null && got.Status == 400 && got.Field == field);
        }

        static void Conflict(string name, StockSnEditPlan plan)
        {
            BridgeException got = Catch(delegate { plan.Targets(); });
            Expect(name, got != null && got.Status == 409);
        }

        static BridgeException Catch(Action act)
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
                throw new InvalidOperationException("stock sn edit " + name);
            }
        }
    }
}
