using System;
using System.Collections.Generic;

namespace U8Co
{
    // 销售出库按来源行新增的纯逻辑：选哪种做法、可出上限、按仓库分单、表体各列、批次日期的取法、保存后逐行核对。
    internal static partial class StockGen
    {
        internal static void SaleRowSelfTest()
        {
            RowLimitSelfTest();
            RowWaySelfTest();
            RowParseSelfTest();
            RowCellsSelfTest();
            RowLotSelfTest();
            RowMissSelfTest();
            RowNumSelfTest();
            RowPinSelfTest();
            RowNeedSelfTest();
            RowOwnerSelfTest();
            RowSerialSelfTest();
        }

        // 拆行的件数：合计等于整行的件数，不变号。
        static void RowNumSelfTest()
        {
            List<OutSpec> three = new List<OutSpec>(new OutSpec[] { RedSpec(0, "", ""), RedSpec(1, "", ""), RedSpec(2, "", "") });
            decimal[] nums = SplitNums(three, 1m);
            RowExpect("nums", nums[0] == 0.333333m && nums[1] == 0.333334m && nums[2] == 0.333333m);
            nums = SplitNums(three, -1m);
            RowExpect("red nums", nums[0] == -0.333333m && nums[0] + nums[1] + nums[2] == -1m);
            RowExpect("one row", SplitNums(three.GetRange(0, 1), 0.7m)[0] == 0.7m);
            RowExpect("rounds to zero", HasNum(0m, "1") && HasNum(0m, "-1") && SplitNums(three, 0m)[1] == 0m);
            RowExpect("no auxiliary", !HasNum(0m, "") && !HasNum(0m, "0") && HasNum(0.5m, ""));
        }

        static void RowPinSelfTest()
        {
            Dictionary<string, string> cells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            cells["chdefine5"] = "DEMO-001";
            cells["cdefine2"] = "";
            PinCell(cells, "chdefine5", "");
            RowExpect("empty extension", cells["chdefine5"] == "DEMO-001");
            PinCell(cells, "chdefine5", "DEMO-002");
            PinCell(cells, "cdefine2", "A");
            RowExpect("extension wins, fixed stays", cells["chdefine5"] == "DEMO-002" && cells["cdefine2"] == "");
        }

        // 请求给的批号和来源行带出的批号合计在一起；没有批号的行不查。
        static void RowNeedSelfTest()
        {
            Dictionary<string, object> row = RedMap("inv", "A", "wh", "01", "batch", "B1", "cVMIVenCode", "", "tracked", "0", "iDemandType", "5",
                "cDemandId", "7");
            Dictionary<string, decimal> need = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, object[]> args = new Dictionary<string, object[]>(StringComparer.OrdinalIgnoreCase);
            string given = NeedBatch(row, RedSpec(0, "b1", ""), need, args);
            string own = NeedBatch(row, RedSpec(1, "", ""), need, args);
            RowExpect("one lot", string.Equals(given, own, StringComparison.OrdinalIgnoreCase) && need.Count == 1 && need[own] == 2m);
            RowExpect("not tracked", (string)args[own][14] == "0" && (string)args[own][15] == "" && args[own].Length == 16);
            row["tracked"] = "1";
            row["cVMIVenCode"] = "V1";
            string other = NeedBatch(row, RedSpec(0, "B1", ""), need, args);
            RowExpect("tracked", need.Count == 2 && (string)args[other][13] == "V1" && (string)args[other][14] == "5" && (string)args[other][15] == "7");
            row["batch"] = "";
            RowExpect("no lot", NeedBatch(row, RedSpec(0, "", ""), need, args) == null && need.Count == 2);
        }

        static void RowOwnerSelfTest()
        {
            RefuseOwner(RedMap("inv", "A", "outtrack", "0", "tracked", "0", "proxy", "0", "cVMIVenCode", ""));
            RefuseOwner(RedMap("inv", "A", "outtrack", "0", "tracked", "1", "cDemandId", "7", "proxy", "1", "cVMIVenCode", "V1"));
            foreach (Dictionary<string, object> row in new Dictionary<string, object>[]
            {
                RedMap("inv", "A", "outtrack", "1"),
                RedMap("inv", "A", "proxy", "1", "cVMIVenCode", ""), RedMap("inv", "A", "proxy", "0", "cVMIVenCode", "V1")
            })
            {
                RedThrows("owner", 409, delegate { RefuseOwner(row); });
            }
        }

