using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的序列号写入部分（StockNewRows、StockSnSave 的纯计算）：请求行与保存后明细行的对应、装载范围、回读核对。
    internal static class StockSnSaveSelfTest
    {
        public static void Run()
        {
            CheckMatch();
            CheckAmbiguous();
            CheckCheckSources();
            CheckBody();
            CheckSettled();
            CheckOutLine();
        }

        // 表体主键次序与请求相反时按行号对应；没带 serials 的行不要求唯一。
        static void CheckMatch()
        {
            List<StockBodyLine> sent = new List<StockBodyLine> { Line(0, 1, "a", "501", ""), Line(0, 2, "A", "502", ""), Line(0, 3, "B", "", "") };
            List<StockBodyLine> saved = new List<StockBodyLine> { Line(11, 3, "B", "", ""), Line(12, 2, "A", "502", ""), Line(13, 1, "A", "501", "7") };
            List<StockSnTarget> targets = StockSnSave.NewTargets(sent, saved, Plan("S1", "S2", null));
            Expect("by row number", targets.Count == 2 && targets[0].Line == 13 && targets[0].Serials[0] == "S1" && targets[0].At == "lines.0.serials"
                && targets[1].Line == 12 && targets[1].Serials[0] == "S2");
            sent[2].RowNo = saved[0].RowNo = 0;
            Expect("other lines free", StockSnSave.NewTargets(sent, saved, Plan("S1", null, null)).Count == 1);
        }

        static void CheckAmbiguous()
        {
            StockSnPlan plan = Plan("S1", null);
            Conflict("inventory", plan, Line(11, 1, "B", "", ""), Line(12, 2, "A", "", ""));
            Conflict("source", plan, Line(11, 1, "A", "502", ""), Line(12, 2, "A", "501", ""));
            Conflict("row number missing", plan, Line(11, 0, "A", "501", ""), Line(12, 2, "A", "502", ""));
            Conflict("two saved", plan, Line(11, 1, "A", "501", ""), Line(12, 1, "A", "", ""));
            Conflict("row count", plan, Line(11, 1, "A", "501", ""));
            List<StockBodyLine> same = new List<StockBodyLine> { Line(0, 1, "A", "", ""), Line(0, 1, "A", "", "") };
            Refused("two sent", "lines.0.serials", delegate
            {
                StockSnSave.NewTargets(same, new List<StockBodyLine> { Line(11, 1, "A", "", ""), Line(12, 2, "A", "", "") }, plan);
            });
        }

        // 检验单来源：行号和存货相同、检验单或合并检验的来源行不同时不对应。
        static void CheckCheckSources()
        {
            foreach (string kind in new string[] { "purchase_in", "product_in" })
            {
                string[] sources = StockSn.Find(Kinds.Find(kind)).Sources;
                Expect("check sources " + kind, Array.IndexOf(sources, "iCheckIdBaks") >= 0 && Array.IndexOf(sources, "imergecheckautoid") >= 0);
                foreach (string name in new string[] { "iCheckIdBaks", "imergecheckautoid" })
                {
                    StockBodyLine sent = Line(0, 1, "A", "", "");
                    StockBodyLine saved = Line(11, 1, "A", "", "");
                    sent.Sources = Array.ConvertAll(sources, delegate(string s) { return s == name ? "7" : ""; });
                    saved.Sources = Array.ConvertAll(sources, delegate(string s) { return s == name ? "8" : "0"; });
                    Refused(kind + " " + name, "lines.0.serials", delegate
                    {
                        StockSnSave.NewTargets(new List<StockBodyLine> { sent }, new List<StockBodyLine> { saved }, Plan("S1"));
                    });
                }
            }
        }

        static void CheckBody()
        {
            string sql = StockSnSave.BodySql(StockSn.Find(Kinds.Find("transfer")), new List<StockSnTarget> { Target(12, 1), Target(15, 2) });
            Expect("body", sql == "select * from V_ST_SNTransVouchs where id=? and autoid in (12,15)");
        }

        static void CheckSettled()
        {
            List<StockSnTarget> targets = new List<StockSnTarget> { Target(11, 1), Target(12, 2) };
            StockSnSave.Settled(new Dictionary<int, int> { { 11, 1 }, { 12, 2 } }, targets);
            Refused("too few", "lines.12.serials", delegate { StockSnSave.Settled(new Dictionary<int, int> { { 11, 1 }, { 12, 1 } }, targets); });
            Refused("other line", null, delegate { StockSnSave.Settled(new Dictionary<int, int> { { 11, 1 }, { 12, 2 }, { 13, 1 } }, targets); });
        }

        // 销售出库生单：发货行在预检之间消失。
        static void CheckOutLine()
        {
            Dictionary<int, Dictionary<string, object>> info = new Dictionary<int, Dictionary<string, object>>();
            info[7] = new Dictionary<string, object>();
            Expect("source line", StockGen.NeedOutLine(info, 7, 0) == info[7]);
            BridgeException got = Catch(delegate { StockGen.NeedOutLine(info, 8, 2); });
            Expect("source line gone", got != null && got.Status == 400 && got.Field == "lines.2.source_line_id");
        }

        static void Conflict(string name, StockSnPlan plan, params StockBodyLine[] saved)
        {
            List<StockBodyLine> sent = new List<StockBodyLine> { Line(0, 1, "A", "501", ""), Line(0, 2, "A", "502", "") };
            Refused(name, saved.Length == 2 ? "lines.0.serials" : null, delegate { StockSnSave.NewTargets(sent, new List<StockBodyLine>(saved), plan); });
        }

        static void Refused(string name, string field, Action act)
        {
            BridgeException got = Catch(act);
            Expect(name, got != null && got.Status == 409 && got.Field == field);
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

        static StockBodyLine Line(int key, int rowNo, string inv, params string[] sources)
        {
            StockBodyLine line = new StockBodyLine();
            line.Line = key;
            line.RowNo = rowNo;
            line.Inv = inv;
            line.Sources = sources;
            return line;
        }

        static StockSnTarget Target(int line, int count)
        {
            StockSnTarget target = new StockSnTarget();
            target.Line = line;
            target.Serials = new string[count];
            target.At = "lines." + line + ".serials";
            return target;
        }

        static StockSnPlan Plan(params string[] serials)
        {
            StockSnPlan plan = new StockSnPlan();
            plan.Lines = Array.ConvertAll(serials, delegate(string sn) { return sn == null ? null : new string[] { sn }; });
            plan.Paths = new string[serials.Length];
            for (int i = 0; i < serials.Length; i++)
            {
                plan.Paths[i] = serials[i] == null ? null : "lines." + i + ".serials";
            }
            return plan;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("stock sn save " + name);
            }
        }
    }
}
