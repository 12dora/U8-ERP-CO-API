using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的保质期批次日期部分：哪些单据按结存带日期、结存记录怎么挑。只测纯逻辑，不连库、不建 COM。
    internal static class StockLotDatesSelfTest
    {
        public static void Run()
        {
            CheckKinds();
            CheckPick();
            CheckAmbiguous();
            CheckUnmatched();
            CheckSettle();
            CheckInherit();
            CheckChanged();
            CheckArgs();
            CheckMode();
            CheckSwapLot();
            CheckCarried();
            CheckHidden();
        }

        // 来源单据读不了时，报错不带存货编码和批号；状态和字段不变。
        static void CheckHidden()
        {
            string open = StockLotDates.What("INV-A", "LOT-A", "W1", false);
            string shut = StockLotDates.What("INV-A", "LOT-A", "W1", true);
            Expect("names shown", open.Contains("INV-A") && open.Contains("LOT-A") && open.Contains("W1"));
            Expect("names hidden", !shut.Contains("INV-A") && !shut.Contains("LOT-A") && shut.Contains("W1"));
            Expect("batch shown", BatchError("INV-A").Contains("INV-A"));
            Expect("batch hidden", BatchError("").StartsWith("来源行的存货 未启用批次管理", System.StringComparison.Ordinal));
        }

        static string BatchError(string inv)
        {
            try
            {
                StockInvSwap.CheckBatch(inv, false, false, "LOT-A");
                return "";
            }
            catch (BridgeException ex)
            {
                return ex.Status == 400 && ex.Field == "lines.cbatch" ? ex.Message : "";
            }
        }

        // 参照退货单的红字行：换了批号时来源行的日期列不沿用，保质期天数和单位照抄。
        static void CheckCarried()
        {
            Expect("same lot", StockLotDates.SameLot("L1", "") && StockLotDates.SameLot("L1", "l1") && !StockLotDates.SameLot("L1", "L2"));
            Expect("date columns", StockLotDates.LotDate("dmadedate") && StockLotDates.LotDate("dvdate") && StockLotDates.LotDate("dexpirationdate")
                && StockLotDates.LotDate("cexpirationdate") && !StockLotDates.LotDate("imassdate") && !StockLotDates.LotDate("cfree1"));
        }

        static void CheckSettle()
        {
            Expect("undated missing", Settled(List(Record("", "", "1")), "", "") == 400);
            Expect("undated stated", Settled(List(Record("", "", "1")), "2026-01-01", "2026-02-01") == 0);
            Expect("half dated missing", Settled(List(Record("", "2026-02-01", "1")), "", "") == 400);
            Expect("half dated stated", Settled(List(Record("", "2026-02-01", "1")), "2026-01-01", "") == 0);
            Expect("half dated other", Settled(List(Record("", "2026-02-01", "1")), "2026-01-01", "2026-03-01") == 409);
            Expect("dated", Settled(List(Record("2026-01-01", "2026-02-01", "1")), "", "") == 0);
            Expect("exact first", Valid(StockLotDates.Pick(List(Record("", "", "9"), Record("2026-01-01", "2026-02-01", "1")),
                "2026-01-01", "", "x")) == "2026-02-01");
        }

        // 行上带来的日期 2026-01-01 / 2026-01-31 换到另一仓库的结存。
        static void CheckInherit()
        {
            Expect("inherit no record", Inherited(List(), "2026-01-01", "2026-01-31") == "keep");
            Expect("inherit same", Inherited(List(Record("2026-01-01", "", "1")), "2026-01-01", "2026-01-31") == "fill");
            Expect("inherit undated", Inherited(List(Record("", "", "1")), "2026-01-01", "2026-01-31") == "fill");
            Expect("inherit other", Inherited(List(Record("2026-02-01", "2026-02-28", "1")), "2026-01-01", "2026-01-31") == "replace");
            Expect("inherit other half", Inherited(List(Record("2026-02-01", "", "1")), "2026-01-01", "2026-01-31") == "400");
            Expect("inherit none", Inherited(List(Record("", "", "1")), "", "") == "400");
        }

        static string Inherited(List<Dictionary<string, object>> records, string made, string valid)
        {
            try
            {
                bool replaced;
                Dictionary<string, object> found = StockLotDates.Inherit(records, made, valid, "x", out replaced);
                return found == null ? "keep" : replaced ? "replace" : "fill";
            }
            catch (BridgeException ex)
            {
                return ex.Status.ToString();
            }
        }

        static int Settled(List<Dictionary<string, object>> records, string made, string valid)
        {
            try
            {
                StockLotDates.Settle(records, made, valid, "x");
                return 0;
            }
            catch (BridgeException ex)
            {
                return ex.Status;
            }
        }

        static void CheckChanged()
        {
            Dictionary<string, object> row = Map("cInvCode", "A", "cBatch", "2026-01-01-A", "cFree1", "2026-01-01-X",
                "dMadeDate", "2026-01-01T00:00:00");
            Expect("lot like a date", Changed(row, "cbatch", "2026-01-01-B") && !Changed(row, "cbatch", "2026-01-01-a"));
            Expect("free like a date", Changed(row, "cfree1", "2026-01-01-Y"));
            Expect("same day", !Changed(row, "dmadedate", "2026-01-01") && Changed(row, "dmadedate", "2026-01-02"));
            Expect("blank inventory", !Changed(row, "cinvcode", "") && Changed(row, "cinvcode", "B"));
            Expect("supplier", Changed(row, "cvmivencode", "S900001") && !Changed(row, "cbmemo", "x"));
            Expect("transfer lot", Changed(Map("cTVBatch", "L1"), "ctvbatch", "L2") && !Changed(Map("cTVBatch", "L1"), "cbatch", "L1"));
        }

        static bool Changed(Dictionary<string, object> row, string name, string value)
        {
            return StockLotKey.Changed(Get(row), Map(name, value));
        }

        // 参数次序：仓库、存货、批号、代管供应商、十个自由项、跟踪方式、跟踪号。
        static void CheckArgs()
        {
            Dictionary<string, object> row = Map("cInvCode", "A", "cBatch", "L1", "cVMIVenCode", "S900001", "iSoType", "1", "iSodid", "7");
            object[] tracked = StockLotKey.Args(Get(row), "W1", false, true);
            Expect("tracked", tracked.Length == 16 && (string)tracked[3] == "S900001" && (string)tracked[14] == "1" && (string)tracked[15] == "7");
            object[] plain = StockLotKey.Args(Get(row), "W1", false, false);
            Expect("not tracked", (string)plain[14] == "0" && (string)plain[15] == "");
            row["bLPUseFree"] = "1";
            Expect("free use", (string)StockLotKey.Args(Get(row), "W1", false, true)[14] == "0");
            row["cBPosCode"] = "P1";
            object[] bin = StockLotKey.Args(Get(row), "W1", true, true);
            Expect("bin", bin.Length == 15 && (string)bin[1] == "P1" && (string)bin[4] == "S900001");
        }

        static void CheckMode()
        {
            Expect("deleted", StockLotEdit.Mode("D", true, true) == LotFill.Skip);
            Expect("added", StockLotEdit.Mode("A", false, true) == LotFill.Stated);
            Expect("rekeyed", StockLotEdit.Mode("M", true, false) == LotFill.Stated);
            Expect("memo only", StockLotEdit.Mode("M", false, false) == LotFill.Skip && StockLotEdit.Mode("", false, false) == LotFill.Skip);
            Expect("moved", StockLotEdit.Mode("", false, true) == LotFill.Carried && StockLotEdit.Mode("M", false, true) == LotFill.Carried);
        }

        static void CheckSwapLot()
        {
            string field = StockInvSwap.LotField(Kinds.Find("transfer_request"));
            Expect("lot field", field == "ctvbatch" && StockInvSwap.LotField(Kinds.Find("transfer")) == "cbatch");
            StockInvSwap.CheckLot("A", true, true, Map("ctvbatch", "L1"), false, field);
            try
            {
                StockInvSwap.CheckLot("A", true, true, Map("cbmemo", "x"), false, field);
                Expect("missing lot throws", false);
            }
            catch (BridgeException ex)
            {
                Expect("missing lot", ex.Status == 400 && ex.Field == "lines.ctvbatch");
            }
        }

        static System.Func<string, string> Get(Dictionary<string, object> row)
        {
            return delegate(string name) { return CoRows.Col(row, name); };
        }

        static Dictionary<string, object> Map(params string[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>(System.StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static void CheckUnmatched()
        {
            List<Dictionary<string, object>> dated = List(Record("2026-01-01", "2026-02-01", "1"));
            Expect("other dates", Status(dated, "2026-03-01", "2026-04-01") == 409);
            Expect("empty record", Status(List(Record("", "", "1")), "2026-03-01", "2026-04-01") == 0);
            Expect("no record", Status(List(), "2026-03-01", "2026-04-01") == 0);
            Expect("missing date", Status(List(), "2026-03-01", "") == 400);
        }

        static int Status(List<Dictionary<string, object>> records, string made, string valid)
        {
            try
            {
                StockLotDates.Unmatched(records, made, valid, "x");
                return 0;
            }
            catch (BridgeException ex)
            {
                return ex.Status;
            }
        }

        static void CheckKinds()
        {
            Expect("out kinds", StockLotDates.Outbound(Kinds.Find("material_out"), false)
                && StockLotDates.Outbound(Kinds.Find("sale_out"), false) && StockLotDates.Outbound(Kinds.Find("other_out"), false)
                && StockLotDates.Outbound(Kinds.Find("transfer"), false) && StockLotDates.Outbound(Kinds.Find("position_adjust"), false));
            CheckDirections();
        }

        static void CheckDirections()
        {
            Expect("red purchase", StockLotDates.Outbound(Kinds.Find("purchase_in"), true)
                && !StockLotDates.Outbound(Kinds.Find("purchase_in"), false)
                && !StockLotDates.Outbound(Kinds.Find("other_in"), false));
            Expect("inbound", StockLotDates.Inbound(Kinds.Find("other_in")) && StockLotDates.Inbound(Kinds.Find("product_in"))
                && StockLotDates.Inbound(Kinds.Find(StockOpening.KindName))
                && !StockLotDates.Inbound(Kinds.Find("purchase_in")) && !StockLotDates.Inbound(Kinds.Find("other_out")));
        }

        static void CheckPick()
        {
            List<Dictionary<string, object>> one = List(Record("2026-01-01", "2026-02-01", "0"));
            Expect("single", Valid(StockLotDates.Pick(one, "", "", "x")) == "2026-02-01");
            Expect("none", StockLotDates.Pick(List(), "", "", "x") == null);
            Expect("unmatched", StockLotDates.Pick(one, "2026-03-01", "", "x") == null);
            List<Dictionary<string, object>> two = List(Record("2026-01-01", "2026-02-01", "0"),
                Record("2026-03-01", "2026-04-01", "5"));
            Expect("stocked first", Valid(StockLotDates.Pick(two, "", "", "x")) == "2026-04-01");
            Expect("stated", Valid(StockLotDates.Pick(two, "2026-01-01T00:00:00", "", "x")) == "2026-02-01");
            List<Dictionary<string, object>> same = List(Record("2026-01-01", "2026-02-01", "1"),
                Record("2026-01-01", "2026-02-01", "2"));
            Expect("same dates", StockLotDates.Pick(same, "", "", "x") == same[1]);
        }

        static void CheckAmbiguous()
        {
            List<Dictionary<string, object>> two = List(Record("2026-01-01", "2026-02-01", "1"),
                Record("2026-03-01", "2026-04-01", "1"));
            try
            {
                StockLotDates.Pick(two, "", "", "x");
                Expect("ambiguous throws", false);
            }
            catch (BridgeException ex)
            {
                Expect("ambiguous", ex.Status == 409 && ex.Field == "lines.dmadedate");
            }
            Expect("by valid", Valid(StockLotDates.Pick(two, "", "2026-04-01", "x")) == "2026-04-01");
        }

        static Dictionary<string, object> Record(string made, string valid, string qty)
        {
            Dictionary<string, object> record = new Dictionary<string, object>();
            record["c0"] = made;
            record["c1"] = valid;
            record["qty"] = qty;
            return record;
        }

        static List<Dictionary<string, object>> List(params Dictionary<string, object>[] records)
        {
            return new List<Dictionary<string, object>>(records);
        }

        static string Valid(Dictionary<string, object> record)
        {
            return CoRows.Col(record, "c1");
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new System.InvalidOperationException("StockLotDates selftest: " + name);
            }
        }
    }
}