        static void RowSerialSelfTest()
        {
            OutSpec spec = RedSpec(0, "", "");
            spec.Qty = 10m;
            RequireAllSerials(spec, 1, 10m);
            RedThrows("part", 409, delegate { RequireAllSerials(spec, 1, 12m); });
            RedThrows("split", 409, delegate { RequireAllSerials(spec, 2, 10m); });
            spec.Moved = true;
            RedThrows("moved", 409, delegate { RequireAllSerials(spec, 1, 10m); });
            spec.Moved = false;
            spec.Qty = StockSnReq.QtyMax + 1m;
            RedThrows("too many", 409, delegate { RequireAllSerials(spec, 1, spec.Qty); });
            spec.Qty = 10m;
            spec.Bins = new StockPosRec[] { new StockPosRec() };
            RequireAllSerials(spec, 1, 10m);
            spec.Bins = new StockPosRec[] { new StockPosRec(), new StockPosRec() };
            RedThrows("bins", 400, delegate { RequireAllSerials(spec, 1, 10m); });
            List<StockSnOld> all = new List<StockSnOld>();
            foreach (string sn in new string[] { "S1", "S2" })
            {
                StockSnOld one = new StockSnOld();
                one.Line = 10;
                one.Sn = sn;
                one.Cells = new Dictionary<string, string> { { "cPosition", "P1" }, { "csnmemo", "m" } };
                all.Add(one);
            }
            List<StockSnOld> named = CarrySerials(all, new string[] { "s1" }, 77, true);
            RowExpect("named", named.Count == 1 && named[0].Line == 77 && named[0].Cells.Count == 1 && all[0].Line == 10 && all[0].Cells.Count == 2);
            RowExpect("all", CarrySerials(all, null, 77, false).Count == 2 && CarrySerials(all, null, 77, false)[0].Cells.Count == 2);
        }

        static void RowLimitSelfTest()
        {
            RowExpect("limit", OutLimit(10m, 0.2m, true) == 12m && OutLimit(10m, 0.2m, false) == 10m && OutLimit(10m, 0m, true) == 10m);
            OutSrc src = RowSrc("01", 10m, 4m);
            src.Limit = 12m;
            RefuseOver(8m, src);
            RedThrows("over", 409, delegate { RefuseOver(8.000001m, src); });
        }

        static void RowWaySelfTest()
        {
            Dictionary<int, OutSrc> open = new Dictionary<int, OutSrc>();
            open[1] = RowSrc("01", 10m, 0m);
            open[2] = RowSrc("01", 5m, 0m);
            open[2].Refuse = "inv";
            RowExpect("untouched", !Touched(open) && WholeWant(open, 1).Count == 2);
            open[1] = RowSrc("01", 10m, 4m);
            Dictionary<int, decimal> want = WholeWant(open, 1);
            RowExpect("touched", Touched(open) && want.Count == 1 && want[1] == 6m);
            open[1].Closed = true;
            open[1].Raw = open[1].Out = 0m;
            RowExpect("closed", Touched(open));
            RedThrows("none left", 409, delegate { WholeWant(open, 1); });
            RedThrows("refused line", 409, delegate { RefuseSource(open[2]); });
            Dictionary<int, OutSrc> red = new Dictionary<int, OutSrc>();
            red[1] = RowSrc("01", 10m, 0m);
            red[2] = RowSrc("01", 5m, 0m);
            red[2].Refuse = "qa";
            RowExpect("red untouched", WholeWant(red, -1).Count == 2);
            red[1] = RowSrc("01", 10m, 4m);
            RedThrows("red refused line", 409, delegate { WholeWant(red, -1); });
            red[2].Closed = true;
            RowExpect("red closed line", WholeWant(red, -1).Count == 1);
            foreach (string why in new string[] { "wh", "inv", "kit", "first", "settled", "qa" })
            {
                RowExpect("refuse text " + why, RefuseText(why).Length > 0);
            }
        }

        static void RowParseSelfTest()
        {
            Dictionary<int, OutSrc> open = new Dictionary<int, OutSrc>();
            open[1] = RowSrc("01", 10m, 0m);
            open[2] = RowSrc("02", 5m, 0m);
            OutAsk ask = ParseOut(open, new object[]
            {
                RedMap("source_line_id", 2, "quantity", 5),
                RedMap("source_line_id", 1, "quantity", 6, "cwhcode", "01"),
                RedMap("source_line_id", 1, "quantity", 4, "cwhcode", "02")
            }, null);
            RowExpect("sum", ask.Want[1] == 10m && ask.Want[2] == 5m && ask.All.Count == 3);
            RowExpect("moved", !ask.All[0].Moved && !ask.All[1].Moved && ask.All[2].Moved);
            List<OutDoc> docs = GroupDocs(InSourceOrder(ask, open.Keys));
            RowExpect("docs", docs.Count == 2 && docs[0].Wh == "01" && docs[0].Specs[0].Qty == 6m && docs[1].Specs.Count == 2
                && docs[1].Specs[0].Line == 1 && docs[1].Specs[1].Line == 2);
            RedThrows("same warehouse twice", 400, delegate
            {
                ParseOut(open, new object[] { RedMap("source_line_id", 1, "quantity", 1),
                    RedMap("source_line_id", 1, "quantity", 1, "cwhcode", "01") }, null);
            });
            RedThrows("sum over", 409, delegate
            {
                ParseOut(open, new object[] { RedMap("source_line_id", 1, "quantity", 6),
                    RedMap("source_line_id", 1, "quantity", 5, "cwhcode", "02") }, null);
            });
        }

        static void RowCellsSelfTest()
        {
            Dictionary<string, object> head = RedMap("cDLCode", "D001");
            Dictionary<string, object> src = RedMap("cInvCode", "A", "UnitQty", "10", "UnitNum", "0", "Rate", "", "iSOsID", "7", "cvmivencode", "V1",
                "SoCode", "S001", "SoRow", "3", "cDefine36", "x", "D36", "2026-01-02", "cBatch", "B1", "cMassUnit", "0", "Made", "2026-01-01");
            OutSpec spec = RedSpec(0, "", "");
            Dictionary<string, string> blue = OutRowCells(head, src, spec, 2, 1);
            RowExpect("source", blue["cinvcode"] == "A" && blue["iquantity"] == "10" && blue["inum"] == "" && blue["irowno"] == "2"
                && blue["cbdlcode"] == "D001" && blue["cdefine36"] == "2026-01-02" && blue["bcosting"] == "1" && blue["cvmivencode"] == "V1");
            TrackCellsSelfTest(blue);
            RowLotCellsSelfTest(head, src, spec, blue);
        }

        // 货位、批次随来源行；换批号时批次日期和属性不照抄；红字不带需求跟踪。
        static void RowLotCellsSelfTest(Dictionary<string, object> head, Dictionary<string, object> src, OutSpec spec, Dictionary<string, string> blue)
        {
            RowExpect("source bin", OutPos(RedMap("cPosition", "P1"), spec) == "P1" && OutPos(RedMap("cPosition", ""), spec) == "");
            RowExpect("own lot", blue["cbatch"] == "B1" && blue["dmadedate"] == "2026-01-01" && blue["cmassunit"] == "");
            Dictionary<string, string> red = OutRowCells(head, src, spec, 1, -1);
            RowExpect("red demand", red["iorderdid"] == "7" && red["ipesotype"] == "0" && !red.ContainsKey("ipesodid"));
            spec.Batch = "B2";
            Dictionary<string, string> other = OutRowCells(head, src, spec, 1, 1);
            RowExpect("other lot", other["cbatch"] == "B2" && other["dmadedate"] == "" && !other.ContainsKey("cbatchproperty1"));
        }

        static void TrackCellsSelfTest(Dictionary<string, string> blue)
        {
            RowExpect("order", blue["iorderdid"] == "7" && blue["ipesodid"] == "7" && blue["ipesotype"] == "1" && blue["iorderseq"] == "3");
            TrackCells(blue, RedMap("tracked", "0", "iDemandType", "5", "cDemandId", "7"));
            RowExpect("untracked cells", blue["isotype"] == "5" && blue["isodid"] == "7" && blue["ipesotype"] == "1");
            TrackCells(blue, RedMap("tracked", "1", "iDemandType", "5", "cDemandId", "7"));
            RowExpect("tracked cells", blue["isotype"] == "5" && blue["isodid"] == "7" && blue["ipesotype"] == "" && blue["ipesodid"] == "");
            TrackCells(blue, RedMap("tracked", "1", "iDemandType", "", "cDemandId", ""));
            RowExpect("no demand cells", blue["isotype"] == "0" && blue["isodid"] == "");
        }

        static void RowLotSelfTest()
        {
            OutSpec spec = RedSpec(0, "b1", "");
            RowExpect("same lot", LotMode(spec, "B1") == LotFill.Skip);
            spec.Made = "2026-01-01";
            RowExpect("dated lot", LotMode(spec, "B1") == LotFill.Stated);
            spec = RedSpec(0, "", "");
            spec.Moved = true;
            RowExpect("moved lot", LotMode(spec, "B1") == LotFill.Carried && LotMode(spec, "") == LotFill.Skip);
        }

        static void RowMissSelfTest()
        {
            OutSpec spec = RedSpec(0, "B1", "P1");
            OutRow row = new OutRow();
            row.RowNo = 1;
            row.Line = "10";
            row.Qty = 1m;
            row.Batch = "B1";
            row.Pos = "P1";
            row.Made = row.Valid = "";
            row.Binned = row.PropOk = true;
            RowExpect("fits", RowMiss(row, spec, 1) == "");
            RowExpect("row no", RowMiss(row, spec, 2) == "行");
            row.Binned = false;
            RowExpect("no bin record", RowMiss(row, spec, 1) == "货位");
            row.PropOk = false;
            RowExpect("lot property", RowMiss(row, spec, 1).StartsWith("批号", StringComparison.Ordinal));
            row.Qty = 2m;
            RowExpect("quantity", RowMiss(row, spec, 1) == "数量");
        }

        static OutSrc RowSrc(string wh, decimal qty, decimal done)
        {
            OutSrc src = RedSrc(qty, done, false);
            src.Raw = done;
            src.Wh = wh;
            return src;
        }

        static void RowExpect(string name, bool ok)
        {
            RedExpect("row " + name, ok);
        }
    }
}
